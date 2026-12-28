using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace People.Core.Engine;

/// <summary>
/// Sending files (plan-09 D4b): the preview's files (<see cref="Attached"/>), from the attach button,
/// paste or drop alike (UX-CHAT-21), and their sending, in turn with the texts so their order holds.
/// The box's text becomes the first file's caption while the panel is open, and comes back if it
/// closes without sending, as on WhatsApp's desktop app. Two or more photos and videos go as one
/// album (choice D), each with its own caption (choice F). UI thread.
/// </summary>
public sealed partial class Composer
{
    /// <summary>The files the panel shows; open while it has some.</summary>
    public Attachments Attached { get; } = new();

    /// <summary>Reads the files with Windows' decoders; null in tests that send no files.</summary>
    public IMediaPreparer? Preparer { get; init; }

    /// <summary>The media folder the core copies sent files into (<see cref="EngineMedia.Folder"/>).</summary>
    public string? MediaFolder { get; init; }

    /// <summary>How many of the last files sent couldn't be read or stored: the line under the box says so (UX-CTRL-08).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial int FilesNotSent { get; private set; }

    /// <summary>
    /// How many videos are being copied at 720p for HD (choice B), which can take a while: the line under
    /// the box says so meanwhile. Photos are ready in about a second and show no line.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreparing))]
    public partial int VideosPreparing { get; private set; }

    public bool IsPreparing => VideosPreparing > 0;

    /// <summary>
    /// Adds files to the preview, checked against WhatsApp's limits first (UX-CHAT-33). The panel opens
    /// with the box's text as the first caption. Null when the user can't write here.
    /// </summary>
    public async Task<AttachResult?> AttachAsync(IReadOnlyList<CandidateFile> files, bool asDocuments = false)
    {
        if (!CanWrite || Editing is not null || files.Count == 0)
        {
            foreach (var file in files) Attachments.Drop(file.Path, file.Temporary);
            return null;
        }
        var chat = Chat;
        var limits = await LimitsAsync();
        if (chat != Chat)
        {
            foreach (var file in files) Attachments.Drop(file.Path, file.Temporary);
            return null;
        }
        FilesNotSent = 0;
        var opening = !Attached.IsOpen;
        var before = Attached.Files.Count;
        var added = Attached.Add(files, limits, asDocuments);
        foreach (var video in Attached.Files.Skip(before).Where(file => file.IsVideo).ToList()) _ = PreviewAsync(video);
        if (opening && Attached.Files.Count > 0)
        {
            // The text goes with the files, as on WhatsApp's desktop app; Esc brings it back.
            Attached.Files[0].Caption = Text.Trim();
            Set(string.Empty, Replying);
        }
        return added;
    }

    /// <summary>
    /// Esc or Close in the panel: the files go, and the first caption is back in the box, so nothing
    /// typed is lost. Also when the chat changes with the panel open.
    /// </summary>
    public void CloseAttachments()
    {
        FilesNotSent = 0;
        if (!Attached.IsOpen) return;
        var caption = Attached.Files.Count > 0 ? Attached.Files[0].Caption : string.Empty;
        Attached.Clear();
        if (caption.Length > 0 && Text.Length == 0) Text = caption;
    }

    /// <summary>
    /// The view couldn't read the files or show the panel (UX-CTRL-08, ARCH-THREAD-08; the d8 retest of
    /// 2026-12-27 crashed or did nothing): the panel's files go, the first caption back in the box, and the
    /// line under the box says the files weren't sent, so it is never silent. <paramref name="files"/> is
    /// how many there were when the panel holds none.
    /// </summary>
    public void AttachFailed(int files = 1)
    {
        var count = Attached.IsOpen && Attached.Files.Count > 0 ? Attached.Files.Count : Math.Max(1, files);
        CloseAttachments();
        FilesNotSent = count;
    }

    /// <summary>
    /// The user's Cancel on "Send as document" (UX-CHAT-33): those files go out of the panel; with the
    /// last one it closes as Esc closes it, the first caption back in the box.
    /// </summary>
    public void TakeOut(IEnumerable<AttachedFile> files)
    {
        foreach (var file in files.Where(Attached.Files.Contains).ToList())
        {
            if (Attached.Files.Count == 1) CloseAttachments();
            else Attached.Remove(file);
        }
    }

