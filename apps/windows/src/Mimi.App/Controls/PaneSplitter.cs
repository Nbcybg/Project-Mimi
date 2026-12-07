using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Services;
using Mimi.Core.Desktop;

namespace Mimi.App.Controls;

/// <summary>
/// The bar between two zones of a window (WinUI 3 has no GridSplitter, and the app takes no toolkit for one):
/// drag it, press an arrow key while it has focus, double-click it (or press Home) to put the zone back to its default.
/// It only reports what the person did, always in the layout's own direction ("inline": toward the end of a line,
/// so toward the right in a left-to-right window and toward the left in a right-to-left one); the window changes
/// the columns. A drag keeps the pointer captured, so a web page under it (WebView2 swallows the pointer) cannot
/// take the drag away; the window also covers its zones with a transparent shield while <see cref="Started"/>..<see cref="Completed"/>.
/// </summary>
internal sealed class PaneSplitter : UserControl
{
    private readonly Border line = new() { Width = 1, HorizontalAlignment = HorizontalAlignment.Center, Background = Theme.Brush("Line") };
    private bool dragging;
    private double startX;
    private long lastPress;
    private double lastPressX;

    /// <summary>The pointer went down on the bar.</summary>
    public event Action? Started;

    /// <summary>How far the pointer has gone since <see cref="Started"/>, inline (positive = toward the end of the line).</summary>
    public event Action<double>? Moved;

    public event Action? Completed;

    /// <summary>An arrow key: a step, inline (positive = toward the end of the line).</summary>
    public event Action<double>? Nudged;

    /// <summary>A double click or Home: the zone goes back to its default size.</summary>
    public event Action? ResetRequested;

    public PaneSplitter(string name, string id)
    {
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        Padding = new Thickness(0);
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        // The Grid, not the line, takes the pointer: a transparent brush is hit, no brush is not.
        Content = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { line } };
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        AutomationProperties.SetName(this, name);
        AutomationProperties.SetAutomationId(this, id);

        PointerEntered += (_, _) => Paint(true);
        PointerExited += (_, _) => Paint(dragging || FocusState != FocusState.Unfocused);
        GotFocus += (_, _) => Paint(true);
        LostFocus += (_, _) => Paint(false);
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            // A second press close in time and place is a double click. Done here, not with DoubleTapped: a press that
            // starts a drag is handled and the gesture never reaches Tapped.
            var now = Environment.TickCount64;
            var x = e.GetCurrentPoint(null).Position.X;
            if (now - lastPress < 500 && Math.Abs(x - lastPressX) < 6)
            {
                lastPress = 0;
                ResetRequested?.Invoke();
                e.Handled = true;
                return;
            }
            lastPress = now;
            lastPressX = x;
            if (!CapturePointer(e.Pointer)) return;
            dragging = true;
            startX = e.GetCurrentPoint(null).Position.X;
            Focus(FocusState.Pointer);
            Paint(true);
            Started?.Invoke();
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            Moved?.Invoke(Inline(e.GetCurrentPoint(null).Position.X - startX));
            e.Handled = true;
        };
        PointerReleased += (_, e) => Finish(e.Pointer);
        PointerCanceled += (_, e) => Finish(e.Pointer);
        PointerCaptureLost += (_, _) => Finish(null);
        KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Left:
                    Nudged?.Invoke(Inline(-WorkspaceLayout.KeyStep));
                    break;
                case Windows.System.VirtualKey.Right:
                    Nudged?.Invoke(Inline(WorkspaceLayout.KeyStep));
                    break;
                case Windows.System.VirtualKey.Home:
                case Windows.System.VirtualKey.Enter:
                    ResetRequested?.Invoke();
                    break;
                default:
                    return;
            }
            e.Handled = true;
        };
    }

    /// <summary>Screen-left/right movement as movement toward the end of the line: mirrored in a right-to-left layout.</summary>
    private double Inline(double visual) => FlowDirection == FlowDirection.RightToLeft ? -visual : visual;

    private void Finish(Pointer? pointer)
    {
        if (!dragging) return;
        dragging = false;
        if (pointer is not null) ReleasePointerCapture(pointer);
        Paint(FocusState != FocusState.Unfocused);
        Completed?.Invoke();
    }

    private void Paint(bool lit)
    {
        line.Background = Theme.Brush(lit ? "Accent" : "Line");
        line.Width = lit ? 2 : 1;
    }
}
