using System;
using System.Security.Cryptography;
using System.Text;

namespace People.Core.Helpers;

public readonly record struct RgbColor(byte R, byte G, byte B);

public readonly record struct ParticipantColorEntry(
    RgbColor AvatarBackground,
    RgbColor AvatarForeground,
    RgbColor NameText);

/// <summary>
/// Deterministic, theme-aware participant and chat color palette modeled on WhatsApp's
/// participant color assignment (separate curated palettes for Light and Dark themes).
/// </summary>
public static class ParticipantColorHelper
{
    private static readonly ParticipantColorEntry[] DarkPalette =
    [
        // Sky Blue (like ~ Paul Deepak)
        new(new(0x0D, 0x2E, 0x45), new(0x53, 0xBD, 0xEB), new(0x53, 0xBD, 0xEB)),
        // Coral Red (like ~ Parth)
        new(new(0x3D, 0x15, 0x20), new(0xFF, 0x73, 0x83), new(0xFF, 0x73, 0x83)),
        // Rose Pink (like ~ Kapish Mandhane / ~ Krish Desai)
        new(new(0x3D, 0x16, 0x2F), new(0xF5, 0x76, 0xA8), new(0xF5, 0x76, 0xA8)),
        // Emerald Mint
        new(new(0x0D, 0x38, 0x28), new(0x35, 0xD4, 0x9B), new(0x35, 0xD4, 0x9B)),
        // Amber Gold
        new(new(0x3D, 0x2A, 0x0B), new(0xF6, 0xB3, 0x3D), new(0xF6, 0xB3, 0x3D)),
        // Soft Violet
        new(new(0x28, 0x1B, 0x45), new(0xB6, 0x8E, 0xF8), new(0xB6, 0x8E, 0xF8)),
        // Cyan Teal
        new(new(0x0B, 0x36, 0x3A), new(0x34, 0xCF, 0xCF), new(0x34, 0xCF, 0xCF)),
        // Warm Tangerine
        new(new(0x40, 0x20, 0x0E), new(0xFF, 0x91, 0x52), new(0xFF, 0x91, 0x52)),
        // Lime Green
        new(new(0x21, 0x36, 0x10), new(0x98, 0xDB, 0x53), new(0x98, 0xDB, 0x53)),
        // Orchid Purple
        new(new(0x38, 0x19, 0x40), new(0xE0, 0x82, 0xF2), new(0xE0, 0x82, 0xF2)),
        // Cobalt Periwinkle
        new(new(0x16, 0x24, 0x4A), new(0x7D, 0xA1, 0xFF), new(0x7D, 0xA1, 0xFF)),
        // Salmon Peach
        new(new(0x40, 0x1D, 0x18), new(0xFF, 0x8C, 0x7A), new(0xFF, 0x8C, 0x7A)),
        // Seafoam Jade
        new(new(0x0F, 0x38, 0x31), new(0x4B, 0xD6, 0xB8), new(0x4B, 0xD6, 0xB8)),
        // Sunny Yellow-Amber
        new(new(0x38, 0x2F, 0x0D), new(0xED, 0xCA, 0x4A), new(0xED, 0xCA, 0x4A)),
        // Lavender Blue
        new(new(0x21, 0x1E, 0x47), new(0xA4, 0x99, 0xFF), new(0xA4, 0x99, 0xFF)),
        // Raspberry Magenta
        new(new(0x3E, 0x15, 0x29), new(0xFA, 0x69, 0x9C), new(0xFA, 0x69, 0x9C))
    ];

