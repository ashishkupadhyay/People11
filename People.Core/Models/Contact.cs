using CommunityToolkit.Mvvm.ComponentModel;

namespace People.Core.Models;

public partial class Contact : ObservableObject
{
    [ObservableProperty]
    private string _id = string.Empty;

    [ObservableProperty]
    private string _platformId = string.Empty;

    [ObservableProperty]
    private string _name = string.Empty;

    public string Initials => Chat.ExtractInitials(Name);

    public string ColorSeed => !string.IsNullOrWhiteSpace(Id)
        ? Id
        : (!string.IsNullOrWhiteSpace(PhoneNumber) ? PhoneNumber : Name);

    partial void OnIdChanged(string value)
    {
        OnPropertyChanged(nameof(ColorSeed));
    }

    partial void OnNameChanged(string value)
    {
        OnPropertyChanged(nameof(Initials));
        OnPropertyChanged(nameof(ColorSeed));
    }

    partial void OnPhoneNumberChanged(string? value)
    {
        OnPropertyChanged(nameof(ColorSeed));
    }

    [ObservableProperty]
    private string? _phoneNumber;

    [ObservableProperty]
    private string? _profilePictureUrl;
}
