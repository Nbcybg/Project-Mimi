using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace Mimi.App.Controls;

/// <summary>
/// A box that scrolls sideways only (a code block, a wide table) inside a page that scrolls up and down. It swallows
/// the wheel, so the page would stand still under the pointer: the wheel is handed to the page, and Shift with the
/// wheel still moves the box.
/// </summary>
internal static class SidewaysScroll
{
    public static ScrollViewer Of(UIElement content)
    {
        var box = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = content,
        };
        // The box itself answers a wheel by sliding sideways, before any handler of its own runs: the content, which
        // the event reaches first, takes the wheel away from it. What misses the content is still handed on.
        ulong passed = 0;
        void Pass(object sender, PointerRoutedEventArgs e)
        {
            var at = e.GetCurrentPoint(box).Timestamp;
            if (at != 0 && at == passed) return;
            if (PassWheel(box, e)) passed = at;
        }
        content.PointerWheelChanged += Pass;
        box.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(Pass), handledEventsToo: true);
        return box;
    }

    /// <summary>True when the page took the wheel.</summary>
    private static bool PassWheel(ScrollViewer box, PointerRoutedEventArgs e)
    {
        var turned = e.GetCurrentPoint(box).Properties;
        if (turned.MouseWheelDelta == 0 || turned.IsHorizontalMouseWheel) return false;
        if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down)) return false;
        if (Page(box) is not { } page) return false;
        e.Handled = true;
        page.ChangeView(null, Math.Max(0, page.VerticalOffset - turned.MouseWheelDelta / 120.0 * 90), null, disableAnimation: true);
        return true;
    }

    private static ScrollViewer? Page(DependencyObject element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is ScrollViewer viewer) return viewer;
        }
        return null;
    }
}
