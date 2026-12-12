using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Mimi.Core.Desktop;
using Mimi.Core;

namespace Mimi.App.Views;

/// <summary>The choices of this computer — the same ones as the tray menu (remote.cjs buildMenu).</summary>
public sealed partial class SettingsView : UserControl
{
    private readonly App app;
    private bool loading;

    internal SettingsView(App app)
    {
        this.app = app;
        InitializeComponent();
        foreach (var minutes in AppConfig.LockChoices) AutoLock.Items.Add(minutes == 0 ? Loc.T("common.off") : Loc.T("common.after_minutes_idle", ("minutes", minutes)));
        Loaded += (_, _) => Refresh();
    }

    /// <summary>Fills the screen from the current state (each time it is shown).</summary>
    public void Refresh()
    {
        loading = true;
        var config = app.Config;
        AtLogin.IsOn = Native.StartAtLogin.Enabled;
        AutoLock.SelectedIndex = Array.IndexOf(AppConfig.LockChoices, config.AutoLockMinutes);
        HideOnBlur.IsOn = config.Window.HideOnBlur;
        OnTop.IsOn = config.Window.OnTop;
        KeepAwake.IsOn = config.KeepAwake;
        PcAgent.IsOn = config.PcAgent.Enabled;
        PcShell.IsOn = config.PcAgent.Shell;
        PcShell.IsEnabled = config.PcAgent.Enabled;
        PcStatus.Text = Loc.T("settings.status", ("pcStatus", app.PcStatus));
        Folders.Items.Clear();
        foreach (var folder in config.PcAgent.Folders) Folders.Items.Add(folder);
        Version.Text = Loc.T("settings.mimi_for_windows", ("version", App.Version)) + (app.Session.Server is null ? "" : Loc.T("common.api_server", ("coreApi", app.Session.CoreApi)));
        Update.Visibility = app.PendingUpdate is null ? Visibility.Collapsed : Visibility.Visible;
        Update.Content = app.PendingUpdate is { } update ? Loc.T("settings.update_to", ("version", update.Version)) : Loc.T("common.update");
        loading = false;
    }

    private void OnAtLogin(object sender, RoutedEventArgs e)
    {
        if (!loading) Native.StartAtLogin.Enabled = AtLogin.IsOn;
    }

    private void OnAutoLock(object sender, SelectionChangedEventArgs e)
    {
        if (loading || AutoLock.SelectedIndex < 0) return;
        app.Config.AutoLockMinutes = AppConfig.LockChoices[AutoLock.SelectedIndex];
        app.SaveConfig();
    }

    private void OnHideOnBlur(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        app.Config.Window.HideOnBlur = HideOnBlur.IsOn;
        app.SaveConfig();
    }

    private void OnOnTop(object sender, RoutedEventArgs e)
    {
        if (!loading) app.SetOnTop(OnTop.IsOn);
    }

    private void OnKeepAwake(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        app.Config.KeepAwake = KeepAwake.IsOn;
        app.SaveConfig();
        Native.Win32.KeepAwake(KeepAwake.IsOn);
    }

    private async void OnPcAgent(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        await app.SetPcAgent(PcAgent.IsOn);
        Refresh();
    }

    private async void OnPcShell(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        await app.SetPcShell(PcShell.IsOn);
        Refresh();
    }

    private async void OnAddFolder(object sender, RoutedEventArgs e)
    {
        await app.AddFolder();
        Refresh();
    }

    private async void OnRemoveFolder(object sender, RoutedEventArgs e)
    {
        if (Folders.SelectedItem is string folder) await app.RemoveFolder(folder);
        Refresh();
    }

    private void OnUpdate(object sender, RoutedEventArgs e) => _ = app.InstallUpdate();

    private void OnOpenWeb(object sender, RoutedEventArgs e) => app.OpenWeb();
    private void OnOpenAgentBrowser(object sender, RoutedEventArgs e) => app.OpenAgentBrowser();
}
