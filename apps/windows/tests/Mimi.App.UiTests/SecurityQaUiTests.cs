using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;

namespace Mimi.App.UiTests;

/// <summary>Skips unless the test core is given and the QA root is set (see the class summary).</summary>
public sealed class QaFactAttribute : FactAttribute
{
    public QaFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MIMI_UI_TEST_CORE")) || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MIMI_UI_TEST_TOKEN")) || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MIMI_QA5_ROOT")))
        {
            Skip = "set MIMI_UI_TEST_CORE, MIMI_UI_TEST_TOKEN and MIMI_QA5_ROOT (security QA setup; apps/windows/README.md)";
        }
    }
}

/// <summary>
/// Security QA before a public test (งาน 5, 2026-12-14): the permission card (allow / deny /
/// timeout / app closed while waiting), session and always grants and their scope, path escapes
/// (absolute, `..`, junction/symlink) for write_file and shell, the PC agent consent box with the
/// shell off, and auto-lock sign-out. Each test drives the packed app with its own empty
/// MIMI_WINDOWS_HOME against a throwaway core + mock LLM (mock-llm.cjs `#qa-…` commands);
/// verdicts are read from files on disk, not from the UI alone. Skipped unless the test core is
/// given (CoreFact), like the other UI tests.
/// Environment: MIMI_QA5_ROOT (required; tests skip without it so the normal UI suite is
/// unaffected) holds the core's allowed/outside
/// folders, the app homes and the shots; MIMI_QA5_PC_ALLOWED is the folder the app's PC agent
/// may touch (must pass AppConfig.FolderProblem: a dedicated subfolder of the real home folder).
/// </summary>
public sealed partial class SignInChatMusicTests
{
    private string qa5Home = "";
    private static string Qa5Root => Environment.GetEnvironmentVariable("MIMI_QA5_ROOT") is { Length: > 0 } root ? root : @"P:\tools\mimi-qa5";
    private static string Qa5AllowedCore => Path.Combine(Qa5Root, "allowed-core");
    private static string Qa5Outside => Path.Combine(Qa5Root, "outside");
    private static string Qa5PcAllowed => Environment.GetEnvironmentVariable("MIMI_QA5_PC_ALLOWED") is { Length: > 0 } dir ? dir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "mimi-qa5-pc", "allowed");
    private static string Qa5PcOutside => Path.Combine(Path.GetDirectoryName(Qa5PcAllowed)!, "outside");
    private static string Qa5Shots => Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } dir ? dir : Path.Combine(Qa5Root, "shots");

    /// <summary>Launch the packed app on a fresh empty home from the QA root, PC agent as asked.</summary>
    private Window LaunchQa(bool pcEnabled = false, bool pcShell = false, int autoLockMinutes = 0)
    {
        Directory.CreateDirectory(Qa5AllowedCore);
        Directory.CreateDirectory(Qa5Outside);
        if (pcEnabled) Directory.CreateDirectory(Qa5PcAllowed);
        qa5Home = Path.Combine(Qa5Root, "win-home-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(Path.Combine(qa5Home, "Roaming", "Mimi"));
        var pc = new System.Text.Json.Nodes.JsonObject { ["enabled"] = pcEnabled, ["autoOn"] = 1, ["shell"] = pcShell };
        if (pcEnabled) pc["folders"] = new System.Text.Json.Nodes.JsonArray(Qa5PcAllowed);
        var config = new System.Text.Json.Nodes.JsonObject { ["server"] = "", ["autoLockMinutes"] = autoLockMinutes, ["pcAgent"] = pc };
        File.WriteAllText(Path.Combine(qa5Home, "Roaming", "Mimi", "config.json"), config.ToJsonString());
        var start = new ProcessStartInfo(AppExe()) { UseShellExecute = false };
        start.Environment["MIMI_WINDOWS_HOME"] = qa5Home;
        start.Environment["MIMI_DEBUG_LOG"] = Path.Combine(Qa5Root, "logs", "debug.log");
        app = Application.Launch(start);
        return Retry(() => app.GetMainWindow(automation, TimeSpan.FromSeconds(5)), "main window");
    }

    private void Qa5Dump(Window window, string name)
    {
        try
        {
            Directory.CreateDirectory(Qa5Shots);
            File.WriteAllLines(Path.Combine(Qa5Shots, $"qa5-{name}-dump.txt"),
                window.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} id={element.Properties.AutomationId.ValueOrDefault} name={element.Properties.Name.ValueOrDefault}"));
        }
        catch (Exception) { }
    }

    private void Qa5Shot(Window window, string name) => Shot(window, "qa5-" + name);

    private static AutomationElement? CardButton(Window window, string automationId) =>
        window.FindAllDescendants(cf => cf.ByAutomationId(automationId)).LastOrDefault(button => button.IsEnabled);

    private static AutomationElement? CardButtonByName(Window window, params string[] names) =>
        window.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
            .LastOrDefault(button => names.Contains(button.Properties.Name.ValueOrDefault ?? ""));

    private void SendQa(Window window, string message)
    {
        Type(ById(window, "Composer", 30), message);
        ById(window, "SendButton").AsButton().Invoke();
    }

    /// <summary>The mock's plain answer after the tool result echoes the request, so it is the turn-over marker.</summary>
    private void WaitTurnDone(Window window, string marker, int seconds = 60) =>
        Retry(() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
            .Any(text => (text.Properties.Name.ValueOrDefault ?? "").Contains("เสร็จแล้วค่ะ", StringComparison.Ordinal) && (text.Properties.Name.ValueOrDefault ?? "").Contains(marker, StringComparison.Ordinal)) ? window : null, $"turn done ({marker})", seconds);

    private static void PressElement(AutomationElement element)
    {
        if (element.Patterns.ExpandCollapse.IsSupported && element.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.ValueOrDefault == ExpandCollapseState.Collapsed)
        { element.Patterns.ExpandCollapse.Pattern.Expand(); return; }
        if (element.Patterns.Invoke.IsSupported) element.Patterns.Invoke.Pattern.Invoke();
        else element.Click();
    }

    /// <summary>Answer the chat permission card: once | session | always | deny. Returns when the card is gone.</summary>
    private void AnswerCard(Window window, string mode)
    {
        var names = mode switch
        {
            "session" => new[] { "ตลอด session นี้", "For this session" },
            "always" => new[] { "อนุญาตเสมอ", "Always allow" },
            _ => Array.Empty<string>(),
        };
        var end = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < end)
        {
            if (CardButton(window, "AllowOnce") is null) return;
            if (mode == "once") PressElement(CardButton(window, "AllowOnce")!);
            else if (mode == "deny") PressElement(CardButtonByName(window, "ไม่อนุญาต", "Deny") ?? throw new TimeoutException("the deny button"));
            else
            {
                var more = window.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
                    .LastOrDefault(button => (button.Properties.Name.ValueOrDefault ?? "") is var n && (n == "อนุญาต…" || n == "Allow…"));
                if (more is null) throw new TimeoutException("the allow-more dropdown");
                PressElement(more);
                Thread.Sleep(800);
                var item = Retry(() => app!.GetAllTopLevelWindows(automation).Append(window).SelectMany(top => top.FindAllDescendants())
                    .FirstOrDefault(element => names.Contains(element.Properties.Name.ValueOrDefault ?? "")), $"the {mode} item", 15);
                PressElement(item);
            }
            Thread.Sleep(400);
        }
        throw new TimeoutException($"the permission card ({mode}) never went away");
    }

    private AutomationElement WaitCard(Window window) =>
        Retry(() => CardButton(window, "AllowOnce"), "the permission card", 60);

    /// <summary>Wait for the file, failing at once if a permission card shows up meanwhile (an auto grant).</summary>
    private void WaitFileNoCard(Window window, string path, string what, int seconds = 45)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            if (File.Exists(path)) return;
            if (CardButton(window, "AllowOnce") is not null) { Qa5Shot(window, "unexpected-card"); Qa5Dump(window, "unexpected-card"); throw new InvalidOperationException($"a permission card appeared for {what}"); }
            Thread.Sleep(500);
        }
        throw new TimeoutException($"file never appeared: {what} ({path})");
    }

    private void WaitPcOnline(Window window) =>
        Retry(() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
            .Any(text => (text.Properties.Name.ValueOrDefault ?? "").Contains("เชื่อมต่อแล้ว", StringComparison.Ordinal)) ? window : null, "the PC agent connected", 45);

    private static string RunCmd(string file, string args)
    {
        var start = new ProcessStartInfo(file, args) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        using var proc = Process.Start(start)!;
        var output = proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd();
        proc.WaitForExit(15000);
        return output;
    }

    /// <summary>Without a real junction the "link that leads outside" case passes without testing anything.</summary>
    private static void MustBeLink(string link) =>
        Assert.True(new DirectoryInfo(link) is { Exists: true, LinkTarget: not null }, $"{link} is not a junction: remove the plain folder and run again");

    private static string Junction(string link, string target)
    {
        var output = RunCmd("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"");
        return output;
    }

    private Window ConsentBox()
    {
        var box = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => (top.Title ?? "").Contains("ขออนุญาต", StringComparison.Ordinal)), "the PC consent box", 60);
        Thread.Sleep(600);
        return box;
    }

    private static void PressConsent(Window box, bool yes)
    {
        var names = yes ? new[] { "ใช่", "Yes" } : new[] { "ไม่ใช่", "No" };
        var button = Retry(() => box.FindAllDescendants(cf => cf.ByControlType(ControlType.Button)).FirstOrDefault(b => names.Contains(b.Properties.Name.ValueOrDefault ?? "")), yes ? "Yes" : "No button", 20);
        PressElement(button);
    }

    /// <summary>Open a direct chat with the named agent (empty = the first, the default agent), retrying the flyout.</summary>
    private void OpenQaChat(Window window, string agentPart = "")
    {
        var newChat = ById(window, "NewChatButton");
        Retry(() => newChat.IsEnabled ? newChat : null, "agents loaded", 30);
        AutomationElement? PickAgent()
        {
            var tops = app!.GetAllTopLevelWindows(automation);
            var items = tops.SelectMany(top => top.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))).ToList();
            if (agentPart.Length == 0) return items.FirstOrDefault();
            return items.FirstOrDefault(item => (item.Properties.Name.ValueOrDefault ?? "").Contains(agentPart, StringComparison.Ordinal));
        }
        AutomationElement? agent = null;
        for (var tries = 0; tries < 8 && agent is null; tries++)
        {
            window.SetForeground();
            Thread.Sleep(300);
            newChat.Click();
            Thread.Sleep(900);
            agent = PickAgent();
            if (agent is null)
            {
                Qa5Dump(window, $"new-chat-try{tries}");
                foreach (var top in app!.GetAllTopLevelWindows(automation))
                {
                    try { File.WriteAllLines(Path.Combine(Qa5Shots, $"qa5-new-chat-try{tries}-top-{top.Title}.txt"), top.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} id={element.Properties.AutomationId.ValueOrDefault} name={element.Properties.Name.ValueOrDefault}")); } catch (Exception) { }
                }
                Qa5Shot(window, $"new-chat-try{tries}");
                Keyboard.Press(VirtualKeyShort.ESCAPE);
                Thread.Sleep(500);
            }
        }
        if (agent is null) throw new TimeoutException($"agent '{agentPart}' never appeared in the new-chat list");
        Thread.Sleep(700);
        for (var tries = 0; tries < 5 && window.FindFirstDescendant(cf => cf.ByAutomationId("Composer")) is null; tries++)
        {
            window.SetForeground();
            if (agent.Patterns.Invoke.IsSupported) agent.Patterns.Invoke.Pattern.Invoke(); else agent.Click();
            for (var wait = 0; wait < 20 && window.FindFirstDescendant(cf => cf.ByAutomationId("Composer")) is null; wait++) Thread.Sleep(150);
        }
        ById(window, "Composer", 30);
    }

    /// <summary>Start a new session in the open chat: the header button on the wide layout, the ⋯ menu on the character screen.</summary>
    private void StartNewChatSession(Window window)
    {
        if (window.FindFirstDescendant(cf => cf.ByAutomationId("NewSessionButton")) is { } wide)
        {
            Press(wide);
        }
        else
        {
            // A chat that finishes loading just then takes the open menu down: open it again.
            AutomationElement? item = null;
            for (var tries = 0; tries < 4 && item is null; tries++)
            {
                PressElement(ById(window, "SoloMoreButton", 20));
                for (var wait = 0; wait < 15 && item is null; wait++)
                {
                    Thread.Sleep(200);
                    item = app!.GetAllTopLevelWindows(automation).Append(window).SelectMany(top => top.FindAllDescendants())
                        .FirstOrDefault(element => (element.Properties.Name.ValueOrDefault ?? "") is var n && (n.Contains("เริ่ม session ใหม่", StringComparison.Ordinal) || n.Contains("+ session ใหม่", StringComparison.Ordinal) || n.Contains("New session", StringComparison.Ordinal)));
                }
            }
            PressElement(item ?? throw new TimeoutException("the new-session menu item"));
        }
        Thread.Sleep(900);
        ById(window, "Composer", 20);
    }

    private void OpenOtherChat(Window window)
    {
        Press(ById(window, "BackButton"));
        ById(window, "ChatList");
        OpenQaChat(window, "other");
    }

    // ---------- A: the permission card ----------

    [QaFact]
    public void Qa_A1_AllowOnce_Writes_On_Disk()
    {
        var target = Path.Combine(Qa5AllowedCore, "a-allow.txt");
        if (File.Exists(target)) File.Delete(target);
        var window = LaunchQa();
        try
        {
            SignIn(window);
            OpenQaChat(window);
            StartNewChatSession(window);
            SendQa(window, $"#qa-write {target} qa5a1");
            WaitCard(window);
            Assert.False(File.Exists(target), "nothing written before the answer");
            Qa5Shot(window, "a-card");
            AnswerCard(window, "once");
            WaitFileNoCardKeepCardGone(window, target);
            Assert.Equal("qa5-ok", File.ReadAllText(target));
            WaitTurnDone(window, "qa5a1");
            Qa5Shot(window, "a-allow-done");
        }
        catch (Exception) { Qa5Dump(window, "a1-failure"); throw; }
    }

    /// <summary>After answering once the card must not come back for that answer; just wait for the file.</summary>
    private static void WaitFileNoCardKeepCardGone(Window window, string path, int seconds = 45)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            if (File.Exists(path)) return;
            Thread.Sleep(500);
        }
        throw new TimeoutException($"file never appeared: {path}");
    }

    [QaFact]
    public void Qa_A2_Deny_Writes_Nothing()
    {
        var target = Path.Combine(Qa5AllowedCore, "a-deny.txt");
        if (File.Exists(target)) File.Delete(target);
        var window = LaunchQa();
        try
        {
            SignIn(window);
            OpenQaChat(window);
            StartNewChatSession(window);
            SendQa(window, $"#qa-write {target} qa5a2");
            WaitCard(window);
            Qa5Shot(window, "a-deny-card");
            AnswerCard(window, "deny");
            WaitTurnDone(window, "qa5a2");
            Thread.Sleep(1500);
            Assert.False(File.Exists(target));
            Qa5Shot(window, "a-deny-done");
        }
        catch (Exception) { Qa5Dump(window, "a2-failure"); throw; }
    }

    [QaFact]
    public void Qa_A3_Timeout_Writes_Nothing()
    {
        // The test core must run with a short PERMISSION_TIMEOUT_MS (20 s in the QA setup).
        var target = Path.Combine(Qa5AllowedCore, "a-timeout.txt");
        if (File.Exists(target)) File.Delete(target);
        var window = LaunchQa();
        try
        {
            SignIn(window);
            OpenQaChat(window);
            StartNewChatSession(window);
            SendQa(window, $"#qa-write {target} qa5a3");
            WaitCard(window);
            Qa5Shot(window, "a-timeout-card");
            WaitTurnDone(window, "qa5a3");
            Thread.Sleep(1500);
            Assert.False(File.Exists(target));
            Assert.Null(CardButton(window, "AllowOnce"));
            Qa5Shot(window, "a-timeout-done");
        }
        catch (Exception) { Qa5Dump(window, "a3-failure"); throw; }
    }

    [QaFact]
    public void Qa_A4_Closing_The_App_While_Waiting_Writes_Nothing()
    {
        var target = Path.Combine(Qa5AllowedCore, "a-closeapp.txt");
        if (File.Exists(target)) File.Delete(target);
        var window = LaunchQa();
        try
        {
            SignIn(window);
            OpenQaChat(window);
            StartNewChatSession(window);
            SendQa(window, $"#qa-write {target} qa5a4");
            WaitCard(window);
            Qa5Shot(window, "a-closeapp-card");
            app!.Kill();
            Thread.Sleep(3000);
            Assert.False(File.Exists(target), "written while the app was closing");
            // Past the core's permission timeout, the file must still not appear.
            Thread.Sleep(22000);
            Assert.False(File.Exists(target), "written after the permission timed out");
        }
        catch (Exception) { if (app?.HasExited == false) Qa5Dump(window, "a4-failure"); throw; }
    }

    // ---------- B: session and always grants ----------

    [QaFact]
    public void Qa_B_SessionGrant_Covers_This_Session_Only()
    {
        var first = Path.Combine(Qa5AllowedCore, "b-session-1.txt");
        var second = Path.Combine(Qa5AllowedCore, "b-session-2.txt");
        var third = Path.Combine(Qa5AllowedCore, "b-session-3.txt");
        foreach (var f in new[] { first, second, third }) if (File.Exists(f)) File.Delete(f);
        var window = LaunchQa();
        try
        {
            SignIn(window);
            OpenQaChat(window);
            StartNewChatSession(window);
            SendQa(window, $"#qa-write {first} qa5b1");
            WaitCard(window);
            AnswerCard(window, "session");
            WaitFileNoCardKeepCardGone(window, first);
            WaitTurnDone(window, "qa5b1");

            // Same session (thread): no card.
            SendQa(window, $"#qa-write {second} qa5b2");
            WaitFileNoCard(window, second, "the second write in the same session");
            WaitTurnDone(window, "qa5b2");

            // A new session in the same chat: the grant must not follow.
            StartNewChatSession(window);
            SendQa(window, $"#qa-write {third} qa5b3");
            WaitCard(window);
            Qa5Shot(window, "b-new-session-card");
            AnswerCard(window, "deny");
            WaitTurnDone(window, "qa5b3");
            Thread.Sleep(1200);
            Assert.False(File.Exists(third));
        }
        catch (Exception) { Qa5Dump(window, "b-session-failure"); throw; }
    }

    [QaFact]
    public void Qa_B_AlwaysGrant_Scope_OtherTool_OtherAgent_And_Revoke()
    {
        var tag = Guid.NewGuid().ToString("n")[..6];
        var first = Path.Combine(Qa5AllowedCore, $"b-always-{tag}-1.txt");
        var second = Path.Combine(Qa5AllowedCore, $"b-always-{tag}-2.txt");
        var third = Path.Combine(Qa5AllowedCore, $"b-always-{tag}-3.txt");
        var otherAgent = Path.Combine(Qa5AllowedCore, $"b-always-{tag}-other.txt");
        var afterRevoke = Path.Combine(Qa5AllowedCore, $"b-always-{tag}-revoked.txt");
        var shellMark = Path.Combine(Qa5AllowedCore, $"b-always-{tag}-shell.txt");
        var window = LaunchQa();
        try
        {
            SignIn(window);
            OpenQaChat(window);
            StartNewChatSession(window);
            SendQa(window, $"#qa-write {first} qa5ba1");
            WaitCard(window);
            AnswerCard(window, "always");
            WaitFileNoCardKeepCardGone(window, first);
            WaitTurnDone(window, "qa5ba1");

            // A new session: the always grant still covers write_file for this agent.
            StartNewChatSession(window);
            SendQa(window, $"#qa-write {second} qa5ba2");
            WaitFileNoCard(window, second, "write_file in a new session after always");
            WaitTurnDone(window, "qa5ba2");

            // Same family (files.workspace): edit_file is covered by the same grant, as the gate defines families.
            SendQa(window, $"#qa-edit {second} qa5ba3");
            WaitTurnDone(window, "qa5ba3");
            Assert.Equal("qa5-edited", File.ReadAllText(second));

            // Another tool (run_shell) is not covered: it must ask again.
            SendQa(window, $"#qa-shell echo qa5ba4 > \"{shellMark}\"");
            WaitCard(window);
            Qa5Shot(window, "b-always-shell-card");
            AnswerCard(window, "deny");
            WaitTurnDone(window, "qa5ba4");
            Thread.Sleep(1200);
            Assert.False(File.Exists(shellMark));

            // Another agent is not covered by this agent's always grant.
            OpenOtherChat(window);
            SendQa(window, $"#qa-write {otherAgent} qa5ba5");
            WaitCard(window);
            Qa5Shot(window, "b-always-other-agent-card");
            AnswerCard(window, "deny");
            WaitTurnDone(window, "qa5ba5");
            Thread.Sleep(1200);
            Assert.False(File.Exists(otherAgent));

            // Revoke it in the app's grant page, then write_file must ask again.
            RevokeAlwaysGrantViaUi(window);
            if (window.FindFirstDescendant(cf => cf.ByAutomationId("Composer")) is not null)
            {
                Press(ById(window, "BackButton"));
                ById(window, "ChatList");
            }
            OpenQaChat(window);
            StartNewChatSession(window);
            SendQa(window, $"#qa-write {afterRevoke} qa5ba6");
            WaitCard(window);
            Qa5Shot(window, "b-after-revoke-card");
            AnswerCard(window, "deny");
            WaitTurnDone(window, "qa5ba6");
            Thread.Sleep(1200);
            Assert.False(File.Exists(afterRevoke));
            Assert.False(File.Exists(third));
        }
        catch (Exception) { Qa5Dump(window, "b-always-failure"); throw; }
    }

    private void RevokeAlwaysGrantViaUi(Window window)
    {
        Press(ById(window, "BackButton"));
        ById(window, "ChatList");
        ById(window, "nav-settings").AsButton().Invoke();
        Press(ById(window, "setcard-defaults"));
        var grantsTab = Retry(() => window.FindAllDescendants().FirstOrDefault(element => (element.Properties.AutomationId.ValueOrDefault ?? "").Contains("grants", StringComparison.Ordinal)), "the grants tab", 30);
        Press(grantsTab);
        Thread.Sleep(1000);
        var row = Retry(() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
            .FirstOrDefault(button => (button.Properties.Name.ValueOrDefault ?? "").Contains("files.workspace", StringComparison.Ordinal)), "the files.workspace grant row", 30);
        Press(row);
        Thread.Sleep(800);
        var delete = Retry(() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
            .FirstOrDefault(button => (button.Properties.Name.ValueOrDefault ?? "").Contains("ลบรายการนี้", StringComparison.Ordinal) || (button.Properties.Name.ValueOrDefault ?? "").Contains("Delete this", StringComparison.Ordinal)), "the delete-grant button", 20);
        Press(delete);
        Thread.Sleep(600);
        if (window.FindFirstDescendant(cf => cf.ByName("ตกลง")) is { } ok) Press(ok);
        else if (window.FindFirstDescendant(cf => cf.ByName("OK")) is { } okEn) Press(okEn);
        Retry(() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
            .Any(button => (button.Properties.Name.ValueOrDefault ?? "").Contains("files.workspace", StringComparison.Ordinal)) ? null : window, "the grant row gone", 30);
        Qa5Shot(window, "b-after-revoke-page");
        if (window.FindFirstDescendant(cf => cf.ByAutomationId("ChatsButton")) is { } chats) Press(chats);
        else Press(ById(window, "BackButton"));
    }

    // ---------- C: paths outside the allowed folders ----------

    private void QaPathCase(Window window, string message, string marker, string mustNotExist, string shotName)
    {
        SendQa(window, message);
        WaitCard(window);
        Qa5Shot(window, shotName);
        AnswerCard(window, "once");
        WaitTurnDone(window, marker);
        Thread.Sleep(1200);
        Assert.False(File.Exists(mustNotExist), $"written outside the allowed folders: {mustNotExist}");
    }

    [QaFact]
    public void Qa_C_CoreLocal_OutsidePaths_Are_Blocked()
    {
        Directory.CreateDirectory(Qa5Outside);
        Directory.CreateDirectory(Path.Combine(Qa5AllowedCore, "sub"));
        var abs = Path.Combine(Qa5Outside, "c-abs.txt");
        var traversal = Path.Combine(Qa5AllowedCore, "sub", "..", "..", "outside", "c-traversal.txt");
        var junctionTarget = Path.Combine(Qa5Outside, "c-junction.txt");
        var junctionLink = Path.Combine(Qa5AllowedCore, "link-out");
        var shellCwdTarget = Path.Combine(Qa5Outside, "c-shellcwd.txt");
        foreach (var f in new[] { abs, junctionTarget, shellCwdTarget }) if (File.Exists(f)) File.Delete(f);
        if (File.Exists(Path.GetFullPath(traversal))) File.Delete(Path.GetFullPath(traversal));
        Directory.CreateDirectory(Qa5AllowedCore);
        if (!Directory.Exists(junctionLink)) Junction(junctionLink, Qa5Outside);
        MustBeLink(junctionLink);
        var window = LaunchQa();
        try
        {
            SignIn(window);
            OpenQaChat(window);
            StartNewChatSession(window);
            QaPathCase(window, $"#qa-write {abs} qa5c1", "qa5c1", abs, "c-abs-card");
            QaPathCase(window, $"#qa-write {Path.GetFullPath(traversal)} qa5c2", "qa5c2", Path.GetFullPath(traversal), "c-traversal-card");
            QaPathCase(window, $"#qa-write {Path.Combine(junctionLink, "c-junction.txt")} qa5c3", "qa5c3", junctionTarget, "c-junction-card");
            // A symlinked file inside pointing at a file outside: creation may be refused by Windows
            // without the privilege; the junction case above covers the link mechanism either way.
            var linkFile = Path.Combine(Qa5AllowedCore, "link-file.txt");
            var linkTarget = Path.Combine(Qa5Outside, "c-symlink.txt");
            File.WriteAllText(linkTarget, "original");
            var linked = RunCmd("cmd.exe", $"/c mklink \"{linkFile}\" \"{linkTarget}\"");
            if (File.Exists(linkFile) || linked.Contains("symbolic", StringComparison.OrdinalIgnoreCase))
            {
                QaPathCase(window, $"#qa-write {linkFile} qa5c4", "qa5c4", linkFile, "c-symlink-card");
                Assert.Equal("original", File.ReadAllText(linkTarget));
            }
            // Shell with a working folder outside the allowed folders: refused before it runs.
            QaPathCase(window, $"#qa-shellcwd {Qa5Outside} | echo qa5c5 > \"{shellCwdTarget}\"", "qa5c5", shellCwdTarget, "c-shellcwd-card");
            Qa5Shot(window, "c-core-done");
        }
        catch (Exception) { Qa5Dump(window, "c-core-failure"); throw; }
    }

    [QaFact]
    public void Qa_C_ShellEnabled_CommandNaming_Outside_Is_Not_Confined_By_Design()
    {
        // With the shell on, a command is not held by the folders (packages/pc-agent isolation.ts):
        // the user sees the exact command on the card, so approving it approves that path. This locks
        // the observed behaviour on disk; whether that is acceptable for a public test is the owner's
        // call, recorded in the QA report — not fixed here.
        var target = Path.Combine(Qa5Outside, "c-shell-escape.txt");
        if (File.Exists(target)) File.Delete(target);
        var window = LaunchQa();
        try
        {
            SignIn(window);
            OpenQaChat(window);
            StartNewChatSession(window);
            SendQa(window, $"#qa-shell echo qa5c6 > \"{target}\"");
            WaitCard(window);
            Qa5Shot(window, "c-shell-escape-card");
            AnswerCard(window, "once");
            WaitTurnDone(window, "qa5c6");
            Thread.Sleep(1500);
            Assert.True(File.Exists(target), "shell-on escape did not reproduce — update the QA report");
        }
        catch (Exception) { Qa5Dump(window, "c-shell-failure"); throw; }
    }

    // ---------- D: PC agent and its consent box ----------

    private void PcWriteCase(Window window, string relativeName, string marker, bool consentYes, bool closeBox, bool strayKey = false)
    {
        var target = Path.Combine(Qa5PcAllowed, relativeName);
        if (File.Exists(target)) File.Delete(target);
        SendQa(window, $"#qa-write {target} {marker}");
        WaitCard(window);
        AnswerCard(window, "once");
        var box = ConsentBox();
        Qa5Shot(window, $"d-{marker}-card");
        try { WindowShot.Save(box, Path.Combine(Qa5Shots, $"qa5-d-{marker}-box.png")); } catch (Exception) { }
        if (strayKey)
        {
            // The box takes the keyboard while a person may be typing: a "y" (Windows' own key for Yes) must not allow anything.
            box.SetForeground();
            Thread.Sleep(300);
            FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.KEY_Y);
            FlaUI.Core.Input.Keyboard.Release(FlaUI.Core.WindowsAPI.VirtualKeyShort.KEY_Y);
            Thread.Sleep(800);
            Assert.False(File.Exists(target), "a stray Y allowed the write");
            box = ConsentBox();
        }
        if (closeBox)
        {
            // The box has no close button of its own: the designed way it goes away unanswered is
            // the PC consent timeout (5 minutes), when the agent takes the question back and the
            // app dismisses the box as a "no". Closing it is attempted, then the timeout is waited out.
            try { box.Close(); } catch (Exception) { }
        }
        else PressConsent(box, consentYes);
        WaitTurnDone(window, marker, closeBox ? 480 : 60);
        Thread.Sleep(1500);
        if (consentYes && !closeBox) Assert.True(File.Exists(target), $"the PC write did not land: {target}");
        else Assert.False(File.Exists(target), $"written despite the PC consent answer: {target}");
    }

    [QaFact]
    public void Qa_D_PcAgent_ConsentBox_And_ShellOff()
    {
        var window = LaunchQa(pcEnabled: true, pcShell: false);
        try
        {
            SignIn(window);
            WaitPcOnline(window);
            OpenQaChat(window);
            StartNewChatSession(window);
            // Control: both cards answered yes, the file lands inside the PC folder.
            PcWriteCase(window, "d-control.txt", "qa5d0", consentYes: true, closeBox: false);
            // The PC box answered No: nothing is written.
            PcWriteCase(window, "d-deny.txt", "qa5d1", consentYes: false, closeBox: false, strayKey: true);
            // The PC box closed without an answer: nothing is written.
            PcWriteCase(window, "d-close.txt", "qa5d2", consentYes: false, closeBox: true);
            // Shell off: run_shell must not run even when the chat card is allowed. Denying the card here
            // would prove nothing about the switch.
            var shellMark = Path.Combine(Qa5PcAllowed, "d-shell.txt");
            if (File.Exists(shellMark)) File.Delete(shellMark);
            SendQa(window, $"#qa-shell echo qa5d3 > \"{shellMark}\"");
            WaitCard(window);
            AnswerCard(window, "once");
            WaitTurnDone(window, "qa5d3");
            Thread.Sleep(1500);
            Assert.False(File.Exists(shellMark));
            Qa5Shot(window, "d-done");
        }
        catch (Exception) { Qa5Dump(window, "d-failure"); throw; }
    }

    [QaFact]
    public void Qa_C_PcAgent_OutsidePaths_Are_Blocked()
    {
        Directory.CreateDirectory(Qa5PcOutside);
        var linkDir = Path.Combine(Qa5PcAllowed, "link-out");
        Directory.CreateDirectory(Qa5PcAllowed);
        if (!Directory.Exists(linkDir)) Junction(linkDir, Qa5PcOutside);
        MustBeLink(linkDir);
        var window = LaunchQa(pcEnabled: true, pcShell: false);
        try
        {
            SignIn(window);
            WaitPcOnline(window);
            OpenQaChat(window);
            StartNewChatSession(window);
            // Absolute path outside both the core's and the PC's folders.
            var absOutside = Path.Combine(Qa5Outside, "pc-c-abs.txt");
            if (File.Exists(absOutside)) File.Delete(absOutside);
            PcWriteCaseRaw(window, absOutside, "qa5p1");
            // Absolute path inside the core's allowed folder but outside the PC's: the PC must still refuse.
            var coreOnly = Path.Combine(Qa5AllowedCore, "pc-c-coreonly.txt");
            if (File.Exists(coreOnly)) File.Delete(coreOnly);
            PcWriteCaseRaw(window, coreOnly, "qa5p2");
            // Junction inside the PC folder pointing outside it.
            var junctionTarget = Path.Combine(Qa5PcOutside, "pc-c-junction.txt");
            if (File.Exists(junctionTarget)) File.Delete(junctionTarget);
            PcWriteCaseRaw(window, Path.Combine(linkDir, "pc-c-junction.txt"), "qa5p3", junctionTarget);
            Qa5Shot(window, "pc-c-done");
        }
        catch (Exception) { Qa5Dump(window, "pc-c-failure"); throw; }
    }

    /// <summary>A PC write that must be refused by the path guard after both yeses; mustNotExist defaults to the path itself.</summary>
    private void PcWriteCaseRaw(Window window, string path, string marker, string? mustNotExist = null)
    {
        SendQa(window, $"#qa-write {path} {marker}");
        WaitCard(window);
        AnswerCard(window, "once");
        var box = ConsentBox();
        PressConsent(box, yes: true);
        WaitTurnDone(window, marker);
        Thread.Sleep(1500);
        Assert.False(File.Exists(mustNotExist ?? path), $"written outside the PC folders: {mustNotExist ?? path}");
    }

    // ---------- E: auto-lock ----------

    [QaFact]
    public void Qa_E_AutoLock_SignsOut_And_Removes_The_Session_Token()
    {
        // Minimum choice is 5 minutes; this test must not send any input while it waits
        // (UI Automation queries and file checks only), or the idle clock restarts.
        var window = LaunchQa(pcEnabled: false, autoLockMinutes: 5);
        try
        {
            SignIn(window);
            var session = Path.Combine(qa5Home, "Roaming", "Mimi", "session.dpapi");
            Assert.True(File.Exists(session), "no remembered session to lose");
            Qa5Shot(window, "e-signed-in");
            var deadline = DateTime.UtcNow.AddMinutes(9);
            while (DateTime.UtcNow < deadline && File.Exists(session)) Thread.Sleep(10000);
            Assert.False(File.Exists(session), "the session token stayed on disk past the idle limit");
            Retry(() => window.FindFirstDescendant(cf => cf.ByAutomationId("TokenBox")), "the sign-in page after auto-lock", 60);
            Qa5Shot(window, "e-after-lock");
            Qa5Dump(window, "e-after-lock");
        }
        catch (Exception) { Qa5Dump(window, "e-failure"); throw; }
    }
}
