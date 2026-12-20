using System.Globalization;

namespace Mimi.Core.Desktop;

/// <summary>How much of a cost is known: nothing (no price at all), some calls priced, or every call priced.</summary>
public enum CostKind
{
    Unknown,
    Partial,
    Known,
}

/// <summary>
/// One way to write a cost, so "US$0.00" is never shown when nobody knows the price: a call without a
/// price makes the amount a floor ("US$0.12+"), and no price at all says so in words.
/// </summary>
public static class CostText
{
    /// <summary>The kind of a cost from its amount and how many calls had no known price.</summary>
    public static CostKind Kind(double costUsd, int unknownCalls) =>
        unknownCalls <= 0 ? CostKind.Known : costUsd > 0 ? CostKind.Partial : CostKind.Unknown;

    /// <summary>The amount alone, two decimals and up to four: US$0.12, US$1.2345.</summary>
    public static string Amount(double costUsd) => "US$" + costUsd.ToString("0.00##", CultureInfo.InvariantCulture);

    /// <summary>The cost as shown: "price unknown", "US$0.12+" (some calls unpriced) or "US$0.12".</summary>
    public static string Format(double costUsd, int unknownCalls) => Kind(costUsd, unknownCalls) switch
    {
        CostKind.Unknown => Loc.T("workspace.usage_price_unknown"),
        CostKind.Partial => Amount(costUsd) + "+",
        _ => Amount(costUsd),
    };

    /// <summary>
    /// A turn's price: "–" while it has no price at all (no tokens, no cost and no unpriced call), else
    /// <see cref="Format"/>: a free model's turn still reads US$0.00 once it has tokens.
    /// </summary>
    public static string Turn(long tokens, double costUsd, int unknownCalls) =>
        tokens == 0 && costUsd == 0 && unknownCalls == 0 ? "–" : Format(costUsd, unknownCalls);
}
