using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SSDM.Core;

namespace SSDM.App;

public static class OptionsDialog
{
    public static async Task<bool> ShowAsync(Window owner, DownloadManager manager)
    {
        var s = manager.Settings;
        var window = UiHelpers.Dialog("SSDM — Options", 620, 640);

        TextBox Box(string? value = null, string? watermark = null) =>
            new() { Text = value ?? "", Watermark = watermark ?? "" };
        NumericUpDown Num(decimal value, decimal min, decimal max) => new()
        {
            Value = value, Minimum = min, Maximum = max, Increment = 1,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        CheckBox Check(string text, bool value) => new() { Content = text, IsChecked = value };
        ComboBox Combo(string[] items, string selected) => new()
        {
            ItemsSource = items.ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(items, selected)),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        StackPanel Page(params Control[] controls)
        {
            var panel = new StackPanel { Margin = new Thickness(16), Spacing = 2 };
            foreach (var c in controls) panel.Children.Add(c);
            return panel;
        }

        // General
        var folderBox = Box(s.DefaultDownloadFolder);
        var tempBox = Box(s.TemporaryFolder, "Optional — partial files go here first");
        var connections = Num(s.MaxConnectionsPerDownload, 1, 32);
        var concurrent = Num(s.MaxConcurrentDownloads, 1, 16);
        var speedLimit = Num(s.GlobalSpeedLimitBytesPerSecond / 1024, 0, 1024 * 1024);
        var theme = Combo(new[] { "System", "Light", "Dark" }, s.Theme);
        var language = Combo(new[] { "en", "bn" }, s.Language);
        var completeDialog = Check("Show download-complete dialog", s.ShowCompleteDialog);
        var completeSound = Check("Play a sound when a download completes", s.PlayCompleteSound);
        var quiet = Check("Quiet mode (no dialog/sound, tray only)", s.QuietMode);
        var tray = Check("Minimize to system tray", s.MinimizeToTray);
        var startMinimized = Check("Start minimized", s.StartMinimized);
        var startWindows = Check("Start with Windows", s.StartWithWindows);
        var virusBox = Box(s.VirusScanCommand, "Optional, e.g. \"C:\\Program Files\\Scanner\\scan.exe\" {file}");
        var updateBox = Box(s.UpdateCheckUrl, "Optional URL returning the latest version number");

        // Browser / capture
        var clipboard = Check("Monitor clipboard for download links", s.MonitorClipboard);
        var browserIntegration = Check("Enable browser extension integration (localhost)", s.BrowserIntegrationEnabled);
        var videoButton = Check("Show download button on web videos", s.ShowVideoButton);
        var startImmediately = Check("Start browser downloads immediately (otherwise show Add dialog)",
            s.StartBrowserDownloadsImmediately);
        var excludedExt = Box(s.CaptureExcludedExtensions, "e.g. gif, png, jpg");
        var excludedDomains = Box(s.CaptureExcludedDomains, "e.g. example.com, intranet.local");
        var minCaptureKb = Num(s.CaptureMinimumSizeBytes / 1024, 0, 1024 * 1024);

        // Proxy
        var useProxy = Check("Use a proxy server", s.UseProxy);
        var systemProxy = Check("Use system proxy settings", s.UseSystemProxy);
        var proxyHost = Box(s.ProxyHost, "proxy.example.com");
        var proxyPort = Num(s.ProxyPort, 1, 65535);
        var proxyUser = Box(s.ProxyUsername);
        var proxyPass = new TextBox { Text = s.ProxyPassword ?? "", PasswordChar = '•' };

        var tabs = new TabControl
        {
            Items =
            {
                new TabItem
                {
                    Header = "General",
                    Content = new ScrollViewer
                    {
                        Content = Page(
                            UiHelpers.Label("Default download folder"), folderBox,
                            UiHelpers.Label("Temporary folder (optional)"), tempBox,
                            UiHelpers.Label("Max connections per download"), connections,
                            UiHelpers.Label("Max concurrent downloads"), concurrent,
                            UiHelpers.Label("Global speed limit (KB/s, 0 = unlimited)"), speedLimit,
                            UiHelpers.Label("Theme"), theme,
                            UiHelpers.Label("Language (en / bn বাংলা)"), language,
                            completeDialog, completeSound, quiet, tray, startMinimized, startWindows,
                            UiHelpers.Label("Virus-scan command after download (optional, {file} placeholder)"), virusBox,
                            UiHelpers.Label("Update check URL (optional, manual check only)"), updateBox)
                    }
                },
                new TabItem
                {
                    Header = "Browser & Capture",
                    Content = new ScrollViewer
                    {
                        Content = Page(
                            clipboard, browserIntegration, videoButton, startImmediately,
                            UiHelpers.Label("Never capture these extensions"), excludedExt,
                            UiHelpers.Label("Never capture from these domains"), excludedDomains,
                            UiHelpers.Label("Minimum capture size (KB, 0 = any)"), minCaptureKb,
                            new TextBlock
                            {
                                Text = "The Chrome/Edge extension talks to SSDM on 127.0.0.1:48765 only. " +
                                       "Nothing is exposed to your network.",
                                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0)
                            })
                    }
                },
                new TabItem
                {
                    Header = "Proxy",
                    Content = new ScrollViewer
                    {
                        Content = Page(
                            useProxy, systemProxy,
                            UiHelpers.Label("Proxy host"), proxyHost,
                            UiHelpers.Label("Proxy port"), proxyPort,
                            UiHelpers.Label("Proxy username"), proxyUser,
                            UiHelpers.Label("Proxy password"), proxyPass)
                    }
                }
            }
        };

        var saved = false;
        var ok = UiHelpers.Btn("Save", primary: true);
        var cancel = UiHelpers.Btn(Strings.T("Cancel"));
        ok.Click += (_, _) =>
        {
            s.DefaultDownloadFolder = folderBox.Text?.Trim() is { Length: > 0 } f ? f : s.DefaultDownloadFolder;
            s.TemporaryFolder = string.IsNullOrWhiteSpace(tempBox.Text) ? null : tempBox.Text.Trim();
            s.MaxConnectionsPerDownload = (int)(connections.Value ?? 8);
            s.MaxConcurrentDownloads = (int)(concurrent.Value ?? 3);
            s.GlobalSpeedLimitBytesPerSecond = (long)(speedLimit.Value ?? 0) * 1024;
            s.Theme = theme.SelectedItem as string ?? "System";
            s.Language = language.SelectedItem as string ?? "en";
            s.ShowCompleteDialog = completeDialog.IsChecked == true;
            s.PlayCompleteSound = completeSound.IsChecked == true;
            s.QuietMode = quiet.IsChecked == true;
            s.MinimizeToTray = tray.IsChecked == true;
            s.StartMinimized = startMinimized.IsChecked == true;
            s.StartWithWindows = startWindows.IsChecked == true;
            s.VirusScanCommand = string.IsNullOrWhiteSpace(virusBox.Text) ? null : virusBox.Text.Trim();
            s.UpdateCheckUrl = string.IsNullOrWhiteSpace(updateBox.Text) ? null : updateBox.Text.Trim();
            s.MonitorClipboard = clipboard.IsChecked == true;
            s.BrowserIntegrationEnabled = browserIntegration.IsChecked == true;
            s.ShowVideoButton = videoButton.IsChecked == true;
            s.StartBrowserDownloadsImmediately = startImmediately.IsChecked == true;
            s.CaptureExcludedExtensions = excludedExt.Text?.Trim() ?? "";
            s.CaptureExcludedDomains = excludedDomains.Text?.Trim() ?? "";
            s.CaptureMinimumSizeBytes = (long)(minCaptureKb.Value ?? 0) * 1024;
            s.UseProxy = useProxy.IsChecked == true;
            s.UseSystemProxy = systemProxy.IsChecked == true;
            s.ProxyHost = string.IsNullOrWhiteSpace(proxyHost.Text) ? null : proxyHost.Text.Trim();
            s.ProxyPort = (int)(proxyPort.Value ?? 8080);
            s.ProxyUsername = string.IsNullOrWhiteSpace(proxyUser.Text) ? null : proxyUser.Text.Trim();
            s.ProxyPassword = string.IsNullOrEmpty(proxyPass.Text) ? null : proxyPass.Text;
            manager.SaveSettings();
            saved = true;
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();

        var root = new DockPanel { Margin = new Thickness(6) };
        var buttons = UiHelpers.ButtonRow(cancel, ok);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(tabs);
        window.Content = root;
        await window.ShowDialog(owner);
        return saved;
    }
}

public static class QueuesDialog
{
    public static async Task ShowAsync(Window owner, DownloadManager manager)
    {
        var window = UiHelpers.Dialog("SSDM — Queues & Scheduler", 600, 520);
        var list = new ListBox
        {
            ItemsSource = manager.Queues.Select(Describe).ToList(),
            Height = 180
        };
        var nameBox = new TextBox { Watermark = "Queue name" };
        var scheduleBox = new TextBox { Watermark = "Schedule start, e.g. 2026-12-18 02:00 (empty = manual)" };
        var shutdown = new CheckBox { Content = "Shut down PC when this queue finishes" };
        var exitAfter = new CheckBox { Content = "Exit SSDM when this queue finishes" };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };

