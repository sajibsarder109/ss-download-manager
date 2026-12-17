using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using SSDM.Core;

namespace SSDM.App;

public static class UiHelpers
{
    public static Window Dialog(string title, double width = 520, double height = 0)
    {
        var window = new Window
        {
            Title = title,
            Width = width,
            CanResize = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        if (height > 0) window.Height = height;
        else window.SizeToContent = SizeToContent.Height;
        return window;
    }

    public static TextBlock Label(string text) => new()
    {
        Text = text,
        Margin = new Thickness(0, 8, 0, 2),
        FontWeight = FontWeight.SemiBold
    };

    public static Button Btn(string text, bool primary = false)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(16, 7),
            Margin = new Thickness(4, 0, 0, 0)
        };
        if (primary)
        {
            button.Background = new SolidColorBrush(Color.Parse("#0096AA"));
            button.Foreground = Brushes.White;
        }
        return button;
    }

    public static StackPanel ButtonRow(params Button[] buttons)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        foreach (var b in buttons) panel.Children.Add(b);
        return panel;
    }

    public static async Task ShowMessageAsync(Window owner, string title, string message)
    {
        var window = Dialog(title, 440);
        var ok = Btn("OK", primary: true);
        ok.Click += (_, _) => window.Close();
        window.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                ButtonRow(ok)
            }
        };
        await window.ShowDialog(owner);
    }

    public static async Task<bool> ConfirmAsync(Window owner, string title, string message)
    {
        var window = Dialog(title, 440);
        var result = false;
        var yes = Btn("Yes", primary: true);
        var no = Btn("No");
        yes.Click += (_, _) => { result = true; window.Close(); };
        no.Click += (_, _) => window.Close();
        window.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                ButtonRow(no, yes)
            }
        };
        await window.ShowDialog(owner);
        return result;
    }

    public static async Task<string?> PickFolderAsync(Window owner, string title)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public static void OpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    public static void OpenFolderOf(string filePath)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start("explorer.exe", $"/select,\"{filePath}\"");
            else
                OpenPath(Path.GetDirectoryName(filePath) ?? filePath);
        }
        catch { /* ignore */ }
    }
}

public sealed record AddUrlResult(
    string Url, string FileName, string Folder, bool StartNow, Guid QueueId,
    string? Username, string? Password, string? ExpectedSha256, string? Referer, string? Cookies);

