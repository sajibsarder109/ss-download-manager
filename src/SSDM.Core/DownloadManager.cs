using System.Collections.ObjectModel;
using System.Security.Cryptography;

namespace SSDM.Core;

/// <summary>
/// Owns the download list, queues, scheduling and persistence.
/// UI-agnostic: the Avalonia layer observes the collections and events,
/// and calls <see cref="Tick"/> about twice a second for speed sampling,
/// scheduler checks and periodic state saving (crash-safe resume).
/// </summary>
public sealed class DownloadManager
{
    private readonly DownloadEngine _engine = new();
    private readonly Dictionary<Guid, CancellationTokenSource> _running = new();
    private readonly Dictionary<Guid, (long Bytes, DateTimeOffset At)> _speedSamples = new();
    private DateTimeOffset _lastSave = DateTimeOffset.MinValue;
    private readonly object _gate = new();

    public Storage Storage { get; }
    public AppSettings Settings { get; private set; }
    public ObservableCollection<DownloadItem> Downloads { get; } = new();
    public ObservableCollection<DownloadQueue> Queues { get; } = new();

    public event Action<DownloadItem>? DownloadCompleted;
    public event Action<DownloadItem>? DownloadFailed;
    public event Action<DownloadQueue>? QueueFinished;
    public event Action? StateChanged;

    public DownloadManager(Storage? storage = null)
    {
        Storage = storage ?? new Storage();
        Settings = Storage.LoadSettings();

        foreach (var queue in Storage.LoadQueues()) Queues.Add(queue);
        if (Queues.Count == 0)
            Queues.Add(new DownloadQueue { Name = "Main Queue", IsRunning = true });

        foreach (var item in Storage.LoadDownloads())
        {
            // Anything that was mid-download when the app closed becomes Paused,
            // with segment progress intact for exact resume.
            if (item.Status is DownloadStatus.Downloading or DownloadStatus.Connecting)
                item.Status = DownloadStatus.Paused;
            MergeSidecarState(item);
            item.RefreshDownloadedBytes();
            item.SpeedBytesPerSecond = 0;
            Downloads.Add(item);
        }
    }

    public DownloadQueue DefaultQueue => Queues[0];

    public DownloadQueue QueueFor(DownloadItem item) =>
        Queues.FirstOrDefault(q => q.Id == item.QueueId) ?? DefaultQueue;

    // ---- Adding -----------------------------------------------------------

    public DownloadItem AddDownload(string url, string? fileName = null, string? folder = null,
        bool startNow = true, Guid? queueId = null, string? referer = null, string? cookies = null,
        string? username = null, string? password = null, string? expectedSha256 = null)
    {
        var name = Format.SanitizeFileName(
            string.IsNullOrWhiteSpace(fileName) ? Format.FileNameFromUrl(url) : fileName);
        var saveFolder = folder;
        if (string.IsNullOrWhiteSpace(saveFolder))
        {
            var custom = Settings.CustomCategories.FirstOrDefault(c => c.Matches(name));
            saveFolder = !string.IsNullOrWhiteSpace(custom?.SaveFolder)
                ? custom!.SaveFolder! : Settings.DefaultDownloadFolder;
        }
        var item = new DownloadItem
        {
            Url = url.Trim(),
            FileName = name,
            SaveDirectory = saveFolder,
            Referer = referer,
            Cookies = cookies,
            Username = username,
            Password = password,
            ExpectedSha256 = string.IsNullOrWhiteSpace(expectedSha256) ? null : expectedSha256.Trim(),
            QueueId = queueId ?? DefaultQueue.Id,
            QueueOrder = Downloads.Count(d => d.QueueId == (queueId ?? DefaultQueue.Id)),
            Status = DownloadStatus.Queued
        };
        Downloads.Add(item);
        SaveAll(force: true);
        StateChanged?.Invoke();
        if (startNow) TryStartQueued();
        return item;
    }

    public bool IsDuplicate(string url, string fileName, string folder) =>
        Downloads.Any(d => d.Url.Equals(url.Trim(), StringComparison.OrdinalIgnoreCase)) ||
        File.Exists(Path.Combine(folder, fileName));

