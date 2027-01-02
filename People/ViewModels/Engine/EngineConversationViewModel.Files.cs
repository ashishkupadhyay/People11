using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// The user's files on their way (plan-09 D4b, UX-CHAT-32): the core's upload progress reaches their
/// bubbles at most once per UI turn, and Cancel and "Send again" go to the core. What the panel holds
/// is the composer's (<see cref="Composer.Attached"/>).
/// </summary>
public sealed partial class EngineConversationViewModel
{
    /// <summary>The newest progress of each upload since the last flush, from the core's thread.</summary>
    private readonly ConcurrentDictionary<long, UploadProgress> _uploads = new();
    private int _uploadsQueued;

    private void WatchUploads()
    {
        _engine.UploadProgressed += OnUploadProgressed;
        // How far the app's copies of a video are, before the core's upload (d15).
        Media.Copied += OnUploadProgressed;
        // How far a video's HD copy is, after its standard copy went (d16).
        Media.HdCopyChanged += OnHdCopyChanged;
    }

    // Any thread: a few reports a second at most (whole percents), so each goes to the UI thread as it is.
    // A percent queued from another thread just before the copy ended comes after the end: it is dropped.
    private void OnHdCopyChanged(object? sender, (long Message, int? Percent, bool Stored) change) =>
        _dispatcher.Enqueue(() =>
        {
            if (change.Percent is not null && Media.HdCopyPercent(change.Message) is null) return;
            Items.SelectMany(shown => shown.Members).FirstOrDefault(member => member.Row?.Id == change.Message)?.SetHdCopy(change.Percent, change.Stored);
        });

    // The core's thread: keeps the newest numbers and flushes them once per UI turn.
    private void OnUploadProgressed(object? sender, UploadProgress progress)
    {
        _uploads[progress.Message] = progress;
        if (Interlocked.Exchange(ref _uploadsQueued, 1) == 1) return;
        _dispatcher.Enqueue(() =>
        {
            Volatile.Write(ref _uploadsQueued, 0);
            foreach (var id in _uploads.Keys)
            {
                if (!_uploads.TryRemove(id, out var latest)) continue;
                // Also an album's tile (UX-CHAT-44).
                var item = Items.SelectMany(shown => shown.Members).FirstOrDefault(member => member.Row?.Id == id);
                item?.SetUploadProgress(latest.Phase, latest.Done, latest.Total);
            }
        });
    }

    void IMessageItemHost.CancelUpload(MessageItemViewModel item)
    {
        if (item.Row is { } row) _ = CancelUploadAsync(row.Id);
    }

    private async Task CancelUploadAsync(long message)
    {
        try
        {
            // Stopped: the bubble shows "Send again" once its row changes; too late: it goes. Its HD copy being made stops too.
            Media.StopHdCopy(message);
            var stopped = await _engine.CancelUploadAsync(message);
            _logger?.LogInformation("Cancel on an upload: {Answer}", stopped switch { true => "stopped", false => "too late", null => "none" });
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            _logger?.LogWarning("Cancel on an upload failed: {Kind}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
        }
    }

    /// <summary>"Send again" in the ring's place of a file that wasn't sent: as the row's Try again (UX-CHAT-29).</summary>
    public Task SendAgainAsync(MessageItemViewModel item) => UnsentAsync(item, again: true);
}
