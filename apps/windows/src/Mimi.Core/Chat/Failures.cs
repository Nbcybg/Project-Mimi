using System.Text.RegularExpressions;

namespace Mimi.Core.Chat;

/// <summary>
/// What a person reads when a turn fails: a sentence in the language of the app that says what to do, then the code
/// and the provider's own words on a line of their own (somebody helping them needs those). The core's codes are in
/// packages/core/src/errors.ts.
/// </summary>
public static partial class Failures
{
    private const int DetailLength = 300;

    private static readonly Dictionary<string, TextKey> Sentences = new(StringComparer.Ordinal)
    {
        ["AUTH"] = Loc.Key("failure.auth"),
        ["RATE"] = Loc.Key("failure.rate"),
        ["CONTEXT"] = Loc.Key("failure.context"),
        ["MODEL"] = Loc.Key("failure.model"),
        ["TIMEOUT"] = Loc.Key("failure.timeout"),
        ["NETWORK"] = Loc.Key("failure.network"),
        ["BUDGET"] = Loc.Key("failure.budget"),
        ["CONFIG"] = Loc.Key("failure.config"),
        ["PROVIDER"] = Loc.Key("failure.provider"),
        ["PROTOCOL"] = Loc.Key("failure.protocol"),
    };

    public static string Said(string? code, string? message)
    {
        code = code is { Length: > 0 } ? code : "E-INTERNAL";
        var detail = message?.Trim() ?? "";
        if (detail == "trace_budget") return Loc.T("chat.used_up_this_turns_budget");
        var family = code.Split('-') is { Length: > 1 } parts ? parts[1] : "";
        var sentence = detail.Contains("is not inside the folders", StringComparison.Ordinal) ? Loc.T("failure.folder")
            : Loc.T(Sentences.TryGetValue(family, out var key) ? key : Loc.Key("failure.other"));
        if (detail.Length > DetailLength) detail = detail[..DetailLength] + "…";
        return detail.Length > 0 ? $"{sentence}\n{code} · {detail}" : $"{sentence}\n{code}";
    }

    /// <summary>A failure the core kept in the conversation ("ผิดพลาด [E-…]: …"), said as above; null for any other message.</summary>
    public static string? Stored(string text) =>
        StoredFailure().Match(text) is { Success: true } match ? Said(match.Groups[1].Value, match.Groups[2].Value) : null;

    // The word the core writes, whatever the language of the app.
    [GeneratedRegex(@"\A\u0E1C\u0E34\u0E14\u0E1E\u0E25\u0E32\u0E14 \[(E-[A-Z0-9-]+)\]: (.*)\z", RegexOptions.Singleline)]
    private static partial Regex StoredFailure();
}
