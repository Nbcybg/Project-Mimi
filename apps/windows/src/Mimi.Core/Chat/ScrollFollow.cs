namespace Mimi.Core.Chat;

/// <summary>
/// Whether the message list follows what is arriving. Scrolling up stops it, so reading older words is not
/// interrupted by an answer that is still coming; coming back near the bottom starts it again.
/// </summary>
public sealed class ScrollFollow
{
    /// <summary>This close to the end counts as reading the newest (the web's 140px).</summary>
    public const double Near = 140;

    private double lastOffset;
    private double lastScrollable;
    private long newestSeen;
    private double? goingTo;

    public bool Following { get; private set; } = true;
    /// <summary>Answers that came while the person was reading higher up.</summary>
    public int Unseen { get; private set; }

    /// <summary>Another conversation is on screen.</summary>
    public void Reset()
    {
        lastOffset = 0;
        lastScrollable = 0;
        newestSeen = 0;
        goingTo = null;
        Follow();
    }

    /// <summary>The person asked to be at the newest message (the button, or sending).</summary>
    public void Follow()
    {
        Following = true;
        Unseen = 0;
    }

    /// <summary>The view was taken somewhere on purpose (a pin, a quoted message): stay there.</summary>
    public void Leave()
    {
        Following = false;
        goingTo = null;
    }

    /// <summary>
    /// The view is about to move itself to <paramref name="offset"/> (the end of the list): the steps that
    /// follow are the app's own, and must not be read as the person scrolling up.
    /// </summary>
    public void ScrollingTo(double offset) => goingTo = offset;

    /// <summary>The list moved: <paramref name="offset"/> of <paramref name="scrollable"/> pixels.</summary>
    public void Moved(double offset, double scrollable)
    {
        var from = lastOffset;
        var height = lastScrollable;
        lastOffset = offset;
        lastScrollable = scrollable;
        if (goingTo is { } target)
        {
            // The app's own steps while it is on its way there. A step up on a list that did not get
            // shorter is still the person's: the app only ever takes the view down to the end.
            if (offset >= target - 1) goingTo = null;
            else if (!(offset < from - 1 && scrollable >= height - 1)) return;
            else goingTo = null;
        }
        var below = scrollable - offset;
        // Any real step up stops following at once, or the next words of an answer would pull the view back. A
        // list that got shorter moves up by itself and says nothing about what the person wants.
        if (offset < from - 1 && below > 8 && scrollable >= height - 1) Following = false;
        // Coming back takes a step down: the same place reported twice must not undo a small step up.
        else if (below <= 8 || (below <= Near && offset > from + 1)) Follow();
    }

    /// <summary>The ids of the answers in the list now; older pages loaded above do not count.</summary>
    public void Saw(IEnumerable<long> answers)
    {
        var newer = 0;
        var newest = newestSeen;
        foreach (var id in answers)
        {
            if (id > newestSeen) newer++;
            if (id > newest) newest = id;
        }
        if (Following)
        {
            newestSeen = newest;
            Unseen = 0;
        }
        else Unseen = newer;
    }
}
