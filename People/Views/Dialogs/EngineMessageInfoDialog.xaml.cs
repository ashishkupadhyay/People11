using Microsoft.UI.Xaml.Controls;
using People.Helpers;
using People.ViewModels.Engine;

namespace People.Views.Dialogs;

/// <summary>Message info of the new core (UX-CHAT-115), as a dialog; its view model reads and keeps it current.</summary>
public sealed partial class EngineMessageInfoDialog : ContentDialog
{
    public EngineMessageInfoDialog(MessageInfoViewModel info)
    {
        Info = info;
        InitializeComponent();
        DialogWidth.Keep(this, Body);
    }

    public MessageInfoViewModel Info { get; }
}
