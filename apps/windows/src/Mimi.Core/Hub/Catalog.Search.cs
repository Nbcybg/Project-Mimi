using System.Text.Json;
using System.Text.Json.Nodes;
using Mimi.Core.Protocol;

namespace Mimi.Core.Hub;

/// <summary>
/// Hub → Search services, as the web's page (feature-search.js): which web search the assistants use, its key,
/// a real test search, and services the person adds (a SearXNG at home, any address that answers with JSON).
/// </summary>
public static partial class Catalog
{
    private const string NoKeyService = "duckduckgo";

    private static readonly PerLanguage<EntityDef> wordsSearchServices = new(() => new(
        "search", Loc.T("search.title"), Loc.T("search.lead"),
        F("settings-get"), "settings",
        SearchItems,
        service => service.S("id"),
        service => service.S("name"),
        SearchAbout,
        New: () => J.O(("own", JsonValue.Create(true)), ("name", N("")), ("url", N("")), ("keyIn", N("none")), ("keyName", N("")), ("key", N(""))),
        Save: SearchSave,
        Delete: service => F("search-service-remove", ("id", N(service.S("id")))),
        CanDelete: service => service.B("own"),
        Fields:
        [
            new("name", Loc.T("common.name"), Placeholder: Loc.T("search.name_example"), ShowWhen: IsOwn),
            new("url", Loc.T("search.address"), Hint: Loc.T("search.address_hint", ("query", "{query}")), Placeholder: "http://localhost:8080", ShowWhen: IsOwn),
            new("keyIn", Loc.T("search.key_how"), FieldKind.Choice, NoEmpty: true, ShowWhen: IsOwn, Options:
            [
                ("none", Loc.T("search.key_none")),
                ("bearer", Loc.T("search.key_bearer")),
                ("header", Loc.T("search.key_header")),
                ("query", Loc.T("search.key_query")),
            ]),
            new("keyName", Loc.T("search.key_name"), Placeholder: "X-API-Key / api_key", ShowWhen: service => IsOwn(service) && service.Str("keyIn") is "header" or "query"),
            new("key", "API key", FieldKind.Secret, Loc.T("search.key_hint"), Placeholder: "", ShowWhen: service => IsOwn(service) ? service.Str("keyIn") is not ("" or "none") : Asks(service, "key")),
            new("login", "API login", Hint: Loc.T("search.login_hint"), ShowWhen: service => Asks(service, "login")),
            new("password", "API password", FieldKind.Secret, Loc.T("search.key_hint"), Placeholder: "", ShowWhen: service => Asks(service, "password")),
            new("zone", Loc.T("search.zone"), Hint: Loc.T("search.zone_hint"), ShowWhen: service => Asks(service, "zone")),
            new("engine", Loc.T("search.engine"), FieldKind.Choice, NoEmpty: true, ShowWhen: service => service.Str("engineEnv").Length > 0, Options: [("google", "Google"), ("bing", "Bing")]),
            new("lead", Loc.T("search.engine"), FieldKind.ReadOnly, ShowWhen: service => service["through"] is not null),
            new("custom", Loc.T("search.where"), FieldKind.Bool, Loc.T("search.where_hint"), ShowWhen: IsOwn),
            new("resultsPath", Loc.T("search.results_path"), Placeholder: "results", ShowWhen: SaysWhere),
            new("titleField", Loc.T("search.title_field"), Placeholder: "title", ShowWhen: SaysWhere),
            new("linkField", Loc.T("search.link_field"), Placeholder: "url", ShowWhen: SaysWhere),
            new("snippetField", Loc.T("search.snippet_field"), Placeholder: "content", ShowWhen: SaysWhere),
            new("untested", Loc.T("search.save_anyway"), FieldKind.Bool, Loc.T("search.save_anyway_hint"), ShowWhen: IsOwn),
        ],
        Requests: ["search-service-save", "search-service-remove", "settings-save"],
        Actions:
        [
            new(Loc.T("search.get_key"), (_, _) => null, View: "web", When: service => service.S("keyUrl").Length > 0),
            new(Loc.T("search.test"), (service, input) => input.Str("query").Trim() is { Length: > 0 } query
                    ? F("search-service-test", ("id", N(service.S("id"))), ("query", N(query)))
                    : F("search-service-test", ("id", N(service.S("id")))),
                Ask: [new("query", Loc.T("search.test_query"), Hint: Loc.T("search.test_hint"))], Reply: "search-service-tested", When: Usable),
            new(Loc.T("search.use_first"), (service, _) => UseSearch(service.S("id")), When: service => Usable(service) && !service.B("first") && service.S("id") != NoKeyService),
            new(Loc.T("search.use_only"), (service, _) => UseSearch(service.S("id")), When: service => !service.B("first") && service.S("id") == NoKeyService),
            new(Loc.T("search.key_remove"), (service, _) => F("settings-save", ("keys", J.O([.. service.A("fields").Select(field => (field.S("env"), N("")))]))),
                Confirm: Loc.T("search.key_remove_ask"), When: service => service.A("fields").Any(field => field.B("set"))),
            .. new[] { ("serper", "Serper"), ("serpapi", "SerpApi"), ("searchapi", "SearchApi"), ("brightdata", "Bright Data"), ("dataforseo", "DataForSEO") }.Select(through =>
                new EntityAction(through.Item2, (_, _) => null, When: engine => engine.Strings("through").Contains(through.Item1),
                    OpenRow: engine => (through.Item1, J.O(("engine", N(engine.S("id"))))))),
            new(Loc.T("search.use_auto"), (_, _) => UseSearch(""), ForItem: false),
        ],
        Logo: service => service.B("own") ? "" : service.S("id") == "google" ? "google-g" : ProviderLogos.ForId(service.S("id"))));
    public static EntityDef SearchServices => wordsSearchServices.Value;

