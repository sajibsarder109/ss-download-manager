using System.Diagnostics;
using System.Net.Http.Headers;

namespace SSDM.Core;

/// <summary>
/// HLS (.m3u8) support: parse master playlists into quality variants,
/// download media segments in order and concatenate into a single .ts file.
/// If ffmpeg is on PATH, remux to .mp4 (stream copy, no re-encode).
/// DASH (.mpd) is not supported in v1 — documented in FEATURES.md.
/// </summary>
public static class Hls
{
    public sealed record Variant(string Url, string Label, long Bandwidth);

    public static bool IsHlsUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);

    public static bool IsDashUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.AbsolutePath.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase);

    public static List<Variant> ParseMasterPlaylist(string playlist, string playlistUrl)
    {
        var variants = new List<Variant>();
        var lines = playlist.Split('\n').Select(l => l.Trim()).ToArray();
        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase)) continue;
            var attrs = lines[i];
            long bandwidth = 0;
            string? resolution = null;
            foreach (var part in attrs.Split(','))
            {
                var kv = part.Split('=', 2);
                if (kv.Length != 2) continue;
                var key = kv[0].Trim().ToUpperInvariant();
                if (key.EndsWith("BANDWIDTH")) long.TryParse(kv[1].Trim(), out bandwidth);
                if (key == "RESOLUTION") resolution = kv[1].Trim();
            }
            // Next non-empty, non-comment line is the variant URL.
            for (int j = i + 1; j < lines.Length; j++)
            {
                if (lines[j].Length == 0 || lines[j].StartsWith('#')) continue;
                var absolute = new Uri(new Uri(playlistUrl), lines[j]).AbsoluteUri;
                var label = resolution is not null
                    ? $"{resolution} ({bandwidth / 1000} kbps)"
                    : $"{bandwidth / 1000} kbps";
                variants.Add(new Variant(absolute, label, bandwidth));
                break;
            }
        }
        return variants.OrderByDescending(v => v.Bandwidth).ToList();
    }

    public static List<string> ParseMediaPlaylist(string playlist, string playlistUrl)
    {
        var segments = new List<string>();
        foreach (var raw in playlist.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            segments.Add(new Uri(new Uri(playlistUrl), line).AbsoluteUri);
        }
        return segments;
    }

    private static HttpClient CreateClient(DownloadItem item)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SSDM/1.0 (SS Download Manager)");
        if (!string.IsNullOrWhiteSpace(item.Referer) &&
            Uri.TryCreate(item.Referer, UriKind.Absolute, out var referer))
            http.DefaultRequestHeaders.Referrer = referer;
        if (!string.IsNullOrWhiteSpace(item.Cookies))
            http.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", item.Cookies);
        if (!string.IsNullOrWhiteSpace(item.Username))
        {
            var credentials = Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes($"{item.Username}:{item.Password ?? ""}"));
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        }
        return http;
    }

    public static async Task<List<Variant>> GetVariantsAsync(DownloadItem item, CancellationToken ct = default)
    {
        using var http = CreateClient(item);
        var playlist = await http.GetStringAsync(item.Url, ct);
        return ParseMasterPlaylist(playlist, item.Url);
    }

    /// <summary>Downloads an HLS stream (highest variant unless item.Url is already a media playlist).</summary>
    public static async Task DownloadAsync(DownloadItem item, Action<DownloadItem>? onProgress, CancellationToken ct)
    {
        Directory.CreateDirectory(item.SaveDirectory);
        item.Status = DownloadStatus.Connecting;
        item.LastTryDate = DateTimeOffset.Now;
        item.ErrorMessage = null;

        using var http = CreateClient(item);
        var playlistUrl = item.Url;
        var playlist = await http.GetStringAsync(playlistUrl, ct);
        var variants = ParseMasterPlaylist(playlist, playlistUrl);
        if (variants.Count > 0)
        {
            playlistUrl = variants[0].Url; // highest quality
            playlist = await http.GetStringAsync(playlistUrl, ct);
        }
        var segmentUrls = ParseMediaPlaylist(playlist, playlistUrl);
        if (segmentUrls.Count == 0)
            throw new IOException("No segments found in the HLS playlist.");

        if (!item.FileName.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) &&
            !item.FileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            item.FileName = Path.GetFileNameWithoutExtension(
                string.IsNullOrWhiteSpace(item.FileName) ? "video" : item.FileName) + ".ts";
        }

        var partPath = Path.Combine(item.SaveDirectory, item.FileName + ".ssdm.part");
        item.Status = DownloadStatus.Downloading;
        item.TotalBytes = -1;
        long written = 0;
        await using (var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
        {
            for (int i = 0; i < segmentUrls.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var bytes = await http.GetByteArrayAsync(segmentUrls[i], ct);
                await output.WriteAsync(bytes, ct);
                written += bytes.Length;
                item.DownloadedBytes = written;
                // Progress approximated by segment count via TotalBytes trick:
                // expose percent through DownloadedBytes/TotalBytes when set below.
                item.TotalBytes = Math.Max(written, written * segmentUrls.Count / (i + 1));
                onProgress?.Invoke(item);
            }
        }

        var finalPath = DownloadEngine.UniquePath(item.FinalFilePath);
        File.Move(partPath, finalPath, overwrite: false);
        item.FileName = Path.GetFileName(finalPath);
        item.TotalBytes = written;
        item.DownloadedBytes = written;

        // Remux .ts -> .mp4 when ffmpeg is available.
        if (finalPath.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) && FfmpegAvailable())
        {
            var mp4Path = DownloadEngine.UniquePath(Path.ChangeExtension(finalPath, ".mp4"));
            if (await TryRemuxAsync(finalPath, mp4Path, ct))
            {
                File.Delete(finalPath);
                item.FileName = Path.GetFileName(mp4Path);
            }
        }

        item.SpeedBytesPerSecond = 0;
        item.Status = DownloadStatus.Completed;
        onProgress?.Invoke(item);
    }

    public static bool FfmpegAvailable()
    {
        try
        {
            var psi = new ProcessStartInfo("ffmpeg", "-version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(psi);
            if (process is null) return false;
            process.WaitForExit(5000);
            return process.ExitCode == 0;
        }
        catch { return false; }
    }

    private static async Task<bool> TryRemuxAsync(string tsPath, string mp4Path, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo("ffmpeg",
                $"-y -i \"{tsPath}\" -c copy -bsf:a aac_adtstoasc \"{mp4Path}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(psi);
            if (process is null) return false;
            await process.WaitForExitAsync(ct);
            return process.ExitCode == 0 && File.Exists(mp4Path) && new FileInfo(mp4Path).Length > 0;
        }
        catch { return false; }
    }
}