public static class AddUrlDialog
{
    public static async Task<AddUrlResult?> ShowAsync(Window owner, DownloadManager manager,
        string? prefillUrl = null, string? prefillFileName = null,
        string? referer = null, string? cookies = null)
    {
        var window = UiHelpers.Dialog("SSDM — Add Download", 560);
        var urlBox = new TextBox { Text = prefillUrl ?? "", Watermark = "https://example.com/file.zip" };
        var nameBox = new TextBox { Text = prefillFileName ?? "" };
        var folderBox = new TextBox { Text = manager.Settings.DefaultDownloadFolder };
        var userBox = new TextBox { Watermark = "Optional (site login)" };
        var passBox = new TextBox { Watermark = "Optional", PasswordChar = '•' };
        var shaBox = new TextBox { Watermark = "Optional — verify after download" };
        var queueBox = new ComboBox
        {
            ItemsSource = manager.Queues.Select(q => q.Name).ToList(),
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var qualityBox = new ComboBox { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch };
        var qualityLabel = UiHelpers.Label("Video quality (HLS stream)");
        qualityLabel.IsVisible = false;
        var variants = new List<Hls.Variant>();

        void RefreshName()
        {
            var url = urlBox.Text?.Trim() ?? "";
            if (url.Length > 0 && string.IsNullOrWhiteSpace(prefillFileName))
                nameBox.Text = Format.FileNameFromUrl(url);
        }
        RefreshName();

        async Task RefreshQualities()
        {
            var url = urlBox.Text?.Trim() ?? "";
            qualityBox.IsVisible = qualityLabel.IsVisible = false;
            variants = new List<Hls.Variant>();
            if (!Hls.IsHlsUrl(url)) return;
            try
            {
                var probe = new DownloadItem { Url = url, Referer = referer, Cookies = cookies };
                variants = await Hls.GetVariantsAsync(probe);
                if (variants.Count > 0)
                {
                    qualityBox.ItemsSource = variants.Select(v => v.Label).ToList();
                    qualityBox.SelectedIndex = 0;
                    qualityBox.IsVisible = qualityLabel.IsVisible = true;
                }
            }
            catch { /* quality list is best-effort */ }
        }
        urlBox.LostFocus += async (_, _) => { RefreshName(); await RefreshQualities(); };
        _ = RefreshQualities();

        var browse = UiHelpers.Btn("Browse…");
        browse.Click += async (_, _) =>
        {
            var folder = await UiHelpers.PickFolderAsync(window, "Save to folder");
            if (folder is not null) folderBox.Text = folder;
        };
        var folderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        folderRow.Children.Add(folderBox);
        Grid.SetColumn(browse, 1);
        folderRow.Children.Add(browse);

        AddUrlResult? result = null;
        void Finish(bool startNow)
        {
            var url = urlBox.Text?.Trim() ?? "";
            if (url.Length == 0) return;
            if (variants.Count > 0 && qualityBox.SelectedIndex >= 0)
                url = variants[qualityBox.SelectedIndex].Url;
            var queue = manager.Queues[Math.Max(0, queueBox.SelectedIndex)];
            result = new AddUrlResult(
                url,
                string.IsNullOrWhiteSpace(nameBox.Text) ? Format.FileNameFromUrl(url) : nameBox.Text.Trim(),
                string.IsNullOrWhiteSpace(folderBox.Text) ? manager.Settings.DefaultDownloadFolder : folderBox.Text.Trim(),
                startNow, queue.Id,
                string.IsNullOrWhiteSpace(userBox.Text) ? null : userBox.Text.Trim(),
                string.IsNullOrEmpty(passBox.Text) ? null : passBox.Text,
                string.IsNullOrWhiteSpace(shaBox.Text) ? null : shaBox.Text.Trim(),
                referer, cookies);
            window.Close();
        }

        var start = UiHelpers.Btn(Strings.T("StartDownload"), primary: true);
        var later = UiHelpers.Btn(Strings.T("DownloadLater"));
        var cancel = UiHelpers.Btn(Strings.T("Cancel"));
        start.Click += (_, _) => Finish(true);
        later.Click += (_, _) => Finish(false);
        cancel.Click += (_, _) => window.Close();

        window.Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(18),
                Children =
                {
                    UiHelpers.Label("URL"), urlBox,
                    qualityLabel, qualityBox,
                    UiHelpers.Label(Strings.T("FileName")), nameBox,
                    UiHelpers.Label("Save to folder"), folderRow,
                    UiHelpers.Label("Queue"), queueBox,
                    UiHelpers.Label("Username (optional)"), userBox,
                    UiHelpers.Label("Password (optional)"), passBox,
                    UiHelpers.Label("Expected SHA-256 (optional)"), shaBox,
                    UiHelpers.ButtonRow(cancel, later, start)
                }
            }
        };
        await window.ShowDialog(owner);
        return result;
    }
}

public static class BatchDialog
{
    public static async Task<string?> ShowAsync(Window owner)
    {
        var window = UiHelpers.Dialog("SSDM — Batch Download", 560, 420);
        var text = new TextBox
        {
            AcceptsReturn = true,
            Watermark = "One URL per line.\nNumbered patterns work too:\nhttps://example.com/file[01-10].zip",
            Height = 260
        };
        string? result = null;
        var add = UiHelpers.Btn("Add All", primary: true);
        var cancel = UiHelpers.Btn(Strings.T("Cancel"));
        add.Click += (_, _) => { result = text.Text; window.Close(); };
        cancel.Click += (_, _) => window.Close();
        window.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                UiHelpers.Label("URLs (one per line)"), text,
                UiHelpers.ButtonRow(cancel, add)
            }
        };
        await window.ShowDialog(owner);
        return result;
    }
}