        DownloadQueue? Selected() =>
            list.SelectedIndex >= 0 && list.SelectedIndex < manager.Queues.Count
                ? manager.Queues[list.SelectedIndex] : null;

        void Refresh()
        {
            var index = list.SelectedIndex;
            list.ItemsSource = manager.Queues.Select(Describe).ToList();
            list.SelectedIndex = Math.Clamp(index, 0, manager.Queues.Count - 1);
            var queue = Selected();
            if (queue is not null)
            {
                nameBox.Text = queue.Name;
                scheduleBox.Text = queue.ScheduledStart?.LocalDateTime.ToString("yyyy-MM-dd HH:mm") ?? "";
                shutdown.IsChecked = queue.ShutdownWhenDone;
                exitAfter.IsChecked = queue.ExitWhenDone;
            }
        }
        list.SelectionChanged += (_, _) => Refresh();
        if (manager.Queues.Count > 0) list.SelectedIndex = 0;
        Refresh();

        Button Make(string text, Action action)
        {
            var button = UiHelpers.Btn(text);
            button.Click += (_, _) => { action(); Refresh(); };
            return button;
        }

        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(Make("New Queue", () =>
        {
            var queue = manager.AddQueue(string.IsNullOrWhiteSpace(nameBox.Text) ? "New Queue" : nameBox.Text.Trim());
            list.SelectedIndex = manager.Queues.IndexOf(queue);
        }));
        buttons.Children.Add(Make("Rename / Save", () =>
        {
            var queue = Selected(); if (queue is null) return;
            if (!string.IsNullOrWhiteSpace(nameBox.Text)) queue.Name = nameBox.Text.Trim();
            queue.ShutdownWhenDone = shutdown.IsChecked == true;
            queue.ExitWhenDone = exitAfter.IsChecked == true;
            if (DateTime.TryParse(scheduleBox.Text, out var when))
            {
                queue.ScheduledStart = new DateTimeOffset(when);
                queue.IsRunning = false;
                status.Text = $"Queue \"{queue.Name}\" will start at {when:yyyy-MM-dd HH:mm}.";
            }
            else
            {
                queue.ScheduledStart = null;
            }
            manager.SaveAll(force: true);
        }));
        buttons.Children.Add(Make("Start Queue", () =>
        {
            var queue = Selected(); if (queue is not null) manager.StartQueue(queue);
        }));
        buttons.Children.Add(Make("Stop Queue", () =>
        {
            var queue = Selected(); if (queue is not null) manager.StopQueue(queue);
        }));
        buttons.Children.Add(Make("Delete Queue", () =>
        {
            var queue = Selected(); if (queue is not null) manager.DeleteQueue(queue);
        }));

