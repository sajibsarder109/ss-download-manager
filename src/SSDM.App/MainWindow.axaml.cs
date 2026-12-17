using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SSDM.Core;

namespace SSDM.App;

public partial class MainWindow : Window
{
    private readonly DownloadManager _manager = new();
    private readonly ObservableCollection<DownloadItem> _visible = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private BrowserListener? _listener;
    private TrayIcon? _trayIcon;
    private string _selectedCategory = "All Downloads";
    private string? _lastClipboardText;
    private bool _reallyExit;
    private bool _clipboardPromptOpen;

    private static readonly (string Name, DownloadCategory Category)[] BuiltInCategories =
    {
        ("All Downloads", DownloadCategory.All),
        ("Compressed", DownloadCategory.Compressed),
        ("Documents", DownloadCategory.Documents),
        ("Music", DownloadCategory.Music),
        ("Programs", DownloadCategory.Programs),
        ("Video", DownloadCategory.Video),
        ("Finished", DownloadCategory.Finished),
        ("Unfinished", DownloadCategory.Unfinished)
    };

    public MainWindow()
    {
        InitializeComponent();
        Strings.Language = _manager.Settings.Language;
        App.ApplyTheme(_manager.Settings.Theme);
        DownloadList.ItemsSource = _visible;
        RefreshCategories();
        RefreshVisible();
        WireEvents();
        SetupTray();
        StartListenerIfEnabled();
        ApplyStartWithWindows();

        _timer.Tick += (_, _) => OnTick();
        _timer.Start();

        if (_manager.Settings.StartMinimized)
            WindowState = WindowState.Minimized;
    }

    private DownloadItem? Selected => DownloadList.SelectedItem as DownloadItem;

