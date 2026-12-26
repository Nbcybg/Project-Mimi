using System.Globalization;
using System.Text.Json;
using Mimi.Core.Protocol;

namespace Mimi.Core.Chat;

/// <summary>One product column of a <c>comparison_products</c> card.</summary>
/// <param name="Image">Id of a file the core stored; never a link (the app only fetches files from its own core).</param>
/// <param name="Url">The shop's page, only ever http or https; the app opens it when the person presses it, never by itself.</param>
public sealed record ComparisonItem(
    string Name, string? Image, string? Price, string? Stars,
    string? ImageSource = null, string? Url = null, string? Shop = null, string? Budget = null, string? OverBy = null);

public sealed record ComparisonRow(string Label, IReadOnlyList<string> Values);

public sealed record ComparisonCardData(IReadOnlyList<ComparisonItem> Items, IReadOnlyList<ComparisonRow> Rows, DateTimeOffset? CheckedAt = null);

/// <summary>One place of a <c>places</c> card: the number of its pin and what the list says about it.</summary>
public sealed record PlaceItemData(long N, string Name, string? Address, double Lat, double Lon, string? Category, string? Hours, string? Phone, string? Stars, double? Distance);

/// <summary>One tile of the map picture: the id of a stored picture, and its top left corner in pixels of the frame.</summary>
public sealed record PlaceTileData(string Image, double X, double Y);

/// <summary>One pin of the map picture: the place's number, and the point it marks in pixels of the frame.</summary>
public sealed record PlacePinData(long N, double X, double Y);

/// <summary>The map picture of a <c>places</c> card (packages/shared/src/cards.ts): all numbers are pixels of the frame.</summary>
public sealed record PlacesMapData(double Width, double Height, double TileSize, IReadOnlyList<PlaceTileData> Tiles, IReadOnlyList<PlacePinData> Pins, string Attribution);

