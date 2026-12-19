namespace Mimi.Core.Chat;

/// <summary>What a speech model's voice field does with a saved voice its list does not offer.</summary>
public static class SpeechVoices
{
    /// <summary>
    /// Whether to clear a saved voice that the model's list does not offer: only when the person changed
    /// the model in this form. On the first load the voice is kept (shown as its own entry and selected):
    /// a hand-typed id, or one past the end of the engine's list, is still the one they chose.
    /// </summary>
    public static bool Clear(string saved, IEnumerable<string> offered, bool modelChanged) =>
        modelChanged && saved.Length > 0 && !offered.Contains(saved);
}
