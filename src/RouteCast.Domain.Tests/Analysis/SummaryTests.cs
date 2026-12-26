using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using RouteCast.Api.Providers;
using RouteCast.Domain.Tests.Weather;
using System.Text.Json;
using Xunit;

namespace RouteCast.Domain.Tests.Analysis;

public class SummaryTests
{
    [Fact]
    public async Task SummaryUsesOnlySuppliedEvidence()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var handler = new WeatherHandler(async (request, ct) =>
        {
            Assert.Equal("https://api.openai.com/v1/responses", request.RequestUri!.AbsoluteUri);
            var body = await request.Content!.ReadAsStringAsync(ct);
            Assert.DoesNotContain("credential-test", body);
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            Assert.False(root.GetProperty("store").GetBoolean());
            Assert.Equal("json_schema", root.GetProperty("text").GetProperty("format").GetProperty("type").GetString());
            var content = new[] { new { type = "output_text", text = JsonSerializer.Serialize(new { fact = "A", tip = "B" }) } };
            return new HttpResponseMessage
            {
                Content = JsonContent.Create(new
                {
                    status = "completed",
                    output = new[] { new { type = "message", content } }
                })
            };
        });
        using var http = new HttpClient(handler);
        var service = new TravelSummary(http, config);
        Assert.Null(await service.Generate(["A"], ["B"], default));
        config["OpenAI:ApiKey"] = "credential-test";
        Assert.Equal("A B", await service.Generate(["A"], ["B"], default));
        Assert.Null(await service.Generate(["C"], ["B"], default));
        Assert.Equal(2, handler.Calls);
    }
}
