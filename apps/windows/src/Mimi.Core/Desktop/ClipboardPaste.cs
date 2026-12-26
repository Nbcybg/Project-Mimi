namespace Mimi.Core.Desktop;

/// <summary>What a paste of the clipboard should do in the chat's message box.</summary>
public enum PasteKind
{
    /// <summary>Leave it to the text box (plain text, or nothing at all).</summary>
    Text,

    /// <summary>A picture (a screenshot, a copied image) goes in as an attachment.</summary>
    Picture,

    /// <summary>Files go in as attachments.</summary>
    Files,
}

/// <summary>
/// The decision a paste makes. The clipboard can hold several things at once - a picture copied from a
/// browser or Word comes with HTML (or the picture's file name) beside it - so a picture wins over text
/// that is only its own wrapping, while words the person wrote stay text.
/// </summary>
public static class ClipboardPaste
{
    private static readonly string[] PictureEndings = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".tif", ".tiff", ".ico", ".heic"];

    public static PasteKind Choose(bool hasFiles, bool hasPicture, bool hasText, string? text)
    {
        if (hasFiles) return PasteKind.Files;
        if (!hasPicture) return PasteKind.Text;
        if (!hasText || LooksLikePictureText(text)) return PasteKind.Picture;
        return PasteKind.Text;
    }

    /// <summary>
    /// Whether the text beside a picture is only the picture's own wrapping: HTML (a copy from a browser or
    /// Word), an image's address, or an image file's name. Real words - several of them, or several lines -
    /// are text the person means to paste.
    /// </summary>
    public static bool LooksLikePictureText(string? text)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0) return true;
        if (trimmed.StartsWith('<') || trimmed.Contains("<img", StringComparison.OrdinalIgnoreCase)) return true;
        var lower = trimmed.ToLowerInvariant();
        if (lower.StartsWith("http://") || lower.StartsWith("https://")) return lower.Contains("image") || HasPictureEnding(lower);
        // Words with lines of their own are not a picture's name.
        if (trimmed.Contains('\n') || trimmed.Contains('\r')) return false;
        return HasPictureEnding(trimmed.Trim('"', '\'', ' '));
    }

    private static bool HasPictureEnding(string text) => PictureEndings.Any(ending => text.EndsWith(ending, StringComparison.OrdinalIgnoreCase));
}
