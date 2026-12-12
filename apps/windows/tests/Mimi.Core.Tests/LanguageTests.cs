using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Mimi.Core.Hub;

namespace Mimi.Core.Tests;

/// <summary>What a language decides besides its words: the direction of the layout, dates, and pages built from words.</summary>
public sealed partial class LanguageTests : IDisposable
{
    public void Dispose() => Loc.Set(Loc.DefaultLanguage);

    private static LanguageCatalog RightToLeft() =>
        LanguageCatalog.Parse("x-rtl", """{ "@name": "RTL", "@direction": "rtl", "@culture": "he-IL", "common.chat": "צ׳אט" }""");

    [Fact]
    public void The_catalog_decides_the_direction_of_the_layout()
    {
        Assert.False(Loc.IsRightToLeft);
        using (Loc.Add(RightToLeft()))
        {
            var seen = new List<bool>();
            void Note() => seen.Add(Loc.IsRightToLeft);
            Loc.Changed += Note;
            try
            {
                Loc.Set("x-rtl");
                Assert.True(Loc.IsRightToLeft);
                Assert.Equal("he-IL", Loc.Culture.Name);
                Assert.Equal("צ׳אט", Loc.T("common.chat"));
                // A text this language has not got yet shows in the default one, not as a key.
                Assert.Equal("คุณ", Loc.T("common.you"));
                Assert.Contains(("x-rtl", "RTL"), Loc.Languages);
                Loc.Set("en");
                Assert.False(Loc.IsRightToLeft);
                Assert.Equal([true, false], seen);
            }
            finally
            {
                Loc.Changed -= Note;
            }
        }
        Assert.DoesNotContain(("x-rtl", "RTL"), Loc.Languages);
    }

    [Theory]
    [InlineData("""{ "@direction": "ltr", "@culture": "en-GB" }""", "@name")]
    [InlineData("""{ "@name": "X", "@culture": "en-GB" }""", "@direction")]
    [InlineData("""{ "@name": "X", "@direction": "up", "@culture": "en-GB" }""", "\"ltr\" or \"rtl\"")]
    [InlineData("""{ "@name": "X", "@direction": "ltr" }""", "@culture")]
    [InlineData("""{ "@name": "X", "@direction": "ltr", "@culture": "not a culture" }""", "@culture")]
    [InlineData("""{ "@name": "X", "@direction": "ltr", "@culture": "en-GB", "a.b": "1", "a.b": "2" }""", "appears twice")]
    [InlineData("""{ "@name": "X", "@direction": "ltr", "@culture": "en-GB", "a.b": 1 }""", "must be a string")]
    [InlineData("[]", "one JSON object")]
    [InlineData("{", "not valid JSON")]
    public void A_wrong_catalog_says_what_is_wrong(string json, string reason) =>
        Assert.Contains(reason, Assert.Throws<FormatException>(() => LanguageCatalog.Parse("x", json)).Message);

    /// <summary>Plan 2026-12-01: an API key is the main route; monthly plans carry a visible terms risk.</summary>
    [Fact]
    public void Provider_choice_recommends_api_key_and_warns_about_monthly_plans()
    {
        foreach (var code in Loc.Languages.Select(language => language.Code))
        {
            Loc.Set(code);
            var risk = Loc.T("manage.monthly_plan_risk");
            Assert.Contains("API key", risk);
            Assert.Contains("API key", Loc.T("setup.api_key_recommended"));
            Assert.Contains("API key", Loc.T("setup.choose_how_mimi_talks_to_a"));
            Assert.Contains(risk, Catalog.ClaudeDisclosure);
            Assert.Contains(code == "th" ? "มีความเสี่ยง" : "risk", Loc.T("setup.use_your_claude_subscription"));
        }
        Loc.Set("th");
        Assert.Contains("แพ็กเกจรายเดือน", Loc.T("manage.monthly_plan_risk"));
    }

    [Fact]
    public void Placeholders_are_filled_by_name_and_double_braces_are_left_alone()
    {
        using (Loc.Add(LanguageCatalog.Parse("x-names", """{ "@name": "N", "@direction": "ltr", "@culture": "en-GB", "common.chat": "{b} then {a} {{a}} {missing}" }""")))
        {
            Loc.Set("x-names");
            Assert.Equal("2 then {b} {{a}} {missing}", Loc.T("common.chat", ("a", "{b}"), ("b", 2)));
        }
    }

    [Fact]
    public void Pages_built_from_words_follow_the_language_and_keep_their_identity_within_one()
    {
        Loc.Set("th");
        var thai = Catalog.Agents;
        Assert.Same(thai, Catalog.Agents);
        Assert.Equal("ผู้ช่วย", thai.Label);
        Loc.Set("en");
        Assert.Equal("Assistants", Catalog.Agents.Label);
        Assert.Equal("Assistants", Catalog.AgentPage.Label);
        Assert.Same(Catalog.Agents, Catalog.AgentPage.Lists[0]);
        Assert.Contains(Catalog.HubTabs, tab => tab.Label == "Secrets");
        Assert.Equal("Short description", Catalog.AgentFields[0].Label);
        Assert.Contains("sandbox", WorkspaceText.FolderHint);
        Assert.DoesNotContain(WorkspaceText.ShellChoices, choice => choice.Label.Any(c => c is >= '฀' and <= '๿'));
        Loc.Set("th");
        Assert.Equal("ผู้ช่วย", Catalog.Agents.Label);
    }

    private static string AppSources([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "Mimi.App"));

    /// <summary>A dialog is not inside the window's content, so it does not inherit its direction.</summary>
    [Fact]
    public void Every_dialog_takes_the_languages_direction()
    {
        var dialogs = 0;
        var missing = new List<string>();
        foreach (var path in Directory.EnumerateFiles(AppSources(), "*.cs", SearchOption.AllDirectories))
        {
            if (path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")) continue;
            var source = SourceText.Read(File.ReadAllText(path)).Code;
            dialogs += AnyDialog().Count(source);
            if (AnyDialog().Count(source) != DirectedDialog().Count(source)) missing.Add(Path.GetFileName(path));
        }
        Assert.True(dialogs >= 20, $"only {dialogs} dialogs found");
        Assert.Empty(missing);
    }

    /// <summary>A placement is physical: only LayoutDirection.TrailingEdge may say which side.</summary>
    [Fact]
    public void No_menu_is_pinned_to_one_side()
    {
        var pinned = new[] { "*.cs", "*.xaml" }
            .SelectMany(pattern => Directory.EnumerateFiles(AppSources(), pattern, SearchOption.AllDirectories))
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj") && Path.GetFileName(path) != "LayoutDirection.cs")
            .Where(path => File.ReadAllText(path).Contains("EdgeAlignedRight", StringComparison.Ordinal) || File.ReadAllText(path).Contains("EdgeAlignedLeft", StringComparison.Ordinal))
            .Select(Path.GetFileName);
        Assert.Empty(pinned);
    }

    [GeneratedRegex(@"new\s+ContentDialog\b")]
    private static partial Regex AnyDialog();

    [GeneratedRegex(@"new\s+ContentDialog\s*\{\s*FlowDirection\s*=\s*(Controls\.)?LayoutDirection\.Flow\b")]
    private static partial Regex DirectedDialog();
}
