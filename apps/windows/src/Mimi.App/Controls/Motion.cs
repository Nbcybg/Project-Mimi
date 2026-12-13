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
    public static bool Rich => GraphicsSettings.Current is { RichMotion: true, WinUiAnimations: true };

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
}
