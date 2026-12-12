using Mimi.Core;
namespace Mimi.App.Views;

/// <summary>
/// งานแรกของเส้นทาง "เปิดแอปแล้วได้งานภายใน 3 นาที" (รอบ 1, งาน 0): สี่งานที่เจ้าของกิจการเล็ก/ฟรีแลนซ์เริ่มได้ทันที
/// ตัวช่วยตั้งค่า (SetupWizard ขั้น "งานแรก") กับหน้าแชตว่าง (ChatListView) ใช้นิยามชุดเดียวกัน — ห้ามคัดลอกข้อความไปไว้อีกที่
/// </summary>
internal sealed record FirstJob(string Key, string Title, string Description, string PresetId, string DraftText)
{
    /// <summary>ใครทำงานนี้ให้: ข้อความหลัง "ต้องใช้: " บนการ์ด (ไม่ใช้คำว่า agent/preset ต่อผู้ใช้)</summary>
    public string Needs => PresetId == "pc-helper" ? Loc.T("jobs.computer_helper") : Loc.T("jobs.secretary");
}

internal static class FirstJobs
{
    public static IReadOnlyList<FirstJob> All =>
    [
        new("reply", Loc.T("jobs.reply_to_a_customer"), Loc.T("jobs.draft_a_reply_to_a_customers"), "secretary",
            Loc.T("jobs.help_me_draft_a_polite_concise")),
        new("email", Loc.T("jobs.summarize_email_and_appointments"), Loc.T("jobs.reads_your_email_and_calendar_then"), "secretary",
            Loc.T("jobs.summarize_todays_important_emails_and")),
        new("files", Loc.T("jobs.sort_files_and_receipts"), Loc.T("jobs.sorts_files_into_folders_by_month"), "pc-helper",
            Loc.T("jobs.help_me_sort_the_files_in")),
        new("content", Loc.T("jobs.draft_content"), Loc.T("jobs.writes_posts_or_captions_from_your"), "secretary",
            Loc.T("jobs.help_me_draft_3_short_concise")),
    ];

    /// <summary>งานจาก key ของการ์ด หรือ null</summary>
    public static FirstJob? Of(string key) => All.FirstOrDefault(job => job.Key == key);

    /// <summary>key แบบ PascalCase สำหรับ automation id ("reply" → "Reply")</summary>
    public static string Pascal(string key) => key.Length == 0 ? "" : char.ToUpperInvariant(key[0]) + key[1..];
}
