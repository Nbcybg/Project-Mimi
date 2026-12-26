using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;
using Windows.Storage.Pickers;

namespace Mimi.App.Views;

/// <summary>
/// "Import from another browser" of the Browser tab. It says first which browsers this computer has and what each can give, the person
/// ticks what to take, then which sites' cookies; nothing is read before that. Passwords are never taken.
/// </summary>
internal sealed partial class Workspace
{
    private BrowserHistory? history;
    private bool importing;

    /// <summary>The pages this account opened here or imported, for the address box.</summary>
    private BrowserHistory History => history ??= new BrowserHistory(Profile() + "-history.json");

    private ContentDialog ImportDialog(string title, object content, string? primary, string close) => new()
    {
        FlowDirection = LayoutDirection.Flow,
        XamlRoot = Content.XamlRoot,
        RequestedTheme = Theme.Element,
        Title = title,
        Content = content,
        PrimaryButtonText = primary ?? "",
        CloseButtonText = close,
        DefaultButton = primary is null ? ContentDialogButton.Close : ContentDialogButton.Primary,
    };

    private async Task ImportFromBrowsers()
    {
        if (importing) return;
        importing = true;
        try
        {
            await ImportSteps();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // another dialog of the window is open
        }
        finally
        {
            importing = false;
        }
    }

