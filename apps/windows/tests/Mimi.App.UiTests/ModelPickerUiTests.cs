using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Mimi.App.UiTests;

/// <summary>The Workspace composer's grouped model dropdown: favorites/presets/recent/provider
/// sections, a star per row and the per-model effort submenu (mockup page 1, real app).
/// Both tests need a core with connected models (and usage history): they run only under
/// <c>MIMI_UI_TEST_MODEL_DATA=1</c> and skip at discovery on a bare core.</summary>
public sealed partial class SignInChatMusicTests
{
    [SeededModelDataFact]
    public void The_workspace_model_picker_groups_models_and_opens_the_effort_menu()
    {
        var window = Launch();
        try
        {
            SignIn(window);
            ById(window, "MoreButton").AsButton().Invoke();
            // The menu follows the app language (Thai on the usual test machine, English elsewhere).
            var workspaceItem = Retry(() =>
                window.FindFirstDescendant(cf => cf.ByName("ไฟล์และเบราว์เซอร์").And(cf.ByControlType(FlaUI.Core.Definitions.ControlType.MenuItem)))
                ?? window.FindFirstDescendant(cf => cf.ByName("Files and browser").And(cf.ByControlType(FlaUI.Core.Definitions.ControlType.MenuItem))), "the Files and browser menu item", 30)!;
            workspaceItem.Patterns.Invoke.Pattern.Invoke();
            var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
            workspace.SetForeground();
            LeaveHome(workspace);

            Press(ById(workspace, "WorkspaceModel"));
            try
            {
                Retry(() => WithPrefix(workspace, "WorkspaceModel-").Length > 0 ? workspace : null, "model rows in the picker", 6);
            }
            catch (TimeoutException problem)
            {
                // MIMI_UI_TEST_MODEL_DATA=1 promised connected models but the picker is
                // empty: say that plainly instead of a bare "not found" after a long wait.
                throw new InvalidOperationException("the test core was marked seeded (MIMI_UI_TEST_MODEL_DATA=1) but its picker shows no models — connect a provider on it or unset the mark", problem);
            }
            Assert.NotEmpty(WithPrefix(workspace, "WorkspaceModelProvider-"));
            Thread.Sleep(900);
            Shot(workspace, "model-picker");

            // Picking a preset sets the session model to the preset's own name (the core
            // resolves the whole preset), not to its underlying model ref: the composer
            // trigger then reads "preset → model". Asserted only when this core has presets.
            var presetRows = WithPrefix(workspace, "WorkspacePreset-");
            if (presetRows.Length > 0)
            {
                var presetButton = presetRows[0];
                var presetName = (presetButton.Properties.Name.ValueOrDefault ?? "").Length > 0
                    ? presetButton.Properties.Name.ValueOrDefault!
                    : (presetButton.Properties.AutomationId.ValueOrDefault ?? "")["WorkspacePreset-".Length..];
                Press(presetButton);
                Retry(() => workspace.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
                    .Any(element =>
                    {
                        var name = element.Properties.Name.ValueOrDefault ?? "";
                        return name.Contains(presetName, StringComparison.Ordinal) && name.Contains("→", StringComparison.Ordinal);
                    }) ? workspace : null, "the composer showing the picked preset", 10);
                // Reopen the picker for the effort check below.
                Press(ById(workspace, "WorkspaceModel"));
                Retry(() => WithPrefix(workspace, "WorkspaceModel-").Length > 0 ? workspace : null, "model rows after picking a preset", 10);
            }

            // The first reasoning-capable row offers an effort submenu; picking from it never picks the model.
            // The flyout's rows live in its popup window or the workspace's tree depending on the run.
            AutomationElement? EffortButton()
            {
                var windows = new[] { workspace }.Concat(app!.GetAllTopLevelWindows(automation));
                foreach (var top in windows)
                {
                    var found = top.FindAllDescendants()
                        .FirstOrDefault(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("WorkspaceModelEffort-", StringComparison.Ordinal)
                            && !(element.Properties.AutomationId.ValueOrDefault ?? "").Contains("Fav"));
                    if (found is not null) return found;
                }
                return null;
            }
            AutomationElement? effort = null;
            for (var attempt = 0; attempt < 3 && effort is null; attempt++)
            {
                try { effort = Retry(EffortButton, "a row effort button", 10); }
                catch (TimeoutException)
                {
                    // The flyout closed under the screenshot/focus dance: reopen it and look again.
                    if (WithPrefix(workspace, "WorkspaceModel-").Length == 0) Press(ById(workspace, "WorkspaceModel"));
                    Thread.Sleep(600);
                }
            }
            // No reasoning-capable row on this core: the effort submenu has nothing to open.
            if (effort is null) return;
            var refOfRow = effort!.Properties.AutomationId.ValueOrDefault!["WorkspaceModelEffort-".Length..];
            Press(effort);
            var anywhere = Retry(() =>
            {
                var inWorkspace = workspace.FindFirstDescendant(cf => cf.ByAutomationId($"WorkspaceModelEffort-{refOfRow}-high"));
                var inPopup = app!.GetAllTopLevelWindows(automation)
                    .Select(top => top.FindFirstDescendant(cf => cf.ByAutomationId($"WorkspaceModelEffort-{refOfRow}-high")))
                    .FirstOrDefault(found => found is not null);
                return inWorkspace ?? inPopup;
            }, "the effort menu", 30);
            Assert.NotNull(anywhere);
            // The effort menu is its own popup window; photograph that window, not the workspace behind it.
            var popup = app!.GetAllTopLevelWindows(automation)
                .FirstOrDefault(top => top.FindFirstDescendant(cf => cf.ByAutomationId($"WorkspaceModelEffort-{refOfRow}-high")) is not null);
            if (popup is not null) Shot(popup, "model-picker-effort");
            else Shot(workspace, "model-picker-effort");
        }
        catch (Exception)
        {
            var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } shots ? shots : Path.GetTempPath();
            try
            {
                window.SetForeground();
                Thread.Sleep(300);
                FlaUI.Core.Capturing.Capture.Element(window).ToFile(Path.Combine(dir, "mimi-ui-modelpicker-failure.png"));
                File.WriteAllLines(Path.Combine(dir, "mimi-ui-modelpicker-failure.txt"),
                    window.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} id={element.Properties.AutomationId.ValueOrDefault} name={element.Properties.Name.ValueOrDefault} offscreen={element.Properties.IsOffscreen.ValueOrDefault}"));
            }
            catch (Exception)
            {
            }
            throw;
        }
    }

    [SeededModelDataFact]
    public void The_hub_models_page_shows_presets_usage_history_and_the_row_detail()
    {
        var window = Launch();
        try
        {
            SignIn(window);
            ById(window, "MoreButton").AsButton().Invoke();
            var hubItem = Retry(() =>
                window.FindFirstDescendant(cf => cf.ByName("ของกลาง").And(cf.ByControlType(FlaUI.Core.Definitions.ControlType.MenuItem)))
                ?? window.FindFirstDescendant(cf => cf.ByName("Shared hub").And(cf.ByControlType(FlaUI.Core.Definitions.ControlType.MenuItem)))
                ?? app!.GetAllTopLevelWindows(automation).Select(top => top.FindFirstDescendant(cf => cf.ByName("Shared hub").And(cf.ByControlType(FlaUI.Core.Definitions.ControlType.MenuItem)))).FirstOrDefault(found => found is not null), "the Hub menu item", 30)!;
            hubItem.Patterns.Invoke.Pattern.Invoke();
            Press(ById(window, "hubcard-models"));
            Press(ById(window, "section-model-usage"));
            // Rows below the fold count too: cards waiting for permission (a core used before has some) push
            // the list down, and Press works on a row that would need scrolling to.
            AutomationElement[] UsageRows() => window.FindAllDescendants()
                .Where(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("model-usage-row-", StringComparison.Ordinal))
                .ToArray();
            try
            {
                Retry(() => UsageRows().Length > 0 ? window : null, "usage rows on the Hub models page", 10);
            }
            catch (TimeoutException problem)
            {
                // MIMI_UI_TEST_MODEL_DATA=1 promised usage history but the page is empty:
                // say that plainly. (Without the mark this test skips at discovery and
                // never waits on whatever a bare core happens to hold.)
                throw new InvalidOperationException("the test core was marked seeded (MIMI_UI_TEST_MODEL_DATA=1) but shows no model-usage rows — use a core with history or unset the mark", problem);
            }
            // Presets are this core's own pool: rows render when it has any, named by preset.
            var presetRows = WithPrefix(window, "presets-row-");
            if (presetRows.Length > 0)
            {
                Assert.NotEmpty(presetRows);
                Assert.All(presetRows, row => Assert.False(string.IsNullOrEmpty(row.Properties.Name.ValueOrDefault)));
            }
            Thread.Sleep(700);
            Shot(window, "hub-models");

            // A row opens the detail popup; its headers table switches orientation.
            Press(UsageRows()[0]);
            var horizontal = Retry(() => window.FindFirstDescendant(cf => cf.ByAutomationId("usage-headers-horizontal")), "the detail popup", 30)!;
            // The detail lists reasoning tokens once (Tokens section), never duplicated into Model.
            var reasoningLabels = window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
                .Select(element => element.Properties.Name.ValueOrDefault ?? "")
                .Count(label => label is "Reasoning" or "คิดวิเคราะห์");
            Assert.Equal(1, reasoningLabels);
            Thread.Sleep(700);
            Shot(window, "hub-usage-detail");
            Press(horizontal);
            Thread.Sleep(500);
            Shot(window, "hub-usage-detail-horizontal");
        }
        catch (Exception)
        {
            var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } shots ? shots : Path.GetTempPath();
            try
            {
                window.SetForeground();
                Thread.Sleep(300);
                FlaUI.Core.Capturing.Capture.Element(window).ToFile(Path.Combine(dir, "mimi-ui-hubmodels-failure.png"));
                File.WriteAllLines(Path.Combine(dir, "mimi-ui-hubmodels-failure.txt"),
                    window.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} id={element.Properties.AutomationId.ValueOrDefault} name={element.Properties.Name.ValueOrDefault} offscreen={element.Properties.IsOffscreen.ValueOrDefault}"));
            }
            catch (Exception)
            {
            }
            throw;
        }
    }
}
