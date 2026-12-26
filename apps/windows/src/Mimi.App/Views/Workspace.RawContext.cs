using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Protocol;

namespace Mimi.App.Views;

/// <summary>
/// The page behind the Usage tab that shows the very text the session's model was given: the instructions, the
/// tools and every message, each folded to one line. The core takes secrets out before it answers. A block's text
/// is only put on screen when it is unfolded, because a session can hold a book's worth of it.
/// </summary>
internal sealed partial class Workspace
{
    /// <summary>How many blocks of a group are listed at first: the newest ones; the rest come on request.</summary>
    private const int RawRowsShown = 150;

    private Button? rawOpen;
    private ScrollViewer? usageScroll;
    private double usageOffset;
    private bool rawShown;
    private readonly StackPanel rawRows = new() { Spacing = 10, Padding = new Thickness(16, 12, 16, 16) };
    private RawContextView? rawPainted;
    private bool rawWaiting;
    /// <summary>The groups shown in full.</summary>
    private readonly HashSet<string> rawWhole = new(StringComparer.Ordinal);

    private void OpenRawContext()
    {
        if (code?.Timeline is null || usageScroll is null) return;
        usageOffset = usageScroll.VerticalOffset;
        rawShown = true;
        rawPainted = null;
        rawWaiting = false;
        rawWhole.Clear();
        usageScroll.Content = rawRows;
        usageScroll.ChangeView(null, 0, null, disableAnimation: true);
        StopTurnClock();
        code.AskRawContext();
        PaintUsagePane();
    }

    private void CloseRawContext()
    {
        if (!rawShown || usageScroll is null) return;
        rawShown = false;
        rawPainted = null;
        rawRows.Children.Clear();
        usageScroll.Content = usageRows;
        usageScroll.UpdateLayout();
        usageScroll.ChangeView(null, usageOffset, null, disableAnimation: true);
    }

    private void PaintRawContext()
    {
        var context = code?.RawContext;
        // The pane repaints with every step of a turn; the page only changes when other text came, so what is unfolded stays.
        if (context is null ? rawWaiting && code?.RawContextMissing != true : ReferenceEquals(context, rawPainted)) return;
        rawPainted = context;
        rawWaiting = context is null;
        rawRows.Children.Clear();
        rawRows.Children.Add(RawHead(context));
        if (context is null)
        {
            rawRows.Children.Add(Ui.Hint(code?.RawContextMissing == true ? Loc.T("workspace.raw_missing") : Loc.T("page.loading"), "Faint"));
            return;
        }
        rawRows.Children.Add(Ui.Hint(context.Source == "sent"
            ? Loc.T("workspace.raw_sent", ("model", context.Model), ("time", When(context.At)))
            : Loc.T("workspace.raw_rebuilt", ("model", context.Model))));
        rawRows.Children.Add(Ui.Hint(Loc.T("workspace.raw_secrets"), "Faint"));
        AddRawGroup(context, "system", Loc.T("workspace.raw_group_system"), block => block.Kind == "system");
        AddRawGroup(context, "tools", Loc.T("workspace.raw_group_tools"), block => block.Kind == "tool");
        AddRawGroup(context, "messages", Loc.T("workspace.raw_group_messages"), block => block.Kind is not ("system" or "tool"));
    }

