using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mimi.Core.Desktop;

/// <summary>A model the owner marked for coding: which, how hard it thinks, and what it is good for in their words.</summary>
public sealed record FavouriteModel(string Model, string Effort, string Note);

/// <summary>
/// What the chat may do with coding work (<c>settings.coding</c> of packages/shared/src/protocol.ts). The core keeps
/// it for the account, so a phone and this computer see the same choices.
/// </summary>
public sealed record CodingSettings(bool Chat, string MaxMode, IReadOnlyList<FavouriteModel> Models)
{
    /// <summary>The modes a chat may be given, loosest last. <c>bypass</c> is never one of them.</summary>
    public static readonly IReadOnlyList<string> Modes = ["plan", "manual", "auto", "build"];

    /// <summary>"" is the model's own default.</summary>
    public static readonly IReadOnlyList<string> Efforts = ["", "none", "minimal", "low", "medium", "high", "xhigh", "max"];

    public const int MaxModels = 20;
    public const int MaxNote = 500;

    /// <summary>The choices in a settings view, or null when the core is too old to have them.</summary>
    public static CodingSettings? From(JsonElement settings)
    {
        if (settings.ValueKind != JsonValueKind.Object || !settings.TryGetProperty("coding", out var coding) || coding.ValueKind != JsonValueKind.Object) return null;
        var models = new List<FavouriteModel>();
        if (coding.TryGetProperty("models", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in list.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || Text(entry, "model") is not { Length: > 0 } model) continue;
                models.Add(new FavouriteModel(model, Text(entry, "effort") ?? "", Text(entry, "note") ?? ""));
            }
        }
        var max = Text(coding, "maxMode") ?? "";
        return new CodingSettings(
            !coding.TryGetProperty("chat", out var chat) || chat.ValueKind != JsonValueKind.False,
            Modes.Contains(max) ? max : "build",
            models);
    }

    /// <summary>The body of <c>coding</c> in a <c>settings-save</c>. A row with no model chosen is left out.</summary>
    public JsonObject ToChange() => new()
    {
        ["chat"] = Chat,
        ["maxMode"] = Modes.Contains(MaxMode) ? MaxMode : "build",
        ["models"] = new JsonArray(Models.Where(model => model.Model.Length > 0).Select(model => (JsonNode)new JsonObject
        {
            ["model"] = model.Model,
            ["effort"] = model.Effort,
            ["note"] = model.Note.Trim(),
        }).ToArray()),
    };

    private static string? Text(JsonElement parent, string key) =>
        parent.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
