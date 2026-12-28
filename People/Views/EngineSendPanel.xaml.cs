using System;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using People.Core.Engine;
using Windows.System;
using Windows.UI.Core;

namespace People.Views;

/// <summary>
/// The files about to be sent (plan-09 D4b): the view of <see cref="Composer.Attached"/>, made the first
/// time files are attached. What it shows and sends is the composer's; this class only handles keys,
/// focus and its buttons. Add asks the chat for its picker, which owns the window's handle.
/// </summary>
public sealed partial class EngineSendPanel : UserControl
{
    private Composer? _composer;
    private bool _composing;

    public EngineSendPanel() => InitializeComponent();

    /// <summary>Add: the chat opens the picker for photos and videos.</summary>
    public event EventHandler? AddRequested;

    /// <summary>The panel closed, sent or not: the chat puts the focus back in its box.</summary>
    public event EventHandler? Closed;

    /// <summary>Whether Enter sends, as the message box's setting says (UX-CHAT-20).</summary>
    public bool EnterSends { get; set; } = true;

    public Attachments Attached => _composer?.Attached ?? Empty;

    private static readonly Attachments Empty = new();

    /// <summary>The chat's composer: set once, as the panel is made.</summary>
    public Composer? Composer
    {
        get => _composer;
        set
        {
            if (_composer is not null) _composer.Attached.PropertyChanged -= OnAttachedChanged;
            _composer = value;
            if (_composer is not null) _composer.Attached.PropertyChanged += OnAttachedChanged;
            Bindings.Update();
        }
    }

    /// <summary>Shown: the caption box takes the focus, to type at once.</summary>
    public void Show()
    {
        Visibility = Visibility.Visible;
        CaptionBox.Focus(FocusState.Programmatic);
    }

    public void Hide() => Visibility = Visibility.Collapsed;

    /// <summary>Sent, closed, or the chat changed (the composer closes it then): the panel goes.</summary>
    private void OnAttachedChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Attachments.IsOpen) && !Attached.IsOpen) Hide();
    }


    // x:Bind calls these on the panel.
    public string Title(AttachedFile? file) => file?.Name ?? string.Empty;

    public Visibility IsVideo(AttachedFile? file) => file is { IsVideo: true, HasPicture: true } ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ShowsCard(AttachedFile? file) => file is not null && !file.HasPicture ? Visibility.Visible : Visibility.Collapsed;

    public string Glyph(AttachedFile? file) => FileGlyph(file?.Kind ?? OutgoingKind.Document);

    /// <summary>A file's glyph: a document, a sound, a video before its frame is made.</summary>
    public static string FileGlyph(OutgoingKind kind) => kind switch
    {
        OutgoingKind.Audio or OutgoingKind.Voice => "\uE8D6",
        OutgoingKind.Video => "\uE714",
        OutgoingKind.Image => "\uE91B",
        _ => "\uE8A5",
    };

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Close_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // Esc ends an IME's composition first.
        if (_composing) return;
        args.Handled = true;
        Close();
    }

    /// <summary>Esc or Close: the files go and the first caption is back in the message box.</summary>
    private void Close()
    {
        _composer?.CloseAttachments();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void Send_Click(object sender, RoutedEventArgs e) => Send();

    private void Send()
    {
        if (_composer is not { } composer) return;
        _ = composer.SendFilesAsync();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void Add_Click(object sender, RoutedEventArgs e) => AddRequested?.Invoke(this, EventArgs.Empty);

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AttachedFile file) Remove(file);
    }

    private void Strip_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Delete || Attached.Selected is not { } file) return;
        e.Handled = true;
        Remove(file);
    }

    private void Remove(AttachedFile file)
    {
        // The last one closes the panel as Esc does: the first caption is back in the message box.
        if (Attached.Files.Count == 1) Close();
        else Attached.Remove(file);
    }

    private void CaptionBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || _composing || !EnterSends) return;
        var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
        if ((shift & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down) return;
        e.Handled = true;
        Send();
    }

    private void CaptionBox_CompositionStarted(TextBox sender, TextCompositionStartedEventArgs args) => _composing = true;

    private void CaptionBox_CompositionEnded(TextBox sender, TextCompositionEndedEventArgs args) => _composing = false;
}