    private async Task ImportSteps()
    {
        var profile = Profile();
        var (local, roaming) = BrowserImport.Roots();
        var sources = await Task.Run(() => BrowserImport.Detect(local, roaming, profile, Loc.T("workspace.import_earlier")));

        // 1. What there is, and what to take from each.
        var body = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 14, 0) };
        body.Children.Add(Ui.Hint(sources.Count == 0 ? Loc.T("workspace.import_none") : Loc.T("workspace.import_intro"), "Ink2"));
        var cookieBoxes = new List<(BrowserSource Source, CheckBox Box)>();
        var historyBoxes = new List<(BrowserSource Source, CheckBox Box)>();
        foreach (var source in sources)
        {
            var rows = new StackPanel { Spacing = 2, Children = { new TextBlock { Text = source.Name, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme.Brush("Ink") } } };
            if (source.CanReadCookies) rows.Children.Add(Tick(cookieBoxes, source, Loc.T("workspace.import_cookies"), "WorkspaceImportCookies-"));
            rows.Children.Add(Tick(historyBoxes, source, Loc.T("workspace.import_history"), "WorkspaceImportHistory-"));
            if (!source.CanReadCookies) rows.Children.Add(Ui.Hint(Loc.T("workspace.import_locked"), "Muted"));
            body.Children.Add(rows);
        }
        var file = new CheckBox { Content = Loc.T("workspace.import_file"), Foreground = Theme.Brush("Ink") };
        AutomationProperties.SetAutomationId(file, "WorkspaceImportFile");
        body.Children.Add(file);
        body.Children.Add(Ui.Hint(Loc.T("workspace.import_note"), "Muted"));
        var first = ImportDialog(Loc.T("workspace.import_title"), new ScrollViewer { Content = body, MaxHeight = 460, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, Loc.T("workspace.import_next"), Loc.T("common.cancel"));
        AutomationProperties.SetAutomationId(first, "WorkspaceImport");
        void Ready() => first.IsPrimaryButtonEnabled = file.IsChecked == true || cookieBoxes.Concat(historyBoxes).Any(row => row.Box.IsChecked == true);
        foreach (var box in cookieBoxes.Concat(historyBoxes).Select(row => row.Box).Append(file))
        {
            box.Checked += (_, _) => Ready();
            box.Unchecked += (_, _) => Ready();
        }
        Ready();
        if (await first.ShowAsync() != ContentDialogResult.Primary) return;

        // 2. Read what was ticked. One browser that cannot be read does not stop the others.
        var problems = new List<string>();
        var pages = new List<VisitedPage>();
        var cookies = new List<ImportedCookie>();
        foreach (var source in Ticked(historyBoxes)) await Take(source.Name, () => pages.AddRange(BrowserImport.History(source)));
        foreach (var source in Ticked(cookieBoxes)) await Take(source.Name, () => cookies.AddRange(BrowserImport.FirefoxCookies(source, DateTimeOffset.UtcNow)));
        if (file.IsChecked == true && await PickCookieFile() is { } path) await Take(System.IO.Path.GetFileName(path), () => cookies.AddRange(BrowserImport.CookieFile(File.ReadAllText(path), DateTimeOffset.UtcNow)));

        // 3. A cookie signs in, so the person says for which sites.
        var chosen = cookies.Count > 0 ? await ChooseSites(cookies) : [];
        if (chosen is null) return;
        var added = History.Add(pages);
        History.Save();
        var set = 0;
        if (chosen.Count > 0)
        {
            if (await StartWeb() is { } core)
            {
                set = await SetCookies(core, chosen);
                ReloadOrHide(core);
            }
            else problems.Add(externalStatus.Text);
        }
        var done = new StackPanel { Spacing = 8, Children = { Ui.Hint(Loc.T("workspace.import_done", ("cookies", set), ("sites", chosen.Select(cookie => BrowserImport.Site(cookie.Host)).Distinct().Count()), ("pages", added)), "Ink2") } };
        foreach (var problem in problems) done.Children.Add(Ui.Hint(problem, "Bad"));
        await ImportDialog(Loc.T("workspace.import_title"), done, null, Loc.T("common.close")).ShowAsync();

        async Task Take(string name, Action read)
        {
            try
            {
                await Task.Run(read);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException)
            {
                problems.Add(Loc.T("workspace.import_problem", ("name", name), ("message", error.Message)));
            }
        }
    }

    private static CheckBox Tick(List<(BrowserSource Source, CheckBox Box)> boxes, BrowserSource source, string text, string id)
    {
        var box = new CheckBox { Content = text, Foreground = Theme.Brush("Ink") };
        AutomationProperties.SetAutomationId(box, id + source.Id);
        AutomationProperties.SetName(box, $"{source.Name}: {text}");
        boxes.Add((source, box));
        return box;
    }

    private static List<BrowserSource> Ticked(List<(BrowserSource Source, CheckBox Box)> boxes) => boxes.Where(row => row.Box.IsChecked == true).Select(row => row.Source).ToList();

    private async Task<string?> PickCookieFile()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".txt");
        picker.FileTypeFilter.Add(".json");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    /// <summary>The sites with cookies, none ticked at first. Null = cancelled.</summary>
    private async Task<List<ImportedCookie>?> ChooseSites(List<ImportedCookie> cookies)
    {
        var sites = cookies.GroupBy(cookie => BrowserImport.Site(cookie.Host)).OrderBy(site => site.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var picked = new HashSet<string>(StringComparer.Ordinal);
        var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple, Height = 300 };
        AutomationProperties.SetAutomationId(list, "WorkspaceImportSites");
        var find = new TextBox { PlaceholderText = Loc.T("workspace.import_find") };
        AutomationProperties.SetAutomationId(find, "WorkspaceImportFind");
        var all = new CheckBox { Content = Loc.T("workspace.import_all"), Foreground = Theme.Brush("Ink") };
        AutomationProperties.SetAutomationId(all, "WorkspaceImportAll");
        var body = new StackPanel { Spacing = 10, Children = { Ui.Hint(Loc.T("workspace.import_sites_text"), "Ink2"), find, all, list } };
        var dialog = ImportDialog(Loc.T("workspace.import_sites"), body, Loc.T("workspace.import_go"), Loc.T("common.cancel"));
        dialog.IsPrimaryButtonEnabled = false;
        var filling = false;
        void Fill()
        {
            filling = true;
            list.Items.Clear();
            foreach (var site in sites.Where(site => site.Key.Contains(find.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                list.Items.Add(site.Key);
                if (picked.Contains(site.Key)) list.SelectedItems.Add(site.Key);
            }
            filling = false;
        }
        list.SelectionChanged += (_, e) =>
        {
            if (filling) return; // the filter hides a site, it does not untick it
            foreach (var site in e.RemovedItems.OfType<string>()) picked.Remove(site);
            foreach (var site in e.AddedItems.OfType<string>()) picked.Add(site);
            dialog.IsPrimaryButtonEnabled = picked.Count > 0;
        };
        find.TextChanged += (_, _) => Fill();
        all.Click += (_, _) =>
        {
            if (all.IsChecked == true) list.SelectAll();
            else list.SelectedItems.Clear();
        };
        Fill();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        return cookies.Where(cookie => picked.Contains(BrowserImport.Site(cookie.Host))).ToList();
    }

    /// <summary>Puts the cookies in the page's store and returns how many it really has afterwards.</summary>
    private static async Task<int> SetCookies(CoreWebView2 core, List<ImportedCookie> cookies)
    {
        foreach (var cookie in cookies)
        {
            try
            {
                var made = core.CookieManager.CreateCookie(cookie.Name, cookie.Value, cookie.Host, cookie.Path);
                if (cookie.Expires > 0) made.Expires = cookie.Expires;
                made.IsSecure = cookie.Secure;
                made.IsHttpOnly = cookie.HttpOnly;
                made.SameSite = cookie.SameSite switch
                {
                    "strict" => CoreWebView2CookieSameSiteKind.Strict,
                    "none" when cookie.Secure => CoreWebView2CookieSameSiteKind.None,
                    _ => CoreWebView2CookieSameSiteKind.Lax,
                };
                core.CookieManager.AddOrUpdateCookie(made);
            }
            catch (Exception error) when (error is ArgumentException or System.Runtime.InteropServices.COMException)
            {
                // a cookie Chromium does not take: the site asks to sign in
            }
        }
        // Adding does not wait and does not tell: asking for them does both.
        var kept = (await core.CookieManager.GetCookiesAsync("")).Select(cookie => (cookie.Domain, cookie.Path, cookie.Name)).ToHashSet();
        return cookies.Count(cookie => kept.Contains((cookie.Host, cookie.Path, cookie.Name)));
    }
}
