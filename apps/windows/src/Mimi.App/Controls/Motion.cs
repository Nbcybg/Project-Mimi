using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;
using Mimi.Core.Desktop;

namespace Mimi.App.Controls;

/// <summary>
/// The animations of the High graphics level: pages sliding in, cards arriving one after another and
/// lifting under the pointer. All of it runs on the compositor, only when something changes (nothing
/// loops), and does nothing at the other levels.
/// </summary>
internal static class Motion
{
    /// <summary>The side of a pop-up panel that faces the box it opens from: the scale grows from it.</summary>
    public enum PopupSide
    {
        Top,
        Bottom,
        Left,
        Right,
    }

    public static bool Rich => GraphicsSettings.Current is { RichMotion: true, WinUiAnimations: true };

    /// <summary>
    /// The small motions inside a control (the thinking pill's spinner, shimmer and text swap): on
    /// whenever WinUI animations are (Medium and High), whatever Windows' own "animation effects" says.
    /// </summary>
    public static bool Micro => GraphicsSettings.Current.WinUiAnimations;

    /// <summary>When the last tooltip closed: a tooltip opened right after another just appears.</summary>
    private static DateTimeOffset lastTipClosed = DateTimeOffset.MinValue;

    /// <summary>A page that has just come into view.</summary>
    public static void Enter(UIElement view)
    {
        if (!Rich) return;
        ElementCompositionPreview.SetIsTranslationEnabled(view, true);
        var visual = ElementCompositionPreview.GetElementVisual(view);
        var compositor = visual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));
        var slide = compositor.CreateScalarKeyFrameAnimation();
        slide.InsertKeyFrame(0, 40);
        slide.InsertKeyFrame(1, 0, ease);
        slide.Duration = TimeSpan.FromMilliseconds(380);
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, ease);
        fade.Duration = TimeSpan.FromMilliseconds(300);
        visual.StartAnimation("Translation.Y", slide);
        visual.StartAnimation("Opacity", fade);
    }

    /// <summary>The panel's children arrive one after another.</summary>
    public static void Stagger(Panel panel)
    {
        if (!Rich) return;
        panel.ChildrenTransitions = [new EntranceThemeTransition { IsStaggeringEnabled = true, FromVerticalOffset = 36 }];
    }

    /// <summary>A card that grows a little under the pointer.</summary>
    public static void Lift(FrameworkElement card)
    {
        void To(float scale)
        {
            // Back to size even if the level changed while the pointer was over it.
            if (scale != 1 && !Rich) return;
            var visual = ElementCompositionPreview.GetElementVisual(card);
            visual.CenterPoint = new Vector3((float)card.ActualWidth / 2, (float)card.ActualHeight / 2, 0);
            var grow = visual.Compositor.CreateVector3KeyFrameAnimation();
            grow.InsertKeyFrame(1, new Vector3(scale, scale, 1));
            grow.Duration = TimeSpan.FromMilliseconds(160);
            visual.StartAnimation("Scale", grow);
        }
        card.PointerEntered += (_, _) => To(1.035f);
        card.PointerExited += (_, _) => To(1);
        card.PointerCanceled += (_, _) => To(1);
    }

    /// <summary>A permission card that has just come into view: it rises into place and fades in.</summary>
    public static void PermissionIn(FrameworkElement card)
    {
        if (!Micro) return;
        ElementCompositionPreview.SetIsTranslationEnabled(card, true);
        var visual = ElementCompositionPreview.GetElementVisual(card);
        var rise = visual.Compositor.CreateSpringVector3Animation();
        rise.Period = MotionTokens.Period(MotionTokens.PermissionStiffness);
        rise.DampingRatio = MotionTokens.PermissionDamping;
        rise.InitialValue = new Vector3(0, MotionTokens.PermissionRise, 0);
        rise.FinalValue = Vector3.Zero;
        visual.StartAnimation("Translation", rise);
        Fade(visual, 0, 1, MotionTokens.PermissionFade);
    }

    /// <summary>A button of an answer, pressed or let go: it settles a little smaller and back.</summary>
    public static void Press(FrameworkElement target, bool down)
    {
        if (!Micro) return;
        var visual = ElementCompositionPreview.GetElementVisual(target);
        visual.CenterPoint = new Vector3((float)target.ActualWidth / 2, (float)target.ActualHeight / 2, 0);
        var spring = visual.Compositor.CreateSpringVector3Animation();
        spring.Period = MotionTokens.Period(MotionTokens.PressStiffness);
        spring.DampingRatio = MotionTokens.PressDamping;
        spring.FinalValue = down ? new Vector3(MotionTokens.PressScale) : Vector3.One;
        visual.StartAnimation("Scale", spring);
    }

    /// <summary>The buttons of an answered card leave.</summary>
    public static void FadeOut(UIElement element)
    {
        if (!Micro) return;
        Fade(ElementCompositionPreview.GetElementVisual(element), 1, 0, MotionTokens.AnswerFade);
    }

    /// <summary>The one-line result beside the check or cross fades in.</summary>
    public static void FadeIn(UIElement element)
    {
        if (!Micro) return;
        Fade(ElementCompositionPreview.GetElementVisual(element), 0, 1, MotionTokens.ResultFade);
    }

    /// <summary>The check or cross of an answered card pops in.</summary>
    public static void PopIn(FrameworkElement element)
    {
        if (!Micro) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.CenterPoint = new Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
        var pop = visual.Compositor.CreateSpringVector3Animation();
        pop.Period = MotionTokens.Period(MotionTokens.CheckStiffness);
        pop.DampingRatio = MotionTokens.CheckDamping;
        pop.InitialValue = new Vector3(MotionTokens.CheckFrom);
        pop.FinalValue = Vector3.One;
        visual.StartAnimation("Scale", pop);
    }

    /// <summary>A staged attachment chip that has just been added: it pops in.</summary>
    public static void ChipIn(FrameworkElement chip)
    {
        if (!Micro) return;
        var visual = ElementCompositionPreview.GetElementVisual(chip);
        visual.CenterPoint = new Vector3((float)chip.ActualWidth / 2, (float)chip.ActualHeight / 2, 0);
        var pop = visual.Compositor.CreateSpringVector3Animation();
        pop.Period = MotionTokens.Period(MotionTokens.ChipStiffness);
        pop.DampingRatio = MotionTokens.ChipDamping;
        pop.InitialValue = new Vector3(MotionTokens.ChipFrom);
        pop.FinalValue = Vector3.One;
        visual.StartAnimation("Scale", pop);
        Fade(visual, 0, 1, MotionTokens.ChipFade);
    }

    /// <summary>
    /// A staged chip taken away: it shrinks and fades, the chips after it slide into the gap, and
    /// <paramref name="removed"/> takes it out of the list once it is gone.
    /// </summary>
    public static void ChipOut(FrameworkElement chip, IReadOnlyList<FrameworkElement> after, Action removed)
    {
        if (!Micro)
        {
            removed();
            return;
        }
        var visual = ElementCompositionPreview.GetElementVisual(chip);
        var compositor = visual.Compositor;
        var queue = chip.DispatcherQueue;
        visual.CenterPoint = new Vector3((float)chip.ActualWidth / 2, (float)chip.ActualHeight / 2, 0);
        // The others get their implicit slide before the list changes, so the layout pass moves them smoothly.
        var sliding = after.Select(Slide).ToList();
        var run = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        var shrink = compositor.CreateVector3KeyFrameAnimation();
        shrink.InsertKeyFrame(0, Vector3.One);
        shrink.InsertKeyFrame(1, new Vector3(MotionTokens.ChipLeaveScale));
        shrink.Duration = MotionTokens.ChipLeave;
        visual.StartAnimation("Scale", shrink);
        Fade(visual, 1, 0, MotionTokens.ChipLeave);
        run.End();
        run.Completed += (_, _) => queue.TryEnqueue(() =>
        {
            removed();
            var timer = queue.CreateTimer();
            timer.Interval = MotionTokens.ChipSlide;
            timer.IsRepeating = false;
            timer.Tick += (_, _) =>
            {
                foreach (var other in sliding) other.ImplicitAnimations = null;
            };
            timer.Start();
        });
    }

    /// <summary>One chip's Offset animates whenever layout moves it (the implicit animation of the gap closing).</summary>
    private static Visual Slide(FrameworkElement chip)
    {
        var visual = ElementCompositionPreview.GetElementVisual(chip);
        var slide = visual.Compositor.CreateVector3KeyFrameAnimation();
        slide.InsertExpressionKeyFrame(1, "this.FinalValue");
        slide.Duration = MotionTokens.ChipSlide;
        slide.Target = "Offset"; // an implicit animation without a target throws when the property changes
        var collection = visual.Compositor.CreateImplicitAnimationCollection();
        collection["Offset"] = slide;
        visual.ImplicitAnimations = collection;
        return visual;
    }

    /// <summary>
    /// A pop-up list's panel just opened: it scales up from 0.9 and fades in, growing from the side that
    /// faces the box it opened from (so it looks like it comes out of that box, not out of nowhere).
    /// </summary>
    public static void PopupIn(FrameworkElement panel, PopupSide side)
    {
        if (!Micro) return;
        var visual = ElementCompositionPreview.GetElementVisual(panel);
        var compositor = visual.Compositor;

        void Place()
        {
            var width = (float)panel.ActualWidth;
            var height = (float)panel.ActualHeight;
            visual.CenterPoint = side switch
            {
                PopupSide.Top => new Vector3(width / 2, 0, 0),
                PopupSide.Bottom => new Vector3(width / 2, height, 0),
                PopupSide.Left => new Vector3(0, height / 2, 0),
                _ => new Vector3(width, height / 2, 0),
            };
        }

        Place();
        // The first opening has no size yet: the origin is put right as soon as layout gives it one.
        if (panel.ActualWidth <= 0)
        {
            void Measured(object? sender, SizeChangedEventArgs e)
            {
                panel.SizeChanged -= Measured;
                Place();
            }
            panel.SizeChanged += Measured;
        }
        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0, new Vector3(MotionTokens.PopupFrom));
        scale.InsertKeyFrame(1, Vector3.One, PopupEase(compositor));
        scale.Duration = MotionTokens.PopupIn;
        visual.StartAnimation("Scale", scale);
        Fade(visual, 0, 1, MotionTokens.PopupIn);
    }

    /// <summary>
    /// The first rows of a pop-up list: each slides in by 8 px from the panel's facing side and fades in,
    /// one after another, all within about 200 ms. Rows past the eighth just appear (the list is longer than anyone reads).
    /// </summary>
    public static void PopupRows(IReadOnlyList<FrameworkElement> rows, PopupSide side)
    {
        if (!Micro) return;
        var offset = side switch
        {
            PopupSide.Top => new Vector3(0, -MotionTokens.PopupRowSlide, 0),
            PopupSide.Bottom => new Vector3(0, MotionTokens.PopupRowSlide, 0),
            PopupSide.Left => new Vector3(-MotionTokens.PopupRowSlide, 0, 0),
            _ => new Vector3(MotionTokens.PopupRowSlide, 0, 0),
        };
        var count = Math.Min(rows.Count, MotionTokens.PopupRows);
        for (var i = 0; i < count; i++)
        {
            var row = rows[i];
            ElementCompositionPreview.SetIsTranslationEnabled(row, true);
            var visual = ElementCompositionPreview.GetElementVisual(row);
            var compositor = visual.Compositor;
            var delay = TimeSpan.FromMilliseconds(i * MotionTokens.PopupRowStep.TotalMilliseconds);
            var slide = compositor.CreateVector3KeyFrameAnimation();
            slide.InsertKeyFrame(0, offset);
            slide.InsertKeyFrame(1, Vector3.Zero, PopupEase(compositor));
            slide.Duration = MotionTokens.PopupRowIn;
            slide.DelayTime = delay;
            // Waiting for its turn, a row already is where it starts: else it shows, vanishes, then fades in.
            slide.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            visual.StartAnimation("Translation", slide);
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(1, 1);
            fade.Duration = MotionTokens.PopupRowIn;
            fade.DelayTime = delay;
            fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            visual.StartAnimation("Opacity", fade);
        }
    }

    /// <summary>A pop-up list closing: it fades away in 120 ms, then <paramref name="done"/> hides it.</summary>
    public static void PopupOut(FrameworkElement panel, Action done)
    {
        if (!Micro)
        {
            done();
            return;
        }
        var visual = ElementCompositionPreview.GetElementVisual(panel);
        var queue = panel.DispatcherQueue;
        var run = visual.Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        Fade(visual, 1, 0, MotionTokens.PopupOut);
        run.End();
        run.Completed += (_, _) => queue.TryEnqueue(() => done());
    }

    /// <summary>
    /// A tooltip opening: it grows from 0.7 to its size on a spring with a slight overshoot, starting
    /// from the side that faces the element it belongs to, and fades in. Opened within
    /// <see cref="MotionTokens.TipEcho"/> of another tooltip closing, it just appears: the pointer is
    /// moving from one hint to the next and a second grow would feel busy.
    /// </summary>
    public static void TipIn(FrameworkElement tip, PopupSide side)
    {
        if (!Micro) return;
        var visual = ElementCompositionPreview.GetElementVisual(tip);
        var compositor = visual.Compositor;

        void Place()
        {
            var width = (float)tip.ActualWidth;
            var height = (float)tip.ActualHeight;
            visual.CenterPoint = side switch
            {
                PopupSide.Top => new Vector3(width / 2, 0, 0),
                PopupSide.Bottom => new Vector3(width / 2, height, 0),
                PopupSide.Left => new Vector3(0, height / 2, 0),
                _ => new Vector3(width, height / 2, 0),
            };
        }

        Place();
        // The first opening has no size yet: the origin is put right as soon as layout gives it one.
        if (tip.ActualWidth <= 0)
        {
            void Measured(object? sender, SizeChangedEventArgs e)
            {
                tip.SizeChanged -= Measured;
                Place();
            }
            tip.SizeChanged += Measured;
        }

        if ((DateTimeOffset.UtcNow - lastTipClosed).TotalMilliseconds < MotionTokens.TipEcho.TotalMilliseconds)
        {
            visual.StopAnimation("Scale");
            visual.StopAnimation("Opacity");
            visual.Scale = Vector3.One;
            visual.Opacity = 1;
            return;
        }
        var grow = compositor.CreateSpringVector3Animation();
        grow.Period = MotionTokens.Period(MotionTokens.TipStiffness);
        grow.DampingRatio = MotionTokens.TipDamping;
        grow.InitialValue = new Vector3(MotionTokens.TipFrom);
        grow.FinalValue = Vector3.One;
        visual.StartAnimation("Scale", grow);
        Fade(visual, 0, 1, MotionTokens.TipFadeIn);
    }

    /// <summary>A tooltip closing: it shrinks back to 0.7 while it fades out, from wherever it is.</summary>
    public static void TipOut(FrameworkElement tip)
    {
        lastTipClosed = DateTimeOffset.UtcNow;
        if (!Micro) return;
        var visual = ElementCompositionPreview.GetElementVisual(tip);
        var shrink = visual.Compositor.CreateVector3KeyFrameAnimation();
        shrink.InsertKeyFrame(1, new Vector3(MotionTokens.TipFrom));
        shrink.Duration = MotionTokens.TipOut;
        visual.StartAnimation("Scale", shrink);
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1, 0);
        fade.Duration = MotionTokens.TipOut;
        visual.StartAnimation("Opacity", fade);
    }

    /// <summary>
    /// An expanding section: its content fades in from 0 and slides 6 px down into place over 200 ms
    /// when it opens, and fades out over 150 ms when it closes. The fade runs implicitly, from wherever
    /// the opacity is, so opening a section again while it is still moving carries on instead of jumping.
    /// </summary>
    public static void Accordion(Expander expander)
    {
        if (!Micro || expander.Content is not UIElement content) return;
        ElementCompositionPreview.SetIsTranslationEnabled(content, true);
        var visual = ElementCompositionPreview.GetElementVisual(content);
        var compositor = visual.Compositor;
        var ease = AccordionEase(compositor);
        var open = compositor.CreateImplicitAnimationCollection();
        open["Opacity"] = ImplicitFade(compositor, MotionTokens.AccordionIn, ease);
        var close = compositor.CreateImplicitAnimationCollection();
        close["Opacity"] = ImplicitFade(compositor, MotionTokens.AccordionOut, null);
        if (!expander.IsExpanded)
        {
            visual.Properties.InsertVector3("Translation", new Vector3(0, -MotionTokens.AccordionSlide, 0));
            visual.Opacity = 0;
        }
        expander.RegisterPropertyChangedCallback(Expander.IsExpandedProperty, (sender, _) =>
        {
            if (sender is not Expander section) return;
            // The level can change while the app runs: then the section simply takes its new state.
            if (!Micro)
            {
                visual.ImplicitAnimations = null;
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
                visual.Opacity = section.IsExpanded ? 1 : 0;
                return;
            }
            if (!section.IsExpanded)
            {
                visual.ImplicitAnimations = close;
                visual.Opacity = 0;
                return;
            }
            visual.ImplicitAnimations = open;
            visual.Opacity = 1;
            var slide = compositor.CreateVector3KeyFrameAnimation();
            slide.InsertKeyFrame(0, new Vector3(0, -MotionTokens.AccordionSlide, 0));
            slide.InsertKeyFrame(1, Vector3.Zero, ease);
            slide.Duration = MotionTokens.AccordionIn;
            visual.StartAnimation("Translation", slide);
        });
    }

    /// <summary>A fade that runs to whatever value is set next, over <paramref name="time"/>.</summary>
    private static ScalarKeyFrameAnimation ImplicitFade(Compositor compositor, TimeSpan time, CompositionEasingFunction? ease)
    {
        var fade = compositor.CreateScalarKeyFrameAnimation();
        if (ease is null) fade.InsertExpressionKeyFrame(1, "this.FinalValue");
        else fade.InsertExpressionKeyFrame(1, "this.FinalValue", ease);
        fade.Duration = time;
        // Without a target the compositor refuses the next Opacity change, and an opened section stays blank.
        fade.Target = "Opacity";
        return fade;
    }

    /// <summary>An element that has just appeared: it fades in from 0 and slides 6 px down into place.</summary>
    public static void Reveal(FrameworkElement element)
    {
        if (!Micro) return;
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var ease = AccordionEase(compositor);
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, ease);
        fade.Duration = MotionTokens.AccordionIn;
        visual.StartAnimation("Opacity", fade);
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0, new Vector3(0, -MotionTokens.AccordionSlide, 0));
        slide.InsertKeyFrame(1, Vector3.Zero, ease);
        slide.Duration = MotionTokens.AccordionIn;
        visual.StartAnimation("Translation", slide);
    }

    /// <summary>The ease of a section opening: cubic-bezier(0.215, 0.61, 0.355, 1), quick then settling.</summary>
    private static CompositionEasingFunction AccordionEase(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(new Vector2(0.215f, 0.61f), new Vector2(0.355f, 1f));

    /// <summary>
    /// A meter's fill moving from one share to another on a spring: its layout is already the new share,
    /// so it is scaled from the old one (below 1 when it grows, above it when it shrinks) back to 1.
    /// </summary>
    public static void Meter(FrameworkElement fill, double from, double to)
    {
        if (!Micro || to <= 0) return;
        var ratio = (float)(from / to);
        if (Math.Abs(ratio - 1) < 0.001) return;
        var visual = ElementCompositionPreview.GetElementVisual(fill);
        // The fill grows out of its left end, not out of its middle.
        visual.CenterPoint = Vector3.Zero;
        var spring = visual.Compositor.CreateSpringScalarAnimation();
        spring.Period = MotionTokens.Period(MotionTokens.UsageStiffness);
        // 35 is just past critical damping for 300: the compositor's scale stops at 1.
        spring.DampingRatio = Math.Min(1f, MotionTokens.UsageDamping);
        spring.InitialValue = ratio;
        spring.FinalValue = 1;
        visual.StartAnimation("Scale.X", spring);
    }

    /// <summary>
    /// A number's text counting from one value to another over the meter's spring time. A short clock of its
    /// own (it stops itself); when the text leaves the screen it stops and leaves the final value.
    /// </summary>
    public static void CountText(TextBlock text, double from, double to, Func<double, string> format)
    {
        if (!Micro || Math.Abs(to - from) < 0.05)
        {
            text.Text = format(to);
            return;
        }
        var started = DateTimeOffset.UtcNow;
        var timer = text.DispatcherQueue.CreateTimer();
        timer.Interval = MotionTokens.CountStep;
        timer.IsRepeating = true;
        text.Text = format(from);
        timer.Tick += (_, _) =>
        {
            var elapsed = (DateTimeOffset.UtcNow - started).TotalMilliseconds;
            if (elapsed >= MotionTokens.UsageSettle.TotalMilliseconds || text.XamlRoot is null)
            {
                timer.Stop();
                text.Text = format(to);
                return;
            }
            var t = elapsed / MotionTokens.UsageSettle.TotalMilliseconds;
            // A spring moves fast at first and slows as it settles: the count follows the same shape.
            var eased = 1 - Math.Pow(1 - t, 3);
            text.Text = format(from + (to - from) * eased);
        };
        timer.Start();
    }

    /// <summary>The ease of the pop-up lists: quick to start, settling at the end.</summary>
    private static CompositionEasingFunction PopupEase(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));

    /// <summary>A plain fade of a visual's opacity.</summary>
    private static void Fade(Visual visual, float from, float to, TimeSpan time)
    {
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, from);
        fade.InsertKeyFrame(1, to);
        fade.Duration = time;
        visual.StartAnimation("Opacity", fade);
    }
}

