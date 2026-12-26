using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;

namespace Mimi.App.UiTests;

/// <summary>
/// Sections that fold open. Their words were in the tree but invisible once (an animation without a target threw on every
/// opening, and the app swallows such errors), so this reads the app's own error note besides looking at the state.
/// </summary>
public sealed partial class SignInChatMusicTests
{
    [CoreFact]
    public void A_help_topic_opens_and_closes_without_an_error()
    {
        var given = Environment.GetEnvironmentVariable("MIMI_DEBUG_LOG");
        var log = Path.Combine(Path.GetTempPath(), $"mimi-help-{Guid.NewGuid():N}.log");
        Environment.SetEnvironmentVariable("MIMI_DEBUG_LOG", log);
        try
        {
            var window = Launch();
            SignIn(window);
            window.SetForeground();
            ById(window, "HelpButton").Click();
            var topic = Retry(() => window.FindAllDescendants().FirstOrDefault(element =>
                (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("help-", StringComparison.Ordinal)
                && element.Patterns.ExpandCollapse.IsSupported && !element.IsOffscreen
                && element.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value == ExpandCollapseState.Collapsed), "a closed topic");
            var head = topic.BoundingRectangle;
            var middle = new System.Drawing.Point(head.X + head.Width / 2, head.Y + 20);
            Mouse.Click(middle);
            Retry(() => topic.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value == ExpandCollapseState.Expanded ? topic : null, "the topic open", 10);
            Shot(window, "help-topic-open");
            Mouse.Click(middle);
            Retry(() => topic.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value == ExpandCollapseState.Collapsed ? topic : null, "the topic closed", 10);
            Thread.Sleep(500);
            Assert.DoesNotContain("unhandled", File.Exists(log) ? File.ReadAllText(log) : "", StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MIMI_DEBUG_LOG", given);
            File.Delete(log);
        }
    }
}
