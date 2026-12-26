using Mimi.Core.Protocol;
using Mimi.Core.ViewModels;

namespace Mimi.Core.Chat;

/// <summary>
/// The "do it in the Workspace" offer under an answer: a code block worth a real file (a whole page, a long
/// JSON document, or any long block that is not a printout), and the words of the request that asked for it.
/// </summary>
public static class WorkspaceOffer
{
    /// <summary>The answer holds a code block worth a file.</summary>
    public static bool Worth(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var block in MessageFormat.Blocks(text))
        {
            if (block is Block.Code code && Worth(code)) return true;
        }
        return false;
    }

    private static bool Worth(Block.Code code)
    {
        var lines = LineCount(code.Text);
        var language = code.Language.Trim().ToLowerInvariant();
        var start = code.Text.TrimStart();
        // A whole page, however it is labelled.
        if (lines >= 5 && (start.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) || start.StartsWith("<html", StringComparison.OrdinalIgnoreCase))) return true;
        // JSON: said so by the fence, or plainly starting like it (a named language that is not json is no guess).
        if (lines >= 15 && (language == "json" || (language.Length == 0 && (start.StartsWith('{') || start.StartsWith('['))))) return true;
        // Anything long enough to be a file, but not a printout of one.
        return lines >= 30 && !IsPrintout(language);
    }

    /// <summary>A log, a console dump or plain text: long, but not a file to make.</summary>
    private static bool IsPrintout(string language) => language is "text" or "txt" or "log" or "output" or "console";

    /// <summary>Lines in the block, a trailing newline making no extra line.</summary>
    private static int LineCount(string text)
    {
        if (text.Length == 0) return 0;
        var body = text.EndsWith('\n') ? text[..^1] : text;
        var count = 1;
        foreach (var c in body)
        {
            if (c == '\n') count++;
        }
        return count;
    }

    /// <summary>
    /// The request an answer answers: the nearest earlier user message with words in it. Empty when there is
    /// none, or the answer is not in the list.
    /// </summary>
    public static string RequestFor(IReadOnlyList<ChatItem> items, long answerId)
    {
        var at = -1;
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is MessageItem { IsUser: false } answer && answer.Id == answerId)
            {
                at = i;
                break;
            }
        }
        if (at < 0) return "";
        for (var i = at - 1; i >= 0; i--)
        {
            if (items[i] is MessageItem { IsUser: true } request && !string.IsNullOrWhiteSpace(request.Text)) return request.Text;
        }
        return "";
    }
}
