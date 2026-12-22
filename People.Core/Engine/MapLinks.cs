using System.Globalization;

namespace People.Core.Engine;

/// <summary>Where a shared place opens (plan C3 decision 5): a setting, Google Maps by default.</summary>
public enum MapService
{
    Google = 0,
    Bing = 1,
    OpenStreetMap = 2,
}

/// <summary>
/// The https link that shows a shared place on the chosen map service, in the browser (SEC-FILE-05).
/// Only the place's numbers go into it, never its name or address.
/// </summary>
public static class MapLinks
{
    /// <summary>The setting's key; its value is a <see cref="MapService"/> name.</summary>
    public const string SettingKey = "MapService";

    public static MapService Parse(string? value) =>
        Enum.TryParse<MapService>(value, ignoreCase: true, out var service) && Enum.IsDefined(service) ? service : MapService.Google;

    /// <summary>Null when the numbers aren't a place on Earth.</summary>
    public static Uri? For(MapService service, double latitude, double longitude)
    {
        if (!double.IsFinite(latitude) || !double.IsFinite(longitude)
            || latitude is < -90 or > 90 || longitude is < -180 or > 180)
        {
            return null;
        }
        var lat = latitude.ToString("0.######", CultureInfo.InvariantCulture);
        var lng = longitude.ToString("0.######", CultureInfo.InvariantCulture);
        return new Uri(service switch
        {
            MapService.Bing => $"https://www.bing.com/maps?cp={lat}~{lng}&lvl=16&sp=point.{lat}_{lng}",
            MapService.OpenStreetMap => $"https://www.openstreetmap.org/?mlat={lat}&mlon={lng}#map=16/{lat}/{lng}",
            _ => $"https://www.google.com/maps/search/?api=1&query={lat},{lng}",
        });
    }
}
