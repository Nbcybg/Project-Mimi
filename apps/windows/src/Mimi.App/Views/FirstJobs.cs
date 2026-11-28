namespace Mimi.App.Views;

/// <summary>
/// งานแรกของเส้นทาง "เปิดแอปแล้วได้งานภายใน 3 นาที" (รอบ 1, งาน 0): สี่งานที่เจ้าของกิจการเล็ก/ฟรีแลนซ์เริ่มได้ทันที
/// ตัวช่วยตั้งค่า (SetupWizard ขั้น "งานแรก") กับหน้าแชตว่าง (ChatListView) ใช้นิยามชุดเดียวกัน — ห้ามคัดลอกข้อความไปไว้อีกที่
/// </summary>
internal sealed record FirstJob(string Key, string Title, string Description, string PresetId, string DraftText)
{
    /// <summary>ใครทำงานนี้ให้: ข้อความหลัง "ต้องใช้: " บนการ์ด (ไม่ใช้คำว่า agent/preset ต่อผู้ใช้)</summary>
    public string Needs => PresetId == "pc-helper" ? "ผู้ช่วยจัดการเครื่อง" : "ผู้ช่วยเลขา";
}

internal static class FirstJobs
{
    public static readonly IReadOnlyList<FirstJob> All =
    [
        new("reply", "ตอบลูกค้า", "ร่างคำตอบจากข้อความที่ลูกค้าส่งมา ให้คุณตรวจก่อนส่ง", "secretary",
            "ช่วยร่างคำตอบลูกค้าจากข้อความต่อไปนี้ให้สุภาพและกระชับ ฉันจะวางข้อความลูกค้าต่อไปนี้: "),
        new("email", "สรุปอีเมลและนัดหมาย", "อ่านอีเมลกับปฏิทิน แล้วบอกว่าวันนี้ต้องทำอะไร", "secretary",
            "สรุปอีเมลและนัดหมายที่สำคัญของวันนี้ให้หน่อย ว่าฉันต้องทำอะไรก่อน"),
        new("files", "จัดไฟล์และใบเสร็จ", "แยกไฟล์เข้าโฟลเดอร์ตามเดือนและประเภท โดยไม่ลบไฟล์", "pc-helper",
            "ช่วยจัดไฟล์ในโฟลเดอร์ที่ฉันอนุญาตเข้าโฟลเดอร์ตามเดือนและประเภท โดยไม่ลบไฟล์ใด ๆ — บอกฉันก่อนว่าจะย้ายอะไรไปไหน"),
        new("content", "ร่างคอนเทนต์", "เขียนโพสต์หรือแคปชันจากข้อมูลร้านของคุณ", "secretary",
            "ช่วยร่างโพสต์โปรโมตร้านฉัน 3 แบบ สั้น กระชับ ใช้งานได้จริง"),
    ];

    /// <summary>งานจาก key ของการ์ด หรือ null</summary>
    public static FirstJob? Of(string key) => All.FirstOrDefault(job => job.Key == key);

    /// <summary>key แบบ PascalCase สำหรับ automation id ("reply" → "Reply")</summary>
    public static string Pascal(string key) => key.Length == 0 ? "" : char.ToUpperInvariant(key[0]) + key[1..];
}
