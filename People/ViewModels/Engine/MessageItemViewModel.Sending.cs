using People.Core.Models;

namespace People.ViewModels.Engine;

/// <summary>
/// The user's message that wasn't sent (plan-09 D1, UX-CHAT-29): WhatsApp refused it, or it failed
/// on an up connection for about two hours. The row under the bubble says so and offers Try again and
/// Delete. A message waiting for a connection isn't this: it keeps its clock.
/// </summary>
public sealed partial class MessageItemViewModel
{
    public bool IsNotSent => IsMine && Status == MessageStatus.Failed;

    partial void OnStatusChanged(MessageStatus value)
    {
        OnPropertyChanged(nameof(IsNotSent));
        // A file's failure shows where its progress was (D4b).
        OnPropertyChanged(nameof(ShowsRetry));
    }
}
