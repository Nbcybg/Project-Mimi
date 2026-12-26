using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Mimi.App.Controls;

/// <summary>
/// Starts the app's WebView2 pages (terminal, character, Workspace browser) on one shared engine. Pages that store in the same folder
/// must be started with the same environment: a second one with other options is refused.
/// </summary>
internal static class WebEngine
{
    private static Task<CoreWebView2Environment>? shared;

    /// <summary>
    /// The page's core once it runs. The control does not throw when it fails (it only tells an event), so that is turned into an
    /// exception here. <paramref name="profile"/> gives the page cookies and storage of its own. UI thread only.
    /// </summary>
    public static async Task<CoreWebView2> Start(WebView2 view, string? profile = null)
    {
        if (shared is null or { IsFaulted: true } or { IsCanceled: true }) shared = CoreWebView2Environment.CreateAsync().AsTask();
        var environment = await shared;
        Exception? problem = null;
        void Told(WebView2 sender, CoreWebView2InitializedEventArgs args) => problem = args.Exception;
        view.CoreWebView2Initialized += Told;
        try
        {
            if (profile is null) await view.EnsureCoreWebView2Async(environment);
            else
            {
                var options = environment.CreateCoreWebView2ControllerOptions();
                options.ProfileName = profile;
                await view.EnsureCoreWebView2Async(environment, options);
            }
        }
        finally
        {
            view.CoreWebView2Initialized -= Told;
        }
        return view.CoreWebView2 ?? throw problem ?? new InvalidOperationException("WebView2 did not start");
    }
}
