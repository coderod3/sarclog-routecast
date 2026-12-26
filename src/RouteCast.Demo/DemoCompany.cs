using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RouteCast.Api.Accounts;
using RouteCast.Api.Cargo;
using RouteCast.Api.Data;
using RouteCast.Api.Fleet;
using RouteCast.Api.Models;
using RouteCast.Api.Models.Enums;
using RouteCast.Domain.Registry;
using RouteCast.Domain.Risk;

[assembly: HostingStartup(typeof(RouteCast.Demo.DemoStartup))]
namespace RouteCast.Demo;

public sealed class DemoStartup : IHostingStartup
{
    public void Configure(IWebHostBuilder builder) =>
        builder.ConfigureServices(services => services.AddHostedService<DemoCompany>());
}

public sealed class DemoCompany(IServiceScopeFactory scopes, IConfiguration config, IHostEnvironment environment) : IHostedService
{
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    public async Task StartAsync(CancellationToken ct)
    {
        if (!environment.IsDevelopment()) throw new InvalidOperationException("Demo data requires Development.");
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RouteCastDbContext>();
        if (await db.Users.AnyAsync(ct)) return;
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
        var company = new Company
        {
            Name = "Empresa de teste",
            Kind = AccountKind.Company,
            Document = "fixture",
            Plan = "Intermediate",
            Meal = true
        };
        Member("Gestor de teste", "gestor", UserRole.Manager, "Demo:Manager");
        Member("Ana • Teste", "ana", UserRole.Driver, "Demo:Driver");
        Member("Carlos • Teste", "carlos", UserRole.Driver, "Demo:Driver");
        string[] names = ["Alimentos refrigerados", "Animais vivos", "Grãos a granel", "Vidros e cerâmicas", "Carga geral"];
        foreach (var category in Enum.GetValues<CargoCategory>())
            db.Add(new CargoType
            {
                CompanyId = company.Id,
                Category = category,
                Name = names[(int)category],
                Profile = Registration.Defaults(category)
            });
        Truck("VUC", "TST1A01", 3000, 14, 290, 210, 620, 3500, 6500, false, VehicleBodyType.Closed);
        Truck("Truck", "TST2B02", 12000, 45, 390, 250, 1020, 9500, 22000, true, VehicleBodyType.Closed, true);
        Truck("Carreta", "TST3C03", 26000, 75, 410, 255, 1720, 15000, 42000, true, VehicleBodyType.Open);
        await db.SaveChangesAsync(ct);

        void Member(string name, string login, UserRole role, string secret)
        {
            var password = config[secret];
            if (password?.Length is not >= 20) throw new InvalidOperationException("Local credentials missing: " + secret);
            var user = new User { Id = Guid.NewGuid(), Email = login + "@routecast.invalid", Name = name, Role = role };
            user.PasswordHash = hasher.HashPassword(user, password);
            db.Add(new Membership
            {
                Company = company,
                User = user,
                Confirmed = true,
                AcceptedUtc = DateTimeOffset.UtcNow,
                TermsVersion = "fixture",
                PrivacyVersion = "fixture"
            });
        }
        void Truck(string name, string plate, int kg, int volume, int height, int width, int length, int tare,
            int gross, bool high, VehicleBodyType body, bool refrigerated = false) =>
            db.Add(new Vehicle
            {
                CompanyId = company.Id,
                Plate = plate,
                CapacityKg = kg,
                CapacityCubicMeters = volume,
                High = high,
                TareKg = tare,
                GrossKg = gross,
                LengthCm = length,
                WidthCm = width,
                Refrigerated = refrigerated,
                Type = new VehicleType
                {
                    CompanyId = company.Id,
                    Category = name,
                    HeightCm = height,
                    Body = body,
                    AverageSpeedKph = 65
                }
            });
    }
}
