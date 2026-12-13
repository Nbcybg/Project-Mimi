using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;

namespace Mimi.App.UiTests;

/// <summary>The session list on the left: search, grouping, the row menu, sections and the quick choices.</summary>
public sealed partial class SignInChatMusicTests
{
    /// <summary>The elements whose automation id starts with <paramref name="prefix"/> and are on screen, optionally only those named with <paramref name="mark"/>.</summary>
    private static AutomationElement[] WithPrefix(Window window, string prefix, string? mark = null) =>
        window.FindAllDescendants()
            .Where(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith(prefix, StringComparison.Ordinal)
                && !element.Properties.IsOffscreen.ValueOrDefault
                && (mark is null || (element.Properties.Name.ValueOrDefault ?? "").Contains(mark, StringComparison.Ordinal)))
            .ToArray();

    [CoreFact]
    public void The_session_list_has_search_grouping_a_row_menu_and_sections()
    {
        // The core of this test must allow the temp folder (ALLOWED_DIRS), as apps/windows/README.md says.
        var project = Path.Combine(Path.GetTempPath(), $"mimi-list-{Guid.NewGuid():N}");
        Directory.CreateDirectory(project);
        workspaceFolder = project;
        // The core keeps the sessions of earlier tests: the two of this one carry a word of their own.
        var tag = Guid.NewGuid().ToString("N")[..6];
        var window = Launch();
        try
        {
            SignIn(window);
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ไฟล์และเบราว์เซอร์");
            var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
            workspace.SetForeground();
            LeaveHome(workspace);

            int Left() => WithPrefix(workspace, "WorkspaceSession-", tag).Length;

            // Two sessions, each started by words in the box; "+" in between leaves the first one.
            void Ask(string words)
            {
                ById(workspace, "WorkspaceComposer").AsTextBox().Text = words;
                Press(ById(workspace, "WorkspaceSend"));
                Retry(() => TextContaining(workspace, "นี่คือคำตอบทดสอบจาก"), "the streamed answer", 40);
                Retry(() => workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceWorking")) is null && workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceSend"))?.Name == "ส่ง" ? workspace : null, "the turn over", 30);
            }
            Ask($"ช่วยแก้ปุ่ม checkout {tag}");
            Press(ById(workspace, "WorkspaceNewSession"));
            Ask($"เขียนบล็อกใหม่ {tag}");
            Press(ById(workspace, "WorkspaceNewSession"));
            LeaveHome(workspace);

            // Back from home to the zones: the list on the left holds both.
            Retry(() => Left() == 2 ? workspace : null, "two rows in the left list");
            var configPath = Path.Combine(home, "Roaming", "Mimi", "config.json");
            string Config() => File.ReadAllText(configPath).Replace("\":\"", "\": \"");

            // Searching, and the way out when nothing fits.
            Press(ById(workspace, "WorkspaceSessionsFind"));
            ById(workspace, "WorkspaceSessionsSearch").AsTextBox().Text = $"บล็อก {tag}";
            Retry(() => Left() == 1 && WithPrefix(workspace, "WorkspaceSession-").Length == 1 ? workspace : null, "one row after searching the title");
            ById(workspace, "WorkspaceSessionsSearch").AsTextBox().Text = "zzzz-nothing";
            ById(workspace, "WorkspaceSessionsNone");
            Press(ById(workspace, "WorkspaceSessionsClear"));
            Retry(() => Left() == 2 ? workspace : null, "both rows after clearing");

            // Grouping by time puts a heading over the day, and the choice is kept.
            void Group(string by)
            {
                Press(ById(workspace, "WorkspaceSessionsMore"));
                Retry(() => app_find(workspace, "WorkspaceSessionsGroup"), "the Group submenu").Patterns.ExpandCollapse.Pattern.Expand();
                Press(Retry(() => app_find(workspace, $"WorkspaceSessionsGroup-{by}"), $"the {by} grouping"));
            }
            Group("time");
            Retry(() => TextContaining(workspace, "วันนี้"), "the heading of today");
            Retry(() => Config().Contains("\"sessionGrouping\": \"time\"", StringComparison.Ordinal) ? workspace : null, "the grouping kept in the config");
            ScreenShot(workspace, "ws-session-list-by-time");
            Group("folder");
            Retry(() => Left() == 2 ? workspace : null, "both rows grouped by folder again");

