using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;

namespace RouteCast.Api.Data.Config;

public static class DatabaseConfig
{
    public static IServiceCollection AddDatabaseConfiguration(this IServiceCollection services, IConfiguration configuration) =>
        services.AddDbContext<RouteCastDbContext>(options => options.UseRouteCast(configuration.GetConnectionString("DefaultConnection")));

    public static T UseRouteCast<T>(this T options, string? connection) where T : DbContextOptionsBuilder
    {
        options.UseNpgsql(connection, postgres => postgres.UseNetTopologySuite(handleOrdinates: Ordinates.XYM));
        return options;
    }
}
