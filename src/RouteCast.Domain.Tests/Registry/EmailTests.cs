using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RouteCast.Api.Accounts;
using Xunit;

namespace RouteCast.Domain.Tests.Registry;

public class EmailTests
{
    [Fact]
    public async Task AccountLinkIsDeliveredBySmtp()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var received = Receive(listener);
        var accounts = new AccountSettings(new string('k', 40), new("https://example.invalid/"), "1", "1", 10, 10);
        var mail = new SmtpMail(new("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, false, null, null, "from@example.invalid"),
            accounts, new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), NullLogger<SmtpMail>.Instance);
        await mail.SendAsync("to@example.com", new("https://example.invalid/reset#token=abc"), new("Ana"), default);
        var text = await received.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("RCPT TO:<to@example.com>", text);
        Assert.Contains("From: ", text);
        Assert.Contains("multipart/alternative", text);
        Assert.Contains("text/html", text);
        Assert.Contains("text/plain", text);
        Assert.Contains("quoted-printable", text);
        Assert.DoesNotContain("base64", text);
        Assert.Single(text.Split('\n'), l => l.StartsWith("Message-ID: <", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("confirm", "Confirmar e-mail", "24 horas")]
    [InlineData("reset", "Criar nova senha", "30 minutos")]
    [InlineData("invite", "Criar meu acesso", "24 horas")]
    [InlineData("route-invite", "Ver meu roteiro", "Limeira")]
    public void EveryAccountMessageHasButtonContextAndPlainText(string page, string action, string detail)
    {
        var link = new Uri($"https://example.invalid/{page}#token=abc");
        var mail = SmtpMail.Account(link, new("Ana <b>", "Transportes & Cia", "Limeira → Santos", DateTimeOffset.UnixEpoch),
            new(new string('k', 40), new("https://example.invalid/"), "1", "1", 1440, 30));
        foreach (var body in new[] { mail.Html(), mail.Plain() })
        {
            Assert.Contains(action, body);
            Assert.Contains(link.AbsoluteUri, body);
            Assert.Contains(detail, body);
        }
        Assert.DoesNotContain("<b>", mail.Html());
        Assert.DoesNotContain("Transportes & Cia", mail.Html());
    }

    [Fact]
    public async Task FailureDoesNotBreakTheRequest()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var mail = new SmtpMail(new("127.0.0.1", port, false, null, null, "from@example.invalid"),
            new(new string('k', 40), new("https://example.invalid/"), "1", "1", 10, 10),
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), NullLogger<SmtpMail>.Instance);
        await mail.SendAsync("to@example.com", new("https://example.invalid/confirm#token=abc"), new("Ana"), default);
    }

    [Theory]
    [InlineData(null, typeof(LocalSink))]
    [InlineData("smtp.example.invalid", typeof(SmtpMail))]
    public void DeliveryDependsOnConfiguration(string? host, Type expected)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["Email:Host"] = host, ["Email:From"] = "from@example.invalid" }).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(new AccountSettings(new string('k', 40), new("https://example.invalid/"), "1", "1", 10, 10));
        services.AddEmail(config);
        Assert.IsType(expected, services.BuildServiceProvider().GetRequiredService<IEmailSender>());
    }

    private static async Task<string> Receive(TcpListener listener)
    {
        using var client = await listener.AcceptTcpClientAsync();
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream);
        await using var writer = new StreamWriter(stream) { AutoFlush = true, NewLine = "\r\n" };
        var all = new List<string>();
        await writer.WriteLineAsync("220 local");
        bool data = false;
        while (await reader.ReadLineAsync() is { } line)
        {
            all.Add(line);
            if (data && line != ".") continue;
            if (line == "QUIT") break;
            data = line == "DATA";
            await writer.WriteLineAsync(data ? "354 go" : "250 ok");
            if (line == ".") break;
        }
        return string.Join('\n', all);
    }
}
