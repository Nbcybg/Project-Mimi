using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Mimi.App.UiTests;

/// <summary>
/// ขั้น FlaUI ของเมนูข้อความที่ยังไม่มีในทัวร์เดิม (แผน 2026-12-05 ข้อ 5.2): รีแอ็กชันไป-กลับผ่าน core จริง
/// — ส่งต่อ/ค้นหา session เก่า/การ์ดขออนุญาต ยังเป็นขั้นมือใน docs/native/windows-qa-checklist.md
/// (ต้องมี mock LLM ที่เรียกเครื่องมือ และต้องรันบนเครื่องที่มีจอจริง)
/// </summary>
public sealed partial class SignInChatMusicTests
{
    /// <summary>Opens the newest message's menu (the popup belongs to the app, not always to the window).</summary>
    private void OpenMessageMenu(Window window)
    {
        var more = Retry(() => window.FindAllDescendants(cf => cf.ByName("ตัวเลือกข้อความ")).LastOrDefault(), "a message's menu button", 30);
        more.AsButton().Invoke();
    }

    /// <summary>The menu items, from the window and its popups.</summary>
    private IEnumerable<AutomationElement> MenuItems(Window window) =>
        window.FindAllDescendants(cf => cf.ByControlType(ControlType.MenuItem))
            .Concat(app!.GetAllTopLevelWindows(automation).SelectMany(top => top.FindAllDescendants(cf => cf.ByControlType(ControlType.MenuItem))));

    private static bool IsItem(AutomationElement element, string ending, string? notEndingWith) =>
        (element.Properties.Name.ValueOrDefault ?? "") is { } name
        && name.EndsWith(ending, StringComparison.Ordinal)
        && (notEndingWith is null || !name.EndsWith(notEndingWith, StringComparison.Ordinal));

    /// <summary>Opens the menu and picks the item whose label ends with <paramref name="ending"/> (emoji-safe).</summary>
    private void MessageMenuEndingWith(Window window, string ending, string? notEndingWith = null)
    {
        OpenMessageMenu(window);
        var entry = Retry(() => MenuItems(window).FirstOrDefault(element => IsItem(element, ending, notEndingWith)), $"menu item ending with {ending}");
        if (entry.Patterns.Invoke.IsSupported) entry.Patterns.Invoke.Pattern.Invoke();
        else entry.Click();
    }

    /// <summary>Opens the menu, says what it holds, and closes it again.</summary>
    private bool MenuShows(Window window, string ending, string? notEndingWith = null)
    {
        OpenMessageMenu(window);
        var shown = MenuItems(window).Any(element => IsItem(element, ending, notEndingWith));
        FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.ESCAPE);
        Thread.Sleep(200);
        return shown;
    }

    [CoreFact]
    public void A_reaction_goes_to_the_core_and_the_menu_shows_it_can_be_taken_away()
    {
        var window = Launch();
        SignIn(window);
        OpenAChat(window);
        var stamp = DateTime.Now.ToString("HHmmss");
        Type(ById(window, "Composer", 30), $"ทดสอบรีแอ็กชัน {stamp}");
        ById(window, "SendButton").AsButton().Invoke();
        Retry(() => TextContaining(window, $"ทดสอบรีแอ็กชัน {stamp}"), "my message");
        Retry(() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Any(element =>
            (element.Properties.Name.ValueOrDefault ?? "").Contains(stamp, StringComparison.Ordinal)
            && (element.Properties.Name.ValueOrDefault ?? "").Contains("streaming", StringComparison.Ordinal)) ? window : null, "the whole answer", 60);
        Retry(() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).All(element =>
            !(element.Properties.Name.ValueOrDefault ?? "").Contains("กำลังตอบ", StringComparison.Ordinal)) ? window : null, "the answer stored", 30);

        // Like: the core answers with message-marks, so the same menu then offers to take it away.
        MessageMenuEndingWith(window, "ถูกใจ", notEndingWith: "เลิกถูกใจ");
        Retry(() => MenuShows(window, "เลิกถูกใจ") ? window : null, "the like in the core", 30);
        Shot(window, "reaction");

        // Take it away again, so a next run starts without a reaction on the answer.
        MessageMenuEndingWith(window, "เลิกถูกใจ");
        Retry(() => MenuShows(window, "ถูกใจ", notEndingWith: "เลิกถูกใจ") ? window : null, "the reaction gone", 30);
    }
}
