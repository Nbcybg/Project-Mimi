using FlaUI.Core.AutomationElements;

namespace Mimi.App.UiTests;

/// <summary>
/// The wide-window layout (the portrait-first fixes): the chat list capped instead of stretched, the
/// direct/groups chips equal in every language, the chat settings flyout split by part, the normal chat
/// header, and the narrow settings page surviving a window shrink while it is open.
/// Shots land in MIMI_UI_TEST_SHOTS like the other tours.
/// </summary>
public sealed partial class SignInChatMusicTests
{
    [CoreFact]
    public void Wide_window_layout_and_chat_settings_parts()
    {
        var window = Launch();
        var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS")!;
        // Flyouts are their own top-level windows: search them all, and the main window too.
        AutomationElement FindEverywhere(string id, int seconds = 30) =>
            Retry(() => app!.GetAllTopLevelWindows(automation).Append(window).Select(top => top.FindFirstDescendant(cf => cf.ByAutomationId(id))).FirstOrDefault(found => found is not null), id, seconds);
        void ScreenShot(string name) => FlaUI.Core.Capturing.Capture.Screen().ToFile(Path.Combine(dir, $"mimi-ui-{name}.png"));
        try
        {
            SignIn(window);
            Thread.Sleep(1200);
            Shot(window, "wide-home-narrow");

            // Wide: the list column is capped and centred, the bottom nav is one row.
            window.Patterns.Transform.Pattern.Resize(1440, 920);
            window.Patterns.Transform.Pattern.Move(10, 10);
            Thread.Sleep(900);
            Shot(window, "wide-home");

            OpenAChat(window);
            Thread.Sleep(1000);
            // Solo screen: an agent with no picture of its own shows the orb stand-in, not a void.
            Shot(window, "wide-solo");

            // The settings flyout, look tab split by part: background shows its picker without scrolling.
            ById(window, "RailButton").AsButton().Invoke();
            Thread.Sleep(1200);
            Press(FindEverywhere("rail-look"));
            Thread.Sleep(900);
            Press(FindEverywhere("rail-look-tab-background"));
            Thread.Sleep(900);
            Press(FindEverywhere("chat-bg-preset"));
            Thread.Sleep(1200);
            ScreenShot("wide-rail-bg");
            Press(FindEverywhere("rail-info"));
            Thread.Sleep(900);
            ScreenShot("wide-rail-info");

            // Hide the character: the normal header and the always-present send button.
            Press(FindEverywhere("rail-look"));
            Thread.Sleep(700);
            Press(FindEverywhere("rail-look-tab-character"));
            Thread.Sleep(700);
            Press(FindEverywhere("chat-character-False"));
            Thread.Sleep(1000);
            Shot(window, "wide-normal-chat");

            // Narrow settings page, then shrink the window under it: the column must wrap, not clip.
            window.Patterns.Transform.Pattern.Resize(560, 900);
            Thread.Sleep(900);
            ById(window, "RailButton").AsButton().Invoke();
            Thread.Sleep(1200);
            Shot(window, "mid560-settings");
            window.Patterns.Transform.Pattern.Resize(480, 900);
            Thread.Sleep(1000);
            Shot(window, "mid480-settings-resized");
        }
        catch (Exception)
        {
            try { WindowShot.Save(window, Path.Combine(dir, "mimi-ui-wide-failure.png")); } catch { }
            throw;
        }
    }
}
