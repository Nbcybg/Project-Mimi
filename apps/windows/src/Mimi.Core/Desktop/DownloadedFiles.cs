namespace Mimi.Core.Desktop;

/// <summary>
/// A file of a chat is somebody else's content: an agent made it, maybe after reading a page that told it what to
/// make. Opening it with Windows must never run it, so only types that are read or played open in one click; every
/// other type is saved where the person chooses and is theirs to open. All of them carry the "from the internet"
/// mark, so SmartScreen and Office's Protected View treat them as such.
/// </summary>
public static class DownloadedFiles
{
    // An allow list: a type nobody listed (.exe, .bat, .js, .hta, .lnk, .html, a macro document…) is not opened.
    private static readonly HashSet<string> Opens = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".heic",
        ".mp3", ".wav", ".m4a", ".ogg", ".opus", ".flac", ".aac",
        ".mp4", ".mov", ".webm", ".mkv", ".avi",
        ".pdf", ".txt", ".md", ".log", ".csv", ".tsv", ".json",
        ".docx", ".xlsx", ".pptx",
    };

    /// <summary>Whether Windows may open it at once. Ask with the name the file has on disk (<see cref="SafeName"/>).</summary>
    public static bool CanOpen(string fileName) => Opens.Contains(Path.GetExtension(fileName));

    /// <summary>
    /// The name to write on disk: no characters Windows refuses, and no trailing dots or spaces — Windows drops
    /// those itself, so "setup.exe." would become "setup.exe" after its type was looked at.
    /// </summary>
    public static string SafeName(string name)
    {
        var safe = string.Concat(name.Split(Path.GetInvalidFileNameChars())).TrimEnd('.', ' ');
        return safe.Length > 0 ? safe : "file";
    }

    /// <summary>Writes the Mark of the Web (zone 3, internet). False on a drive that cannot hold it (FAT, some shares).</summary>
    public static bool MarkFromInternet(string path)
    {
        try
        {
            File.WriteAllText($"{path}:Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
