using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Mimi.App.Services;
using Mimi.Core.Desktop;

namespace Mimi.App.Controls;

/// <summary>
/// The stage behind a chat, visual-novel style (feature-stage.js + feature-backgrounds.js): the backdrop, then
/// the character â€” a 2D picture picked by the newest emoji, or the agent's 3D VRM model â€” placed by the chat's
/// own size/slide. The chat's messages sit on top of it.
/// </summary>
internal sealed partial class StageView : Grid
{
    private readonly Border fill = new();
    private readonly Image backdrop = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid figureBox = new();
    private readonly Grid zoomBox = new() { RenderTransformOrigin = new Windows.Foundation.Point(0.5, 1) };
    private readonly ScaleTransform zoomScale = new();
    private readonly Grid breath = new() { RenderTransformOrigin = new Windows.Foundation.Point(0.5, 1) };
    private readonly Image figure = new() { Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
    // Stand-in for an agent with no picture of its own: without it the solo screen is an empty gradient.
    private readonly OrnamentView orb = new() { Kind = OrnamentKind.Orb, Width = 190, Height = 190, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 110), Opacity = 0.9 };
    private readonly Border shade = new() { IsHitTestVisible = false };
    private readonly VrmView vrm;
    private readonly Images images;
    private readonly HashSet<string> broken = [];
    private readonly RectangleGeometry clipRect = new();
    private Visual? breathVisual;
    private bool breathRunning;
    private bool windowShowing = true;
    private string shownBackdrop = "";
    private string shownFigure = "";
    private int shownFigureBucket;
    private string wantedFigure = "";
    private string agent = "";
    private ChatLook look = new();

    public StageView(Images images, Func<Mimi.Core.Net.MimiApi> api, string cache)
    {
        this.images = images;
        vrm = new VrmView(api, Path.Combine(cache, "models")) { Visibility = Visibility.Collapsed };
        IsHitTestVisible = false;
        ApplyTransitions();
        // The web's slow breath (fig-breathe, 5.5 s): the 2D figure stretches from its feet, on its
        // own holder (an OpacityTransition on the picture rules out a transform origin on it). WP4 S3:
        // a Composition animation now â€” the old dependent DoubleAnimation re-read the whole stage on
        // the UI thread every frame (~100 Hz) even when nothing changed, and kept going covered.
        Loaded += (_, _) => RefreshBreath();
        Unloaded += (_, _) => StopBreath();
        GraphicsSettings.Changed += OnGraphicsChanged;
        zoomBox.RenderTransform = zoomScale;
        breath.Children.Add(orb);
        breath.Children.Add(figure);
        zoomBox.Children.Add(breath);
        figureBox.Children.Add(zoomBox);
        figureBox.Children.Add(vrm);
        Children.Add(fill);
        Children.Add(backdrop);
        Children.Add(figureBox);
        // A soft fade at the bottom so the newest messages read over the character (.stage .fade).
        Children.Add(shade);
        vrm.StateChanged += () => DispatcherQueue.TryEnqueue(() => Place());
        SizeChanged += (_, _) =>
        {
            // A character scaled up to 10Ã— must not draw over the rest of the window. One geometry,
            // its rect updated (WP4 S4: a fresh RectangleGeometry on every SizeChanged was pure churn).
            if (ActualWidth > 0 && ActualHeight > 0)
            {
                clipRect.Rect = new Windows.Foundation.Rect(0, 0, ActualWidth, ActualHeight);
                Clip = clipRect;
            }
            if (breathVisual is not null) breathVisual.CenterPoint = BreathCenter();
            Place();
        };
        Theme.Changed += PaintShade;
        PaintShade();
    }

    /// <summary>Whether a backdrop or a character is showing (the chat's bubbles turn to glass over it).</summary>
    public bool HasSomething { get; private set; }

