using System.Text.Json;
using Mimi.Core.Hub;
using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

/// <summary>Hub → Search services: what each service shows, and the frames its form and buttons send.</summary>
public class SearchServicesTests
{
    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();
    private static EntityDef Def => Catalog.SearchServices;

    private static JsonElement Settings(string first) => Parse("""
        {"type":"settings","settings":{"toolKeys":{"serper":true},"search":{"first":"FIRST","services":[
          {"id":"serper","name":"Serper","own":false,"fields":[{"env":"SERPER_API_KEY","kind":"key","set":true}],"engines":["google"],"engine":"google","keyUrl":"https://serper.dev/api-keys","keySet":true,"place":1},
          {"id":"brave","name":"Brave Search","own":false,"fields":[{"env":"BRAVE_API_KEY","kind":"key","set":false}],"keyUrl":"https://brave.com","keySet":false},
          {"id":"own-home","name":"Home","own":true,"url":"http://nas.local/search?q={query}&format=json","keyIn":"header","keyName":"X-Key","titleField":"t","keySet":true,"place":2},
          {"id":"duckduckgo","name":"DuckDuckGo","own":false,"keySet":false,"place":3}]}}}
        """.Replace("FIRST", first));

    private static string[] Buttons(JsonElement service) =>
        Def.Actions!.Where(action => action.ForItem && (action.When?.Invoke(service) ?? true)).Select(action => action.Label).ToArray();

    [Fact]
    public void Each_service_says_where_it_stands_and_offers_what_fits_it()
    {
        var services = Def.Items(Settings("auto")).ToList();
        // Google's own row comes after them: it only leads to Serper.
        Assert.Equal(["Serper"], Buttons(services[4]));
        Assert.Equal("", Catalog.SearchStanding(services[4]).Text);
        Assert.Equal(["Ok", "Warn", "", "", ""], services.Select(service => Catalog.SearchStanding(service).Tone));
        Assert.Contains("2", Catalog.SearchStanding(services[2]).Text);
        Assert.Equal([Loc.T("search.get_key"), Loc.T("search.test"), Loc.T("search.key_remove")], Buttons(services[0]));
        Assert.Equal([Loc.T("search.get_key")], Buttons(services[1]));
        Assert.Equal([Loc.T("search.test"), Loc.T("search.use_first")], Buttons(services[2]));
        Assert.Equal([Loc.T("search.test"), Loc.T("search.use_only")], Buttons(services[3]));
        Assert.Equal([false, false, true, false, false], services.Select(Def.CanDelete!));
        Assert.Equal("http://nas.local/search?q={query}&format=json", Def.Subtitle!(services[2]));
        // The person's choice is the first one, whatever its place was.
        Assert.Equal("Ok", Catalog.SearchStanding(Def.Items(Settings("own-home")).ElementAt(2)).Tone);
        Assert.Contains(Catalog.HubTabs, tab => tab.Key == "search" && tab.Lists.Contains(Def));
    }

    [Fact]
    public void The_form_shows_only_the_fields_that_fit()
    {
        var services = Def.Items(Settings("auto")).ToList();
        string[] Shown(JsonElement service) => Def.Fields!.Where(field => field.ShowWhen!(service.Obj())).Select(field => field.Path).ToArray();
        Assert.Equal(["key"], Shown(services[0]));
        Assert.Empty(Shown(services[3]));
        Assert.Equal(["name", "url", "keyIn", "keyName", "key", "custom", "resultsPath", "titleField", "linkField", "snippetField", "untested"], Shown(services[2]));
        Assert.Equal(["name", "url", "keyIn", "custom", "untested"], Def.Fields!.Where(field => field.ShowWhen!(Def.New!())).Select(field => field.Path));
    }

    [Fact]
    public void Saving_sends_a_key_or_the_whole_own_service()
    {
        var services = Def.Items(Settings("auto")).Select(service => service.Obj()).ToList();
        services[0]["key"] = " new-key ";
        Assert.Equal("""{"type":"settings-save","keys":{"SERPER_API_KEY":"new-key"}}""", Def.Save!(services[0], "serper"));
        services[0]["key"] = "";
        Assert.Equal("""{"type":"settings-get"}""", Def.Save!(services[0], "serper"));

        services[2]["untested"] = true;
        var own = Parse(Def.Save!(services[2], "own-home"));
        Assert.Equal("search-service-save", own.S("type"));
        Assert.Equal("own-home", own.S("service.id"));
        Assert.Equal("t", own.S("service.titleField"));
        Assert.True(own.B("untested"));
        Assert.False(own.TryGetProperty("key", out _)); // nothing typed: the stored one stays

        var fresh = Def.New!();
        fresh["name"] = "Home";
        fresh["url"] = "nas.local";
        fresh["key"] = "typed before choosing no key";
        Assert.Equal("""{"type":"search-service-save","service":{"name":"Home","url":"nas.local","keyIn":"none","resultsPath":"","titleField":"","linkField":"","snippetField":""}}""", Def.Save!(fresh, null));
        Assert.Equal("""{"type":"search-service-remove","id":"own-home"}""", Def.Delete!(Def.Items(Settings("auto")).ElementAt(2)));
    }

