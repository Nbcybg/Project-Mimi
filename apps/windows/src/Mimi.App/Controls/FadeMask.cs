using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;

namespace Mimi.App.Controls;

/// <summary>
/// The edge fade of the message list on the character screen: a gradient opacity mask over the list's own
/// visual (the way CSS mask-image works), so a long answer dissolves under the floating bar above and the
/// composer below cuts it cleanly. The list itself stays in the tree, hidden by its Composition opacity: it still takes
/// clicks, the wheel, keys and text selection, while the masked surface draws it.
/// </summary>
internal sealed class FadeMask : IDisposable
{
    /// <summary>The middle stop of the top ramp: 35% shown, so the fade eases in instead of being a line.</summary>
    private static readonly Color RampMidColor = Color.FromArgb(89, 255, 255, 255);

    private readonly FrameworkElement list;
    private readonly FrameworkElement host;
    private readonly FrameworkElement target;
    private readonly FrameworkElement bar;
    private readonly FrameworkElement dock;
    private readonly CompositionVisualSurface surface;
    private readonly CompositionSurfaceBrush content;
    private readonly CompositionLinearGradientBrush gradient;
    private readonly CompositionMaskBrush mask;
    private readonly SpriteVisual sprite;
    private readonly CompositionColorGradientStop top;
    private readonly CompositionColorGradientStop barEnd;
    private readonly CompositionColorGradientStop rampMid;
    private readonly CompositionColorGradientStop rampEnd;
    private readonly CompositionColorGradientStop bottomStart;
    private readonly CompositionColorGradientStop bottomEnd;
    private bool disposed;

    /// <summary>
    /// Masks <paramref name="list"/> through <paramref name="target"/> (an empty element over it), hiding
    /// <paramref name="host"/> (the list's parent) but keeping it interactive. <paramref name="bar"/> marks
    /// the top fade and <paramref name="dock"/> the clean bottom edge.
    /// </summary>
    public FadeMask(FrameworkElement list, FrameworkElement host, FrameworkElement target, FrameworkElement bar, FrameworkElement dock)
    {
        this.list = list;
        this.host = host;
        this.target = target;
        this.bar = bar;
        this.dock = dock;
        var visual = ElementCompositionPreview.GetElementVisual(list);
        var compositor = visual.Compositor;
        surface = compositor.CreateVisualSurface();
        surface.SourceVisual = visual;
        content = compositor.CreateSurfaceBrush(surface);
        content.Stretch = CompositionStretch.None;
        gradient = compositor.CreateLinearGradientBrush();
        gradient.MappingMode = CompositionMappingMode.Absolute;
        gradient.StartPoint = new Vector2(0, 0);
        gradient.EndPoint = new Vector2(0, 1);
        top = compositor.CreateColorGradientStop(0, Colors.Transparent);
        barEnd = compositor.CreateColorGradientStop(0, Colors.Transparent);
        rampMid = compositor.CreateColorGradientStop(0, RampMidColor);
        rampEnd = compositor.CreateColorGradientStop(0, Colors.White);
        bottomStart = compositor.CreateColorGradientStop(0, Colors.White);
        bottomEnd = compositor.CreateColorGradientStop(0, Colors.Transparent);
        gradient.ColorStops.Add(top);
        gradient.ColorStops.Add(barEnd);
        gradient.ColorStops.Add(rampMid);
        gradient.ColorStops.Add(rampEnd);
        gradient.ColorStops.Add(bottomStart);
        gradient.ColorStops.Add(bottomEnd);
        mask = compositor.CreateMaskBrush();
        mask.Source = content;
        mask.Mask = gradient;
        sprite = compositor.CreateSpriteVisual();
        sprite.Brush = mask;
        ElementCompositionPreview.SetElementChildVisual(target, sprite);
        // Hidden in Composition, not with XAML Opacity: XAML stops drawing an opacity-0 subtree, which left the
        // masked surface empty. A Composition opacity of 0 is not seen by hit-testing, so the list still takes input.
        ElementCompositionPreview.GetElementVisual(host).Opacity = 0;
        list.SizeChanged += OnMeasured;
        bar.SizeChanged += OnMeasured;
        dock.SizeChanged += OnMeasured;
        Update();
    }

    /// <summary>Redraws the gradient for the list's size and where the bar and the dock sit over it.</summary>
    public void Update()
    {
        if (disposed) return;
        var width = (float)list.ActualWidth;
        var height = (float)list.ActualHeight;
        if (width < 1 || height < 8) return;
        surface.SourceSize = new Vector2(width, height);
        sprite.Size = new Vector2(width, height);
        gradient.EndPoint = new Vector2(0, height);
        var barBottom = Math.Clamp(Edge(bar, bar.ActualHeight), 0, height);
        var dockTop = Math.Clamp(Edge(dock, 0), 0, height);
        var ramp = Math.Max((double)MotionTokens.ListFadeTopMin, height * 0.12);
        var rampEndPx = Math.Min(height, barBottom + ramp);
        var rampMidPx = barBottom + (rampEndPx - barBottom) * 0.4;
        // The bottom does not fade (the owner: the newest words must stay sharp to read): fully shown down to
        // the top of the floating composer, then a clean edge, so nothing shows through the glass under it.
        var bottomStartPx = Math.Max(rampEndPx, dockTop);
        var bottomEndPx = bottomStartPx + 0.5;
        // Hidden all the way down to the bar's bottom edge, then the ramp: without the second stop the fade
        // began at the window's top and text still showed, faint, behind the glass buttons.
        double[] stops = [0, barBottom, rampMidPx, rampEndPx, bottomStartPx, bottomEndPx];
        // The stop collection is sorted by offset: keep every stop above the one before it,
        // and squeeze them all into the list when the window is too short for the fades.
        for (var i = 1; i < stops.Length; i++) stops[i] = Math.Max(stops[i], stops[i - 1] + 0.5);
        if (stops[^1] > height)
        {
            var over = stops[^1] - height;
            for (var i = 0; i < stops.Length; i++) stops[i] = Math.Max(0, stops[i] - over);
        }
        top.Offset = (float)(stops[0] / height);
        barEnd.Offset = (float)(stops[1] / height);
        rampMid.Offset = (float)(stops[2] / height);
        rampEnd.Offset = (float)(stops[3] / height);
        bottomStart.Offset = (float)(stops[4] / height);
        bottomEnd.Offset = (float)(stops[5] / height);
    }

    /// <summary>A point of an element (its top, or its height down from it), in the list's coordinates.</summary>
    private double Edge(FrameworkElement element, double down)
    {
        try
        {
            return element.TransformToVisual(list).TransformPoint(new Windows.Foundation.Point(0, down)).Y;
        }
        catch
        {
            return 0;
        }
    }

    private void OnMeasured(object sender, SizeChangedEventArgs e) => Update();

    /// <summary>Takes the mask away and lets the list show itself again (solo turned off, or a new chat).</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        list.SizeChanged -= OnMeasured;
        bar.SizeChanged -= OnMeasured;
        dock.SizeChanged -= OnMeasured;
        ElementCompositionPreview.SetElementChildVisual(target, null);
        ElementCompositionPreview.GetElementVisual(host).Opacity = 1;
        sprite.Dispose();
        mask.Dispose();
        gradient.Dispose();
        content.Dispose();
        surface.Dispose();
    }
}
