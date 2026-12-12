using System.Text.RegularExpressions;

namespace CenterManagmentSystem.Services;

public interface IPhoneNormalizationService
{
    string NormalizeForWhatsApp(string phoneNumber);
    bool IsValidEgyptianPhone(string phoneNumber);
}

public class PhoneNormalizationService : IPhoneNormalizationService
{
    public string NormalizeForWhatsApp(string phoneNumber)
    {
        if (string.IsNullOrWhiteSpace(phoneNumber))
            return string.Empty;

        // Remove all non-digit characters
        var digitsOnly = Regex.Replace(phoneNumber, @"[^\d]", "");

        // Remove leading 00 if present (international format)
        if (digitsOnly.StartsWith("00"))
        {
            digitsOnly = digitsOnly.Substring(2);
        }
        // Remove leading zero if present (local format)
        else if (digitsOnly.StartsWith("0"))
        {
            digitsOnly = digitsOnly.Substring(1);
        }

        // If it doesn't start with country code, add Egyptian code (20)
        // Note: This logic assumes Egyptian numbers. Foregin numbers might be broken if they don't start with 20.
        // But the requirement is likely for local usage.
        if (!digitsOnly.StartsWith("20"))
        {
            digitsOnly = "20" + digitsOnly;
        }

        // Ensure it's 12 digits total (20 + 10 digits)
        if (digitsOnly.Length > 12)
        {
            digitsOnly = digitsOnly.Substring(0, 12);
        }
        else if (digitsOnly.Length < 12)
        {
            // Invalid number, return as is
            return phoneNumber;
        }

        return digitsOnly;
    }

    public bool IsValidEgyptianPhone(string phoneNumber)
    {
        if (string.IsNullOrWhiteSpace(phoneNumber))
            return false;

        var normalized = NormalizeForWhatsApp(phoneNumber);
        
        // Should be exactly 12 digits starting with 20
        return normalized.Length == 12 && normalized.StartsWith("20");
    }
}

