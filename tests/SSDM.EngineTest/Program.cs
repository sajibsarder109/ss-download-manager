using System.Net;
using System.Security.Cryptography;
using System.Text;
using SSDM.Core;

// SSDM automated checks: batch expansion, site grabber, HLS parsing,
// segmented Range download, pause/resume with persisted segment state,
// and the browser-extension localhost listener end to end.

var failures = 0;
void Check(string name, bool condition, string detail = "")
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? " — " + detail : "")}");
    if (!condition) failures++;
}

// ---- Batch pattern expansion ----
var batch = BatchUrls.Expand("https://x.test/file[01-03].zip\nhttps://x.test/plain.pdf\n");
Check("batch pattern expansion", batch.Count == 4 && batch[0].EndsWith("file01.zip") && batch[2].EndsWith("file03.zip"),
    string.Join(", ", batch));

// ---- Site grabber extraction ----
var html = """
    <html><body>
      <a href="/files/a.zip">a</a>
      <a href="https://cdn.other.test/b.mp4">b</a>
      <a href="/page2.html">page</a>
      <a href="javascript:void(0)">x</a>
      <img src="/img/c.png">
    </body></html>
    """;
var grabbed = SiteGrabber.ExtractLinks(html, "https://example.test/index.html",
    new[] { "zip", "mp4" }, sameDomainOnly: true);
Check("site grabber same-domain + extension filter",
    grabbed.Count == 1 && grabbed[0] == "https://example.test/files/a.zip",
    string.Join(", ", grabbed));

// ---- HLS playlist parsing ----
var master = """
    #EXTM3U
    #EXT-X-STREAM-INF:BANDWIDTH=800000,RESOLUTION=640x360
    low/index.m3u8
    #EXT-X-STREAM-INF:BANDWIDTH=2500000,RESOLUTION=1280x720
    hi/index.m3u8
    """;
var variants = Hls.ParseMasterPlaylist(master, "https://cdn.test/live/master.m3u8");
Check("HLS master playlist variants",
    variants.Count == 2 && variants[0].Label.Contains("1280x720") &&
    variants[0].Url == "https://cdn.test/live/hi/index.m3u8",
    string.Join(", ", variants.Select(v => v.Label)));
var media = Hls.ParseMediaPlaylist("#EXTM3U\n#EXTINF:6,\nseg1.ts\n#EXTINF:6,\nseg2.ts\n",
    "https://cdn.test/live/hi/index.m3u8");
Check("HLS media playlist segments", media.Count == 2 && media[1].EndsWith("/hi/seg2.ts"));

// ---- Public Range-capable test file ----
// NOTE: this workspace blocks .NET loopback TCP, so the engine is tested
// against a public file server with Range support (GitHub release asset),
// and the localhost listener is exercised via curl (which can reach it).
var fileUrl = "https://github.com/BurntSushi/ripgrep/releases/download/14.1.1/ripgrep-14.1.1-x86_64-pc-windows-msvc.zip";
const long expectedSize = 2058893;

