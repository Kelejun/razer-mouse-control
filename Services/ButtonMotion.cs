using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace RazerMouseControl;

/// <summary>Compositor-driven spring hover/press feedback for Button and ToggleButton.</summary>
internal static class ButtonMotion
{
    private static readonly ConditionalWeakTable<ButtonBase, object> Attached = new();

    public static void AttachTree(DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is ButtonBase b) Attach(b);
            AttachTree(c);
        }
    }

    public static void Attach(ButtonBase b)
    {
        if (!Attached.TryAdd(b, new object())) return;

        var visual = ElementCompositionPreview.GetElementVisual(b);
        void Center() => visual.CenterPoint = new Vector3((float)b.ActualWidth / 2f, (float)b.ActualHeight / 2f, 0);
        b.SizeChanged += (_, _) => Center();
        Center();

        bool hovering = false;

        void To(float scale, float damping, int periodMs)
        {
            var spring = visual.Compositor.CreateSpringVector3Animation();
            spring.FinalValue = new Vector3(scale, scale, 1f);
            spring.DampingRatio = damping;
            spring.Period = TimeSpan.FromMilliseconds(periodMs);
            visual.StartAnimation("Scale", spring);
        }

        b.PointerEntered += (_, _) => { hovering = true; To(1.04f, 0.7f, 50); };
        b.PointerExited += (_, _) => { hovering = false; To(1f, 0.8f, 50); };
        b.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => To(0.94f, 0.9f, 30)), true);
        b.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => To(hovering ? 1.04f : 1f, 0.5f, 55)), true);
        b.PointerCanceled += (_, _) => To(1f, 0.8f, 50);
        b.PointerCaptureLost += (_, _) => To(hovering ? 1.04f : 1f, 0.8f, 50);
    }
}