    private void WireEvents()
    {
        BtnAdd.Click += async (_, _) => await AddUrlFlowAsync();
        MenuAddUrl.Click += async (_, _) => await AddUrlFlowAsync();
        MenuBatch.Click += async (_, _) => await BatchFlowAsync();
        MenuGrabber.Click += async (_, _) => await GrabberFlowAsync();
        MenuImport.Click += async (_, _) => await ImportFlowAsync();
        MenuExport.Click += async (_, _) => await ExportFlowAsync();
        MenuExit.Click += (_, _) => { _reallyExit = true; Close(); };

        BtnResume.Click += (_, _) => { if (Selected is { } i) _manager.ResumeItem(i); };
        MenuResume.Click += (_, _) => { if (Selected is { } i) _manager.ResumeItem(i); };
        CtxResume.Click += (_, _) => { if (Selected is { } i) _manager.ResumeItem(i); };
        BtnPause.Click += (_, _) => { if (Selected is { } i) _manager.PauseItem(i); };
        MenuPause.Click += (_, _) => { if (Selected is { } i) _manager.PauseItem(i); };
        CtxPause.Click += (_, _) => { if (Selected is { } i) _manager.PauseItem(i); };
        MenuResumeAll.Click += (_, _) => _manager.ResumeAll();
        MenuPauseAll.Click += (_, _) => _manager.PauseAll();
        BtnDelete.Click += async (_, _) => await DeleteFlowAsync();
        MenuMoveUp.Click += (_, _) => { if (Selected is { } i) { _manager.MoveInQueue(i, -1); RefreshVisible(); } };
        MenuMoveDown.Click += (_, _) => { if (Selected is { } i) { _manager.MoveInQueue(i, 1); RefreshVisible(); } };
        MenuProperties.Click += async (_, _) => { if (Selected is { } i) await PropertiesDialog.ShowAsync(this, i); };
        CtxProperties.Click += async (_, _) => { if (Selected is { } i) await PropertiesDialog.ShowAsync(this, i); };
        MenuRedownload.Click += (_, _) => Redownload();
        MenuRefreshAddress.Click += async (_, _) => await RefreshAddressFlowAsync();

        MenuQueues.Click += async (_, _) => await QueuesDialog.ShowAsync(this, _manager);
        MenuStartQueue.Click += (_, _) => _manager.StartQueue(_manager.DefaultQueue);
        MenuStopQueue.Click += (_, _) => _manager.StopQueue(_manager.DefaultQueue);
        BtnOptions.Click += async (_, _) => await OptionsFlowAsync();
        MenuOptions.Click += async (_, _) => await OptionsFlowAsync();
        MenuCategories.Click += async (_, _) =>
        {
            await CategoriesDialog.ShowAsync(this, _manager);
            RefreshCategories();
            RefreshVisible();
        };
        MenuAbout.Click += async (_, _) => await AboutDialog.ShowAsync(this);
        MenuUpdate.Click += async (_, _) => await CheckForUpdatesAsync();

        CtxOpen.Click += (_, _) => { if (Selected is { } i) UiHelpers.OpenPath(i.FinalFilePath); };
        CtxOpenFolder.Click += (_, _) => { if (Selected is { } i) UiHelpers.OpenFolderOf(i.FinalFilePath); };
        CtxRemove.Click += (_, _) => { if (Selected is { } i) { _manager.RemoveItem(i, deleteFile: false); RefreshVisible(); } };
        CtxDeleteFile.Click += async (_, _) => await DeleteFlowAsync(deleteFile: true);

        DownloadList.DoubleTapped += (_, _) =>
        {
            if (Selected is { Status: DownloadStatus.Completed } item)
                UiHelpers.OpenPath(item.FinalFilePath);
        };
        CategoryList.SelectionChanged += (_, _) =>
        {
            if (CategoryList.SelectedItem is string name)
            {
                _selectedCategory = name.Split("  (")[0];
                RefreshVisible();
            }
        };
        SearchBox.TextChanged += (_, _) => RefreshVisible();

        _manager.StateChanged += () => Dispatcher.UIThread.Post(() =>
        {
            RefreshCategories();
            RefreshVisible();
        });
        _manager.DownloadCompleted += item => Dispatcher.UIThread.Post(async () =>
        {
            RefreshCategories();
            RefreshVisible();
            if (_manager.Settings.QuietMode) return;
            if (_manager.Settings.PlayCompleteSound)
            {
                try { Console.Beep(880, 180); } catch { /* no speaker */ }
            }
            if (_manager.Settings.ShowCompleteDialog && IsVisible)
                await CompleteDialog.ShowAsync(this, item);
        });
        _manager.QueueFinished += queue => Dispatcher.UIThread.Post(async () =>
        {
            // Shutdown/exit only happen when the user explicitly enabled them
            // for that queue in Queues & Scheduler (both default off).
            if (queue.ExitWhenDone)
            {
                _reallyExit = true;
                Close();
            }
            else if (OperatingSystem.IsWindows())
            {
                var confirm = await UiHelpers.ConfirmAsync(this, "SSDM — Queue Finished",
                    $"Queue \"{queue.Name}\" finished. Shut down the PC in 60 seconds?");
                if (confirm)
                    Process.Start("shutdown.exe", "/s /t 60 /c \"SSDM queue finished\"");
            }
        });

        Closing += (_, e) =>
        {
            _manager.SaveAll(force: true);
            if (!_reallyExit && _manager.Settings.MinimizeToTray && _trayIcon is not null)
            {
                e.Cancel = true;
                Hide();
            }
        };
    }

    // ---- List / categories -------------------------------------------------

    private void RefreshCategories()
    {
        var items = new List<string>();
        foreach (var (name, category) in BuiltInCategories)
        {
            var count = _manager.Downloads.Count(d => Categories.Matches(category, d));
            items.Add($"{name}  ({count})");
        }
        foreach (var custom in _manager.Settings.CustomCategories)
        {
            var count = _manager.Downloads.Count(d => custom.Matches(d.FileName));
            items.Add($"{custom.Name}  ({count})");
        }
        var selected = CategoryList.SelectedIndex;
        CategoryList.ItemsSource = items;
        CategoryList.SelectedIndex = Math.Clamp(selected < 0 ? 0 : selected, 0, items.Count - 1);
    }

    private void RefreshVisible()
    {
        var search = SearchBox.Text?.Trim() ?? "";
        var builtIn = BuiltInCategories.FirstOrDefault(c => c.Name == _selectedCategory);
        var custom = _manager.Settings.CustomCategories.FirstOrDefault(c => c.Name == _selectedCategory);
        var filtered = _manager.Downloads.Where(item =>
        {
            var inCategory = custom is not null
                ? custom.Matches(item.FileName)
                : Categories.Matches(builtIn.Category, item);
            var inSearch = search.Length == 0 ||
                           item.FileName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                           item.Url.Contains(search, StringComparison.OrdinalIgnoreCase);
            return inCategory && inSearch;
        }).OrderBy(d => d.QueueOrder).ThenBy(d => d.AddedDate).ToList();

        var selectedId = Selected?.Id;
        _visible.Clear();
        foreach (var item in filtered) _visible.Add(item);
        if (selectedId is not null)
            DownloadList.SelectedItem = _visible.FirstOrDefault(d => d.Id == selectedId);
    }

