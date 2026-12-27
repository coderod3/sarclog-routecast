using System.Net;
using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Data;
using RouteCast.Api.Planning;

namespace RouteCast.Api.Accounts;

public sealed record EmailSettings(string Host, int Port, bool Tls, string? User, string? Password, string From);

public static class EmailSetup
{
    public static void AddEmail(this IServiceCollection services, IConfiguration config)
    {
        var section = config.GetSection("Email");
        if (string.IsNullOrWhiteSpace(section["Host"]))
        {
            services.AddSingleton<IEmailSender, LocalSink>();
            services.AddSingleton<INotificationTransport, OfflineTransport>();
            return;
        }
        services.AddSingleton(new EmailSettings(section["Host"]!, section.GetValue("Port", 587), section.GetValue("Tls", true),
            section["User"], section["Password"], section["From"] ?? section["User"] ??
                throw new InvalidOperationException("Missing configuration: Email:From")));
        services.AddSingleton<SmtpMail>();
        services.AddSingleton<IEmailSender>(sp => sp.GetRequiredService<SmtpMail>());
        services.AddSingleton<INotificationTransport>(sp => sp.GetRequiredService<SmtpMail>());
    }
}

public sealed class SmtpMail(EmailSettings mail, AccountSettings accounts, IServiceScopeFactory scopes, ILogger<SmtpMail> log)
    : IEmailSender, INotificationTransport
{
    public async Task SendAsync(string email, Uri link, CancellationToken ct)
    {
        var (subject, text) = link.AbsolutePath.Split('/')[^1] switch
        {
            "confirm" => ("Confirme seu cadastro", "Confirme seu e-mail para entrar no RouteCast:"),
            "reset" => ("Redefinição de senha", "Defina uma nova senha. Se você não fez este pedido, ignore a mensagem:"),
            "route-invite" => ("Você recebeu um roteiro", "Crie seu acesso para ver o roteiro da viagem:"),
            _ => ("Convite para o RouteCast", "Crie seu acesso à empresa:")
        };
        if (!await Send(email, subject, text + "\n\n" + link + "\n\nO link tem validade limitada.", ct))
            log.LogWarning("Account message not delivered.");
    }

    public Task<Acceptance> Push(Notification item, CancellationToken ct) => Task.FromResult(Acceptance.Unavailable);

    public async Task<Acceptance> Email(Notification item, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RouteCastDbContext>();
        var email = await db.Users.Where(u => u.Id == item.Recipient).Select(u => u.Email).SingleOrDefaultAsync(ct);
        if (email == null) return Acceptance.Unavailable;
        return await Send(email, item.Link.Contains("/connections/") ? "Conexões entre empresas" : "Aviso de viagem", Describe(item.Message) + "\n\n" + accounts.BaseUri, ct)
            ? Acceptance.Accepted : Acceptance.Unavailable;
    }

    internal static string Describe(string message) => message switch
    {
        "WorseBand" => "O risco de uma viagem programada subiu de nível. Reavalie o horário.",
        "IndexIncrease" => "O índice de risco de uma viagem programada aumentou. Reavalie o horário.",
        "NewWarning" => "O INMET publicou um aviso para o trajeto de uma viagem programada.",
        "Recovered" => "O risco de uma viagem em alerta voltou ao nível aprovado.",
        "LateStart" => "O motorista ainda não confirmou o início de uma viagem.",
        "Completed" => "Uma viagem foi concluída.",
        "NewOpportunities" => "Há novas oportunidades de transporte compatíveis com o que sua empresa publicou.",
        "InterestReceived" => "Outra empresa tem interesse em uma oportunidade. Entre para aceitar ou recusar.",
        "ConnectionAccepted" => "Sua conexão foi aceita. O contato da outra empresa já está disponível.",
        "ConnectionDeclined" => "A outra empresa recusou a conexão.",
        "ConnectionClosed" => "Uma oportunidade em que você tinha interesse não está mais disponível.",
        "ConnectionChanged" => "O horário de coleta de uma conexão mudou. Confira se ainda atende.",
        "ConnectionCancelled" => "A viagem de uma conexão foi cancelada. Sua demanda voltou a ficar disponível.",
        _ => message
    };

    private async Task<bool> Send(string to, string subject, string text, CancellationToken ct)
    {
        using var client = new SmtpClient(mail.Host, mail.Port) { EnableSsl = mail.Tls, Timeout = 15000 };
        if (mail.User != null) client.Credentials = new NetworkCredential(mail.User, mail.Password);
        using var message = new MailMessage(new MailAddress(mail.From, "RouteCast"), new MailAddress(to))
        { Subject = "RouteCast · " + subject, Body = text };
        try
        {
            await client.SendMailAsync(message, ct);
            return true;
        }
        catch (Exception e) when (e is SmtpException or IOException)
        {
            log.LogWarning("SMTP delivery failed ({Error}).", e.GetType().Name);
            return false;
        }
    }
}
