using System.Text.Json;
using Mimi.Core.Chat;
using Mimi.Core.Protocol;
using Mimi.Core.ViewModels;

namespace Mimi.Core.Tests;

/// <summary>Cards (packages/shared/src/cards.ts): frames as the core sends them, and what the app makes of them.</summary>
public class CardTests
{
    private const string Picture = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";

    private static string Comparison(string items, string rows) =>
        $$$"""{"type":"comparison_products","fallback":"| | A | B |","data":{"items":{{{items}}},"rows":{{{rows}}}}}""";

    private static CardView Card(string json) => MimiJson.Decode<CardView>(JsonDocument.Parse(json).RootElement)!;

    private const string TwoItems = $$"""[{"name":"Kit A","image":"{{Picture}}","price":"฿1,520","rating":5,"reviews":1500},{"name":"Kit B","price":"฿990"}]""";

    [Fact]
    public void A_comparison_card_is_read_into_columns_and_rows()
    {
        var data = Cards.Comparison(Card(Comparison(TwoItems, """[{"label":"สเกล","values":["1/72 และ 1/48","1/72 เท่านั้น"]}]""")))!;
        Assert.Equal(["Kit A", "Kit B"], data.Items.Select(item => item.Name));
        Assert.Equal((Picture, "฿1,520", "★ 5.0 (1,500)"), (data.Items[0].Image, data.Items[0].Price, data.Items[0].Stars));
        Assert.Equal((null, "฿990", null), (data.Items[1].Image, data.Items[1].Price, data.Items[1].Stars));
        Assert.Equal("สเกล", data.Rows[0].Label);
        Assert.Equal(["1/72 และ 1/48", "1/72 เท่านั้น"], data.Rows[0].Values);
    }

    [Fact]
    public void A_picture_is_only_ever_the_id_of_a_stored_file_never_a_link()
    {
        var data = Cards.Comparison(Card(Comparison("""[{"name":"A","image":"https://tracker.example/p.png"},{"name":"B","image":"../../secret"}]""", "[]")))!;
        Assert.All(data.Items, item => Assert.Null(item.Image));
    }

    [Fact]
    public void A_short_row_is_padded_and_a_long_one_cut_so_no_column_is_missing()
    {
        var data = Cards.Comparison(Card(Comparison(TwoItems, """[{"label":"x","values":["1"]},{"label":"y","values":["1","","3"]}]""")))!;
        Assert.Equal(["1", "-"], data.Rows[0].Values);
        Assert.Equal(["1", "-"], data.Rows[1].Values);
    }

    [Theory]
    [InlineData("""[{"name":"only one"}]""")]
    [InlineData("""[{"name":"1"},{"name":"2"},{"name":"3"},{"name":"4"},{"name":"5"}]""")]
    [InlineData("""[{"name":"A"},{"price":"no name"}]""")]
    [InlineData("""[{"name":"A"},7]""")]
    [InlineData("""{"name":"not a list"}""")]
    public void Data_of_the_wrong_shape_is_refused_so_the_fallback_is_drawn(string items) =>
        Assert.Null(Cards.Comparison(Card(Comparison(items, "[]"))));

    [Fact]
    public void Damaged_rows_and_unknown_types_answer_nothing()
    {
        Assert.Null(Cards.Comparison(Card(Comparison(TwoItems, """[{"label":"x","values":[1,2]}]"""))));
        Assert.Null(Cards.Comparison(Card(Comparison(TwoItems, """{"label":"x"}"""))));
        Assert.Null(Cards.Comparison(Card("""{"type":"places","fallback":"- ร้าน A","data":{"items":[]}}""")));
        Assert.Null(Cards.Comparison(Card("""{"type":"comparison_products","fallback":"x"}""")));
        Assert.False(Cards.Knows("places"));
        Assert.True(Cards.Knows(Cards.ComparisonProducts));
    }

    [Fact]
    public void The_card_event_joins_the_streaming_bubble_and_the_history_brings_it_back()
    {
        var card = Comparison(TwoItems, """[{"label":"สเกล","values":["a","b"]}]""");
        var live = new ChatTimeline(1).Reduce(FrameParser.Parse(
            """{"type":"chat-event","chatId":1,"sessionId":0,"agent":"mimi","event":{"type":"card","card":""" + card + "}}"));
        Assert.Equal(Cards.ComparisonProducts, Assert.IsType<LiveSegment.Card>(Assert.Single(live.Live!.Segments)).View.Type);

        // An event with no type is not a card this app could draw.
        Assert.IsType<AgentEvent.Other>(ChatEvent("""{"type":"card","card":{"fallback":"x"}}"""));

        var history = new ChatTimeline(1).Reduce(FrameParser.Parse(
            """{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[{"id":5,"role":"assistant","agent":"mimi","text":"","tools":[{"name":"show_comparison","summary":"x"}],"attachments":[],"cards":[""" + card + """]}],"hasMore":false}"""));
        var message = Assert.Single(history.MessageList);
        Assert.Equal(Cards.ComparisonProducts, Assert.Single(message.CardList).Type);
        Assert.NotNull(Cards.Comparison(message.CardList[0]));
        // An older core sends no cards at all.
        var old = new ChatTimeline(1).Reduce(FrameParser.Parse(
            """{"type":"chat-history","chat":{"id":1,"kind":"direct"},"session":{"id":1,"chatId":1},"sessions":[],"messages":[{"id":6,"role":"assistant","text":"hi"}],"hasMore":false}"""));
        Assert.Empty(old.MessageList[0].CardList);
    }

    [Fact]
    public void A_live_turn_snapshot_keeps_its_cards_ahead_of_the_text()
    {
        var card = Card(Comparison(TwoItems, "[]"));
        var bubble = ChatTimeline.ToBubble(new LiveTurnView(1, "mimi", Text: "สรุปค่ะ", Cards: [card]));
        Assert.Collection(bubble.Segments, segment => Assert.Same(card, Assert.IsType<LiveSegment.Card>(segment).View), segment => Assert.IsType<LiveSegment.Text>(segment));
    }

    [Fact]
    public void A_message_with_only_a_card_counts_as_something_to_read()
    {
        var item = new MessageItem("m:1", 1, false, "มิมิ", "", null, [], "", "", null, Cards: [Card(Comparison(TwoItems, "[]"))]);
        Assert.True(item.HasCards);
        Assert.True(ChatViewModel.CountsAsNewest(item));
        Assert.False(ChatViewModel.CountsAsNewest(item with { Cards = null }));
    }

    private static AgentEvent ChatEvent(string json) => FrameParser.ParseEvent(JsonDocument.Parse(json).RootElement);
}
