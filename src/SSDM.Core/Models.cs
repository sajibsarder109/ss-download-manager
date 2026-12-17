using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace SSDM.Core;

public enum DownloadStatus
{
    Queued,
    Connecting,
    Downloading,
    Paused,
    Completed,
    Error,
    Cancelled
}

public enum DownloadCategory
{
    All,
    Compressed,
    Documents,
    Music,
    Programs,
    Video,
    Finished,
    Unfinished
}

public static class Categories
{
    private static readonly Dictionary<string, DownloadCategory> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".zip"] = DownloadCategory.Compressed, [".rar"] = DownloadCategory.Compressed,
        [".7z"] = DownloadCategory.Compressed, [".tar"] = DownloadCategory.Compressed,
        [".gz"] = DownloadCategory.Compressed, [".bz2"] = DownloadCategory.Compressed,
        [".xz"] = DownloadCategory.Compressed, [".iso"] = DownloadCategory.Compressed,
        [".pdf"] = DownloadCategory.Documents, [".doc"] = DownloadCategory.Documents,
        [".docx"] = DownloadCategory.Documents, [".xls"] = DownloadCategory.Documents,
        [".xlsx"] = DownloadCategory.Documents, [".ppt"] = DownloadCategory.Documents,
        [".pptx"] = DownloadCategory.Documents, [".txt"] = DownloadCategory.Documents,
        [".epub"] = DownloadCategory.Documents, [".csv"] = DownloadCategory.Documents,
        [".mp3"] = DownloadCategory.Music, [".wav"] = DownloadCategory.Music,
        [".flac"] = DownloadCategory.Music, [".ogg"] = DownloadCategory.Music,
        [".m4a"] = DownloadCategory.Music, [".aac"] = DownloadCategory.Music,
        [".exe"] = DownloadCategory.Programs, [".msi"] = DownloadCategory.Programs,
        [".apk"] = DownloadCategory.Programs, [".dmg"] = DownloadCategory.Programs,
        [".deb"] = DownloadCategory.Programs, [".appimage"] = DownloadCategory.Programs,
        [".mp4"] = DownloadCategory.Video, [".mkv"] = DownloadCategory.Video,
        [".avi"] = DownloadCategory.Video, [".mov"] = DownloadCategory.Video,
        [".webm"] = DownloadCategory.Video, [".flv"] = DownloadCategory.Video,
        [".wmv"] = DownloadCategory.Video, [".m4v"] = DownloadCategory.Video,
    };

    public static DownloadCategory ForFileName(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return ext.Length > 0 && ByExtension.TryGetValue(ext, out var cat) ? cat : DownloadCategory.All;
    }

    public static bool Matches(DownloadCategory filter, DownloadItem item) => filter switch
    {
        DownloadCategory.All => true,
        DownloadCategory.Finished => item.Status == DownloadStatus.Completed,
        DownloadCategory.Unfinished => item.Status != DownloadStatus.Completed,
        _ => item.Category == filter
    };
}

public sealed class DownloadSegment
{
    public long Start { get; set; }
    public long End { get; set; } // inclusive; -1 when total size unknown
    public long Downloaded { get; set; }
    [JsonIgnore] public long Length => End >= Start ? End - Start + 1 : 0;
    [JsonIgnore] public bool IsComplete => End >= 0 && Downloaded >= Length;
}

