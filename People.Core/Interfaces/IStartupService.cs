using System.Threading.Tasks;

namespace People.Core.Interfaces;

public enum StartupState
{
    Disabled,
    Enabled,
    DisabledByUser,
    DisabledByPolicy,
    EnabledByPolicy,
    Unavailable
}

public interface IStartupService
{
    Task<StartupState> GetStateAsync();
    Task<StartupState> SetEnabledAsync(bool enable);
    Task<bool> OpenSystemStartupSettingsAsync();
}
