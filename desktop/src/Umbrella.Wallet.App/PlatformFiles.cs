using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.App;

/// <summary>
/// The system's file dialogs for the wallet: backups, the history export, PSBT files and profile images.
/// One place for both the desktop window and the phone — they were wired only in the window, so on
/// Android "Save backup", "Restore", "Export CSV" and the PSBT buttons did nothing at all.
///
/// A desktop dialog gives a file path. Android gives a handle to a document instead, so there the wallet
/// reads from a copy it makes in its own folder, and writes to one that is copied into the chosen
/// document by <see cref="MainViewModel.FinishSaveAsync"/>.
/// </summary>
public static class PlatformFiles
{
    private static readonly ConcurrentDictionary<string, IStorageFile> Pending = new(StringComparer.Ordinal);

    private static Loc L => Loc.Instance;

    private static string StagingFolder => Path.Combine(AppPaths.DataRoot, "picked");

    public static void Wire(MainViewModel vm, Func<TopLevel?> topLevel)
    {
        ClearStaging();   // copies left by an earlier run

        vm.PickFileAsync = async (suggested, save, kind) =>
        {
            if (topLevel()?.StorageProvider is not { } storage) return null;
            var isCsv = string.Equals(kind, "csv", StringComparison.OrdinalIgnoreCase);
            var isPsbt = string.Equals(kind, "psbt", StringComparison.OrdinalIgnoreCase);
            var isKey = string.Equals(kind, "keyfile", StringComparison.OrdinalIgnoreCase);
            var isSync = string.Equals(kind, "sync", StringComparison.OrdinalIgnoreCase);
            var (ext, typeName) = isCsv
                ? ("csv", L["file.typeCsv"])
                : isSync
                    ? ("phobiasync", L["file.typeSync"])
                    : isKey
                    ? ("phobiakey", L["file.typeKey"])
                    : isPsbt
                    ? ("psbt", L["file.typePsbt"])
                    : ("json", L["file.typeBackup"]);

            if (save)
            {
                var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = L[isCsv ? "file.saveCsv" : isSync ? "file.saveSync" : isKey ? "file.saveKey" : isPsbt ? "file.savePsbt" : "file.saveBackup"],
                    SuggestedFileName = suggested,
                    DefaultExtension = ext,
                    FileTypeChoices = [new FilePickerFileType(typeName) { Patterns = [$"*.{ext}"] }],
                });
                if (file is null) return null;
                if (file.TryGetLocalPath() is { } local) return local;

                var staged = NewStagingPath(ext);
                Pending[staged] = file;
                return staged;
            }

            var opened = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L[isSync ? "file.openSync" : isKey ? "file.openKey" : isPsbt ? "file.openPsbt" : "file.openBackup"],
                AllowMultiple = false,
                // Android filters by MIME type, which these files do not have: a pattern there hides them.
                FileTypeFilter = OperatingSystem.IsAndroid()
                    ? null
                    : [new FilePickerFileType(typeName) { Patterns = [$"*.{ext}"] }],
            });
            return opened.Count > 0 ? await LocalCopyAsync(opened[0], ext) : null;
        };

        vm.PickImageAsync = async () =>
        {
            if (topLevel()?.StorageProvider is not { } storage) return null;
            var opened = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L["file.openImage"],
                AllowMultiple = false,
                FileTypeFilter = [FilePickerFileTypes.ImageAll],
            });
            if (opened.Count == 0) return null;
            var extension = Path.GetExtension(opened[0].Name).TrimStart('.');
            return await LocalCopyAsync(opened[0], extension.Length is > 0 and <= 5 && extension.All(char.IsLetterOrDigit) ? extension : "png");
        };

        vm.FinishSaveAsync = CommitAsync;
    }

    /// <summary>Copies a file the wallet wrote into the document the user chose. Does nothing for an
    /// ordinary path. Throws when the copy fails, so the caller never reports a save that did not happen.</summary>
    internal static async Task CommitAsync(string path)
    {
        if (!Pending.TryRemove(path, out var file)) return;
        try
        {
            await using var source = File.OpenRead(path);
            await using var target = await file.OpenWriteAsync();
            if (target.CanSeek) target.SetLength(0);
            await source.CopyToAsync(target);
            await target.FlushAsync();
        }
        finally
        {
            try { File.Delete(path); } catch { /* removed at the next start */ }
        }
    }

    /// <summary>Removes the wallet's own copy of a picked document, for files that must not stay behind
    /// (a key file kept inside the wallet's folder would be no second factor). A real path is left alone.</summary>
    internal static void DiscardCopy(string path)
    {
        if (!path.StartsWith(StagingFolder, StringComparison.Ordinal)) return;
        try { File.Delete(path); } catch { /* removed at the next start */ }
    }

    private static async Task<string> LocalCopyAsync(IStorageFile file, string extension)
    {
        if (file.TryGetLocalPath() is { } local) return local;
        var staged = NewStagingPath(extension);
        await using var source = await file.OpenReadAsync();
        await using var target = File.Create(staged);
        await source.CopyToAsync(target);
        return staged;
    }

    private static string NewStagingPath(string extension)
    {
        Directory.CreateDirectory(StagingFolder);
        return Path.Combine(StagingFolder, $"{Guid.NewGuid():N}.{extension}");
    }

    private static void ClearStaging()
    {
        try { if (Directory.Exists(StagingFolder)) Directory.Delete(StagingFolder, recursive: true); }
        catch { /* not worth stopping the wallet for */ }
    }
}