    // ---- Queue engine -----------------------------------------------------

    public void TryStartQueued()
    {
        lock (_gate)
        {
            var active = Downloads.Count(d => d.IsActive);
            foreach (var item in Downloads
                         .Where(d => d.Status == DownloadStatus.Queued)
                         .OrderBy(d => d.QueueOrder).ThenBy(d => d.AddedDate))
            {
                if (active >= Math.Max(1, Settings.MaxConcurrentDownloads)) break;
                var queue = QueueFor(item);
                if (!queue.IsRunning) continue;
                if (queue.ScheduledStart is { } when && when > DateTimeOffset.Now) continue;
                StartItem(item);
                active++;
            }
        }
    }

    public void StartItem(DownloadItem item)
    {
        lock (_gate)
        {
            if (_running.ContainsKey(item.Id)) return;
            var cts = new CancellationTokenSource();
            _running[item.Id] = cts;
            _ = Task.Run(() => RunItemAsync(item, cts.Token));
        }
    }

    private async Task RunItemAsync(DownloadItem item, CancellationToken ct)
    {
        var startedBytes = item.DownloadedBytes;
        try
        {
            if (Hls.IsHlsUrl(item.Url))
            {
                await Hls.DownloadAsync(item, _ => SaveAll(), ct);
            }
            else
            {
                var options = DownloadEngine.EngineOptions.FromSettings(Settings);
                await _engine.DownloadAsync(item, options, _ => SaveAll(), ct);
            }

            // Verify checksum when the user provided one; always compute for Properties.
            var finalPath = item.FinalFilePath;
            if (File.Exists(finalPath))
            {
                item.ComputedSha256 = await ComputeSha256Async(finalPath);
                if (!string.IsNullOrWhiteSpace(item.ExpectedSha256) &&
                    !item.ComputedSha256.Equals(item.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    item.Status = DownloadStatus.Error;
                    item.ErrorMessage = "SHA-256 checksum mismatch";
                    DownloadFailed?.Invoke(item);
                    return;
                }
            }

            Settings.TotalDownloadedBytesLifetime += Math.Max(0, item.DownloadedBytes - startedBytes);
            RunVirusScanHook(item);
            DownloadCompleted?.Invoke(item);
        }
        catch (OperationCanceledException)
        {
            // Pause/cancel set the status before cancelling; keep segment state.
            if (item.Status is DownloadStatus.Downloading or DownloadStatus.Connecting)
                item.Status = DownloadStatus.Paused;
            WriteSidecarState(item);
        }
        catch (Exception ex)
        {
            item.Status = DownloadStatus.Error;
            item.ErrorMessage = ex.Message;
            WriteSidecarState(item);
            DownloadFailed?.Invoke(item);
        }
        finally
        {
            lock (_gate) _running.Remove(item.Id);
            item.SpeedBytesPerSecond = 0;
            SaveAll(force: true);
            StateChanged?.Invoke();
            TryStartQueued();
            CheckQueuesFinished();
        }
    }

    private static async Task<string> ComputeSha256Async(string path)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private void RunVirusScanHook(DownloadItem item)
    {
        var command = Settings.VirusScanCommand;
        if (string.IsNullOrWhiteSpace(command)) return;
        try
        {
            var expanded = command.Replace("{file}", item.FinalFilePath);
            var parts = expanded.Split(' ', 2);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = parts[0].Trim('"'),
                Arguments = parts.Length > 1 ? parts[1] : "",
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch { /* a broken scan hook must not break downloads */ }
    }

    public void PauseItem(DownloadItem item)
    {
        if (item.IsActive)
        {
            item.Status = DownloadStatus.Paused;
            lock (_gate)
            {
                if (_running.TryGetValue(item.Id, out var cts)) cts.Cancel();
            }
        }
        else if (item.Status == DownloadStatus.Queued)
        {
            item.Status = DownloadStatus.Paused;
        }
        WriteSidecarState(item);
        SaveAll(force: true);
        StateChanged?.Invoke();
    }

    public void ResumeItem(DownloadItem item)
    {
        if (item.Status is DownloadStatus.Paused or DownloadStatus.Error or DownloadStatus.Cancelled)
        {
            item.Status = DownloadStatus.Queued;
            item.ErrorMessage = null;
            SaveAll(force: true);
            TryStartQueued();
            StateChanged?.Invoke();
        }
    }

    public void PauseAll()
    {
        foreach (var item in Downloads.Where(d => d.IsActive || d.Status == DownloadStatus.Queued).ToList())
            PauseItem(item);
    }

    public void ResumeAll()
    {
        foreach (var queue in Queues) queue.IsRunning = true;
        foreach (var item in Downloads.Where(d => d.Status == DownloadStatus.Paused).ToList())
            item.Status = DownloadStatus.Queued;
        SaveAll(force: true);
        TryStartQueued();
        StateChanged?.Invoke();
    }

    public void RemoveItem(DownloadItem item, bool deleteFile)
    {
        PauseItem(item);
        Downloads.Remove(item);
        try
        {
            var part = item.PartFilePath;
            if (File.Exists(part)) File.Delete(part);
            var sidecar = SidecarPath(item);
            if (File.Exists(sidecar)) File.Delete(sidecar);
            if (deleteFile && File.Exists(item.FinalFilePath)) File.Delete(item.FinalFilePath);
        }
        catch { /* ignore */ }
        SaveAll(force: true);
        StateChanged?.Invoke();
    }

    // ---- Queues -----------------------------------------------------------

    public DownloadQueue AddQueue(string name)
    {
        var queue = new DownloadQueue { Name = name, IsRunning = false };
        Queues.Add(queue);
        SaveAll(force: true);
        StateChanged?.Invoke();
        return queue;
    }

    public void DeleteQueue(DownloadQueue queue)
    {
        if (Queues.Count <= 1) return;
        foreach (var item in Downloads.Where(d => d.QueueId == queue.Id))
            item.QueueId = DefaultQueue.Id == queue.Id ? Queues.First(q => q.Id != queue.Id).Id : DefaultQueue.Id;
        Queues.Remove(queue);
        SaveAll(force: true);
        StateChanged?.Invoke();
    }

    public void StartQueue(DownloadQueue queue)
    {
        queue.IsRunning = true;
        queue.ScheduledStart = null;
        SaveAll(force: true);
        TryStartQueued();
        StateChanged?.Invoke();
    }

    public void StopQueue(DownloadQueue queue)
    {
        queue.IsRunning = false;
        foreach (var item in Downloads.Where(d => d.QueueId == queue.Id && d.IsActive).ToList())
            PauseItem(item);
        SaveAll(force: true);
        StateChanged?.Invoke();
    }

    public void MoveInQueue(DownloadItem item, int direction)
    {
        var siblings = Downloads.Where(d => d.QueueId == item.QueueId)
            .OrderBy(d => d.QueueOrder).ThenBy(d => d.AddedDate).ToList();
        var index = siblings.IndexOf(item);
        var target = index + direction;
        if (index < 0 || target < 0 || target >= siblings.Count) return;
        (siblings[index], siblings[target]) = (siblings[target], siblings[index]);
        for (int i = 0; i < siblings.Count; i++) siblings[i].QueueOrder = i;
        SaveAll(force: true);
        StateChanged?.Invoke();
    }

    private void CheckQueuesFinished()
    {
        foreach (var queue in Queues)
        {
            var items = Downloads.Where(d => d.QueueId == queue.Id).ToList();
            if (items.Count == 0) continue;
            if (items.All(d => d.Status is DownloadStatus.Completed or DownloadStatus.Error or DownloadStatus.Cancelled) &&
                (queue.ShutdownWhenDone || queue.ExitWhenDone))
            {
                queue.ShutdownWhenDone = false;
                queue.ExitWhenDone = false;
                SaveAll(force: true);
                QueueFinished?.Invoke(queue);
            }
        }
    }

    // ---- Periodic tick: speed, scheduler, crash-safe saving ---------------

    public double TotalSpeedBytesPerSecond =>
        Downloads.Where(d => d.IsActive).Sum(d => d.SpeedBytesPerSecond);

    public void Tick()
    {
        var now = DateTimeOffset.Now;
        foreach (var item in Downloads)
        {
            if (item.IsActive)
            {
                if (_speedSamples.TryGetValue(item.Id, out var sample))
                {
                    var seconds = (now - sample.At).TotalSeconds;
                    if (seconds > 0.2)
                    {
                        var instant = Math.Max(0, item.DownloadedBytes - sample.Bytes) / seconds;
                        item.SpeedBytesPerSecond = item.SpeedBytesPerSecond <= 0
                            ? instant
                            : item.SpeedBytesPerSecond * 0.6 + instant * 0.4;
                        _speedSamples[item.Id] = (item.DownloadedBytes, now);
                    }
                }
                else
                {
                    _speedSamples[item.Id] = (item.DownloadedBytes, now);
                }
            }
            else
            {
                item.SpeedBytesPerSecond = 0;
                _speedSamples.Remove(item.Id);
            }
        }

        // Scheduler: start queues whose time has come.
        var due = Queues.Any(q => q.ScheduledStart is { } when && when <= now && !q.IsRunning);
        if (due)
        {
            foreach (var queue in Queues.Where(q => q.ScheduledStart is { } w && w <= now))
            {
                queue.IsRunning = true;
                queue.ScheduledStart = null;
            }
            SaveAll(force: true);
            StateChanged?.Invoke();
        }
        TryStartQueued();
        SaveAll(); // throttled inside
    }

    // ---- Persistence ------------------------------------------------------

    public void SaveAll(bool force = false)
    {
        var now = DateTimeOffset.Now;
        if (!force && now - _lastSave < TimeSpan.FromSeconds(3)) return;
        _lastSave = now;
        Storage.SaveDownloads(Downloads);
        Storage.SaveQueues(Queues);
        Storage.SaveSettings(Settings);
    }

    public void SaveSettings() => Storage.SaveSettings(Settings);

    /// <summary>Per-download segment map next to the partial file, so resume
    /// survives even if the main state file is lost.</summary>
    private static string SidecarPath(DownloadItem item) =>
        Path.Combine(item.SaveDirectory, item.FileName + ".ssdm.json");

    private void WriteSidecarState(DownloadItem item)
    {
        try
        {
            if (item.Segments.Count == 0 || item.Status == DownloadStatus.Completed) return;
            Directory.CreateDirectory(item.SaveDirectory);
            var json = System.Text.Json.JsonSerializer.Serialize(new
            {
                item.Url,
                item.TotalBytes,
                item.SupportsRange,
                item.Segments
            });
            File.WriteAllText(SidecarPath(item), json);
        }
        catch { /* ignore */ }
    }

    private void MergeSidecarState(DownloadItem item)
    {
        try
        {
            var path = SidecarPath(item);
            if (!File.Exists(path) || !File.Exists(item.PartFilePath)) return;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (!root.TryGetProperty("Segments", out var segmentsElement)) return;
            var segments = System.Text.Json.JsonSerializer.Deserialize<List<DownloadSegment>>(
                segmentsElement.GetRawText());
            if (segments is null || segments.Count == 0) return;
            var sidecarBytes = segments.Sum(s => s.Downloaded);
            if (sidecarBytes > item.Segments.Sum(s => s.Downloaded))
            {
                item.Segments = segments;
                if (root.TryGetProperty("TotalBytes", out var total)) item.TotalBytes = total.GetInt64();
                if (root.TryGetProperty("SupportsRange", out var range)) item.SupportsRange = range.GetBoolean();
            }
        }
        catch { /* ignore */ }
    }

    // ---- Import / export --------------------------------------------------

    public string ExportUrls() => string.Join("\n", Downloads.Select(d => d.Url));

    public int ImportUrls(string text, bool startNow = false)
    {
        var urls = BatchUrls.Expand(text)
            .Where(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) &&
                        uri.Scheme is "http" or "https")
            .ToList();
        foreach (var url in urls) AddDownload(url, startNow: false);
        if (startNow) TryStartQueued();
        return urls.Count;
    }
}
