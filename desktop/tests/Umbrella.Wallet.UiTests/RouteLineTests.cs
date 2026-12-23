using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.Controls;
using Umbrella.Wallet.App.Views;
using Umbrella.Wallet.Infrastructure.Network;
using Xunit;

namespace Umbrella.Wallet.UiTests;

/// <summary>The line under an action says what the send gate would answer, from the same state (roadmap Q.4).</summary>
public sealed class RouteLineTests
{
    [AvaloniaFact]
    public void The_line_on_Send_shows_the_refusal_of_the_gate_and_Receive_does_not()
    {
        var vm = RenderedScreensTests.OpenWallet();
        var (tor, killSwitch, proxy) = (vm.TorEnabled, vm.TorOnly, PublicHttp.ActiveProxy);
        var window = new MainWindow { DataContext = vm, Width = 1320, Height = 900 };
        window.Show();
        try
        {
            vm.ActiveSection = "Send";
            RenderedScreensTests.Pump();
            Assert.Equal(vm.ShowSendClearnetNote, proxy is null && !tor && !killSwitch && !vm.CustomProxyEnabled);

            // Tor asked for, nothing connected: the payment would be refused, so the line says so.
            vm.TorEnabled = true;
            RenderedScreensTests.Pump();
            var refusals = new[] { Loc.Instance["gate.torNotConnected"], Loc.Instance["gate.killNoProxy"] };
            Assert.Contains(vm.ConnectionSendNote, refusals);
            Assert.False(vm.ShowSendClearnetNote);
            Assert.Contains(vm.ConnectionSendNote, Shown(window));

            vm.ActiveSection = "Receive";
            RenderedScreensTests.Pump();
            Assert.DoesNotContain(vm.ConnectionSendNote, Shown(window));
        }
        finally
        {
            vm.TorEnabled = tor;
            window.Close();
        }
    }

    private static List<string?> Shown(Window window) => window.GetVisualDescendants().OfType<RouteLine>()
        .Where(l => l.IsEffectivelyVisible).SelectMany(l => l.GetVisualDescendants().OfType<TextBlock>())
        .Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
}
