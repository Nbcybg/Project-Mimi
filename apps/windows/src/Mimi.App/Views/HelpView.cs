using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;

namespace Mimi.App.Views;

/// <summary>
/// The in-app user guide (Page.Help): a searchable list of topics from <see cref="HelpCatalog"/> over a
/// scroll, each an expander with its paragraphs, a tip box, related-topic buttons and a button to the
/// page the topic is about. The header "?" button opens it at the current page's topic; a label's "?"
/// button can open it at a topic too (App.ShowHelp). Built once at launch like the manage pages, and
/// rebuilt on a language change.
/// </summary>
internal sealed class HelpView : UserControl
{
    private readonly Action<string> goToPage;
    private readonly TextBox search = new() { IsSpellCheckEnabled = false };
    private readonly Button shortcuts;
    private readonly StackPanel list = new() { Spacing = 8 };
    private readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Dictionary<string, Expander> topics = [];
    private string? pendingTopic;

    /// <param name="goToPage">Where a topic's "open page" button goes (App routes the keys: "settings", "hub:models", …).</param>
    public HelpView(Action<string> goToPage)
    {
        this.goToPage = goToPage;
        var root = new Grid { RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = new GridLength(1, GridUnitType.Star) } } };
        AutomationProperties.SetAutomationId(search, "HelpSearch");
        AutomationProperties.SetName(search, Loc.T("help.title"));
        search.PlaceholderText = Loc.T("help.search_placeholder");
        search.Margin = new Thickness(12, 10, 12, 4);
        search.TextChanged += (_, _) => Rebuild();
        var lead = new TextBlock
        {
            Text = Loc.T("help.lead"),
            Style = (Style)Application.Current.Resources["MimiCaption"],
            Margin = new Thickness(12, 0, 12, 8),
        };
        AutomationProperties.SetAutomationId(lead, "HelpLead");
        // Every key the app answers to is one click from the guide (Ctrl+/ opens it too).
        shortcuts = Ui.Button(Loc.T("shortcuts.title"), () => _ = ShortcutDialog.ShowAsync(XamlRoot, Mimi.Core.ViewModels.ChatViewModel.SwapsKeys(App.Instance?.Session?.UiValue("mimi.ctrlEnterQueue"))), "ghost", "help-shortcuts");
        shortcuts.HorizontalAlignment = HorizontalAlignment.Left;
        shortcuts.Margin = new Thickness(12, 0, 12, 8);
        scroll.Content = list;
        Grid.SetRow(lead, 1);
        Grid.SetRow(shortcuts, 2);
        Grid.SetRow(scroll, 3);
        list.Margin = new Thickness(12, 2, 12, 16);
        root.Children.Add(search);
        root.Children.Add(lead);
        root.Children.Add(shortcuts);
        root.Children.Add(scroll);
        Content = root;

        // The page is built once (like the manage pages): redraw its words when the language changes.
        Loc.Changed += () => DispatcherQueue?.TryEnqueue(() =>
        {
            search.PlaceholderText = Loc.T("help.search_placeholder");
            AutomationProperties.SetName(search, Loc.T("help.title"));
            lead.Text = Loc.T("help.lead");
            shortcuts.Content = Loc.T("shortcuts.title");
            Rebuild(pendingTopic);
        });
        Rebuild();
    }

    /// <summary>Opens the guide at one topic: clears the search, expands it and scrolls it into view.</summary>
    public void Open(string? topicId)
    {
        pendingTopic = topicId;
        if (search.Text.Length > 0) search.Text = "";
        Rebuild(topicId);
        if (topicId is null) search.Focus(FocusState.Programmatic);
    }

    private void Rebuild(string? focusTopic = null)
    {
        topics.Clear();
        list.Children.Clear();
        var found = HelpCatalog.Search(search.Text);
        foreach (var topic in found)
        {
            var card = Card(topic);
            topics[topic.Id] = card;
            list.Children.Add(card);
        }
        if (found.Count == 0)
        {
            list.Children.Add(new TextBlock
            {
                Text = Loc.T("help.no_results"),
                Style = (Style)Application.Current.Resources["MimiCaption"],
                Margin = new Thickness(2, 12, 2, 0),
            });
        }
        var wanted = focusTopic ?? pendingTopic;
        if (wanted is not null && topics.TryGetValue(wanted, out var expander))
        {
            expander.IsExpanded = true;
            // Scrolling to it needs the expanded card laid out; the queue runs after this rebuild.
            DispatcherQueue?.TryEnqueue(() => expander.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 }));
            pendingTopic = null;
        }
    }

    private Expander Card(HelpTopic topic)
    {
        var body = new StackPanel { Spacing = 8, Margin = new Thickness(12, 4, 12, 12) };
        foreach (var paragraph in topic.Body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var line in paragraph.Split('\n'))
            {
                if (line.Length == 0) continue;
                body.Children.Add(new TextBlock
                {
                    Text = line,
                    FontSize = 13,
                    Foreground = Theme.Brush("Ink2"),
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                });
            }
        }
        if (topic.Tip is { Length: > 0 } tip)
        {
            var tipBox = new StackPanel { Spacing = 2 };
            tipBox.Children.Add(new TextBlock
            {
                Text = Loc.T("help.tip_title"),
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Theme.Brush("AccentText"),
            });
            tipBox.Children.Add(new TextBlock
            {
                Text = tip,
                FontSize = 13,
                Foreground = Theme.Brush("Ink2"),
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            });
            body.Children.Add(new Border
            {
                Child = tipBox,
                Background = Theme.Brush("AccentSoft"),
                BorderBrush = Theme.Brush("Accent"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 8, 10, 8),
            });
        }
        var related = topic.Related.Select(HelpCatalog.ById).Where(found => found is not null).Select(found => found!).ToList();
        if (related.Count > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = Loc.T("help.related"),
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Theme.Brush("Muted"),
                Margin = new Thickness(0, 4, 0, 0),
            });
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var other in related)
            {
                var id = other.Id;
                row.Children.Add(Ui.Button(other.Title, () => Open(id), "ghost", $"help-topic-{id}"));
            }
            body.Children.Add(row);
        }
        if (topic.GoTo is { Length: > 0 } goTo)
        {
            var page = PageName(goTo);
            body.Children.Add(Ui.Button(Loc.T("help.open_page", ("page", page)), () => goToPage(goTo), "ghost", $"help-goto-{topic.Id}"));
        }
        var expander = new Expander
        {
            Header = topic.Title,
            Content = body,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(expander, $"help-{topic.Id}");
        AutomationProperties.SetName(expander, topic.Title);
        Motion.Accordion(expander);
        return expander;
    }

    /// <summary>The name of the page a topic's GoTo key opens, in the language on screen (the keys App routes).</summary>
    private static string PageName(string goTo) => goTo.Split(':')[0] switch
    {
        "chats" => Loc.T("common.chat"),
        "agents" => Loc.T("common.assistants"),
        "hub" => Loc.T("common.shared_hub"),
        "workflows" => Loc.T("common.automation"),
        "settings" => Loc.T("common.settings"),
        "workspace" => Loc.T("common.files_and_browser"),
        "setup" => Loc.T("main.setup_wizard"),
        "inbox" => Loc.T("common.notifications"),
        "overseer" => Loc.T("common.setup_assistant"),
        _ => Loc.T("common.chat"),
    };
}
