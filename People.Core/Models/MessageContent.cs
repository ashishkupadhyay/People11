using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Threading;

namespace People.Core.Models;

public enum MessageContentType
{
    Text,
    Image,
    Video,
    Audio,
    Document,
    Location,
    SystemNotice
}

public class MessageContent : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private MessageContentType _type;
    public MessageContentType Type
    {
        get => _type;
        set
        {
            if (_type != value)
            {
                _type = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsImage));
                OnPropertyChanged(nameof(IsVideo));
                OnPropertyChanged(nameof(IsAudio));
                OnPropertyChanged(nameof(IsDocument));
                OnPropertyChanged(nameof(IsMedia));
                OnPropertyChanged(nameof(DisplayCaptionOrText));
                OnPropertyChanged(nameof(HasTextOrCaption));
                OnPropertyChanged(nameof(EffectiveImagePath));
                OnPropertyChanged(nameof(CaptionMaxWidth));
            }
        }
    }

    private string _text = string.Empty;
    public string Text
    {
        get => _text;
        set
        {
            if (_text != value)
            {
                _text = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayCaptionOrText));
                OnPropertyChanged(nameof(HasTextOrCaption));
            }
        }
    }

    public string? MediaUrl { get; set; }
    public string? MimeType { get; set; }
    public byte[]? ThumbnailData { get; set; }

    // Quoted reply metadata
    public string? QuotedMessageId { get; set; }
    public string? QuotedParticipant { get; set; }
    public string? QuotedText { get; set; }
    public string? QuotedSender { get; set; }

    // Media properties
    private string? _fileName;
    public string? FileName
    {
        get => _fileName;
        set
        {
            if (_fileName != value)
            {
                _fileName = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(FormattedFileType));
                OnPropertyChanged(nameof(FormattedSizeAndType));
            }
        }
    }

    private long? _fileSize;
    public long? FileSize
    {
        get => _fileSize;
        set
        {
            if (_fileSize != value)
            {
                _fileSize = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FormattedFileSize));
                OnPropertyChanged(nameof(FormattedSizeAndType));
            }
        }
    }

    private string? _thumbnailUrl;
    public string? ThumbnailUrl
    {
        get => _thumbnailUrl;
        set
        {
            if (_thumbnailUrl != value)
            {
                _thumbnailUrl = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(EffectiveImagePath));
                OnPropertyChanged(nameof(CaptionMaxWidth));
            }
        }
    }

    private string? _cachedLocalExistsPath;
    private bool _cachedLocalExistsResult;

    private string? _localFilePath;
    public string? LocalFilePath
    {
        get => _localFilePath;
        set
        {
            if (_localFilePath != value)
            {
                _localFilePath = value;
                _cachedLocalExistsPath = null;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsDownloaded));
                OnPropertyChanged(nameof(ShowDownloadIcon));
                OnPropertyChanged(nameof(EffectiveImagePath));
                OnPropertyChanged(nameof(FormattedFileType));
                OnPropertyChanged(nameof(FormattedSizeAndType));
            }
        }
    }

    private string? _caption;
    public string? Caption
    {
        get => _caption;
        set
        {
            if (_caption != value)
            {
                _caption = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(DisplayCaptionOrText));
                OnPropertyChanged(nameof(HasTextOrCaption));
            }
        }
    }

    private int? _durationSeconds;
    /// <summary>A video's or voice note's length, from the message or (sent media) the file.</summary>
    public int? DurationSeconds
    {
        get => _durationSeconds;
        set
        {
            if (_durationSeconds != value)
            {
                _durationSeconds = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FormattedDuration));
            }
        }
    }

    /// <summary>
    /// The photo's or video's width and height in pixels, as sent (plan-02 part 2e). For a photo or
    /// video this PC sends, read from the file; the other side uses them to shape the bubble.
    /// </summary>
    public int? MediaWidth { get; set; }
    public int? MediaHeight { get; set; }

    private bool _isHd;
    /// <summary>
    /// The sender sent this photo or video in HD (UX-CHAT-35): its HD copy has arrived, and opening
    /// it opens the HD file.
    /// </summary>
    public bool IsHd
    {
        get => _isHd;
        set
        {
            if (_isHd != value)
            {
                _isHd = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Formats a length as m:ss, or h:mm:ss from an hour (UX-CHAT-35).</summary>
    public static string FormatLength(int totalSeconds)
    {
        if (totalSeconds <= 0) return string.Empty;
        var t = TimeSpan.FromSeconds(totalSeconds);
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes}:{t.Seconds:00}";
    }

    // Download state properties (transient, not serialized)
    private bool _isDownloading;
    [JsonIgnore]
    public bool IsDownloading
    {
        get => _isDownloading;
        set
        {
            if (_isDownloading != value)
            {
                _isDownloading = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowDownloadIcon));
            }
        }
    }

    private double _downloadProgress;
    [JsonIgnore]
    public double DownloadProgress
    {
        get => _downloadProgress;
        set
        {
            if (Math.Abs(_downloadProgress - value) > 0.001)
            {
                _downloadProgress = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsProgressIndeterminate));
            }
        }
    }

    [JsonIgnore]
    public bool IsProgressIndeterminate => DownloadProgress <= 0.0;

    [JsonIgnore]
    public bool ShowDownloadIcon => !IsDownloading && !IsDownloaded;

    // Upload state of the user's own media message (transient, not serialized; plan-02 stage 2b,
    // UX-CHAT-32). The provider owns it and the conversation view model copies it here.
    private MediaUploadState _uploadState;
    private double _uploadProgress;
    private long _uploadSentBytes;
    private long _uploadTotalBytes;

    /// <summary>What the upload is doing; <see cref="MediaUploadState.None"/> when there is none.</summary>
    [JsonIgnore]
    public MediaUploadState UploadState => _uploadState;

    /// <summary>True while the bubble shows the upload ring with Cancel.</summary>
    [JsonIgnore]
    public bool IsUploading => MediaUploadProgress.IsActiveState(_uploadState);

    /// <summary>The ring's value, 0 to 99 (never 100 before the server has the file).</summary>
    [JsonIgnore]
    public double UploadProgress => _uploadProgress;

    /// <summary>Indeterminate while preparing, waiting, or before the first bytes are counted.</summary>
    [JsonIgnore]
    public bool IsUploadIndeterminate => _uploadState != MediaUploadState.Uploading || _uploadProgress <= 0.0;

    [JsonIgnore]
    public long UploadSentBytes => _uploadSentBytes;

    [JsonIgnore]
    public long UploadTotalBytes => _uploadTotalBytes;

    /// <summary>Shows <paramref name="upload"/> on this bubble.</summary>
    public void ApplyUpload(MediaUploadProgress upload)
    {
        var state = upload.State;
        var percent = upload.Percent;
        var sent = state == MediaUploadState.Uploading ? upload.SentBytes : 0;
        var total = state == MediaUploadState.Uploading ? upload.TotalBytes : 0;
        bool stateChanged = _uploadState != state;
        bool percentChanged = Math.Abs(_uploadProgress - percent) > 0.001;
        bool bytesChanged = _uploadSentBytes != sent || _uploadTotalBytes != total;
        if (!stateChanged && !percentChanged && !bytesChanged) return;

        bool wasIndeterminate = IsUploadIndeterminate;
        bool wasUploading = IsUploading;
        _uploadState = state;
        _uploadProgress = percent;
        _uploadSentBytes = sent;
        _uploadTotalBytes = total;
        if (stateChanged) OnPropertyChanged(nameof(UploadState));
        if (wasUploading != IsUploading) OnPropertyChanged(nameof(IsUploading));
        if (percentChanged) OnPropertyChanged(nameof(UploadProgress));
        if (bytesChanged)
        {
            OnPropertyChanged(nameof(UploadSentBytes));
            OnPropertyChanged(nameof(UploadTotalBytes));
        }
        if (wasIndeterminate != IsUploadIndeterminate) OnPropertyChanged(nameof(IsUploadIndeterminate));
    }

    [JsonIgnore]
    public CancellationTokenSource? DownloadCts { get; set; }

    // Audio Playback state (transient, not serialized)
    private bool _isPlaying;
    [JsonIgnore]
    public bool IsPlaying
    {
        get => _isPlaying;
        set
        {
            if (_isPlaying != value)
            {
                _isPlaying = value;
                OnPropertyChanged();
            }
        }
    }

    private double _playbackProgress;
    [JsonIgnore]
    public double PlaybackProgress
    {
        get => _playbackProgress;
        set
        {
            if (Math.Abs(_playbackProgress - value) > 0.05)
            {
                _playbackProgress = value;
                OnPropertyChanged();
            }
        }
    }

    private string? _playbackTimeText;
    [JsonIgnore]
    public string? PlaybackTimeText
    {
        get => _playbackTimeText;
        set
        {
            if (_playbackTimeText != value)
            {
                _playbackTimeText = value;
                OnPropertyChanged();
            }
        }
    }

    // Helpers
    public bool IsImage => Type == MessageContentType.Image;
    public bool IsVideo => Type == MessageContentType.Video;
    public bool IsAudio => Type == MessageContentType.Audio;
    public bool IsDocument => Type == MessageContentType.Document;
    public bool IsMedia => IsImage || IsVideo || IsAudio || IsDocument;

    private bool CheckLocalPathExistsCached(string path)
    {
        if (string.Equals(_cachedLocalExistsPath, path, StringComparison.Ordinal))
        {
            return _cachedLocalExistsResult;
        }
        bool exists = false;
        try
        {
            if (System.IO.File.Exists(path))
            {
                exists = true;
            }
            else
            {
                var combined = System.IO.Path.Combine(AppContext.BaseDirectory, path);
                exists = System.IO.File.Exists(combined)
                    || path.StartsWith("ms-appx:", StringComparison.OrdinalIgnoreCase)
                    || path.Contains("winui_gallery_ink_canvas", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch { }

        _cachedLocalExistsPath = path;
        _cachedLocalExistsResult = exists;
        return exists;
    }

    public bool IsDownloaded
    {
        get
        {
            if (string.IsNullOrEmpty(LocalFilePath))
                return false;

            return CheckLocalPathExistsCached(LocalFilePath);
        }
    }

    // Received names are shown with invisible and direction-changing characters removed,
    // so "invoice<RLO>fdp.exe" shows its real ".exe" ending (SEC-FILE-04, plan-01 §1).
    public string DisplayName => !string.IsNullOrWhiteSpace(FileName)
        ? People.Core.Helpers.ReceivedFilePolicy.GetDisplayName(FileName)
        :(!string.IsNullOrWhiteSpace(Caption) ? Caption : Type.ToString());

    public string? DisplayCaptionOrText
    {
        get
        {
            if (IsMedia)
            {
                return !string.IsNullOrWhiteSpace(Caption) ? Caption : null;
            }
            return !string.IsNullOrWhiteSpace(Text) ? Text : null;
        }
    }

    public bool HasTextOrCaption => !IsRevoked && !string.IsNullOrWhiteSpace(DisplayCaptionOrText);

    private bool _isRevoked;
    [JsonPropertyName("isRevoked")]
    public bool IsRevoked
    {
        get => _isRevoked || _text == "You deleted this message" || _text == "This message was deleted";
        set
        {
            if (_isRevoked != value)
            {
                _isRevoked = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasTextOrCaption));
            }
        }
    }

    [JsonIgnore]
    public double CaptionMaxWidth => (IsImage || IsVideo) ? 304 : double.PositiveInfinity;

    public string? EffectiveImagePath
    {
        get
        {
            // IMPORTANT: For video, check for extracted video thumbnail frame first, then fallback to ThumbnailUrl.
            if (Type == MessageContentType.Video)
            {
                if (!string.IsNullOrEmpty(LocalFilePath) && System.IO.Path.IsPathRooted(LocalFilePath))
                {
                    var thumbPath = People.Core.Helpers.VideoThumbnailCache.TryGetExisting(LocalFilePath);
                    if (thumbPath != null)
                        return thumbPath;
                }
                if (!string.IsNullOrEmpty(ThumbnailUrl))
                    return ThumbnailUrl;
                return null;
            }
            // Only a photo's own file is an image. A document or audio file must never reach an
            // image decoder: the photo bubble's Image is bound even while it is collapsed, and a
            // BitmapImage pointed at a 302 MB .mkv held the whole file in memory every time the
            // chat opened (Ashish, 2026-12-09). Those types show their thumbnail, if any.
            if (Type != MessageContentType.Image)
            {
                return string.IsNullOrEmpty(ThumbnailUrl) ? null : ThumbnailUrl;
            }
            if (!string.IsNullOrEmpty(LocalFilePath))
            {
                if (CheckLocalPathExistsCached(LocalFilePath))
                {
                    if (!System.IO.Path.IsPathRooted(LocalFilePath) &&
                        !LocalFilePath.StartsWith("ms-appx:", StringComparison.OrdinalIgnoreCase) &&
                        !LocalFilePath.Contains("winui_gallery_ink_canvas", StringComparison.OrdinalIgnoreCase))
                    {
                        var combined = System.IO.Path.Combine(AppContext.BaseDirectory, LocalFilePath);
                        if (System.IO.File.Exists(combined))
                            return combined;
                    }
                    return LocalFilePath;
                }
            }
            if (!string.IsNullOrEmpty(ThumbnailUrl))
                return ThumbnailUrl;
            if (!string.IsNullOrEmpty(MediaUrl) && System.IO.File.Exists(MediaUrl))
                return MediaUrl;
            return null;
        }
    }

    public string FormattedFileSize =>
        FileSize is > 0 ? FormatSize(FileSize.Value) : string.Empty;

    /// <summary>A byte count as the bubbles show sizes ("12.4 MB").</summary>
    public static string FormatSize(long byteCount)
    {
        double bytes = Math.Max(0, byteCount);
        if (bytes >= 1024 * 1024 * 1024)
            return $"{bytes / (1024 * 1024 * 1024):0.0} GB";
        if (bytes >= 1024 * 1024)
            return $"{bytes / (1024 * 1024):0.0} MB";
        if (bytes >= 1024)
            return $"{bytes / 1024:0} KB";
        return $"{bytes} B";
    }

    public string FormattedFileType
    {
        get
        {
            if (IsAudio)
            {
                return DurationSeconds.HasValue ? "Voice message" : "Audio";
            }

            var target = !string.IsNullOrWhiteSpace(FileName) ? FileName : (!string.IsNullOrWhiteSpace(LocalFilePath) ? LocalFilePath : string.Empty);
            // The extension Windows would act on, not what the name appears to end with.
            var ext = People.Core.Helpers.ReceivedFilePolicy.GetEffectiveExtension(target);
            if (string.IsNullOrEmpty(ext) && !string.IsNullOrEmpty(MimeType))
            {
                if (MimeType.Contains("pdf", StringComparison.OrdinalIgnoreCase)) ext = ".pdf";
                else if (MimeType.Contains("zip", StringComparison.OrdinalIgnoreCase)) ext = ".zip";
                else if (MimeType.Contains("word", StringComparison.OrdinalIgnoreCase)) ext = ".docx";
                else if (MimeType.Contains("excel", StringComparison.OrdinalIgnoreCase) || MimeType.Contains("spreadsheet", StringComparison.OrdinalIgnoreCase)) ext = ".xlsx";
            }

            return ext switch
            {
                ".zip" => "Compressed (zipped) Folder",
                ".rar" or ".7z" or ".tar" or ".gz" => "Compressed Archive",
                ".pdf" => "PDF Document",
                ".docx" or ".doc" => "Microsoft Word Document",
                ".xlsx" or ".xls" => "Microsoft Excel Worksheet",
                ".pptx" or ".ppt" => "Microsoft PowerPoint Presentation",
                ".txt" => "Text Document",
                ".csv" => "CSV File",
                ".json" => "JSON File",
                ".xml" => "XML Document",
                ".html" or ".htm" => "HTML Document",
                ".mp3" or ".m4a" or ".wav" or ".ogg" or ".opus" or ".flac" => "Audio File",
                ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm" => "Video File",
                ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" => "Image File",
                ".exe" => "Application",
                ".msi" => "Windows Installer Package",
                ".apk" => "Android Package",
                _ when !string.IsNullOrEmpty(ext) => $"{ext.TrimStart('.').ToUpperInvariant()} File",
                _ => "Document"
            };
        }
    }

    public string FormattedSizeAndType
    {
        get
        {
            var size = FormattedFileSize;
            var type = FormattedFileType;
            if (!string.IsNullOrEmpty(size) && !string.IsNullOrEmpty(type))
                return $"{size} • {type}";
            if (!string.IsNullOrEmpty(size))
                return size;
            return type ?? string.Empty;
        }
    }

    /// <summary>The length on a video's badge or a voice note ("0:42", "1:05:10"); empty when unknown.</summary>
    [JsonIgnore]
    public string FormattedDuration => DurationSeconds is int s && s > 0 ? FormatLength(s) : string.Empty;
}
