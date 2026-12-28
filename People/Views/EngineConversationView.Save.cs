using Microsoft.UI.Xaml;
using People.ViewModels.Engine;
using Windows.Storage.Pickers;

namespace People.Views;

/// <summary>
/// "Save all" on a grid's menu (UX-CHAT-44): Windows' folder picker, then every photo and video of the
/// album goes there in one step (the view model's work); the bar says what was saved.
/// </summary>
public sealed partial class EngineConversationView
{
    private async void MenuSave_Click(object sender, RoutedEventArgs e)
    {
        if (TakeMenuItem() is not { } item || !ViewModel.CanSaveAll(item) || XamlRoot?.ContentIslandEnvironment is not { } environment) return;
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Microsoft.UI.Win32Interop.GetWindowFromWindowId(environment.AppWindowId));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        await ViewModel.SaveAllAsync(item, folder.Path);
    }
}