        var close = UiHelpers.Btn(Strings.T("Close"), primary: true);
        close.Click += (_, _) => window.Close();

        window.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                UiHelpers.Label("Queues"), list,
                UiHelpers.Label("Name"), nameBox,
                UiHelpers.Label("Scheduled start"), scheduleBox,
                shutdown, exitAfter, buttons, status,
                UiHelpers.ButtonRow(close)
            }
        };
        await window.ShowDialog(owner);
    }

    private static string Describe(DownloadQueue queue)
    {
        var state = queue.ScheduledStart is { } when
            ? $"scheduled {when.LocalDateTime:yyyy-MM-dd HH:mm}"
            : queue.IsRunning ? "running" : "stopped";
        return $"{queue.Name}  ({state})";
    }
}

public static class CategoriesDialog
{
    public static async Task ShowAsync(Window owner, DownloadManager manager)
    {
        var window = UiHelpers.Dialog("SSDM — Custom Categories", 600, 520);
        var list = new ListBox { Height = 180 };
        var nameBox = new TextBox { Watermark = "Category name, e.g. Ebooks" };
        var extBox = new TextBox { Watermark = "Extensions, e.g. epub, mobi, azw3" };
        var folderBox = new TextBox { Watermark = "Optional save folder for this category" };

        void Refresh()
        {
            list.ItemsSource = manager.Settings.CustomCategories
                .Select(c => $"{c.Name}  [{c.Extensions}]" +
                             (string.IsNullOrWhiteSpace(c.SaveFolder) ? "" : $"  → {c.SaveFolder}"))
                .ToList();
        }
        Refresh();
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= manager.Settings.CustomCategories.Count) return;
            var category = manager.Settings.CustomCategories[list.SelectedIndex];
            nameBox.Text = category.Name;
            extBox.Text = category.Extensions;
            folderBox.Text = category.SaveFolder ?? "";
        };

        Button Make(string text, Action action)
        {
            var button = UiHelpers.Btn(text);
            button.Click += (_, _) => { action(); Refresh(); };
            return button;
        }

        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(Make("Add", () =>
        {
            if (string.IsNullOrWhiteSpace(nameBox.Text)) return;
            manager.Settings.CustomCategories.Add(new CustomCategory
            {
                Name = nameBox.Text.Trim(),
                Extensions = extBox.Text?.Trim() ?? "",
                SaveFolder = string.IsNullOrWhiteSpace(folderBox.Text) ? null : folderBox.Text.Trim()
            });
            manager.SaveSettings();
        }));
        buttons.Children.Add(Make("Save Selected", () =>
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= manager.Settings.CustomCategories.Count) return;
            var category = manager.Settings.CustomCategories[list.SelectedIndex];
            category.Name = nameBox.Text?.Trim() ?? category.Name;
            category.Extensions = extBox.Text?.Trim() ?? "";
            category.SaveFolder = string.IsNullOrWhiteSpace(folderBox.Text) ? null : folderBox.Text.Trim();
            manager.SaveSettings();
        }));
        buttons.Children.Add(Make("Delete Selected", () =>
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= manager.Settings.CustomCategories.Count) return;
            manager.Settings.CustomCategories.RemoveAt(list.SelectedIndex);
            manager.SaveSettings();
        }));

        var close = UiHelpers.Btn(Strings.T("Close"), primary: true);
        close.Click += (_, _) => window.Close();

        window.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                UiHelpers.Label("Custom categories (built-in: Compressed, Documents, Music, Programs, Video)"), list,
                UiHelpers.Label("Name"), nameBox,
                UiHelpers.Label("Extensions"), extBox,
                UiHelpers.Label("Save folder (optional)"), folderBox,
                buttons,
                UiHelpers.ButtonRow(close)
            }
        };
        await window.ShowDialog(owner);
    }
}
