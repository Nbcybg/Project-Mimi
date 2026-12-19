using Mimi.Core.Chat;

namespace Mimi.Core.Tests;

/// <summary>The saved voice of a speech model field: kept when the form opens, cleared only when the model changed there.</summary>
public class SpeechVoicesTests
{
    [Fact]
    public void A_saved_voice_missing_from_the_list_is_kept_on_the_first_load() =>
        Assert.False(SpeechVoices.Clear("hand/typed", ["a", "b"], modelChanged: false));

    [Fact]
    public void A_saved_voice_missing_after_the_model_changed_is_cleared() =>
        Assert.True(SpeechVoices.Clear("old/voice", ["a", "b"], modelChanged: true));

    [Fact]
    public void A_saved_voice_the_model_still_lists_is_kept() =>
        Assert.False(SpeechVoices.Clear("b", ["a", "b"], modelChanged: true));

    [Fact]
    public void There_is_nothing_to_clear_without_a_saved_voice() =>
        Assert.False(SpeechVoices.Clear("", ["a"], modelChanged: true));
}
