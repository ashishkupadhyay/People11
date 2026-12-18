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

    private const string QuittingMutexName = @"Local\PeopleApp.Quitting";
    // Longer than the longest a quitting People stays alive (TrayIconService.QuitLimit).
    private static readonly TimeSpan PreviousInstanceLimit = TimeSpan.FromSeconds(20);
    private static Mutex? s_quitting;

    /// <summary>
    /// Called on the UI thread when People starts to quit. A start from now on becomes a new
    /// instance instead of being handed to this one, which is closing, and waits for this process
    /// to end so two never use the same WhatsApp session. The UI thread keeps the mutex until the
    /// process ends, also if it crashes.
    /// </summary>
    internal static void BeginQuit()
    {
        s_quitting = new Mutex(initiallyOwned: true, QuittingMutexName);
        AppInstance.GetCurrent().UnregisterKey();
    }

    private static void WaitForQuittingInstance()
    {
        if (!Mutex.TryOpenExisting(QuittingMutexName, out var quitting)) return;
        using (quitting)
        {
            try
            {
                if (!quitting.WaitOne(PreviousInstanceLimit)) return;
            }
            catch (AbandonedMutexException)
            {
                // The usual case: the previous process ended while holding it. This thread owns it now.
            }
            quitting.ReleaseMutex();
        }
    }

    private static bool DecideRedirection()
    {
        bool isRedirect = false;
        AppInstance keyInstance = AppInstance.FindOrRegisterForKey("PeopleAppInstance");

        if (keyInstance.IsCurrent)
        {
            WaitForQuittingInstance();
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

