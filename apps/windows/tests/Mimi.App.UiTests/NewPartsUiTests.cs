using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Mimi.App.UiTests;

/// <summary>2026-12-14: the shortcut list, the settings width, the skill page's import buttons and the
/// merged "status and context" page. Shots land in MIMI_UI_TEST_SHOTS.</summary>
public sealed partial class SignInChatMusicTests
{
    [CoreFact]
    public void The_shortcut_list_the_skill_imports_and_status_and_context_open()
    {
        var window = Launch();
        try
        {
            SignIn(window);

            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ปุ่มลัด");
            var dialogTitle = Retry(() => window.FindFirstDescendant(cf => cf.ByName("Ctrl+Shift+W")), "the shortcut list");
            Assert.NotNull(dialogTitle);
            Shot(window, "new-shortcuts");
            ByName(window, "ปิด").AsButton().Invoke();

            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ตั้งค่า Mimi");
            Thread.Sleep(1200);
            Shot(window, "new-settings");
            // A page of the menu fills the window too, not only the list of cards.
            ById(window, "setcard-prefs").AsButton().Invoke();
            Thread.Sleep(1200);
            Shot(window, "new-settings-page");

            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ของกลาง");
            ById(window, "hubcard-skills").AsButton().Invoke();
            Assert.NotNull(ById(window, "import-folder-skills"));
            Shot(window, "new-skills");

            ById(window, "ChatsButton").AsButton().Invoke();
            var newChat = ById(window, "NewChatButton");
            Retry(() => newChat.IsEnabled ? newChat : null, "agents loaded");
            newChat.AsButton().Invoke();
            var agent = Retry(() => app!.GetAllTopLevelWindows(automation).Append(window).SelectMany(top => top.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))).FirstOrDefault(), "agent in the new-chat list");
            Thread.Sleep(700);
            for (var tries = 0; tries < 4 && window.FindFirstDescendant(cf => cf.ByAutomationId("Composer")) is null; tries++)
            {
                window.SetForeground();
                agent.Click();
                for (var wait = 0; wait < 20 && window.FindFirstDescendant(cf => cf.ByAutomationId("Composer")) is null; wait++) Thread.Sleep(150);
            }
            Type(ById(window, "Composer", 30), "ทดสอบ context");
            ById(window, "SendButton").AsButton().Invoke();
            Retry(() => TextContaining(window, "streaming"), "the answer", 60);
            Thread.Sleep(1500);
            ById(window, "RailButton").AsButton().Invoke();
            Retry(() => window.FindFirstDescendant(cf => cf.ByAutomationId("rail-status")), "the settings page").AsButton().Invoke();
            var half = FindEverywhere(window, "half-context");
            if (half.Patterns.Toggle.IsSupported) half.Patterns.Toggle.Pattern.Toggle();
            else half.AsButton().Invoke();
            Retry(() => TextContaining(window, "System prompt"), "the breakdown", 30);
            Shot(window, "new-context");
        }
        catch (Exception)
        {
            Shot(window, "new-failure");
            throw;
        }
    }
}
