using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

/// <summary>
/// The in-app guide (Desktop/HelpCatalog.cs): every topic has words in both languages, its related
/// topics and page key exist, and following a related link never lands nowhere. The catalog guard
/// (CatalogTests) already checks the keys, placeholders and unused keys; this checks the guide's shape.
/// </summary>
public sealed class HelpCatalogTests
{
    /// <summary>The page keys a topic may open (App.ShowHelpPage routes them; "hub:models" is the Hub at a tab).</summary>
    private static readonly string[] KnownPages = ["chats", "agents", "hub", "workflows", "settings", "workspace", "setup", "inbox", "overseer", "search"];

    [Fact]
    public void Every_topic_has_words_a_tip_and_only_known_links()
    {
        foreach (var language in new[] { "th", "en" })
        {
            Loc.Set(language);
            var topics = HelpCatalog.Topics;
            Assert.NotEmpty(topics);
            Assert.Equal(topics.Count, topics.Select(topic => topic.Id).Distinct().Count());
            foreach (var topic in topics)
            {
                Assert.False(string.IsNullOrWhiteSpace(topic.Title), $"{language}: {topic.Id} has no title");
                Assert.False(string.IsNullOrWhiteSpace(topic.Body), $"{language}: {topic.Id} has no body");
                Assert.False(string.IsNullOrWhiteSpace(topic.Tip), $"{language}: {topic.Id} has no tip");
                Assert.All(topic.Related, id => Assert.NotNull(HelpCatalog.ById(id)));
                if (topic.GoTo is { Length: > 0 } goTo)
                    Assert.Contains(goTo.Split(':')[0], KnownPages);
            }
        }
        Loc.Set(Loc.DefaultLanguage);
    }

    [Theory]
    [InlineData("ผู้ช่วย", true)]
    [InlineData("หัวข้อที่ไม่มีอยู่จริงzzzz", false)]
    [InlineData("", true)]
    public void Search_finds_topics_by_title_body_or_tip(string query, bool any)
    {
        Loc.Set("th");
        var found = HelpCatalog.Search(query);
        if (any) Assert.NotEmpty(found);
        else Assert.Empty(found);
        Assert.NotNull(HelpCatalog.ById("workflows"));
        Assert.Null(HelpCatalog.ById("no-such-topic"));
        Loc.Set("en");
        Assert.NotEmpty(HelpCatalog.Search("workflow"));
        Loc.Set(Loc.DefaultLanguage);
    }
}
