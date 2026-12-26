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

    private static string Places(string data) =>
        $$$"""{"type":"places","fallback":"- ร้าน A","data":{{{data}}}}""";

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
        Assert.True(Cards.Knows(Cards.PlacesType));
        Assert.True(Cards.Knows(Cards.ComparisonProducts));
    }

    [Fact]
    public void A_places_card_is_read_into_places_and_a_map()
    {
        var data = Cards.Places(Card(Places("""
            {"query":"กาแฟ","items":[
              {"n":1,"name":"ร้าน A","address":"ถนน 1","lat":13.75,"lon":100.5,"category":"คาเฟ่","hours":"8-18","phone":"02","rating":4.5,"reviews":10,"distance":250},
              {"n":2,"name":"ร้าน B","lat":-13.5,"lon":-100.25}],
             "map":{"width":512,"height":384,"tileSize":256,
               "tiles":[{"image":"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa","x":0,"y":0},{"image":"https://tracker.example/t.png","x":256,"y":0}],
               "pins":[{"n":1,"x":100,"y":120}],"attribution":"© OpenStreetMap contributors"}}
            """)))!;
        Assert.Equal("กาแฟ", data.Query);
        Assert.Equal(2, data.Items.Count);
        Assert.Equal((1L, "ร้าน A", 13.75, 100.5), (data.Items[0].N, data.Items[0].Name, data.Items[0].Lat, data.Items[0].Lon));
        Assert.Equal(250, data.Items[0].Distance!.Value);
        Assert.Equal("★ 4.5 (10)", data.Items[0].Stars);
        Assert.Equal(("คาเฟ่", "8-18", "02"), (data.Items[0].Category, data.Items[0].Hours, data.Items[0].Phone));
        Assert.Null(data.Items[1].Address);
        Assert.Null(data.Items[1].Distance);
        var map = data.Map!;
        Assert.Equal((512d, 384d, 256d), (map.Width, map.Height, map.TileSize));
        // A tile that is a link, not a stored file, is not drawn.
        Assert.Equal(Picture, Assert.Single(map.Tiles).Image);
        Assert.Equal("© OpenStreetMap contributors", map.Attribution);
        var pin = Assert.Single(map.Pins);
        Assert.Equal((1L, 100d, 120d), (pin.N, pin.X, pin.Y));
    }

    [Fact]
    public void A_places_card_without_a_map_keeps_its_list()
    {
        var data = Cards.Places(Card(Places("""{"query":"x","items":[{"n":1,"name":"A","lat":0,"lon":0}],"map":null}""")))!;
        Assert.Null(data.Map);
        Assert.Single(data.Items);
    }

    [Theory]
    [InlineData("""{"query":"x","items":"not a list"}""")]
    [InlineData("""{"query":"x"}""")]
    [InlineData("""{"items":[]}""")]
    [InlineData("""{"query":"x","items":[{"name":"no number","lat":1,"lon":2}]}""")]
    [InlineData("""{"query":"x","items":[{"n":0,"name":"A","lat":1,"lon":2}]}""")]
    [InlineData("""{"query":"x","items":[{"n":1,"lat":1,"lon":2}]}""")]
    [InlineData("""{"query":"x","items":[{"n":1,"name":"A","lat":"1","lon":2}]}""")]
    [InlineData("""{"query":"x","items":[{"n":1,"name":"A","lat":91,"lon":2}]}""")]
    [InlineData("""{"query":"x","items":[{"n":1,"name":"A","lat":-91,"lon":2}]}""")]
    [InlineData("""{"query":"x","items":[{"n":1,"name":"A","lat":1,"lon":181}]}""")]
    [InlineData("""{"query":"x","items":[{"n":1,"name":"A","lat":1,"lon":-181}]}""")]
    [InlineData("""{"query":"x","items":[{"n":1,"name":"A","lat":1,"lon":2}],"map":{"width":0,"height":10,"tileSize":10,"tiles":[],"pins":[],"attribution":"x"}}""")]
    [InlineData("""{"query":"x","items":[{"n":1,"name":"A","lat":1,"lon":2}],"map":{"width":5000,"height":10,"tileSize":10,"tiles":[],"pins":[],"attribution":"x"}}""")]
    [InlineData("""{"query":"x","items":[{"n":1,"name":"A","lat":1,"lon":2}],"map":{"width":10,"height":10,"tileSize":0,"tiles":[],"pins":[],"attribution":"x"}}""")]
    [InlineData("""{"query":"x","items":[{"n":1,"name":"A","lat":1,"lon":2}],"map":{"width":10,"height":10,"tileSize":10,"tiles":"no","pins":[],"attribution":"x"}}""")]
    [InlineData("""{"query":"x","items":[{"n":1,"name":"A","lat":1,"lon":2}],"map":{"width":10,"height":10,"tileSize":10,"tiles":[],"pins":[{"n":1,"x":"a","y":0}],"attribution":"x"}}""")]
    [InlineData("""{"query":"x","items":[{"n":1,"name":"A","lat":1,"lon":2}],"map":{"width":10,"height":10,"tileSize":10,"tiles":[],"pins":[]}}""")]
    public void Places_of_the_wrong_shape_are_refused(string data) =>
        Assert.Null(Cards.Places(Card(Places(data))));

    [Fact]
    public void More_than_twenty_places_or_twenty_four_tiles_are_refused()
    {
        var twenty = string.Join(",", Enumerable.Range(1, 20).Select(n => $$"""{"n":{{n}},"name":"P{{n}}","lat":0,"lon":0}"""));
        var twentyOne = string.Join(",", Enumerable.Range(1, 21).Select(n => $$"""{"n":{{n}},"name":"P{{n}}","lat":0,"lon":0}"""));
        Assert.NotNull(Cards.Places(Card(Places($$"""{"query":"x","items":[{{twenty}}]}"""))));
        Assert.Null(Cards.Places(Card(Places($$"""{"query":"x","items":[{{twentyOne}}]}"""))));
        var tiles = string.Join(",", Enumerable.Range(0, 25).Select(n => $$"""{"image":"{{Picture}}","x":{{n}},"y":0}"""));
        Assert.Null(Cards.Places(Card(Places($$$"""
            {"query":"x","items":[],"map":{"width":100,"height":100,"tileSize":50,"tiles":[{{{tiles}}}],"pins":[],"attribution":"x"}}
            """))));
    }

    [Fact]
    public void The_new_comparison_fields_are_read_and_unsafe_links_dropped()
    {
        var data = Cards.Comparison(Card("""
            {"type":"comparison_products","fallback":"x","data":{"items":[
              {"name":"A","url":"https://shop.example/a","shop":"Shop A","imageSource":"en.wikipedia.org","budget":"over","overBy":"฿50"},
              {"name":"B","url":"javascript:alert(1)","rating":null,"reviews":12,"budget":"maybe"},
              {"name":"C","url":"ftp://shop.example/c","budget":"within"}],
             "rows":[],"checkedAt":"2026-01-02T03:04:05Z"}}
            """))!;
        Assert.Equal("https://shop.example/a", data.Items[0].Url);
        Assert.Equal("Shop A", data.Items[0].Shop);
        Assert.Equal("en.wikipedia.org", data.Items[0].ImageSource);
        Assert.Equal(("over", "฿50"), (data.Items[0].Budget, data.Items[0].OverBy));
        // A javascript: or ftp: address would open something other than a web page.
        Assert.Null(data.Items[1].Url);
        Assert.Null(data.Items[1].Stars);
        Assert.Null(data.Items[1].Budget);
        Assert.Null(data.Items[2].Url);
        Assert.Equal(("within", null), (data.Items[2].Budget, data.Items[2].OverBy));
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), data.CheckedAt);
    }

    [Fact]
    public void A_missing_or_bad_checked_time_is_absent()
    {
        Assert.Null(Cards.Comparison(Card(Comparison(TwoItems, "[]")))!.CheckedAt);
        Assert.Null(Cards.Comparison(Card("""
            {"type":"comparison_products","fallback":"x","data":{"items":[{"name":"A"},{"name":"B"}],"rows":[],"checkedAt":"yesterday"}}
            """))!.CheckedAt);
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