    /// <summary>
    /// Sends the panel's files in their chat: the panel closes at once, each file is read (off the UI
    /// thread), then they are stored in order and each bubble shows. A text sent while a video is
    /// copied goes before it. The reply bar's message is answered by the first.
    /// </summary>
    public async Task SendFilesAsync()
    {
        if (!Attached.IsOpen || !CanWrite || MediaFolder is not { } folder) return;
        var chat = Chat;
        var hd = Attached.Hd;
        var files = Attached.TakeAll();
        var quoted = Replying?.Id ?? 0;
        if (Replying is not null) CancelReply();
        var ready = new List<(AttachedFile File, PreparedMedia? Prepared)>(files.Count);
        VideosPreparing += hd ? files.Count(file => file.IsVideo) : 0;
        try
        {
            foreach (var file in files)
            {
                ready.Add((file, await PrepareAsync(file, hd)));
                if (hd && file.IsVideo) VideosPreparing--;
            }
        }
        catch
        {
            VideosPreparing -= hd ? files.Skip(ready.Count).Count(file => file.IsVideo) : 0;
            foreach (var (file, prepared) in ready) Forget(file, prepared);
            foreach (var file in files.Skip(ready.Count)) Attachments.Forget(file);
            throw;
        }
        var failed = 0;
        await _sending.WaitAsync();
        try
        {
            var album = await AlbumAsync(chat, files);
            foreach (var (file, prepared) in ready)
            {
                if (await StoreFileAsync(chat, file, prepared, folder, quoted, file.IsVisual ? album : null) is { } id)
                {
                    quoted = 0;
                    Sent?.Invoke(this, id);
                }
                else
                {
                    failed++;
                }
            }
        }
        finally
        {
            _sending.Release();
        }
        FilesNotSent = failed;
    }

    /// <summary>An album's ID for two or more photos and videos; none when the core couldn't make one: they go one by one.</summary>
    private async Task<string?> AlbumAsync(long chat, IReadOnlyList<AttachedFile> files)
    {
        var (images, videos) = (files.Count(file => file.IsPicture), files.Count(file => file.IsVideo));
        if (images + videos < 2) return null;
        try
        {
            return await engine.NewAlbumAsync(chat, images, videos);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            logger?.LogWarning("An album wasn't made: {Kind}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
            return null;
        }
    }

    /// <summary>What Windows read of the file; null when it couldn't, and it goes as it is.</summary>
    private async Task<PreparedMedia?> PrepareAsync(AttachedFile file, bool hd)
    {
        if (Preparer is null) return null;
        try
        {
            return await Preparer.PrepareAsync(file, hd && file.IsVisual);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogInformation("A file wasn't read before sending: {Kind}", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Stores one file read before; its message's ID, or null when it couldn't be.</summary>
    private async Task<long?> StoreFileAsync(long chat, AttachedFile file, PreparedMedia? prepared, string folder, long quoted, string? album)
    {
        try
        {
            // A photo Windows can't read goes as it is, as a document (SEC-FILE-08); a video or audio file as it is.
            var kind = file.IsPicture && prepared is null ? OutgoingKind.Document : file.Kind;
            var outgoing = new OutgoingFile(prepared?.Path ?? file.Path, kind)
            {
                Caption = file.Caption.Trim(),
                Quoted = quoted,
                FileName = file.Name,
                Width = prepared?.Width ?? 0,
                Height = prepared?.Height ?? 0,
                DurationMs = prepared?.DurationMs ?? 0,
                Thumbnail = prepared?.Thumbnail,
                Album = kind == OutgoingKind.Document ? null : album,
                Hd = kind == OutgoingKind.Document ? null : prepared?.Hd,
            };
            return await engine.SendMediaAsync(chat, outgoing, folder);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException or IOException)
        {
            logger?.LogWarning("A file wasn't stored for sending: {Kind}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
            return null;
        }
        finally
        {
            Forget(file, prepared);
        }
    }

    /// <summary>The copies the app made for <paramref name="file"/> go once the core copied them, or it wasn't sent.</summary>
    private static void Forget(AttachedFile file, PreparedMedia? prepared)
    {
        if (prepared is { Temporary: true }) Attachments.Drop(prepared.Path, temporary: true);
        if (prepared?.Hd is { Temporary: true } hd) Attachments.Drop(hd.Path, temporary: true);
        Attachments.Forget(file);
    }
    /// <summary>A video's first frame and length for the panel, read in the background; a video Windows can't read keeps its glyph.</summary>
    private async Task PreviewAsync(AttachedFile video)
    {
        if (Preparer is null) return;
        try
        {
            if (await Preparer.PreviewAsync(video) is not { } preview) return;
            // Removed or sent meanwhile: the frame is no one's.
            if (!Attached.Files.Contains(video))
            {
                Attachments.Drop(preview.Frame, temporary: true);
                return;
            }
            video.PicturePath = preview.Frame;
            video.Length = preview.DurationMs > 0 ? MessageText.Duration(preview.DurationMs) : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            logger?.LogInformation("A video's preview wasn't made: {Kind}", ex.GetType().Name);
        }
    }

    private async Task<MediaLimits> LimitsAsync()
    {
        try
        {
            return await engine.MediaLimitsAsync();
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            return MediaLimits.Fallback;
        }
    }
}