    // ---- Tick: speed, graph, clipboard ------------------------------------

    private int _tickCount;

    private void OnTick()
    {
        _manager.Tick();
        _tickCount++;
        var active = _manager.Downloads.Count(d => d.IsActive);
        var queued = _manager.Downloads.Count(d => d.Status == DownloadStatus.Queued);
        var totalSpeed = _manager.TotalSpeedBytesPerSecond;
        Graph.AddSample(totalSpeed);
        StatusText.Text = active > 0
            ? $"Downloading {active} file(s) at {Format.Bytes((long)totalSpeed)}/s" +
              (queued > 0 ? $"  •  {queued} queued" : "")
            : queued > 0 ? $"{queued} download(s) queued" : "Ready";
        StatsText.Text =
            $"Total downloaded: {Format.Bytes(_manager.Settings.TotalDownloadedBytesLifetime)}" +
            (_manager.Storage.PortableMode ? "  •  Portable mode" : "");

        if (_tickCount % 4 == 0) // clipboard check every ~2s, cheap
            _ = CheckClipboardAsync();
    }

    private async Task CheckClipboardAsync()
    {
        if (!_manager.Settings.MonitorClipboard || _clipboardPromptOpen || !IsVisible) return;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) return;
            var text = await clipboard.TryGetTextAsync();
            if (string.IsNullOrWhiteSpace(text) || text == _lastClipboardText) return;
            _lastClipboardText = text;
            var url = text.Trim();
            if (!IsCapturableUrl(url)) return;
            if (_manager.Downloads.Any(d => d.Url.Equals(url, StringComparison.OrdinalIgnoreCase))) return;