public static class GrabberDialog
{
    public static async Task<List<string>?> ShowAsync(Window owner)
    {
        var window = UiHelpers.Dialog("SSDM — Site Grabber", 640, 560);
        var urlBox = new TextBox { Watermark = "https://example.com/page.html" };
        var extBox = new TextBox { Text = "zip, rar, 7z, pdf, mp3, mp4, mkv, exe, apk, iso" };
        var sameDomain = new CheckBox { Content = "Same domain only", IsChecked = true };
        var status = new TextBlock { Text = "Enter a page URL and press Grab. Depth 1 (links on that page).", TextWrapping = TextWrapping.Wrap };
        var listPanel = new StackPanel { Spacing = 2 };
        var checks = new List<(CheckBox Box, string Url)>();
        List<string>? result = null;

        var grab = UiHelpers.Btn("Grab Links", primary: true);
        grab.Click += async (_, _) =>
        {
            var url = urlBox.Text?.Trim() ?? "";
            if (url.Length == 0) return;
            status.Text = "Fetching page…";
            listPanel.Children.Clear();
            checks.Clear();
            try
            {
                var extensions = extBox.Text?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList() ?? new List<string>();
                var links = await SiteGrabber.GrabAsync(url, extensions, sameDomain.IsChecked == true);
                foreach (var link in links)
                {
                    var box = new CheckBox { Content = link, IsChecked = true };
                    checks.Add((box, link));
                    listPanel.Children.Add(box);
                }
                status.Text = links.Count == 0
                    ? "No matching downloadable links found on that page."
                    : $"Found {links.Count} link(s). Uncheck any you don't want.";
            }
            catch (Exception ex)
            {
                status.Text = $"Could not fetch the page: {ex.Message}";
            }
        };

        var add = UiHelpers.Btn("Add Selected", primary: true);
        var cancel = UiHelpers.Btn(Strings.T("Cancel"));
        add.Click += (_, _) =>
        {
            result = checks.Where(c => c.Box.IsChecked == true).Select(c => c.Url).ToList();
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();

        window.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                UiHelpers.Label("Page URL"), urlBox,
                UiHelpers.Label("File extensions"), extBox,
                sameDomain, status,
                new ScrollViewer { Height = 240, Content = listPanel },
                UiHelpers.ButtonRow(cancel, grab, add)
            }
        };
        await window.ShowDialog(owner);
        return result;
    }
}

public static class PropertiesDialog
{
    public static async Task ShowAsync(Window owner, DownloadItem item)
    {
        var window = UiHelpers.Dialog("SSDM — Download Properties", 560);
        var rows = new (string Key, string Value)[]
        {
            ("File name", item.FileName),
            ("URL", item.Url),
            ("Save path", item.FinalFilePath),
            ("Size", item.SizeText),
            ("Downloaded", item.ProgressText),
            ("Status", item.StatusText),
            ("Date added", item.AddedDate.LocalDateTime.ToString("yyyy-MM-dd HH:mm")),
            ("Last try", item.LastTryText),
            ("Referer", item.Referer ?? "-"),
            ("SHA-256", item.ComputedSha256 ?? "(computed when the download completes)"),
            ("Expected SHA-256", item.ExpectedSha256 ?? "-")
        };
        var panel = new StackPanel { Margin = new Thickness(18), Spacing = 4 };
        foreach (var (key, value) in rows)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*") };
            grid.Children.Add(new TextBlock { Text = key, FontWeight = FontWeight.SemiBold });
            var valueBlock = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(valueBlock, 1);
            grid.Children.Add(valueBlock);
            panel.Children.Add(grid);
        }
        var close = UiHelpers.Btn(Strings.T("Close"), primary: true);
        close.Click += (_, _) => window.Close();
        panel.Children.Add(UiHelpers.ButtonRow(close));
        window.Content = panel;
        await window.ShowDialog(owner);
    }
}

public static class CompleteDialog
{
    public static async Task ShowAsync(Window owner, DownloadItem item)
    {
        var window = UiHelpers.Dialog("SSDM — Download Complete", 460);
        var open = UiHelpers.Btn(Strings.T("Open"), primary: true);
        var folder = UiHelpers.Btn(Strings.T("OpenFolder"));
        var close = UiHelpers.Btn(Strings.T("Close"));
        open.Click += (_, _) => { UiHelpers.OpenPath(item.FinalFilePath); window.Close(); };
        folder.Click += (_, _) => { UiHelpers.OpenFolderOf(item.FinalFilePath); window.Close(); };
        close.Click += (_, _) => window.Close();
        window.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                new TextBlock
                {
                    Text = $"✔ {item.FileName}\n{item.SizeText} — saved to {item.SaveDirectory}",
                    TextWrapping = TextWrapping.Wrap
                },
                UiHelpers.ButtonRow(close, folder, open)
            }
        };
        await window.ShowDialog(owner);
    }
}

public static class AboutDialog
{
    public static async Task ShowAsync(Window owner)
    {
        var window = UiHelpers.Dialog("About SS Download Manager", 480);
        var close = UiHelpers.Btn(Strings.T("Close"), primary: true);
        close.Click += (_, _) => window.Close();
        window.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "SS Download Manager (SSDM)", FontSize = 20, FontWeight = FontWeight.Bold },
                new TextBlock { Text = "Version 1.0.0" },
                new TextBlock { Text = Strings.T("FreeForever"), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    Text = "Fast multi-connection downloads with pause/resume, queues, scheduling, " +
                           "browser video capture, HLS streaming download and a modern light/dark interface.",
                    TextWrapping = TextWrapping.Wrap
                },
                UiHelpers.ButtonRow(close)
            }
        };
        await window.ShowDialog(owner);
    }
}
