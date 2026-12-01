using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Mimi.Core;

namespace Mimi.App.Controls;

/// <summary>
/// Right-to-left layout, chosen by the language (its catalog's <c>@direction</c>). A window's content mirrors
/// everything under it. A dialog is not under it, so each one takes <see cref="Flow"/> itself. What reads left to
/// right in every language (code, JSON, addresses, the terminal, web pages, the workflow graph, the character
/// stage) is set to <see cref="FlowDirection.LeftToRight"/> where it is made.
/// </summary>
internal static class LayoutDirection
{
    public static FlowDirection Flow => Loc.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>
    /// Under a button at the end of a bar, opening back into the window. A flyout's placement is not mirrored with
    /// the layout: aligned right in a right-to-left window, it opens off the window's left side.
    /// </summary>
    public static FlyoutPlacementMode TrailingEdge =>
        Loc.IsRightToLeft ? FlyoutPlacementMode.BottomEdgeAlignedLeft : FlyoutPlacementMode.BottomEdgeAlignedRight;

    /// <summary>Keeps a window's content in the language's direction until the window closes.</summary>
    public static void Follow(Window window, FrameworkElement root)
    {
        root.FlowDirection = Flow;
        void Changed() => root.DispatcherQueue.TryEnqueue(() => root.FlowDirection = Flow);
        Loc.Changed += Changed;
        window.Closed += (_, args) =>
        {
            if (!args.Handled) Loc.Changed -= Changed;
        };
    }
}
