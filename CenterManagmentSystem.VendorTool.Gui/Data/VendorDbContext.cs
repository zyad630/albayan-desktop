using CenterManagmentSystem.VendorTool.Gui.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace CenterManagmentSystem.VendorTool.Gui.Data;

public class VendorDbContext : DbContext
{
    private readonly string _connectionString;

    public VendorDbContext(string connectionString)
    {
        _connectionString = connectionString;
    }

    public DbSet<ActivationCode> ActivationCodes => Set<ActivationCode>();
    public DbSet<LicensedDevice> LicensedDevices => Set<LicensedDevice>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.UseSqlServer(_connectionString);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ActivationCode>().HasIndex(a => a.CodeHash).IsUnique();
        modelBuilder.Entity<ActivationCode>().HasIndex(a => a.UsedAtUtc);

        modelBuilder.Entity<LicensedDevice>().HasIndex(d => d.DeviceId).IsUnique();
        modelBuilder.Entity<LicensedDevice>().HasIndex(d => d.IsRevoked);
        modelBuilder.Entity<LicensedDevice>().HasIndex(d => d.LastSeenUtc);
    }
}
