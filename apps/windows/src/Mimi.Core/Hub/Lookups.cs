using System.Text.Json;
using Mimi.Core.Net;

namespace Mimi.Core.Hub;

/// <summary>
/// The choice lists the forms offer (<see cref="FieldSpec.OptionsFrom"/>): models and presets, agents,
/// tools, skills, connectors, the provider catalog — read from the frames as they pass.
/// </summary>
public sealed class Lookups
{
    private readonly MimiSession session;
    private readonly Dictionary<string, IReadOnlyList<(string Value, string Label)>> lists = [];
    private readonly Dictionary<string, IReadOnlyList<JsonElement>> items = [];

    public Lookups(MimiSession session)
    {
        this.session = session;
        session.Raw += OnRaw;
        session.StateChanged += state =>
        {
            if (state is not SocketState.Online) return;
            // agents-list and chats-list go by themselves (MimiSession); the rest is asked once per connection.
            Refresh();
        };
    }

    /// <summary>Asks the lists again (a form opened after a settings change should not offer stale names).</summary>
    public void Refresh()
    {
        foreach (var type in new[] { "settings-get", "skills-list", "tools-list", "connector-connections", "workflows-list", "profile-get" })
            session.Send(Protocol.ClientFrames.Simple(type));
    }

    /// <summary>The user's profile (profile-get): the fields the agents may see.</summary>
    public JsonElement Profile { get; private set; }

    public event Action? Changed;

    public IReadOnlyList<(string Value, string Label)> Get(string name)
    {
        if (name == "accounts" || name.StartsWith("accounts:", StringComparison.Ordinal)) return Accounts(name.Length > 9 ? name[9..] : null);
        if (name.StartsWith("connections:", StringComparison.Ordinal))
        {
            var connector = name[12..];
            return [("", Loc.T("common.default_connection")), .. Items("connections").Where(entry => connector.Length == 0 || entry.S("connector") == connector)
                .Select(entry => (entry.S("id"), $"{entry.S("name")}{(entry.B("default") ? " ★" : "")}{(entry.B("connected") ? "" : Loc.T("common.not_connected_yet"))}"))];
        }
        return lists.TryGetValue(name, out var list) ? list : [];
    }

    /// <summary>The whole entries of a list (tools with their settings, connectors with their auth fields, connections).</summary>
    public IReadOnlyList<JsonElement> Items(string name) => items.TryGetValue(name, out var list) ? list : [];

    private void Keep(string name, JsonElement json, string path)
    {
        if (json.At(path).ValueKind == JsonValueKind.Array) items[name] = json.A(path).Select(item => item.Clone()).ToList();
    }

    /// <summary>The settings view as last sent (pages read the time zone, the ready flag…).</summary>
    public JsonElement Settings { get; private set; }

    private SpeechClient? speech;

    /// <summary>The core's speech engine: the voice fields ask it for voices and play a sample.</summary>
    public SpeechClient Speech => speech ??= new SpeechClient(session.Api);

    /// <summary>The accounts an <c>account</c> field offers (feature-tools.js accountOptions): OAuth accounts and mailboxes, of one service or all.</summary>
    public IReadOnlyList<(string Value, string Label)> Accounts(string? service)
    {
        if (Settings.ValueKind != JsonValueKind.Object) return [];
        var mail = Settings.A("mailAccounts").Select(account => (Account: account, Service: "mail"));
        return Settings.A("accounts").Select(account => (Account: account, Service: account.S("service")))
            .Concat(mail)
            .Where(entry => service is null || entry.Service == service)
            .Select(entry => (entry.Account.S("id"), $"{(entry.Account.S("name") is { Length: > 0 } name ? name : entry.Account.S("id"))}{(entry.Account.B("default") ? " ★" : "")}{(entry.Account.At("connected").ValueKind == JsonValueKind.False ? Loc.T("common.not_connected_yet") : "")}"))
            .ToList();
    }

    // Built once per settings view: forms ask for both lists for every model field they draw
    // (an agent form has eight), and rebuilding them each time made the form crawl when many
    // providers are connected. Invalidated when a settings frame lands (OnRaw below).
    private IReadOnlyList<Mimi.Core.Desktop.PickerModel>? pickerModels;
    private IReadOnlyList<Mimi.Core.Desktop.PickerPreset>? pickerPresets;

