using System;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;
using People.Helpers;

namespace People.ViewModels.Engine;

/// <summary>
/// The user's own file on its way (plan-09 D4b, UX-CHAT-32): its bubble shows the file at once, with
/// the ring over it that fills as the core uploads it and a cross that cancels. Cancelled or given
/// up, the ring's place has "Send again", and the row under the bubble says "Not sent" with Delete
/// (UX-CHAT-29); a text keeps its badge, a file shows its failure where its progress was.
/// </summary>
public sealed partial class MessageItemViewModel
{
    /// <summary>The newest phase the core reported for this upload; null when none is running.</summary>
    private UploadPhase? _uploadPhase;

    public bool IsUploading => File == FileShow.Uploading;

    /// <summary>The ring with its cross: a download or an upload running.</summary>
    public bool ShowsRing => IsDownloading || IsUploading;

    /// <summary>The user's file that wasn't sent: "Send again" in the ring's place.</summary>
    public bool ShowsRetry => IsMine && IsNotSent && File == FileShow.Here;

    /// <summary>
    /// "4.1 MB of 12 MB" under the ring while bytes go either way (UX-CHAT-32), never on the ring
    /// itself; "Preparing… 37%" while the user's file is made ready to go (31 Dec: the line under the box
    /// went unseen, and the ring looked like a slow upload); empty until either starts.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailLine))]
    public partial string TransferText { get; private set; } = string.Empty;

    /// <summary>A document's line under its name: how far it got while the ring shows, else its details.</summary>
    public string DetailLine => ShowsRing && TransferText.Length > 0 ? TransferText : CardDetail;

    private void SetTransferText(long done, long total) =>
        TransferText = string.Format(CultureInfo.CurrentCulture, AppStrings.Get("MediaUploadSize"), MessageText.Size(Math.Min(done, total)), MessageText.Size(total));

    /// <summary>The cross's name: "Cancel download" or "Cancel upload".</summary>
    public string RingCancelName => AppStrings.Get(IsUploading ? "EngineCancelUpload" : "EngineCancelDownload");

    /// <summary>
    /// How far its upload got. A video's ring fills first as the app makes its copies, both together
    /// (d15: the 50-minute video's ring turned for 5 minutes without a value). It turns without a value
    /// while the core makes its encrypted copy, or checks it after a restart, then fills again with the
    /// upload; a new try starts it again, since it is a new upload.
    /// </summary>
    public void SetUploadProgress(UploadPhase phase, long done, long total)
    {
        if (!IsUploading) return;
        if (phase == UploadPhase.Copying)
        {
            if (total > 0 && done > 0)
            {
                DownloadPercent = Math.Clamp(100.0 * done / total, 0, 100);
                IsProgressKnown = true;
                TransferText = string.Format(CultureInfo.CurrentCulture, AppStrings.Get("MediaPreparingPercent"), (int)DownloadPercent);
            }
            _uploadPhase = phase;
            return;
        }
        if ((phase == UploadPhase.Preparing && _uploadPhase != UploadPhase.Preparing) || (phase == UploadPhase.Uploading && _uploadPhase == UploadPhase.Copying))
        {
            DownloadPercent = 0;
            IsProgressKnown = false;
            // The core's encrypted copy, a few seconds: still being prepared.
            TransferText = phase == UploadPhase.Preparing ? AppStrings.Get("MediaPreparing") : string.Empty;
        }
        _uploadPhase = phase;
        if (phase is UploadPhase.Uploading && total > 0 && done > 0)
        {
            DownloadPercent = Math.Max(DownloadPercent, Math.Clamp(100.0 * done / total, 0, 100));
            IsProgressKnown = true;
            SetTransferText(done, total);
        }
        else if (phase is UploadPhase.Uploaded)
        {
            DownloadPercent = 100;
            IsProgressKnown = true;
            if (total > 0) SetTransferText(total, total);
        }
    }
}
