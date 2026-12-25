using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Umbrella.Wallet.App.Views;
using Xunit;

namespace Umbrella.Wallet.UiTests;

public sealed class AmountKeypadViewTests
{
    [AvaloniaFact]
    public void The_send_form_has_a_number_pad_in_the_phone_layout_and_its_keys_edit_the_amount()
    {
        var vm = RenderedScreensTests.OpenWallet();
        var wasMobile = vm.MobileMode;
        try
        {
            vm.MobileMode = true;
            var phone = new Window { Width = 390, Height = 844, Content = new MobileShell { DataContext = vm } };
            phone.Show();
            vm.ActiveSection = "Send";
            RenderedScreensTests.Pump();

            var keys = phone.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && b.Command == vm.PressAmountKeyCommand).ToList();
            Assert.Equal(12, keys.Count);

            vm.SendAmount = string.Empty;
            foreach (var k in new[] { "1", ".", "5" }) vm.PressAmountKeyCommand.Execute(k);
            Assert.Equal("1.5", vm.SendAmount);
            vm.PressAmountKeyCommand.Execute("⌫");
            Assert.Equal("1.", vm.SendAmount);

            var dir = Environment.GetEnvironmentVariable("NORO_SHOTS_DIR");
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
                phone.CaptureRenderedFrame()?.Save(Path.Combine(dir, "noro-phone-send-keypad.png"));
            }
            phone.Close();
        }
        finally { vm.MobileMode = wasMobile; }
    }
}
