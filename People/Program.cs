using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;

namespace People;

public static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // First start measurement (plan-09 A1). Kept until App attaches the logger.
        People.Core.Diagnostics.PerfLog.Milestone("main");
        WinRT.ComWrappersSupport.InitializeComWrappers();

        bool isRedirect = DecideRedirection();
        if (!isRedirect)
        {
            Microsoft.UI.Xaml.Application.Start((p) =>
            {
                var context = new DispatcherQueueSynchronizationContext(
                    DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                new App();
            });
        }
    }

    private static bool DecideRedirection()
    {
        bool isRedirect = false;
        AppInstance keyInstance = AppInstance.FindOrRegisterForKey("PeopleAppInstance");

        if (keyInstance.IsCurrent)
        {
            People.Services.NotificationService.EnsureEarlyRegistration();
            keyInstance.Activated += OnActivated;
        }
        else
        {
            isRedirect = true;
            AppActivationArguments args = AppInstance.GetCurrent().GetActivatedEventArgs();
            RedirectActivationTo(args, keyInstance);
        }

        return isRedirect;
    }

    private static void RedirectActivationTo(AppActivationArguments args, AppInstance keyInstance)
    {
        var redirectSemaphore = new Semaphore(0, 1);
        Task.Run(async () =>
        {
            await keyInstance.RedirectActivationToAsync(args);
            redirectSemaphore.Release();
        });
        redirectSemaphore.WaitOne(3000);
    }

    private static void OnActivated(object? sender, AppActivationArguments args)
    {
        if (App.Current is App app)
        {
            app.BringToForeground();
        }
    }
}

