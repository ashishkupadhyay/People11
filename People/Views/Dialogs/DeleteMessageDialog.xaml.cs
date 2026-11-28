using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace People.Views.Dialogs;

public sealed partial class DeleteMessageDialog : ContentDialog
{
    public bool CanDeleteForEveryone { get; }
    public bool DeleteForEveryone => CanDeleteForEveryone && ScopeRadioButtons.SelectedIndex == 0;

    public DeleteMessageDialog(bool canDeleteForEveryone)
    {
        CanDeleteForEveryone = canDeleteForEveryone;
        InitializeComponent();

        if (canDeleteForEveryone)
        {
            PromptTextBlock.Text = "Are you sure you want to delete this message?";
            ScopeRadioButtons.Visibility = Visibility.Visible;
            PrimaryButtonText = "Delete";
        }
        else
        {
            PromptTextBlock.Text = "Are you sure you want to delete this message from your chat history?";
            ScopeRadioButtons.Visibility = Visibility.Collapsed;
            PrimaryButtonText = "Delete for me";
        }
    }
}
