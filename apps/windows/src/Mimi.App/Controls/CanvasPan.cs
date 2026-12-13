using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.System;

namespace Mimi.App.Controls;

/// <summary>
/// Mouse pan and zoom for a drawing inside a zoomable <see cref="ScrollViewer"/> (the workflow canvases).
/// The viewer itself only drags with touch and only zooms with Ctrl + wheel; this adds what a node editor
/// does with a mouse: drag the empty canvas (or the middle button anywhere) to pan, the wheel to zoom at
/// the pointer, Shift + wheel to slide sideways. Touch and touchpad gestures stay the viewer's own.
/// </summary>
internal static class CanvasPan
{
    /// <summary>
    /// <paramref name="surface"/> is the viewer's content (it needs a background to be hit);
    /// <paramref name="isEmpty"/> says whether a left press on that element means "the empty canvas".
    /// </summary>
    public static void Attach(ScrollViewer scroller, FrameworkElement surface, Func<object, bool> isEmpty)
    {
        Point from = default;
        (double X, double Y) origin = default;
        uint? panning = null;

        surface.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
            var button = e.GetCurrentPoint(scroller).Properties;
            if (!button.IsMiddleButtonPressed && !(button.IsLeftButtonPressed && isEmpty(e.OriginalSource))) return;
            if (!surface.CapturePointer(e.Pointer)) return;
            panning = e.Pointer.PointerId;
            from = e.GetCurrentPoint(scroller).Position;
            origin = (scroller.HorizontalOffset, scroller.VerticalOffset);
            e.Handled = true;
        }), handledEventsToo: false);
        surface.PointerMoved += (_, e) =>
        {
            if (panning != e.Pointer.PointerId) return;
            var at = e.GetCurrentPoint(scroller).Position;
            scroller.ChangeView(Math.Max(0, origin.X - (at.X - from.X)), Math.Max(0, origin.Y - (at.Y - from.Y)), null, disableAnimation: true);
        };
        void Stop(object sender, PointerRoutedEventArgs e)
        {
            if (panning != e.Pointer.PointerId) return;
            panning = null;
            surface.ReleasePointerCapture(e.Pointer);
        }
        surface.PointerReleased += Stop;
        surface.PointerCanceled += Stop;
        surface.PointerCaptureLost += (_, _) => panning = null;

        surface.PointerWheelChanged += (_, e) =>
        {
            var point = e.GetCurrentPoint(scroller);
            var turn = point.Properties.MouseWheelDelta / 120.0;
            if (turn == 0) return;
            e.Handled = true;
            if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift))
            {
                scroller.ChangeView(Math.Max(0, scroller.HorizontalOffset - turn * 90), null, null, disableAnimation: true);
                return;
            }
            Zoom(scroller, Math.Pow(1.15, turn), point.Position);
        };
    }

    /// <summary>Zooms by <paramref name="factor"/>, keeping the drawing under <paramref name="at"/> (viewport coordinates; null = its middle) where it is.</summary>
    public static void Zoom(ScrollViewer scroller, double factor, Point? at = null)
    {
        var anchor = at ?? new Point(scroller.ViewportWidth / 2, scroller.ViewportHeight / 2);
        double old = scroller.ZoomFactor;
        var zoom = Math.Clamp(old * factor, scroller.MinZoomFactor, scroller.MaxZoomFactor);
        if (Math.Abs(zoom - old) < 0.001) return;
        var x = (scroller.HorizontalOffset + anchor.X) / old * zoom - anchor.X;
        var y = (scroller.VerticalOffset + anchor.Y) / old * zoom - anchor.Y;
        scroller.ChangeView(Math.Max(0, x), Math.Max(0, y), (float)zoom, disableAnimation: true);
    }
}
