using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mimi.Core.Chat;
using Mimi.Core.Hub;

namespace Mimi.Core.Tests;

/// <summary>
/// The guard over the language catalogs (apps/windows/I18N.md): every language has every key with the same
/// placeholders, every key is used and every used key exists, and no new words are written into the code.
/// </summary>
public sealed partial class CatalogTests
{
    /// <summary>Literals that are not words to translate. Each needs its reason; a line that no longer matches fails.</summary>
    private static readonly (string File, string Text, string Reason)[] Allowed =
    [
        ("Mimi.Core/Protocol/MessageFormat.cs", "เแโใไ", "the Thai vowels written before their consonant: text is not cut after one"),
        ("Mimi.App/MainWindow.xaml", "Mimi", "the product's name"),
        ("Mimi.App/Views/ChatListView.xaml", "Ctrl K", "the keys of a shortcut"),
        ("Mimi.App/Views/ConnectView.xaml", "https://mimi.example.com", "an example address"),
        ("Mimi.App/App.xaml.cs", "Mimi", "the product's name"),
        ("Mimi.App/App.xaml", "ms-appx:///Assets/Fonts/Kanit.ttc#Kanit", "the font's file and family name"),
        ("Mimi.App/App.xaml", "Segoe UI Variable Text, Segoe UI, Leelawadee UI", "the names of Windows' fonts for long text"),
        ("Mimi.App/MainWindow.xaml.cs", "Mimi", "the product's name"),
        ("Mimi.App/Views/Workspace.cs", "Mimi Workspace", "the product's name"),
        ("Mimi.App/Views/Workspace.cs", "PowerShell", "the program's name"),
        ("Mimi.App/Views/Workspace.cs", "pwsh", "the program's name"),
        ("Mimi.App/Controls/SpecForm.cs", "{{ $json.text }}", "an example expression"),
        ("Mimi.App/Controls/WorkflowGraph.cs", "\\n\\nid: ", "the field's name in the workflow file"),
        ("Mimi.App/Views/ChatView.Background.cs", "HH:mm", "a time format"),
        ("Mimi.App/Views/SettingsSections.cs", "Aa", "a sample of the text size"),
        ("Mimi.App/Views/SettingsSections.cs", "github.com/Nbcybg/Project-Mimi", "an address"),
        ("Mimi.App/Views/SettingsSections.cs", "© OpenStreetMap contributors (ODbL)", "a credit in the words its owner asks for"),
        ("Mimi.App/Views/SettingsSections.cs", "DeepSeek · Claude · MiMo", "product names"),
        ("Mimi.App/Views/SettingsSections.cs", "ElevenLabs", "a product's name"),
        ("Mimi.App/Views/SettingsSections.cs", "Anima · Krea 2", "product names"),
        ("Mimi.App/Views/SettingsSections.cs", "Node.js · TypeScript · .NET 10 · WinUI 3 / Windows App SDK · SQLite · Three.js + VRM · Vercel AI SDK · Zod", "product names"),
        ("Mimi.App/Views/SetupWizard.cs", "API key", "the providers' own term, the same in every language"),
        ("Mimi.App/Views/WorkflowEditor.cs", "Webhook", "a technical term, the same in every language"),
    ];

