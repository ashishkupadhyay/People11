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

        if (digits.Length == 11 && digits.StartsWith("1"))
        {
            return $"+1 {digits.Substring(1, 3)} {digits.Substring(4, 3)} {digits.Substring(7)}";
        }
        if (digits.Length == 10)
        {
            return $"+{digits.Substring(0, 5)} {digits.Substring(5)}";
        }
        if (digits.Length == 12 && digits.StartsWith("91"))
        {
            return $"+91 {digits.Substring(2, 5)} {digits.Substring(7)}";
        }
        if (digits.Length == 12 && digits.StartsWith("44"))
        {
            return $"+44 {digits.Substring(2, 4)} {digits.Substring(6)}";
        }
        if (digits.Length > 10)
        {
            int ccLen = digits.Length > 12 ? 3 : (digits.Length > 11 ? 2 : 1);
            return $"+{digits.Substring(0, ccLen)} {digits.Substring(ccLen, 3)} {digits.Substring(ccLen + 3, 3)} {digits.Substring(ccLen + 6)}".Trim();
        }

        return trimmed.StartsWith('+') ? trimmed : $"+{digits}";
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
