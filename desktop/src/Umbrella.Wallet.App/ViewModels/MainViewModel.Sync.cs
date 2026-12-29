using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Endpoints = global::Umbrella.Wallet.Core.Safety;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>Contacts, notes and preferences from one device to another (see <see cref="DeviceSync"/>).</summary>
public partial class MainViewModel
{
    [ObservableProperty] private string _syncMessage = string.Empty;
    [ObservableProperty] private string _syncMessageColor = Theming.MutedHex;

    private void SaySync(string text, bool good) =>
        (SyncMessage, SyncMessageColor) = (text, good ? Theming.OkHex : Theming.DangerHex);

    [RelayCommand]
    private async Task ExportSyncAsync()
    {
        if (!IsUnlocked || _unlockedMnemonic is null || PickFileAsync is null) return;
        var path = await PickFileAsync("noro.phobiasync", true, "sync");
        if (path is null || _unlockedMnemonic is null) return;
        try
        {
            await LoadTxNotesAsync();
            var bundle = new SyncBundle(
                DateTimeOffset.UtcNow,
                _addressBookAll.ToList(),
                new Dictionary<string, string>(_txNotes),
                Endpoints.ChainEndpoints.Serialise(),
                ThemeId, AccentId, LanguageCode, CurrencyCode);
            await File.WriteAllBytesAsync(path, DeviceSync.Seal(bundle, _unlockedMnemonic, _unlockedPassphrase));
            if (FinishSaveAsync is not null) await FinishSaveAsync(path);
            SaySync(string.Format(Loc.Instance["sync.saved"], bundle.Contacts.Count, bundle.Notes.Count), good: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaySync(ex.Message, good: false);
        }
    }

    [RelayCommand]
    private async Task ImportSyncAsync()
    {
        if (!IsUnlocked || _unlockedMnemonic is null || PickFileAsync is null) return;
        var path = await PickFileAsync(string.Empty, false, "sync");
        if (path is null || _unlockedMnemonic is null) return;
        var mnemonic = _unlockedMnemonic;
        var epoch = _lockEpoch;
        try
        {
            if (new FileInfo(path).Length > 4 * 1024 * 1024 ||
                DeviceSync.Open(await File.ReadAllBytesAsync(path), mnemonic, _unlockedPassphrase) is not { } bundle)
            {
                SaySync(Loc.Instance["sync.notMine"], good: false);
                return;
            }

            await LoadTxNotesAsync();
            if (epoch != _lockEpoch) return;   // locked meanwhile: nothing is written

            var contacts = DeviceSync.Merge(_addressBookAll, bundle.Contacts);
            if (contacts > 0)
            {
                SaveAddressBook();
                RebuildSendAddressBook();
            }

            var notes = DeviceSync.Merge(_txNotes, bundle.Notes);
            if (notes > 0)
            {
                await NoteStore().SaveAsync(_txNotes, mnemonic);
                ApplyNotesToLocalRows();
            }

            ApplySyncedPreferences(bundle);
            SaySync(string.Format(Loc.Instance["sync.done"], contacts, notes), good: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaySync(ex.Message, good: false);
        }
        finally
        {
            PlatformFiles.DiscardCopy(path);
        }
    }

    private void ApplySyncedPreferences(SyncBundle bundle)
    {
        if (Theming.IsKnown(bundle.Theme)) ThemeId = bundle.Theme;
        if (Theming.AccentIds.Contains(bundle.Accent)) AccentId = bundle.Accent;
        if (Loc.Languages.Any(l => l.Code == bundle.Language)) LanguageCode = bundle.Language;
        if (Currencies.Any(c => c.Code == bundle.Currency)) CurrencyCode = bundle.Currency;
        if (bundle.Servers.Length > 0 && bundle.Servers != Endpoints.ChainEndpoints.Serialise())
        {
            ServerSetText = bundle.Servers;
            ApplyServerSet();   // the same checks as a set pasted by hand
        }
    }
}
