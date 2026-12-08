using System.Collections.Frozen;
using System.Text;

namespace People.Core.Helpers;

/// <summary>
/// Rules for files that arrive from the network (plan-01 §1; SEC-FILE-03, SEC-FILE-04).
/// File names are chosen by the sender, so every decision here works on the name's real
/// characters, not on how it looks on screen.
/// </summary>
public static class ReceivedFilePolicy
{
    /// <summary>
    /// Types that run code, install something, change settings, or mount a disk when opened.
    /// The app never opens these; it only offers "Show in folder" with a warning.
    /// </summary>
    private static readonly FrozenSet<string> DangerousExtensions = new[]
    {
        // Programs and installers
        ".exe", ".com", ".scr", ".pif", ".cpl", ".msi", ".msp", ".mst", ".msu", ".application",
        ".appref-ms", ".appinstaller", ".appx", ".appxbundle", ".msix", ".msixbundle", ".xbap",
        ".gadget", ".diagcab", ".dll", ".ocx", ".sys", ".drv", ".vsto", ".xll",
        // Scripts
        ".bat", ".cmd", ".ps1", ".ps1xml", ".ps2", ".ps2xml", ".psc1", ".psc2", ".psd1", ".psm1",
        ".vb", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".ws", ".wsc", ".sct", ".hta",
        ".msh", ".msh1", ".msh2", ".mshxml", ".msh1xml", ".msh2xml", ".py", ".pyw", ".pyz", ".pyc",
        ".jar", ".jnlp", ".mof",
        // Shortcuts, shell and settings files
        ".lnk", ".url", ".website", ".scf", ".reg", ".inf", ".ins", ".isp", ".msc", ".shb", ".shs",
        ".settingcontent-ms", ".library-ms", ".search-ms", ".searchconnector-ms", ".theme",
        ".themepack", ".deskthemepack", ".rdp", ".wsb", ".iqy", ".slk",
        // Help and web archives that can run script
        ".chm", ".hlp", ".mht", ".mhtml",
        // Disk images that mount and can hide the files above
        ".iso", ".img", ".vhd", ".vhdx",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> ReservedDeviceNames = new[]
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Longest stored file name, in UTF-16 code units, extension included.</summary>
    public const int MaxFileNameLength = 120;

    /// <summary>
    /// Returns the extension Windows will act on, lower-case with the dot (".exe"), or an empty
    /// string. Invisible and direction-changing characters are removed first, so
    /// "invoice‮fdp.exe" (shown as "invoiceexe.pdf") is ".exe". With several dots, only
    /// the last extension counts ("report.pdf.exe" is ".exe").
    /// </summary>
    public static string GetEffectiveExtension(string? fileName)
    {
        var name = StripInvisible(fileName ?? string.Empty);

        // Keep only the last path segment first, so a drive letter ("C:\...") isn't read as a stream.
        var slash = name.LastIndexOfAny(['\\', '/']);
        if (slash >= 0) name = name[(slash + 1)..];

        // An NTFS stream suffix ("a.exe:Zone.Identifier", "a.exe::$DATA") is not part of the name.
        var colon = name.IndexOf(':');
        if (colon >= 0) name = name[..colon];

        // Windows ignores trailing dots and spaces ("a.exe. " opens as "a.exe").
        name = name.TrimEnd('.', ' ');

        var dot = name.LastIndexOf('.');
        if (dot < 0) return string.Empty;
        var ext = name[dot..].Trim();
        return ext.Length > 1 ? ext.ToLowerInvariant() : string.Empty;
    }

    /// <summary>True when the file must not be opened from the app (SEC-FILE-03).</summary>
    public static bool IsDangerous(string? fileName) =>
        DangerousExtensions.Contains(GetEffectiveExtension(fileName));

    /// <summary>
    /// The name to show in a document bubble: the real characters, with invisible and
    /// direction-changing characters removed, so the true extension is visible.
    /// </summary>
    public static string GetDisplayName(string? fileName)
    {
        var name = StripInvisible(fileName ?? string.Empty).Trim();
        var slash = name.LastIndexOfAny(['\\', '/']);
        if (slash >= 0) name = name[(slash + 1)..];
        return name;
    }

    /// <summary>
    /// Turns a sender-chosen name into a safe single file name (SEC-FILE-04): no path
    /// separators, stream suffixes, control or invisible characters, reserved device names
    /// or trailing dots, and at most <see cref="MaxFileNameLength"/> characters with the
    /// extension kept. Returns <paramref name="fallback"/> when nothing usable is left.
    /// </summary>
    public static string SanitizeFileName(string? fileName, string fallback = "file")
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var ch in StripInvisible(fileName ?? string.Empty))
        {
            if (char.IsControl(ch) || Array.IndexOf(invalid, ch) >= 0 || ch is ':' or '\\' or '/')
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(ch);
            }
        }

        var name = sb.ToString().Trim().TrimEnd('.', ' ').TrimStart('.', ' ');
        if (name.Trim('_').Length == 0) name = string.Empty;

        if (name.Length > MaxFileNameLength)
        {
            var ext = GetEffectiveExtension(name);
            if (ext.Length >= MaxFileNameLength / 2) ext = string.Empty;
            var stemLength = MaxFileNameLength - ext.Length;
            var stem = name[..^ext.Length];
            if (stem.Length > stemLength)
            {
                // Don't cut a surrogate pair in half.
                if (char.IsHighSurrogate(stem[stemLength - 1])) stemLength--;
                stem = stem[..stemLength];
            }
            name = stem.TrimEnd('.', ' ') + ext;
        }

        if (name.Length == 0) return fallback;

        var baseName = name.Split('.')[0].TrimEnd();
        if (ReservedDeviceNames.Contains(baseName))
        {
            name = "_" + name;
        }

        return name;
    }

    /// <summary>Makes a message ID safe to use as a folder name.</summary>
    public static string SanitizePathSegment(string? value, string fallback = "item")
    {
        var sb = new StringBuilder();
        foreach (var ch in value ?? string.Empty)
        {
            sb.Append(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_');
        }
        var segment = sb.ToString().Trim('_');
        if (segment.Length > 64) segment = segment[..64];
        return segment.Length == 0 ? fallback : segment;
    }

    /// <summary>
    /// Removes characters that change how a name looks without being visible: bidirectional
    /// controls (U+202A–U+202E, U+2066–U+2069, U+200E, U+200F, U+061C), zero-width characters
    /// and the byte-order mark.
    /// </summary>
    private static string StripInvisible(string value)
    {
        if (value.Length == 0) return value;
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch is (>= '‪' and <= '‮') or (>= '⁦' and <= '⁩')
                or '‎' or '‏' or '؜'
                or (>= '​' and <= '‍') or '⁠' or '﻿')
            {
                continue;
            }
            sb.Append(ch);
        }
        return sb.ToString();
    }
}
