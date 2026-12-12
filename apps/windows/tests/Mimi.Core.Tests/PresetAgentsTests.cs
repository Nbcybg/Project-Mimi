using System.Text.Json;
using System.Text.Json.Nodes;
using Mimi.Core.Hub;

namespace Mimi.Core.Tests;

/// <summary>Starters that work on a folder (coder, pc-helper) take it when the agent is made.</summary>
public sealed class PresetAgentsTests
{
    private static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static readonly JsonElement Coder = Element("""
    {"id":"coder","name":"dev","displayName":"Dev","description":"d","label":"l","summary":"s","systemPrompt":"p","tools":["read_file"],"requiresFolder":"repo"}
    """);

    private static readonly JsonElement Secretary = Element("""
    {"id":"secretary","name":"mimi","displayName":"Mimi","description":"d","label":"l","summary":"s","systemPrompt":"p","tools":[]}
    """);

    [Fact]
    public void A_folder_starter_sends_the_chosen_folder_and_says_it_needs_one()
    {
        var made = PresetAgents.View(Coder, "dev", "Dev", workingFolder: " C:\\work\\repo ");
        Assert.Equal("repo", made.Str("requiresFolder"));
        Assert.Equal("C:\\work\\repo", made.Str("workingFolder"));
        // Left empty it is still sent, so the server says what is missing.
        Assert.True(PresetAgents.View(Coder, "dev", "Dev").ContainsKey("workingFolder"));
        // Never turned into an agent on all folders, or given other folders, behind the user's back.
        Assert.False(made.ContainsKey("privateWorkspace"));
        Assert.False(made.ContainsKey("sharedFolderRead"));
        Assert.False(made.ContainsKey("folders"));

        var plain = PresetAgents.View(Secretary, "mimi", "Mimi", model: "m", workingFolder: "C:\\ignored");
        Assert.False(plain.ContainsKey("requiresFolder"));
        Assert.False(plain.ContainsKey("workingFolder"));
        Assert.Equal("m", plain["models"]!["model"]!.GetValue<string>());
    }

    [Fact]
    public void Only_an_agent_that_can_do_folder_work_is_taken_for_it()
    {
        JsonElement[] Agents(string json) => [.. Element(json).EnumerateArray()];
        Assert.Null(PresetAgents.ForFolderWork(Coder, []));
        // Another agent, even the default one, is not handed the job.
        Assert.Null(PresetAgents.ForFolderWork(Coder, Agents("""[{"name":"mimi","workingFolder":""}]""")));
        // One made to need a folder that has none cannot run.
        Assert.Null(PresetAgents.ForFolderWork(Coder, Agents("""[{"name":"dev","requiresFolder":"repo","workingFolder":""}]""")));
        // The user's own agent of that name, from before the rule, is theirs to use.
        Assert.Equal("dev", PresetAgents.ForFolderWork(Coder, Agents("""[{"name":"dev","workingFolder":""}]""")));
        Assert.Equal("web", PresetAgents.ForFolderWork(Coder, Agents("""[{"name":"web","requiresFolder":"repo","workingFolder":"C:\\w"}]""")));
        Assert.Null(PresetAgents.ForFolderWork(Coder, Agents("""[{"name":"files","requiresFolder":"folder","workingFolder":"C:\\w"}]""")));
    }

    [Fact]
    public void The_starter_list_asks_for_the_folder_only_where_one_is_needed()
    {
        var actions = Catalog.AgentPresets.Actions!;
        foreach (var (preset, asks) in new[] { (Coder, true), (Secretary, false) })
        {
            var action = Assert.Single(actions, entry => entry.When!(preset));
            Assert.Equal(asks, action.Ask!.Any(field => field.Path == "workingFolder"));
            var frame = JsonNode.Parse(action.Frame(preset, new JsonObject { ["workingFolder"] = "C:\\repo" })!)!;
            Assert.Equal(asks ? "C:\\repo" : null, frame["agent"]!["workingFolder"]?.GetValue<string>());
        }
    }

    [Fact]
    public void The_working_folder_box_says_when_it_is_required()
    {
        Assert.Contains("git repo", WorkspaceText.WorkingFolderLabel("repo"));
        Assert.Contains("ต้องมี", WorkspaceText.WorkingFolderLabel("folder"));
        Assert.Contains("ไม่บังคับ", WorkspaceText.WorkingFolderLabel(""));
    }
}
