namespace Mimi.Core.Desktop;

/// <summary>
/// The PC agent's questions, one box at a time (remote.cjs consentQueue). The box is a system message box that is
/// found only by its title, so with two open the one taken down for a question nobody answered could be the
/// other one — answering "no" to a question the person was still reading. With one at a time, only the question
/// that is on screen can be dismissed.
/// </summary>
/// <param name="ask">Shows the box and returns the answer; it blocks, and may let <see cref="Add"/> in again while it does.</param>
/// <param name="dismiss">Takes down the box on screen; called from any thread.</param>
/// <param name="answer">Sends the person's answer to the agent.</param>
public sealed class ConsentQueue(Func<ConsentRequest, ConsentAnswer> ask, Action dismiss, Action<string, ConsentAnswer> answer)
{
    private readonly object gate = new();
    private readonly Queue<ConsentRequest> waiting = new();
    private readonly HashSet<string> cancelled = [];
    private string? shown;
    private bool asking;

    /// <summary>A new question (on the thread that shows the boxes).</summary>
    public void Add(ConsentRequest request)
    {
        lock (gate)
        {
            waiting.Enqueue(request);
            if (asking) return; // the loop that is asking gets to it
            asking = true;
        }
        while (true)
        {
            ConsentRequest next;
            lock (gate)
            {
                if (!waiting.TryDequeue(out next!))
                {
                    asking = false;
                    return;
                }
                if (cancelled.Remove(next.Id)) continue; // the agent gave up while it waited its turn
                shown = next.Id;
            }
            ConsentAnswer said;
            try
            {
                said = ask(next);
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.WriteLine($"consent: {error.Message}");
                said = false;
            }
            bool gone;
            lock (gate)
            {
                shown = null;
                gone = cancelled.Remove(next.Id);
            }
            if (!gone) answer(next.Id, said);
        }
    }

    /// <summary>The agent no longer waits for this one (already counted as "no"); from any thread.</summary>
    public void Cancel(string id)
    {
        lock (gate)
        {
            cancelled.Add(id);
            if (shown == id) dismiss();
        }
    }
}