    /// <summary>The connected models with type/price/reasoning from the settings view, for the grouped picker.</summary>
    public IReadOnlyList<Mimi.Core.Desktop.PickerModel> PickerModels()
    {
        if (pickerModels is not null) return pickerModels;
        if (Settings.ValueKind != JsonValueKind.Object) return [];
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in Settings.A("providers")) names[provider.S("id")] = provider.S("name").Length > 0 ? provider.S("name") : provider.S("id");
        static double? Num(JsonElement item, string path) => item.At(path).ValueKind == JsonValueKind.Number && item.At(path).TryGetDouble(out var value) ? value : null;
        static IReadOnlyList<string>? Modalities(JsonElement model, string path) =>
            model.At(path).ValueKind == JsonValueKind.Array ? model.Strings(path).ToList() : null;
        pickerModels = Settings.A("models").Select(model =>
        {
            var modelRef = model.S("ref");
            var provider = Mimi.Core.Desktop.ModelPicker.Provider(modelRef);
            // The row shows the bare model name (settings labels carry badges/prices after it).
            var name = provider.Length > 0 ? modelRef[(provider.Length + 1)..] : modelRef;
            return new Mimi.Core.Desktop.PickerModel(
                modelRef, name.Length > 0 ? name : modelRef, provider,
                names.TryGetValue(provider, out var shown) ? shown : provider,
                model.S("type").Length > 0 ? model.S("type") : "—",
                model.B("costUnknown") ? null : Num(model, "cost.input"),
                model.B("costUnknown") ? null : Num(model, "cost.output"),
                model.B("costUnknown") ? null : Num(model, "cost.cacheRead"),
                model.At("reasoning").ValueKind is JsonValueKind.True or JsonValueKind.False ? model.B("reasoning") : null)
            { Input = Modalities(model, "input"), Output = Modalities(model, "output") };
        }).ToList();
        return pickerModels;
    }

    /// <summary>The model presets (name → model ref + its locked effort), for the picker's Preset section.</summary>
    public IReadOnlyList<Mimi.Core.Desktop.PickerPreset> PickerPresets() =>
        pickerPresets ??= Settings.ValueKind != JsonValueKind.Object ? [] :
        Settings.A("presets").Select(preset => new Mimi.Core.Desktop.PickerPreset(
            preset.S("name"), preset.S("model"), preset.S("reasoning").Length > 0 ? preset.S("reasoning") : null)).ToList();

    private readonly Dictionary<string, bool> reasoning = new(StringComparer.Ordinal);

    /// <summary>Whether a model has a reasoning mode (<c>provider/model</c>); null when the catalog does not say, and for "" the core's default model.</summary>
    public bool? Reasoning(string modelRef)
    {
        if (modelRef.Length == 0 && Settings.ValueKind == JsonValueKind.Object) modelRef = Settings.At("defaults").S("model");
        return reasoning.TryGetValue(modelRef, out var has) ? has : null;
    }

    private void Set(string name, IEnumerable<(string, string)> entries) => lists[name] = entries.ToList();

    private void Connectors(JsonElement json)
    {
        Set("connectors", json.A("connectors").Select(connector => (connector.S("key"), connector.S("label") is { Length: > 0 } label ? $"{label} ({connector.S("key")})" : connector.S("key"))));
        Keep("connectors", json, "connectors");
    }

    private void OnRaw(string type, JsonElement json)
    {
        switch (type)
        {
            case "settings":
                Settings = json.At("settings");
                pickerModels = null;
                pickerPresets = null;
                var models = json.A("settings.models").Select(model => (model.S("ref"), model.S("label") is { Length: > 0 } label ? $"{label} ({model.S("ref")})" : model.S("ref"))).ToList();
                var presets = json.A("settings.presets").Select(preset => (preset.S("name"), $"🎛 {preset.S("name")} → {preset.S("model")}")).ToList();
                Set("presets", presets);
                Set("models-only", models);
                reasoning.Clear();
                foreach (var model in json.A("settings.models"))
                    if (model.At("reasoning").ValueKind is JsonValueKind.True or JsonValueKind.False) reasoning[model.S("ref")] = model.B("reasoning");
                Set("models", presets.Concat(models));
                Set("catalog", json.A("settings.catalog").Select(entry => (entry.S("id"), $"{entry.S("name")} ({entry.S("id")})")));
                break;
            case "profile":
                Profile = json.At("profile").Clone();
                break;
            case "workflows":
                Keep("workflows", json, "workflows");
                break;
            case "agents":
                Set("agents", json.A("agents").Select(agent => (agent.S("name"), agent.S("displayName") is { Length: > 0 } shown ? $"{shown} ({agent.S("name")})" : agent.S("name"))));
                Keep("agents", json, "agents");
                if (json.A("tools").Any()) Set("tools", json.A("tools").Select(tool => (tool.S("name"), $"{tool.S("name")} — {tool.S("risk")}")));
                break;
            case "skills":
                Set("skills", json.A("skills").Select(skill => (skill.S("name"), skill.S("name"))));
                Keep("skills", json, "skills");
                break;
            case "tools":
                Set("tools", json.A("tools").Select(tool => (tool.S("name"), $"{tool.S("name")} — {tool.S("risk")}")));
                Keep("tools", json, "tools");
                Keep("mcp", json, "mcp");
                if (json.At("connectors").ValueKind == JsonValueKind.Array) Connectors(json);
                Keep("connections", json, "connections");
                break;
            case "connector-connections":
                if (json.At("connectors").ValueKind == JsonValueKind.Array) Connectors(json);
                Keep("connections", json, "connections");
                break;
            default:
                return;
        }
        Changed?.Invoke();
    }
}
