using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NetTopologySuite.Geometries;
using RouteCast.Api.Accounts;
using RouteCast.Api.Billing;
using RouteCast.Api.Cargo;
using RouteCast.Api.Connections;
using RouteCast.Api.Data;
using RouteCast.Api.Fleet;
using RouteCast.Api.Models;
using RouteCast.Api.Models.Enums;
using RouteCast.Api.Planning;
using RouteCast.Domain.Connections;
using RouteCast.Domain.Registry;
using RouteCast.Domain.Risk;

[assembly: HostingStartup(typeof(RouteCast.Demo.DemoStartup))]
namespace RouteCast.Demo;

public sealed class DemoStartup : IHostingStartup
{
    public void Configure(IWebHostBuilder builder) =>
        builder.ConfigureServices(services =>
        {
            services.AddHostedService<DemoCompany>();
            services.TryAddSingleton<IBillingGateway, SimulatedBilling>();
        });
}

public sealed class DemoCompany(IServiceScopeFactory scopes, IConfiguration config, IHostEnvironment environment) : IHostedService
{
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    public async Task StartAsync(CancellationToken ct)
    {
        if (!environment.IsDevelopment()) throw new InvalidOperationException("Demo data requires Development.");
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RouteCastDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
        if (!await db.Users.AnyAsync(ct)) await AddCompany(db, hasher, ct);
        if (!await db.Companies.AnyAsync(c => c.Document == Partner, ct)) await AddPartner(db, hasher, ct);
        var now = DateTimeOffset.UtcNow;
        await db.Set<TransportDemand>().Where(d => d.Status == DemandStatus.Open && d.PickupUntil < now.AddDays(1) &&
            db.Companies.Any(c => c.Id == d.CompanyId && c.Document == Partner))
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.PickupFrom, now).SetProperty(d => d.PickupUntil, now.AddDays(7)), ct);
    }

    private const string Partner = "fixture-partner";

    private async Task AddPartner(RouteCastDbContext db, IPasswordHasher<User> hasher, CancellationToken ct)
    {
        var company = new Company { Name = "Cooperativa de teste", Kind = AccountKind.Company, Document = Partner, Plan = "Intermediate" };
        AddMember(db, hasher, company, "Gestor da cooperativa", "coop", UserRole.Manager, "Demo:Manager");
        var cargo = new CargoType { CompanyId = company.Id, Category = CargoCategory.General, Name = "Peças embaladas", Profile = Registration.Defaults(CargoCategory.General) };
        var fragile = new CargoType { CompanyId = company.Id, Category = CargoCategory.Fragile, Name = "Louças", Profile = Registration.Defaults(CargoCategory.Fragile) };
        db.AddRange(cargo, fragile);
        Place sao = new("São Paulo, SP, Brasil", -23.5505, -46.6333), registro = new("Registro, SP, Brasil", -24.4979, -47.8449),
            curitiba = new("Curitiba, PR, Brasil", -25.4296, -49.2713);
        Demand(sao, curitiba, cargo, 400, 2);
        Demand(registro, curitiba, fragile, 250, 1.5m);
        Demand(curitiba, sao, cargo, 1200, 6);
        await db.SaveChangesAsync(ct);

        void Demand(Place from, Place to, CargoType type, decimal kg, decimal volume) => db.Add(new TransportDemand
        {
            CompanyId = company.Id,
            CargoId = type.Id,
            OriginLabel = from.Label,
            DestinationLabel = to.Label,
            Origin = new Point(from.Longitude, from.Latitude) { SRID = 4326 },
            Destination = new Point(to.Longitude, to.Latitude) { SRID = 4326 },
            PickupFrom = DateTimeOffset.UtcNow,
            PickupUntil = DateTimeOffset.UtcNow.AddDays(7),
            Kg = kg,
            CubicMeters = volume,
            Created = DateTimeOffset.UtcNow
        });
    }

    private void AddMember(RouteCastDbContext db, IPasswordHasher<User> hasher, Company company, string name, string login, UserRole role, string secret,
        string? phone = null)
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
            Phone = phone,
            AcceptedUtc = DateTimeOffset.UtcNow,
            TermsVersion = "fixture",
            PrivacyVersion = "fixture"
        });
    }

    private async Task AddCompany(RouteCastDbContext db, IPasswordHasher<User> hasher, CancellationToken ct)
    {
        var company = new Company
        {
            Name = "Empresa de teste",
            Kind = AccountKind.Company,
            Document = "fixture",
            Plan = "Intermediate",
            Meal = true
        };
        Member("Gestor de teste", "gestor", UserRole.Manager, "Demo:Manager");
        Member("Ana • Teste", "ana", UserRole.Driver, "Demo:Driver", "16900000001");
        Member("Carlos • Teste", "carlos", UserRole.Driver, "Demo:Driver", "16900000002");
        string[] names = ["Alimentos refrigerados", "Animais vivos", "Grãos a granel", "Vidros e cerâmicas", "Carga geral"];
        foreach (var category in Enum.GetValues<CargoCategory>())
            db.Add(new CargoType
            {
                CompanyId = company.Id,
                Category = category,
                Name = names[(int)category],
                Profile = Registration.Defaults(category)
            });
        Truck("VUC", "TST1A01", 3000, 14, 290, 210, 620, 3500, 6500, false, VehicleBodyType.Closed, units: 2);
        Truck("Truck", "TST2B02", 12000, 45, 390, 250, 1020, 9500, 22000, true, VehicleBodyType.Closed, true);
        Truck("Carreta", "TST3C03", 26000, 75, 410, 255, 1720, 15000, 42000, true, VehicleBodyType.Open);
        await db.SaveChangesAsync(ct);

        void Member(string name, string login, UserRole role, string secret, string? phone = null) =>
            AddMember(db, hasher, company, name, login, role, secret, phone);
        void Truck(string name, string plate, int kg, int volume, int height, int width, int length, int tare,
            int gross, bool high, VehicleBodyType body, bool refrigerated = false, int units = 1) =>
            db.Add(new Vehicle
            {
                CompanyId = company.Id,
                Plate = plate,
                Units = units,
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