    private static readonly ParticipantColorEntry[] LightPalette =
    [
        // Sky -> Deep Cobalt Blue
        new(new(0xD8, 0xEE, 0xFD), new(0x00, 0x68, 0xB8), new(0x00, 0x68, 0xB8)),
        // Coral -> Rich Crimson
        new(new(0xFC, 0xDF, 0xE2), new(0xC6, 0x28, 0x39), new(0xC6, 0x28, 0x39)),
        // Rose -> Deep Magenta Rose
        new(new(0xFB, 0xDF, 0xEC), new(0xB8, 0x23, 0x6B), new(0xB8, 0x23, 0x6B)),
        // Emerald -> Forest Green
        new(new(0xD5, 0xF2, 0xE6), new(0x0F, 0x7B, 0x52), new(0x0F, 0x7B, 0x52)),
        // Amber -> Warm Ochre Brown
        new(new(0xFC, 0xEC, 0xD0), new(0x9E, 0x5A, 0x00), new(0x9E, 0x5A, 0x00)),
        // Violet -> Royal Purple
        new(new(0xEA, 0xE1, 0xFC), new(0x6D, 0x35, 0xC4), new(0x6D, 0x35, 0xC4)),
        // Cyan -> Deep Teal
        new(new(0xD4, 0xF1, 0xF3), new(0x00, 0x75, 0x7A), new(0x00, 0x75, 0x7A)),
        // Tangerine -> Burnt Orange
        new(new(0xFD, 0xE4, 0xD6), new(0xC2, 0x45, 0x0A), new(0xC2, 0x45, 0x0A)),
        // Lime -> Olive Moss Green
        new(new(0xE3, 0xF2, 0xD3), new(0x3F, 0x78, 0x0B), new(0x3F, 0x78, 0x0B)),
        // Orchid -> Deep Plum
        new(new(0xF3, 0xDE, 0xFA), new(0x90, 0x24, 0xA8), new(0x90, 0x24, 0xA8)),
        // Periwinkle -> Indigo Blue
        new(new(0xDE, 0xE5, 0xFC), new(0x34, 0x4E, 0xB8), new(0x34, 0x4E, 0xB8)),
        // Peach -> Terracotta
        new(new(0xFD, 0xE2, 0xDC), new(0xBA, 0x3A, 0x22), new(0xBA, 0x3A, 0x22)),
        // Jade -> Spruce Teal
        new(new(0xD6, 0xF2, 0xEC), new(0x0A, 0x78, 0x63), new(0x0A, 0x78, 0x63)),
        // Gold -> Bronze Amber
        new(new(0xF9, 0xEE, 0xCC), new(0x8E, 0x66, 0x00), new(0x8E, 0x66, 0x00)),
        // Lavender -> Deep Slate Violet
        new(new(0xE4, 0xE2, 0xFC), new(0x4F, 0x3E, 0xB5), new(0x4F, 0x3E, 0xB5)),
        // Raspberry -> Berry Rose
        new(new(0xFC, 0xDD, 0xE9), new(0xB8, 0x1D, 0x5B), new(0xB8, 0x1D, 0x5B))
    ];

    public static int PaletteCount => DarkPalette.Length;

    /// <summary>
    /// Normalizes WhatsApp/chat/contact/sender identifiers so the same contact or group resolves
    /// to an identical color key across ChatList, Contacts, Group Bubbles, Flyout, and Notifications.
    /// </summary>
    public static string NormalizeColorKey(string? rawSeed)
    {
        if (string.IsNullOrWhiteSpace(rawSeed))
            return string.Empty;

        var key = rawSeed.Trim();
        if (key.StartsWith("wa_", StringComparison.OrdinalIgnoreCase))
        {
            key = key[3..];
        }

        int atIdx = key.IndexOf('@');
        if (atIdx > 0)
        {
            var userPart = key[..atIdx];
            var server = key[(atIdx + 1)..];
            int colonIdx = userPart.IndexOf(':');
            if (colonIdx > 0)
            {
                userPart = userPart[..colonIdx];
            }

            if (server.Equals("s.whatsapp.net", StringComparison.OrdinalIgnoreCase) ||
                server.Equals("c.us", StringComparison.OrdinalIgnoreCase))
            {
                return userPart.ToLowerInvariant();
            }

            return $"{userPart}@{server}".ToLowerInvariant();
        }

        // Normalize bare formatted phone numbers (e.g. "+91 97892 99048") to digits if phone-like
        if (key.StartsWith('+') || key.All(c => char.IsDigit(c) || char.IsWhiteSpace(c) || c == '-' || c == '(' || c == ')'))
        {
            var digits = ExtractDigits(key);
            if (digits.Length >= 5)
            {
                return digits;
            }
        }

        return key.TrimStart('~').Trim().ToLowerInvariant();
    }

    public static int GetColorIndex(string? seed)
    {
        var normalized = NormalizeColorKey(seed);
        if (string.IsNullOrEmpty(normalized))
            return 0;

        Span<byte> hash = stackalloc byte[32];
        var utf8 = Encoding.UTF8.GetBytes(normalized);
        SHA256.HashData(utf8, hash);
        uint value = BitConverter.ToUInt32(hash[..4]);
        return (int)(value % (uint)PaletteCount);
    }

    public static ParticipantColorEntry GetEntry(string? seed, bool isDarkTheme)
    {
        int idx = GetColorIndex(seed);
        return GetEntryByIndex(idx, isDarkTheme);
    }

    public static ParticipantColorEntry GetEntryByIndex(int index, bool isDarkTheme)
    {
        int safeIdx = ((index % PaletteCount) + PaletteCount) % PaletteCount;
        return isDarkTheme ? DarkPalette[safeIdx] : LightPalette[safeIdx];
    }

    private static string ExtractDigits(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s)
        {
            if (char.IsDigit(ch))
            {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }
}
