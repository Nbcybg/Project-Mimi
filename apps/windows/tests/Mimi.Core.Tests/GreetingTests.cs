using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

public class GreetingTests
{
    [Theory]
    [InlineData(0, "night")]
    [InlineData(4, "night")]
    [InlineData(5, "morning")]
    [InlineData(11, "morning")]
    [InlineData(12, "afternoon")]
    [InlineData(16, "afternoon")]
    [InlineData(17, "evening")]
    [InlineData(21, "evening")]
    [InlineData(22, "night")]
    [InlineData(23, "night")]
    public void Each_hour_has_its_hello(int hour, string part)
    {
        for (var day = 0; day < 3; day++) Assert.StartsWith($"chatlist.greet_{part}_", Greeting.For(hour, day).Title.Name);
    }

    [Fact]
    public void A_hello_has_its_own_line_and_a_face()
    {
        foreach (var hello in Greeting.All)
        {
            Assert.Equal(hello.Title.Name + "_line", hello.Line.Name);
            Assert.NotEmpty(hello.Mood);
        }
    }

    [Fact]
    public void The_words_stay_the_same_all_day_and_change_with_the_day()
    {
        Assert.Equal(Greeting.For(23, 100), Greeting.For(23, 100));
        Assert.Equal(3, Enumerable.Range(0, 3).Select(day => Greeting.For(23, day).Title.Name).Distinct().Count());
        Assert.Equal(Greeting.For(23, 0), Greeting.For(23, 3));
    }

    [Fact]
    public void A_late_night_hello_can_still_be_the_one_the_owner_liked()
    {
        Assert.Contains(Enumerable.Range(0, 3).Select(day => Greeting.For(23, day)), hello => Loc.T(hello.Title) is "ดึกแล้วนะ" or "Up late?");
    }
}

public class MimiHeadsTests
{
    [Fact]
    public void No_pictures_means_no_head_so_the_orb_stays()
    {
        Assert.Null(MimiHeads.Pick([], "happy", 3));
        Assert.Empty(MimiHeads.In(Path.Combine(Path.GetTempPath(), "mimi-no-such-heads-folder")));
    }

    [Fact]
    public void A_mood_takes_its_own_picture_and_otherwise_any_picture()
    {
        string[] files = ["a/happy.png", "a/happy-2.png", "a/sleepy.webp"];
        Assert.Equal("a/sleepy.webp", MimiHeads.Pick(files, "sleepy", 5));
        Assert.Equal("a/happy.png", MimiHeads.Pick(files, "happy", 0));
        Assert.Equal("a/happy-2.png", MimiHeads.Pick(files, "happy", 1));
        Assert.Contains(MimiHeads.Pick(files, "worried", 7), files);
    }

    [Fact]
    public void Only_picture_files_in_the_folder_count()
    {
        var folder = Path.Combine(Path.GetTempPath(), "mimi-heads-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "README.txt"), "x");
            File.WriteAllText(Path.Combine(folder, "Happy.PNG"), "x");
            File.WriteAllText(Path.Combine(folder, "sleepy.webp"), "x");
            Assert.Equal(["Happy.PNG", "sleepy.webp"], MimiHeads.In(folder).Select(Path.GetFileName));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
