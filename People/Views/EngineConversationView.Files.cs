using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using People.Core.Engine;
using People.Helpers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace People.Views;

/// <summary>
/// Sending files, the view's part (plan-09 D4b, UX-CHAT-21): the attach button's pickers, paste in
/// the message box and drop on the chat all hand their files to the composer, which checks them
/// (UX-CHAT-33) and opens the panel. Only paths and sizes are read here; a pasted picture is written
/// once to the app's temporary folder. Files' names are never logged (SEC-LOG-01).
/// </summary>
public sealed partial class EngineConversationView
{
    private bool _attaching;

    // x:Bind calls these on the view.
    public Visibility ShowsAttach(bool canWrite, bool editing) => canWrite && !editing ? Visibility.Visible : Visibility.Collapsed;

    public string FilesProblemText(EngineError? problem, int filesNotSent) => filesNotSent switch
    {
        0 => ProblemText(problem),
        1 => AppStrings.Get("EngineFileNotSent"),
        _ => string.Format(System.Globalization.CultureInfo.CurrentCulture, AppStrings.Get("EngineFilesNotSent"), filesNotSent),
    };

    public string PreparingText(int videos) => videos == 1
        ? AppStrings.Get("EngineVideoPreparing")
        : string.Format(System.Globalization.CultureInfo.CurrentCulture, AppStrings.Get("EngineVideosPreparing"), videos);

    private void AttachMedia_Click(object sender, RoutedEventArgs e) => _ = PickAsync(asDocuments: false);

    private void AttachDocument_Click(object sender, RoutedEventArgs e) => _ = PickAsync(asDocuments: true);

    private void SendPanel_AddRequested(object? sender, EventArgs e) => _ = PickAsync(asDocuments: false);

    /// <summary>
    /// The picker, several at once: photos and videos, or any file as a document (UX-CHAT-30). Called
    /// without waiting, so it observes every failure itself (ARCH-THREAD-08): the d8 retest's picker did
    /// nothing, its error lost in the task.
    /// </summary>
    private async Task PickAsync(bool asDocuments)
    {
        if (_attaching || XamlRoot?.ContentIslandEnvironment is not { } environment) return;
        _attaching = true;
        var count = 0;
        try
        {
            var picker = new FileOpenPicker { ViewMode = asDocuments ? PickerViewMode.List : PickerViewMode.Thumbnail };
            if (asDocuments)
            {
                picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                picker.FileTypeFilter.Add("*");
            }
            else
            {
                picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
                foreach (var type in Attachments.MediaExtensions) picker.FileTypeFilter.Add(type);
            }
            WinRT.Interop.InitializeWithWindow.Initialize(picker, Microsoft.UI.Win32Interop.GetWindowFromWindowId(environment.AppWindowId));
            var picked = await picker.PickMultipleFilesAsync();
            count = picked?.Count ?? 0;
            if (count > 0) await AttachAsync(await CandidatesAsync(picked!), asDocuments);
        }
        catch (Exception ex)
        {
            AttachFailed(ex, count);
        }
        finally
        {
            _attaching = false;
        }
    }

    /// <summary>
    /// Ctrl+V in the box: files copied in Explorer, or a copied picture. Text pastes as always, so the
    /// box's own paste is left alone unless the clipboard has files or a picture and no text.
    /// </summary>
    private async void OnMessageBoxPaste(object sender, TextControlPasteEventArgs e)
    {
        var content = Clipboard.GetContent();
        if (content.Contains(StandardDataFormats.Text) || !ViewModel.Composer.CanWrite) return;
        if (!content.Contains(StandardDataFormats.StorageItems) && !content.Contains(StandardDataFormats.Bitmap)) return;
        e.Handled = true;
        try
        {
            var candidates = await CandidatesAsync(content);
            // A copied picture that couldn't be read or written says so too.
            if (candidates.Count == 0 && !content.Contains(StandardDataFormats.StorageItems)) ViewModel.Composer.AttachFailed();
            else await AttachAsync(candidates, asDocuments: false);
        }
        catch (Exception ex)
        {
            // Also when the clipboard changed or its owner went away meanwhile.
            AttachFailed(ex, 1);
        }
    }

