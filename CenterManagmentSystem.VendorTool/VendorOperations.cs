using System.Security.Cryptography;
using System.Text;
using CenterManagmentSystem.VendorTool.Models;
using Microsoft.EntityFrameworkCore;

namespace CenterManagmentSystem.VendorTool;

public static class VendorOperations
{
    public static async Task<string> IssueCodeAsync(VendorDbContext db, string? notes)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var digits = Generate16Digits();
            var hash = ComputeSha256(digits);

            db.ActivationCodes.Add(new ActivationCode
            {
                CodeHash = hash,
                CreatedAtUtc = DateTime.UtcNow,
                Notes = notes
            });

            try
            {
                await db.SaveChangesAsync();
                return FormatForDisplay(digits);
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
            }
        }

        throw new InvalidOperationException("Failed to generate a unique activation code.");
    }

    public static Task<List<LicensedDevice>> ListDevicesAsync(VendorDbContext db)
    {
        return db.LicensedDevices
            .AsNoTracking()
            .OrderByDescending(d => !d.IsRevoked)
            .ThenByDescending(d => d.LastSeenUtc)
            .ToListAsync();
    }

    public static async Task<bool> RevokeDeviceAsync(VendorDbContext db, string deviceId)
    {
        var device = await db.LicensedDevices.AsTracking().FirstOrDefaultAsync(d => d.DeviceId == deviceId);
        if (device == null) return false;

        device.IsRevoked = true;
        device.RevokedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return true;
    }

    public static string NormalizeActivationCode(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var digitsOnly = new string(input.Where(char.IsDigit).ToArray());
        return digitsOnly.Length == 16 ? digitsOnly : string.Empty;
    }

    public static string ComputeSha256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes);
    }

    private static string Generate16Digits()
    {
        Span<byte> bytes = stackalloc byte[8];
        RandomNumberGenerator.Fill(bytes);
        var value = BitConverter.ToUInt64(bytes);
        return (value % 10000000000000000UL).ToString("D16");
    }

    private static string FormatForDisplay(string digits16)
    {
        return $"{digits16[..4]}-{digits16.Substring(4, 4)}-{digits16.Substring(8, 4)}-{digits16.Substring(12, 4)}";
    }
}
