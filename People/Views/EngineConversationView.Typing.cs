using System;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace People.Views;

/// <summary>
/// The typing bubble's view-only part (UX-CHAT-105, D2 test): its three dots rise and brighten one after
/// the other on the compositor, and stand still when Windows animations are off. The bubble is made only
/// while someone types, so nothing runs otherwise. It scrolls into view only when the user is at the
/// newest message already.
/// </summary>
public sealed partial class EngineConversationView
{
    private static readonly TimeSpan DotsCycle = TimeSpan.FromMilliseconds(1200);
    private static readonly TimeSpan DotsStep = TimeSpan.FromMilliseconds(160);

    private void TypingDots_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_uiSettings.AnimationsEnabled || sender is not Panel dots) return;
        for (var i = 0; i < dots.Children.Count; i++)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(dots.Children[i], true);
            var visual = ElementCompositionPreview.GetElementVisual(dots.Children[i]);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(0.6f, 1f));
            var rise = compositor.CreateVector3KeyFrameAnimation();
            rise.InsertKeyFrame(0f, Vector3.Zero);
            rise.InsertKeyFrame(0.2f, new Vector3(0, -3, 0), ease);
            rise.InsertKeyFrame(0.4f, Vector3.Zero, ease);
            rise.InsertKeyFrame(1f, Vector3.Zero);
            var glow = compositor.CreateScalarKeyFrameAnimation();
            glow.InsertKeyFrame(0f, 0.45f);
            glow.InsertKeyFrame(0.2f, 1f, ease);
            glow.InsertKeyFrame(0.4f, 0.45f, ease);
            glow.InsertKeyFrame(1f, 0.45f);
            foreach (var animation in new Microsoft.UI.Composition.KeyFrameAnimation[] { rise, glow })
            {
                animation.Duration = DotsCycle;
                animation.DelayTime = DotsStep * i;
                animation.DelayBehavior = Microsoft.UI.Composition.AnimationDelayBehavior.SetInitialValueBeforeDelay;
                animation.IterationBehavior = Microsoft.UI.Composition.AnimationIterationBehavior.Forever;
            }
            visual.StartAnimation("Translation", rise);
            visual.StartAnimation("Opacity", glow);
        }
    }

    /// <summary>The bubble came or went: at the newest message, the list stays at its end.</summary>
    private void TypingFooter_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height <= e.PreviousSize.Height || !ViewModel.IsAtBottom || _scroller is null) return;
        // After this layout pass, once the list's end includes the bubble.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () => _scroller?.ChangeView(null, _scroller.ScrollableHeight, null, disableAnimation: !_uiSettings.AnimationsEnabled));
    }
}