    private static bool IsOwn(JsonObject service) => service["own"] is JsonValue own && own.TryGetValue<bool>(out var yes) && yes;
    /// <summary>A built-in service needs this (`key`, `login`, `password`, `zone`).</summary>
    private static bool Asks(JsonObject service, string kind) => service["fields"] is JsonArray fields && fields.Any(field => (string?)field?["kind"] == kind);
    private static bool SaysWhere(JsonObject service) => IsOwn(service) && service["custom"] is JsonValue custom && custom.TryGetValue<bool>(out var yes) && yes;
    private static string UseSearch(string id) => F("settings-save", ("keys", J.O(("MIMI_SEARCH_BACKEND", N(id)))));

    /// <summary>It can be searched with as it is: a key where one is needed.</summary>
    private static bool Usable(JsonElement service) =>
        service.B("keySet") || service.S("id") == NoKeyService || (service.B("own") && service.S("keyIn") == "none");

    /// <summary>The services, each knowing whether it is the first one asked. A core from before this page only knows its two keys.</summary>
    private static IEnumerable<JsonElement> SearchItems(JsonElement reply)
    {
        var first = reply.S("settings.search.first");
        foreach (var service in reply.A("settings.search.services"))
        {
            var item = service.Obj();
            item["first"] = service.S("id") == first || (first is "" or "auto" && service.S("place") == "1");
            item["engineBefore"] = service.S("engine");
            item["custom"] = new[] { "resultsPath", "titleField", "linkField", "snippetField" }.Any(field => service.S(field).Length > 0);
            yield return JsonSerializer.SerializeToElement(item);
        }
        // Google and Bing sell no search to new customers: their rows lead to the services that hand their results on.
        foreach (var (id, name) in new[] { ("google", "Google"), ("bing", "Bing") })
        {
            var through = reply.A("settings.search.services").Where(service => service.Strings("engines").Contains(id)).Select(service => N(service.S("id"))).ToArray();
            if (through.Length > 0) yield return JsonSerializer.SerializeToElement(J.O(("id", N(id)), ("name", N(name)), ("lead", N(Loc.T("search.engine_lead"))), ("through", new JsonArray(through))));
        }
        if (reply.At("settings.search").ValueKind == JsonValueKind.Object || reply.At("settings.toolKeys") is not { ValueKind: JsonValueKind.Object } keys) yield break;
        foreach (var (id, name, env) in new[] { ("serper", "Serper", "SERPER_API_KEY"), ("brave", "Brave Search", "BRAVE_API_KEY") })
        {
            yield return JsonSerializer.SerializeToElement(J.O(("id", N(id)), ("name", N(name)), ("keySet", JsonValue.Create(keys.B(id))),
                ("fields", new JsonArray(J.O(("env", N(env)), ("kind", N("key")), ("set", JsonValue.Create(keys.B(id))))))));
        }
    }

