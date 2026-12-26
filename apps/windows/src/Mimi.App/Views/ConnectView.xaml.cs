using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Mimi.Core.Desktop;
using Mimi.Core.ViewModels;
using Windows.System;
using Mimi.Core;

namespace Mimi.App.Views;

public sealed partial class ConnectView : UserControl, INotifyPropertyChanged
{
    private readonly Func<Task<LocalCoreReady>>? startLocal;

    public ConnectView(ConnectViewModel viewModel, Func<Task<LocalCoreReady>>? startLocal = null)
    {
        ViewModel = viewModel;
        this.startLocal = startLocal;
        InitializeComponent();
        // One main button on the page: with the core on this computer to offer, "next" for an address is the second choice.
        if (viewModel.CanUseLocal) CheckButton.Style = (Style)Application.Current.Resources["DefaultButtonStyle"];
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ConnectViewModel.Step)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SignInVisible)));
        };
    }

    /// <summary>The app starts the core on this computer and signs in to it.</summary>
    private void OnUseLocal(object sender, RoutedEventArgs e)
    {
        if (startLocal is not null) _ = ViewModel.UseLocal(startLocal);
    }

    public ConnectViewModel ViewModel { get; }

    public bool SignInVisible => !ViewModel.OnServer;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnServerKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && ViewModel.Idle) _ = ViewModel.Check();
    }

    private void OnSignInKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && ViewModel.Idle) _ = ViewModel.SignIn();
    }

    private void OnHelp(object sender, RoutedEventArgs e) => App.Instance?.ShowHelp("connect");
}
