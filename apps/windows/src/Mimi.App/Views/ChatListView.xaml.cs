using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.ViewModels;
using Mimi.App.Controls;

namespace Mimi.App.Views;

/// <summary>Chat rows and the section headers inserted by ChatListViewModel.Refresh().</summary>
public sealed class ChatRowSelector : DataTemplateSelector
{
    public DataTemplate? ChatTemplate { get; set; }
    public DataTemplate? HeaderTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) =>
        item is ChatRow { IsHeader: true } ? HeaderTemplate : ChatTemplate;
}

public sealed partial class ChatListView : UserControl
{
    // Mimi's head pictures (Assets/MimiHeads): read once. With none there, the screen keeps its orb.
    private static readonly Lazy<IReadOnlyList<string>> Heads = new(() => Mimi.Core.Desktop.MimiHeads.In(Path.Combine(AppContext.BaseDirectory, "Assets", "MimiHeads")));

    /// <summary>A head picture decoded at the size it is shown (the 116 DIP empty-state head, WP4 S1).</summary>
    private Microsoft.UI.Xaml.Media.Imaging.BitmapImage HeadPictureAt(string file)
    {
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        bitmap.DecodePixelWidth = Mimi.Core.Net.ImageRequest.Bucket((int)Math.Ceiling(116 * scale));
        bitmap.DecodePixelHeight = bitmap.DecodePixelWidth;
        bitmap.UriSource = new Uri(file);
        return bitmap;
    }

