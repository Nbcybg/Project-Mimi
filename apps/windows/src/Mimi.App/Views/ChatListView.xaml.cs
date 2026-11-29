using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.ViewModels;

namespace Mimi.App.Views;

public sealed partial class ChatListView : UserControl
{
    /// <summary>เมนูหน้า (nav): (key, label) — key ไปที่ <see cref="Navigate"/> และ automation id ไม่เปลี่ยน งาน 7 เปลี่ยนแค่คำบนปุ่มเป็นภาษางาน</summary>
    private static readonly (string Key, string Label)[] Pages =
    [
        ("chat", "แชต"), ("overseer", "ผู้ช่วยตั้งค่า"), ("agents", "ผู้ช่วย"), ("hub", "ของกลาง"),
        ("workflows", "งานอัตโนมัติ"), ("workspace", "ไฟล์และเบราว์เซอร์"), ("settings", "ตั้งค่า"),
    ];

    public ChatListView(ChatListViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        for (var i = 0; i < Pages.Length; i++)
        {
            var (key, label) = Pages[i];
            // ปุ่มแค่หนึ่งในสี่ของจอแคบ: คำยาวอย่าง "ไฟล์และเบราว์เซอร์" ต้อง wrap ได้ ไม่ใช่โดนตัด
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            var button = new Button
            {
                Content = text,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(2, 6, 2, 6),
                FontSize = 12,
                CornerRadius = new CornerRadius(7),
                Background = key == "chat" ? Theme.Brush("Raised") : new Microsoft.UI.Xaml.Media.SolidColorBrush(Theme.Transparent),
                Foreground = key == "chat" ? Theme.Brush("Accent") : Theme.Brush("Ink2"),
                BorderThickness = new Thickness(0),
            };
            text.Text = Loc.T(label);
            AutomationProperties.SetAutomationId(button, $"nav-{key}");
            button.Tag = label;
            button.Click += (_, _) => Navigate?.Invoke(key);
            Grid.SetColumn(button, i % 4);
            Grid.SetRow(button, i / 4);
            Nav.Children.Add(button);
        }
        // จอแคบ: สามคอลัมน์ — สี่คอลัมน์ทำให้ "ไฟล์และเบราว์เซอร์" ถูกตัดกลางคำ
        Nav.SizeChanged += (_, args) => LayOutNav(args.NewSize.Width < 360 ? 3 : 4);
        // งานแรกสี่การ์ด (FirstJobs): หน้าแชตว่างเป็นทางเริ่มงาน ไม่ใช่หน้าจอที่บอกแค่ว่า "ยังไม่มีแชต" (งาน 5)
        foreach (var job in FirstJobs.All)
        {
            var key = job.Key;
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock { Text = job.Title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink") });
            text.Children.Add(new TextBlock { Text = job.Description, FontSize = 12, Foreground = Theme.Brush("Muted"), TextWrapping = TextWrapping.Wrap });
            var card = new Button
            {
                Content = text,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 9, 12, 9),
                CornerRadius = new CornerRadius(10),
                Background = Theme.Brush("Panel"),
                BorderBrush = Theme.Brush("Line"),
            };
            AutomationProperties.SetAutomationId(card, $"FirstJob{FirstJobs.Pascal(key)}");
            card.Click += (_, _) => JobChosen?.Invoke(key);
            JobCards.Children.Add(card);
        }
        // The words of this screen follow the app's language, also when it changes while the screen is up.
        void Words()
        {
            foreach (var button in Nav.Children.OfType<Button>())
            {
                if (button.Content is TextBlock text) text.Text = Loc.T((string)button.Tag);
            }
            ChatsTitle.Text = Loc.T("แชต");
            DirectTabButton.Content = Loc.T("ตัวต่อตัว");
            EmptyTitle.Text = Loc.T("เริ่มจากงานที่อยากให้ช่วย");
        }
        Words();
        Loc.Changed += () => DispatcherQueue.TryEnqueue(Words);
    }

    public ChatListViewModel ViewModel { get; }

    private void LayOutNav(int columns)
    {
        if (Nav.ColumnDefinitions.Count == columns) return;
        Nav.ColumnDefinitions.Clear();
        for (var i = 0; i < columns; i++) Nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Nav.RowDefinitions.Clear();
        for (var i = 0; i < (Pages.Length + columns - 1) / columns; i++) Nav.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var index = 0;
        foreach (var button in Nav.Children.OfType<Button>())
        {
            Grid.SetColumn(button, index % columns);
            Grid.SetRow(button, index / columns);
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
        PcText.Text = $"PC agent: {(online ? "เชื่อมต่อแล้ว" : status)}";
    }

    private void OnSearch(object sender, RoutedEventArgs e) => Navigate?.Invoke("search");

    private void OnSetup(object sender, RoutedEventArgs e) => SetupRequested?.Invoke();

    private void OnChatClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ChatRow row) Open?.Invoke(row.Id);
    }

    private async void OnNewGroup(object sender, RoutedEventArgs e)
    {
        AgentFlyout.Hide();
        var title = new TextBox { Header = "ชื่อกลุ่ม" };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(title);
        content.Children.Add(new TextBlock { Text = "สมาชิก (คนแรกที่ติ๊กจะตอบเมื่อไม่ได้ @ ใคร)", FontSize = 12 });
        var boxes = ViewModel.Agents.Select(agent => (Box: new CheckBox { Content = agent.Shown }, agent.Name)).ToList();
        foreach (var (box, _) in boxes) content.Children.Add(box);
        var order = new List<string>();
        foreach (var (box, name) in boxes)
        {
            box.Checked += (_, _) => order.Add(name);
            box.Unchecked += (_, _) => order.Remove(name);
        }
        content.Children.Add(new TextBlock { Text = "เลือกอย่างน้อย 2 ตัว", FontSize = 12, Foreground = Theme.Brush("Muted") });
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = Theme.Element,
            Title = "สร้างแชตกลุ่ม",
            Content = new ScrollViewer { Content = content, MaxHeight = 480 },
            PrimaryButtonText = "สร้าง",
            CloseButtonText = "ยกเลิก",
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
            await new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = Theme.Element, Title = "สร้างกลุ่มไม่ได้", Content = problem, CloseButtonText = "ปิด" }.ShowAsync();
        }
    }

    private void OnAgentClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not AgentChoice agent) return;
        AgentFlyout.Hide();
        ViewModel.NewChat(agent.Name);
    }
}
