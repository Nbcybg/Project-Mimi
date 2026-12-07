using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;

namespace Mimi.App.UiTests;

/// <summary>The session list in its two looks: the compact list on the left and the full list in the middle while no session is open.</summary>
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
    public void The_session_list_has_a_full_look_with_search_chips_grouping_filters_and_a_row_menu()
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
            ById(workspace, "WorkspaceNewSession");

            int Full() => WithPrefix(workspace, "WorkspaceFullSession-", tag).Length;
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

            // No session is open: the full list stands in the middle, and the left list shows the same two.
            ById(workspace, "WorkspaceFullTitle");
            Retry(() => Full() == 2 ? workspace : null, "two rows in the full list");
            Retry(() => Left() == 2 ? workspace : null, "two rows in the left list");
            ScreenShot(workspace, "ws-session-list-full");

            // One search box feeds both looks.
            ById(workspace, "WorkspaceFullSearch").AsTextBox().Text = $"บล็อก {tag}";
            Retry(() => Full() == 1 && WithPrefix(workspace, "WorkspaceFullSession-").Length == 1 ? workspace : null, "one row after searching the title");
            Retry(() => Left() == 1 && WithPrefix(workspace, "WorkspaceSession-").Length == 1 ? workspace : null, "the left list follows the same words");
            Assert.Equal($"บล็อก {tag}", ById(workspace, "WorkspaceSessionsSearch").AsTextBox().Text);

            // Nothing fits: a message and the way out.
            ById(workspace, "WorkspaceFullSearch").AsTextBox().Text = "zzzz-nothing";
            Retry(() => WithPrefix(workspace, "WorkspaceFullSession-").Length == 0 ? workspace : null, "no rows");
            ById(workspace, "WorkspaceSessionsNone");
            ScreenShot(workspace, "ws-session-list-none");
            Press(ById(workspace, "WorkspaceSessionsClear"));
            Retry(() => Full() == 2 ? workspace : null, "both rows after clearing");
            Assert.Equal("", ById(workspace, "WorkspaceSessionsSearch").AsTextBox().Text);
            Assert.Equal("", ById(workspace, "WorkspaceFullSearch").AsTextBox().Text);

            // Quick chips: the choice is kept in the config. The archive holds none of ours.
            var configPath = Path.Combine(home, "Roaming", "Mimi", "config.json");
            string Config() => File.ReadAllText(configPath).Replace("\":\"", "\": \"");
            Press(ById(workspace, "WorkspaceFullChip-archived"));
            Retry(() => Full() == 0 ? workspace : null, "none of ours in the archive");
            Retry(() => Config().Contains("\"sessionQuick\": \"archived\"", StringComparison.Ordinal) ? workspace : null, "the chip kept in the config");
            Press(ById(workspace, "WorkspaceFullChip-all"));
            Retry(() => Full() == 2 ? workspace : null, "both rows with All");

            // Grouping by time puts a heading over the day, and the choice is kept.
            Press(ById(workspace, "WorkspaceFullGroup"));
            Press(Retry(() => app_find(workspace, "WorkspaceFullGroup-time"), "the time grouping"));
            Retry(() => TextContaining(workspace, "วันนี้"), "the heading of today");
            Retry(() => Config().Contains("\"sessionGrouping\": \"time\"", StringComparison.Ordinal) ? workspace : null, "the grouping kept in the config");
            ScreenShot(workspace, "ws-session-list-by-time");
            Press(ById(workspace, "WorkspaceFullGroup"));
            Press(Retry(() => app_find(workspace, "WorkspaceFullGroup-status"), "the status grouping"));
            Retry(() => TextContaining(workspace, "เสร็จแล้ว"), "the heading of finished sessions");
            Press(ById(workspace, "WorkspaceFullGroup"));
            Press(Retry(() => app_find(workspace, "WorkspaceFullGroup-folder"), "the folder grouping"));
            Retry(() => Full() == 2 ? workspace : null, "both rows grouped by folder again");

            // The filter popup: none of ours was made in plan mode, so that mode shows none of them; Clear brings them back.
            Press(ById(workspace, "WorkspaceFullFilters"));
            Press(Retry(() => app_find(workspace, "WorkspaceFullFilters-mode-plan"), "the plan mode filter"));
            Retry(() => Full() == 0 ? workspace : null, "none of ours in plan mode");
            Press(Retry(() => app_find(workspace, "WorkspaceFullFilters-clear") is { } clear && clear.Properties.IsEnabled.ValueOrDefault ? clear : null, "the Clear button"));
            Retry(() => Full() == 2 ? workspace : null, "both rows after Clear");
            Keyboard.Press(VirtualKeyShort.ESCAPE);
            Thread.Sleep(300);

            // The row menu: a session under this one opens at once, and "top level" brings it back out.
            var before = WithPrefix(workspace, "WorkspaceSession-").Select(element => element.Properties.AutomationId.Value).ToHashSet();
            var row = Retry(() => WithPrefix(workspace, "WorkspaceFullSession-", tag).FirstOrDefault(), "a row to right-click");
            row.RightClick();
            ScreenShot(workspace, "ws-session-row-menu-open");
            Press(Retry(() => app_find(workspace, "WorkspaceRowMenu-child"), "the new-session-under item"));
            Retry(() => workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceFullTitle")) is null ? workspace : null, "the new session open instead of the full list", 30);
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