string segmentedSha = "";
var workDir = Path.Combine(Path.GetTempPath(), "ssdm-test-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(workDir);

string ShaOf(string path) =>
    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

// ---- Segmented download ----
{
    var item = new DownloadItem
    {
        Url = fileUrl, FileName = "ripgrep.zip",
        SaveDirectory = Path.Combine(workDir, "segmented")
    };
    var engine = new DownloadEngine();
    await engine.DownloadAsync(item,
        new DownloadEngine.EngineOptions { MaxConnections = 8, UseProxy = true, UseSystemProxy = true }, null, CancellationToken.None);
    Check("segmented download completes", item.Status == DownloadStatus.Completed,
        $"{item.Segments.Count} segments");
    Check("segmented download size matches", new FileInfo(item.FinalFilePath).Length == expectedSize);
    segmentedSha = ShaOf(item.FinalFilePath);
}

// ---- Pause / resume with persisted segment state ----
{
    var dir = Path.Combine(workDir, "resume");
    var item = new DownloadItem { Url = fileUrl, FileName = "ripgrep.zip", SaveDirectory = dir };
    var engine = new DownloadEngine();
    using var cts = new CancellationTokenSource();
    var download = engine.DownloadAsync(item,
        new DownloadEngine.EngineOptions { MaxConnections = 4, UseProxy = true, UseSystemProxy = true, GlobalSpeedLimitBytesPerSecond = 256 * 1024 }, null, cts.Token);
    // Wait until some bytes landed, then pause.
    for (int i = 0; i < 400 && item.DownloadedBytes < 256 * 1024; i++)
        await Task.Delay(50);
    cts.Cancel();
    try { await download; } catch (OperationCanceledException) { }
    var pausedBytes = item.Segments.Sum(s => s.Downloaded);
    Check("pause keeps partial progress", pausedBytes > 0 && pausedBytes < expectedSize,
        $"{pausedBytes} of {expectedSize} bytes");

    // Simulate app restart: serialize + deserialize the item (segment map).
    var json = System.Text.Json.JsonSerializer.Serialize(item);
    var restored = System.Text.Json.JsonSerializer.Deserialize<DownloadItem>(json)!;
    restored.RefreshDownloadedBytes();
    Check("segment state survives serialization",
        restored.Segments.Sum(s => s.Downloaded) == pausedBytes);

    await engine.DownloadAsync(restored,
        new DownloadEngine.EngineOptions { MaxConnections = 4, UseProxy = true, UseSystemProxy = true }, null, CancellationToken.None);
    Check("resume completes after restart", restored.Status == DownloadStatus.Completed);
    Check("resumed file SHA-256 matches segmented download", ShaOf(restored.FinalFilePath) == segmentedSha);
}

// ---- Browser listener end to end ----
{
    var storageDir = Path.Combine(workDir, "appdata");
    var manager = new DownloadManager(new Storage(storageDir));
    manager.Settings.DefaultDownloadFolder = Path.Combine(workDir, "browser");
    manager.Settings.UseProxy = true;
    manager.Settings.UseSystemProxy = true;
    using var browserListener = new BrowserListener();
    var received = new TaskCompletionSource<BrowserListener.BrowserDownloadRequest>();
    browserListener.DownloadRequested += request =>
    {
        received.TrySetResult(request);
        manager.AddDownload(request.Url, request.FileName, startNow: true,
            referer: request.Referer, cookies: request.Cookies);
    };
    browserListener.Start();

    using var http = new HttpClient();
    string Curl(params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("curl")
        {
            RedirectStandardOutput = true, UseShellExecute = false
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output;
    }

    var ping = Curl("-s", $"http://127.0.0.1:{BrowserListener.Port}/ping");
    Check("listener /ping responds", ping.Contains("SSDM"), ping.Trim());

    var post = Curl("-s", "-o", "/dev/null", "-w", "%{http_code}",
        "-X", "POST", "-H", "Content-Type: application/json",
        "-d", $"{{\"url\":\"{fileUrl}\",\"filename\":\"from-browser.zip\",\"referer\":\"https://example.test/page\"}}",
        $"http://127.0.0.1:{BrowserListener.Port}/add");
    Check("listener POST /add accepted", post.Trim() == "200", post.Trim());
    var request = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
    Check("listener delivered request", request.FileName == "from-browser.zip");

    for (int i = 0; i < 600 && manager.Downloads.All(d => d.Status != DownloadStatus.Completed); i++)
        await Task.Delay(100);
    var item = manager.Downloads.FirstOrDefault();
    Check("browser download completes", item?.Status == DownloadStatus.Completed,
        item?.Status.ToString() ?? "no item");
    if (item is not null && File.Exists(item.FinalFilePath))
        Check("browser download SHA-256 matches", ShaOf(item.FinalFilePath) == segmentedSha);

    var bad = Curl("-s", "-o", "/dev/null", "-w", "%{http_code}",
        "-X", "POST", "-H", "Content-Type: application/json",
        "-d", "{\"url\":\"file:///etc/passwd\"}",
        $"http://127.0.0.1:{BrowserListener.Port}/add");
    Check("listener rejects non-http URL", bad.Trim() == "400", bad.Trim());
}

try { Directory.Delete(workDir, recursive: true); } catch { }

Console.WriteLine(failures == 0 ? "\nALL TESTS PASSED" : $"\n{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;