/// <summary>
/// XAML wiring of <see cref="Motion.Reveal"/>: <c>controls:RevealOnShow.Enabled="True"</c> on an element
/// makes it fade and slide in every time it becomes visible (for the parts of a template that have no
/// code of their own to hook).
/// </summary>
public static class RevealOnShow
{
    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(RevealOnShow), new PropertyMetadata(false, OnEnabled));

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);

    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

    private static void OnEnabled(DependencyObject element, DependencyPropertyChangedEventArgs change)
    {
        if (element is not FrameworkElement target || change.NewValue is not true) return;
        target.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (sender, _) =>
        {
            if (sender is FrameworkElement shown && shown.Visibility == Visibility.Visible) Motion.Reveal(shown);
        });
    }
}

/// <summary>
/// Every duration, spring and distance of the small motions, as named constants: the Rust port reuses
/// the same numbers, so they live in one place instead of in the controls that run them.
/// </summary>
internal static class MotionTokens
{
    /// <summary>One full turn of the waiting spinner.</summary>
    public static readonly TimeSpan Spin = TimeSpan.FromMilliseconds(900);

    /// <summary>One breath of the waiting label's shimmer.</summary>
    public static readonly TimeSpan Shimmer = TimeSpan.FromMilliseconds(1400);

    /// <summary>How faint the shimmer takes the waiting label.</summary>
    public const float ShimmerOpacity = 0.55f;

