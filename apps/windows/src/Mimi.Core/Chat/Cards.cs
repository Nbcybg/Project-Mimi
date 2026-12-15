using System.Text.Json;
using Mimi.Core.Protocol;

namespace Mimi.Core.Chat;

/// <summary>One product column of a <c>comparison_products</c> card.</summary>
/// <param name="Image">Id of a file the core stored; never a link (the app only fetches files from its own core).</param>
public sealed record ComparisonItem(string Name, string? Image, string? Price, string? Stars);

public sealed record ComparisonRow(string Label, IReadOnlyList<string> Values);

public sealed record ComparisonCardData(IReadOnlyList<ComparisonItem> Items, IReadOnlyList<ComparisonRow> Rows);

/// <summary>News of a coding session (a <c>code_report</c> card): enough to name it and to open it.</summary>
public sealed record CodeReportCardData(long CodeId, string Title, string Folder, string Status);

/// <summary>A side room to open (a <c>side_session</c> card): <c>opened</c> under the invitation in the main room,
/// <c>report</c> under the summary of a finished round in the main room.</summary>
public sealed record SideSessionCardData(long ChatId, long SessionId, string Title, string Kind, long Round);

/// <summary>
/// The catalog of cards (packages/shared/src/cards.ts) as this app knows it. Pure data, tested without a window:
/// a card whose type is not here, or whose data does not have the expected shape, answers null, and the caller draws
/// the card's markdown fallback instead.
/// </summary>
public static class Cards
{
    public const string ComparisonProducts = "comparison_products";

    public const string CodeReport = "code_report";

    public const string SideSession = "side_session";

    /// <summary>True when this app has a component for the type.</summary>
    public static bool Knows(string type) => type is ComparisonProducts or CodeReport or SideSession;

    /// <summary>The data of a <c>side_session</c> card, or null when it names no room of a chat.</summary>
    public static SideSessionCardData? Side(CardView card)
    {
        if (card.Type != SideSession || card.Data.ValueKind != JsonValueKind.Object) return null;
        var data = card.Data;
        if (!data.TryGetProperty("chatId", out var chat) || chat.ValueKind != JsonValueKind.Number || !chat.TryGetInt64(out var chatId) || chatId <= 0) return null;
        if (!data.TryGetProperty("sessionId", out var room) || room.ValueKind != JsonValueKind.Number || !room.TryGetInt64(out var sessionId) || sessionId <= 0) return null;
        var kind = Text(data, "kind");
        if (kind is not ("opened" or "report")) return null;
        var round = data.TryGetProperty("round", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var found) ? found : 0;
        return new SideSessionCardData(chatId, sessionId, Text(data, "title") ?? "", kind, round);
    }

    /// <summary>The data of a <c>code_report</c> card, or null when it names no session.</summary>
    public static CodeReportCardData? Report(CardView card)
    {
        if (card.Type != CodeReport || card.Data.ValueKind != JsonValueKind.Object) return null;
        var data = card.Data;
        if (!data.TryGetProperty("codeId", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var codeId) || codeId <= 0) return null;
        return new CodeReportCardData(codeId, Text(data, "title") ?? "", Text(data, "folder") ?? "", Text(data, "status") ?? "");
    }

    /// <summary>The text of <c>★ 4.8 (1,200)</c>, or null without a rating.</summary>
    internal static string? StarsOf(JsonElement rating, JsonElement reviews)
    {
        if (rating.ValueKind != JsonValueKind.Number || !rating.TryGetDouble(out var value) || double.IsNaN(value)) return null;
        var text = $"★ {value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}";
        return reviews.ValueKind == JsonValueKind.Number && reviews.TryGetInt64(out var count) ? $"{text} ({count:N0})" : text;
    }

    private static bool IsFileId(string? id) =>
        id is { Length: 36 } && id.All(c => Uri.IsHexDigit(c) || c == '-');

    private static string? Text(JsonElement parent, string key) =>
        parent.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The data of a <c>comparison_products</c> card, or null when it is not 2-4 products with rows of one value each.</summary>
    public static ComparisonCardData? Comparison(CardView card)
    {
        if (card.Type != ComparisonProducts || card.Data.ValueKind != JsonValueKind.Object) return null;
        var data = card.Data;
        if (!data.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return null;
        var count = items.GetArrayLength();
        if (count is < 2 or > 4) return null;
        var columns = new List<ComparisonItem>(count);
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Text(item, "name") is not { } name) return null;
            item.TryGetProperty("rating", out var rating);
            item.TryGetProperty("reviews", out var reviews);
            var image = Text(item, "image");
            columns.Add(new ComparisonItem(name, IsFileId(image) ? image : null, Text(item, "price") is { Length: > 0 } price ? price : null, StarsOf(rating, reviews)));
        }
        var rows = new List<ComparisonRow>();
        if (data.TryGetProperty("rows", out var list))
        {
            if (list.ValueKind != JsonValueKind.Array) return null;
            foreach (var row in list.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object || Text(row, "label") is not { } label) return null;
                if (!row.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array) return null;
                var cells = new List<string>(count);
                foreach (var value in values.EnumerateArray())
                {
                    if (value.ValueKind != JsonValueKind.String) return null;
                    cells.Add(value.GetString() ?? "");
                }
                // A short row is padded, so a column is never missing; a long one is cut.
                while (cells.Count < count) cells.Add("-");
                rows.Add(new ComparisonRow(label, cells.Take(count).Select(cell => cell.Length > 0 ? cell : "-").ToList()));
            }
        }
        return new ComparisonCardData(columns, rows);
    }
}
