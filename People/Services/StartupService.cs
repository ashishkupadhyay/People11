using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using People.Core.Interfaces;
using Windows.ApplicationModel;
using Windows.System;

namespace People.Services;

public class StartupService : IStartupService
{
    public const string StartupTaskId = "PeopleStartupTask";
    private readonly ILogger<StartupService>? _logger;

    public StartupService(ILogger<StartupService>? logger = null)
    {
        _logger = logger;
    }

    public async Task<StartupState> GetStateAsync()
    {
        try
        {
            var startupTask = await StartupTask.GetAsync(StartupTaskId);
            return MapState(startupTask.State);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to query Windows StartupTask state for {TaskId}.", StartupTaskId);
            return StartupState.Unavailable;
        }
    }

    public async Task<StartupState> SetEnabledAsync(bool enable)
    {
        try
        {
            var startupTask = await StartupTask.GetAsync(StartupTaskId);
            if (enable)
            {
                if (startupTask.State == StartupTaskState.Disabled)
                {
                    var result = await startupTask.RequestEnableAsync();
                    return MapState(result);
                }

                return MapState(startupTask.State);
            }

            if (startupTask.State == StartupTaskState.Enabled)
            {
                startupTask.Disable();
            }

            return MapState(startupTask.State);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to update Windows StartupTask state to {Enable}.", enable);
            return StartupState.Unavailable;
        }
    }

    public async Task<bool> OpenSystemStartupSettingsAsync()
    {
        try
        {
            return await Launcher.LaunchUriAsync(new Uri("ms-settings:startupapps"));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to launch ms-settings:startupapps.");
            return false;
        }
    }

    private static StartupState MapState(StartupTaskState state) => state switch
    {
        StartupTaskState.Enabled => StartupState.Enabled,
        StartupTaskState.Disabled => StartupState.Disabled,
        StartupTaskState.DisabledByUser => StartupState.DisabledByUser,
        StartupTaskState.DisabledByPolicy => StartupState.DisabledByPolicy,
        StartupTaskState.EnabledByPolicy => StartupState.EnabledByPolicy,
        _ => StartupState.Unavailable
    };
}
