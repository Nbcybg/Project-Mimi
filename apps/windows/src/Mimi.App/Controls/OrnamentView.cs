using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Mimi.App.Services;
using Mimi.Core.Desktop;

namespace Mimi.App.Controls;

public enum OrnamentKind
{
    /// <summary>The soft glow behind the pages (theme colours "Glow1" to "Glow3").</summary>
    Aurora,

    /// <summary>The assistant's orb, as large as the shorter side given.</summary>
    Orb,
}

/// <summary>
/// One of <see cref="Ornament"/>'s pictures at the size it is given. Only to look at: it takes no clicks, asks for
/// no room of its own and is not read out.
/// </summary>
public sealed partial class OrnamentView : UserControl
{
    // The glow has no edges: drawn this many times smaller and stretched, it looks the same and costs little.
    private const double AuroraShrink = 6;

    // A Canvas asks for no size, so the picture inside can never push the layout around it.
    private readonly Canvas canvas = new();
    private readonly Image picture = new() { Stretch = Stretch.Fill };
    private OrnamentKind kind;
    private (int Width, int Height, uint, uint, uint, OrnamentKind Kind) drawn;
    private bool listening;

    public OrnamentView()
    {
        canvas.Children.Add(picture);
        Content = canvas;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        IsHitTestVisible = false;
        IsTabStop = false;
        AutomationProperties.SetAccessibilityView(picture, AccessibilityView.Raw);
        SizeChanged += (_, _) => Draw();
        Loaded += (_, _) =>
        {
            if (!listening)
            {
                listening = true;
                Theme.Changed += Draw;
                if (XamlRoot is { } root) root.Changed += OnRootChanged;
            }
            Draw();
        };
        Unloaded += (_, _) =>
        {
            if (!listening) return;
            listening = false;
            Theme.Changed -= Draw;
            if (XamlRoot is { } root) root.Changed -= OnRootChanged;
        };
    }

    public OrnamentKind Kind
    {
        get => kind;
        set
        {
            kind = value;
            Draw();
        }
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Draw();

    private void Draw()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var scale = XamlRoot?.RasterizationScale ?? 1;
        var aurora = Kind == OrnamentKind.Aurora;
        var side = Math.Min(ActualWidth, ActualHeight);
        var width = (int)Math.Ceiling(aurora ? ActualWidth / AuroraShrink : side * scale);
        var height = aurora ? (int)Math.Ceiling(ActualHeight / AuroraShrink) : width;
        var (first, second, third) = aurora ? (Theme.ArgbOf("Glow1"), Theme.ArgbOf("Glow2"), Theme.ArgbOf("Glow3")) : default;
        var wanted = (width, height, first, second, third, Kind);
        if (wanted != drawn)
        {
            drawn = wanted;
            var pixels = aurora ? Ornament.Aurora(width, height, first, second, third) : Ornament.Orb(width);
            var bitmap = new WriteableBitmap(width, height);
            using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels, 0, pixels.Length);
            bitmap.Invalidate();
            picture.Source = bitmap;
        }
        picture.Width = aurora ? ActualWidth : side;
        picture.Height = aurora ? ActualHeight : side;
        Canvas.SetLeft(picture, (ActualWidth - picture.Width) / 2);
        Canvas.SetTop(picture, (ActualHeight - picture.Height) / 2);
    }
}