    /// <summary>How long the old phase text takes to leave while the new one arrives.</summary>
    public static readonly TimeSpan LabelSwap = TimeSpan.FromMilliseconds(200);

    /// <summary>How far the old phase text rises (and the new one starts below it), in pixels.</summary>
    public const float LabelSlide = 6f;

    /// <summary>The check's spring stiffness: a quick pop.</summary>
    public const float CheckStiffness = 400f;

    /// <summary>The check's spring damping as the compositor's ratio: 29 / (2·√400).</summary>
    public const float CheckDamping = 0.725f;

    /// <summary>The size the check springs in from.</summary>
    public const float CheckFrom = 0.4f;

    /// <summary>How far a permission card rises into place, in pixels.</summary>
    public const float PermissionRise = 12f;

    /// <summary>The permission card's spring stiffness.</summary>
    public const float PermissionStiffness = 300f;

    /// <summary>The permission card's spring damping as the compositor's ratio: 30 / (2·√300).</summary>
    public const float PermissionDamping = 0.866f;

    /// <summary>How long the permission card takes to fade in.</summary>
    public static readonly TimeSpan PermissionFade = TimeSpan.FromMilliseconds(220);

    /// <summary>The size an answer button takes while it is pressed.</summary>
    public const float PressScale = 0.97f;

