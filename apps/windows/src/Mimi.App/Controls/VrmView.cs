using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Mimi.Core.Desktop;
using Mimi.Core.Net;
using Mimi.Core;

namespace Mimi.App.Controls;

/// <summary>
/// The 3D character (VRM) on the chat stage: three.js + three-vrm in a WebView2 (Assets/web/vrm.html), since
/// WinUI has no glTF/VRM renderer. The model is fetched with the token by the app and handed to the page from
/// a local folder, so the page never sees the token or talks to the server. The agent's Mixamo motions (.fbx)
/// come the same way: the idle motion plays while the character stands, others when asked (<see cref="Play"/>).
/// </summary>
internal sealed partial class VrmView : Grid
{
    private const string AppHost = "app.mimi";
    private const string ModelHost = "model.mimi";
    private readonly WebView2 web = new() { FlowDirection = FlowDirection.LeftToRight, DefaultBackgroundColor = Microsoft.UI.Colors.Transparent, IsHitTestVisible = false };
    private readonly Func<MimiApi> api;
    private readonly string folder;
    private Task? starting;
    private bool pageReady;
    private bool antialiasApplied;
    private bool windowShowing = true;
    private bool hidden;
    private bool pausedPosted;
    private string wanted = "";
    private string? mood;
    private JsonObject? view;
    private JsonObject? motions;
    private string motionsKey = "";

    public VrmView(Func<MimiApi> api, string folder)
    {
        this.api = api;
        this.folder = folder;
        Children.Add(web);
    }

    /// <summary>"loading", "ready" or "failed" for the model asked for last.</summary>
    public string State { get; private set; } = "none";

    /// <summary>The model is on screen, or could not be shown (the stage shows the 2D picture then).</summary>
    public event Action? StateChanged;

    private Task Start() => starting ??= StartCore();

    private async Task StartCore()
    {
        Directory.CreateDirectory(folder);
        await web.EnsureCoreWebView2Async();
        var core = web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        WebContextMenu.TextOnly(core);
        core.Settings.IsStatusBarEnabled = false;
        core.SetVirtualHostNameToFolderMapping(AppHost, Path.Combine(AppContext.BaseDirectory, "Assets", "web"), CoreWebView2HostResourceAccessKind.Allow);
        core.SetVirtualHostNameToFolderMapping(ModelHost, folder, CoreWebView2HostResourceAccessKind.Allow);
        core.WebMessageReceived += (_, args) =>
        {
            var message = JsonNode.Parse(args.WebMessageAsJson) as JsonObject;
            switch (message?["type"]?.GetValue<string>())
            {
                case "page":
                    pageReady = true;
                    Replay();
                    break;
                case "ready":
                    State = "ready";
                    StateChanged?.Invoke();
                    break;
                case "failed":
                    State = "failed";
                    StateChanged?.Invoke();
                    break;
                case "motions":
                    MotionsLoaded?.Invoke(
                        (message["loaded"] as JsonArray)?.Select(entry => entry?.GetValue<string>() ?? "").ToList() ?? [],
                        (message["failed"] as JsonArray)?.OfType<JsonObject>().Select(entry => (entry["name"]?.GetValue<string>() ?? "", entry["message"]?.GetValue<string>() ?? "")).ToList() ?? []);
                    break;
                case "playing":
                    Playing?.Invoke(message["name"]?.GetValue<string>());
                    break;
            }
        };
        LoadPage();
    }

    /// <summary>Points the page at the graphics page's current 3D choices (WP4): frame rate and drawing resolution live in the query (MSAA is a renderer-creation choice, so it rides along).</summary>
    private void LoadPage()
    {
        var graphics = GraphicsSettings.Current;
        antialiasApplied = graphics.Antialias;
        var query = $"fps={graphics.Fps3D}&scale={graphics.RenderScale.ToString(CultureInfo.InvariantCulture)}&aa={(graphics.Antialias ? 1 : 0)}";
        pageReady = false;
        web.Source = new Uri($"https://{AppHost}/vrm.html?{query}");
    }

    /// <summary>Re-reads the graphics page (WP4): frame rate and resolution apply live; anti-aliasing needs a fresh renderer, so the page reloads (the model replays).</summary>
    public void SetGraphics()
    {
        var graphics = GraphicsSettings.Current;
        if (starting is null) return;
        if (graphics.Antialias != antialiasApplied)
        {
            LoadPage();
            return;
        }
        Post(new JsonObject { ["type"] = "graphics", ["fps"] = graphics.Fps3D, ["scale"] = graphics.RenderScale });
    }

    /// <summary>Stops the drawing while the window cannot be seen (covered/minimised/another page), when the graphics page says so (WP4); the WebView2 then also drops to its low memory target.</summary>
    public void SetWindowShowing(bool showing)
    {
        windowShowing = showing;
        ApplyPausedState(false);
    }

    private bool WantPaused() => hidden || (!windowShowing && GraphicsSettings.Current.PauseWhenHidden);

