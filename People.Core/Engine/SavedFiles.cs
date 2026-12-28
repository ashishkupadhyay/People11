using System.Globalization;

namespace People.Core.Engine;

/// <summary>
/// "Save all" on a grid's menu (UX-CHAT-44, our choice while the phone's isn't checked): every photo
/// and video of the album into one folder the user picks, in one step. Each copy gets the name it was
/// sent with, else "Photo 2026-12-27 10.15.32", and never replaces a file already there ("… (2)").
/// The conversation bar says what was saved in one line, and why the rest wasn't.
/// </summary>
public static class SavedFiles
{
    public const string PhotoName = "EngineSavedPhotoName";
    public const string VideoName = "EngineSavedVideoName";
    public const string All = "EngineSavedAll";
    public const string NotDownloaded = "EngineSavedNotDownloaded";
    public const string NotWritten = "EngineSavedNotWritten";

    /// <summary>The copy's name: the sent file name without any folder or a character Windows refuses, else the kind and the local time.</summary>
    public static string NameOf(MessageRow row, string path, Func<string, string> text)
    {
        var extension = Path.GetExtension(path) is { Length: > 1 } found ? found : ".bin";
        if (row.Media?.FileName is { } sent && Clean(Path.GetFileName(sent)) is { Length: > 0 } clean)
        {
            return Path.HasExtension(clean) ? clean : clean + extension;
        }
        var when = DateTimeOffset.FromUnixTimeMilliseconds(row.TsMs).ToLocalTime().ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture);
        var kind = row.Kind is MessageKind.Video or MessageKind.Gif ? VideoName : PhotoName;
        return string.Format(CultureInfo.CurrentCulture, text(kind), when) + extension;
    }

    private static string Clean(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
    }

    /// <summary>A new file named <paramref name="name"/> in <paramref name="folder"/>, or "name (2)" and on when that is taken: nothing is replaced.</summary>
    public static FileStream CreateFree(string folder, string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var n = 1; ; n++)
        {
            var path = Path.Combine(folder, n == 1 ? name : $"{stem} ({n}){extension}");
            try
            {
                return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            }
            catch (IOException) when (n < 1000 && File.Exists(path))
            {
                // Taken: the next number.
            }
        }
    }

    /// <summary>
    /// The bar's one line: "Saved 8 photos", or "Saved 6 of 8. 2 couldn't be downloaded." when some
    /// aren't on this PC and the server didn't give them, or "… couldn't be written to that folder."
    /// </summary>
    public static string Notice(int photos, int videos, int notDownloaded, int notWritten, Func<string, string> text)
    {
        var culture = CultureInfo.CurrentCulture;
        var saved = photos + videos;
        var total = saved + notDownloaded + notWritten;
        if (saved == total) return string.Format(culture, text(All), ChatRowText.AlbumCount(photos, videos, text));
        return notWritten > 0
            ? string.Format(culture, text(NotWritten), saved, total, notWritten + notDownloaded)
            : string.Format(culture, text(NotDownloaded), saved, total, notDownloaded);
    }
}
