using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using People.Core.Interfaces;
using System.Collections.ObjectModel;
using System.Threading;

namespace People.ViewModels;

public partial class SettingsViewModel : ViewModelBase
{
    private readonly ISettingsService _settingsService;
    private readonly People.Core.Engine.CoreChoice _core;
    private readonly ITrayIconService? _tray;
    private readonly IThemeService _themeService;
    private readonly IStartupService? _startupService;
    private readonly SemaphoreSlim _startupLock = new(1, 1);
    private bool _isUpdatingStartup;

    [ObservableProperty]
    public partial string SelectedTheme { get; set; } = "Default";
    
    [ObservableProperty]
    public partial string SelectedBackdrop { get; set; } = "Mica";
    
    [ObservableProperty]
    public partial bool IsWhatsAppEnabled { get; set; } = true;

    [ObservableProperty]
    public partial bool IsWhatsAppTestingMode { get; set; } = false;

    /// <summary>Demo mode exists only in Debug builds (plan-01 §5, SEC-REL-01).</summary>
#if DEBUG
    public bool IsTestingModeAvailable => true;
#else
    public bool IsTestingModeAvailable => false;
#endif

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SignedInVisibility))]
    [NotifyPropertyChangedFor(nameof(NotSignedInVisibility))]
    public partial bool IsWhatsAppSignedIn { get; set; }

    [ObservableProperty]
    public partial string WhatsAppUserName { get; set; } = "Not signed in";

    [ObservableProperty]
    public partial string WhatsAppUserStatus { get; set; } = "No active session";

    [ObservableProperty]
    public partial Microsoft.UI.Xaml.Media.ImageSource? WhatsAppProfilePicture { get; set; }

    public Microsoft.UI.Xaml.Visibility SignedInVisibility => IsWhatsAppSignedIn ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility NotSignedInVisibility => IsWhatsAppSignedIn ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    [ObservableProperty]
    public partial bool WhatsAppAutoDownloadPhotos { get; set; } = true;

    [ObservableProperty]
    public partial bool WhatsAppAutoDownloadVideos { get; set; } = false;

    [ObservableProperty]
    public partial bool WhatsAppAutoDownloadDocuments { get; set; } = true;

    [ObservableProperty]
    public partial bool WhatsAppDoodleWallpaperEnabled { get; set; } = true;

    /// <summary>Where shared places open (plan-09 C3 decision 5): 0 Google Maps, 1 Bing Maps, 2 OpenStreetMap.</summary>
    [ObservableProperty]
    public partial int MapServiceIndex { get; set; }

    [ObservableProperty]
    public partial bool EnterSendsMessage { get; set; } = true;

    /// <summary>A link's preview above the message box, fetched by People (plan-09 D2, UX-CHAT-97): on unless turned off.</summary>
    [ObservableProperty]
    public partial bool LinkPreviews { get; set; } = true;

    [ObservableProperty]
    public partial string WhatsAppBubbleColorOption { get; set; } = "Brand";

    [ObservableProperty]
    public partial string TelegramBubbleColorOption { get; set; } = "Accent";


    [ObservableProperty]
    public partial string DiscordBubbleColorOption { get; set; } = "Accent";

    [ObservableProperty]
    public partial string SmsBubbleColorOption { get; set; } = "Accent";

    [ObservableProperty]
    public partial string SignalBubbleColorOption { get; set; } = "Accent";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartMinimized))]
    public partial bool IsFlyoutEnabled { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowUnreadBadge { get; set; } = true;

    [ObservableProperty]
    public partial bool NotificationsEnabled { get; set; } = true;

    /// <summary>Reactions to the user's own messages notify too, as on the phone (plan-09 D5a, <c>UX-NOTIF-19</c>).</summary>
    [ObservableProperty]
    public partial bool ReactionNotificationsEnabled { get; set; } = true;

    /// <summary>Notifications show what was written (<c>UX-NOTIF-09</c>, on by default; Ashish's choice of 27 Dec).</summary>
    [ObservableProperty]
    public partial bool NotificationPreviewsEnabled { get; set; } = true;

    /// <summary>"Use the new engine (preview)" (plan-09 C1). It applies at the next start.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsRestartForEngine))]
    public partial bool UseNewEngine { get; set; }

    /// <summary>The switch differs from the core this run uses: "Restart People to switch".</summary>
    public bool NeedsRestartForEngine => UseNewEngine != _core.UseEngine;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartMinimized))]
    public partial bool RunAtStartup { get; set; } = false;

    [ObservableProperty]
    public partial bool StartMinimizedOnStartup { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleStartup))]
    public partial bool IsStartupBusy { get; set; } = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleStartup))]
    [NotifyPropertyChangedFor(nameof(HasStartupNotice))]
    [NotifyPropertyChangedFor(nameof(StartupNoticeSeverity))]
    [NotifyPropertyChangedFor(nameof(StartupNoticeTitle))]
    [NotifyPropertyChangedFor(nameof(StartupNoticeMessage))]
    [NotifyPropertyChangedFor(nameof(OpenStartupSettingsVisibility))]
    public partial StartupState StartupStatus { get; set; } = StartupState.Disabled;

    public bool CanToggleStartup => !IsStartupBusy && StartupStatus is StartupState.Enabled or StartupState.Disabled;
    public bool CanStartMinimized => RunAtStartup && IsFlyoutEnabled;
    public bool HasStartupNotice => StartupStatus is StartupState.DisabledByUser or StartupState.DisabledByPolicy or StartupState.EnabledByPolicy or StartupState.Unavailable;

    public InfoBarSeverity StartupNoticeSeverity => StartupStatus switch
    {
        StartupState.DisabledByUser or StartupState.Unavailable => InfoBarSeverity.Warning,
        _ => InfoBarSeverity.Informational
    };

    public string StartupNoticeTitle => StartupStatus switch
    {
        StartupState.DisabledByUser => People.Helpers.AppStrings.Get("StartupNoticeOffTitle"),
        StartupState.DisabledByPolicy => People.Helpers.AppStrings.Get("StartupNoticePolicyOffTitle"),
        StartupState.EnabledByPolicy => People.Helpers.AppStrings.Get("StartupNoticePolicyOnTitle"),
        StartupState.Unavailable => People.Helpers.AppStrings.Get("StartupNoticeUnavailableTitle"),
        _ => string.Empty
    };

    public string StartupNoticeMessage => StartupStatus switch
    {
        StartupState.DisabledByUser => People.Helpers.AppStrings.Get("StartupNoticeOffText"),
        StartupState.DisabledByPolicy => People.Helpers.AppStrings.Get("StartupNoticePolicyOffText"),
        StartupState.EnabledByPolicy => People.Helpers.AppStrings.Get("StartupNoticePolicyOnText"),
        StartupState.Unavailable => People.Helpers.AppStrings.Get("StartupNoticeUnavailableText"),
        _ => string.Empty
    };

    public Visibility OpenStartupSettingsVisibility => StartupStatus == StartupState.DisabledByUser
        ? Visibility.Visible
        : Visibility.Collapsed;
    public int SelectedThemeIndex
    {
        get => SelectedTheme switch { "Light" => 0, "Dark" => 1, _ => 2 };
        set => SelectedTheme = value switch { 0 => "Light", 1 => "Dark", _ => "Default" };
    }
    public string SelectedThemeDisplay => SelectedTheme switch { "Light" => "Light", "Dark" => "Dark", _ => "Use system setting" };

    public int SelectedBackdropIndex
    {
        get => SelectedBackdrop switch { "Mica" => 0, "Desktop Acrylic" => 1, "Mica Alt" => 2, _ => 3 };
        set => SelectedBackdrop = value switch { 0 => "Mica", 1 => "Desktop Acrylic", 2 => "Mica Alt", _ => "None" };
    }
    public string SelectedBackdropDisplay => SelectedBackdrop switch { "Desktop Acrylic" => "Acrylic", "Mica Alt" => "Mica Alt", "None" => "None", _ => "Mica" };

    [ObservableProperty]
    public partial string SelectedFlyoutBackdrop { get; set; } = "AcrylicBase";

    public int SelectedFlyoutBackdropIndex
    {
        get => SelectedFlyoutBackdrop == "AcrylicThin" ? 1 : 0;
        set => SelectedFlyoutBackdrop = value == 1 ? "AcrylicThin" : "AcrylicBase";
    }
    public string SelectedFlyoutBackdropDisplay => SelectedFlyoutBackdrop == "AcrylicThin" ? "Acrylic thin" : "Acrylic base";

    public string AppVersion
    {
        get
        {
            try
            {
                var v = Windows.ApplicationModel.Package.Current.Id.Version;
                return $"Version {v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
            }
            catch
            {
                return "Version 1.0.0.0";
            }
        }
    }

    public int WhatsAppBubbleColorIndex
    {
        get => WhatsAppBubbleColorOption == "Brand" ? 0 : 1;
        set => WhatsAppBubbleColorOption = value == 0 ? "Brand" : "Accent";
    }
    public string WhatsAppBubbleColorDisplay => WhatsAppBubbleColorOption == "Brand" ? "WhatsApp default" : "Use system setting";

    public int TelegramBubbleColorIndex
    {
        get => TelegramBubbleColorOption == "Brand" ? 0 : 1;
        set => TelegramBubbleColorOption = value == 0 ? "Brand" : "Accent";
    }
    public string TelegramBubbleColorDisplay => TelegramBubbleColorOption == "Brand" ? "Telegram default" : "Use system setting";

    public int DiscordBubbleColorIndex
    {
        get => DiscordBubbleColorOption == "Brand" ? 0 : 1;
        set => DiscordBubbleColorOption = value == 0 ? "Brand" : "Accent";
    }
    public string DiscordBubbleColorDisplay => DiscordBubbleColorOption == "Brand" ? "Discord default" : "Use system setting";

    public int SmsBubbleColorIndex
    {
        get => SmsBubbleColorOption == "Brand" ? 0 : 1;
        set => SmsBubbleColorOption = value == 0 ? "Brand" : "Accent";
    }
    public string SmsBubbleColorDisplay => SmsBubbleColorOption == "Brand" ? "SMS default" : "Use system setting";

    public int SignalBubbleColorIndex
    {
        get => SignalBubbleColorOption == "Brand" ? 0 : 1;
        set => SignalBubbleColorOption = value == 0 ? "Brand" : "Accent";
    }
    public string SignalBubbleColorDisplay => SignalBubbleColorOption == "Brand" ? "Signal default" : "Use system setting";

    public ObservableCollection<string> Themes { get; } = new() { "Light", "Dark", "Default" };
    public ObservableCollection<string> Backdrops { get; } = new() { "Mica", "Desktop Acrylic", "Mica Alt", "None" };
    public ObservableCollection<string> ColorOptions { get; } = new() { "Accent", "Brand" };

    [RelayCommand]
    private void TestNotification()
    {
        var notificationService = App.Current.Services.GetRequiredService<INotificationService>();
        notificationService.ShowToast("Test notification", "Notifications are active in People.");
    }

    [RelayCommand]
    private async Task OpenSystemStartupSettingsAsync()
    {
        if (_startupService != null && !await _startupService.OpenSystemStartupSettingsAsync())
        {
            ActionFailed?.Invoke(this, SettingsActionFailure.OpenWindowsSettings);
        }
    }

    /// <summary>
    /// An action the user started from Settings failed; the page tells them in a dialog
    /// (UX-CTRL-08, notices report S2 and S3). Raised on the UI thread.
    /// </summary>
    public event EventHandler<SettingsActionFailure>? ActionFailed;

    /// <summary>
    /// Windows blocks People's notifications: the page shows a warning bar with "Open settings"
    /// (UX-NOTIF-16, notices report S1). Refreshed by <see cref="RefreshNotificationState"/>.
    /// </summary>
    [ObservableProperty]
    public partial bool AreNotificationsBlocked { get; set; }

    /// <summary>
    /// Windows raises no event when the user changes the setting, so the page calls this when it
    /// opens and whenever the window is activated again (for example back from Windows Settings).
    /// </summary>
    public void RefreshNotificationState()
    {
        AreNotificationsBlocked = App.Current.Services.GetService<INotificationService>()?.AreNotificationsBlockedBySystem ?? false;
    }

    [RelayCommand]
    private Task OpenWindowsColorSettingsAsync() => LaunchWindowsSettingsUriAsync("ms-settings:colors");

    [RelayCommand]
    private Task OpenWindowsNotificationSettingsAsync() => LaunchWindowsSettingsUriAsync("ms-settings:notifications");

    private async Task LaunchWindowsSettingsUriAsync(string uri)
    {
        bool opened;
        try
        {
            opened = await Windows.System.Launcher.LaunchUriAsync(new Uri(uri));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Opening a Windows Settings page failed");
            opened = false;
        }
        if (!opened) ActionFailed?.Invoke(this, SettingsActionFailure.OpenWindowsSettings);
    }

    [RelayCommand]
    private async Task LogoutAsync()
    {
        bool isTesting = _settingsService.GetValue<bool>("WhatsAppTestingMode", false);
        if (isTesting)
        {
            _settingsService.SetValue("WhatsAppTestingMode", false);
        }
        else
        {
            var provider = App.Current.Services.GetService<IMessagingProvider>();
            if (provider is IWhatsAppProvider waProvider)
            {
                await waProvider.SignOutAsync();
            }
        }

        RefreshWhatsAppAuthStatus();

        var navService = App.Current.Services.GetRequiredService<INavigationService>();
        navService.NavigateTo("Chats", "WhatsApp");

        var chatListVm = App.Current.Services.GetService<ChatListViewModel>();
        chatListVm?.PrepareForReauthentication();
    }

    public void RefreshWhatsAppAuthStatus()
    {
        var provider = App.Current.Services.GetService<IMessagingProvider>();
        bool isTesting = _settingsService.GetValue<bool>("WhatsAppTestingMode", false);
        bool isAuth = false;
        if (provider is IWhatsAppProvider wa)
        {
            isAuth = wa.IsAuthenticated;
        }

        if (isTesting)
        {
            IsWhatsAppSignedIn = true;
            WhatsAppUserName = "Demo user";
            WhatsAppUserStatus = "Demo mode";
            try
            {
                WhatsAppProfilePicture = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/ProfilePictures/ProfilePicture1.png"));
            }
            catch
            {
                WhatsAppProfilePicture = null;
            }
        }
        else if (isAuth && provider is IWhatsAppProvider waProvider)
        {
            IsWhatsAppSignedIn = true;
            var name = waProvider.GetContactName("self") 
                       ?? waProvider.GetPushName("self") 
                       ?? waProvider.GetPhoneNumber("self");
            WhatsAppUserName = !string.IsNullOrWhiteSpace(name) ? name : Environment.UserName;
            WhatsAppUserStatus = "Connected";

            _ = Task.Run(async () =>
            {
                try
                {
                    var picUrl = await waProvider.GetProfilePictureUrlAsync("self");
                    if (!string.IsNullOrEmpty(picUrl))
                    {
                        App.Current.MainWindow?.DispatcherQueue?.TryEnqueue(() =>
                        {
                            WhatsAppProfilePicture = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(picUrl));
                        });
                    }
                }
                catch { }
            });
        }
        else
        {
            IsWhatsAppSignedIn = false;
            WhatsAppUserName = "Not signed in";
            WhatsAppUserStatus = "No active session";
            WhatsAppProfilePicture = null;
        }

        OnPropertyChanged(nameof(SignedInVisibility));
        OnPropertyChanged(nameof(NotSignedInVisibility));
    }

    private readonly IDiagnosticsService _diagnostics;

    /// <summary>Settings → About → Logs (plan-01 §4).</summary>
    [RelayCommand]
    private async Task OpenLogsFolderAsync()
    {
        bool opened;
        try
        {
            opened = await _diagnostics.OpenLogFolderAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Opening the logs folder failed");
            opened = false;
        }
        if (!opened) ActionFailed?.Invoke(this, SettingsActionFailure.OpenLogsFolder);
    }

    /// <summary>
    /// The text "Copy diagnostics" shows before anything is copied (SEC-LOG-08).
    /// The view shows it and copies only when the user confirms.
    /// </summary>
    /// <returns>The report, or null if it couldn't be built (the failure is logged).</returns>
    public async Task<string?> BuildDiagnosticsReportAsync(CancellationToken ct = default)
    {
        try
        {
            return await _diagnostics.BuildReportAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Building the diagnostics report failed");
            return null;
        }
    }

    private readonly ILogger<SettingsViewModel> _logger;

    public SettingsViewModel(ISettingsService settingsService, IThemeService themeService, IDiagnosticsService diagnostics, ILogger<SettingsViewModel> logger, IStartupService? startupService = null, People.Core.Engine.CoreChoice? core = null, ITrayIconService? tray = null)
    {
        _core = core ?? new People.Core.Engine.CoreChoice(false);
        _tray = tray;
        _settingsService = settingsService;
        _themeService = themeService;
        _diagnostics = diagnostics;
        _logger = logger;
        _startupService = startupService ?? App.Current.Services.GetService<IStartupService>();

        _settingsService.SettingChanged += OnSettingChanged;
        
        LoadSettings();
    }

    private void OnSettingChanged(object? sender, string key)
    {
        if (key == "WhatsAppTestingMode")
        {
            var val = _settingsService.GetValue<bool>("WhatsAppTestingMode", false);
            if (IsWhatsAppTestingMode != val)
            {
                _isInitializing = true;
                IsWhatsAppTestingMode = val;
                _isInitializing = false;
            }
            RefreshWhatsAppAuthStatus();
        }
    }

                private bool _isInitializing = true;

    private void LoadSettings()
    {
        SelectedTheme = _settingsService.GetValue<string>("AppTheme") ?? "Default";
        SelectedBackdrop = _settingsService.GetValue<string>("AppBackdrop") ?? "Mica";
        SelectedFlyoutBackdrop = _settingsService.GetValue<string>("FlyoutBackdrop") ?? "AcrylicBase";
        IsWhatsAppEnabled = _settingsService.GetValue<bool>("WhatsAppEnabled", true);
        IsWhatsAppTestingMode = _settingsService.GetValue<bool>("WhatsAppTestingMode", false);
        WhatsAppAutoDownloadPhotos = _settingsService.GetValue<bool>("WhatsAppAutoDownloadPhotos", true);
        WhatsAppAutoDownloadVideos = _settingsService.GetValue<bool>("WhatsAppAutoDownloadVideos", false);
        WhatsAppAutoDownloadDocuments = _settingsService.GetValue<bool>("WhatsAppAutoDownloadDocuments", true);
        WhatsAppDoodleWallpaperEnabled = _settingsService.GetValue<bool>("WhatsAppDoodleWallpaper", true);
        MapServiceIndex = (int)People.Core.Engine.MapLinks.Parse(_settingsService.GetValue<string>(People.Core.Engine.MapLinks.SettingKey));
        EnterSendsMessage = _settingsService.GetValue<bool>("EnterSendsMessage", true);
        LinkPreviews = _settingsService.GetValue<bool>(People.Core.Engine.LinkPreviews.Setting, true);
        IsFlyoutEnabled = _settingsService.GetValue<bool>("FlyoutEnabled", true);
        ShowUnreadBadge = _settingsService.GetValue<bool>("ShowUnreadBadge", true);
        UseNewEngine = _settingsService.GetValue<bool>(People.Core.Engine.CoreChoice.SettingKey, false);
        NotificationsEnabled = _settingsService.GetValue<bool>("NotificationsEnabled", true);
        ReactionNotificationsEnabled = _settingsService.GetValue<bool>(People.Core.Engine.EngineNotifications.ReactionsSetting, true);
        NotificationPreviewsEnabled = _settingsService.GetValue<bool>(People.Core.Engine.EngineNotifications.PreviewsSetting, true);
        StartMinimizedOnStartup = _settingsService.GetValue<bool>("StartMinimizedOnStartup", true);
        WhatsAppBubbleColorOption = _settingsService.GetValue<bool>("BrandColor_WhatsApp", true) ? "Brand" : "Accent";
        TelegramBubbleColorOption = _settingsService.GetValue<bool>("BrandColor_Telegram", false) ? "Brand" : "Accent";
        DiscordBubbleColorOption = _settingsService.GetValue<bool>("BrandColor_Discord", false) ? "Brand" : "Accent";
        SignalBubbleColorOption = _settingsService.GetValue<bool>("BrandColor_Signal", false) ? "Brand" : "Accent";
        SmsBubbleColorOption = _settingsService.GetValue<bool>("BrandColor_SMS", false) ? "Brand" : "Accent";
        
        RefreshWhatsAppAuthStatus();
        _ = RefreshStartupStateAsync();

        _isInitializing = false;
    }

    public async Task RefreshStartupStateAsync()
    {
        if (_startupService == null)
        {
            ApplyStartupState(StartupState.Unavailable);
            return;
        }

        var state = await _startupService.GetStateAsync();
        var dq = App.Current.MainWindow?.DispatcherQueue;
        if (dq != null && !dq.HasThreadAccess)
        {
            dq.TryEnqueue(() => ApplyStartupState(state));
        }
        else
        {
            ApplyStartupState(state);
        }
    }

    private void ApplyStartupState(StartupState state)
    {
        _isUpdatingStartup = true;
        try
        {
            StartupStatus = state;
            RunAtStartup = state is StartupState.Enabled or StartupState.EnabledByPolicy;
        }
        finally
        {
            _isUpdatingStartup = false;
        }
    }

    private async Task ApplyStartupPreferenceAsync(bool enable)
    {
        if (_startupService == null)
        {
            ApplyStartupState(StartupState.Unavailable);
            return;
        }

        await _startupLock.WaitAsync();
        try
        {
            IsStartupBusy = true;
            var newState = await _startupService.SetEnabledAsync(enable);
            ApplyStartupState(newState);
        }
        finally
        {
            IsStartupBusy = false;
            _startupLock.Release();
        }
    }

    partial void OnSelectedThemeChanged(string value) { if (!_isInitializing) { _themeService.SetTheme(value); _settingsService.SetValue("AppTheme", value); } OnPropertyChanged(nameof(SelectedThemeIndex)); OnPropertyChanged(nameof(SelectedThemeDisplay)); }

    partial void OnSelectedBackdropChanged(string value) { if (!_isInitializing) { _themeService.SetBackdrop(value); _settingsService.SetValue("AppBackdrop", value); } OnPropertyChanged(nameof(SelectedBackdropIndex)); OnPropertyChanged(nameof(SelectedBackdropDisplay)); }

    partial void OnSelectedFlyoutBackdropChanged(string value) { if (!_isInitializing) _settingsService.SetValue("FlyoutBackdrop", value); OnPropertyChanged(nameof(SelectedFlyoutBackdropIndex)); OnPropertyChanged(nameof(SelectedFlyoutBackdropDisplay)); }

    partial void OnIsWhatsAppEnabledChanged(bool value) { if (!_isInitializing) _settingsService.SetValue("WhatsAppEnabled", value); }

    partial void OnIsWhatsAppTestingModeChanged(bool value)
    {
#if DEBUG
        if (!_isInitializing) _settingsService.SetValue("WhatsAppTestingMode", value);
#endif
    }

    partial void OnMapServiceIndexChanged(int value)
    {
        if (!_isInitializing && Enum.IsDefined((People.Core.Engine.MapService)value))
        {
            _settingsService.SetValue(People.Core.Engine.MapLinks.SettingKey, ((People.Core.Engine.MapService)value).ToString());
        }
    }

    partial void OnWhatsAppAutoDownloadPhotosChanged(bool value) { if (!_isInitializing) _settingsService.SetValue("WhatsAppAutoDownloadPhotos", value); }

    partial void OnWhatsAppAutoDownloadVideosChanged(bool value) { if (!_isInitializing) _settingsService.SetValue("WhatsAppAutoDownloadVideos", value); }

    partial void OnWhatsAppAutoDownloadDocumentsChanged(bool value) { if (!_isInitializing) _settingsService.SetValue("WhatsAppAutoDownloadDocuments", value); }

    partial void OnWhatsAppDoodleWallpaperEnabledChanged(bool value) { if (!_isInitializing) _settingsService.SetValue("WhatsAppDoodleWallpaper", value); }

    partial void OnEnterSendsMessageChanged(bool value) { if (!_isInitializing) _settingsService.SetValue("EnterSendsMessage", value); }
    partial void OnLinkPreviewsChanged(bool value) { if (!_isInitializing) _settingsService.SetValue(People.Core.Engine.LinkPreviews.Setting, value); }

    partial void OnIsFlyoutEnabledChanged(bool value) { if (!_isInitializing) _settingsService.SetValue("FlyoutEnabled", value); }

    partial void OnShowUnreadBadgeChanged(bool value) { if (!_isInitializing) _settingsService.SetValue("ShowUnreadBadge", value); }

    partial void OnNotificationsEnabledChanged(bool value) { if (!_isInitializing) _settingsService.SetValue("NotificationsEnabled", value); }
    partial void OnReactionNotificationsEnabledChanged(bool value) { if (!_isInitializing) _settingsService.SetValue(People.Core.Engine.EngineNotifications.ReactionsSetting, value); }
    partial void OnNotificationPreviewsEnabledChanged(bool value) { if (!_isInitializing) _settingsService.SetValue(People.Core.Engine.EngineNotifications.PreviewsSetting, value); }

    partial void OnUseNewEngineChanged(bool value) { if (!_isInitializing) _settingsService.SetValue(People.Core.Engine.CoreChoice.SettingKey, value); }

    /// <summary>Quits cleanly and starts again with the other core.</summary>
    [RelayCommand]
    private void RestartApp() => _tray?.RestartApplication();

    partial void OnRunAtStartupChanged(bool value)
    {
        if (!_isInitializing && !_isUpdatingStartup)
        {
            _ = ApplyStartupPreferenceAsync(value);
        }
    }

    partial void OnStartMinimizedOnStartupChanged(bool value) { if (!_isInitializing) _settingsService.SetValue("StartMinimizedOnStartup", value); }

    partial void OnWhatsAppBubbleColorOptionChanged(string value) { if (!_isInitializing) _settingsService.SetValue("BrandColor_WhatsApp", value == "Brand"); }

    partial void OnTelegramBubbleColorOptionChanged(string value) { if (!_isInitializing) _settingsService.SetValue("BrandColor_Telegram", value == "Brand"); }

    partial void OnDiscordBubbleColorOptionChanged(string value) { if (!_isInitializing) _settingsService.SetValue("BrandColor_Discord", value == "Brand"); }

    partial void OnSignalBubbleColorOptionChanged(string value) { if (!_isInitializing) _settingsService.SetValue("BrandColor_Signal", value == "Brand"); }

    partial void OnSmsBubbleColorOptionChanged(string value) { if (!_isInitializing) _settingsService.SetValue("BrandColor_SMS", value == "Brand"); }
}

/// <summary>Which Settings action failed (<see cref="SettingsViewModel.ActionFailed"/>).</summary>
public enum SettingsActionFailure
{
    OpenLogsFolder,
    OpenWindowsSettings,
}