using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SSDM.Core;

/// <summary>JSON persistence in AppData/SSDM, or beside the EXE in portable mode.</summary>
public sealed class Storage
{
    public string DataDirectory { get; }
    public bool PortableMode { get; }

    public Storage(string? overrideDirectory = null)
    {
        if (overrideDirectory is not null)
        {
            DataDirectory = overrideDirectory;
            PortableMode = false;
        }
        else
        {
            var exeDir = AppContext.BaseDirectory;
            PortableMode = File.Exists(Path.Combine(exeDir, "portable.txt")) ||
                           File.Exists(Path.Combine(exeDir, "portable.flag"));
            DataDirectory = PortableMode
                ? Path.Combine(exeDir, "SSDM-Data")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SSDM");
        }
        Directory.CreateDirectory(DataDirectory);
    }

    private string PathFor(string name) => Path.Combine(DataDirectory, name);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public T Load<T>(string name, Func<T> fallback)
    {
        try
        {
            var path = PathFor(name);
            if (!File.Exists(path)) return fallback();
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions) ?? fallback();
        }
        catch { return fallback(); }
    }

    public void Save<T>(string name, T value)
    {
        try
        {
            var path = PathFor(name);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(value, JsonOptions));
            File.Move(temp, path, overwrite: true);
        }
        catch { /* persistence must never crash a download */ }
    }

    public AppSettings LoadSettings() => Load("settings.json", () => new AppSettings());
    public void SaveSettings(AppSettings settings) => Save("settings.json", settings);
    public List<DownloadItem> LoadDownloads() => Load("downloads.json", () => new List<DownloadItem>());
    public void SaveDownloads(IEnumerable<DownloadItem> items) => Save("downloads.json", items.ToList());
    public List<DownloadQueue> LoadQueues() => Load("queues.json", () => new List<DownloadQueue>());
    public void SaveQueues(IEnumerable<DownloadQueue> queues) => Save("queues.json", queues.ToList());
}

/// <summary>Batch URL list parsing with numbered pattern expansion, e.g. file[01-10].zip.</summary>
public static class BatchUrls
{
    private static readonly Regex PatternRegex = new(@"\[(\d+)-(\d+)\]", RegexOptions.Compiled);

    public static List<string> Expand(string text)
    {
        var results = new List<string>();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            results.AddRange(ExpandLine(line));
        }
        return results;
    }

    public static List<string> ExpandLine(string line)
    {
        var match = PatternRegex.Match(line);
        if (!match.Success) return new List<string> { line };
        var startText = match.Groups[1].Value;
        var start = int.Parse(startText);
        var end = int.Parse(match.Groups[2].Value);
        if (end < start || end - start > 999) return new List<string> { line };
        var width = startText.Length;
        var results = new List<string>();
        for (int i = start; i <= end; i++)
        {
            var number = i.ToString().PadLeft(width, '0');
            results.Add(line[..match.Index] + number + line[(match.Index + match.Length)..]);
        }
        return results;
    }
}

/// <summary>Basic site grabber: extracts downloadable links from a page (depth 1).</summary>
public static class SiteGrabber
{
    private static readonly Regex HrefRegex = new(
        @"(?:href|src)\s*=\s*[""']([^""'#]+)[""']", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<string> ExtractLinks(string html, string pageUrl,
        IReadOnlyCollection<string>? extensions = null, bool sameDomainOnly = false)
    {
        var baseUri = new Uri(pageUrl);
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in HrefRegex.Matches(html))
        {
            var href = WebUtility.HtmlDecode(match.Groups[1].Value.Trim());
            if (href.Length == 0 || href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
                href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                href.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!Uri.TryCreate(baseUri, href, out var uri)) continue;
            if (uri.Scheme is not ("http" or "https")) continue;
            if (sameDomainOnly && !uri.Host.Equals(baseUri.Host, StringComparison.OrdinalIgnoreCase)) continue;
            if (extensions is { Count: > 0 })
            {
                var ext = Path.GetExtension(uri.AbsolutePath).TrimStart('.');
                if (!extensions.Any(e => e.TrimStart('.').Equals(ext, StringComparison.OrdinalIgnoreCase)))
                    continue;
            }
            var absolute = uri.AbsoluteUri;
            if (seen.Add(absolute)) found.Add(absolute);
        }
        return found;
    }

    public static async Task<List<string>> GrabAsync(string pageUrl,
        IReadOnlyCollection<string>? extensions, bool sameDomainOnly, CancellationToken ct = default)
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SSDM/1.0 (SS Download Manager)");
        var html = await http.GetStringAsync(pageUrl, ct);
        return ExtractLinks(html, pageUrl, extensions, sameDomainOnly);
    }
}

/// <summary>
/// Localhost-only listener for the browser extension.
/// POST /add  {"url":"...","filename":"...","referer":"...","cookies":"..."}
/// GET  /ping -> {"app":"SSDM","version":"1.0.0"}
/// Binds 127.0.0.1 only; nothing is exposed to the network.
/// </summary>
public sealed class BrowserListener : IDisposable
{
    public const int Port = 48765;

    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    public event Action<BrowserDownloadRequest>? DownloadRequested;
    public bool IsRunning { get; private set; }

    public sealed record BrowserDownloadRequest(string Url, string? FileName, string? Referer, string? Cookies);

    public void Start()
    {
        if (IsRunning) return;
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        IsRunning = true;
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(context), ct);
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        var request = context.Request;
        var response = context.Response;
        // The extension runs on a chrome-extension:// origin.
        response.Headers["Access-Control-Allow-Origin"] = "*";
        response.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
        response.Headers["Access-Control-Allow-Headers"] = "Content-Type";
        try
        {
            if (request.HttpMethod == "OPTIONS")
            {
                response.StatusCode = 204;
                return;
            }
            var path = request.Url?.AbsolutePath ?? "/";
            if (request.HttpMethod == "GET" && path == "/ping")
            {
                await WriteJsonAsync(response, 200, "{\"app\":\"SSDM\",\"version\":\"1.0.0\"}");
                return;
            }
            if (request.HttpMethod == "POST" && path == "/add")
            {
                using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
                var body = await reader.ReadToEndAsync();
                BrowserDownloadRequest? parsed;
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    var root = doc.RootElement;
                    var url = root.TryGetProperty("url", out var u) ? u.GetString() : null;
                    if (string.IsNullOrWhiteSpace(url) ||
                        !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                        uri.Scheme is not ("http" or "https"))
                    {
                        await WriteJsonAsync(response, 400, "{\"ok\":false,\"error\":\"invalid url\"}");
                        return;
                    }
                    string? Get(string name) =>
                        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                            ? v.GetString() : null;
                    parsed = new BrowserDownloadRequest(url, Get("filename"), Get("referer"), Get("cookies"));
                }
                catch (JsonException)
                {
                    await WriteJsonAsync(response, 400, "{\"ok\":false,\"error\":\"invalid json\"}");
                    return;
                }
                DownloadRequested?.Invoke(parsed);
                await WriteJsonAsync(response, 200, "{\"ok\":true}");
                return;
            }
            await WriteJsonAsync(response, 404, "{\"ok\":false,\"error\":\"not found\"}");
        }
        catch
        {
            try { response.StatusCode = 500; } catch { /* ignore */ }
        }
        finally
        {
            try { response.Close(); } catch { /* ignore */ }
        }
    }

    private static async Task WriteJsonAsync(HttpListenerResponse response, int status, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        response.StatusCode = status;
        response.ContentType = "application/json";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { /* ignore */ }
        IsRunning = false;
    }
}