/// <summary>The data of a <c>places</c> card; without a map (the tiles could not be fetched) only the list is drawn.</summary>
public sealed record PlacesCardData(string Query, IReadOnlyList<PlaceItemData> Items, PlacesMapData? Map);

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

    // The method Places(CardView) has the same name as the type, so the type's name is kept apart.
    public const string PlacesType = "places";

    public const string CodeReport = "code_report";

    public const string SideSession = "side_session";

    /// <summary>True when this app has a component for the type.</summary>
    public static bool Knows(string type) => type is ComparisonProducts or PlacesType or CodeReport or SideSession;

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

    /// <summary>The text of <c>★ 4.8 (1,200)</c>, or null without a rating (a null is no rating, not zero).</summary>
    internal static string? StarsOf(JsonElement rating, JsonElement reviews)
    {
        if (rating.ValueKind != JsonValueKind.Number || !rating.TryGetDouble(out var value) || !double.IsFinite(value)) return null;
        var text = $"★ {value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}";
        return reviews.ValueKind == JsonValueKind.Number && reviews.TryGetInt64(out var count) ? $"{text} ({count:N0})" : text;
    }

    private static bool IsFileId(string? id) =>
        id is { Length: 36 } && id.All(c => Uri.IsHexDigit(c) || c == '-');

    private static string? Text(JsonElement parent, string key) =>
        parent.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>A number a card sends, only when it is a real finite one: an endless or broken one would wreck the layout.</summary>
    private static bool Number(JsonElement parent, string key, out double number)
    {
        number = 0;
        return parent.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out number) && double.IsFinite(number);
    }

    /// <summary>A whole number from 1 (a pin's or a place's number), or null.</summary>
    private static long? Count(JsonElement parent, string key) =>
        parent.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out var count) && count > 0 ? count : null;

    /// <summary>An address the app may open: a web page, never <c>javascript:</c> or a file on the disk.</summary>
    private static string? WebAddress(string? url) =>
        url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? url : null;

    /// <summary>An ISO time the core sent, or null when it is missing or not a time.</summary>
    private static DateTimeOffset? Moment(JsonElement parent, string key) =>
        Text(parent, key) is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when) ? when : null;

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
            var budget = Text(item, "budget");
            if (budget is not ("within" or "over")) budget = null;
            // How far over the budget only means something against a budget, and only with the core's own figure.
            var overBy = budget == "over" && Text(item, "overBy") is { Length: > 0 } over ? over : null;
            columns.Add(new ComparisonItem(
                name,
                IsFileId(image) ? image : null,
                Text(item, "price") is { Length: > 0 } price ? price : null,
                StarsOf(rating, reviews),
                Text(item, "imageSource") is { Length: > 0 } source ? source : null,
                WebAddress(Text(item, "url")),
                Text(item, "shop") is { Length: > 0 } shop ? shop : null,
                budget,
                overBy));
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
        return new ComparisonCardData(columns, rows, Moment(data, "checkedAt"));
    }

    /// <summary>
    /// The data of a <c>places</c> card, or null when it is not a query with at most 20 places and a map of at most
    /// 24 stored tiles. A tile that is not the id of a stored file is left out: it could only be a link.
    /// </summary>
    public static PlacesCardData? Places(CardView card)
    {
        if (card.Type != PlacesType || card.Data.ValueKind != JsonValueKind.Object) return null;
        var data = card.Data;
        if (Text(data, "query") is not { } query) return null;
        if (!data.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return null;
        if (items.GetArrayLength() > 20) return null;
        var places = new List<PlaceItemData>(items.GetArrayLength());
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Text(item, "name") is not { } name) return null;
            if (Count(item, "n") is not { } n) return null;
            if (!Number(item, "lat", out var lat) || lat is < -90 or > 90) return null;
            if (!Number(item, "lon", out var lon) || lon is < -180 or > 180) return null;
            item.TryGetProperty("rating", out var rating);
            item.TryGetProperty("reviews", out var reviews);
            places.Add(new PlaceItemData(
                n, name, Text(item, "address"), lat, lon,
                Text(item, "category"), Text(item, "hours"), Text(item, "phone"),
                StarsOf(rating, reviews),
                Number(item, "distance", out var distance) ? distance : null));
        }
        PlacesMapData? map = null;
        if (data.TryGetProperty("map", out var mapData) && mapData.ValueKind != JsonValueKind.Null)
        {
            if (mapData.ValueKind != JsonValueKind.Object) return null;
            if (!Number(mapData, "width", out var width) || width is < 1 or > 4096) return null;
            if (!Number(mapData, "height", out var height) || height is < 1 or > 4096) return null;
            if (!Number(mapData, "tileSize", out var tileSize) || tileSize is < 1 or > 4096) return null;
            if (!mapData.TryGetProperty("tiles", out var tiles) || tiles.ValueKind != JsonValueKind.Array || tiles.GetArrayLength() > 24) return null;
            var pictures = new List<PlaceTileData>(tiles.GetArrayLength());
            foreach (var tile in tiles.EnumerateArray())
            {
                if (tile.ValueKind != JsonValueKind.Object) return null;
                var image = Text(tile, "image");
                if (!Number(tile, "x", out var x) || !Number(tile, "y", out var y)) return null;
                if (!IsFileId(image)) continue;
                pictures.Add(new PlaceTileData(image!, x, y));
            }
            if (!mapData.TryGetProperty("pins", out var pins) || pins.ValueKind != JsonValueKind.Array) return null;
            var marks = new List<PlacePinData>(pins.GetArrayLength());
            foreach (var pin in pins.EnumerateArray())
            {
                if (pin.ValueKind != JsonValueKind.Object || Count(pin, "n") is not { } pinNumber) return null;
                if (!Number(pin, "x", out var x) || !Number(pin, "y", out var y)) return null;
                marks.Add(new PlacePinData(pinNumber, x, y));
            }
            if (Text(mapData, "attribution") is not { } attribution) return null;
            map = new PlacesMapData(width, height, tileSize, pictures, marks, attribution);
        }
        return new PlacesCardData(query, places, map);
    }
}
