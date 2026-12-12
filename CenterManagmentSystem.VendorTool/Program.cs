using System.Security.Cryptography;
using System.Text;
using CenterManagmentSystem.VendorTool;
using CenterManagmentSystem.VendorTool.Models;
using Microsoft.EntityFrameworkCore;

static string? GetArg(string[] args, string name)
{
    for (var i = 0; i < args.Length; i++)
    {
        if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            return args[i + 1];

        if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
            return args[i].Substring(name.Length + 1).Trim('"');
    }

    return null;
}

static string ReadNonEmptyLine(string prompt)
{
    while (true)
    {
        Console.Write(prompt);
        var s = Console.ReadLine();
        if (!string.IsNullOrWhiteSpace(s))
            return s.Trim();
    }
}


static string NormalizeActivationCode(string? input)
{
    if (string.IsNullOrWhiteSpace(input)) return string.Empty;
    var digitsOnly = new string(input.Where(char.IsDigit).ToArray());
    return digitsOnly.Length == 16 ? digitsOnly : string.Empty;
}


static async Task<int> MainAsync(string[] args)
{
    var conn = GetArg(args, "--connection") ?? Environment.GetEnvironmentVariable("CMS_CONNECTION");
    if (string.IsNullOrWhiteSpace(conn))
        conn = ReadNonEmptyLine("SQL Connection String: ");

    var command = GetArg(args, "--cmd");

    await using var db = new VendorDbContext(conn);

    if (string.IsNullOrWhiteSpace(command))
    {
        Console.WriteLine("Commands:");
        Console.WriteLine("  --cmd=list-devices");
        Console.WriteLine("  --cmd=issue-code [--notes=...] ");
        Console.WriteLine("  --cmd=revoke --deviceId=<fullDeviceId>");
        Console.WriteLine();
        command = ReadNonEmptyLine("Enter command (list-devices / issue-code / revoke): ");
    }

    command = command.Trim().ToLowerInvariant();

    if (command == "list-devices")
    {
        var devices = await VendorOperations.ListDevicesAsync(db);
        var activeCount = devices.Count(d => !d.IsRevoked);
        Console.WriteLine($"Active devices: {activeCount}");
        Console.WriteLine("--------------------------------------------------------------------------------");

        foreach (var d in devices)
        {
            var status = d.IsRevoked ? "REVOKED" : "ACTIVE";
            Console.WriteLine($"{status,-8}  {d.MachineName,-25}  LastSeen(UTC): {d.LastSeenUtc:yyyy-MM-dd HH:mm}  DeviceId: {d.DeviceId}");
        }
        return 0;
    }

    if (command == "issue-code")
    {
        var notes = GetArg(args, "--notes");
        if (string.IsNullOrWhiteSpace(notes))
            notes = null;

        var code = await VendorOperations.IssueCodeAsync(db, notes);
        Console.WriteLine("Activation code (show once):");
        Console.WriteLine(code);
        return 0;
    }

    if (command == "revoke")
    {
        var deviceId = GetArg(args, "--deviceId");
        if (string.IsNullOrWhiteSpace(deviceId))
            deviceId = ReadNonEmptyLine("DeviceId: ");

        var ok = await VendorOperations.RevokeDeviceAsync(db, deviceId);
        Console.WriteLine(ok ? "Device revoked." : "Device not found.");
        return ok ? 0 : 2;
    }

    if (command == "check-code")
    {
        var input = GetArg(args, "--code");
        if (string.IsNullOrWhiteSpace(input))
            input = ReadNonEmptyLine("Code (16 digits): ");

        var normalized = NormalizeActivationCode(input);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            Console.WriteLine("Invalid format.");
            return 2;
        }

        var hash = VendorOperations.ComputeSha256(normalized);
        var exists = await db.ActivationCodes.AsNoTracking().AnyAsync(c => c.CodeHash == hash && c.UsedAtUtc == null);
        Console.WriteLine(exists ? "OK" : "INVALID/USED");
        return exists ? 0 : 3;
    }

    Console.WriteLine("Unknown command.");
    return 2;
}

return await MainAsync(args);