    /// <summary>The pressed button's spring stiffness.</summary>
    public const float PressStiffness = 500f;

    /// <summary>The pressed button's spring damping as the compositor's ratio.</summary>
    public const float PressDamping = 0.8f;

    /// <summary>How long the answered card's buttons take to fade away.</summary>
    public static readonly TimeSpan AnswerFade = TimeSpan.FromMilliseconds(140);

    /// <summary>How long the answered card's one-line result takes to fade in.</summary>
    public static readonly TimeSpan ResultFade = TimeSpan.FromMilliseconds(160);

    /// <summary>The size a new chip springs in from.</summary>
    public const float ChipFrom = 0.85f;

    /// <summary>The new chip's spring stiffness.</summary>
    public const float ChipStiffness = 400f;

    /// <summary>The new chip's spring damping as the compositor's ratio: 29 / (2·√400).</summary>
    public const float ChipDamping = 0.725f;

    /// <summary>How long a new chip takes to fade in.</summary>
    public static readonly TimeSpan ChipFade = TimeSpan.FromMilliseconds(140);

    /// <summary>The size a removed chip shrinks to.</summary>
    public const float ChipLeaveScale = 0.85f;

    /// <summary>How long a removed chip takes to shrink and fade away.</summary>
    public static readonly TimeSpan ChipLeave = TimeSpan.FromMilliseconds(150);

