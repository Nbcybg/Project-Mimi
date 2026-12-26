using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

/// <summary>What a paste does with what the clipboard holds: files, a picture, or text the box keeps.</summary>
public class ClipboardPasteTests
{
    [Fact]
    public void Files_go_in_as_files_even_with_text() =>
        Assert.Equal(PasteKind.Files, ClipboardPaste.Choose(hasFiles: true, hasPicture: true, hasText: true, text: "photo.png"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<img src=\"https://example.com/a.png\">")]
    [InlineData("<meta charset=\"utf-8\"><p>hi</p>")]
    [InlineData("https://example.com/cat.jpg")]
    [InlineData("https://images.example.com/view?image=3")]
    [InlineData("photo.PNG")]
    [InlineData("\"holiday.jpeg\"")]
    public void The_wrapping_of_a_picture_is_not_text(string? beside) =>
        Assert.Equal(PasteKind.Picture, ClipboardPaste.Choose(hasFiles: false, hasPicture: true, hasText: beside is not null, text: beside));

    [Theory]
    [InlineData("hello")]
    [InlineData("hello world")]
    [InlineData("line one\nline two")]
    [InlineData("https://example.com/page")]
    [InlineData("notes.txt")]
    public void Real_text_stays_text(string words) =>
        Assert.Equal(PasteKind.Text, ClipboardPaste.Choose(hasFiles: false, hasPicture: true, hasText: true, text: words));

    [Fact]
    public void Text_without_a_picture_is_left_to_the_box() =>
        Assert.Equal(PasteKind.Text, ClipboardPaste.Choose(hasFiles: false, hasPicture: false, hasText: true, text: "hello"));
}
