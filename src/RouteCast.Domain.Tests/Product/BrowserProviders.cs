using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using System.Net;

[assembly: HostingStartup(typeof(RouteCast.Domain.Tests.Product.BrowserProviders))]
namespace RouteCast.Domain.Tests.Product;

public sealed class BrowserProviders : IHostingStartup
{
    public void Configure(IWebHostBuilder builder)
    {
        var scenario = Environment.GetEnvironmentVariable("ROUTECAST_BROWSER_SCENARIO");
        var world = new ProviderSimulator(TimeProvider.System)
        {
            HereMap = HttpStatusCode.TooManyRequests,
            Rain = scenario == "connections" ? 0 : 30,
            Warning = scenario == "full",
            Outage = TimeSpan.FromSeconds(scenario == "gaps" ? 18 : 0),
            Changing = scenario == "gaps"
        };
        builder.ConfigureServices(services => services.AddSingleton<IHttpMessageHandlerBuilderFilter>(world));
    }
}
