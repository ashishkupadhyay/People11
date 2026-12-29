using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using People.Core.Engine;
using People.Core.Helpers;

namespace People.ViewModels.Engine;

/// <summary>
/// "Save all" on a grid's menu (UX-CHAT-44): every photo and video of the album into one folder, in
/// one step. A file not on this PC yet is downloaded first; each copy is marked as from the internet
/// (SEC-FILE-11) and replaces nothing. The conversation bar says in one line what was saved, and why
/// the rest wasn't.
/// </summary>
public sealed partial class EngineConversationViewModel
{
    /// <summary>A grid with at least one photo or video the server or this PC still has.</summary>
    public bool CanSaveAll(MessageItemViewModel item) =>
        item.IsAlbum && item.Members.Any(member => member.Row?.Media is { State: not (MediaState.Expired or MediaState.Unreadable) });

    /// <summary>Saves the grid's photos and videos into <paramref name="folder"/>, which the user picked.</summary>
    public async Task SaveAllAsync(MessageItemViewModel item, string folder)
    {
        if (!CanSaveAll(item)) return;
        int photos = 0, videos = 0, notDownloaded = 0, notWritten = 0;
        string? saved = null;
        foreach (var member in item.Members.ToList())
        {
            if (member.Row is not { } row) continue;
            string path;
            try
            {
                path = member.FilePath is { } here && File.Exists(here) ? here : await Media.DownloadAsync(row.Id);
            }
            catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
            {
                notDownloaded++;
                continue;
            }
            if (!File.Exists(path))
            {
                notDownloaded++;
                continue;
            }
            string? target = null;
            try
            {
                target = await CopyAsync(path, folder, SavedFiles.NameOf(row, path, Text), made => target = made);
                MarkOfTheWeb.Apply(target);
                saved ??= target;
                if (row.Kind is MessageKind.Video or MessageKind.Gif) videos++;
                else photos++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger?.LogInformation("A file of an album couldn't be saved: {Error}", ex.GetType().Name);
                // Half a copy is of no use: the one this save made goes.
                if (target is not null) TryDelete(target);
                notWritten++;
            }
        }
        var failed = notDownloaded + notWritten > 0;
        ChangeNoticed?.Invoke(this, new ChangeNotice(SavedFiles.Notice(photos, videos, notDownloaded, notWritten, Text), IsError: failed, Saved: saved));
    }

    /// <summary>Copies <paramref name="path"/> into a new file there; <paramref name="made"/> hears its path as soon as it exists.</summary>
    private static async Task<string> CopyAsync(string path, string folder, string name, Action<string> made)
    {
        await using var output = SavedFiles.CreateFree(folder, name);
        made(output.Name);
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await input.CopyToAsync(output);
        return output.Name;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
