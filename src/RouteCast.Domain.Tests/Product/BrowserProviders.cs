using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

[assembly: HostingStartup(typeof(RouteCast.Domain.Tests.Product.BrowserProviders))]
namespace RouteCast.Domain.Tests.Product;

public sealed class BrowserProviders : IHostingStartup
{
    public void Configure(IWebHostBuilder builder)
    {
        var scenario = Environment.GetEnvironmentVariable("ROUTECAST_BROWSER_SCENARIO");
        var world = new ProviderSimulator(TimeProvider.System)
        {
            Rain = scenario == "connections" ? 0 : 30,
            Warning = scenario == "full",
            Outage = TimeSpan.FromSeconds(scenario == "gaps" ? 32 : 0),
            Changing = scenario == "gaps"
        };
        builder.ConfigureServices(services => services.AddSingleton<IHttpMessageHandlerBuilderFilter>(world));
    }
}