            // The row menu: a session under this one opens at once, and "top level" brings it back out.
            var before = WithPrefix(workspace, "WorkspaceSession-").Select(element => element.Properties.AutomationId.Value).ToHashSet();
            var row = Retry(() => WithPrefix(workspace, "WorkspaceSession-", tag).FirstOrDefault(), "a row to right-click");
            row.RightClick();
            ScreenShot(workspace, "ws-session-row-menu-open");
            Press(Retry(() => app_find(workspace, "WorkspaceRowMenu-child"), "the new-session-under item"));
            var childId = Retry(() => WithPrefix(workspace, "WorkspaceSession-").FirstOrDefault(element => !before.Contains(element.Properties.AutomationId.Value)), "the child in the list", 30).Properties.AutomationId.Value;
            AutomationElement Child() => Retry(() => WithPrefix(workspace, childId).FirstOrDefault(), "the child's row");
            Child().RightClick();
            ScreenShot(workspace, "ws-session-row-menu");
            Press(Retry(() => app_find(workspace, "WorkspaceRowMenu-top"), "the top-level item (only a nested session has it)"));

            // Out at the top level, its menu has no such item any more.
            Thread.Sleep(800);
            Child().RightClick();
            Retry(() => app_find(workspace, "WorkspaceRowMenu-child"), "the menu of the child again");
            Assert.Null(app_find(workspace, "WorkspaceRowMenu-top"));
            Keyboard.Press(VirtualKeyShort.ESCAPE);
            Thread.Sleep(300);

            // A section of the user's own, made from the row's "⋯": a heading over the session, which folds and is remembered.
            var section = $"งานด่วน {tag}";
            var moved = Child().Properties.AutomationId.Value.Replace("WorkspaceSession-", "");
            Press(ById(workspace, $"WorkspaceSessionMore-{moved}"));
            Retry(() => app_find(workspace, "WorkspaceRowMenu-section"), "the move-to-section item").Patterns.ExpandCollapse.Pattern.Expand();
            Press(Retry(() => app_find(workspace, "WorkspaceRowMenu-section-new"), "the new-section item"));
            Retry(() => app_find(workspace, "WorkspaceSectionBox"), "the name box").AsTextBox().Text = section;
            Press(Retry(() => app_find(workspace, "PrimaryButton"), "the Save button"));
            var heading = Retry(() => app_find(workspace, $"WorkspaceGroup-section:{section}"), "the heading of the section", 30);
            Retry(() => WithPrefix(workspace, childId).FirstOrDefault(), "the session under it");
            ScreenShot(workspace, "ws-session-section");
            Press(heading);
            Retry(() => WithPrefix(workspace, childId).Length == 0 ? workspace : null, "the session folded away");
            Retry(() => Config().Contains(section, StringComparison.Ordinal) || Config().Contains("sessionCollapsed", StringComparison.Ordinal) ? workspace : null, "the fold kept in the config");
            ScreenShot(workspace, "ws-session-section-folded");
            Press(ById(workspace, $"WorkspaceGroup-section:{section}"));
            Retry(() => WithPrefix(workspace, childId).FirstOrDefault(), "the session back");

            // Removing the section keeps the session, back under its project.
            Press(ById(workspace, $"WorkspaceSectionMore-{section}"));
            Press(Retry(() => app_find(workspace, "WorkspaceSectionMenu-remove"), "the remove-section item"));
            Retry(() => app_find(workspace, $"WorkspaceGroup-section:{section}") is null && WithPrefix(workspace, childId).Length == 1 ? workspace : null, "no section, the session still there", 30);

            // "More" holds what used to be the chips.
            Press(ById(workspace, "WorkspaceSessionsMore"));
            Retry(() => app_find(workspace, "WorkspaceSessionsShow"), "the Show submenu").Patterns.ExpandCollapse.Pattern.Expand();
            Press(Retry(() => app_find(workspace, "WorkspaceSessionsChip-archived"), "the archive choice"));
            Retry(() => Left() == 0 ? workspace : null, "none of ours in the archive, from the left");
            Press(ById(workspace, "WorkspaceSessionsUnfilter"));
            Retry(() => Left() >= 2 ? workspace : null, "ours back after clearing");
            ScreenShot(workspace, "ws-session-rail");
            workspace.Close();
        }
        catch (Exception)
        {
            var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } shots ? shots : Path.GetTempPath();
            try
            {
                foreach (var (top, index) in app!.GetAllTopLevelWindows(automation).Select((top, index) => (top, index)))
                {
                    WindowShot.Save(top, Path.Combine(dir, $"mimi-ui-list-failure-{index}.png"));
                    File.WriteAllLines(Path.Combine(dir, $"mimi-ui-list-failure-{index}.txt"),
                        top.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} id={element.Properties.AutomationId.ValueOrDefault} name={element.Properties.Name.ValueOrDefault} offscreen={element.Properties.IsOffscreen.ValueOrDefault} rect={element.Properties.BoundingRectangle.ValueOrDefault}")
                            .Prepend($"window rect={top.BoundingRectangle}"));
                }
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
                Directory.Delete(project, true);
            }
            catch (IOException)
            {
            }
        }
    }
}
