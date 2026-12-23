using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>One thing the picture can be, as the picker offers it.</summary>
public sealed record AvatarChoice(string Key, string? Avatar, string? Label, string? Color, bool IsChosen, string Name);

/// <summary>
/// A wallet's picture and colour, chosen in Settings → Wallets for any wallet in the list, not only the open
/// one. Both are part of the wallet list, sealed with the name.
/// </summary>
public partial class MainViewModel
{
    private const string LetterChoice = "letter";

    /// <summary>The wallet whose picture is being chosen, or null when the picker is closed.</summary>
    [ObservableProperty] private string? _avatarEditorId;

    public ObservableCollection<AvatarChoice> AvatarChoices { get; } = [];

    private WalletEntry? AvatarEditorWallet =>
        AvatarEditorId is { } id ? _registry.Wallets.FirstOrDefault(w => w.Id == id) : null;

    public bool IsAvatarEditorOpen => AvatarEditorWallet is not null;

    public string AvatarEditorTitle => AvatarEditorWallet is { } w
        ? string.Format(Loc.Instance["avatar.title"], WalletDisplayName(w.Label))
        : string.Empty;

    public string? ActiveWalletAvatar => _registry.Active?.Avatar;

    public string? ActiveWalletColor => _registry.Active?.Color;

    /// <summary>Opens the picker for a wallet; pressed again for the same one, closes it.</summary>
    [RelayCommand]
    private void EditAvatar(string? id) => AvatarEditorId = AvatarEditorId == id ? null : id;

    [RelayCommand]
    private void CloseAvatarEditor() => AvatarEditorId = null;

    partial void OnAvatarEditorIdChanged(string? value) => RefreshAvatarEditor();

    private void RefreshAvatarEditor()
    {
        var wallet = AvatarEditorWallet;
        var choices = new List<AvatarChoice>();
        if (wallet is not null)
        {
            var label = WalletDisplayName(wallet.Label);
            choices.Add(new AvatarChoice(LetterChoice, null, label, wallet.Color, wallet.Avatar is null, Loc.Instance["avatar.letter"]));
            var number = 1;
            foreach (var art in Controls.AvatarArt.Ids)
            {
                choices.Add(new AvatarChoice("art:" + art, "art:" + art, label, wallet.Color, wallet.Avatar == "art:" + art,
                    string.Format(Loc.Instance["avatar.design"], number++)));
            }
        }

        ListSync.To(AvatarChoices, choices, c => c.Key);
        OnPropertyChanged(nameof(IsAvatarEditorOpen));
        OnPropertyChanged(nameof(AvatarEditorTitle));
    }

    [RelayCommand]
    private void ChooseAvatar(string? key)
    {
        if (AvatarEditorWallet is not { } wallet || string.IsNullOrEmpty(key)) return;
        SetAvatar(wallet.Id, key == LetterChoice ? null : key);
    }

    /// <summary>The user's own photo: redrawn small (<see cref="AvatarPicture"/>) and kept in the wallet list;
    /// the file it came from is not copied or remembered.</summary>
    [RelayCommand]
    private async Task ChooseAvatarPictureAsync()
    {
        if (PickImageAsync is null || AvatarEditorWallet is not { } wallet) return;
        var epoch = _lockEpoch;
        var path = await PickImageAsync();
        if (string.IsNullOrWhiteSpace(path)) return;

        var (avatar, outcome) = await Task.Run(() => AvatarPicture.FromFile(path));
        PlatformFiles.DiscardCopy(path);
        if (_lockEpoch != epoch) return;   // locked while choosing: the lock wins

        if (avatar is null)
        {
            ShowToast(Loc.Instance[outcome == AvatarPicture.Outcome.TooLarge ? "avatar.tooLarge" : "avatar.notPicture"],
                isError: true);
            return;
        }

        SetAvatar(wallet.Id, avatar);
    }

    /// <summary>Colour-tags the wallet being edited ("clear" removes the tag).</summary>
    [RelayCommand]
    private void SetAvatarColor(string? color)
    {
        if (AvatarEditorWallet is not { } wallet || string.IsNullOrEmpty(color)) return;
        var value = string.Equals(color, "clear", StringComparison.OrdinalIgnoreCase) ? null : color;
        _registry.SetColor(wallet.Id, value);
        RefreshWalletList();
        if (IsUnlocked) PushActivity("Settings", "Wallet colour", wallet.Label, value ?? "cleared", "now");
    }

    private void SetAvatar(string id, string? avatar)
    {
        try
        {
            _registry.SetAvatar(id, avatar);
        }
        catch (ArgumentException)
        {
            ShowToast(Loc.Instance["avatar.tooLarge"], isError: true);
            return;
        }

        RefreshWalletList();
    }
}
