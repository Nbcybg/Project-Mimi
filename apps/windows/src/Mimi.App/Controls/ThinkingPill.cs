using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Mimi.App.Controls;

/// <summary>
/// The small line that carries a reply from sending to done: an eight-ray spinner (a check once done)
/// and the phase's words. A new phase slides the old text up and away while the new one comes in from
/// below, and the waiting label shimmers. Every motion is on the compositor and only when
/// <see cref="Motion.Micro"/> is on; when it is off the pill just shows its final state at once.
/// </summary>
public sealed class ThinkingPill : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(ThinkingPill), new PropertyMetadata("", (d, e) => ((ThinkingPill)d).OnText((string?)e.NewValue ?? "")));

    public static readonly DependencyProperty WaitingProperty = DependencyProperty.Register(
        nameof(Waiting), typeof(bool), typeof(ThinkingPill), new PropertyMetadata(false, (d, _) => ((ThinkingPill)d).Update()));

    public static readonly DependencyProperty DoneProperty = DependencyProperty.Register(
        nameof(Done), typeof(bool), typeof(ThinkingPill), new PropertyMetadata(false, (d, _) => ((ThinkingPill)d).Update()));

    private const double IconSize = 14;

    private readonly Canvas spinner = new() { Width = IconSize, Height = IconSize };
    private readonly FontIcon check = new() { Glyph = "\uE73E", FontSize = 11, Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid labelHost = new();
    private readonly TextBlock current = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock incoming = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed };

    /// <summary>What <see cref="current"/> says (the text that is fully in).</summary>
    private string shown = "";
    /// <summary>What the pill should say (the newest text).</summary>
    private string target = "";
    private bool swapping;
    /// <summary>The pill is in the tree: composition animations only run there.</summary>
    private bool ready;
    private bool spinning;
    private bool shimmering;
    /// <summary>The swap's batch, kept so it is not collected before it completes.</summary>
    private CompositionScopedBatch? batch;

    public ThinkingPill()
    {
        IsTabStop = false;
        check.Foreground = Brush("MimiOkBrush");
        for (var i = 0; i < 8; i++)
        {
            var angle = i * Math.PI / 4;
            var ray = new Rectangle
            {
                Width = 2,
                Height = 4,
                RadiusX = 1,
                RadiusY = 1,
                Fill = Brush("MimiMutedBrush"),
                Opacity = 0.2 + 0.1 * i,
                RenderTransform = new RotateTransform { CenterX = 1, CenterY = 2, Angle = i * 45 },
            };
            Canvas.SetLeft(ray, IconSize / 2 + 5 * Math.Sin(angle) - 1);
            Canvas.SetTop(ray, IconSize / 2 - 5 * Math.Cos(angle) - 2);
            spinner.Children.Add(ray);
        }
        labelHost.Children.Add(current);
        labelHost.Children.Add(incoming);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        line.Children.Add(spinner);
        line.Children.Add(check);
        line.Children.Add(labelHost);
        Content = new Border { Child = line, CornerRadius = new CornerRadius(10), Padding = new Thickness(4, 1, 6, 1) };
        Loaded += (_, _) =>
        {
            // A pill given its own colour (on the person's own bubble) draws its rays and words in it;
            // otherwise both are the muted ink of the chat's small lines.
            var ink = ReadLocalValue(ForegroundProperty) as Brush ?? Brush("MimiMutedBrush");
            foreach (var ray in spinner.Children.OfType<Rectangle>()) ray.Fill = ink;
            current.Foreground = ink;
            incoming.Foreground = ink;
            if (ReadLocalValue(FontSizeProperty) is double size)
            {
                current.FontSize = size;
                incoming.FontSize = size;
            }
            ready = true;
            shown = current.Text;
            Update();
            if (target != shown) BeginSwap();
        };
        Unloaded += (_, _) =>
        {
            ready = false;
            swapping = false;
            StopWaiting();
        };
    }

    /// <summary>The phase's words.</summary>
    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>Something is still going on: the spinner turns and the label shimmers.</summary>
    public bool Waiting
    {
        get => (bool)GetValue(WaitingProperty);
        set => SetValue(WaitingProperty, value);
    }

    /// <summary>The thinking stretch is over: the spinner becomes a check.</summary>
    public bool Done
    {
        get => (bool)GetValue(DoneProperty);
        set => SetValue(DoneProperty, value);
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    // ---------- the state: spinner or check, turning and shimmering only while waiting ----------

    private void Update()
    {
        var done = Done;
        check.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
        spinner.Visibility = done ? Visibility.Collapsed : Visibility.Visible;
        if (done)
        {
            StopWaiting();
            PopCheck();
        }
        else if (Waiting && ready)
        {
            StartWaiting();
        }
        else
        {
            StopWaiting();
        }
    }

    private void StartWaiting()
    {
        if (!Motion.Micro) return;
        if (!spinning)
        {
            spinning = true;
            var visual = ElementCompositionPreview.GetElementVisual(spinner);
            visual.CenterPoint = new Vector3((float)IconSize / 2, (float)IconSize / 2, 0);
            var turn = visual.Compositor.CreateScalarKeyFrameAnimation();
            turn.InsertKeyFrame(0, 0);
            turn.InsertKeyFrame(1, 360);
            turn.Duration = MotionTokens.Spin;
            turn.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("RotationAngleInDegrees", turn);
        }
        if (!shimmering)
        {
            shimmering = true;
            var label = ElementCompositionPreview.GetElementVisual(labelHost);
            var sweep = label.Compositor.CreateScalarKeyFrameAnimation();
            sweep.InsertKeyFrame(0, 1);
            sweep.InsertKeyFrame(0.5f, MotionTokens.ShimmerOpacity);
            sweep.InsertKeyFrame(1, 1);
            sweep.Duration = MotionTokens.Shimmer;
            sweep.IterationBehavior = AnimationIterationBehavior.Forever;
            label.StartAnimation("Opacity", sweep);
        }
    }

    private void StopWaiting()
    {
        if (spinning)
        {
            var visual = ElementCompositionPreview.GetElementVisual(spinner);
            visual.StopAnimation("RotationAngleInDegrees");
            visual.RotationAngleInDegrees = 0;
            spinning = false;
        }
        if (shimmering)
        {
            var label = ElementCompositionPreview.GetElementVisual(labelHost);
            label.StopAnimation("Opacity");
            label.Opacity = 1;
            shimmering = false;
        }
    }

    private void PopCheck()
    {
        if (!Motion.Micro)
        {
            check.Opacity = 1;
            return;
        }
        var visual = ElementCompositionPreview.GetElementVisual(check);
        visual.CenterPoint = new Vector3((float)IconSize / 2, (float)IconSize / 2, 0);
        var pop = visual.Compositor.CreateSpringVector3Animation();
        pop.Period = MotionTokens.Period(MotionTokens.CheckStiffness);
        pop.DampingRatio = MotionTokens.CheckDamping;
        pop.InitialValue = new Vector3(MotionTokens.CheckFrom);
        pop.FinalValue = Vector3.One;
        visual.StartAnimation("Scale", pop);
    }

    // ---------- the words: the old phase leaves upward while the new one arrives from below ----------

    private void OnText(string value)
    {
        AutomationProperties.SetName(this, value);
        target = value;
        if (!ready || !Motion.Micro)
        {
            shown = value;
            current.Text = value;
            incoming.Visibility = Visibility.Collapsed;
            return;
        }
        if (value == shown || swapping) return;
        BeginSwap();
    }

    private void BeginSwap()
    {
        if (!ready || target == shown) return;
        swapping = true;
        incoming.Text = target;
        incoming.Visibility = Visibility.Visible;
        ElementCompositionPreview.SetIsTranslationEnabled(current, true);
        ElementCompositionPreview.SetIsTranslationEnabled(incoming, true);
        var currentVisual = ElementCompositionPreview.GetElementVisual(current);
        var incomingVisual = ElementCompositionPreview.GetElementVisual(incoming);
        var compositor = currentVisual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0f), new Vector2(0.2f, 1f));
        var run = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        currentVisual.StartAnimation("Translation.Y", Slide(compositor, 0, -MotionTokens.LabelSlide, ease));
        currentVisual.StartAnimation("Opacity", Slide(compositor, 1, 0, ease));
        incomingVisual.StartAnimation("Translation.Y", Slide(compositor, MotionTokens.LabelSlide, 0, ease));
        incomingVisual.StartAnimation("Opacity", Slide(compositor, 0, 1, ease));
        run.End();
        run.Completed += (_, _) => DispatcherQueue.TryEnqueue(FinishSwap);
        batch = run;
    }

    private static ScalarKeyFrameAnimation Slide(Compositor compositor, float from, float to, CompositionEasingFunction ease)
    {
        var animation = compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(0, from);
        animation.InsertKeyFrame(1, to, ease);
        animation.Duration = MotionTokens.LabelSwap;
        return animation;
    }

    private void FinishSwap()
    {
        if (batch is null) return;
        batch = null;
        if (!ready || !swapping) return;
        shown = incoming.Text;
        current.Text = shown;
        Reset();
        incoming.Visibility = Visibility.Collapsed;
        swapping = false;
        if (target != shown) BeginSwap();
    }

    /// <summary>Puts both text blocks back where the layout expects them (opacity 1, no offset).</summary>
    private void Reset()
    {
        var currentVisual = ElementCompositionPreview.GetElementVisual(current);
        currentVisual.StopAnimation("Translation.Y");
        currentVisual.StopAnimation("Opacity");
        currentVisual.Properties.InsertVector3("Translation", Vector3.Zero);
        currentVisual.Opacity = 1;
        var incomingVisual = ElementCompositionPreview.GetElementVisual(incoming);
        incomingVisual.StopAnimation("Translation.Y");
        incomingVisual.StopAnimation("Opacity");
        incomingVisual.Properties.InsertVector3("Translation", Vector3.Zero);
        incomingVisual.Opacity = 1;
    }
}
