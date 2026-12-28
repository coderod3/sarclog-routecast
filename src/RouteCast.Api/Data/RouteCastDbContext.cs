using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Billing;
using RouteCast.Api.Cargo;
using RouteCast.Api.Connections;
using RouteCast.Api.Data.EntityConfigurations;
using RouteCast.Api.Fleet;
using RouteCast.Api.Models;
using RouteCast.Api.Notifications;
using RouteCast.Api.Pavement;
using RouteCast.Api.Planning;
using RouteCast.Api.Providers;
using RouteCast.Api.Weather;

namespace RouteCast.Api.Data;

public class RouteCastDbContext : DbContext
{
    public RouteCastDbContext(DbContextOptions<RouteCastDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();

    public DbSet<Company> Companies => Set<Company>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<VehicleType> VehicleTypes => Set<VehicleType>();
    public DbSet<CargoType> CargoTypes => Set<CargoType>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        PlanningModel.Configure(modelBuilder);
        ConnectionModel.Configure(modelBuilder);
        PushDevice.Configure(modelBuilder);
        Charge.Configure(modelBuilder);
        ForecastRecord.Configure(modelBuilder);
        RoadSurface.Configure(modelBuilder);
        modelBuilder.Entity<ApiUsage>().HasKey(x => new { x.Service, x.Day });

        modelBuilder.ApplyConfiguration(new UserConfiguration());
        var membership = modelBuilder.Entity<Membership>();
        membership.HasKey(m => m.UserId);
        membership.HasOne(m => m.User).WithOne().HasForeignKey<Membership>(m => m.UserId);
        membership.HasOne(m => m.Company).WithMany().HasForeignKey(m => m.CompanyId).OnDelete(DeleteBehavior.Restrict);
        membership.Property(m => m.Phone).HasMaxLength(20);
        membership.HasIndex(m => m.ConfirmationHash).IsUnique();
        membership.HasIndex(m => m.ResetHash).IsUnique();
        membership.HasIndex(m => m.InvitationHash).IsUnique();

        var type = modelBuilder.Entity<VehicleType>();
        modelBuilder.Entity<Company>().Property(c => c.LeadMinutes).HasDefaultValue(30);
        type.HasKey(t => new { t.CompanyId, t.Id });
        type.HasOne<Company>().WithMany().HasForeignKey(t => t.CompanyId).OnDelete(DeleteBehavior.Restrict);
        var vehicle = modelBuilder.Entity<Vehicle>();
        vehicle.HasKey(v => new { v.CompanyId, v.Id });
        vehicle.Property(v => v.Units).HasDefaultValue(1);
        vehicle.HasIndex(v => new { v.CompanyId, v.Plate }).IsUnique();
        vehicle.HasOne(v => v.Type).WithMany().HasForeignKey(v => new { v.CompanyId, v.TypeId })
            .OnDelete(DeleteBehavior.Restrict);
        var cargo = modelBuilder.Entity<CargoType>();
        cargo.HasKey(t => new { t.CompanyId, t.Id });
        cargo.HasOne<Company>().WithMany().HasForeignKey(t => t.CompanyId).OnDelete(DeleteBehavior.Restrict);
        cargo.OwnsOne(t => t.Profile);
    }
}
