using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;

namespace RazerMouseControl;

/// <summary>
/// Central motion vocabulary for the app. Everything here runs on the compositor thread where possible
/// (implicit show/hide, entrance stagger, pulse, spin); only brush colour and ProgressBar value use
/// UI-thread storyboards because those properties are not composition-animatable.
/// </summary>
internal static class Motion
{
    private static readonly ConditionalWeakTable<SolidColorBrush, StrongBox<Color>> OwnedBrushes = new();
    private static readonly ConditionalWeakTable<ProgressBar, StrongBox<double>> BarTargets = new();

    private static Compositor CompositorOf(UIElement e) => ElementCompositionPreview.GetElementVisual(e).Compositor;

    /// <summary>Fluent "decelerate" curve used for everything that enters.</summary>
    private static CubicBezierEasingFunction Decelerate(Compositor c) =>
        c.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));

    /// <summary>Fluent "accelerate" curve used for everything that leaves.</summary>
    private static CubicBezierEasingFunction Accelerate(Compositor c) =>
        c.CreateCubicBezierEasingFunction(new Vector2(0.7f, 0f), new Vector2(1f, 0.5f));

    public static void EnableTranslation(UIElement e) => ElementCompositionPreview.SetIsTranslationEnabled(e, true);

    /// <summary>
    /// Makes an element fade + slide in when its Visibility becomes Visible and fade out when it becomes Collapsed.
    /// Layout updates immediately; only the visual is animated.
    /// </summary>
    public static void UseImplicitVisibility(UIElement e, float offsetY = 10f)
    {
        EnableTranslation(e);
        var c = CompositorOf(e);

        var showOpacity = c.CreateScalarKeyFrameAnimation();
        showOpacity.Target = "Opacity";
        showOpacity.InsertKeyFrame(0f, 0f);
        showOpacity.InsertKeyFrame(1f, 1f, Decelerate(c));
        showOpacity.Duration = TimeSpan.FromMilliseconds(260);

        var showSlide = c.CreateVector3KeyFrameAnimation();
        showSlide.Target = "Translation";
        showSlide.InsertKeyFrame(0f, new Vector3(0, offsetY, 0));
        showSlide.InsertKeyFrame(1f, Vector3.Zero, Decelerate(c));
        showSlide.Duration = TimeSpan.FromMilliseconds(300);

        var show = c.CreateAnimationGroup();
        show.Add(showOpacity);
        show.Add(showSlide);

        var hideOpacity = c.CreateScalarKeyFrameAnimation();
        hideOpacity.Target = "Opacity";
        hideOpacity.InsertKeyFrame(0f, 1f);
        hideOpacity.InsertKeyFrame(1f, 0f, Accelerate(c));
        hideOpacity.Duration = TimeSpan.FromMilliseconds(110);

        ElementCompositionPreview.SetImplicitShowAnimation(e, show);
        ElementCompositionPreview.SetImplicitHideAnimation(e, hideOpacity);
    }

    /// <summary>Staggered fade + rise for a set of elements (panel entrance).</summary>
    public static void Entrance(IEnumerable<UIElement> elements, float offsetY = 14f, int staggerMs = 28)
    {
        int i = 0;
        foreach (var e in elements)
        {
            if (e.Visibility != Visibility.Visible) continue;
            EnableTranslation(e);
            var visual = ElementCompositionPreview.GetElementVisual(e);
            var c = visual.Compositor;
            var delay = TimeSpan.FromMilliseconds(i * staggerMs);

            var fade = c.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f, Decelerate(c));
            fade.Duration = TimeSpan.FromMilliseconds(240);
            fade.DelayTime = delay;
            fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            var rise = c.CreateVector3KeyFrameAnimation();
            rise.InsertKeyFrame(0f, new Vector3(0, offsetY, 0));
            rise.InsertKeyFrame(1f, Vector3.Zero, Decelerate(c));
            rise.Duration = TimeSpan.FromMilliseconds(340);
            rise.DelayTime = delay;
            rise.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            visual.StartAnimation("Opacity", fade);
            visual.StartAnimation("Translation", rise);
            i++;
        }
    }

    /// <summary>Slide + fade for a whole content root (used by the OSD).</summary>
    public static void SlideFade(UIElement e, float fromY, float toY, float fromOpacity, float toOpacity, int ms, bool enter)
    {
        EnableTranslation(e);
        var visual = ElementCompositionPreview.GetElementVisual(e);
        var c = visual.Compositor;
        var ease = enter ? Decelerate(c) : Accelerate(c);

        var slide = c.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0f, new Vector3(0, fromY, 0));
        slide.InsertKeyFrame(1f, new Vector3(0, toY, 0), ease);
        slide.Duration = TimeSpan.FromMilliseconds(ms);

        var fade = c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, fromOpacity);
        fade.InsertKeyFrame(1f, toOpacity, ease);
        fade.Duration = TimeSpan.FromMilliseconds(ms);

        visual.StartAnimation("Translation", slide);
        visual.StartAnimation("Opacity", fade);
    }

    /// <summary>Spring "pop" used when a value changes.</summary>
    public static void Pulse(UIElement e, float from = 0.92f)
    {
        var visual = ElementCompositionPreview.GetElementVisual(e);
        var c = visual.Compositor;
        var size = e.ActualSize;
        if (size.X <= 0 || size.Y <= 0) return;
        visual.CenterPoint = new Vector3(size.X / 2f, size.Y / 2f, 0);

        var spring = c.CreateSpringVector3Animation();
        spring.InitialValue = new Vector3(from, from, 1f);
        spring.FinalValue = Vector3.One;
        spring.DampingRatio = 0.55f;
        spring.Period = TimeSpan.FromMilliseconds(45);

        var fade = c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0.45f);
        fade.InsertKeyFrame(1f, 1f, Decelerate(c));
        fade.Duration = TimeSpan.FromMilliseconds(220);

        visual.StartAnimation("Scale", spring);
        visual.StartAnimation("Opacity", fade);
    }

    /// <summary>One full clockwise turn (refresh feedback).</summary>
    public static void Spin(UIElement e, int ms = 650)
    {
        var visual = ElementCompositionPreview.GetElementVisual(e);
        var c = visual.Compositor;
        var size = e.ActualSize;
        visual.CenterPoint = new Vector3(size.X / 2f, size.Y / 2f, 0);

        var spin = c.CreateScalarKeyFrameAnimation();
        spin.InsertKeyFrame(0f, 0f);
        spin.InsertKeyFrame(1f, 360f, c.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(0.2f, 1f)));
        spin.Duration = TimeSpan.FromMilliseconds(ms);
        visual.StartAnimation("RotationAngleInDegrees", spin);
    }

    /// <summary>
    /// Returns a brush owned by the caller that smoothly transitions to <paramref name="target"/>.
    /// Shared (StaticResource) brushes are never mutated; they are replaced by an owned copy once.
    /// </summary>
    public static SolidColorBrush ColorTo(Brush? current, Color target, int ms = 240)
    {
        if (current is SolidColorBrush existing && OwnedBrushes.TryGetValue(existing, out var last))
        {
            if (last.Value == target) return existing;
            last.Value = target;
            Animate(existing, target, ms);
            return existing;
        }

        var seed = current is SolidColorBrush shared ? shared.Color : target;
        var owned = new SolidColorBrush(seed);
        OwnedBrushes.Add(owned, new StrongBox<Color>(target));
        if (seed == target) return owned;
        Animate(owned, target, ms);
        return owned;
    }

    private static void Animate(SolidColorBrush brush, Color target, int ms)
    {
        var animation = new ColorAnimation
        {
            To = target,
            Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, brush);
        Storyboard.SetTargetProperty(animation, "Color");
        var board = new Storyboard();
        board.Children.Add(animation);
        board.Begin();
    }

    /// <summary>Glides a determinate ProgressBar to its new value.</summary>
    public static void ValueTo(ProgressBar bar, double target, int ms = 420)
    {
        var last = BarTargets.GetOrCreateValue(bar);
        if (Math.Abs(last.Value - target) < 0.01 && bar.Tag is "animated") return;
        last.Value = target;
        bar.Tag = "animated";

        var animation = new DoubleAnimation
        {
            To = target,
            Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(animation, bar);
        Storyboard.SetTargetProperty(animation, "Value");
        var board = new Storyboard();
        board.Children.Add(animation);
        board.Begin();
    }
}
