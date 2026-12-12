using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

public class DownloadedFilesTests
{
    [Theory]
    [InlineData("photo.PNG")]
    [InlineData("เสียง.wav")]
    [InlineData("report.pdf")]
    [InlineData("notes.md")]
    [InlineData("sheet.xlsx")]
    public void A_file_that_is_read_or_played_opens(string name) => Assert.True(DownloadedFiles.CanOpen(DownloadedFiles.SafeName(name)));

    [Theory]
    [InlineData("setup.exe")]
    [InlineData("run.bat")]
    [InlineData("run.CMD")]
    [InlineData("script.ps1")]
    [InlineData("page.hta")]
    [InlineData("code.js")]
    [InlineData("shortcut.lnk")]
    [InlineData("link.url")]
    [InlineData("page.html")]
    [InlineData("picture.svg")]
    [InlineData("macro.docm")]
    [InlineData("holiday.png.exe")]
    [InlineData("setup.exe.")]
    [InlineData("setup.exe . ")]
    [InlineData("no-extension")]
    public void A_file_that_could_run_something_is_only_saved(string name) => Assert.False(DownloadedFiles.CanOpen(DownloadedFiles.SafeName(name)));

    [Theory]
    [InlineData(@"..\..\evil.exe", "....evil.exe")]
    [InlineData("a:b?.txt", "ab.txt")]
    [InlineData("..", "file")]
    [InlineData("", "file")]
    public void The_name_on_disk_stays_one_plain_name(string given, string expected) => Assert.Equal(expected, DownloadedFiles.SafeName(given));

    [Fact]
    public void A_saved_file_carries_the_mark_of_the_web()
    {
        var file = Path.Combine(Path.GetTempPath(), $"mimi-motw-{Guid.NewGuid():n}.txt");
        File.WriteAllText(file, "x");
        try
        {
            Assert.True(DownloadedFiles.MarkFromInternet(file));
            Assert.Contains("ZoneId=3", File.ReadAllText($"{file}:Zone.Identifier"));
            Assert.Equal("x", File.ReadAllText(file));
        }
        finally
        {
            File.Delete(file);
        }
    }
}
