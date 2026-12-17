using System.Net;
using System.Net.Http.Headers;

namespace SSDM.Core;

/// <summary>
/// Segmented HTTP/HTTPS download engine. Probes the server for size and
/// Range support, splits the file into segments downloaded in parallel,
/// supports pause/resume from a .ssdm.part file, and falls back to a
/// single connection when the server does not support Range requests.
/// </summary>
public sealed class DownloadEngine
{
    private const int BufferSize = 64 * 1024;
    private const long MinSegmentSize = 256 * 1024; // 256 KB
    private const int MaxSegmentRetries = 5;

    public sealed class EngineOptions
    {
        public int MaxConnections { get; set; } = 8;
        public long GlobalSpeedLimitBytesPerSecond { get; set; }
        public bool UseProxy { get; set; }
        public bool UseSystemProxy { get; set; } = true;
        public string? ProxyHost { get; set; }
        public int ProxyPort { get; set; }
        public string? ProxyUsername { get; set; }
        public string? ProxyPassword { get; set; }
        public string? TemporaryFolder { get; set; }

        public static EngineOptions FromSettings(AppSettings s) => new()
        {
            MaxConnections = s.MaxConnectionsPerDownload,
            GlobalSpeedLimitBytesPerSecond = s.GlobalSpeedLimitBytesPerSecond,
            UseProxy = s.UseProxy,
            UseSystemProxy = s.UseSystemProxy,
            ProxyHost = s.ProxyHost,
            ProxyPort = s.ProxyPort,
            ProxyUsername = s.ProxyUsername,
            ProxyPassword = s.ProxyPassword,
            TemporaryFolder = s.TemporaryFolder
        };
    }

