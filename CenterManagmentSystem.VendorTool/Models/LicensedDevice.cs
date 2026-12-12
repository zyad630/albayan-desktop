using System.ComponentModel.DataAnnotations;

namespace CenterManagmentSystem.VendorTool.Models;

public class LicensedDevice
{
    public int Id { get; set; }

    [Required]
    public string DeviceId { get; set; } = string.Empty;

    public string MachineName { get; set; } = string.Empty;

    public DateTime ActivatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;

    public bool IsRevoked { get; set; }

    public DateTime? RevokedAtUtc { get; set; }
}