    /// <summary>How long the chips after a removed one take to slide into the gap.</summary>
    public static readonly TimeSpan ChipSlide = TimeSpan.FromMilliseconds(250);

    /// <summary>The size a pop-up list's panel starts from (it grows to its full size).</summary>
    public const float PopupFrom = 0.9f;

    /// <summary>How long a pop-up list's panel takes to scale and fade in.</summary>
    public static readonly TimeSpan PopupIn = TimeSpan.FromMilliseconds(150);

    /// <summary>How long a pop-up list takes to fade away when it closes.</summary>
    public static readonly TimeSpan PopupOut = TimeSpan.FromMilliseconds(120);

    /// <summary>How many rows of a pop-up list arrive one after another (the rest just appear).</summary>
    public const int PopupRows = 8;

    /// <summary>The gap between one arriving row and the next.</summary>
    public static readonly TimeSpan PopupRowStep = TimeSpan.FromMilliseconds(12);

    /// <summary>How far an arriving row slides, in pixels.</summary>
    public const float PopupRowSlide = 8f;

    /// <summary>How long one arriving row takes to slide and fade in.</summary>
    public static readonly TimeSpan PopupRowIn = TimeSpan.FromMilliseconds(120);

    /// <summary>The size a tooltip grows from (and shrinks back to when it closes).</summary>
    public const float TipFrom = 0.7f;

