using System.ComponentModel.DataAnnotations;

namespace CenterManagmentSystem.VendorTool.Gui.Data.Models;

public class ActivationCode
{
    public int Id { get; set; }

    [Required]
    public string CodeHash { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime? UsedAtUtc { get; set; }

    public string? UsedByDeviceId { get; set; }

    public string? Notes { get; set; }
}