    private HttpClient CreateClient(EngineOptions options)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(30),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        if (options.UseProxy)
        {
            if (!options.UseSystemProxy && !string.IsNullOrWhiteSpace(options.ProxyHost))
            {
                var proxy = new WebProxy(options.ProxyHost, options.ProxyPort);
                if (!string.IsNullOrWhiteSpace(options.ProxyUsername))
                    proxy.Credentials = new NetworkCredential(options.ProxyUsername, options.ProxyPassword);
                handler.Proxy = proxy;
                handler.UseProxy = true;
            }
            // else: system proxy is the handler default
        }
        else
        {
            handler.UseProxy = false;
        }
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SSDM/1.0 (SS Download Manager)");
        return client;
    }

    // Shared token-bucket style limiter for the global speed cap.
    private static readonly SemaphoreSlim LimiterLock = new(1, 1);
    private static DateTimeOffset _nextSlot = DateTimeOffset.MinValue;

    private static async Task ThrottleAsync(long bytes, long limitBytesPerSecond, CancellationToken ct)
    {
        if (limitBytesPerSecond <= 0 || bytes <= 0) return;
        TimeSpan wait;
        await LimiterLock.WaitAsync(ct);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var start = _nextSlot > now ? _nextSlot : now;
            var duration = TimeSpan.FromSeconds((double)bytes / limitBytesPerSecond);
            _nextSlot = start + duration;
            wait = start - now;
        }
        finally { LimiterLock.Release(); }
        if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
    }

    private HttpRequestMessage NewRequest(DownloadItem item, HttpMethod method)
    {
        var request = new HttpRequestMessage(method, item.Url);
        if (!string.IsNullOrWhiteSpace(item.Referer) &&
            Uri.TryCreate(item.Referer, UriKind.Absolute, out var referer))
            request.Headers.Referrer = referer;
        if (!string.IsNullOrWhiteSpace(item.Cookies))
            request.Headers.TryAddWithoutValidation("Cookie", item.Cookies);
        if (!string.IsNullOrWhiteSpace(item.Username))
        {
            var credentials = Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes($"{item.Username}:{item.Password ?? ""}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        }
        return request;
    }

    public sealed record ProbeResult(long TotalBytes, bool SupportsRange, string? SuggestedFileName);

    public async Task<ProbeResult> ProbeAsync(DownloadItem item, CancellationToken ct, EngineOptions? options = null)
    {
        // Try HEAD first.
        try
        {
            using var head = NewRequest(item, HttpMethod.Head);
            using var http = CreateClient(options ?? new EngineOptions());
            using var response = await http.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.IsSuccessStatusCode && response.Content.Headers.ContentLength is long length)
            {
                var ranges = response.Headers.AcceptRanges.Any(r =>
                    r.Equals("bytes", StringComparison.OrdinalIgnoreCase));
                return new ProbeResult(length, ranges, FileNameFromResponse(response));
            }
        }
        catch (HttpRequestException) { /* fall through to ranged GET */ }

        // Fall back to a 1-byte ranged GET.
        using var get = NewRequest(item, HttpMethod.Get);
        get.Headers.Range = new RangeHeaderValue(0, 0);
        using var http2 = CreateClient(options ?? new EngineOptions());
        using var resp = await http2.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var name = FileNameFromResponse(resp);
        if (resp.StatusCode == HttpStatusCode.PartialContent &&
            resp.Content.Headers.ContentRange?.Length is long total)
        {
            return new ProbeResult(total, true, name);
        }
        var contentLength = resp.Content.Headers.ContentLength ?? -1;
        return new ProbeResult(contentLength, false, name);
    }

    private static string? FileNameFromResponse(HttpResponseMessage response)
    {
        var disposition = response.Content.Headers.ContentDisposition;
        var name = disposition?.FileNameStar ?? disposition?.FileName;
        if (string.IsNullOrWhiteSpace(name)) return null;
        return Format.SanitizeFileName(name.Trim('"'));
    }

    /// <summary>Creates segment layout for a fresh download.</summary>
    public static List<DownloadSegment> PlanSegments(long totalBytes, bool supportsRange, int maxConnections)
    {
        if (!supportsRange || totalBytes <= 0)
            return new List<DownloadSegment> { new() { Start = 0, End = totalBytes > 0 ? totalBytes - 1 : -1 } };

        var count = (int)Math.Clamp(totalBytes / MinSegmentSize, 1, Math.Max(1, maxConnections));
        var segments = new List<DownloadSegment>();
        var segmentSize = totalBytes / count;
        for (int i = 0; i < count; i++)
        {
            var start = i * segmentSize;
            var end = i == count - 1 ? totalBytes - 1 : start + segmentSize - 1;
            segments.Add(new DownloadSegment { Start = start, End = end });
        }
        return segments;
    }

    /// <summary>
    /// Downloads (or resumes) the item. Throws OperationCanceledException on
    /// pause/cancel; the caller decides the resulting status. On success the
    /// part file is moved to its final name.
    /// </summary>
    public async Task DownloadAsync(DownloadItem item, EngineOptions options,
        Action<DownloadItem>? onProgress, CancellationToken ct)
    {
        Directory.CreateDirectory(item.SaveDirectory);
        item.Status = DownloadStatus.Connecting;
        item.LastTryDate = DateTimeOffset.Now;
        item.ErrorMessage = null;

        var probe = await ProbeAsync(item, ct, options);
        if (probe.SuggestedFileName is { Length: > 0 } suggested &&
            (string.IsNullOrWhiteSpace(item.FileName) || item.FileName == "download.bin"))
        {
            item.FileName = suggested;
        }

        var partDirectory = !string.IsNullOrWhiteSpace(options.TemporaryFolder)
            ? options.TemporaryFolder! : item.SaveDirectory;
        Directory.CreateDirectory(partDirectory);
        var partPath = Path.Combine(partDirectory, item.FileName + ".ssdm.part");
        var resuming = item.Segments.Count > 0 && File.Exists(partPath) &&
                       item.TotalBytes == probe.TotalBytes && probe.TotalBytes > 0;

        item.TotalBytes = probe.TotalBytes;
        item.SupportsRange = probe.SupportsRange;

        if (!resuming)
        {
            item.Segments = PlanSegments(probe.TotalBytes, probe.SupportsRange, options.MaxConnections);
            // Fresh part file, pre-sized when the total is known.
            await using var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            if (probe.TotalBytes > 0) fs.SetLength(probe.TotalBytes);
        }
        else
        {
            // Trust the smaller of recorded progress and actual file length per segment end.
            foreach (var segment in item.Segments)
                segment.Downloaded = Math.Clamp(segment.Downloaded, 0, segment.Length);
        }

        item.RefreshDownloadedBytes();
        item.Status = DownloadStatus.Downloading;

        var pending = item.Segments.Where(s => !s.IsComplete).ToList();
        if (pending.Count > 0)
        {
            var tasks = pending.Select(segment =>
                DownloadSegmentAsync(item, segment, partPath, options, onProgress, ct)).ToArray();
            await Task.WhenAll(tasks);
        }

        ct.ThrowIfCancellationRequested();

        if (probe.TotalBytes > 0 && item.Segments.Sum(s => s.Downloaded) < probe.TotalBytes)
            throw new IOException("Download ended before all bytes were received.");

        // Move part file to final name, avoiding overwriting an existing file.
        var finalPath = UniquePath(item.FinalFilePath);
        try { File.Move(partPath, finalPath, overwrite: false); }
        catch (IOException)
        {
            File.Copy(partPath, finalPath, overwrite: false);
            File.Delete(partPath);
        }
        item.FileName = Path.GetFileName(finalPath);
        item.DownloadedBytes = item.TotalBytes > 0 ? item.TotalBytes : new FileInfo(finalPath).Length;
        if (item.TotalBytes < 0) item.TotalBytes = item.DownloadedBytes;
        item.SpeedBytesPerSecond = 0;
        item.Status = DownloadStatus.Completed;
        onProgress?.Invoke(item);
    }

    private async Task DownloadSegmentAsync(DownloadItem item, DownloadSegment segment,
        string partPath, EngineOptions options, Action<DownloadItem>? onProgress, CancellationToken ct)
    {
        var attempt = 0;
        while (true)
        {
            try
            {
                await DownloadSegmentOnceAsync(item, segment, partPath, options, onProgress, ct);
                return;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) when (++attempt <= MaxSegmentRetries && !segment.IsComplete)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, attempt * 2)), ct);
            }
        }
    }

    private async Task DownloadSegmentOnceAsync(DownloadItem item, DownloadSegment segment,
        string partPath, EngineOptions options, Action<DownloadItem>? onProgress, CancellationToken ct)
    {
        using var request = NewRequest(item, HttpMethod.Get);
        var from = segment.Start + segment.Downloaded;
        if (item.SupportsRange && segment.End >= 0)
            request.Headers.Range = new RangeHeaderValue(from, segment.End);
        else if (segment.Downloaded > 0)
            request.Headers.Range = new RangeHeaderValue(from, null);

        using var http = CreateClient(options);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var isPartial = response.StatusCode == HttpStatusCode.PartialContent;
        if (segment.Downloaded > 0 && !isPartial)
        {
            // Server ignored the Range header: restart this segment from its start.
            // Only safe for the single-segment (no-range) layout.
            if (item.Segments.Count > 1)
                throw new IOException("Server stopped supporting range requests.");
            segment.Downloaded = 0;
            from = segment.Start;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        await using var file = new FileStream(partPath, FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.ReadWrite, BufferSize, useAsync: true);
        file.Seek(from, SeekOrigin.Begin);

        var buffer = new byte[BufferSize];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            // Never write past the segment end.
            if (segment.End >= 0)
            {
                var allowed = segment.Length - segment.Downloaded;
                if (allowed <= 0) break;
                read = (int)Math.Min(read, allowed);
            }
            var limit = item.SpeedLimitBytesPerSecond > 0
                ? item.SpeedLimitBytesPerSecond : options.GlobalSpeedLimitBytesPerSecond;
            await ThrottleAsync(read, limit, ct);
            await file.WriteAsync(buffer.AsMemory(0, read), ct);
            segment.Downloaded += read;
            item.RefreshDownloadedBytes();
            onProgress?.Invoke(item);
            if (segment.IsComplete) break;
        }
        await file.FlushAsync(ct);

        if (segment.End >= 0 && !segment.IsComplete)
            throw new IOException("Connection closed before the segment finished.");
    }

    public static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 1; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }
}