            _clipboardPromptOpen = true;
            try
            {
                var add = await UiHelpers.ConfirmAsync(this, "SSDM — Download Link Detected",
                    $"Download this link with SSDM?\n\n{url}");
                if (add) await AddUrlFlowAsync(url);
            }
            finally { _clipboardPromptOpen = false; }
        }
        catch { /* clipboard access is best-effort */ }
    }

    private bool IsCapturableUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme is not ("http" or "https")) return false;
        if (url.Contains(' ') || url.Contains('\n')) return false;
        var settings = _manager.Settings;
        var ext = Path.GetExtension(uri.AbsolutePath).TrimStart('.');
        var excludedExt = settings.CaptureExcludedExtensions
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (excludedExt.Any(e => e.TrimStart('.').Equals(ext, StringComparison.OrdinalIgnoreCase)))
            return false;
        var excludedDomains = settings.CaptureExcludedDomains
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (excludedDomains.Any(d => uri.Host.Equals(d, StringComparison.OrdinalIgnoreCase) ||
                                     uri.Host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase)))
            return false;
        // Only prompt for links that look like files or streams.
        return ext.Length > 0 || Hls.IsHlsUrl(url);
    }

    // ---- Browser extension listener ---------------------------------------

    private void StartListenerIfEnabled()
    {
        _listener?.Dispose();
        _listener = null;
        if (!_manager.Settings.BrowserIntegrationEnabled) return;
        try
        {
            _listener = new BrowserListener();
            _listener.DownloadRequested += request =>
                Dispatcher.UIThread.Post(async () => await HandleBrowserRequestAsync(request));
            _listener.Start();
        }
        catch
        {
            _listener = null; // port busy: extension simply won't connect
        }
    }

    private async Task HandleBrowserRequestAsync(BrowserListener.BrowserDownloadRequest request)
    {
        if (!IsCapturableUrl(request.Url) &&
            _manager.Settings.CaptureExcludedExtensions.Length + _manager.Settings.CaptureExcludedDomains.Length > 0)
        {
            // Respect capture exclusions even for extension-sent links.
            if (!IsCapturableUrl(request.Url)) return;
        }
        if (_manager.Settings.StartBrowserDownloadsImmediately && !_manager.Settings.QuietMode)
        {
            await AddDownloadWithChecksAsync(request.Url, request.FileName, null, startNow: true,
                queueId: null, referer: request.Referer, cookies: request.Cookies);
        }
        else if (_manager.Settings.StartBrowserDownloadsImmediately)
        {
            _manager.AddDownload(request.Url, request.FileName, startNow: true,
                referer: request.Referer, cookies: request.Cookies);
            RefreshVisible();
        }
        else
        {
            Show();
            Activate();
            await AddUrlFlowAsync(request.Url, request.FileName, request.Referer, request.Cookies);
        }
    }

    // ---- Add flows ----------------------------------------------------------

    private async Task AddUrlFlowAsync(string? url = null, string? fileName = null,
        string? referer = null, string? cookies = null)
    {
        var result = await AddUrlDialog.ShowAsync(this, _manager, url, fileName, referer, cookies);
        if (result is null) return;
        await AddDownloadWithChecksAsync(result.Url, result.FileName, result.Folder, result.StartNow,
            result.QueueId, result.Referer, result.Cookies, result.Username, result.Password,
            result.ExpectedSha256);
    }

    private async Task AddDownloadWithChecksAsync(string url, string? fileName, string? folder,
        bool startNow, Guid? queueId, string? referer = null, string? cookies = null,
        string? username = null, string? password = null, string? expectedSha256 = null)
    {
        url = url.Trim();
        if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
            url.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
        {
            var open = await UiHelpers.ConfirmAsync(this, "SSDM — Torrent Link",
                "Torrent/magnet downloading is planned for a future SSDM version.\n\n" +
                "Open this link with your default torrent client instead?");
            if (open) UiHelpers.OpenPath(url);
            return;
        }
        if (Hls.IsDashUrl(url))
        {
            await UiHelpers.ShowMessageAsync(this, "SSDM — DASH Stream",
                "DASH (.mpd) streaming download is on the SSDM roadmap and not in v1 yet. " +
                "HLS (.m3u8) and direct files work now.");
            return;
        }

        var name = Format.SanitizeFileName(
            string.IsNullOrWhiteSpace(fileName) ? Format.FileNameFromUrl(url) : fileName);
        var saveFolder = string.IsNullOrWhiteSpace(folder)
            ? _manager.Settings.DefaultDownloadFolder : folder;

        if (_manager.IsDuplicate(url, name, saveFolder))
        {
            var choice = await UiHelpers.ConfirmAsync(this, "SSDM — Duplicate Download",
                $"\"{name}\" is already in the list or exists in the save folder.\n\n" +
                "Add it anyway? SSDM will keep both files (the new one gets a numbered name).");
            if (!choice) return;
        }

        _manager.AddDownload(url, name, saveFolder, startNow, queueId, referer, cookies,
            username, password, expectedSha256);
        RefreshCategories();
        RefreshVisible();
    }

    private async Task BatchFlowAsync()
    {
        var text = await BatchDialog.ShowAsync(this);
        if (string.IsNullOrWhiteSpace(text)) return;
        var urls = BatchUrls.Expand(text)
            .Where(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) &&
                        uri.Scheme is "http" or "https")
            .ToList();
        foreach (var url in urls)
            _manager.AddDownload(url, startNow: false);
        _manager.TryStartQueued();
        RefreshCategories();
        RefreshVisible();
        StatusText.Text = $"Added {urls.Count} download(s) from batch list.";
    }

    private async Task GrabberFlowAsync()
    {
        var links = await GrabberDialog.ShowAsync(this);
        if (links is null || links.Count == 0) return;
        foreach (var link in links)
            _manager.AddDownload(link, startNow: false);
        _manager.TryStartQueued();
        RefreshCategories();
        RefreshVisible();
        StatusText.Text = $"Added {links.Count} download(s) from Site Grabber.";
    }

    private async Task DeleteFlowAsync(bool deleteFile = false)
    {
        if (Selected is not { } item) return;
        var confirm = await UiHelpers.ConfirmAsync(this, "SSDM — Delete",
            deleteFile
                ? $"Remove \"{item.FileName}\" from the list and delete the file?"
                : $"Remove \"{item.FileName}\" from the download list?");
        if (!confirm) return;
        _manager.RemoveItem(item, deleteFile);
        RefreshCategories();
        RefreshVisible();
    }

    private void Redownload()
    {
        if (Selected is not { } item) return;
        item.Segments.Clear();
        item.TotalBytes = -1;
        item.DownloadedBytes = 0;
        item.ComputedSha256 = null;
        try
        {
            if (File.Exists(item.PartFilePath)) File.Delete(item.PartFilePath);
        }
        catch { /* ignore */ }
        item.Status = DownloadStatus.Queued;
        _manager.SaveAll(force: true);
        _manager.TryStartQueued();
        RefreshVisible();
    }

    private async Task RefreshAddressFlowAsync()
    {
        if (Selected is not { } item) return;
        var result = await AddUrlDialog.ShowAsync(this, _manager, item.Url, item.FileName,
            item.Referer, item.Cookies);
        if (result is null) return;
        item.Url = result.Url;
        item.Referer = result.Referer;
        item.Cookies = result.Cookies;
        item.Username = result.Username ?? item.Username;
        item.Password = result.Password ?? item.Password;
        item.ErrorMessage = null;
        item.Status = DownloadStatus.Queued;
        _manager.SaveAll(force: true);
        _manager.TryStartQueued();
        RefreshVisible();
    }

    private async Task OptionsFlowAsync()
    {
        var saved = await OptionsDialog.ShowAsync(this, _manager);
        if (!saved) return;
        Strings.Language = _manager.Settings.Language;
        App.ApplyTheme(_manager.Settings.Theme);
        StartListenerIfEnabled();
        ApplyStartWithWindows();
        _manager.TryStartQueued();
        RefreshVisible();
    }

    private async Task ImportFlowAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import URLs (text file, one per line)",
            AllowMultiple = false
        });
        if (files.Count == 0) return;
        var path = files[0].TryGetLocalPath();
        if (path is null) return;
        var count = _manager.ImportUrls(await File.ReadAllTextAsync(path), startNow: true);
        RefreshCategories();
        RefreshVisible();
        StatusText.Text = $"Imported {count} download(s).";
    }

    private async Task ExportFlowAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export download list",
            SuggestedFileName = "ssdm-downloads.txt",
            DefaultExtension = "txt"
        });
        var path = file?.TryGetLocalPath();
        if (path is null) return;
        await File.WriteAllTextAsync(path, _manager.ExportUrls());
        StatusText.Text = $"Exported {_manager.Downloads.Count} download(s) to {path}.";
    }

    private async Task CheckForUpdatesAsync()
    {
        var url = _manager.Settings.UpdateCheckUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            await UiHelpers.ShowMessageAsync(this, "SSDM — Check for Updates",
                "No update server is configured. SSDM never forces updates and never " +
                "interrupts downloads with update prompts.\n\n" +
                "You can set an update-check URL in Options → General.");
            return;
        }
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var latest = (await http.GetStringAsync(url)).Trim();
            await UiHelpers.ShowMessageAsync(this, "SSDM — Check for Updates",
                latest == "1.0.0"
                    ? "You are using the latest version (1.0.0)."
                    : $"Latest version reported by your update server: {latest}\nYou are using 1.0.0.");
        }
        catch (Exception ex)
        {
            await UiHelpers.ShowMessageAsync(this, "SSDM — Check for Updates",
                $"Could not check for updates: {ex.Message}");
        }
    }

    // ---- Tray / Windows integration ----------------------------------------

    private void SetupTray()
    {
        try
        {
            var menu = new NativeMenu();
            var open = new NativeMenuItem("Open SSDM");
            open.Click += (_, _) => { Show(); Activate(); };
            var pauseAll = new NativeMenuItem("Pause All");
            pauseAll.Click += (_, _) => _manager.PauseAll();
            var resumeAll = new NativeMenuItem("Resume All");
            resumeAll.Click += (_, _) => _manager.ResumeAll();
            var exit = new NativeMenuItem("Exit");
            exit.Click += (_, _) => { _reallyExit = true; Close(); };
            menu.Items.Add(open);
            menu.Items.Add(pauseAll);
            menu.Items.Add(resumeAll);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exit);

            _trayIcon = new TrayIcon
            {
                ToolTipText = "SS Download Manager",
                Menu = menu,
                IsVisible = true
            };
            var iconUri = new Uri("avares://SSDM/Assets/ssdm.png");
            using var stream = AssetLoader.Open(iconUri);
            _trayIcon.Icon = new WindowIcon(new Bitmap(stream));
            _trayIcon.Clicked += (_, _) => { Show(); Activate(); };
        }
        catch
        {
            _trayIcon = null;
        }
    }

    private void ApplyStartWithWindows()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null) return;
            if (_manager.Settings.StartWithWindows)
                key.SetValue("SSDM", $"\"{Environment.ProcessPath}\"");
            else
                key.DeleteValue("SSDM", throwOnMissingValue: false);
        }
        catch { /* registry access is best-effort */ }
    }
}