    /// <summary>The tooltip's spring stiffness: a quick grow.</summary>
    public const float TipStiffness = 400f;

    /// <summary>The tooltip's spring damping as the compositor's ratio: 29 / (2·√400), a slight overshoot.</summary>
    public static readonly float TipDamping = 29f / (2f * MathF.Sqrt(400f));

    /// <summary>How long a tooltip takes to fade in while it grows.</summary>
    public static readonly TimeSpan TipFadeIn = TimeSpan.FromMilliseconds(160);

    /// <summary>How long a tooltip takes to shrink and fade away when it closes.</summary>
    public static readonly TimeSpan TipOut = TimeSpan.FromMilliseconds(120);

    /// <summary>A tooltip opened within this time of another closing just appears, without the grow.</summary>
    public static readonly TimeSpan TipEcho = TimeSpan.FromMilliseconds(300);

    /// <summary>How long an opened section takes to fade and slide its content in.</summary>
    public static readonly TimeSpan AccordionIn = TimeSpan.FromMilliseconds(200);

    /// <summary>How long a closed section takes to fade its content out.</summary>
    public static readonly TimeSpan AccordionOut = TimeSpan.FromMilliseconds(150);

    /// <summary>How far above its place a section's content starts, sliding down into it, in pixels.</summary>
    public const float AccordionSlide = 6f;

    /// <summary>The shortest top fade of the character screen's message list, in pixels.</summary>
    public const float ListFadeTopMin = 56f;

    /// <summary>The context meter's spring stiffness.</summary>
    public const float UsageStiffness = 300f;

    /// <summary>The context meter's spring damping as the compositor's ratio: 35 / (2·√300).</summary>
    public static readonly float UsageDamping = 35f / (2f * MathF.Sqrt(300f));

    /// <summary>How long the context meter's spring takes to settle; the percent text counts over it.</summary>
    public static readonly TimeSpan UsageSettle = TimeSpan.FromMilliseconds(280);

    /// <summary>
    /// A spring's period from its stiffness (mass 1): the compositor takes a period, the design notes a
    /// stiffness, so the numbers stay the same as in the notes.
    /// </summary>
    public static TimeSpan Period(float stiffness) => TimeSpan.FromSeconds(2 * Math.PI / Math.Sqrt(stiffness));

    /// <summary>One step of a counting number (about a frame).</summary>
    public static readonly TimeSpan CountStep = TimeSpan.FromMilliseconds(16);
}
