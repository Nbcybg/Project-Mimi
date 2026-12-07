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

    public bool Following { get; private set; } = true;
    /// <summary>Answers that came while the person was reading higher up.</summary>
    public int Unseen { get; private set; }

    /// <summary>Another conversation is on screen.</summary>
    public void Reset()
    {
        lastOffset = 0;
        lastScrollable = 0;
        newestSeen = 0;
        Follow();
    }

    /// <summary>The person asked to be at the newest message (the button, or sending).</summary>
    public void Follow()
    {
        Following = true;
        Unseen = 0;
    }

    /// <summary>The view was taken somewhere on purpose (a pin, a quoted message): stay there.</summary>
    public void Leave() => Following = false;

    /// <summary>The list moved: <paramref name="offset"/> of <paramref name="scrollable"/> pixels.</summary>
    public void Moved(double offset, double scrollable)
    {
        var below = scrollable - offset;
        // Any real step up stops following at once, or the next words of an answer would pull the view back. A
        // list that got shorter moves up by itself and says nothing about what the person wants.
        if (offset < lastOffset - 1 && below > 8 && scrollable >= lastScrollable - 1) Following = false;
        // Coming back takes a step down: the same place reported twice must not undo a small step up.
        else if (below <= 8 || (below <= Near && offset > lastOffset + 1)) Follow();
        lastOffset = offset;
        lastScrollable = scrollable;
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
