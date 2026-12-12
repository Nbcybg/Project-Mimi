using System.Text;
using Mimi.Core.Protocol;

namespace Mimi.Core.Desktop;

/// <summary>A Code session's conversation as Markdown, for sharing: who said what, in order. Tool calls and empty turns are left out.</summary>
public static class CodeTranscript
{
    public static string ToMarkdown(string title, string folder, IEnumerable<ChatMessageView> messages)
    {
        var text = new StringBuilder();
        text.Append("# ").AppendLine(title.Trim().Length > 0 ? title.Trim() : Loc.T("workspace.session_untitled"));
        if (folder.Length > 0) text.Append('`').Append(folder).AppendLine("`");
        foreach (var message in messages)
        {
            if (message.Role is not ("user" or "assistant") || message.Text.Trim().Length == 0) continue;
            var who = Loc.T(message.Role == "user" ? "workspace.transcript_user" : "workspace.transcript_agent");
            text.AppendLine().Append("**").Append(who).AppendLine("**").AppendLine().AppendLine(message.Text.Trim());
        }
        return text.ToString();
    }
}
