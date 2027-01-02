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

    /// <summary>Where a photo's or video's bubble finds the user's file while its copies are made; null in tests.</summary>
    public EngineMedia? Media { get; init; }

    /// <summary>How many of the last files sent couldn't be read or stored: the line under the box says so (UX-CTRL-08).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial int FilesNotSent { get; private set; }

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
        foreach (var photo in Attached.Files.Skip(before).Where(file => file.IsPicture).ToList()) _ = PhotoHdAsync(photo);
        // Original may send a photo or video as a document (UX-CHAT-131): the panel's line needs its place.
        foreach (var visual in Attached.Files.Skip(before).Where(file => file.IsVisual).ToList()) _ = WhereTakenAsync(visual);
        foreach (var document in Attached.Files.Skip(before).Where(file => file.Kind == OutgoingKind.Document).ToList())
        {
            _ = DocumentPreviewAsync(document);
            // A photo or video the user sends as a document goes byte for byte: the panel says if it has a place (UX-CHAT-131).
            if (Attachments.KindOf(document.Path) is OutgoingKind.Image or OutgoingKind.Video) _ = WhereTakenAsync(document);
        }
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
    /// Sends the panel's files in their chat: the panel closes at once, and every bubble shows at once in
    /// the panel's order (d9 retest: a photo's or video's took about 3 s, the time Windows took to make its
    /// copies). A photo or video is stored first, showing the user's own file with the ring, and its copies
    /// are made after, one at a time (off the UI thread), then uploaded; Cancel and Delete work meanwhile. A
    /// video's HD copy is made after every file's standard copy went, while they upload, and follows its
    /// message (31 Dec: the message waited for both copies). A document or audio file is stored with
    /// its file at once, as before, and so is a video over its limit at the chosen quality, as a document
    /// without its place (UX-CHAT-131). The reply bar's message is answered by the first. The log says how
    /// long each stage took, without names (SEC-LOG-01).
    /// </summary>
    public async Task SendFilesAsync()
    {
        if (!Attached.IsOpen || !CanWrite || MediaFolder is not { } folder) return;
        var clicked = System.Diagnostics.Stopwatch.GetTimestamp();
        var chat = Chat;
        var quality = Attached.Quality;
        var files = Attached.TakeAll();
        var quoted = Replying?.Id ?? 0;
        if (Replying is not null) CancelReply();
        var failed = 0;
        var later = new List<(AttachedFile File, long Id)>(files.Count);
        await _sending.WaitAsync();
        try
        {
            var album = await AlbumAsync(chat, files);
            foreach (var file in files)
            {
                var visual = file.IsVisual && !file.GoesAsDocument;
                var id = visual
                    ? await StartFileAsync(chat, file, folder, quoted, album)
                    : await StoreFileAsync(chat, file, file.GoesAsDocument ? null : await PrepareAsync(file, quality), folder, quoted, null, turned: file.GoesAsDocument);
                if (id is not { } sent)
                {
                    failed++;
                    continue;
                }
                quoted = 0;
                if (visual) later.Add((file, sent));
                Sent?.Invoke(this, sent);
            }
        }
        finally
        {
            _sending.Release();
        }
        FilesNotSent = failed;
        logger?.LogInformation("Sending files: {Count} shown in their chat {Ms} ms after Send", files.Count - failed,
            (long)System.Diagnostics.Stopwatch.GetElapsedTime(clicked).TotalMilliseconds);
        var hdLater = new List<(AttachedFile File, long Id)>();
        try
        {
            for (var at = 0; at < later.Count; at++)
            {
                var (file, id) = later[at];
                var preparing = System.Diagnostics.Stopwatch.GetTimestamp();
                PreparedMedia? prepared;
                try
                {
                    prepared = await PrepareAsync(file, quality, id);
                }
                catch
                {
                    foreach (var (left, leftId) in later.Skip(at))
                    {
                        Attachments.Forget(left);
                        await DropStartedAsync(leftId);
                    }
                    throw;
                }
                var prepareMs = (long)System.Diagnostics.Stopwatch.GetElapsedTime(preparing).TotalMilliseconds;
                var storing = System.Diagnostics.Stopwatch.GetTimestamp();
                var (stored, hdFollows) = await ReadyFileAsync(chat, id, file, prepared, folder, quality);
                if (!stored) failed++;
                if (hdFollows) hdLater.Add((file, id));
                logger?.LogInformation("Sending files: a {Kind} was prepared in {PrepareMs} ms{Hd} and stored in {StoreMs} ms",
                    file.Kind, prepareMs, prepared?.Hd is not null ? " with its HD copy" : hdFollows ? ", its HD copy to follow" : string.Empty,
                    (long)System.Diagnostics.Stopwatch.GetElapsedTime(storing).TotalMilliseconds);
            }
        }
        catch
        {
            foreach (var (video, _) in hdLater) Attachments.Forget(video);
            throw;
        }
        FilesNotSent = failed;
        // The HD copies last, so that no file's message waits for another's HD copy.
        foreach (var (video, id) in hdLater) await SendHdAsync(id, video, folder);
    }

    /// <summary>
    /// The HD copy of video <paramref name="id"/>, made while its standard copy uploads and sent after it,
    /// linked to it as the phone's (31 Dec). One Windows can't make, or that the message can't take any more
    /// (the user deleted or cancelled it, or its place can't come out), goes nowhere: the standard copy went,
    /// and that is enough; so does the ring's cancel (e4). A quit meanwhile leaves only the standard copy:
    /// nothing of the HD copy is stored until it is made. Its bubble's ring and pill show how far it is
    /// (e4), and the quit question says it (d16).
    /// </summary>
    private async Task SendHdAsync(long id, AttachedFile video, string folder)
    {
        var making = System.Diagnostics.Stopwatch.GetTimestamp();
        HdCopy? copy = null;
        var stored = false;
        var stop = Media?.HdCopyStarted(id) ?? default;
        try
        {
            var made = Media is { } media ? new Progress<int>(percent => media.HdCopying(id, percent)) : null;
            if (Preparer is not null) copy = await Preparer.HdOfVideoAsync(video, stop, made);
            stop.ThrowIfCancellationRequested();
            // The video itself as its HD copy, whose place the core couldn't take out, is refused (Unclean,
            // UX-CHAT-131): none goes, as for one Windows can't make.
            stored = copy is not null && await engine.HdReadyAsync(id, copy, folder);
            logger?.LogInformation("Sending files: a video's HD copy was {Outcome} in {Ms} ms", copy is null ? "not made" : stored ? "made and stored" : "made, not taken",
                (long)System.Diagnostics.Stopwatch.GetElapsedTime(making).TotalMilliseconds);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            logger?.LogInformation("Sending files: a video's HD copy was cancelled after {Ms} ms", (long)System.Diagnostics.Stopwatch.GetElapsedTime(making).TotalMilliseconds);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException or IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning("A video's HD copy wasn't sent: {Kind}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
        }
        finally
        {
            Media?.HdCopyEnded(id, stored);
            if (copy is { Temporary: true }) Attachments.Drop(copy.Path, temporary: true);
            Attachments.Forget(video);
        }
    }

    /// <summary>
    /// Stores a photo or video before its copies are made: its bubble shows the user's file meanwhile
    /// (<see cref="EngineMedia.Preparing"/>), at the sides its copy will have. Its message's ID, or null
    /// when it couldn't be stored.
    /// </summary>
    private async Task<long?> StartFileAsync(long chat, AttachedFile file, string folder, long quoted, string? album)
    {
        try
        {
            (int Width, int Height)? sides = null;
            if (Preparer is not null)
            {
                try
                {
                    sides = await Preparer.SidesAsync(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The bubble takes its sides with the copy.
                }
            }
            var outgoing = new OutgoingFile(file.Path, file.Kind)
            {
                Caption = file.Caption.Trim(),
                Quoted = quoted,
                Width = sides?.Width ?? 0,
                Height = sides?.Height ?? 0,
                DurationMs = file.DurationMs,
                Album = album,
            };
            var id = await engine.StartMediaAsync(chat, outgoing, folder);
            Media?.Preparing(id, file.Path, file.IsVideo ? file.PicturePath : null);
            return id;
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException or IOException)
        {
            logger?.LogWarning("A file wasn't stored for sending: {Kind}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
            Attachments.Forget(file);
            return null;
        }
    }

    /// <summary>
    /// The copies of photo or video <paramref name="id"/> go with its message; not <c>Stored</c> when they
    /// couldn't, and it went. <c>HdFollows</c>: its HD copy is still to be made (<see cref="SendHdAsync"/>),
    /// so the user's file stays attached until then. One that went as it is whose structure the core
    /// couldn't read, so its place couldn't come out, goes as a copy Windows makes (UX-CHAT-131), and with
    /// Original, which never converts, as a document; a video whose copy came out over the limit (the
    /// estimate is a few per cent off) goes as a document.
    /// </summary>
    private async Task<(bool Stored, bool HdFollows)> ReadyFileAsync(long chat, long id, AttachedFile file, PreparedMedia? prepared, string folder, SendQuality quality)
    {
        var hdFollows = false;
        try
        {
            try
            {
                hdFollows = await MediaReadyAsync(id, file, prepared, folder);
            }
            catch (EngineException ex) when (ex.Error == EngineError.Unclean)
            {
                logger?.LogInformation("Sending files: a {Kind} sent as it is couldn't be read for its place; a copy goes", file.Kind);
                // A photo's own JPEG as its HD copy (MediaPreparer): its standard copy goes alone, without HD.
                if (file.IsPicture && prepared is { Hd.Temporary: false })
                    return (true, await MediaReadyAsync(id, file, prepared with { Hd = null }, folder));
                var copy = Preparer is null || quality == SendQuality.Original ? null : await Preparer.CopyAsync(file, quality);
                if (copy is null) return (await AsDocumentAsync(chat, id, file, folder, started: true), false);
                try
                {
                    hdFollows = await MediaReadyAsync(id, file, copy with { Thumbnail = copy.Thumbnail ?? prepared?.Thumbnail }, folder);
                }
                finally
                {
                    Forget(file, copy, keepFile: true);
                }
            }
            catch (EngineException ex) when (ex.Error == EngineError.TooLarge && file.IsVisual)
            {
                // The core took the message away with the copy.
                logger?.LogInformation("Sending files: a {Kind}'s copy came out over its limit; it goes as a document", file.Kind);
                return (await AsDocumentAsync(chat, id, file, folder, started: false), false);
            }
            return (true, hdFollows);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException or IOException)
        {
            logger?.LogWarning("A file wasn't stored for sending: {Kind}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
            return (false, false);
        }
        finally
        {
            Forget(file, prepared, keepFile: hdFollows);
        }
    }

    /// <summary>
    /// The file and copies of photo or video <paramref name="id"/> go with its message; true when its HD copy
    /// is still to be made. A photo Windows can't read goes as it is, as a document without its place
    /// (SEC-FILE-08, UX-CHAT-131); a video as it is. With Original one that can't go as it is goes as a
    /// document, as it is, without its place where the core can take it out (Original never converts).
    /// </summary>
    private async Task<bool> MediaReadyAsync(long id, AttachedFile file, PreparedMedia? prepared, string folder)
    {
        var kind = prepared is null && (file.IsPicture || file.Quality == SendQuality.Original) ? OutgoingKind.Document : file.Kind;
        var outgoing = new OutgoingFile(prepared?.Path ?? file.Path, kind)
        {
            Caption = file.Caption.Trim(),
            FileName = file.Name,
            Width = prepared?.Width ?? 0,
            Height = prepared?.Height ?? 0,
            DurationMs = prepared?.DurationMs ?? 0,
            Thumbnail = prepared?.Thumbnail,
            Hd = kind == OutgoingKind.Document ? null : prepared?.Hd,
            Clean = kind == OutgoingKind.Document,
        };
        // False: the user deleted it meanwhile, and no HD copy follows.
        return await engine.MediaReadyAsync(id, outgoing, folder) && prepared?.HdFollows == true && kind == OutgoingKind.Video;
    }

    /// <summary>
    /// A photo or video that can't go as one goes as a document, as it is, without its place (UX-CHAT-131):
    /// its started message goes first, unless the core took it away already.
    /// </summary>
    private async Task<bool> AsDocumentAsync(long chat, long id, AttachedFile file, string folder, bool started)
    {
        if (started) await DropStartedAsync(id);
        if (await StoreFileAsync(chat, file, null, folder, 0, null, turned: true) is not { } sent) return false;
        Sent?.Invoke(this, sent);
        return true;
    }

    /// <summary>A photo or video stored before its copies that won't get them: it goes, as one never stored.</summary>
    private async Task DropStartedAsync(long id)
    {
        try
        {
            await engine.CancelUploadAsync(id);
            await engine.UnsentAsync(id, again: false);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            logger?.LogWarning("A file whose copies weren't made stays: {Kind}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
        }
    }

    /// <summary>An album's ID for two or more photos and videos; none when the core couldn't make one: they go one by one.</summary>
    private async Task<string?> AlbumAsync(long chat, IReadOnlyList<AttachedFile> files)
    {
        var (images, videos) = (files.Count(file => file.IsPicture && !file.GoesAsDocument), files.Count(file => file.IsVideo && !file.GoesAsDocument));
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

    /// <summary>
    /// What Windows read of the file; null when it couldn't, and it goes as it is. How far a video's
    /// copies are goes to message <paramref name="id"/>'s bubble (d15), on the thread that sends (Progress).
    /// </summary>
    private async Task<PreparedMedia?> PrepareAsync(AttachedFile file, SendQuality quality, long id = 0)
    {
        if (Preparer is null) return null;
        try
        {
            var copied = file.IsVideo && id > 0 && Media is { } media ? new Progress<int>(percent => media.Copying(id, percent)) : null;
            return await Preparer.PrepareAsync(file, file.IsVisual ? quality : SendQuality.Standard, default, copied);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogInformation("A file wasn't read before sending: {Kind}", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// Stores one file read before; its message's ID, or null when it couldn't be. <paramref name="turned"/>:
    /// a photo or video People itself sends as a document (a video over its limit), as it is, without its
    /// place (UX-CHAT-131).
    /// </summary>
    private async Task<long?> StoreFileAsync(long chat, AttachedFile file, PreparedMedia? prepared, string folder, long quoted, string? album, bool turned = false)
    {
        try
        {
            // A photo Windows can't read goes as it is, as a document (SEC-FILE-08); a video or audio file as it is.
            turned |= file.IsPicture && prepared is null;
            var kind = turned ? OutgoingKind.Document : file.Kind;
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
                // A document the user chose goes byte for byte, unless they chose Remove.
                Clean = turned || file.Clean,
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

    /// <summary>
    /// The copies the app made for <paramref name="file"/> go once the core copied them, or it wasn't sent;
    /// the file itself too, unless <paramref name="keepFile"/>: its HD copy is still to be made of it.
    /// </summary>
    private static void Forget(AttachedFile file, PreparedMedia? prepared, bool keepFile = false)
    {
        if (prepared is { Temporary: true }) Attachments.Drop(prepared.Path, temporary: true);
        if (prepared?.Hd is { Temporary: true } hd) Attachments.Drop(hd.Path, temporary: true);
        if (!keepFile) Attachments.Forget(file);
    }

    /// <summary>A video's first frame, length and size to be sent for the panel, read in the background; a video Windows can't read keeps its glyph.</summary>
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
            video.DurationMs = Math.Max(0, preview.DurationMs);
            video.SentBytes = (preview.StandardBytes, preview.HdBytes, preview.OriginalBytes > 0 ? preview.OriginalBytes : video.Size);
            Attached.Read(video, preview.HdMatters, preview.OriginalMatters, preview.AsItIs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            logger?.LogInformation("A video's preview wasn't made: {Kind}", ex.GetType().Name);
        }
    }

    /// <summary>Whether HD makes a difference for a photo, for the panel's HD button (31 Dec), from its header in the background.</summary>
    private async Task PhotoHdAsync(AttachedFile photo)
    {
        if (Preparer is null) return;
        try
        {
            if (await Preparer.PhotoHdMattersAsync(photo) is { } read) Attached.Read(photo, read.HdMatters, asItIs: read.AsItIs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            logger?.LogInformation("A photo's header wasn't read: {Kind}", ex.GetType().Name);
        }
    }

    /// <summary>
    /// Whether a photo or video says where it was taken, for the panel's line (UX-CHAT-131), when it goes as a
    /// document, the user's or Original's: the core reads a few KB of its headers; one it can't read, Windows'
    /// own properties (a HEIC photo). In the background, after the panel shows.
    /// </summary>
    private async Task WhereTakenAsync(AttachedFile document)
    {
        WhereTaken where;
        try
        {
            where = await engine.WhereTakenAsync(document.Path);
            if (where == WhereTaken.Unknown && Preparer is not null && await Preparer.SaysWhereAsync(document) is { } says)
                where = says ? WhereTaken.Kept : WhereTaken.Nowhere;
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            logger?.LogInformation("A document's place wasn't read: {Kind}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
            return;
        }
        Attached.Read(document, where);
    }

    /// <summary>A document's first page or shell picture for the panel (d9 retest), in the background; without one it keeps its card.</summary>
    private async Task DocumentPreviewAsync(AttachedFile document)
    {
        if (Preparer is null) return;
        try
        {
            if (await Preparer.DocumentPreviewAsync(document) is not { } page) return;
            if (!Attached.Files.Contains(document))
            {
                Attachments.Drop(page, temporary: true);
                return;
            }
            document.PicturePath = page;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            logger?.LogInformation("A document's preview wasn't made: {Kind}", ex.GetType().Name);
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
