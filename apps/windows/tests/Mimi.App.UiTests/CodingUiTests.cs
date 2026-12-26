using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Mimi.App.UiTests;

/// <summary>
/// Coding work given from a chat: the favourite models in Settings, the confirmation cards, the report that comes back
/// and opens its session in the Workspace, and the strip of an unattended job. It needs tests/tools/mock-llm.cjs and a
/// core that may use the folder (ALLOWED_DIRS holds %TEMP%, or MIMI_UI_TEST_PROJECTS names a folder it allows).
/// </summary>
public sealed partial class SignInChatMusicTests
{
    private void OpenTestChat(Window window)
    {
        bool Open() => window.FindFirstDescendant(cf => cf.ByAutomationId("Composer")) is not null;
        void ClickUntilOpen(AutomationElement target)
        {
            for (var tries = 0; tries < 4 && !Open(); tries++)
            {
                window.SetForeground();
                target.Click();
                for (var wait = 0; wait < 20 && !Open(); wait++) Thread.Sleep(150);
            }
        }
        // The agent's chat (a new one when it has none).
        var newChat = ById(window, "NewChatButton");
        Retry(() => newChat.IsEnabled ? newChat : null, "agents loaded").AsButton().Patterns.Invoke.PatternOrDefault?.Invoke();
        // The list takes a moment to open: a second press at once would only close it again.
        // (window.Popup does not know WinUI's popup windows, so the agent is known by its own row in the list of agents:
        // a row of the chat list, whoever's chat it is, never counts.)
        AutomationElement? Agent() => app!.GetAllTopLevelWindows(automation).Append(window)
            .Select(top => top.FindFirstDescendant(cf => cf.ByAutomationId("AgentList")))
            .FirstOrDefault(list => list is not null)?
            .FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .FirstOrDefault(row => (row.Properties.Name.ValueOrDefault ?? "").Split(' ')[0] == "test");
        for (var wait = 0; wait < 15 && Agent() is null; wait++) Thread.Sleep(150);
        if (Agent() is null) newChat.Click();
        var agent = Retry(Agent, "agent in the new-chat list");
        Thread.Sleep(700);
        ClickUntilOpen(agent);
        ById(window, "Composer", 30);
    }

    [CoreFact]
    public void Coding_work_from_a_chat_has_favourite_models_cards_a_report_and_the_session_opens()
    {
        var root = Environment.GetEnvironmentVariable("MIMI_UI_TEST_PROJECTS") is { Length: > 0 } given ? given : Path.GetTempPath();
        var project = Path.Combine(root, $"mimi-coding-{Guid.NewGuid():N}"[..(13 + 8)]);
        var window = Launch();
        try
        {
            SignIn(window);

            // Settings: a favourite model with what it is good for, saved to the core.
            ById(window, "nav-settings").AsButton().Invoke();
            Press(ById(window, "setcard-defaults"));
            var add = ById(window, "CodingAdd", 30);
            add.Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView();
            // The test core is a throwaway one: start with no favourites (the same model twice is saved once).
            Thread.Sleep(1000);
            while (window.FindFirstDescendant(cf => cf.ByAutomationId("CodingRemove")) is { } old) Press(old);
            Press(ById(window, "CodingAdd"));
            Press(ById(window, "CodingModel"));
            Press(Retry(() => window.FindAllDescendants().FirstOrDefault(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("CodingModel-", StringComparison.Ordinal)), "a model to choose", 10));
            Type(window.FindAllDescendants(cf => cf.ByAutomationId("CodingNote")).Last(), "ถูก ใช้เขียนโค้ดเยอะ ๆ");
            // This card's own line: other cards of the page say "saved" too.
            void Saved(int rows) => Retry(() =>
                window.FindFirstDescendant(cf => cf.ByAutomationId("CodingStatus"))?.Name == "บันทึกแล้ว"
                && window.FindAllDescendants(cf => cf.ByAutomationId("CodingNote")).Length == rows ? window : null, $"saved with {rows} rows", 30);
            Press(ById(window, "CodingSave"));
            Saved(1);
            // Focus brings the card into view for its picture.
            ById(window, "CodingSave").Focus();
            Shot(window, "coding-settings");
            // Out again, so a next run starts as this one did.
            Press(window.FindAllDescendants(cf => cf.ByAutomationId("CodingRemove")).Last());
            Press(ById(window, "CodingSave"));
            Saved(0);
            ById(window, "BackButton").AsButton().Invoke();
            ById(window, "ChatsButton").AsButton().Invoke();
            ById(window, "ChatList");

            // The chat: each step that changes something is a card of its own.
            OpenTestChat(window);
            void Say(string words)
            {
                Type(ById(window, "Composer", 30), words);
                ById(window, "SendButton").AsButton().Invoke();
            }
            AutomationElement Allow() => Retry(() => window.FindAllDescendants(cf => cf.ByAutomationId("AllowOnce")).LastOrDefault(button => button.IsEnabled), "the permission card", 40);

            Say($"#prepare {project}");
            var allow = Allow();
            Shot(window, "coding-card-folder");
            Press(allow);
            Retry(() => TextContaining(window, "จะรายงานในแชตนี้"), "the folder made", 40);
            Retry(() => File.Exists(Path.Combine(project, "PLAN.md")) ? window : null, "PLAN.md", 30);

            Say($"#plan-session {project}");
            Press(Allow());

            // The report arrives in this chat on its own, with a button that opens the session.
            // This run's card: the chat may already hold cards of earlier runs. Its folder line is the path alone.
            var open = Retry(() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Any(text => text.Properties.Name.ValueOrDefault == project)
                ? window.FindAllDescendants(cf => cf.ByAutomationId("CodeReportOpen")).LastOrDefault() : null, "the report card", 60);
            Thread.Sleep(1000);
            Shot(window, "coding-report");
            Press(open);
            var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
            workspace.SetForeground();
            Retry(() => TextContaining(workspace, Path.GetFileName(project)), "this run's session", 40);
            Retry(() => TextContaining(workspace, "แผนแก้ปุ่ม") ?? TextContaining(workspace, "#plan"), "the session's conversation", 40);
            Thread.Sleep(1000);
            // A job that is not over (when the core has one) has its strip, with a stop button.
            if (workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceJob")) is not null) Assert.NotNull(workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceJobStop")));
            Shot(workspace, "coding-workspace");
            workspace.Close();
        }
        catch (Exception)
        {
            var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } shots ? shots : Path.GetTempPath();
            try
            {
                WindowShot.Save(window, Path.Combine(dir, "mimi-ui-coding-failure.png"));
                File.WriteAllLines(Path.Combine(dir, "mimi-ui-coding-failure.txt"),
                    window.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} id={element.Properties.AutomationId.ValueOrDefault} name={element.Properties.Name.ValueOrDefault}"));
            }
            catch (Exception)
            {
            }
            throw;
        }
        finally
        {
            try
            {
                if (Directory.Exists(project)) Directory.Delete(project, true);
            }
            catch (IOException)
            {
            }
        }
    }
}
