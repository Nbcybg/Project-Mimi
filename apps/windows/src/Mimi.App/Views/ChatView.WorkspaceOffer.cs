using Microsoft.UI.Xaml;
using Mimi.Core.Chat;
using Mimi.Core.ViewModels;

namespace Mimi.App.Views;

/// <summary>
/// The "do it in the Workspace" button under an agent's answer: it opens the Workspace with the request that
/// asked for the answer waiting in the message box, so a wall of code can become a real file.
/// </summary>
public sealed partial class ChatView
{
    /// <summary>The offer shows under an agent's answer that holds a code block worth a file.</summary>
    public static Visibility WorkspaceOfferVisibility(bool isUser, string text) =>
        !isUser && WorkspaceOffer.Worth(text) ? Visibility.Visible : Visibility.Collapsed;

    private void OnDoInWorkspace(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not MessageItem message) return;
        // Items is an ObservableCollection of ChatItem, which is an IReadOnlyList already.
        var request = WorkspaceOffer.RequestFor(ViewModel.Items, message.Id);
        App.Instance?.StartInWorkspace(request);
    }
}
