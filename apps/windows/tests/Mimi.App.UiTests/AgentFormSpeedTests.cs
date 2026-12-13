using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Mimi.App.UiTests;

/// <summary>
/// The agent form listed every tool of the core as a CheckBox (and every chosen tool as a ComboBox) and drew them all
/// again for each answer of the core — opening it took seconds, and slower every time until the app gave up.
/// Run it against a test core whose agent <c>test</c> lists many tools (the core has about 400):
/// <c>tools:</c> in <c>user/agents/test/agent.md</c>. With few tools it passes without proving much.
/// </summary>
public sealed partial class SignInChatMusicTests
{
    [CoreFact]
    public void Opening_an_agent_form_again_and_again_stays_quick()
    {
        var window = Launch();
        SignIn(window);
        var times = new List<long>();
        for (var round = 0; round < 8; round++)
        {
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ผู้ช่วย");
            var agentRow = Retry(() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
                .FirstOrDefault(button => (button.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("agents-row-", StringComparison.Ordinal)), "an agent row", 30);
            var clock = Stopwatch.StartNew();
            try
            {
                agentRow.AsButton().Invoke();
            }
            catch (Exception)
            {
                var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } shots ? shots : Path.GetTempPath();
                Shot(window, "agentform-failure");
                File.WriteAllLines(Path.Combine(dir, "mimi-ui-agentform-failure.txt"),
                    window.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} id={element.Properties.AutomationId.ValueOrDefault} name={element.Properties.Name.ValueOrDefault} offscreen={element.Properties.IsOffscreen.ValueOrDefault} rect={element.Properties.BoundingRectangle.ValueOrDefault}")
                        .Prepend($"round {round}"));
                throw;
            }
            Retry(() => TextContaining(window, "เครื่องมือ / Quick Work"), "the agent's tools", 60);
            times.Add(clock.ElapsedMilliseconds);
            ById(window, "BackButton", 10).AsButton().Invoke();
            Thread.Sleep(300);
        }
        // Before the fix the eighth open took over 4 s and each was slower than the last.
        Assert.True(times.Skip(1).All(ms => ms < 3000), $"opening times (ms): {string.Join(", ", times)}");
    }
}
