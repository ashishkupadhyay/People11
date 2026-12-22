using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using People.Core.Helpers;
using Windows.Storage;
using Windows.System;

namespace People.Helpers;

public enum ReceivedFileLaunchResult
{
    Launched,
    Blocked,
    /// <summary>Something went wrong (the file is gone, the copy failed): the user is told.</summary>
    Failed,
    /// <summary>
    /// Windows opened nothing even with "Open with": the user may have closed that picker
    /// themselves, so nothing more is shown.
    /// </summary>
    NotOpened,
}

/// <summary>
/// Opens files received from other people (SEC-FILE-01 to SEC-FILE-03, SEC-FILE-06).
/// Dangerous types are never launched. Everything else is copied to a per-session folder
/// under LocalCache\open, marked with Mark-of-the-Web and handed to the shell through
/// <see cref="Launcher.LaunchFileAsync(IStorageFile, LauncherOptions)"/>. There is no
/// Process.Start fallback: if the default app can't open it, the user picks one.
/// </summary>
public static class ReceivedFileLauncher
{
    private const string OpenFolderName = "open";
    private static readonly string SessionName = Guid.NewGuid().ToString("N");

    private static string OpenRoot =>
        Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, OpenFolderName);

    private static string SessionFolder => Path.Combine(OpenRoot, SessionName);

    /// <summary>
    /// Opens <paramref name="filePath"/> in its default app. Must run on the UI thread
    /// (Launcher requirement) while the window is visible. <paramref name="name"/> is the name the
    /// copy gets, the sender's file name for a document the new core keeps as "id.ext"; it is
    /// sanitised, and its type must be as safe as the file's (SEC-FILE-03, SEC-FILE-04).
    /// </summary>
    public static async Task<ReceivedFileLaunchResult> LaunchAsync(string filePath, ILogger? logger, string? name = null)
    {
        var ownerWindow = GetMainWindowHandle();
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return ReceivedFileLaunchResult.Failed;
        }

        // The copy's name must keep the file's own type: a sender's name could claim another.
        if (name is not null && !string.Equals(ReceivedFilePolicy.GetEffectiveExtension(name),
                ReceivedFilePolicy.GetEffectiveExtension(filePath), StringComparison.OrdinalIgnoreCase))
        {
            name = null;
        }

        if (ReceivedFilePolicy.IsDangerous(filePath) || (name is not null && ReceivedFilePolicy.IsDangerous(name)))
        {
            logger?.LogWarning("Blocked opening a received file of a dangerous type ({Extension})",
                ReceivedFilePolicy.GetEffectiveExtension(filePath));
            return ReceivedFileLaunchResult.Blocked;
        }

        try
        {
            // Copy off the UI thread (videos can be large); the await returns to the UI thread,
            // which Launcher needs.
            var (launchPath, marked) = await Task.Run(() =>
            {
                var path = CopyForLaunch(filePath, name);
                return (path, MarkOfTheWeb.Apply(path));
            });
            if (!marked)
            {
                logger?.LogWarning("Could not mark a received file with Mark-of-the-Web before opening it");
            }

            var file = await StorageFile.GetFileFromPathAsync(launchPath);

            // TreatAsUntrusted asks Windows to warn before opening. Microsoft Learn notes some
            // LauncherOptions are ignored outside UWP; Mark-of-the-Web is the protection we rely on.
            var options = CreateOptions(ownerWindow);
            options.TreatAsUntrusted = true;
            if (await Launcher.LaunchFileAsync(file, options))
            {
                return ReceivedFileLaunchResult.Launched;
            }

            // No default app, or the shell refused it: let the user pick an app ("Open with…").
            var pickerOptions = CreateOptions(ownerWindow);
            pickerOptions.TreatAsUntrusted = true;
            pickerOptions.DisplayApplicationPicker = true;
            if (await Launcher.LaunchFileAsync(file, pickerOptions))
            {
                return ReceivedFileLaunchResult.Launched;
            }

            logger?.LogWarning("The shell did not open a received file ({Extension})",
                ReceivedFilePolicy.GetEffectiveExtension(filePath));
            return ReceivedFileLaunchResult.NotOpened;
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Opening a received file failed");
            return ReceivedFileLaunchResult.Failed;
        }
    }

    /// <summary>Opens File Explorer on the file's folder with the file selected.</summary>
    public static async Task<bool> ShowInFolderAsync(string filePath, ILogger? logger)
    {
        var ownerWindow = GetMainWindowHandle();
        try
        {
            var folder = Path.GetDirectoryName(filePath);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                return false;
            }

            var options = new FolderLauncherOptions();
            if (ownerWindow != IntPtr.Zero)
            {
                WinRT.Interop.InitializeWithWindow.Initialize(options, ownerWindow);
            }

            if (File.Exists(filePath))
            {
                options.ItemsToSelect.Add(await StorageFile.GetFileFromPathAsync(filePath));
            }

            return await Launcher.LaunchFolderPathAsync(folder, options);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Showing a received file in File Explorer failed");
            return false;
        }
    }

    /// <summary>
    /// Deletes every copy made for opening files (this session's and any left by a crash),
    /// plus the old %TEMP%\People\Media copies from before SEC-FILE-06. Called at startup and exit.
    /// Files still open in another app are skipped and removed next time.
    /// </summary>
    public static void CleanUp(ILogger? logger, bool keepCurrentSession = false)
    {
        if (keepCurrentSession)
        {
            // At startup a file may already be opening in this session; leave its folder alone.
            if (Directory.Exists(OpenRoot))
            {
                foreach (var dir in Directory.EnumerateDirectories(OpenRoot))
                {
                    if (!string.Equals(Path.GetFileName(dir), SessionName, StringComparison.OrdinalIgnoreCase))
                    {
                        TryDeleteTree(dir, logger);
                    }
                }
            }
        }
        else
        {
            TryDeleteTree(OpenRoot, logger);
        }

        TryDeleteTree(Path.Combine(Path.GetTempPath(), "People", "Media"), logger);
    }

    private static string CopyForLaunch(string sourcePath, string? name)
    {
        // A fresh sub-folder per launch keeps the original (sanitised) file name, so the
        // opening app shows the real name, and two files with the same name never collide.
        var folder = Path.Combine(SessionFolder, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var safe = ReceivedFilePolicy.SanitizeFileName(Path.GetFileName(name ?? sourcePath));
        var target = Path.Combine(folder, safe);
        File.Copy(sourcePath, target, overwrite: false);
        return target;
    }

    // Kept here, not in the view model, so view models never touch Window (ARCH-LAYER-02).
    private static IntPtr GetMainWindowHandle()
    {
        var window = App.Current.MainWindow;
        return window != null ? WinRT.Interop.WindowNative.GetWindowHandle(window) : IntPtr.Zero;
    }

    private static LauncherOptions CreateOptions(IntPtr ownerWindow)
    {
        var options = new LauncherOptions();
        if (ownerWindow != IntPtr.Zero)
        {
            // Desktop apps must give UI-showing WinRT objects an owner window.
            WinRT.Interop.InitializeWithWindow.Initialize(options, ownerWindow);
        }
        return options;
    }

    private static void TryDeleteTree(string path, ILogger? logger)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetAttributes(file, System.IO.FileAttributes.Normal);
                File.Delete(file);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            logger?.LogDebug("Some opened-file copies are still in use and will be removed next time");
        }
        catch (UnauthorizedAccessException)
        {
            logger?.LogDebug("Some opened-file copies could not be removed yet");
        }
    }
}