    private void Chat_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems) || !ViewModel.Composer.CanWrite || ViewModel.Composer.IsEditing) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = AppStrings.Get("EngineDropCaption");
        e.Handled = true;
    }

    private async void Chat_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var deferral = e.GetDeferral();
        var count = 1;
        try
        {
            var candidates = await CandidatesAsync(await e.DataView.GetStorageItemsAsync());
            count = candidates.Count;
            deferral.Complete();
            deferral = null;
            await AttachAsync(candidates, asDocuments: false);
        }
        catch (Exception ex)
        {
            AttachFailed(ex, count);
        }
        finally
        {
            deferral?.Complete();
        }
    }

    private async Task<List<CandidateFile>> CandidatesAsync(DataPackageView content)
    {
        if (content.Contains(StandardDataFormats.StorageItems)) return await CandidatesAsync(await content.GetStorageItemsAsync());
        var bitmap = await content.GetBitmapAsync();
        return await PastedAsync(bitmap) is { } pasted ? [pasted] : [];
    }

    /// <summary>Files only, in their order; folders are left out. Only their sizes are read.</summary>
    private static async Task<List<CandidateFile>> CandidatesAsync(IEnumerable<IStorageItem> items)
    {
        var files = new List<CandidateFile>();
        foreach (var file in items.OfType<StorageFile>())
        {
            if (string.IsNullOrEmpty(file.Path)) continue;
            var size = (long)(await file.GetBasicPropertiesAsync()).Size;
            files.Add(new CandidateFile(file.Path, file.Name, size));
        }
        return files;
    }

    /// <summary>A copied picture, written once as a PNG: it goes as a photo, its standard copy made from it (choice A).</summary>
    private async Task<CandidateFile?> PastedAsync(RandomAccessStreamReference bitmap)
    {
        if (ViewModel.Composer.Preparer is not { } preparer) return null;
        var path = preparer.NewPath(".png");
        try
        {
            using var input = await bitmap.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(input);
            using var software = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            using (var output = File.Create(path).AsRandomAccessStream())
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
                encoder.SetSoftwareBitmap(software);
                await encoder.FlushAsync();
            }
            return new CandidateFile(path, AppStrings.Get("EnginePastedPicture"), new FileInfo(path).Length, Temporary: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            Attachments.Drop(path, temporary: true);
            return null;
        }
    }

    /// <summary>The files go to the composer; the panel opens with them, and one dialog names what was left out.</summary>
    private async Task AttachAsync(IReadOnlyList<CandidateFile> files, bool asDocuments)
    {
        if (files.Count == 0) return;
        var added = await ViewModel.Composer.AttachAsync(files, asDocuments);
        if (ViewModel.Composer.Attached.IsOpen && !ShowSendPanel())
        {
            ViewModel.Composer.AttachFailed(files.Count);
            return;
        }
        if (added is { LeftSomethingOut: true }) await ShowLeftOutAsync(added);
    }

    /// <summary>
    /// Every way in ends here when it fails (UX-CTRL-08, ARCH-THREAD-08): logged by type and code only,
    /// never a file's name or path (SEC-LOG-01), and the line under the box says the files weren't sent.
    /// </summary>
    private void AttachFailed(Exception ex, int files)
    {
        ViewModel.Logger?.LogWarning("Attaching files failed: {Type} {HResult:X8}", ex.GetType().Name, ex.HResult);
        ViewModel.Composer.AttachFailed(files);
    }

    /// <summary>
    /// The panel is made the first time (x:Load). False when it couldn't be: WinUI keeps a deferred
    /// element's load error to itself and FindName returns nothing, which crashed the d8 retest.
    /// </summary>
    private bool ShowSendPanel()
    {
        if (SendPanel is null)
        {
            FindName(nameof(SendPanel));
            if (SendPanel is null)
            {
                ViewModel.Logger?.LogError("The send panel couldn't be made");
                return false;
            }
            SendPanel.Composer = ViewModel.Composer;
            SendPanel.AddRequested += SendPanel_AddRequested;
            SendPanel.Closed += SendPanel_Closed;
        }
        SendPanel.EnterSends = ViewModel.EnterSends;
        SendPanel.Show();
        return true;
    }

    /// <summary>Closed, sent or not: the box has the focus again, with the text back in it after Esc.</summary>
    private void SendPanel_Closed(object? sender, EventArgs e)
    {
        SendPanel?.Hide();
        if (ViewModel.Composer.CanWrite) MessageBox.Focus(FocusState.Programmatic);
    }

    /// <summary>
    /// UX-CHAT-33: one dialog for all the files just added, never one per file. A video or audio file
    /// over its limit asks, as the user must choose: "Send as document", or Cancel, which takes it out of
    /// the panel. Files over the document limit, or past 30, weren't added: the dialog says so.
    /// </summary>
    private async Task ShowLeftOutAsync(AttachResult added)
    {
        if (XamlRoot is null) return;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var lines = new StackPanel { Spacing = 12 };
        void Add(string text) => lines.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        var asking = added.Downgraded.Count > 0;
        string title;
        if (asking)
        {
            var one = added.Downgraded.Count == 1;
            title = AppStrings.Get(!one ? "EngineAsDocumentsTitle" : added.DowngradedVideo ? "AttachmentVideoTooLargeTitle" : "AttachmentAudioTooLargeTitle");
            Add(one ? AppStrings.Get("EngineAsDocumentBody") : string.Format(culture, AppStrings.Get("EngineAsDocumentsBody"), Names(added.AsDocuments)));
        }
        else
        {
            title = AppStrings.Get(added.TooLarge.Count == 1 && added.OverMost == 0 ? "AttachmentFileTooLargeTitle" : "EngineTooLargeManyTitle");
        }
        var limit = MessageText.Size(added.DocumentLimit, culture);
        if (added.TooLarge.Count == 1) Add(string.Format(culture, AppStrings.Get("EngineTooLargeBody"), limit, added.TooLarge[0]));
        else if (added.TooLarge.Count > 1) Add(string.Format(culture, AppStrings.Get("EngineTooLargeManyBody"), limit, Names(added.TooLarge)));
        if (added.OverMost > 0) Add(string.Format(culture, AppStrings.Get("EngineFilesOverMost"), Attachments.Most));
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
            RequestedTheme = ActualTheme,
            Title = title,
            Content = new ScrollViewer { Content = lines, MaxHeight = 320 },
            PrimaryButtonText = asking ? AppStrings.Get(added.Downgraded.Count == 1 ? "AttachmentSendAsDocumentButton" : "EngineAsDocumentsPrimary") : string.Empty,
            CloseButtonText = AppStrings.Get(asking ? "DialogCancel" : "AttachmentOkButton"),
            DefaultButton = asking ? ContentDialogButton.Primary : ContentDialogButton.Close,
        };
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary || !asking) return;
        }
        catch (COMException)
        {
            // Another dialog is open on this window: they stay, as documents, and can be removed in the panel.
            return;
        }
        ViewModel.Composer.TakeOut(added.Downgraded);
    }

    private static string Names(IReadOnlyList<string> names) =>
        string.Join(Environment.NewLine, names.Take(10)) + (names.Count > 10 ? Environment.NewLine + "…" : string.Empty);
}
