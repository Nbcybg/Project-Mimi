using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Mimi.App.Controls;
using Mimi.App.Native;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace Mimi.App.Views;

/// <summary>
/// The Browser tab. The browser is Firefox, one real window with Mimi's own profile (Chromium is not offered: it keeps too much memory).
/// Firefox cannot be embedded, so the tab holds an address bar, a card about it and the way to draw on it: a picture of the Firefox
/// window is taken and marked up here (select, pen, rectangle, text), then sent to the chat, copied or saved.
/// </summary>
internal sealed partial class Workspace
{
    private enum DrawTool { Select, Pen, Rectangle, Text }

    private readonly StackPanel devServers = new() { Spacing = 8 };
    private readonly Dictionary<DrawTool, Button> toolButtons = [];
    private DrawTool drawTool = DrawTool.Pen;
    private Rectangle? rectangle;
    private Point rectangleStart;
    private FrameworkElement? selected;
    private Point dragFrom;
    private (double X, double Y) dragOrigin;

    private string Profile() => browserProfile?.Invoke() ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mimi-workspace-browser");

    // ---------- the pane ----------

    private Border BrowserPane()
    {
        var bar = new Grid { Padding = new Thickness(6), ColumnSpacing = 4 };
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) bar.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var items = new UIElement[]
        {
            Ui.Button("✎", () => _ = Annotate(), "ghost", "WorkspaceAnnotate", Loc.T("workspace.draw_mark_up_the_web_page")),
            url,
            Ui.Button(Loc.T("workspace.go"), Go, "pri", "WorkspaceGo"),
            BrowserMenuButton(),
        };
        for (var i = 0; i < items.Length; i++)
        {
            Grid.SetColumn((FrameworkElement)items[i], i);
            bar.Children.Add(items[i]);
        }
        AutomationProperties.SetAutomationId(url, "WorkspaceUrl");
        url.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            Go();
        };
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        browserView.Children.Add(BrowserHint());
        browserView.Children.Add(AnnotateLayer());
        Grid.SetRow(browserView, 1);
        body.Children.Add(bar);
        body.Children.Add(browserView);
        return Pane("BROWSER", null, body, "WorkspaceBrowserPane");
    }

    /// <summary>A typed address: a URL as is, a host gets https://, anything else is a search.</summary>
    public static string Address(string typed)
    {
        typed = typed.Trim();
        if (Uri.TryCreate(typed, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "file") return uri.ToString();
        if (!typed.Contains(' ') && typed.Contains('.') && Uri.TryCreate($"https://{typed}", UriKind.Absolute, out var host)) return host.ToString();
        if (typed.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)) return $"http://{typed}";
        return $"https://www.bing.com/search?q={Uri.EscapeDataString(typed)}";
    }

    private void Go() => _ = OpenFirefox(url.Text.Trim().Length > 0 ? Address(url.Text) : "about:blank");

    /// <summary>Opens the address in Firefox: a new window the first time, a new tab of the open window after that.</summary>
    private async Task OpenFirefox(string address)
    {
        var path = HumanBrowser.Find(HumanBrowser.Engine, Environment.GetEnvironmentVariable, File.Exists);
        if (path is null)
        {
            externalStatus.Text = Loc.T("workspace.was_not_found_on_this_computer", ("label", HumanBrowser.Label));
            return;
        }
        var profile = Profile();
        Directory.CreateDirectory(profile);
        var running = await Task.Run(() => FirefoxWindow.Find(profile)) != 0;
        var start = new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = false };
        foreach (var argument in HumanBrowser.Arguments(profile, address, running)) start.ArgumentList.Add(argument);
        try
        {
            // The process that is started hands over to the real one and ends at once: nothing here waits for it.
            System.Diagnostics.Process.Start(start)?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            externalStatus.Text = Loc.T("workspace.could_not_open", ("message", error.Message));
            return;
        }
        externalStatus.Text = Loc.T("workspace.firefox_starting");
        for (var tries = 0; tries < 40; tries++)
        {
            await Task.Delay(250);
            var window = await Task.Run(() => FirefoxWindow.Find(profile));
            if (window == 0) continue;
            FirefoxWindow.Raise(window);
            break;
        }
        await RefreshFirefox();
    }

    /// <summary>Says whether Mimi's Firefox window is open.</summary>
    private async Task RefreshFirefox()
    {
        var profile = Profile();
        var open = await Task.Run(() => FirefoxWindow.Find(profile)) != 0;
        externalStatus.Text = open ? Loc.T("workspace.the_window_is_open_use_it", ("label", HumanBrowser.Label)) : Loc.T("workspace.firefox_not_open");
    }

    // ---------- the "…" menu ----------

    /// <summary>The browser bar's "…": link, a picture of the window, an HTML file of this computer, and clearing what Firefox keeps.</summary>
    private Button BrowserMenuButton()
    {
        var button = IconButton("", "WorkspaceBrowserMenu", Loc.T("workspace.browser_menu"));
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)), Placement = FlyoutPlacementMode.Bottom };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var open = FirefoxWindow.Find(Profile()) != 0;
            var copy = MenuEntry(Loc.T("workspace.copy_link"), "WorkspaceBrowserMenu-link", () => CopyText(url.Text.Trim()));
            copy.IsEnabled = url.Text.Trim().Length > 0;
            var shot = MenuEntry(Loc.T("workspace.save_screenshot"), "WorkspaceBrowserMenu-shot", () => _ = SaveScreenshot());
            shot.IsEnabled = open;
            var html = MenuEntry(Loc.T("workspace.open_html"), "WorkspaceBrowserMenu-html", () => _ = OpenHtml());
            var clear = MenuEntry(Loc.T("workspace.clear_browsing"), "WorkspaceBrowserMenu-clear", () => _ = ClearBrowsing());
            clear.Foreground = Theme.Brush("Bad");
            menu.Items.Add(copy);
            menu.Items.Add(shot);
            menu.Items.Add(html);
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(clear);
        };
        button.Flyout = menu;
        return button;
    }

    private async Task SaveScreenshot()
    {
        var snapshot = await TakePicture();
        if (snapshot is null) return;
        var picker = new FileSavePicker { SuggestedFileName = $"page-{DateTime.Now:yyyyMMdd-HHmmss}" };
        picker.FileTypeChoices.Add("PNG", [".png"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSaveFileAsync();
        if (file is not null) await File.WriteAllBytesAsync(file.Path, await EncodePng(snapshot.Bgra, snapshot.Width, snapshot.Height));
    }

    private async Task OpenHtml()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".html");
        picker.FileTypeFilter.Add(".htm");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;
        url.Text = new Uri(file.Path).AbsoluteUri;
        Go();
    }

    /// <summary>Deletes Mimi's Firefox profile (cookies, history, cache). Firefox has it locked while it runs, so it has to be closed first.</summary>
    private async Task ClearBrowsing()
    {
        var profile = Profile();
        if (await Task.Run(() => FirefoxWindow.Find(profile)) != 0)
        {
            externalStatus.Text = Loc.T("workspace.firefox_close_first");
            return;
        }
        var ask = new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Element,
            Title = Loc.T("workspace.clear_title"),
            Content = Loc.T("workspace.clear_text"),
            PrimaryButtonText = Loc.T("workspace.clear_confirm"),
            CloseButtonText = Loc.T("common.cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await ask.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            if (Directory.Exists(profile)) Directory.Delete(profile, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            externalStatus.Text = Loc.T("workspace.could_not_open", ("message", error.Message));
        }
    }

    // ---------- the card ----------

    /// <summary>
    /// What the tab shows: what it is for, whether Firefox is open, and a way to preview the folder's own app — the dev scripts of its
    /// package.json, each with a Run button that types the command into the terminal.
    /// </summary>
    private Grid BrowserHint()
    {
        var title = new TextBlock { Text = Loc.T("workspace.browse_title"), FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink"), HorizontalAlignment = HorizontalAlignment.Center };
        var text = Ui.Hint(Loc.T("workspace.browse_text"), "Muted");
        text.TextAlignment = TextAlignment.Center;
        externalStatus.TextAlignment = TextAlignment.Center;
        var open = Ui.Button(Loc.T("workspace.open_window", ("label", HumanBrowser.Label)), Go, "pri", "WorkspaceOpenExternal");
        open.HorizontalAlignment = HorizontalAlignment.Center;
        var question = Ui.Hint(Loc.T("workspace.browse_dev"), "Muted");
        var detect = Ui.Button(Loc.T("workspace.browse_detect"), DetectDevServers, "ghost", "WorkspaceDetectDev");
        var globe = new FontIcon { Glyph = "", FontSize = 26, Foreground = Theme.Brush("Faint"), HorizontalAlignment = HorizontalAlignment.Center };
        var ask = Ui.Row(6, question, detect);
        ask.HorizontalAlignment = HorizontalAlignment.Center;
        var stack = new StackPanel { Spacing = 12, MaxWidth = 380, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Children = { globe, title, text, externalStatus, open, ask, devServers } };
        var hint = new Grid { Background = Theme.Brush("Bg"), Children = { stack } };
        AutomationProperties.SetAutomationId(hint, "WorkspaceBrowserHint");
        return hint;
    }

    private void DetectDevServers()
    {
        devServers.Children.Clear();
        var package = System.IO.Path.Combine(root, "package.json");
        var found = File.Exists(package) ? DevServers.Detect(File.ReadAllText(package)) : [];
        if (found.Count == 0)
        {
            devServers.Children.Add(Ui.Hint(Loc.T("workspace.browse_none"), "Faint"));
            return;
        }
        devServers.Children.Add(Ui.Hint(Loc.T("workspace.browse_found"), "Muted"));
        foreach (var server in found)
        {
            var row = new Grid { Padding = new Thickness(12, 8, 8, 8), ColumnSpacing = 10, CornerRadius = new CornerRadius(10), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var command = Ui.Mono(server.Command, 12.5);
            var port = new TextBlock { Text = $":{server.Port}", FontSize = 12, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center };
            var run = Ui.Button(Loc.T("workspace.browse_run"), () => RunDevServer(server), "ghost", $"WorkspaceRunDev-{server.Script}");
            Grid.SetColumn(port, 1);
            Grid.SetColumn(run, 2);
            row.Children.Add(command);
            row.Children.Add(port);
            row.Children.Add(run);
            devServers.Children.Add(row);
        }
    }

    /// <summary>Types the command into the terminal (starting it if need be) and puts the address of the port in the bar; "Go" opens it in Firefox.</summary>
    private void RunDevServer(DevServer server)
    {
        SelectTab(DockTabs.Terminal);
        _ = TypeIntoTerminal(server.Command);
        url.Text = new UriBuilder(Uri.UriSchemeHttp, System.Net.IPAddress.Loopback.ToString(), server.Port).Uri.ToString();
    }

    private async Task TypeIntoTerminal(string command)
    {
        for (var tries = 0; tries < 50 && shell is null; tries++) await Task.Delay(200);
        shell?.Write(command + "\r");
    }

    // ---------- drawing on a picture of the Firefox window ----------

    private async Task<WindowPicture?> TakePicture()
    {
        var profile = Profile();
        var window = await Task.Run(() => FirefoxWindow.Find(profile));
        if (window == 0)
        {
            externalStatus.Text = Loc.T("workspace.firefox_not_open");
            return null;
        }
        // A minimized window has nothing to draw: bring it back and give it a moment.
        if (FirefoxWindow.IsMinimized(window))
        {
            FirefoxWindow.Raise(window);
            await Task.Delay(500);
        }
        var snapshot = await Task.Run(() => FirefoxWindow.Capture(window));
        if (snapshot is null) externalStatus.Text = Loc.T("workspace.firefox_no_picture");
        return snapshot;
    }

    private async Task Annotate()
    {
        var snapshot = await TakePicture();
        if (snapshot is null) return;
        var bitmap = new WriteableBitmap(snapshot.Width, snapshot.Height);
        snapshot.Bgra.CopyTo(0, bitmap.PixelBuffer, 0, snapshot.Bgra.Length);
        bitmap.Invalidate();
        shot.Source = bitmap;
        ink.Children.Clear();
        selected = null;
        annotate.Visibility = Visibility.Visible;
    }

    private Grid AnnotateLayer()
    {
        annotate.Background = Theme.Brush("Bg");
        picture.Children.Add(shot);
        picture.Children.Add(ink);
        annotate.Children.Add(picture);
        ink.PointerPressed += InkPressed;
        ink.PointerMoved += InkMoved;
        ink.PointerReleased += InkReleased;
        ink.PointerCanceled += InkReleased;

        // The bar of the first picture: select, pen, rectangle, text, close; the colours sit between the tools and the close.
        var top = Bar(VerticalAlignment.Top);
        AutomationProperties.SetName(top, Loc.T("workspace.drawing_tools"));
        AutomationProperties.SetAutomationId(top, "AnnotateTools");
        top.Children.Add(ToolButton(DrawTool.Select, "↖", Loc.T("workspace.draw_select"), "AnnotateSelect"));
        top.Children.Add(ToolButton(DrawTool.Pen, "✎", Loc.T("workspace.draw_pen"), "AnnotatePen"));
        top.Children.Add(ToolButton(DrawTool.Rectangle, "▭", Loc.T("workspace.draw_rectangle"), "AnnotateRectangle"));
        top.Children.Add(ToolButton(DrawTool.Text, "T", Loc.T("workspace.draw_text"), "AnnotateText"));
        foreach (var (r, g, b) in new[] { (240, 70, 110), (255, 196, 0), (70, 200, 120), (80, 160, 255), (255, 255, 255) })
        {
            var color = Windows.UI.Color.FromArgb(255, (byte)r, (byte)g, (byte)b);
            var swatch = new Button { Width = 22, Height = 22, MinWidth = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(11), Background = new SolidColorBrush(color), Margin = new Thickness(2, 0, 2, 0) };
            AutomationProperties.SetName(swatch, $"#{r:X2}{g:X2}{b:X2}");
            swatch.Click += (_, _) => pen = color;
            top.Children.Add(swatch);
        }
        var close = new Button { Content = new TextBlock { Text = "✕", FontSize = 15, Foreground = Theme.Brush("Ink") }, Width = 36, Height = 34, MinWidth = 0, Padding = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        AutomationProperties.SetAutomationId(close, "AnnotateClose");
        AutomationProperties.SetName(close, Loc.T("common.close"));
        close.Click += (_, _) => annotate.Visibility = Visibility.Collapsed;
        top.Children.Add(close);
        PaintTools();
        annotate.Children.Add(top);

        // What is done with the picture: below, so the first bar stays as short as the design shows.
        var bottom = Bar(VerticalAlignment.Bottom);
        bottom.Children.Add(Ui.Button(Loc.T("workspace.draw_delete"), DeleteSelected, "ghost", "AnnotateDelete"));
        bottom.Children.Add(Ui.Button(Loc.T("common.clear"), () => { ink.Children.Clear(); selected = null; }, "ghost", "AnnotateClear"));
        if (sendToChat is not null) bottom.Children.Add(Ui.Button(Loc.T("common.send_to_chat"), () => _ = SendDrawing(), "ghost", "AnnotateSend", Loc.T("workspace.attach_this_picture_in_the_open")));
        bottom.Children.Add(Ui.Button(Loc.T("workspace.copy"), () => _ = CopyDrawing(), "ghost", "AnnotateCopy"));
        bottom.Children.Add(Ui.Button(Loc.T("workspace.save_png"), () => _ = SaveDrawing(), "ghost", "AnnotateSave"));
        annotate.Children.Add(bottom);
        return annotate;
    }

    private static StackPanel Bar(VerticalAlignment place) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 4,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = place,
        Margin = new Thickness(0, 10, 0, 10),
        Padding = new Thickness(8, 5, 8, 5),
        Background = Theme.Brush("Glass"),
        CornerRadius = new CornerRadius(12),
    };

    private Button ToolButton(DrawTool tool, string glyph, string tip, string id)
    {
        var button = new Button { Content = new TextBlock { Text = glyph, FontSize = 17, Foreground = Theme.Brush("Ink") }, Width = 36, Height = 34, MinWidth = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(8) };
        ToolTipService.SetToolTip(button, tip);
        AutomationProperties.SetName(button, tip);
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) =>
        {
            drawTool = tool;
            PaintTools();
        };
        toolButtons[tool] = button;
        return button;
    }

    private void PaintTools()
    {
        foreach (var (tool, button) in toolButtons) button.Background = tool == drawTool ? Theme.Brush("Line") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    private static bool InsideTextBox(object? source)
    {
        for (var at = source as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is TextBox) return true;
            if (at is Canvas) return false;
        }
        return false;
    }

    private static TranslateTransform Move(FrameworkElement element) => element.RenderTransform as TranslateTransform ?? (TranslateTransform)(element.RenderTransform = new TranslateTransform());

    private void Select(FrameworkElement? element)
    {
        if (selected is not null) selected.Opacity = 1;
        selected = element;
        if (selected is not null) selected.Opacity = 0.6;
    }

    private void DeleteSelected()
    {
        if (selected is null) return;
        ink.Children.Remove(selected);
        selected = null;
    }

    private void InkPressed(object sender, PointerRoutedEventArgs e)
    {
        if (InsideTextBox(e.OriginalSource)) return;
        var at = e.GetCurrentPoint(ink).Position;
        switch (drawTool)
        {
            case DrawTool.Pen:
                stroke = new Polyline { Stroke = new SolidColorBrush(pen), StrokeThickness = 4, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                stroke.Points.Add(at);
                ink.Children.Add(stroke);
                ink.CapturePointer(e.Pointer);
                break;
            case DrawTool.Rectangle:
                // Filled with "nothing" (not null) so that a click inside it still finds it for Select.
                rectangle = new Rectangle { Stroke = new SolidColorBrush(pen), StrokeThickness = 3, RadiusX = 3, RadiusY = 3, Fill = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
                rectangleStart = at;
                Canvas.SetLeft(rectangle, at.X);
                Canvas.SetTop(rectangle, at.Y);
                ink.Children.Add(rectangle);
                ink.CapturePointer(e.Pointer);
                break;
            case DrawTool.Text:
                AddText(at);
                break;
            case DrawTool.Select:
                Select(e.OriginalSource is FrameworkElement hit && ink.Children.Contains(hit) ? hit : null);
                if (selected is null) break;
                dragFrom = at;
                var move = Move(selected);
                dragOrigin = (move.X, move.Y);
                ink.CapturePointer(e.Pointer);
                break;
        }
    }

    private void InkMoved(object sender, PointerRoutedEventArgs e)
    {
        var at = e.GetCurrentPoint(ink).Position;
        if (stroke is not null) stroke.Points.Add(at);
        else if (rectangle is not null)
        {
            Canvas.SetLeft(rectangle, Math.Min(at.X, rectangleStart.X));
            Canvas.SetTop(rectangle, Math.Min(at.Y, rectangleStart.Y));
            rectangle.Width = Math.Abs(at.X - rectangleStart.X);
            rectangle.Height = Math.Abs(at.Y - rectangleStart.Y);
        }
        else if (drawTool == DrawTool.Select && selected is not null && e.Pointer.IsInContact)
        {
            var move = Move(selected);
            move.X = dragOrigin.X + at.X - dragFrom.X;
            move.Y = dragOrigin.Y + at.Y - dragFrom.Y;
        }
    }

    private void InkReleased(object sender, PointerRoutedEventArgs e)
    {
        stroke = null;
        // A click without a drag leaves no rectangle behind.
        if (rectangle is not null && (rectangle.Width < 4 || rectangle.Height < 4)) ink.Children.Remove(rectangle);
        rectangle = null;
        ink.ReleasePointerCapture(e.Pointer);
    }

    /// <summary>A text box where the click was; Enter or leaving it turns the words into a label (an empty box just goes away).</summary>
    private void AddText(Point at)
    {
        var color = new SolidColorBrush(pen);
        var box = new TextBox { MinWidth = 140, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = color, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderBrush = color, BorderThickness = new Thickness(1), Padding = new Thickness(4, 2, 4, 2), AcceptsReturn = false };
        AutomationProperties.SetAutomationId(box, "AnnotateTextBox");
        Canvas.SetLeft(box, at.X);
        Canvas.SetTop(box, at.Y);
        ink.Children.Add(box);
        void Commit()
        {
            if (!ink.Children.Contains(box)) return;
            var words = box.Text.Trim();
            ink.Children.Remove(box);
            if (words.Length == 0) return;
            var label = new TextBlock { Text = words, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = color };
            Canvas.SetLeft(label, at.X + 5);
            Canvas.SetTop(label, at.Y + 2);
            ink.Children.Add(label);
        }
        box.Tag = (Action)Commit;
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Enter) return;
            args.Handled = true;
            Commit();
        };
        DispatcherQueue.TryEnqueue(() => box.Focus(FocusState.Programmatic));
    }

    // ---------- what is done with the picture ----------

    private static async Task<byte[]> EncodePng(byte[] bgra, int width, int height)
    {
        var stream = new InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, (uint)width, (uint)height, 96, 96, bgra);
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }

    private async Task<byte[]> Drawing()
    {
        // A label still being typed is not part of the picture until it is committed.
        foreach (var box in ink.Children.OfType<TextBox>().ToList()) (box.Tag as Action)?.Invoke();
        var target = new RenderTargetBitmap();
        await target.RenderAsync(picture);
        var pixels = await target.GetPixelsAsync();
        return await EncodePng(WindowsRuntimeBufferExtensions.ToArray(pixels), target.PixelWidth, target.PixelHeight);
    }

    private async Task CopyDrawing()
    {
        var bytes = await Drawing();
        var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer());
        stream.Seek(0);
        var package = new DataPackage();
        package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
        Clipboard.SetContent(package);
    }

    private async Task SendDrawing()
    {
        if (sendToChat is null) return;
        var name = $"workspace-{DateTime.Now:yyyyMMdd-HHmmss}.png";
        if (await sendToChat(await Drawing(), name))
        {
            annotate.Visibility = Visibility.Collapsed;
            return;
        }
        await new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Element,
            Title = Loc.T("workspace.no_chat_is_open"),
            Content = Loc.T("workspace.open_a_chat_in_mimis_main"),
            CloseButtonText = Loc.T("common.close"),
        }.ShowAsync();
    }

    private async Task SaveDrawing()
    {
        var picker = new FileSavePicker { SuggestedFileName = $"workspace-{DateTime.Now:yyyyMMdd-HHmmss}" };
        picker.FileTypeChoices.Add("PNG", [".png"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSaveFileAsync();
        if (file is not null) await File.WriteAllBytesAsync(file.Path, await Drawing());
    }
}
