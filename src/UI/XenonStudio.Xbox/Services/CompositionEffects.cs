using System;
using System.Numerics;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Hosting;

namespace XenonStudio.Xbox.Services
{
    /// <summary>
    /// Lightweight GPU-driven entrance transitions using Windows.UI.Composition
    /// (UWP 10.0.17763+ compatible — avoids WinUI 3 Microsoft.UI.Composition and 1903-only ThemeShadow).
    /// Respects the user's ReducedMotion setting and degrades silently on restricted hosts.
    /// </summary>
    public static class CompositionEffects
    {
        public static void AnimateEntrance(
            UIElement element,
            bool reducedMotion,
            float offsetY = 8f,
            int durationMs = 160)
        {
            if (element == null)
            {
                return;
            }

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
    }
}
