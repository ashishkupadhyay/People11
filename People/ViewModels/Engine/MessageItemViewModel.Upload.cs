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
        if (!IsUploading)
        {
            HdUploadProgress(phase, done, total);
            return;
        }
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

    // The HD copy of the user's video (d16, UX-CHAT-130): it follows the standard copy, quietly at the HD
    // badge's place, one number for both steps: made 0 to 50 %, uploaded 50 to 100 %. Gone or not made: no badge.

    private enum HdCopyStep { None, Making, Uploading }

    private HdCopyStep _hdStep;
    private long _hdUploadFrom = -1;

    /// <summary>"37%" beside the HD icon while the HD copy is made and uploaded; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHdProgress))]
    public partial string HdProgress { get; private set; } = string.Empty;

    public bool HasHdProgress => HdProgress.Length > 0;

    /// <summary>The HD icon: the photo or video is HD, or its HD copy is on its way.</summary>
    public bool ShowsHdBadge => IsHd || _hdStep != HdCopyStep.None;

    /// <summary>The app made <paramref name="percent"/> % of the HD copy, or ended it: <paramref name="stored"/> to upload, or none goes.</summary>
    public void SetHdCopy(int? percent, bool stored)
    {
        if (IsHd) return;
        if (percent is { } made) SetHdStep(HdCopyStep.Making, made / 2);
        else if (stored) StartHdUpload();
        else SetHdStep(HdCopyStep.None, 0);
    }

    private void StartHdUpload()
    {
        _hdUploadFrom = -1;
        SetHdStep(HdCopyStep.Uploading, 50);
    }

    /// <summary>
    /// The core's upload numbers after the standard copy went: the HD copy's (the core counts a message's
    /// copies as one, so they start at the standard copy's bytes). Also after a restart, when the core goes on
    /// with an HD copy it has (UX-CHAT-130): a video of the user's that isn't HD yet takes them as its HD copy's.
    /// While the standard copy is still uploading its ring counts both, and the badge shows no number.
    /// </summary>
    private void HdUploadProgress(UploadPhase phase, long done, long total)
    {
        if (IsHd || !IsMine || !HasPicture || Row is not { Kind: MessageKind.Video }) return;
        if (_hdStep != HdCopyStep.Uploading)
        {
            if (phase is not (UploadPhase.Preparing or UploadPhase.Uploading)) return;
            StartHdUpload();
        }
        switch (phase)
        {
            case UploadPhase.Stopped:
                SetHdStep(HdCopyStep.None, 0);
                break;
            case UploadPhase.Uploaded:
                SetHdStep(HdCopyStep.Uploading, 100);
                break;
            case UploadPhase.Uploading when total > 0:
                if (_hdUploadFrom < 0 || done < _hdUploadFrom) _hdUploadFrom = done;
                var part = total > _hdUploadFrom ? (double)(done - _hdUploadFrom) / (total - _hdUploadFrom) : 0;
                SetHdStep(HdCopyStep.Uploading, 50 + (int)(50 * Math.Clamp(part, 0, 1)));
                break;
        }
    }

    private void SetHdStep(HdCopyStep step, int percent)
    {
        var shown = ShowsHdBadge;
        _hdStep = step;
        HdProgress = step == HdCopyStep.None || (step == HdCopyStep.Uploading && IsUploading) ? string.Empty
            : string.Format(CultureInfo.CurrentCulture, AppStrings.Get("EngineHdCopyPercent"), Math.Clamp(percent, 0, 100));
        if (shown != ShowsHdBadge) OnPropertyChanged(nameof(ShowsHdBadge));
        ShowShade = ShowsShade();
    }
}