    private static string Windows([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private static string Strings => Path.Combine(Windows(), "src", "Mimi.Core", "Strings");

    private static IEnumerable<(string File, string Source)> Sources(string pattern)
    {
        var root = Path.Combine(Windows(), "src");
        foreach (var path in Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories))
        {
            var file = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (file.Split('/').Any(part => part is "bin" or "obj" or "vendor")) continue;
            yield return (file, File.ReadAllText(path));
        }
    }

    private static Dictionary<string, LanguageCatalog> Catalogs() => Directory.EnumerateFiles(Strings, "*.json")
        .Select(path => LanguageCatalog.Parse(Path.GetFileNameWithoutExtension(path), File.ReadAllText(path)))
        .ToDictionary(catalog => catalog.Code);

    /// <summary>Fails with every problem, one to a line (Assert.Equal would cut the list short).</summary>
    private static void AssertNone(IEnumerable<string> problems)
    {
        var list = problems.Order(StringComparer.Ordinal).ToList();
        if (list.Count > 0) Assert.Fail($"{list.Count} problem(s):\n{string.Join('\n', list)}");
    }

    private static (List<KeyUse> Uses, List<string> Problems) Uses()
    {
        var uses = new List<KeyUse>();
        var problems = new List<string>();
        foreach (var (file, source) in Sources("*.cs"))
        {
            if (file == "Mimi.Core/Loc.cs") continue; // the catalog itself: its calls pass keys through
            var found = CatalogGuard.KeysInCode(file, source);
            uses.AddRange(found.Uses);
            problems.AddRange(found.Problems);
        }
        foreach (var (file, source) in Sources("*.xaml")) uses.AddRange(CatalogGuard.KeysInXaml(file, source));
        return (uses, problems);
    }

    [Fact]
    public void Every_catalog_file_is_built_into_the_app()
    {
        Assert.Equal(Catalogs().Keys.Order(StringComparer.Ordinal), Loc.Languages.Select(language => language.Code).Order(StringComparer.Ordinal));
        Assert.Equal(Loc.DefaultLanguage, Loc.Languages[0].Code);
    }

    [Fact]
    public void Every_language_has_exactly_the_default_languages_keys()
    {
        var catalogs = Catalogs();
        var keys = catalogs[Loc.DefaultLanguage].Texts.Keys.ToHashSet();
        var problems = catalogs.Values.SelectMany(catalog =>
            keys.Except(catalog.Texts.Keys).Select(key => $"{catalog.Code}.json misses {key}")
                .Concat(catalog.Texts.Keys.Except(keys).Select(key => $"{catalog.Code}.json has {key}, which {Loc.DefaultLanguage}.json does not"))
                .Concat(catalog.Texts.Where(entry => entry.Value.Length == 0).Select(entry => $"{catalog.Code}.json: {entry.Key} is empty")));
        AssertNone(problems);
        AssertNone(keys.Where(key => !KeyShape().IsMatch(key)).Select(key => $"{key}: a key is area.words_in_lower_case"));
    }

    [Fact]
    public void Every_language_fills_the_same_placeholders()
    {
        var catalogs = Catalogs();
        var problems = new List<string>();
        foreach (var (key, text) in catalogs[Loc.DefaultLanguage].Texts)
        {
            var wanted = string.Join(", ", Loc.PlaceholdersOf(text).Distinct().Order(StringComparer.Ordinal));
            var literal = DoubleBrace().Count(text);
            foreach (var catalog in catalogs.Values)
            {
                if (!catalog.Texts.TryGetValue(key, out var other)) continue; // the key test reports it
                var has = string.Join(", ", Loc.PlaceholdersOf(other).Distinct().Order(StringComparer.Ordinal));
                if (has != wanted) problems.Add($"{catalog.Code}.json: {key} has {{{has}}}, {Loc.DefaultLanguage}.json has {{{wanted}}}");
                if (DoubleBrace().Count(other) != literal) problems.Add($"{catalog.Code}.json: {key} must keep its {literal} {{{{…}}}}");
            }
        }
        AssertNone(problems);
    }

    [Fact]
    public void Every_used_key_exists_and_every_key_is_used()
    {
        var keys = Catalogs()[Loc.DefaultLanguage].Texts;
        var (uses, problems) = Uses();
        problems.AddRange(uses.Where(use => !keys.ContainsKey(use.Key)).Select(use => $"{use.Where}: no text for the key \"{use.Key}\""));
        problems.AddRange(keys.Keys.Except(uses.Select(use => use.Key)).Select(key => $"unused: {key}"));
        AssertNone(problems);
        Assert.True(uses.Count > 1500, $"the scan found only {uses.Count} uses: it no longer reads the sources");
    }

    [Fact]
    public void Every_call_fills_exactly_the_placeholders_of_its_text()
    {
        var keys = Catalogs()[Loc.DefaultLanguage].Texts;
        var problems = new List<string>();
        foreach (var use in Uses().Uses)
        {
            if (use.Arguments is null || !keys.TryGetValue(use.Key, out var text)) continue;
            var wanted = string.Join(", ", Loc.PlaceholdersOf(text).Distinct().Order(StringComparer.Ordinal));
            var passed = string.Join(", ", use.Arguments.Order(StringComparer.Ordinal));
            if (wanted != passed) problems.Add($"{use.Where}: {use.Key} needs {{{wanted}}}, the call passes {{{passed}}}");
        }
        AssertNone(problems);
    }

    [Fact]
    public void No_words_for_the_screen_are_written_into_the_sources()
    {
        var found = new List<(string File, string Text, string Where)>();
        foreach (var (file, source) in Sources("*.cs"))
        {
            found.AddRange(CatalogGuard.HardcodedInCode(source).Select(hit => (file, hit.Text, $"{file}:{hit.Line}: {hit.Why}: \"{hit.Text}\"")));
        }
        foreach (var (file, source) in Sources("*.xaml"))
        {
            found.AddRange(CatalogGuard.HardcodedInXaml(source).Select(hit => (file, hit.Text, $"{file}: {hit.Why}: \"{hit.Text}\"")));
        }
        foreach (var (file, source) in Sources("*.html"))
        {
            found.AddRange(CatalogGuard.HardcodedInPage(source).Select(hit => (file, hit.Text, $"{file}:{hit.Line}: words in the page: {hit.Text}")));
        }
        var problems = found.Where(hit => !Allowed.Any(entry => entry.File == hit.File && entry.Text == hit.Text)).Select(hit => hit.Where)
            .Concat(Allowed.Where(entry => !found.Any(hit => hit.File == entry.File && hit.Text == entry.Text)).Select(entry => $"allowed but gone: {entry.File}: \"{entry.Text}\""));
        AssertNone(problems);
    }

    [Fact]
    public void No_static_value_keeps_the_first_languages_words() =>
        AssertNone(Sources("*.cs").SelectMany(file => CatalogGuard.FrozenWords(file.Source).Select(line => $"{file.File}:{line}: use a property or PerLanguage<T>")));

    [Theory]
    [InlineData("static readonly string Title = Loc.T(\"a.b\");")]
    [InlineData("public static readonly IReadOnlyList<(string Engine, string Label)> Engines =\n[\n    (\"webview2\", Loc.T(\"a.b\")),\n    (\"firefox\", \"Firefox; => x\"),\n];")]
    [InlineData("private static string[] Steps { get; } = [Loc.T(\"a.b\")];")]
    [InlineData("static readonly string Both = $\"{Loc.T(\"a.b\")} 1\";")]
    public void The_guard_sees_words_frozen_in_a_static_value(string code) => Assert.NotEmpty(CatalogGuard.FrozenWords(code));

    [Theory]
    [InlineData("public static string Title => Loc.T(\"a.b\");")]
    [InlineData("private static readonly PerLanguage<string> words = new(() => Loc.T(\"a.b\"));")]
    [InlineData("static readonly TextKey Title = Loc.Key(\"a.b\");")]
    [InlineData("public static string Name(int n) => Loc.T(\"a.b\", (\"n\", n)); private string mine = Loc.T(\"a.c\");")]
    [InlineData("private static int count = 0; void Show() => label.Text = Loc.T(\"a.b\");")]
    public void The_guard_lets_words_built_when_asked_for_be(string code) => Assert.Empty(CatalogGuard.FrozenWords(code));

    // ---------- the guard itself notices what it is there for ----------

    [Theory]
    [InlineData("var note = \"บันทึกแล้ว\";")]
    [InlineData("var note = $\"{count} ไฟล์\";")]
    [InlineData("var note = $\"{(ok ? \"สำเร็จ\" : \"\")}\";")]
    [InlineData("var button = new Button { Content = \"Save\" };")]
    [InlineData("box.PlaceholderText = missing ? \"Pick one\" : \"\";")]
    [InlineData("panel.Children.Add(Ui.Hint(\"Nothing here yet\"));")]
    [InlineData("ToolTipService.SetToolTip(button, \"Remove\");")]
    [InlineData("var item = new TrayItem(\"Quit\");")]
    [InlineData("menu.Items.Add(Item(\"Delete node\", Remove));")]
    [InlineData("chat.Error = $\"Could not open {name}\";")]
    public void The_guard_sees_words_written_into_code(string code) => Assert.NotEmpty(CatalogGuard.HardcodedInCode(code));

    [Theory]
    [InlineData("// บันทึกแล้ว\nvar x = 1; /* ยกเลิก */")]
    [InlineData("var slash = \"http://x\"; var quote = '\"';")]
    [InlineData("var button = new Button { Content = Loc.T(\"common.save\"), Tag = \"save-button\" };")]
    [InlineData("panel.Children.Add(Ui.Button(\"×\", Close, \"ghost\"));")]
    [InlineData("if (def.Key == \"account\") return;")]
    public void The_guard_lets_code_and_comments_be(string code) => Assert.Empty(CatalogGuard.HardcodedInCode(code));

    [Theory]
    [InlineData("<Button Content=\"บันทึก\" />")]
    [InlineData("<TextBlock Text=\"Saved\" />")]
    [InlineData("<Button ToolTipService.ToolTip=\"Remove\" />")]
    [InlineData("<TextBlock>Hello there</TextBlock>")]
    public void The_guard_sees_words_written_into_xaml(string xaml) => Assert.NotEmpty(CatalogGuard.HardcodedInXaml(xaml));

    [Theory]
    [InlineData("<!-- ตัวต่อตัว --><Button tr:Tr.Content=\"common.save\" Style=\"{StaticResource MimiButton}\" />")]
    [InlineData("<TextBlock Text=\"{x:Bind Title}\" /><TextBlock Text=\"📌\" /><Button Content=\"&#xE712;\" />")]
    public void The_guard_lets_bindings_icons_and_keys_be(string xaml) => Assert.Empty(CatalogGuard.HardcodedInXaml(xaml));

    [Fact]
    public void The_guard_sees_words_in_a_page_but_not_in_its_comments()
    {
        Assert.Single(CatalogGuard.HardcodedInPage("<script>\n// ความเห็น\nthrow new Error('ผิดพลาด');\n</script>"));
        Assert.Empty(CatalogGuard.HardcodedInPage("<!-- ความเห็น -->\n<script>/* อีก */ const url = 'https://x';</script>"));
    }

    [Fact]
    public void The_guard_reads_keys_and_the_values_passed_to_them()
    {
        var (uses, problems) = CatalogGuard.KeysInCode("A.cs",
            "var a = Loc.T(\"a.one\", (\"n\", list.Count), (\"who\", Name(x, y)));\n"
            + "var b = Loc.T(kind == \"group\" ? \"a.two\" : \"a.three\");\n"
            + "var c = Loc.Key(\"a.four\"); var d = Loc.T(c); var e = $\"{Loc.T(\"a.five\")}\"; // Loc.T(\"a.comment\")");
        Assert.Empty(problems);
        Assert.Equal(["a.one", "a.two", "a.three", "a.four", "a.five"], uses.Select(use => use.Key));
        Assert.Equal(["n", "who"], uses[0].Arguments!);
        Assert.Null(uses[3].Arguments);
        Assert.NotEmpty(CatalogGuard.KeysInCode("A.cs", "Loc.T(\"a.one\", count);").Problems);
        Assert.NotEmpty(CatalogGuard.KeysInCode("A.cs", "Loc.T($\"a.{name}\");").Problems);
    }

    [Fact]
    public void The_team_board_is_a_hub_tab_with_user_decisions()
    {
        Loc.Set("th");
        Assert.Contains(Catalog.HubTabs, tab => tab.Lists.Any(list => list.Key == "team"));
        var team = Catalog.Team;
        Assert.Equal("team-board", team.Reply);
        Assert.Contains(team.Actions!, action => action.Label == Loc.T("team.pause"));
        var cancel = team.Actions!.First(action => action.Label == Loc.T("team.cancel"));
        var frame = cancel.Frame(JsonDocument.Parse("""{"id":7,"status":"running"}""").RootElement, new System.Text.Json.Nodes.JsonObject());
        Assert.NotNull(frame);
        Assert.Contains("team-action", frame!);
        Assert.Contains("cancel", frame!);

        // Reassign names the person who does the work (assignee), not the owner.
        var reassign = team.Actions!.First(action => action.Label == Loc.T("team.reassign"));
        Assert.Contains(reassign.Ask!, field => field.Path == "assignee");
        Assert.DoesNotContain(reassign.Ask!, field => field.Path == "owner");
        var send = reassign.Frame(JsonDocument.Parse("""{"id":7,"status":"running","owner":"mimi","assignee":"mimi"}""").RootElement,
            new System.Text.Json.Nodes.JsonObject { ["assignee"] = "tim" });
        Assert.NotNull(send);
        using (var parsed = JsonDocument.Parse(send!))
        {
            Assert.Equal("team-action", parsed.RootElement.GetProperty("type").GetString());
            Assert.Equal("reassign", parsed.RootElement.GetProperty("action").GetString());
            Assert.Equal("tim", parsed.RootElement.GetProperty("assignee").GetString());
            Assert.False(parsed.RootElement.TryGetProperty("owner", out _), "the owner is left as it was");
        }
        Loc.Set("en");
        Assert.Equal("Team work board", Catalog.Team.Label);
        Assert.Equal("New assignee", Loc.T("team.new_assignee"));
        Loc.Set(Loc.DefaultLanguage);
    }

    [Fact]
    public void The_settings_form_saves_the_ordered_fallback_list_and_the_audit_is_in_the_hub()
    {
        Loc.Set("th");
        Assert.Contains(Catalog.General.Fields!, field => field.Path == "fallback.models" && field.Kind == FieldKind.List);
        Assert.Contains(Catalog.General.Fields!, field => field.Path == "fallback.cooldownSeconds" && field.Kind == FieldKind.Number);
        var saved = Catalog.General.Save!(JsonDocument.Parse("""
            {"defaults":{},"timezone":"","session":{},"storage":{},"allowedDirs":[],"projectRoots":[],
             "fallback":{"models":["lab/flash","lab/pro"],"cooldownSeconds":90}}
            """).RootElement.Deserialize<System.Text.Json.Nodes.JsonObject>()!, null);
        Assert.Contains("settings-save", saved);
        Assert.Contains("lab/pro", saved);
        Assert.Equal("model-usage", Catalog.ModelUsage.Reply);
        Assert.Contains(Catalog.HubTabs, tab => tab.Key == "models" && tab.Lists.Any(list => list.Key == "model-usage"));
        // The history is window-filtered on the server and carries the detail fields the popup shows.
        Assert.Contains("sinceHours", Catalog.ModelUsage.Load!);
        Assert.Contains(Catalog.ModelUsage.Fields!, field => field.Path == "ttftMs");
        Assert.Contains(Catalog.ModelUsage.Fields!, field => field.Path == "headers.accept");
        Assert.Contains(Catalog.ModelUsage.Fields!, field => field.Path == "httpStatus");
        Loc.Set(Loc.DefaultLanguage);
    }

    [Fact]
    public void The_web_model_is_a_default_and_an_agent_choice_with_the_fallback_hint()
    {
        Loc.Set("th");
        // Defaults page (WP5 5c): one field beside the other model defaults, hint stating the
        // §7.3 fallback (web model → small model → main model) so an empty choice is not a mystery.
        var webDefault = Catalog.General.Fields!.Single(field => field.Path == "defaults.web_model");
        Assert.Equal(FieldKind.Choice, webDefault.Kind);
        Assert.Equal("models", webDefault.OptionsFrom);
        Assert.Equal(Loc.T("manage.default_web_model_hint"), webDefault.Hint);
        Assert.NotEmpty(webDefault.Hint!);
        // Per-agent override, same shape as the other per-capability model fields.
        var webAgent = Catalog.AgentFields.Single(field => field.Path == "models.web_model");
        Assert.Equal(FieldKind.Choice, webAgent.Kind);
        Assert.Equal(Loc.T("manage.web_model_hint"), webAgent.Hint);
        // The choice survives a settings save (defaults travel as one object).
        var saved = Catalog.General.Save!(JsonDocument.Parse("""
            {"defaults":{"web_model":"lab/cheap"},"timezone":"","session":{},"storage":{},"allowedDirs":[],"projectRoots":[],"fallback":{}}
            """).RootElement.Deserialize<System.Text.Json.Nodes.JsonObject>()!, null);
        Assert.Contains("\"web_model\":\"lab/cheap\"", saved);
        Loc.Set(Loc.DefaultLanguage);
    }

    [Fact]
    public void Model_prices_are_user_entered_per_model_and_stored_as_a_ui_setting()
    {
        Loc.Set("th");
        // Hub → โมเดล (WP6): one row per model from the settings view, price fields editable.
        Assert.Contains(Catalog.HubTabs, tab => tab.Key == "models" && tab.Lists.Any(list => list.Key == "model-prices"));
        var prices = Catalog.ModelPrices;
        Assert.Equal("model-prices", prices.Key);
        Assert.Contains(prices.Fields!, field => field.Path == "userPrice.input" && field.Kind == FieldKind.Number);
        Assert.Contains(prices.Fields!, field => field.Path == "userPrice.output" && field.Kind == FieldKind.Number);
        Assert.Contains(prices.Fields!, field => field.Path == "userPrice.cacheRead" && field.Kind == FieldKind.Number);
        // Saving sends the shared `ui` setting the core reads back as the user's price
        // (it overrides provider/catalog prices and syncs across devices).
        var saved = prices.Save!(JsonDocument.Parse("""
            {"ref":"lab/deepseek-v4.1-flash","userPrice":{"input":0.15,"output":0.6,"cacheRead":0.003}}
            """).RootElement.Deserialize<System.Text.Json.Nodes.JsonObject>()!, null);
        Assert.Contains("\"type\":\"ui-set\"", saved);
        Assert.Contains("mimi.modelPrice.lab/deepseek-v4.1-flash", saved);
        Assert.Contains("\"input\":0.15", saved);
        // Clearing both main fields removes the user's price (null), falling back to the
        // provider's own price instead of a guessed one.
        var cleared = prices.Save!(JsonDocument.Parse("""
            {"ref":"lab/deepseek-v4.1-flash","userPrice":{}}
            """).RootElement.Deserialize<System.Text.Json.Nodes.JsonObject>()!, null);
        Assert.Contains("\"mimi.modelPrice.lab/deepseek-v4.1-flash\":null", cleared);
        // The new Loc keys exist in both languages (checked by the shape test below too).
        Assert.Equal("ราคาโมเดล (USD ต่อ 1M token)", Loc.T("manage.model_prices"));
        Loc.Set("en");
        Assert.Equal("Model prices (USD per 1M tokens)", Loc.T("manage.model_prices"));
        Assert.Equal("Unknown price — costs incomplete", Loc.T("manage.price_unknown"));
        Loc.Set(Loc.DefaultLanguage);
    }

    [GeneratedRegex(@"^[a-z][a-z0-9]*\.[a-z0-9_]+$")]
    private static partial Regex KeyShape();

    [GeneratedRegex(@"\{\{")]
    private static partial Regex DoubleBrace();

    [Theory]
    [InlineData("convenience", "ร้านสะดวกซื้อ", "Convenience store")]
    [InlineData("Fast_Food", "อาหารจานด่วน", "Fast food")]
    [InlineData("Coffee shop", "คาเฟ่", "Café")]
    [InlineData("water_park", "water park", "water park")]
    [InlineData("yes", null, null)]
    [InlineData(null, null, null)]
    public void The_kind_of_a_place_is_in_the_language_of_the_app(string? kind, string? thai, string? english)
    {
        var before = Loc.Language;
        try
        {
            Loc.Set("th");
            Assert.Equal(thai, PlaceCategories.Name(kind));
            Loc.Set("en");
            Assert.Equal(english, PlaceCategories.Name(kind));
        }
        finally
        {
            Loc.Set(before);
        }
    }
}
