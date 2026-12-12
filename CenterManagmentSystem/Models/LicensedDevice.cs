using System;

namespace CenterManagmentSystem.Models;

public class LicensedDevice
{
    public int Id { get; set; }
    public string DeviceId { get; set; } = string.Empty;
    public string MachineName { get; set; } = Environment.MachineName;
    public DateTime ActivatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
    public bool IsRevoked { get; set; }
    public string? Signature { get; set; } // Stores RSA signature for offline tamper-proof activation
}
