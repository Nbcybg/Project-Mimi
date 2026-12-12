using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Chat;
using Mimi.Core.Protocol;

namespace Mimi.App.Views;

/// <summary>
/// The agent's questions (<c>ask_user</c>): one tab per question, answers to pick from, a box for your own words,
/// and Send once every question has an answer. All of its state is in the <see cref="QuestionDraft"/>.
/// </summary>
public sealed partial class QuestionCard : UserControl
{
    private QuestionDraft? draft;
    private string who = "";
    private TextBox? own;
    private bool typing;
    private Button? submit;
    private readonly List<ToggleButton> tabs = [];

    /// <summary>Called with the request id and the answers, or null when the card is closed without answering.</summary>
    public Action<string, IReadOnlyList<QuestionAnswer>?>? Answer { get; set; }

    public QuestionDraft? Draft
    {
        get => draft;
        set
        {
            if (ReferenceEquals(draft, value)) return;
            draft = value;
            typing = false;
            Build();
        }
    }

    public string Who
    {
        get => who;
        set
        {
            if (who == value) return;
            who = value;
            Build();
        }
    }

    /// <summary>For a view that takes the card off screen and puts it back: the words box gets its caret again.</summary>
    public void KeepFocus()
    {
        if (!typing) return;
        DispatcherQueue.TryEnqueue(() => own?.Focus(FocusState.Programmatic));
    }

    private void Build()
    {
        tabs.Clear();
        own = null;
        if (draft is null || draft.Count == 0)
        {
            Content = null;
            return;
        }
        var at = Math.Clamp(draft.Tab, 0, draft.Count - 1);
        var question = draft.Request.QuestionList[at];
        var id = draft.Request.Id;

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Ui.Hint(who.Length > 0 ? $"{who} · {Loc.T("chat.question_title")}" : Loc.T("chat.question_title"), "Warn"));

        if (draft.Count > 1)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            for (var index = 0; index < draft.Count; index++)
            {
                var number = index;
                var tab = new ToggleButton { IsChecked = index == at, Content = TabText(index) };
                tab.Click += (_, _) =>
                {
                    draft.Tab = number;
                    typing = false;
                    Build();
                };
                AutomationProperties.SetAutomationId(tab, $"QuestionTab-{number}");
                tabs.Add(tab);
                row.Children.Add(tab);
            }
            body.Children.Add(new ScrollViewer
            {
                Content = row,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollMode = ScrollMode.Disabled,
            });
        }

        body.Children.Add(new TextBlock { Text = question.Question, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink") });
        if (question.MultiSelect) body.Children.Add(Ui.Hint(Loc.T("chat.question_many"), "Faint"));

        var choices = new StackPanel { Spacing = 2 };
        var buttons = new List<(ToggleButton Button, string Label)>();
        var showing = false; // setting IsChecked from the draft must not write back to it
        void Show()
        {
            showing = true;
            foreach (var (button, label) in buttons) button.IsChecked = draft.IsPicked(at, label);
            showing = false;
        }
        for (var index = 0; index < question.OptionList.Count; index++)
        {
            var option = question.OptionList[index];
            var words = new StackPanel { Children = { new TextBlock { Text = option.Label, TextWrapping = TextWrapping.Wrap } } };
            if (!string.IsNullOrEmpty(option.Description)) words.Children.Add(Ui.Hint(option.Description, "Muted"));
            ToggleButton choice = question.MultiSelect ? new CheckBox() : new RadioButton { GroupName = $"{id}:{at}" };
            choice.Content = words;
            choice.HorizontalAlignment = HorizontalAlignment.Stretch;
            AutomationProperties.SetName(choice, option.Label);
            AutomationProperties.SetAutomationId(choice, $"QuestionOption-{index}");
            void Changed()
            {
                if (showing) return;
                draft.Pick(at, option.Label, choice.IsChecked == true);
                if (!question.MultiSelect && choice.IsChecked == true && own is not null) own.Text = draft.Other(at);
                Refresh();
            }
            choice.Checked += (_, _) => Changed();
            choice.Unchecked += (_, _) => Changed();
            buttons.Add((choice, option.Label));
            choices.Children.Add(choice);
        }
        body.Children.Add(choices);

        own = new TextBox
        {
            Text = draft.Other(at),
            PlaceholderText = Loc.T("chat.question_own"),
            TextWrapping = TextWrapping.Wrap,
            MaxLength = 2000,
        };
        var box = own;
        box.TextChanged += (_, _) =>
        {
            if (box.Text == draft.Other(at)) return;
            draft.Type(at, box.Text);
            Show();
            Refresh();
        };
        box.GotFocus += (_, _) => typing = true;
        // Taken off screen it loses focus without the person leaving it: only a move while on screen counts.
        box.LostFocus += (_, _) =>
        {
            if (box.IsLoaded) typing = false;
        };
        AutomationProperties.SetAutomationId(box, "QuestionOwn");
        body.Children.Add(box);

        submit = Ui.Button(Loc.T("chat.question_send"), () =>
        {
            if (!draft.CanSubmit) return;
            var answers = draft.Answers();
            draft.Sent = true;
            Refresh();
            Answer?.Invoke(id, answers);
        }, "pri", "QuestionSend");
        var skip = Ui.Button(Loc.T("chat.question_skip"), () => Answer?.Invoke(id, null), "ghost", "QuestionSkip");
        body.Children.Add(Ui.Row(8, submit, skip));

        var card = new Border
        {
            Child = body,
            Background = Theme.Brush("Bg"),
            BorderBrush = Theme.Brush("Warn"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
        };
        AutomationProperties.SetAutomationId(card, "QuestionCard");
        Content = card;
        Show();
        Refresh();
    }

    private string TabText(int index)
    {
        var header = draft!.Request.QuestionList[index].Header;
        return draft.Answered(index) ? $"✓ {header}" : header;
    }

    private void Refresh()
    {
        if (draft is null) return;
        for (var index = 0; index < tabs.Count; index++) tabs[index].Content = TabText(index);
        if (submit is not null) submit.IsEnabled = draft.CanSubmit;
    }
}
