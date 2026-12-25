using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Umbrella.Wallet.App.Controls;

/// <summary>The route this wallet's requests take right now, and what that lets others see.</summary>
public partial class RouteLine : UserControl
{
    public static readonly Avalonia.StyledProperty<bool> ForSendProperty =
        Avalonia.AvaloniaProperty.Register<RouteLine, bool>(nameof(ForSend), true);

    /// <summary>False where nothing is signed (Receive): the send gate's answer is left out there.</summary>
    public bool ForSend
    {
        get => GetValue(ForSendProperty);
        set => SetValue(ForSendProperty, value);
    }

    public RouteLine() => AvaloniaXamlLoader.Load(this);
}
