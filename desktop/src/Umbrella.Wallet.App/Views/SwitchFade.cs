using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Styling;

namespace Umbrella.Wallet.App.Views;

/// <summary>The page comes up out of the background once another wallet is on it, so the change is seen.</summary>
internal static class SwitchFade
{
    public static void Run(object? content)
    {
        if (content is not Control control) return;
        var fade = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(260),
            Easing = new CubicEaseOut(),
            Children =
            {
                new KeyFrame { Cue = new Cue(0d), Setters = { new Setter(Visual.OpacityProperty, 0d) } },
                new KeyFrame { Cue = new Cue(1d), Setters = { new Setter(Visual.OpacityProperty, 1d) } },
            },
        };
        _ = fade.RunAsync(control);
    }
}