    [Fact]
    public void The_buttons_test_and_choose()
    {
        var home = Def.Items(Settings("auto")).ElementAt(2);
        EntityAction Button(string label) => Def.Actions!.Single(action => action.Label == label);
        Assert.Equal("""{"type":"search-service-test","id":"own-home"}""", Button(Loc.T("search.test")).Frame(home, J.O(("query", " "))));
        Assert.Equal("""{"type":"search-service-test","id":"own-home","query":"cat"}""", Button(Loc.T("search.test")).Frame(home, J.O(("query", "cat"))));
        Assert.Equal("""{"type":"settings-save","keys":{"MIMI_SEARCH_BACKEND":"own-home"}}""", Button(Loc.T("search.use_first")).Frame(home, []));
        Assert.Equal("""{"type":"settings-save","keys":{"MIMI_SEARCH_BACKEND":""}}""", Button(Loc.T("search.use_auto")).Frame(default, []));
    }

    [Fact]
    public void A_refused_save_says_why_in_words_before_the_services_own_message()
    {
        var text = Catalog.ErrorText(Parse("""{"type":"error","requestType":"search-service-save","reason":"refused","message":"Home error 403"}"""));
        Assert.StartsWith(Loc.T("search.why_refused"), text);
        Assert.EndsWith("Home error 403", text);
        Assert.Equal("plain", Catalog.ErrorText(Parse("""{"type":"error","requestType":"settings-save","message":"plain"}""")));
    }

    [Fact]
    public void A_service_with_a_login_and_an_engine_sends_only_what_changed()
    {
        var settings = Parse("""
            {"type":"settings","settings":{"search":{"first":"auto","services":[
              {"id":"dataforseo","name":"DataForSEO","own":false,"keySet":false,"keyUrl":"https://app.dataforseo.com/api-access","engines":["google","bing"],"engine":"google","engineEnv":"DATAFORSEO_ENGINE",
               "fields":[{"env":"DATAFORSEO_LOGIN","kind":"login","set":true},{"env":"DATAFORSEO_PASSWORD","kind":"password","set":false}]}]}}}
            """);
        var services = Def.Items(settings).ToList();
        Assert.Equal(["dataforseo", "google", "bing"], services.Select(service => service.S("id")));
        Assert.Equal((Loc.T("search.partly"), "Warn"), Catalog.SearchStanding(services[0]));
        Assert.Equal(["login", "password", "engine"], Def.Fields!.Where(field => field.ShowWhen!(services[0].Obj())).Select(field => field.Path));
        // Bing's form is a sentence and buttons, not the row's own data.
        Assert.Equal(["lead"], Def.Fields!.Where(field => field.ShowWhen!(services[2].Obj())).Select(field => field.Path));
        Assert.Equal(Loc.T("search.engine_lead"), services[2].S("lead"));
        Assert.Equal(["", "google-g", "bing"], services.Select(service => Def.Logo!(service)));

        // Bing's row opens the service's form with Bing chosen; saving sends that and what was typed.
        var (id, preset) = Def.Actions!.Single(action => action.Label == "DataForSEO").OpenRow!(services[2]);
        Assert.Equal("dataforseo", id);
        var item = services[0].Obj();
        item["engine"] = preset["engine"]!.DeepClone();
        item["password"] = "pw";
        Assert.Equal("""{"type":"settings-save","keys":{"DATAFORSEO_PASSWORD":"pw","DATAFORSEO_ENGINE":"bing"}}""", Def.Save!(item, id));
        Assert.Equal("""{"type":"settings-get"}""", Def.Save!(services[0].Obj(), id));
        Assert.Equal("""{"type":"settings-save","keys":{"DATAFORSEO_LOGIN":"","DATAFORSEO_PASSWORD":""}}""", Def.Actions!.Single(action => action.Label == Loc.T("search.key_remove")).Frame(services[0], []));
    }

    [Fact]
    public void An_older_core_still_gets_its_two_keys()
    {
        var services = Def.Items(Parse("""{"type":"settings","settings":{"toolKeys":{"serper":true,"brave":false}}}""")).ToList();
        Assert.Equal(["serper", "brave"], services.Select(service => service.S("id")));
        Assert.Equal([true, false], services.Select(service => service.B("keySet")));
    }
}
