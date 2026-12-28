using System;
using System.IO;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using People.Core.Interfaces;
using People.Core.Interfaces.Repositories;
using People.Data;
using People.Data.Repositories;
using People.Providers;
using People.Services;
using People.ViewModels;
using Windows.Storage;

namespace People;

public partial class App : Application
{
    public Window? MainWindow { get; private set; }
    
    public new static App Current => (App)Application.Current;
    public IServiceProvider Services { get; private set; }

    private readonly People.Core.Diagnostics.RollingFileLoggerProvider _fileLogs;
    private readonly ILogger<App> _logger;

    public App()
    {
        InitializeComponent();
        _fileLogs = CreateFileLogger();
        Services = ConfigureServices(_fileLogs);
        _logger = Services.GetRequiredService<ILogger<App>>();
        People.Core.Diagnostics.PerfLog.Attach(Services.GetRequiredService<ILoggerFactory>().CreateLogger("Perf"));
        People.Core.Diagnostics.PerfLog.Milestone("services-built");
        HookCrashHandlers();
    }

    /// <summary>
    /// Rotating, redacted log files in LocalFolder\logs (plan-01 §4; SEC-LOG-02 to SEC-LOG-04).
    /// </summary>
    private static People.Core.Diagnostics.RollingFileLoggerProvider CreateFileLogger()
    {
        var localFolder = ApplicationData.Current.LocalFolder.Path;
        var key = LogRedactionKeyStore.LoadOrCreate(Path.Combine(localFolder, "diagnostics.key"));
        var redactor = key != null
            ? new People.Core.Diagnostics.LogRedactor(key)
            : People.Core.Diagnostics.LogRedactor.CreateEphemeral();
#if DEBUG
        const LogLevel minimumLevel = LogLevel.Debug;
#else
        const LogLevel minimumLevel = LogLevel.Information;
#endif
        return new People.Core.Diagnostics.RollingFileLoggerProvider(
            Path.Combine(localFolder, "logs"), redactor, minimumLevel);
    }

    /// <summary>
    /// Every unhandled exception goes through the redacting logger and is flushed before the
    /// process ends (SEC-LOG-06). Nothing is written to the Desktop, Documents or %TEMP%.
    /// Default crash behaviour is unchanged: these handlers only record what happened.
    /// </summary>
    private void HookCrashHandlers()
    {
        UnhandledException += (s, e) =>
        {
            _logger.LogCritical(e.Exception, "Unhandled exception on the UI thread");
            _fileLogs.Flush();
        };

        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                _logger.LogCritical(ex, "Unhandled exception (terminating: {IsTerminating})", e.IsTerminating);
            }
            else
            {
                _logger.LogCritical("Unhandled non-exception object (terminating: {IsTerminating})", e.IsTerminating);
            }
            _fileLogs.Flush();
        };

        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) =>
        {
            _logger.LogError(e.Exception, "Unobserved task exception");
        };

        AppDomain.CurrentDomain.ProcessExit += (s, e) =>
        {
            // SEC-FILE-06: copies made for opening files don't outlive the session.
            try { People.Helpers.ReceivedFileLauncher.CleanUp(_logger); } catch { }
            _fileLogs.Flush();
        };
    }

    private static IServiceProvider ConfigureServices(People.Core.Diagnostics.RollingFileLoggerProvider fileLogs)
    {
        var services = new ServiceCollection();

        // Data Layer
        var dbPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "people.db");
        services.AddDbContextFactory<PeopleDbContext>(options =>
            Microsoft.EntityFrameworkCore.SqliteDbContextOptionsBuilderExtensions.UseSqlite(
                options,
                $"Data Source={dbPath};Mode=ReadWriteCreate;Pooling=True;Default Timeout=5;")
                .AddInterceptors(SqlitePragmaInterceptor.Instance));
            
        services.AddSingleton<People.Core.Helpers.DeletedMessages>();
        services.AddSingleton<IChatRepository, ChatRepository>();
        services.AddSingleton<IMessageRepository, MessageRepository>();
        services.AddSingleton<IContactRepository, ContactRepository>();

        // Services
        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(fileLogs.MinimumLevel);