public sealed class DownloadItem : INotifyPropertyChanged
{
    private string _fileName = "";
    private DownloadStatus _status = DownloadStatus.Queued;
    private long _totalBytes = -1;
    private long _downloadedBytes;
    private double _speedBytesPerSecond;
    private string? _errorMessage;
    private DateTimeOffset? _lastTryDate;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Url { get; set; } = "";
    public string? Referer { get; set; }
    public string? Cookies { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public Guid QueueId { get; set; }
    public int QueueOrder { get; set; }
    public long SpeedLimitBytesPerSecond { get; set; } // 0 = unlimited
    public string? ExpectedSha256 { get; set; }
    public string? ComputedSha256 { get; set; }
    public string SaveDirectory { get; set; } = "";
    public DateTimeOffset AddedDate { get; set; } = DateTimeOffset.Now;
    public bool SupportsRange { get; set; }
    public List<DownloadSegment> Segments { get; set; } = new();

    public string FileName
    {
        get => _fileName;
        set { if (Set(ref _fileName, value)) { OnPropertyChanged(nameof(Category)); } }
    }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DownloadStatus Status
    {
        get => _status;
        set { if (Set(ref _status, value)) { OnPropertyChanged(nameof(StatusText)); OnPropertyChanged(nameof(IsActive)); } }
    }

    public long TotalBytes
    {
        get => _totalBytes;
        set { if (Set(ref _totalBytes, value)) { OnPropertyChanged(nameof(SizeText)); OnPropertyChanged(nameof(ProgressPercent)); } }
    }

    [JsonIgnore]
    public long DownloadedBytes
    {
        get => _downloadedBytes;
        set
        {
            if (Set(ref _downloadedBytes, value))
            {
                OnPropertyChanged(nameof(ProgressPercent));
                OnPropertyChanged(nameof(ProgressText));
                OnPropertyChanged(nameof(TimeLeftText));
            }
        }
    }

    [JsonIgnore]
    public double SpeedBytesPerSecond
    {
        get => _speedBytesPerSecond;
        set { if (Set(ref _speedBytesPerSecond, value)) { OnPropertyChanged(nameof(SpeedText)); OnPropertyChanged(nameof(TimeLeftText)); } }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        set { if (Set(ref _errorMessage, value)) OnPropertyChanged(nameof(StatusText)); }
    }

    public DateTimeOffset? LastTryDate
    {
        get => _lastTryDate;
        set { if (Set(ref _lastTryDate, value)) OnPropertyChanged(nameof(LastTryText)); }
    }

    [JsonIgnore] public DownloadCategory Category => Categories.ForFileName(FileName);
    [JsonIgnore] public bool IsActive => Status is DownloadStatus.Downloading or DownloadStatus.Connecting;
    [JsonIgnore] public string PartFilePath => Path.Combine(SaveDirectory, FileName + ".ssdm.part");
    [JsonIgnore] public string FinalFilePath => Path.Combine(SaveDirectory, FileName);

    [JsonIgnore]
    public double ProgressPercent =>
        TotalBytes > 0 ? Math.Clamp(DownloadedBytes * 100.0 / TotalBytes, 0, 100)
        : Status == DownloadStatus.Completed ? 100 : 0;

    [JsonIgnore] public string SizeText => TotalBytes >= 0 ? Format.Bytes(TotalBytes) : "Unknown";
    [JsonIgnore] public string ProgressText => TotalBytes > 0
        ? $"{Format.Bytes(DownloadedBytes)} / {Format.Bytes(TotalBytes)}  ({ProgressPercent:0.0}%)"
        : Format.Bytes(DownloadedBytes);
    [JsonIgnore] public string SpeedText => IsActive && SpeedBytesPerSecond > 0 ? Format.Bytes((long)SpeedBytesPerSecond) + "/s" : "-";

    [JsonIgnore]
    public string TimeLeftText
    {
        get
        {
            if (Status == DownloadStatus.Completed) return "-";
            if (!IsActive || SpeedBytesPerSecond <= 0 || TotalBytes <= 0) return "-";
            var remaining = TotalBytes - DownloadedBytes;
            if (remaining <= 0) return "0s";
            return Format.Duration(TimeSpan.FromSeconds(remaining / SpeedBytesPerSecond));
        }
    }

    [JsonIgnore]
    public string StatusText => Status switch
    {
        DownloadStatus.Queued => "Queued",
        DownloadStatus.Connecting => "Connecting…",
        DownloadStatus.Downloading => $"Downloading {ProgressPercent:0.0}%",
        DownloadStatus.Paused => "Paused",
        DownloadStatus.Completed => "Complete",
        DownloadStatus.Error => string.IsNullOrEmpty(ErrorMessage) ? "Error" : $"Error: {ErrorMessage}",
        DownloadStatus.Cancelled => "Cancelled",
        _ => Status.ToString()
    };

    [JsonIgnore]
    public string LastTryText => LastTryDate?.LocalDateTime.ToString("yyyy-MM-dd HH:mm") ?? "-";

    public void RefreshDownloadedBytes() =>
        DownloadedBytes = Segments.Sum(s => s.Downloaded);

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    public void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class AppSettings
{
    public string DefaultDownloadFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "SSDM");
    public int MaxConnectionsPerDownload { get; set; } = 8;
    public int MaxConcurrentDownloads { get; set; } = 3;
    public bool MonitorClipboard { get; set; } = true;
    public bool BrowserIntegrationEnabled { get; set; } = true;
    /// <summary>When true, downloads sent from the browser extension start immediately;
    /// when false, the Add URL dialog is shown first.</summary>
    public bool StartBrowserDownloadsImmediately { get; set; } = true;
    public long GlobalSpeedLimitBytesPerSecond { get; set; } // 0 = unlimited
    public bool UseProxy { get; set; }
    public bool UseSystemProxy { get; set; } = true;
    public string? ProxyHost { get; set; }
    public int ProxyPort { get; set; } = 8080;
    public string? ProxyUsername { get; set; }
    public string? ProxyPassword { get; set; }
    public string? TemporaryFolder { get; set; }
    public string? VirusScanCommand { get; set; } // use {file} placeholder
    public bool ShowCompleteDialog { get; set; } = true;
    public bool PlayCompleteSound { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool StartMinimized { get; set; }
    public bool StartWithWindows { get; set; }
    public string Language { get; set; } = "en"; // en | bn
    public string? UpdateCheckUrl { get; set; }
    public List<CustomCategory> CustomCategories { get; set; } = new();
    public string Theme { get; set; } = "System"; // System | Light | Dark
    public string CaptureExcludedExtensions { get; set; } = ""; // comma separated
    public string CaptureExcludedDomains { get; set; } = ""; // comma separated
    public long CaptureMinimumSizeBytes { get; set; }
    public bool QuietMode { get; set; }
    public bool ShowVideoButton { get; set; } = true;
    public long TotalDownloadedBytesLifetime { get; set; }
}

public static class Format
{
    public static string Bytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes} B" : $"{value:0.00} {units[unit]}";
    }