    private void ApplyPausedState(bool force)
    {
        var want = WantPaused();
        if (!force && want == pausedPosted) return;
        pausedPosted = want;
        Post(new JsonObject { ["type"] = want ? "pause" : "resume" });
        try
        {
            if (web.CoreWebView2 is { } core)
            {
                core.MemoryUsageTargetLevel = want ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // the page is going away
        }
    }

    /// <summary>Closes the WebView2 and forgets the page (the character preview's dialog does this on close, WP4); a later <see cref="Show"/> starts it again.</summary>
    public void Release()
    {
        try { web.Close(); }
        catch (System.Runtime.InteropServices.COMException) { }
        starting = null;
        pageReady = false;
        pausedPosted = false;
        State = "none";
        StateChanged?.Invoke();
    }

    private void Post(JsonObject message)
    {
        if (pageReady) web.CoreWebView2?.PostWebMessageAsJson(message.ToJsonString());
    }

    private void Replay()
    {
        if (wanted.Length > 0) Post(new JsonObject { ["type"] = "load", ["url"] = $"https://{ModelHost}/{wanted}" });
        if (mood is not null) Post(new JsonObject { ["type"] = "mood", ["key"] = mood });
        if (view is not null) Post(new JsonObject { ["type"] = "view", ["view"] = view.DeepClone() });
        if (motions is not null) Post((JsonObject)motions.DeepClone());
        var graphics = GraphicsSettings.Current;
        Post(new JsonObject { ["type"] = "graphics", ["fps"] = graphics.Fps3D, ["scale"] = graphics.RenderScale });
        ApplyPausedState(true);
    }

    /// <summary>Motions that could be played (names), and those that could not with why (an FBX that is not a Mixamo rig…).</summary>
    public event Action<IReadOnlyList<string>, IReadOnlyList<(string Name, string Message)>>? MotionsLoaded;

    /// <summary>The motion now playing (null: the breathing pose).</summary>
    public event Action<string?>? Playing;

    private static string Hashed(string path, string extension) =>
        $"{Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(path)))[..16]}{extension}";

    /// <summary>
    /// The agent's motions (name, server path with its ?v= stamp) and which one plays while it stands (null: the
    /// breathing pose). Files are fetched once; the same list again does nothing.
    /// </summary>
    public async void Motions(IReadOnlyList<(string Name, string Path)> list, string? idle)
    {
        var key = string.Join("|", list.Select(entry => $"{entry.Name}={entry.Path}")) + $"#{idle}";
        if (key == motionsKey) return;
        motionsKey = key;
        try
        {
            await Start();
            var entries = new JsonArray();
            foreach (var (name, path) in list)
            {
                var file = Hashed(path, ".fbx");
                var local = Path.Combine(folder, file);
                try
                {
                    if (!File.Exists(local)) await File.WriteAllBytesAsync(local, await api().Bytes(path));
                }
                catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
                {
                    continue; // the page reports the motion as missing when it is asked for
                }
                entries.Add(new JsonObject { ["name"] = name, ["url"] = $"https://{ModelHost}/{file}" });
            }
            if (key != motionsKey) return;
            // The page has no catalog of its own: why a motion cannot play is said in the app's words.
            var words = new JsonObject
            {
                ["noAnimation"] = Loc.T("vrm.fbx_has_no_animation"),
                ["notMixamo"] = Loc.T("vrm.fbx_is_not_mixamo"),
                ["retargetFailed"] = Loc.T("vrm.retarget_failed"),
            };
            motions = new JsonObject { ["type"] = "motions", ["list"] = entries, ["idle"] = idle, ["words"] = words };
            Post((JsonObject)motions.DeepClone());
        }
        catch (Exception)
        {
            // no WebView2 runtime: the motions stay off, as the model does
        }
    }

    /// <summary>Plays a motion (looped or once, then back to the idle motion); null stops it.</summary>
    public void Play(string? name, bool loop = true) => Post(new JsonObject { ["type"] = "play", ["name"] = name, ["loop"] = loop });

    /// <summary>Shows the model at this server path (with its ?v= stamp).</summary>
    public async void Show(string path)
    {
        var name = Hashed(path, ".vrm");
        if (name == wanted && State is "ready" or "loading") return;
        wanted = name;
        State = "loading";
        try
        {
            await Start();
            var file = Path.Combine(folder, name);
            if (!File.Exists(file)) await File.WriteAllBytesAsync(file, await api().Bytes(path));
            if (wanted != name) return;
            hidden = false;
            Visibility = Visibility.Visible;
            ApplyPausedState(false);
            Post(new JsonObject { ["type"] = "load", ["url"] = $"https://{ModelHost}/{name}" });
        }
        catch (Exception)
        {
            // no WebView2 runtime, no model on the server, no network: the 2D picture stays
            State = "failed";
            StateChanged?.Invoke();
        }
    }

    public void Hide()
    {
        wanted = "";
        motionsKey = "";
        motions = null;
        State = "none";
        hidden = true;
        Visibility = Visibility.Collapsed;
        Post(new JsonObject { ["type"] = "clear" });
        ApplyPausedState(false);
    }

    public void Mood(string? key)
    {
        mood = key;
        if (key is not null) Post(new JsonObject { ["type"] = "mood", ["key"] = key });
    }

    public void Talk() => Post(new JsonObject { ["type"] = "talk" });

    /// <summary>The camera: turn and tilt in degrees, zoom as a factor, slide as percent of the figure's height.</summary>
    public void View(double zoom, double x, double y, double yaw = 0, double pitch = 0)
    {
        view = new JsonObject { ["zoom"] = zoom, ["x"] = x, ["y"] = y, ["yaw"] = yaw, ["pitch"] = pitch };
        Post(new JsonObject { ["type"] = "view", ["view"] = view.DeepClone() });
    }
}
