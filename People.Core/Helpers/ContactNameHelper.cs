using System;
using System.Linq;

namespace People.Core.Helpers;

/// <summary>
/// Single source of truth for contact/participant name ranking, placeholder filtering,
/// push name formatting, and avatar display name extraction across all layers.
/// Ranks: 0 = empty/placeholder/raw JID, 1 = phone number, 2 = push name (~Name), 3 = saved contact name.
/// </summary>
public static class ContactNameHelper
{
    public const int RankPlaceholder = 0;
    public const int RankPhone = 1;
    public const int RankPushName = 2;
    public const int RankSavedName = 3;

    public static int GetNameRank(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return RankPlaceholder;
        var t = value.Trim();
        if (IsKnownPlaceholderOrJid(t)) return RankPlaceholder;
        if (t.StartsWith('+') || PhoneNumberHelper.IsPhoneNumber(t)) return RankPhone;

        if (t.StartsWith('~'))
        {
            var cleaned = StripPushPrefix(t);
            if (IsKnownPlaceholderOrJid(cleaned) || cleaned.StartsWith('+') || PhoneNumberHelper.IsPhoneNumber(cleaned))
            {
                return RankPlaceholder;
            }
            return cleaned.Any(c => char.IsLetterOrDigit(c) || c > 127)
                ? RankPushName
                : RankPlaceholder;
        }

        return t.Any(c => char.IsLetterOrDigit(c) || c > 127)
            ? RankSavedName
            : RankPlaceholder;
    }

    private static bool IsKnownPlaceholderOrJid(string t)
    {
        return string.IsNullOrWhiteSpace(t)
            || t == "-"
            || t.Equals("WhatsApp Contact", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Contact", StringComparison.OrdinalIgnoreCase)
            || t.Equals("You", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Unknown Contact", StringComparison.OrdinalIgnoreCase)
            || t.Equals("System", StringComparison.OrdinalIgnoreCase)
            || t.Equals("WhatsApp", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Chat", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Group Chat", StringComparison.OrdinalIgnoreCase)
            || t.Contains("@lid", StringComparison.OrdinalIgnoreCase)
            || t.Contains("@s.whatsapp.net", StringComparison.OrdinalIgnoreCase)
            || t.Contains("@g.us", StringComparison.OrdinalIgnoreCase)
            || t.Contains("@c.us", StringComparison.OrdinalIgnoreCase)
            || t.Contains("@broadcast", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsPlaceholderName(string? value) => GetNameRank(value) == RankPlaceholder;

    public static bool IsPlaceholderOrPhone(string? value) => GetNameRank(value) <= RankPhone;

    public static bool IsValidPushNameCandidate(string? value)
    {
        var cleaned = StripPushPrefix(value);
        if (IsKnownPlaceholderOrJid(cleaned) || cleaned.StartsWith('+') || PhoneNumberHelper.IsPhoneNumber(cleaned))
        {
            return false;
        }
        return cleaned.Any(c => char.IsLetterOrDigit(c) || c > 127);
    }

    public static string StripPushPrefix(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().TrimStart('~').Trim();

    public static string FormatPushName(string value) => $"~{StripPushPrefix(value)}";

    public static bool ShouldUpgradeName(string? existing, string? incoming)
    {
        int inRank = GetNameRank(incoming);
        if (inRank == RankPlaceholder) return false;
        int exRank = GetNameRank(existing);
        if (inRank > exRank) return true;
        if (inRank == exRank)
        {
            if (inRank == RankSavedName)
                return !string.Equals(existing?.Trim(), incoming?.Trim(), StringComparison.Ordinal);
            if (inRank == RankPushName)
                return !string.Equals(StripPushPrefix(existing), StripPushPrefix(incoming), StringComparison.Ordinal);
        }
        return false;
    }

    public static string GetAvatarDisplayName(string? rawName)
    {
        var cleaned = StripPushPrefix(rawName);
        if (IsKnownPlaceholderOrJid(cleaned) || cleaned.StartsWith('+') || PhoneNumberHelper.IsPhoneNumber(cleaned))
        {
            return string.Empty;
        }
        return cleaned;
    }
}
