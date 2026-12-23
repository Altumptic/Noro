using Avalonia.Controls;
using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QRCoder;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Amounts;
using Umbrella.Wallet.Core.Seed;
using Umbrella.Wallet.Core.Utxo;
using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>The local address book on the Send screen.</summary>
public partial class MainViewModel
{
    // --- Local address book (§4): reuse saved destinations instead of re-pasting. Public addresses
    // only, stored on this device. ---
    private readonly List<AddressBookEntry> _addressBookAll = new();
    /// <summary>Saved destinations for the asset currently selected in Send.</summary>
    public ObservableCollection<AddressBookEntry> SendAddressBook { get; } = [];
    public bool HasSendAddressBook => SendAddressBook.Count > 0;
    [ObservableProperty] private string _sendAddressLabel = string.Empty;

    /// <summary>
    /// Reads the saved Send destinations. Needs the seed because the book is encrypted under a key
    /// derived from it — which is also why this runs on unlock rather than at start-up. A locked
    /// wallet shows no saved addresses at all, which is the correct answer rather than a limitation.
    /// </summary>
    private void LoadAddressBook()
    {
        _addressBookAll.Clear();
        if (_unlockedMnemonic is not null)
            _addressBookAll.AddRange(_addressBook.Load(_unlockedMnemonic));
        RebuildSendAddressBook();
    }

    /// <summary>Persists the book, sealed under the seed. Silently does nothing while locked — there
    /// is no key to seal it with, and writing it in the clear is what this replaced.</summary>
    private void SaveAddressBook()
    {
        if (_unlockedMnemonic is null) return;
        _addressBook.Save(_unlockedMnemonic, _addressBookAll);
    }

    private void RebuildSendAddressBook()
    {
        SendAddressBook.Clear();
        var sym = SelectedSendAsset?.Symbol;
        if (!string.IsNullOrEmpty(sym))
            foreach (var e in _addressBookAll.Where(e =>
                         string.Equals(e.Chain, sym, StringComparison.OrdinalIgnoreCase)))
                SendAddressBook.Add(e);
        OnPropertyChanged(nameof(HasSendAddressBook));
    }

    /// <summary>Saves the current destination for reuse. Auto-labels with the shortened address when no
    /// label is given; a repeat address just updates its label rather than duplicating.</summary>
    [RelayCommand]
    private void SaveSendAddress()
    {
        var addr = SendTo?.Trim() ?? string.Empty;
        var sym = SelectedSendAsset?.Symbol;
        if (addr.Length == 0 || string.IsNullOrEmpty(sym)) { SendError = Loc.Instance["send.errDestFirst"]; return; }

        var label = string.IsNullOrWhiteSpace(SendAddressLabel) ? Shorten(addr) : SendAddressLabel.Trim();
        _addressBookAll.RemoveAll(e =>
            string.Equals(e.Address, addr, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(e.Chain, sym, StringComparison.OrdinalIgnoreCase));
        _addressBookAll.Add(new AddressBookEntry(label, addr, sym));
        SaveAddressBook();
        SendAddressLabel = string.Empty;
        RebuildSendAddressBook();
        ShowToast(Loc.Instance["send.addrSavedOk"], isError: false);
    }

    [RelayCommand]
    private void UseSendAddress(AddressBookEntry? entry)
    {
        if (entry is null) return;
        SendTo = entry.Address; // triggers validation + clears any stale quote
    }

    [RelayCommand]
    private void RemoveSendAddress(AddressBookEntry? entry)
    {
        if (entry is null) return;
        _addressBookAll.RemoveAll(e =>
            string.Equals(e.Address, entry.Address, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(e.Chain, entry.Chain, StringComparison.OrdinalIgnoreCase));
        SaveAddressBook();
        RebuildSendAddressBook();
    }
}
