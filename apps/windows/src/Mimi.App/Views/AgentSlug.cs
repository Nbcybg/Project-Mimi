using System.Text;

namespace Mimi.App.Views;

/// <summary>
/// ชื่อภายใน (slug) ของ agent จากชื่อที่แสดง (งาน 4): ชื่อที่แสดงรับได้ทุกภาษา ช่องว่าง และอีโมจิ
/// ส่วนชื่อภายในเป็น a-z 0-9 และ - ตามรูปแบบไฟล์ของ core (เริ่มด้วยตัวอักษร) — ห้ามแก้ regex ฝั่งเซิร์ฟเวอร์
/// จึงแปลงให้ที่นี่: อักษร a-z 0-9 ที่มีอยู่ถูกเก็บไว้ ช่องว่างกลายเป็น - ที่เหลือถูกตัดทิ้ง ว่างเหลือเกินไปใช้ชื่อของแบบตั้งต้นแทน
/// </summary>
internal static class AgentSlug
{
    /// <summary>slug จากชื่อที่แสดง หรือ <paramref name="fallback"/> เมื่อไม่เหลือ a-z 0-9 เลย (ชื่อไทยล้วน)</summary>
    public static string Slug(string shown, string fallback)
    {
        var builder = new StringBuilder();
        // Lower case first: only a-z is kept below, so "John Cafe" used to come out as "ohn-afe".
        foreach (var part in shown.Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var kept = new string(part.Where(ch => ch is >= 'a' and <= 'z' or >= '0' and <= '9').ToArray());
            if (kept.Length == 0) continue;
            if (builder.Length > 0) builder.Append('-');
            builder.Append(kept);
        }
        var slug = builder.ToString();
        if (slug.Length == 0) return fallback;
        // ชื่อของ core ขึ้นต้นด้วยตัวอักษร (^[a-z][a-z0-9_-]*$): ขึ้นต้นด้วยเลขได้คำนำหน้า "a-" ให้
        if (slug[0] is not (>= 'a' and <= 'z')) slug = $"a-{slug}";
        return slug.Length > 60 ? slug[..60].TrimEnd('-') : slug;
    }

    /// <summary>slug ที่ไม่ชนกับชื่อที่มีอยู่: ซ้ำได้เติม -2, -3 (งาน 4: ชื่อซ้ำไม่ทำให้ error ถึงผู้ใช้)</summary>
    public static string Unique(string slug, IEnumerable<string> taken)
    {
        var used = new HashSet<string>(taken, StringComparer.Ordinal);
        if (slug.Length > 0 && !used.Contains(slug)) return slug;
        var baseName = slug.Length > 0 ? slug : "agent";
        for (var n = 2; ; n++)
        {
            var next = $"{baseName}-{n}";
            if (!used.Contains(next)) return next;
        }
    }
}
