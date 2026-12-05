namespace Mimi.Core.Desktop;

/// <summary>
/// What the top of the chat list says: a big hello, a small line under it, and which of Mimi's faces goes beside it
/// (<see cref="MimiHeads"/> finds the picture; the face names are the file names in Assets/MimiHeads).
/// </summary>
public readonly record struct Hello(TextKey Title, TextKey Line, string Mood);

/// <summary>The hello at the top of the chat list: by the hour of this computer's clock, in Mimi's own voice.</summary>
public static class Greeting
{
    private static readonly Hello[] Morning =
    [
        new(Loc.Key("chatlist.greet_morning_1"), Loc.Key("chatlist.greet_morning_1_line"), "happy"),
        new(Loc.Key("chatlist.greet_morning_2"), Loc.Key("chatlist.greet_morning_2_line"), "happy"),
        new(Loc.Key("chatlist.greet_morning_3"), Loc.Key("chatlist.greet_morning_3_line"), "surprised"),
    ];

    private static readonly Hello[] Afternoon =
    [
        new(Loc.Key("chatlist.greet_afternoon_1"), Loc.Key("chatlist.greet_afternoon_1_line"), "smile"),
        new(Loc.Key("chatlist.greet_afternoon_2"), Loc.Key("chatlist.greet_afternoon_2_line"), "sleepy"),
        new(Loc.Key("chatlist.greet_afternoon_3"), Loc.Key("chatlist.greet_afternoon_3_line"), "smile"),
    ];

    private static readonly Hello[] Evening =
    [
        new(Loc.Key("chatlist.greet_evening_1"), Loc.Key("chatlist.greet_evening_1_line"), "gentle"),
        new(Loc.Key("chatlist.greet_evening_2"), Loc.Key("chatlist.greet_evening_2_line"), "gentle"),
        new(Loc.Key("chatlist.greet_evening_3"), Loc.Key("chatlist.greet_evening_3_line"), "surprised"),
    ];

    private static readonly Hello[] Night =
    [
        new(Loc.Key("chatlist.greet_night_1"), Loc.Key("chatlist.greet_night_1_line"), "sleepy"),
        new(Loc.Key("chatlist.greet_night_2"), Loc.Key("chatlist.greet_night_2_line"), "worried"),
        new(Loc.Key("chatlist.greet_night_3"), Loc.Key("chatlist.greet_night_3_line"), "sleepy"),
    ];

    /// <summary>
    /// The hello of this hour. <paramref name="day"/> (any number that changes daily, such as the day of the year)
    /// picks one of the few ways Mimi says it, so the words stay put all day and are new tomorrow.
    /// </summary>
    public static Hello For(int hour, int day)
    {
        var words = hour switch
        {
            >= 5 and < 12 => Morning,
            >= 12 and < 17 => Afternoon,
            >= 17 and < 22 => Evening,
            _ => Night,
        };
        return words[Math.Abs(day % words.Length)];
    }

    /// <summary>Every hello there is, for the tests that hold each one to its words in both languages.</summary>
    internal static IEnumerable<Hello> All => Morning.Concat(Afternoon).Concat(Evening).Concat(Night);
}
