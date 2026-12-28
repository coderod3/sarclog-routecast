using RouteCast.Api.Analysis;
using RouteCast.Api.Pavement;
using RouteCast.Api.Routing;
using RouteCast.Api.Weather;

namespace RouteCast.Api.Providers;

public static class ProviderSetup
{
    private const string Here = "HereTruck", MapAttributes = "MapAttributes", Surface = "Valhalla", Timeline = "Timeline",
        Alternate = "OpenMeteo", Notices = "Inmet";

    public static void AddProviders(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<IApiQuota, ApiQuota>();
        services.AddSingleton<IForecastStore, ForecastStore>();
        services.AddSingleton<IPavementStore, PavementStore>();
        services.AddSingleton<PavementCooldown>();

        IHttpClientBuilder Client(string name, int seconds, Uri? address = null) => services.AddHttpClient(name, http =>
        {
            http.BaseAddress = address;
            http.Timeout = TimeSpan.FromSeconds(seconds);
            http.MaxResponseContentBufferSize = 32_000_000;
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        { AllowAutoRedirect = false, AutomaticDecompression = System.Net.DecompressionMethods.All });
        static Uri Address(string value)
        {
            var uri = new Uri(value);
            return uri.Scheme == Uri.UriSchemeHttps || uri.IsLoopback ? uri
                : throw new InvalidOperationException("External providers require HTTPS.");
        }

        Client(Here, 30, Address(config["HereMaps:BaseUrl"] ?? "https://router.hereapi.com/")).WithQuota(ApiService.Routing);
        Client(MapAttributes, 10).WithQuota(ApiService.MapAttributes);
        Client(Surface, 20, Address(config["Pavement:Valhalla:BaseUrl"] ?? "https://valhalla1.openstreetmap.de/"))
            .ConfigureHttpClient(http => http.DefaultRequestHeaders.UserAgent.ParseAdd("RouteCast/1.0")).WithQuota(ApiService.Surface);
        Client(Timeline, 15);
        Client(Alternate, 8);
        Client(Notices, 15);
        Client(nameof(Geocoder), 8).AddTypedClient<Geocoder>().WithQuota(ApiService.Search);
        Client(nameof(TravelSummary), 8).AddTypedClient<TravelSummary>().WithQuota(ApiService.Summary);

        HttpClient Http(IServiceProvider sp, string name) => sp.GetRequiredService<IHttpClientFactory>().CreateClient(name);
        var ttl = TimeSpan.FromMinutes(config.GetValue("Weather:FreshMinutes", 30));
        var stale = TimeSpan.FromMinutes(config.GetValue("Weather:StaleMinutes", 330));
        ForecastCache Cache(IServiceProvider sp, IHourlyProvider provider, int capacity, int concurrency) =>
            new(provider, sp.GetRequiredService<TimeProvider>(), capacity, ttl, stale, concurrency,
                store: sp.GetRequiredService<IForecastStore>());

        services.AddSingleton(sp =>
        {
            var clock = sp.GetRequiredService<TimeProvider>();
            var quota = sp.GetRequiredService<IApiQuota>();
            var main = Cache(sp, new TimelineProvider(Http(sp, Timeline), config["VisualCrossing:ApiKey"] ?? "", clock,
                config.GetValue("Weather:BatchSize", 20), quota), config.GetValue("Weather:MemoryHours", 300_000),
                config.GetValue("Weather:Concurrency", 1));
            var alternate = config.GetValue("Weather:OpenMeteo", true)
                ? Cache(sp, new OpenMeteo(Http(sp, Alternate), clock, quota), 100_000, 4) : null;
            return new ForecastCollector(main, alternate, config.GetValue("Weather:Inmet", true)
                ? new Inmet(Http(sp, Notices), clock, useGlobalCache: true) : null);
        });

        services.AddSingleton<ValhallaOptions>(_ => new(config.GetValue("Pavement:Valhalla:ChunkMeters", 170_000d),
            config.GetValue("Pavement:Valhalla:Concurrency", 1),
            TimeSpan.FromMilliseconds(config.GetValue("Pavement:Valhalla:IntervalMs", 1000)),
            config.GetValue("Pavement:Valhalla:MaxCalls", 60)));
        services.AddSingleton(sp => new ValhallaSurface(Http(sp, Surface), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ValhallaOptions>()));
        services.AddScoped(sp =>
        {
            var providers = new List<IPavementProvider>();
            if (config.GetValue("Pavement:Here", true))
                providers.Add(new HereMapAttributes(Http(sp, MapAttributes), config["HereMaps:ApiKey"] ?? "",
                    config.GetValue("Pavement:HereBatches", 2)));
            if (!string.IsNullOrWhiteSpace(config["Pavement:Valhalla:BaseUrl"])) providers.Add(sp.GetRequiredService<ValhallaSurface>());
            return new PavementSource(providers, sp.GetRequiredService<IPavementStore>(), sp.GetRequiredService<PavementCooldown>());
        });

        services.AddScoped<IRouteSource>(sp => new HereRoutes(new TruckRouteClient(Http(sp, Here), config["HereMaps:ApiKey"] ?? ""),
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(new AnalysisLimits(config.GetValue("Analysis:MaxCells", 2000),
            Math.Clamp(config.GetValue("Analysis:TimeoutSeconds", 13), 5, 110)));
        services.AddScoped<AnalysisService>();
        services.AddScoped<IAnalysisEngine, AnalysisEngine>();
    }

    private static IHttpClientBuilder WithQuota(this IHttpClientBuilder client, ApiService service) =>
        client.AddHttpMessageHandler(sp => new QuotaHandler(sp.GetRequiredService<IApiQuota>(), service));
}
