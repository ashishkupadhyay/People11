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

    public App()
    {
        InitializeComponent();
        this.UnhandledException += (s, e) =>
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            var logFile = Path.Combine(desktop, "people_crash.txt");
            File.WriteAllText(logFile, e.Exception.ToString());
        };
        Services = ConfigureServices();
    }

    private static IServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Data Layer
        var dbPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "people.db");
        services.AddDbContextFactory<PeopleDbContext>(options =>
            Microsoft.EntityFrameworkCore.SqliteDbContextOptionsBuilderExtensions.UseSqlite(
                options,
                $"Data Source={dbPath};Mode=ReadWriteCreate;Pooling=True;Default Timeout=5;")
                .AddInterceptors(SqlitePragmaInterceptor.Instance));
            
        services.AddSingleton<IChatRepository, ChatRepository>();
        services.AddSingleton<IMessageRepository, MessageRepository>();
        services.AddSingleton<IContactRepository, ContactRepository>();

        // Services
        services.AddLogging(builder => 
        {
            builder.AddDebug();
        });
        
        services.AddSingleton<ISettingsService, SettingsService>();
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

        // Providers
        services.AddSingleton<IMessagingProvider, People.Providers.WhatsApp.WhatsAppProvider>();
        services.AddSingleton<ProviderManager>();

        // ViewModels
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<ChatListViewModel>();
        services.AddSingleton<ConversationViewModel>();
        services.AddTransient<SettingsViewModel>();

        // Windows
        services.AddTransient<MainWindow>();

        return services.BuildServiceProvider();
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        try
        {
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

            if (!startMinimized)
            {
                MainWindow.Activate();
            }

            _ = System.Threading.Tasks.Task.Run(async () =>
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
            notificationService.Initialize();
        }
        catch (Exception ex)
        {
            var logger = Services.GetService<ILogger<App>>();
            logger?.LogCritical(ex, "Failed to start application properly.");
        }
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

