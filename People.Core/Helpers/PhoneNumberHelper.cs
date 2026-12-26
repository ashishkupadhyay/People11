using System.Linq;
using System.Text;

namespace People.Core.Helpers;

public static class PhoneNumberHelper
{
    public static string FormatPhoneNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var trimmed = raw.Trim();

        if (trimmed.StartsWith('+') && (trimmed.Contains(' ') || trimmed.Contains('-')))
        {
            return trimmed;
        }

        var sb = new StringBuilder(trimmed.Length);
        foreach (char ch in trimmed)
        {
            if (char.IsDigit(ch))
            {
                sb.Append(ch);
            }
        }

        var digits = sb.ToString();
        if (digits.Length == 0) return trimmed;

        // The country code is read from the ITU's list, never guessed from the length: "+3 374 ..." was
        // a French number split after its first digit (C5 retest 3). Too short for a national number:
        // left as it came.
        var codeLength = CountryCodeLength(digits);
        if (codeLength == 0 || digits.Length - codeLength < 4)
        {
            return trimmed.StartsWith('+') ? trimmed : $"+{digits}";
        }
        var code = digits[..codeLength];
        var national = digits[codeLength..];
        return $"+{code} {string.Join(' ', Groups(code, national))}";
    }

    /// <summary>
    /// The length of the country calling code a number in international form starts with: 1, 2 or 3
    /// digits, from the ITU's assignments (E.164 and its list of country codes). The codes are prefix-free,
    /// so the first digits decide. 0 when no code starts with them.
    /// </summary>
    public static int CountryCodeLength(string digits)
    {
        if (digits.Length == 0 || digits[0] == '0') return 0;
        if (digits[0] is '1' or '7') return 1; // North America and the Caribbean; Russia and Kazakhstan
        if (digits.Length < 2) return 0;
        return TwoDigitCodes.Contains(digits[..2]) ? 2 : 3;
    }

    // Every two-digit code in use; any other start of zones 2 to 9 is a three-digit code (ITU-T E.164 list).
    private static readonly HashSet<string> TwoDigitCodes =
    [
        "20", "27",
        "30", "31", "32", "33", "34", "36", "39",
        "40", "41", "43", "44", "45", "46", "47", "48", "49",
        "51", "52", "53", "54", "55", "56", "57", "58",
        "60", "61", "62", "63", "64", "65", "66",
        "81", "82", "84", "86",
        "90", "91", "92", "93", "94", "95", "98",
    ];

    // How some countries group their mobile numbers, by the national number's length (as the phone shows
    // them). Any other number gets the plain groups below.
    private static readonly Dictionary<(string Code, int Length), int[]> KnownGroups = new()
    {
        [("1", 10)] = [3, 3, 4],      // 555 012 3456
        [("7", 10)] = [3, 3, 2, 2],   // 912 345 67 89
        [("20", 10)] = [2, 4, 4],
        [("27", 9)] = [2, 3, 4],
        [("31", 9)] = [1, 8],         // 6 12345678
        [("32", 9)] = [3, 2, 2, 2],
        [("33", 9)] = [1, 2, 2, 2, 2], // 6 12 34 56 78
        [("34", 9)] = [3, 2, 2, 2],
        [("39", 10)] = [3, 3, 4],
        [("41", 9)] = [2, 3, 2, 2],
        [("44", 10)] = [4, 6],        // 7700 900123
        [("52", 10)] = [2, 4, 4],
        [("55", 11)] = [2, 5, 4],
        [("61", 9)] = [3, 3, 3],
        [("63", 10)] = [3, 3, 4],
        [("65", 8)] = [4, 4],
        [("81", 10)] = [2, 4, 4],
        [("86", 11)] = [3, 4, 4],
        [("90", 10)] = [3, 3, 2, 2],
        [("91", 10)] = [5, 5],        // 98765 43210
        [("92", 10)] = [3, 7],
        [("234", 10)] = [3, 3, 4],
        [("880", 10)] = [4, 6],
        [("966", 9)] = [2, 3, 4],
        [("971", 9)] = [2, 3, 4],
    };

    /// <summary>The national number in groups: the country's own where known, else threes with a last four.</summary>
    public static IEnumerable<string> Groups(string code, string national)
    {
        if (KnownGroups.TryGetValue((code, national.Length), out var sizes))
        {
            var at = 0;
            foreach (var size in sizes)
            {
                yield return national.Substring(at, size);
                at += size;
            }
            yield break;
        }
        // 6 digits: 3 3; 7: 3 4; 8: 4 4; 9: 3 3 3; 10: 3 3 4; 11: 3 4 4; never a group of one or two.
        var rest = national;
        while (rest.Length > 5)
        {
            var take = rest.Length == 8 ? 4 : 3;
            yield return rest[..take];
            rest = rest[take..];
        }
        yield return rest;
    }

    public static bool IsPhoneNumber(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim();
        if (trimmed.StartsWith('+')) return true;
        int digitCount = trimmed.Count(char.IsDigit);
        int letterCount = trimmed.Count(char.IsLetter);
        return letterCount == 0 && digitCount >= 5;
    }
}
