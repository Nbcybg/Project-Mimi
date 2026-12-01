namespace Mimi.Core.Desktop;

/// <summary>The hello at the top of the chat list, by the hour of this computer's clock.</summary>
public static class Greeting
{
    public static TextKey For(int hour) => hour switch
    {
        >= 5 and < 12 => Loc.Key("chatlist.good_morning"),
        >= 12 and < 17 => Loc.Key("chatlist.good_afternoon"),
        >= 17 and < 22 => Loc.Key("chatlist.good_evening"),
        _ => Loc.Key("chatlist.hello_at_night"),
    };
}
