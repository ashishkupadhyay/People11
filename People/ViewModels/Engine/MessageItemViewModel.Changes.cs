using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// What a bubble shows of the user's changes that wait for WhatsApp (plan-09 D2b, REL-SEND-05): the
/// clock beside "Edited" for new words, and "Deleting…" with the clock for a delete for everyone; a
/// reaction, a star and a pin show at once without one, as on the phone. Also the React button beside
/// the bubble, made only while the pointer or keyboard focus is on it (UX-KBD-10).
/// </summary>
public sealed partial class MessageItemViewModel
{
    /// <summary>"Deleting…": deleted for everyone, until WhatsApp has it.</summary>
    [ObservableProperty] public partial bool IsDeleting { get; private set; }

    /// <summary>The clock on the time's line: a change of the user's waits for WhatsApp.</summary>
    [ObservableProperty] public partial bool ShowChangeClock { get; private set; }

    /// <summary>The React button beside the bubble: set by the view on hover and keyboard focus.</summary>
    [ObservableProperty] public partial bool ShowsReactButton { get; set; }

    private void ShowChanges(MessageRow row, bool deleting)
    {
        IsDeleting = deleting;
        ShowChangeClock = deleting || row.Pending.HasFlag(PendingChange.Edit) && row.IsEdited;
    }
}
