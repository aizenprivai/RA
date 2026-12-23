using System;
using System.Numerics;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Hosting;

namespace XenonStudio.Xbox.Services
{
    /// <summary>
    /// Lightweight GPU-driven micro-animations using Windows.UI.Composition
    /// (UWP 10.0.17763+ compatible — avoids WinUI 3 Microsoft.UI.Composition and 1903-only ThemeShadow).
    /// Respects ReducedMotion and degrades silently on restricted hosts.
    /// </summary>
    public static class CompositionEffects
    {
        public static void AnimateEntrance(
            UIElement element,
            bool reducedMotion,
            float offsetY = 8f,
            int durationMs = 170)
        {
            if (element == null) return;
            try
            {
                if (reducedMotion || durationMs <= 0)
                {
                    Visual staticVisual = ElementCompositionPreview.GetElementVisual(element);
                    staticVisual.Opacity = 1f;
                    ElementCompositionPreview.SetIsTranslationEnabled(element, true);
                    staticVisual.Properties.InsertVector3("Translation", Vector3.Zero);
                    return;
                }

                ElementCompositionPreview.SetIsTranslationEnabled(element, true);
                Visual visual = ElementCompositionPreview.GetElementVisual(element);
                Compositor compositor = visual.Compositor;

                CubicBezierEasingFunction ease = compositor.CreateCubicBezierEasingFunction(
                    new Vector2(0.16f, 1f),
                    new Vector2(0.3f, 1f));
                TimeSpan duration = TimeSpan.FromMilliseconds(durationMs);

                ScalarKeyFrameAnimation opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                opacityAnim.InsertKeyFrame(0f, 0f);
                opacityAnim.InsertKeyFrame(1f, 1f, ease);
                opacityAnim.Duration = duration;

                Vector3KeyFrameAnimation translateAnim = compositor.CreateVector3KeyFrameAnimation();
                translateAnim.InsertKeyFrame(0f, new Vector3(0f, offsetY, 0f));
                translateAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
                translateAnim.Duration = duration;

                visual.StartAnimation("Opacity", opacityAnim);
                visual.StartAnimation("Translation", translateAnim);
            }
            catch
            {
                // Composition failure must never block UI navigation or rendering.
            }
        }

        public static void AnimateLaunchReveal(
            UIElement emblem,
            UIElement wordmark,
            UIElement subtitle,
            bool reducedMotion)
        {
            if (reducedMotion) return;
            try
            {
                if (emblem != null)
                {
                    ElementCompositionPreview.SetIsTranslationEnabled(emblem, true);
                    Visual v = ElementCompositionPreview.GetElementVisual(emblem);
                    Compositor c = v.Compositor;
                    CubicBezierEasingFunction ease = c.CreateCubicBezierEasingFunction(
                        new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));

                    ScalarKeyFrameAnimation op = c.CreateScalarKeyFrameAnimation();
                    op.InsertKeyFrame(0f, 0f);
                    op.InsertKeyFrame(1f, 1f, ease);
                    op.Duration = TimeSpan.FromMilliseconds(420);

                    Vector3KeyFrameAnimation tr = c.CreateVector3KeyFrameAnimation();
                    tr.InsertKeyFrame(0f, new Vector3(0f, 16f, 0f));
                    tr.InsertKeyFrame(1f, Vector3.Zero, ease);
                    tr.Duration = TimeSpan.FromMilliseconds(480);

                    v.StartAnimation("Opacity", op);
                    v.StartAnimation("Translation", tr);
                }

                if (wordmark != null)
                {
                    AnimateEntrance(wordmark, false, 10f, 520);
                }
                if (subtitle != null)
                {
                    AnimateEntrance(subtitle, false, 6f, 640);
                }
            }
            catch
            {
            }
        }

        public static void FadeOut(UIElement element, bool reducedMotion, int durationMs = 260)
        {
            if (element == null) return;
            try
            {
                Visual v = ElementCompositionPreview.GetElementVisual(element);
                if (reducedMotion || durationMs <= 0)
                {
                    v.Opacity = 0f;
                    return;
                }
                Compositor c = v.Compositor;
                ScalarKeyFrameAnimation op = c.CreateScalarKeyFrameAnimation();
                op.InsertKeyFrame(0f, 1f);
                op.InsertKeyFrame(1f, 0f);
                op.Duration = TimeSpan.FromMilliseconds(durationMs);
                v.StartAnimation("Opacity", op);
            }
            catch
            {
            }
        }

        public static void StartPulse(UIElement element, bool reducedMotion, int delayMs = 0)
        {
            if (element == null) return;
            try
            {
                Visual v = ElementCompositionPreview.GetElementVisual(element);
                if (reducedMotion)
                {
                    v.StopAnimation("Opacity");
                    v.Opacity = 1f;
                    return;
                }
                Compositor c = v.Compositor;
                ScalarKeyFrameAnimation pulse = c.CreateScalarKeyFrameAnimation();
                pulse.InsertKeyFrame(0f, 0.28f);
                pulse.InsertKeyFrame(0.5f, 1.0f);
                pulse.InsertKeyFrame(1f, 0.28f);
                pulse.Duration = TimeSpan.FromMilliseconds(1150);
                pulse.DelayTime = TimeSpan.FromMilliseconds(delayMs);
                pulse.IterationBehavior = AnimationIterationBehavior.Forever;
                v.StartAnimation("Opacity", pulse);
            }
            catch
            {
            }
        }

        public static void StopPulse(UIElement element, float restingOpacity = 0.26f)
        {
            if (element == null) return;
            try
            {
                Visual v = ElementCompositionPreview.GetElementVisual(element);
                v.StopAnimation("Opacity");
                v.Opacity = restingOpacity;
            }
            catch
            {
            }
        }
    }
}