    /// <summary>The chat is the full-window character screen: the figure is taller and the fade is the web's .solo one.</summary>
    public bool Solo
    {
        get => solo;
        set
        {
            if (solo == value) return;
            solo = value;
            PaintShade();
            Place();
        }
    }

    private bool solo;
    private bool wasThreeD;

    public event Action? Changed;

    /// <summary>The 3D model is on screen (the chat's placement sliders are the camera's then, not the picture's).</summary>
    public bool ThreeD => vrm.State == "ready" && vrm.Visibility == Visibility.Visible;

    /// <summary>The stage switched between the 3D model and a 2D picture.</summary>
    public event Action? ThreeDChanged;

    private void PaintShade()
    {
        if (solo)
        {
            var fade = Theme.ColorOf("SoloFade");
            shade.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0, fade.R, fade.G, fade.B), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(56, fade.R, fade.G, fade.B), Offset = 0.5 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(153, fade.R, fade.G, fade.B), Offset = 1 },
                },
            };
            return;
        }
        var bg = Theme.ColorOf("Bg");
        shade.Background = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = Windows.UI.Color.FromArgb(0, bg.R, bg.G, bg.B), Offset = 0.55 },
                new GradientStop { Color = Windows.UI.Color.FromArgb(200, bg.R, bg.G, bg.B), Offset = 1 },
            },
        };
    }

    /// <summary>The fades play only when the graphics page allows WinUI animations (WP4).</summary>
    private void ApplyTransitions()
    {
        var on = GraphicsSettings.Current.WinUiAnimations;
        backdrop.OpacityTransition = on ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(600) } : null;
        figure.OpacityTransition = on ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(420) } : null;
    }

    private void OnGraphicsChanged()
    {
        ApplyTransitions();
        // The depth of the breath depends on the level, so it starts again.
        StopBreath();
        RefreshBreath();
        vrm.SetGraphics();
        vrm.SetWindowShowing(windowShowing);
    }

    /// <summary>The window can actually be seen (active, not minimised/covered, chat page current): the breath and the 3D view follow it (WP4 S3).</summary>
    internal void SetShowing(bool showing)
    {
        windowShowing = showing;
        RefreshBreath();
        vrm.SetWindowShowing(showing);
    }

    private Vector3 BreathCenter() => new((float)Math.Max(0, breath.ActualWidth) / 2, (float)Math.Max(0, breath.ActualHeight), 0);

    private void RefreshBreath()
    {
        // The orb stands in for a character that has no picture yet, so it breathes too.
        var want = GraphicsSettings.Current.MovingBackground && windowShowing && IsLoaded && (HasSomething || orb.Visibility == Visibility.Visible);
        if (want && !breathRunning) StartBreath();
        else if (!want && breathRunning) StopBreath();
    }

    private void StartBreath()
    {
        if (breathVisual is null)
        {
            if (breath.XamlRoot is null) return;
            breathVisual = ElementCompositionPreview.GetElementVisual(breath);
            breathVisual.CenterPoint = BreathCenter();
        }
        // A compositor animation, not a UI-thread timer: the breath runs at the display's own
        // rate (the old 5 Hz steps read as a stutter) and costs no UI-thread work. It stops
        // with the window hidden, so an idle tray app pays nothing.
        var compositor = breathVisual.Compositor;
        var animation = compositor.CreateVector3KeyFrameAnimation();
        animation.Duration = TimeSpan.FromSeconds(5.5);
        animation.IterationBehavior = AnimationIterationBehavior.Forever;
        const int steps = 36;
        var deep = Motion.Rich;
        for (var i = 0; i <= steps; i++)
        {
            var progress = (float)i / steps;
            var breathIn = 0.5 - 0.5 * Math.Cos(2 * Math.PI * progress);
            var scaleY = (float)(1 + (deep ? 0.014 : 0.009) * breathIn);
            var scaleX = (float)(1 + (deep ? 0.004 : 0) * breathIn);
            animation.InsertKeyFrame(progress, new Vector3(scaleX, scaleY, 1));
        }
        breathVisual.StartAnimation("Scale", animation);
        breathRunning = true;
    }

    private void StopBreath()
    {
        if (breathVisual is not null && breathRunning)
        {
            breathVisual.StopAnimation("Scale");
            breathVisual.Scale = Vector3.One;
        }
        breathRunning = false;
    }

    private double RasterScale() => XamlRoot?.RasterizationScale ?? 1.0;

    /// <summary>Decoded size for the figure: enough for how it is shown (full height, up to the stage width),
    /// including the chat's zoom (a 2.7x-zoomed character was decoded at 1x and looked blurry), no more (WP4 S1).</summary>
    private (int Width, int Height) FigurePx()
    {
        var scale = RasterScale();
        var zoom = Math.Min(3, Math.Clamp(look.Zoom, 0.1, 10));
        var width = (int)Math.Ceiling(Math.Max(ActualWidth, ActualHeight * 2.0 / 3) * scale * zoom);
        var height = (int)Math.Ceiling(Math.Max(ActualHeight, 1) * scale * zoom);
        return (Math.Max(1, width), height);
    }

    /// <summary>Decoded size for a picture that fills the stage (WP4 S1).</summary>
    private (int Width, int Height) BackdropPx()
    {
        var scale = RasterScale();
        return (Math.Max(1, (int)Math.Ceiling(Math.Max(ActualWidth, 1) * scale)), Math.Max(1, (int)Math.Ceiling(Math.Max(ActualHeight, 1) * scale)));
    }

    /// <summary>A local picture decoded at the size it is shown (WP4 S1). One side only, so the aspect stays.</summary>
    private static BitmapImage LocalPicture(string file, int widthPx, int heightPx)
    {
        var bitmap = new BitmapImage();
        if (widthPx > 0) bitmap.DecodePixelWidth = Mimi.Core.Net.ImageRequest.Bucket(widthPx);
        else if (heightPx > 0) bitmap.DecodePixelHeight = Mimi.Core.Net.ImageRequest.Bucket(heightPx);
        bitmap.UriSource = new Uri(file);
        return bitmap;
    }

    /// <summary>Shows what the chat asks for: <paramref name="agentName"/> null = a group (no character).</summary>
    public async void Update(StageData data, ChatLook look, bool characterOn, string? agentName, string? mood)
    {
        this.look = look;
        if (agentName != agent)
        {
            broken.Clear();
            shownFigure = "";
            shownFigureBucket = 0;
            figure.Source = null;
            agent = agentName ?? "";
        }
        // The backdrop.
        var target = data.Backdrop(look, agentName);
        if ((target?.Key ?? "") != shownBackdrop)
        {
            shownBackdrop = target?.Key ?? "";
            await ShowBackdrop(target);
        }
        // The character: 3D when the agent is a VRM and the model loads, else the best picture that loads.
        var model = characterOn && agentName is not null ? data.ModelPath(agentName) : null;
        if (model is not null)
        {
            vrm.Show(model);
            vrm.Motions(data.Motions(agentName!), data.IdleMotion(agentName!));
            vrm.Mood(mood);
        }
        else vrm.Hide();
        if (!characterOn || agentName is null)
        {
            figure.Opacity = 0;
            wantedFigure = "";
            shownFigure = "";
        }
        else if (model is null || vrm.State != "ready")
        {
            var pick = data.Candidates(agentName, mood).FirstOrDefault(item => !broken.Contains(item.Path));
            var (figureWidth, figureHeight) = FigurePx();
            var bucket = Mimi.Core.Net.ImageRequest.Bucket(figureWidth);
            // Also when only the zoom changed: the same picture shown larger needs a larger decode.
            if (pick is not null && (pick.Path != shownFigure || bucket != shownFigureBucket) && pick.Path != wantedFigure)
            {
                wantedFigure = pick.Path;
                var bitmap = await images.Get(pick.Path, figureWidth, figureHeight);
                if (wantedFigure != pick.Path) return;
                wantedFigure = "";
                if (bitmap is null)
                {
                    broken.Add(pick.Path);
                    Update(data, look, characterOn, agentName, mood);
                    return;
                }
                figure.Opacity = 0;
                figure.Source = bitmap;
                shownFigure = pick.Path;
                shownFigureBucket = bucket;
                figure.Opacity = 1;
            }
            else if (pick is null && shownFigure.Length == 0) figure.Opacity = 0;
        }
        Place();
    }

    private async Task ShowBackdrop(BackdropTarget? target)
    {
        fill.Background = null;
        backdrop.Opacity = 0;
        if (target is null) return;
        if (target.Color is { } color && Theme.Parse(color) is { } solid)
        {
            fill.Background = new SolidColorBrush(solid);
            return;
        }
        if (target.From is { } from && Theme.Parse(from) is { } start && Theme.Parse(target.To) is { } end)
        {
            var radians = (target.Angle - 90) * Math.PI / 180;
            fill.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5 - Math.Cos(radians) / 2, 0.5 - Math.Sin(radians) / 2),
                EndPoint = new Windows.Foundation.Point(0.5 + Math.Cos(radians) / 2, 0.5 + Math.Sin(radians) / 2),
                GradientStops = { new GradientStop { Color = start, Offset = 0 }, new GradientStop { Color = end, Offset = 1 } },
            };
            return;
        }
        var (backdropWidth, backdropHeight) = BackdropPx();
        BitmapImage? image = target.File is { } file ? LocalPicture(file, backdropWidth, backdropHeight) : target.Path is { } path ? await images.Get(path, backdropWidth, backdropHeight) : null;
        if (image is null || shownBackdrop != target.Key) return;
        backdrop.Source = image;
        backdrop.Opacity = 1;
    }

    /// <summary>The character's size and slide (the chat's own placement), and whether anything shows.</summary>
    private void Place()
    {
        var height = ActualHeight;
        // The picture keeps the web's 94% of the stage; the chat's size is a scale from the feet,
        // not a taller layout box (a taller image was held back by the window width).
        figure.Height = Math.Max(20, height * (solo ? 0.94 : 0.92));
        zoomScale.ScaleX = zoomScale.ScaleY = Math.Clamp(look.Zoom, 0.1, 10);
        // On the holder: the picture itself has an opacity transition, which rules out a render transform on it.
        figureBox.RenderTransform = new TranslateTransform { X = look.X / 100 * ActualWidth, Y = -look.Y / 100 * height };
        // The 3D camera has its own turn, tilt, zoom and slide (the web keeps 2D and 3D placement apart).
        vrm.View(look.CameraZoom, look.CameraX, look.CameraY, look.CameraYaw, look.CameraPitch);
        var threeD = ThreeD;
        if (threeD != wasThreeD)
        {
            wasThreeD = threeD;
            ThreeDChanged?.Invoke();
        }
        figure.Visibility = threeD ? Visibility.Collapsed : Visibility.Visible;
        orb.Visibility = solo && !threeD && figure.Source is null ? Visibility.Visible : Visibility.Collapsed;
        // .solo .fade is the bottom 62% only.
        shade.VerticalAlignment = solo ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        shade.Height = solo ? Math.Max(0, height * 0.62) : double.NaN;
        var something = shownBackdrop.Length > 0 || threeD || (figure.Opacity > 0 && figure.Source is not null);
        shade.Visibility = something ? Visibility.Visible : Visibility.Collapsed;
        if (something != HasSomething)
        {
            HasSomething = something;
            Changed?.Invoke();
        }
        RefreshBreath();
    }

    /// <summary>A reply is streaming in: the 3D character moves its mouth.</summary>
    public void Talk() => vrm.Talk();
}

