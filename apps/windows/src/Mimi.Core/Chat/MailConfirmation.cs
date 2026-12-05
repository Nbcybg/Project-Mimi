using System.Text.Json;

namespace Mimi.Core.Chat;

/// <summary>
/// The mail send confirmation (owner decision 2026-12-01): the user sees the real recipient,
/// subject, body and attachments of the draft before pressing send. The same names as the
/// shared permission gate's always-ask list; a custom tool with another name is not guessed.
/// </summary>
public static class MailConfirmation
{
    private static readonly HashSet<string> Tools = new(StringComparer.OrdinalIgnoreCase)
    {
        "gmail_send", "gmail_reply", "outlook_send", "outlook_reply", "smtp_send", "smtp_reply",
        "send_email", "send_mail", "sendgrid_send_email",
    };

    public static bool IsEmail(string tool) =>
        Tools.Contains(tool) ||
        tool.EndsWith("_send_email", StringComparison.OrdinalIgnoreCase) ||
        tool.EndsWith("_send_mail", StringComparison.OrdinalIgnoreCase);

    /// <summary>One field of the tool input, whether it is text, a list, or a list of address objects.</summary>
    public static string Text(JsonElement input, params string[] names)
    {
        foreach (var name in names)
        {
            if (!input.TryGetProperty(name, out var value)) continue;
            var text = TextOf(value);
            if (text.Length > 0) return text;
        }
        return "";
    }

    private static string TextOf(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String) return value.GetString() ?? "";
        if (value.ValueKind == JsonValueKind.Number) return value.GetRawText();
        if (value.ValueKind != JsonValueKind.Array) return "";
        return string.Join(", ", value.EnumerateArray().Select(entry =>
            entry.ValueKind == JsonValueKind.Object
                ? Text(entry, "email", "address", "name", "value")
                : TextOf(entry)).Where(part => part.Length > 0));
    }

    /// <summary>Names of the files attached to the draft (paths and inline data are not shown).</summary>
    public static string Attachments(JsonElement input)
    {
        if (!input.TryGetProperty("attachments", out var files) || files.ValueKind != JsonValueKind.Array) return "";
        return string.Join(", ", files.EnumerateArray().Select(file =>
            file.ValueKind == JsonValueKind.Object
                ? Text(file, "name", "filename", "fileName", "path")
                : TextOf(file)).Where(part => part.Length > 0));
    }
}
