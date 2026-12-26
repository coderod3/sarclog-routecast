using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Data.EntityConfigurations;
using RouteCast.Api.Models;
using RouteCast.Api.Pavement;
using RouteCast.Api.Providers;
using RouteCast.Api.Weather;

namespace RouteCast.Api.Data;

public class RouteCastDbContext : DbContext
{
    public RouteCastDbContext(DbContextOptions<RouteCastDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        ForecastRecord.Configure(modelBuilder);
        RoadSurface.Configure(modelBuilder);
        modelBuilder.Entity<ApiUsage>().HasKey(x => new { x.Service, x.Day });

        modelBuilder.ApplyConfiguration(new UserConfiguration());
    }
}