    private static string When(string? at) =>
        DateTimeOffset.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var time)
            ? time.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
            : "–";

    private FrameworkElement RawHead(RawContextView? context)
    {
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Ui.IconButton("\uE72B", () => { CloseRawContext(); PaintUsagePane(); }, Loc.T("common.back"), id: "WorkspaceRawBack", size: 32));
        var title = Ui.Title(Loc.T("workspace.raw_title"), 14);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.TextWrapping = TextWrapping.Wrap;
        Grid.SetColumn(title, 1);
        head.Children.Add(title);
        if (context is not null)
        {
            var copy = Ui.Button(Loc.T("workspace.raw_copy"), () =>
            {
                if (App.PutOnClipboard(context.AsText())) App.Instance?.Toast(Loc.T("chat.copied"));
            }, id: "WorkspaceRawCopy");
            Grid.SetColumn(copy, 2);
            head.Children.Add(copy);
        }
        return head;
    }

    private void AddRawGroup(RawContextView context, string key, string title, Func<RawContextBlock, bool> belongs)
    {
        var blocks = context.BlockList.Where(belongs).ToList();
        if (blocks.Count == 0) return;
        var head = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        head.Children.Add(Ui.Section(title));
        head.Children.Add(new TextBlock
        {
            Text = Loc.T("workspace.raw_group_size", ("count", blocks.Count), ("tokens", Tokens(blocks.Sum(block => block.Tokens)))),
            FontSize = 12,
            Foreground = Theme.Brush("Faint"),
            HorizontalAlignment = HorizontalAlignment.Right,
        });
        rawRows.Children.Add(head);
        var list = new StackPanel { Spacing = 2 };
        AutomationProperties.SetAutomationId(list, $"WorkspaceRawGroup-{key}");
        rawRows.Children.Add(list);

        void Fill()
        {
            list.Children.Clear();
            var skipped = rawWhole.Contains(key) ? 0 : Math.Max(0, blocks.Count - RawRowsShown);
            if (skipped > 0)
            {
                list.Children.Add(Ui.Button(Loc.T("workspace.raw_earlier", ("count", skipped)), () =>
                {
                    rawWhole.Add(key);
                    Fill();
                }, "ghost"));
            }
            for (var i = skipped; i < blocks.Count; i++) list.Children.Add(RawRow(blocks[i], $"WorkspaceRaw-{key}-{i}"));
        }
        Fill();
    }

    /// <summary>One block: what it is, its size and its first words; a press unfolds the whole text.</summary>
    private static FrameworkElement RawRow(RawContextBlock block, string id)
    {
        var chevron = new FontIcon { Glyph = "\uE76C", FontSize = 10, Foreground = Theme.Brush("Muted") };
        var name = RawKind(block.Kind);
        if (block.Name is { Length: > 0 } called) name = block.Kind == "tool" ? called : $"{name} · {called}";
        var head = new StackPanel { Spacing = 1 };
        head.Children.Add(TokenRow(chevron, name, null, Tokens(block.Tokens)));
        var preview = new TextBlock
        {
            Text = FirstWords(block.Text),
            FontSize = 12,
            Foreground = Theme.Brush("Muted"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(18, 0, 0, 0),
        };
        head.Children.Add(preview);
        var button = new Button
        {
            Content = head,
            Style = Ui.Style("MimiGhostButton"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(6, 5, 6, 5),
            MinHeight = 0,
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, $"{name} {preview.Text}");
        var row = new StackPanel();
        row.Children.Add(button);
        FrameworkElement? body = null;
        button.Click += (_, _) =>
        {
            if (body is null)
            {
                body = RawText(block);
                AutomationProperties.SetAutomationId(body, $"{id}-text");
                row.Children.Add(body);
            }
            else body.Visibility = body.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            var open = body.Visibility == Visibility.Visible;
            chevron.Glyph = open ? "\uE70D" : "\uE76C";
            preview.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        };
        return row;
    }

    private static FrameworkElement RawText(RawContextBlock block)
    {
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(Ui.Mono(block.Text));
        if (block.CutChars is > 0 and var cut) stack.Children.Add(Ui.Hint(Loc.T("workspace.raw_cut", ("count", $"{cut:N0}")), "Faint"));
        return new Border
        {
            Child = stack,
            Background = Theme.Brush("Raised"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(18, 2, 0, 6),
        };
    }

    private static string FirstWords(string text)
    {
        var start = text.AsSpan(0, Math.Min(text.Length, 400)).ToString();
        return string.Join(' ', start.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) is { Length: > 0 } words ? words : "–";
    }

    private static string RawKind(string kind) => kind switch
    {
        "system" => Loc.T("workspace.raw_kind_system"),
        "user" => Loc.T("workspace.raw_kind_user"),
        "assistant" => Loc.T("workspace.raw_kind_assistant"),
        "thinking" => Loc.T("workspace.raw_kind_thinking"),
        "tool-call" => Loc.T("workspace.raw_kind_call"),
        "tool-result" => Loc.T("workspace.raw_kind_result"),
        "file" => Loc.T("workspace.raw_kind_file"),
        _ => kind,
    };
}