    private static string SearchAbout(JsonElement service) => service.S("id") switch
    {
        _ when service.B("own") => service.S("url"),
        "serper" => Loc.T("search.about_serper"),
        "brave" => Loc.T("search.about_brave"),
        "exa" => Loc.T("search.about_exa"),
        "tavily" => Loc.T("search.about_tavily"),
        "serpapi" or "searchapi" => Loc.T("search.about_reseller"),
        "brightdata" => Loc.T("search.about_brightdata"),
        "dataforseo" => Loc.T("search.about_dataforseo"),
        "google" or "bing" => Loc.T("search.about_engine"),
        NoKeyService => Loc.T("search.about_duckduckgo"),
        _ => "",
    };

    /// <summary>Where a service stands: first, in reserve (its turn), or without a key. The tone is a pill's.</summary>
    public static (string Text, string Tone) SearchStanding(JsonElement service) =>
        service.A("through").Any() ? ("", "")
        : service.B("first") ? (Loc.T("search.first"), "Ok")
        : !Usable(service) ? (service.A("fields").Any(field => field.B("set")) ? Loc.T("search.partly") : Loc.T("search.no_key"), "Warn")
        : service.S("place") is { Length: > 0 } place ? (Loc.T("search.backup", ("place", place)), "")
        : (Loc.T("search.unused"), "");

    /// <summary>A built-in service sends what was typed ("-" removes a value) and a changed engine; an own one goes up whole and is tried before it is stored.</summary>
    private static string SearchSave(JsonObject service, string? before)
    {
        var key = service.Str("key").Trim();
        if (!IsOwn(service))
        {
            var keys = new JsonObject();
            foreach (var field in (service["fields"] as JsonArray)?.OfType<JsonObject>() ?? [])
            {
                if (service.Str(field.Str("kind")).Trim() is { Length: > 0 } typed) keys[field.Str("env")] = typed == "-" ? "" : typed;
            }
            if (service.Str("engineEnv") is { Length: > 0 } env && service.Str("engine") != service.Str("engineBefore")) keys[env] = service.Str("engine");
            // Nothing typed: ask for the settings again, which closes the form with nothing changed.
            return keys.Count == 0 ? F("settings-get") : F("settings-save", ("keys", keys));
        }
        var sent = Pick(service, "name", "url", "keyIn", "keyName");
        if (before is not null) sent["id"] = before;
        foreach (var field in new[] { "resultsPath", "titleField", "linkField", "snippetField" }) sent[field] = SaysWhere(service) ? service.Str(field) : "";
        var frame = new List<(string, JsonNode?)> { ("service", sent) };
        if (key.Length > 0 && service.Str("keyIn") != "none") frame.Add(("key", N(key)));
        if (service["untested"] is JsonValue untested && untested.TryGetValue<bool>(out var yes) && yes) frame.Add(("untested", JsonValue.Create(true)));
        return F("search-service-save", [.. frame]);
    }

    /// <summary>Why a search did not work, in words that say what to do. What the service itself said comes with it.</summary>
    public static string SearchWhy(string reason) => reason switch
    {
        "key" => Loc.T("search.why_key"),
        "quota" => Loc.T("search.why_quota"),
        "refused" => Loc.T("search.why_refused"),
        "blocked" => Loc.T("search.why_blocked"),
        "timeout" => Loc.T("search.why_timeout"),
        "network" => Loc.T("search.why_network"),
        "redirect" => Loc.T("search.why_redirect"),
        "shape" => Loc.T("search.why_shape"),
        "empty" => Loc.T("search.why_empty"),
        _ => Loc.T("search.why_service"),
    };

    /// <summary>What an error frame says to a person: a search service's reason in words first, else the core's message.</summary>
    public static string ErrorText(JsonElement error)
    {
        var message = error.S("message", Loc.T("common.failed"));
        return error.S("requestType") == "search-service-save" && error.S("reason") is { Length: > 0 } reason ? $"{SearchWhy(reason)}\n{message}" : message;
    }
}
