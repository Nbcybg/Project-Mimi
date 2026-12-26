using System.Text.RegularExpressions;

namespace Mimi.Core.Chat;

/// <summary>
/// What a tool wants to do, in a person's words, for the permission card: "ขอเขียนหรือแก้ไฟล์" instead of
/// "write_file (write)". The first pattern that fits is used; a tool nobody listed is named. (The web app holds the
/// same list: packages/ui/feature-words.js.)
/// </summary>
public static class PermissionWords
{
    private static readonly (Regex Tool, TextKey Words)[] Kinds =
    [
        (new(@"(^|_)(gmail|outlook|smtp)_(send|reply)$", RegexOptions.CultureInvariant), Loc.Key("permission.mail")),
        (new(@"(^|_)calendar_", RegexOptions.CultureInvariant), Loc.Key("permission.calendar")),
        (new(@"^(open|finish)_side_session$", RegexOptions.CultureInvariant), Loc.Key("permission.side")),
        (new(@"^(write|delete)_memory$|^memo_|^profile_", RegexOptions.CultureInvariant), Loc.Key("permission.memory")),
        (new(@"^(delete|move|trash|rename)_(file|path|dir)", RegexOptions.CultureInvariant), Loc.Key("permission.delete")),
        (new(@"^(write|edit|multi_edit|create|apply)_(file|patch|dir)|^plan_write$", RegexOptions.CultureInvariant), Loc.Key("permission.write")),
        (new(@"(^|_)run_shell$|^task_(run|kill)$", RegexOptions.CultureInvariant), Loc.Key("permission.shell")),
        (new(@"^git_", RegexOptions.CultureInvariant), Loc.Key("permission.git")),
        (new(@"^browser_|_browser$", RegexOptions.CultureInvariant), Loc.Key("permission.browser")),
        (new(@"^(web_|ask_web)", RegexOptions.CultureInvariant), Loc.Key("permission.web")),
        (new(@"^generate_|^text_to_speech$", RegexOptions.CultureInvariant), Loc.Key("permission.media")),
        (new(@"^(send|share|export)_", RegexOptions.CultureInvariant), Loc.Key("permission.send_file")),
        (new(@"_trigger$", RegexOptions.CultureInvariant), Loc.Key("permission.schedule")),
        (new(@"^workflow_", RegexOptions.CultureInvariant), Loc.Key("permission.workflow")),
        (new(@"^(agent|skill|tool|node|preset|config|secret|extension)_", RegexOptions.CultureInvariant), Loc.Key("permission.setup")),
    ];

    public static string Asks(string tool)
    {
        foreach (var (pattern, words) in Kinds)
        {
            if (pattern.IsMatch(tool)) return Loc.T(words);
        }
        return Loc.T("chat.wants_to_use", ("tool", tool));
    }
}