    /// <summary>The face that goes with the hello, in place of the orb — or the orb itself when no picture is there yet.</summary>
    private void ShowHead(string mood, int seed)
    {
        var file = Mimi.Core.Desktop.MimiHeads.Pick(Heads.Value, mood, seed);
        foreach (var (picture, orb) in new[] { (HeadPicture, (UIElement)HeadOrb), (EmptyHeadPicture, EmptyHeadOrb) })
        {
            picture.Source = file is null ? null : HeadPictureAt(file);
            picture.Visibility = file is null ? Visibility.Collapsed : Visibility.Visible;
            orb.Visibility = file is null ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>เมนูหน้า (nav): (key, label) — key ไปที่ <see cref="Navigate"/> และ automation id ไม่เปลี่ยน งาน 7 เปลี่ยนแค่คำบนปุ่มเป็นภาษางาน</summary>
    private static readonly (string Key, TextKey Label)[] Pages =
    [
        ("chat", Loc.Key("common.chat")), ("overseer", Loc.Key("common.setup_assistant")), ("agents", Loc.Key("common.assistants")), ("hub", Loc.Key("common.shared_hub")),
        ("workflows", Loc.Key("common.automation")), ("workspace", Loc.Key("common.files_and_browser")), ("settings", Loc.Key("common.settings")),
    ];

    public ChatListView(ChatListViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        // The column is capped at 900 and centred on a wide window. Centring alone would take the grid's
        // desired width (its widest child's), leaving a narrow strip in the middle of a wide window.
        SizeChanged += (_, args) => RootGrid.Width = Math.Min(args.NewSize.Width, 900);
        List.ItemTemplateSelector = new ChatRowSelector
        {
            ChatTemplate = (DataTemplate)Resources["ChatRowTemplate"],
            HeaderTemplate = (DataTemplate)Resources["ChatSectionTemplate"],
        };
        for (var i = 0; i < Pages.Length; i++)
        {
            var (key, label) = Pages[i];
            // ปุ่มแค่หนึ่งในสี่ของจอแคบ: คำยาวอย่าง "ไฟล์และเบราว์เซอร์" ต้อง wrap ได้ ไม่ใช่โดนตัด
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = 11, Foreground = Theme.Brush(key == "chat" ? "Ink" : "Muted") };
            if (key == "chat") text.FontWeight = FontWeights.SemiBold;
            var content = new StackPanel { Spacing = 3 };
            // The page being shown has its icon on a solid label.
            content.Children.Add(new Border
            {
                Width = 46,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = key == "chat" ? Theme.Brush("Strong") : null,
                Child = new FontIcon { Glyph = PageGlyph(key), FontSize = 15, Foreground = Theme.Brush(key == "chat" ? "StrongInk" : "Ink2") },
            });
            content.Children.Add(text);
            var button = new Button
            {
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Top,
                Padding = new Thickness(2, 4, 2, 4),
                CornerRadius = new CornerRadius(16),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Theme.Transparent),
                BorderThickness = new Thickness(0),
            };
            text.Text = Loc.T(label);
            AutomationProperties.SetName(button, text.Text);
            AutomationProperties.SetAutomationId(button, $"nav-{key}");
            button.Tag = label;
            button.Click += (_, _) => Navigate?.Invoke(key);
            Nav.Children.Add(button);
        }
        LayOutNav(4);
        // จอแคบ: สามคอลัมน์ — สี่คอลัมน์ทำให้ "ไฟล์และเบราว์เซอร์" ถูกตัดกลางคำ จอกว้าง: แถวเดียวทั้งเจ็ดปุ่ม
        Nav.SizeChanged += (_, args) => LayOutNav(args.NewSize.Width < 320 ? 3 : args.NewSize.Width >= 760 ? Pages.Length : 4);
        // งานแรกสี่การ์ด (FirstJobs): หน้าแชตว่างเป็นทางเริ่มงาน ไม่ใช่หน้าจอที่บอกแค่ว่า "ยังไม่มีแชต" (งาน 5)
        foreach (var (job, index) in FirstJobs.All.Select((job, index) => (job, index)))
        {
            var key = job.Key;
            var text = new StackPanel { Spacing = 2 };
            var top = new Grid();
            top.Children.Add(IconTile(key));
            // An arrow up and out: the forward arrow turned.
            top.Children.Add(new FontIcon
            {
                Glyph = "\uE72A", FontSize = 12, Foreground = Theme.Brush("Faint"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5), RenderTransform = new Microsoft.UI.Xaml.Media.RotateTransform { Angle = -45 },
            });
            text.Children.Add(top);
            text.Children.Add(new TextBlock { Text = job.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0) });
            text.Children.Add(new TextBlock { Text = job.Description, FontSize = 12, Foreground = Theme.Brush("Muted"), TextWrapping = TextWrapping.Wrap });
            var card = new Button
            {
                Content = text,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Top,
                Padding = new Thickness(13, 12, 13, 10),
                CornerRadius = new CornerRadius(22),
                Background = Theme.Brush("Panel"),
                BorderBrush = Theme.Brush("LineSoft"),
                BorderThickness = new Thickness(1),
            };
            AutomationProperties.SetAutomationId(card, $"FirstJob{FirstJobs.Pascal(key)}");
            AutomationProperties.SetName(card, job.Title);
            card.Click += (_, _) => JobChosen?.Invoke(key);
            if (index % 2 == 0) JobCards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(card, index % 2);
            Grid.SetRow(card, index / 2);
            JobCards.Children.Add(card);
        }
        void Hello()
        {
            var now = DateTime.Now;
            var hello = Mimi.Core.Desktop.Greeting.For(now.Hour, now.DayOfYear);
            HelloText.Text = Loc.T(hello.Title);
            HelloLine.Text = Loc.T(hello.Line);
            ShowHead(hello.Mood, now.DayOfYear);
        }
        Loaded += (_, _) => Hello();
        // The list is the home page: each return to it says the hello of that hour.
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => Hello());
        // The words of this screen follow the app's language, also when it changes while the screen is up.
        void Words()
        {
            foreach (var button in Nav.Children.OfType<Button>())
            {
                if (button.Content is not StackPanel content || content.Children[1] is not TextBlock text) continue;
                text.Text = Loc.T((TextKey)button.Tag);
                AutomationProperties.SetName(button, text.Text);
            }
            Hello();
            DirectTabButton.Content = Loc.T("chatlist.one_to_one");
            EmptyTitle.Text = Loc.T("chatlist.start_with_a_job_you_want");
            AgentFlyout.Placement = Controls.LayoutDirection.TrailingEdge;
        }
        Words();
        Loc.Changed += () => DispatcherQueue.TryEnqueue(Words);
    }

    public ChatListViewModel ViewModel { get; }

    private static string PageGlyph(string page) => page switch
    {
        "chat" => "\uE8BD",
        "overseer" => "\uE99A",
        "agents" => "\uE77B",
        "hub" => "\uE8F1",
        "workflows" => "\uE9D5",
        "workspace" => "\uE7F4",
        _ => "\uE713",
    };

    /// <summary>A job's icon, white on a rounded square of its own two colours.</summary>
    private static Border IconTile(string job)
    {
        var (glyph, from, to) = job switch
        {
            "reply" => ("\uE8BD", 0xFFFF9A6Bu, 0xFFF4624Fu),
            "email" => ("\uE715", 0xFFA78BFAu, 0xFF6D4EE8u),
            "files" => ("\uE8B7", 0xFFFF8FBAu, 0xFFE84F8Cu),
            _ => ("\uE70F", 0xFF63C8FFu, 0xFF2F6BF0u),
        };
        static Windows.UI.Color Of(uint argb) => Windows.UI.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        var fill = new Microsoft.UI.Xaml.Media.LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        fill.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop { Color = Of(from), Offset = 0 });
        fill.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop { Color = Of(to), Offset = 1 });
        return new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(13),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = fill,
            Child = new FontIcon { Glyph = glyph, FontSize = 17, Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White) },
        };
    }

    // Two grid columns to a button, so a last row that is not full can sit in the middle, half a button in.
    private void LayOutNav(int columns)
    {
        if (Nav.ColumnDefinitions.Count == columns * 2) return;
        Nav.ColumnDefinitions.Clear();
        for (var i = 0; i < columns * 2; i++) Nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var rows = (Pages.Length + columns - 1) / columns;
        Nav.RowDefinitions.Clear();
        for (var i = 0; i < rows; i++) Nav.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var empty = rows * columns - Pages.Length;
        var index = 0;
        foreach (var button in Nav.Children.OfType<Button>())
        {
            var row = index / columns;
            Grid.SetColumn(button, index % columns * 2 + (row == rows - 1 ? empty : 0));
            Grid.SetColumnSpan(button, 2);
            Grid.SetRow(button, row);
            index++;
        }
    }

    public static Visibility Not(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>The person picked a chat: the window opens it.</summary>
    public event Action<long>? Open;

    /// <summary>A page from the nav (chat, overseer, agents, hub, workflows, workspace, settings) or "search".</summary>
    public event Action<string>? Navigate;

    /// <summary>การ์ดงานแรกถูกเลือก (งาน 5): หน้าต่างเตรียมผู้ช่วยของงาน แล้วเปิดแชตพร้อมข้อความในช่องพิมพ์ — ไม่ส่งแทนผู้ใช้</summary>
    public event Action<string>? JobChosen;

    /// <summary>ปุ่มเล็ก "เริ่มตั้งค่า (3 ขั้น)": เปิดตัวช่วยตั้งค่าที่ขั้น 0</summary>
    public event Action? SetupRequested;

    /// <summary>The line at the bottom: whether the PC agent is connected.</summary>
    public void PcAgent(bool online, string status)
    {
        PcDot.Fill = Theme.Brush(online ? "Ok" : "Faint");
        PcText.Text = Loc.T("chatlist.pc_agent_status", ("status", online ? Loc.T("common.connected") : status));
    }

    private void OnSearch(object sender, RoutedEventArgs e) => Navigate?.Invoke("search");

    private void OnSetup(object sender, RoutedEventArgs e) => SetupRequested?.Invoke();

    private void OnChatClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ChatRow { IsHeader: false } row) Open?.Invoke(row.Id);
    }

    private async void OnNewGroup(object sender, RoutedEventArgs e)
    {
        AgentFlyout.Hide();
        var title = new TextBox { Header = Loc.T("chatlist.group_name") };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(title);
        content.Children.Add(new TextBlock { Text = Loc.T("chatlist.members_the_first_one_ticked_answers"), FontSize = 12 });
        var boxes = ViewModel.Agents.Select(agent => (Box: new CheckBox { Content = agent.Shown }, agent.Name)).ToList();
        foreach (var (box, _) in boxes) content.Children.Add(box);
        var order = new List<string>();
        foreach (var (box, name) in boxes)
        {
            box.Checked += (_, _) => order.Add(name);
            box.Unchecked += (_, _) => order.Remove(name);
        }
        content.Children.Add(new TextBlock { Text = Loc.T("chatlist.choose_at_least_2"), FontSize = 12, Foreground = Theme.Brush("Muted") });
        var dialog = new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = XamlRoot,
            RequestedTheme = Theme.Element,
            Title = Loc.T("chatlist.create_a_group_chat"),
            Content = new ScrollViewer { Content = content, MaxHeight = 480 },
            PrimaryButtonText = Loc.T("chatlist.create"),
            CloseButtonText = Loc.T("common.cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        foreach (var (box, _) in boxes)
        {
            box.Checked += (_, _) => dialog.IsPrimaryButtonEnabled = order.Count >= 2;
            box.Unchecked += (_, _) => dialog.IsPrimaryButtonEnabled = order.Count >= 2;
        }
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (ViewModel.NewGroup(title.Text, order) is { } problem)
        {
            await new ContentDialog { FlowDirection = LayoutDirection.Flow, XamlRoot = XamlRoot, RequestedTheme = Theme.Element, Title = Loc.T("chatlist.could_not_create_the_group"), Content = problem, CloseButtonText = Loc.T("common.close") }.ShowAsync();
        }
    }

    /// <summary>Opens the "new chat" picker, as its button does.</summary>
    internal void ChooseAgent() => DispatcherQueue.TryEnqueue(() => AgentFlyout.ShowAt(NewChatButton));

    private void OnAgentClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not AgentChoice agent) return;
        AgentFlyout.Hide();
        ViewModel.NewChat(agent.Name);
    }
}
