using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;

namespace Mimi.App.UiTests;

/// <summary>Skips unless the test core speaks through the mock (MIMI_UI_TEST_SPEECH = the mock's address; apps/windows/README.md).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class SpeechFactAttribute : FactAttribute
{
    public SpeechFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MIMI_UI_TEST_CORE")) || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MIMI_UI_TEST_SPEECH")))
        {
            Skip = "set MIMI_UI_TEST_SPEECH to the mock's address, with a test core whose speech model is the mock";
        }
    }
}

/// <summary>Enter while an answer comes in waits its turn, Ctrl+Enter cuts in; a side room; the credits.</summary>
public sealed partial class SignInChatMusicTests
{
    /// <summary>Real key presses in the chat's box, only while the chat is in front.</summary>
    private void ChatKeys(Window window, string words, params VirtualKeyShort[] keys)
    {
        window.SetForeground();
        var box = ById(window, "Composer").AsTextBox();
        box.Text = words;
        box.Focus();
        Thread.Sleep(250);
        Assert.True(GetForegroundWindow() == window.Properties.NativeWindowHandle.Value, "the chat must be in front for key presses");
        Keyboard.TypeSimultaneously(keys);
        Thread.Sleep(400);
    }

    [CoreFact]
    public void Enter_waits_for_the_answer_and_Ctrl_Enter_cuts_in()
    {
        var window = Launch();
        SignIn(window);
        OpenTestChat(window);
        SayInChat(window, "#long");
        Retry(() => TextContaining(window, "ประโยคที่ 3 "), "the long answer coming in", 30);

        ChatKeys(window, "ข้อความหนึ่ง", VirtualKeyShort.ENTER);
        Retry(() => TextContaining(window, "รอคิว 1 ข้อความ"), "Enter queues", 10);
        SayInChat(window, "ข้อความสอง");
        Retry(() => TextContaining(window, "รอคิว 2 ข้อความ"), "the send button queues", 10);
        ScreenShot(window, "chat-queue");
        // The answer went on meanwhile.
        Assert.NotNull(window.FindFirstDescendant(cf => cf.ByAutomationId("StopButton")));

        ChatKeys(window, "แทรกเลย", VirtualKeyShort.CONTROL, VirtualKeyShort.ENTER);
        Retry(() => TextContaining(window, "คุณพิมพ์ว่า: \"แทรกเลย\""), "Ctrl+Enter is answered", 40);
        // Ahead of the two that were waiting, not behind them.
        Assert.Null(TextContaining(window, "คุณพิมพ์ว่า: \"ข้อความหนึ่ง\""));
        // The long answer needs 40 s to reach its end; it was cut off.
        Assert.Null(TextContaining(window, "ประโยคที่ 80 "));
        Retry(() => TextContaining(window, "คุณพิมพ์ว่า: \"ข้อความสอง\""), "the queue goes on afterwards", 60);
        Shot(window, "chat-queue-after");
    }

    [CoreFact]
    public void A_side_room_opens_from_its_card_and_goes_back()
    {
        var window = Launch();
        SignIn(window);
        OpenTestChat(window);
        SayInChat(window, "#side ห้องทายคำ");
        Press(Retry(() => window.FindFirstDescendant(cf => cf.ByAutomationId("AllowOnce")), "the question before the room opens", 40));
        var open = Retry(() => window.FindFirstDescendant(cf => cf.ByAutomationId("SideCardOpen")), "the card of the room", 40);
        Retry(() => TextContaining(window, "แตะการ์ดเพื่อเข้าห้อง"), "the answer", 40);
        Thread.Sleep(800);
        Shot(window, "side-card");
        Press(open);
        Retry(() => TextContaining(window, "ทายคำแรกเลย"), "the opening words in the room", 30);
        SayInChat(window, "แมว");
        Retry(() => TextContaining(window, "คุณพิมพ์ว่า: \"แมว\""), "an answer in the room", 40);
        Shot(window, "side-room");

        // Finishing puts a summary in the main room, says so here, and frees the button.
        AutomationElement Finish() => Retry(() => window.FindAllDescendants(cf => cf.ByAutomationId("SideFinish")).FirstOrDefault(button => !button.IsOffscreen), "the finish button");
        Press(Finish());
        Retry(() => TextContaining(window, "ผลสรุปอยู่ในห้องหลัก"), "the word that the summary is done", 40);
        Assert.True(Finish().IsEnabled);
        Shot(window, "side-finished");
        // Again with nothing new: a sentence instead of silence, and the button is free again.
        Press(Finish());
        Retry(() => TextContaining(window, "ยังไม่มีอะไรใหม่ให้สรุป"), "the reason nothing was summarised", 20);
        Assert.True(Finish().IsEnabled);

        Press(Retry(() => window.FindAllDescendants(cf => cf.ByAutomationId("SideBack")).FirstOrDefault(button => !button.IsOffscreen), "the way back"));
        Retry(() => TextContaining(window, "สรุปกลับมาแล้ว รอบที่ 1"), "the report in the main room", 30);
        Shot(window, "side-report");
    }

    [SpeechFact]
    public void An_answer_is_read_aloud_with_the_core_s_voice_and_stops_on_the_button()
    {
        var mock = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SPEECH")!;
        using var http = new HttpClient();
        int Spoken() => int.Parse(http.GetStringAsync($"{mock}/speech-count").GetAwaiter().GetResult());
        AutomationElement? StopReading(Window window) => window.FindFirstDescendant(cf => cf.ByAutomationId("StopReading")) is { IsOffscreen: false } shown ? shown : null;

        var window = Launch();
        SignIn(window);
        OpenTestChat(window);
        SayInChat(window, "อ่านให้ฟังหน่อย");
        Retry(() => TextContaining(window, "ทดสอบ streaming"), "the answer", 40);
        Thread.Sleep(1500);
        var before = Spoken();

        // Read to the end: the button comes, and goes by itself.
        MessageMenu(window, "อ่านออกเสียง");
        Retry(() => StopReading(window), "the stop button while it reads", 15);
        Shot(window, "reading");
        Assert.True(Spoken() > before, "the core's speech engine was asked, not the Windows voice");
        Retry(() => StopReading(window) is null ? window : null, "the end of the reading", 30);

        // And stopped half-way.
        MessageMenu(window, "อ่านออกเสียง");
        Press(Retry(() => StopReading(window), "the stop button again", 15));
        Retry(() => StopReading(window) is null ? window : null, "the reading to stop", 3);
    }

    [CoreFact]
    public void The_credits_name_the_maps()
    {
        var window = Launch();
        SignIn(window);
        ById(window, "MoreButton").AsButton().Invoke();
        MenuItem(window, "ตั้งค่า Mimi");
        Press(ById(window, "settings-credits", 20));
        // Not pressed: it would open the browser of whoever uses this computer.
        var link = Retry(() => window.FindFirstDescendant(cf => cf.ByName("© OpenStreetMap contributors (ODbL)")), "the credit of the maps", 20);
        if (link.Patterns.ScrollItem.IsSupported) link.Patterns.ScrollItem.Pattern.ScrollIntoView();
        Thread.Sleep(700);
        Shot(window, "credits-maps");
    }
}