#if !DEBUG
            // EF Core logs every executed query at Information. In Release those lines filled
            // most of the log and the diagnostics report, pushing out the lines that matter.
            // Keep its warnings and errors only (Ashish, 2026-12-17).
            builder.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
#endif
            builder.AddDebug();
            builder.AddProvider(fileLogs);
        });
        services.AddSingleton(fileLogs);
        services.AddSingleton<IDiagnosticsService, DiagnosticsService>();

        // Made here, before the container: the preview setting decides which core is registered.
        var settings = new SettingsService();
        services.AddSingleton<ISettingsService>(settings);
        var core = new People.Core.Engine.CoreChoice(settings.GetValue<bool>(People.Core.Engine.CoreChoice.SettingKey, false));
        services.AddSingleton(core);
        services.AddSingleton<ICredentialStore, SecureCredentialStore>();
        
        // Navigation and Theme
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<ThemeService>(sp => (ThemeService)sp.GetRequiredService<IThemeService>());
        services.AddSingleton<INotificationService, NotificationService>();
        services.AddSingleton<ITrayIconService, TrayIconService>();
        services.AddSingleton<IStartupService, StartupService>();
        
        var dispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        if (dispatcherQueue != null)
        {
            services.AddSingleton<IDispatcherService>(new DispatcherService(dispatcherQueue));
        }

        // Providers. Only one WhatsApp core runs (plan-09 C1): with the preview on, the old provider
        // and its view models aren't registered, so nothing can make them.
        if (core.UseEngine)
        {
            AddEngine(services);
        }
        else
        {
            services.AddSingleton<IMessagingProvider, People.Providers.WhatsApp.WhatsAppProvider>();
            services.AddSingleton<ChatListViewModel>();
            services.AddSingleton<ConversationViewModel>();
        }
        services.AddSingleton<ProviderManager>();

        // ViewModels
        services.AddSingleton<MainWindowViewModel>();
        services.AddTransient<SettingsViewModel>();

        // Windows
        services.AddTransient<MainWindow>();

        return services.BuildServiceProvider();
    }

    /// <summary>The new core (plan-09 C1), in its own folder <c>LocalState\engine</c>.</summary>
    private static void AddEngine(ServiceCollection services)
    {
        var folder = Path.Combine(ApplicationData.Current.LocalFolder.Path, "engine");
        services.AddSingleton<People.Interop.Engine.EngineClient>();
        services.AddSingleton<People.Core.Engine.IEngineClient>(sp => sp.GetRequiredService<People.Interop.Engine.EngineClient>());
        services.AddSingleton<People.Core.Engine.ChatListStore>();
        // Received files: a rebuildable cache, so LocalCache (ARCH-DATA-15, plan C3 decision 2).
        var media = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "media");
        // Profile photos: a rebuildable cache too (C3b).
        var avatars = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "avatars");
        // The full reaction panel's emoji pictures, made on this PC: a rebuildable cache too.
        People.Controls.EmojiImages.Folder = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "emoji");
        People.Controls.EmojiImages.Measured = People.Core.Diagnostics.PerfProbe.EmojiPictures;
        services.AddSingleton(sp => new People.Core.Engine.EngineMedia(sp.GetRequiredService<People.Core.Engine.IEngineClient>(), media, avatars));
        // A video's first frame, made once and kept beside it (plan-09 performance, 2026-12-23).
        services.AddSingleton<People.Core.Engine.IVideoFrameMaker, People.Services.VideoFrameMaker>();
        services.AddSingleton<People.Core.Engine.EngineVideoFrames>();
        services.AddSingleton<People.Core.Engine.INetworkWatch, People.Services.NetworkWatch>();
        services.AddSingleton<People.Core.Engine.IVoicePlayer, People.Services.VoicePlayer>();
        // Voice notes (plan-09 D4b): the microphone, asked for at the first recording only.
        services.AddSingleton<People.Core.Engine.IMicrophone, People.Services.Microphone>();
        services.AddSingleton(sp => new People.Core.Engine.EngineAvatars(
            sp.GetRequiredService<People.Core.Engine.IEngineClient>(), avatars, sp.GetService<ILogger<People.Core.Engine.EngineAvatars>>()));
        services.AddSingleton(sp => new People.Core.Engine.EngineLifetime(
            sp.GetRequiredService<People.Core.Engine.IEngineClient>(),
            sp.GetRequiredService<People.Core.Engine.ChatListStore>(),
            folder,
            sp.GetService<ILogger<People.Core.Engine.EngineLifetime>>(),
            sp.GetRequiredService<People.Core.Engine.EngineMedia>(),
            sp.GetRequiredService<People.Core.Engine.INetworkWatch>()));
        // Typing, online and link previews (plan-09 D2): one of each, for the whole app.
        services.AddSingleton<People.Core.Engine.EngineTyping>();
        services.AddSingleton<People.Core.Engine.EnginePresence>();
        services.AddSingleton<People.Core.Engine.IThumbnailMaker, People.Services.ThumbnailMaker>();
        // Files the user sends (plan-09 D4b): standard copies and pasted pictures go to the app's temporary folder, which Windows cleans too.
        var outgoing = Path.Combine(ApplicationData.Current.TemporaryFolder.Path, "outgoing");
        services.AddSingleton<People.Core.Engine.IMediaPreparer>(sp => new People.Services.MediaPreparer(
            outgoing, sp.GetRequiredService<People.Core.Engine.IVideoFrameMaker>()));
        services.AddSingleton<People.Core.Engine.ILinkPreviews>(sp => new People.Core.Engine.LinkPreviews(
            sp.GetService<People.Core.Interfaces.ISettingsService>(),
            sp.GetRequiredService<People.Core.Engine.IThumbnailMaker>(),
            sp.GetService<ILogger<People.Core.Engine.LinkPreviews>>()));
        // Message notifications (plan-09 D5a): Windows' notifications in the one notification service.
        services.AddSingleton(sp => new People.Core.Engine.EngineNotifications(
            sp.GetRequiredService<People.Core.Engine.IEngineClient>(),
            (NotificationService)sp.GetRequiredService<INotificationService>(),
            People.Helpers.AppStrings.Get,
            sp.GetService<ILogger<People.Core.Engine.EngineNotifications>>()));
        services.AddSingleton<People.ViewModels.Engine.EngineConversationViewModel>();
        services.AddSingleton<People.ViewModels.Engine.EngineChatListViewModel>();
    }

    /// <summary>
    /// The new core's notifications (plan-09 D5a), before Initialize hands over a click that started People:
    /// none for the chat on the screen, none while they are off in Settings, the list's picture, and a
    /// click opens the chat at its message.
    /// </summary>
    private void ConnectEngineNotifications(NotificationService notificationService)
    {
        var notifications = Services.GetRequiredService<People.Core.Engine.EngineNotifications>();
        var presence = Services.GetRequiredService<People.Core.Engine.EnginePresence>();
        var settings = Services.GetRequiredService<ISettingsService>();
        var avatars = Services.GetRequiredService<People.Core.Engine.EngineAvatars>();
        notifications.IsShown = presence.Shows;
        notifications.AreOn = () => settings.GetValue<bool>("NotificationsEnabled", true);
        notifications.ReactionsAreOn = () => settings.GetValue<bool>(People.Core.Engine.EngineNotifications.ReactionsSetting, true);
        notifications.PreviewsAreOn = () => settings.GetValue<bool>(People.Core.Engine.EngineNotifications.PreviewsSetting, true);
        notifications.PictureOf = avatars.PathOf;
        notificationService.UseEngine(notifications, (chat, place) =>
            Services.GetRequiredService<People.ViewModels.Engine.EngineChatListViewModel>().OpenFromNotificationAsync(chat, place));
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        try
        {
            People.Core.Diagnostics.PerfLog.Milestone("launched");

            // Pre-navigate to ChatListPage so contacts are preloaded and rendered before window activation
            MainWindow = Services.GetRequiredService<MainWindow>();

            var settingsService = Services.GetRequiredService<ISettingsService>();
            bool hasSession = settingsService.GetValue<bool>("HasCompletedOnboarding", false)
                && People.MainWindow.HasActiveOrSignedInPlatform(Services);
            if (hasSession)
            {
                var navService = Services.GetRequiredService<INavigationService>();
                navService.NavigateTo("Chats", "WhatsApp");
            }

            bool isStartupLaunch = false;
            try
            {
                isStartupLaunch = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs().Kind
                    == Microsoft.Windows.AppLifecycle.ExtendedActivationKind.StartupTask;
            }
            catch { }

            bool startMinimized = isStartupLaunch
                && hasSession
                && settingsService.GetValue<bool>("FlyoutEnabled", true)
                && settingsService.GetValue<bool>("StartMinimizedOnStartup", true);

            People.Core.Diagnostics.PerfLog.Milestone("shell-built");

            if (!startMinimized)
            {
                MainWindow.Activate();
                People.Core.Diagnostics.PerfLog.Milestone("window-activated");
                MeasureFirstFrame();
            }
            else
            {
                People.Core.Diagnostics.PerfLog.Milestone("started-minimized");
            }

            // SEC-FILE-06: remove opened-file copies left by a previous session or crash.
            _ = System.Threading.Tasks.Task.Run(() => People.Helpers.ReceivedFileLauncher.CleanUp(_logger, keepCurrentSession: true));

            // The old core's database, warmed for its chat list. The new core has its own (plan-09 C1).
            bool usesEngine = Services.GetRequiredService<People.Core.Engine.CoreChoice>().UseEngine;
            if (!usesEngine) _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    var dbFactory = Services.GetService<Microsoft.EntityFrameworkCore.IDbContextFactory<PeopleDbContext>>();
                    if (dbFactory != null)
                    {
                        using var db = await dbFactory.CreateDbContextAsync();
                        await db.Database.EnsureCreatedAsync();
                        try
                        {
                            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
                            await db.Database.ExecuteSqlRawAsync("PRAGMA busy_timeout=5000;");
                            await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=NORMAL;");
                            _ = await db.Messages.AsNoTracking().OrderByDescending(m => m.Timestamp).Take(1).ToListAsync();
                        }
                        catch { }
                    }
                    var messageRepo = Services.GetService<People.Core.Interfaces.Repositories.IMessageRepository>();
                    if (messageRepo != null)
                    {
                        await messageRepo.HealPersistedLegacyMessagesAsync();
                        _ = await messageRepo.GetByChatIdAsync("__warmup__", 0, 1);
                    }
                }
                catch { }
            });

            var trayService = Services.GetRequiredService<ITrayIconService>();
            trayService.Initialize();

            var notificationService = Services.GetRequiredService<INotificationService>();
            if (usesEngine) ConnectEngineNotifications((NotificationService)notificationService);
            notificationService.Initialize();
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "Failed to start application properly.");
        }
    }

    /// <summary>
    /// Logs the first frame the compositor renders after the window is activated (plan-09 A1).
    /// The handler removes itself, so it costs nothing after that frame.
    /// </summary>
    private static void MeasureFirstFrame()
    {
        EventHandler<object>? onRendering = null;
        onRendering = (s, e) =>
        {
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= onRendering;
            People.Core.Diagnostics.PerfLog.Milestone("first-frame");
        };
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += onRendering;
    }

    public void BringToForeground()
    {
        if (MainWindow is MainWindow mw)
        {
            mw.DispatcherQueue?.TryEnqueue(() => mw.BringToFront());
        }
        else if (MainWindow != null)
        {
            MainWindow.DispatcherQueue?.TryEnqueue(() =>
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(MainWindow);
                ShowWindow(hwnd, 9); // SW_RESTORE
                SetForegroundWindow(hwnd);
                MainWindow.Activate();
            });
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}