    public static string Duration(TimeSpan span)
    {
        if (span.TotalDays >= 1) return $"{(int)span.TotalDays}d {span.Hours}h";
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours}h {span.Minutes}m";
        if (span.TotalMinutes >= 1) return $"{span.Minutes}m {span.Seconds}s";
        return $"{Math.Max(0, span.Seconds)}s";
    }

    public static string FileNameFromUrl(string url)
    {
        try
        {
            var uri = new Uri(url);
            var name = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
            if (!string.IsNullOrWhiteSpace(name)) return SanitizeFileName(name);
        }
        catch { /* fall through */ }
        return "download.bin";
    }

    public static string SanitizeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.');
        return name.Length == 0 ? "download.bin" : name;
    }
}

public sealed class DownloadQueue
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Main Queue";
    public bool IsRunning { get; set; } = true;
    public DateTimeOffset? ScheduledStart { get; set; }
    public bool ShutdownWhenDone { get; set; }
    public bool ExitWhenDone { get; set; }
}

public sealed class CustomCategory
{
    public string Name { get; set; } = "";
    public string Extensions { get; set; } = ""; // comma separated, e.g. "zip, rar"
    public string? SaveFolder { get; set; }

    public bool Matches(string fileName)
    {
        var ext = Path.GetExtension(fileName).TrimStart('.');
        if (ext.Length == 0) return false;
        return Extensions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(e => e.TrimStart('.').Equals(ext, StringComparison.OrdinalIgnoreCase));
    }
}
