using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Data;
using RouteCast.Api.Notifications;

namespace RouteCast.Api.Accounts;

public sealed record EmailSettings(string Host, int Port, bool Tls, string? User, string? Password, string From);
public sealed record MailContext(string? Name = null, string? Company = null, string? Route = null, DateTimeOffset? Departure = null);

public static class EmailSetup
{
    public static void AddEmail(this IServiceCollection services, IConfiguration config)
    {
        var section = config.GetSection("Email");
        if (string.IsNullOrWhiteSpace(section["Host"]))
        {
            services.AddSingleton<IEmailSender, LocalSink>();
            return;
        }
        services.AddSingleton(new EmailSettings(section["Host"]!, section.GetValue("Port", 587), section.GetValue("Tls", true),
            section["User"], section["Password"], section["From"] ?? section["User"] ??
                throw new InvalidOperationException("Missing configuration: Email:From")));
        services.AddSingleton<SmtpMail>();
        services.AddSingleton<IEmailSender>(sp => sp.GetRequiredService<SmtpMail>());
    }
}

public sealed class SmtpMail(EmailSettings mail, AccountSettings accounts, IServiceScopeFactory scopes, ILogger<SmtpMail> log) : IEmailSender
{
    private static readonly TimeSpan Brasilia = TimeSpan.FromHours(-3);

    public async Task SendAsync(string email, Uri link, MailContext context, CancellationToken ct)
    {
        if (!await Send(email, Account(link, context, accounts), ct)) log.LogWarning("Account message not delivered.");
    }

    public Task QuotaAsync(string service, int percent, DateTimeOffset reset) => Send(mail.From,
        new($"{service}: {percent}% da cota de hoje já foi usada", "Cota perto do limite",
            "Ao chegar ao limite, novas consultas a este serviço ficam suspensas até a renovação. As análises usam o que já está guardado e indicam o que faltar.",
            "Abrir o RouteCast", accounts.BaseUri, "Você recebeu esta mensagem porque este endereço administra o RouteCast.")
        { Facts = [("Serviço", service), ("Uso", percent + "%"), ("Renova em", When(reset))] }, default);

    internal static MailContent Account(Uri link, MailContext c, AccountSettings settings)
    {
        static string Period(int minutes) => minutes % 1440 == 0 ? minutes == 1440 ? "24 horas" : minutes / 1440 + " dias"
            : minutes % 60 == 0 ? minutes == 60 ? "1 hora" : minutes / 60 + " horas" : minutes + " minutos";
        var greeting = c.Name == null ? "Olá," : $"Olá, {c.Name}.";
        var invited = $"Vale por {Period(settings.ConfirmationMinutes)} e só pode ser usado uma vez.";
        var company = c.Company ?? "Uma empresa";
        return link.AbsolutePath.Split('/')[^1] switch
        {
            "confirm" => new("Confirme seu cadastro no RouteCast", "Confirme seu e-mail", "Falta só este passo para você entrar e planejar a primeira viagem.",
                "Confirmar e-mail", link, "Você recebeu esta mensagem porque este endereço foi usado para criar uma conta.")
            { Greeting = greeting, Note = $"O link vale por {Period(settings.ConfirmationMinutes)}. Se não foi você, ignore esta mensagem." },
            "reset" => new("Redefinição de senha do RouteCast", "Crie uma nova senha", "Recebemos um pedido para redefinir a senha da sua conta.",
                "Criar nova senha", link, "Você recebeu esta mensagem porque alguém pediu a redefinição da senha desta conta.")
            { Greeting = greeting, Note = $"O link vale por {Period(settings.ResetMinutes)}. Se não foi você, ignore esta mensagem. Sua senha atual continua valendo." },
            "route-invite" => new($"{company} enviou o roteiro da sua viagem", "Seu roteiro está pronto",
                $"{company} escalou você para esta viagem. Crie seu acesso para ver horários, paradas e a previsão de cada trecho.",
                "Ver meu roteiro", link, $"Você recebeu esta mensagem porque {company} informou este endereço ao programar a viagem.")
            {
                Greeting = "Olá,",
                Facts = Facts(("Viagem", c.Route), ("Saída", c.Departure is { } at ? When(at) : null), ("Empresa", c.Company)),
                Note = "O convite " + invited.ToLowerInvariant()
            },
            _ => new($"{company} convidou você para o RouteCast", "Crie seu acesso",
                $"{company} usa o RouteCast para planejar viagens com menos risco de chuva, vento e neblina, e convidou você para a equipe.",
                "Criar meu acesso", link, $"Você recebeu esta mensagem porque {company} informou este endereço no convite.")
            { Greeting = "Olá,", Note = "O convite " + invited.ToLowerInvariant() }
        };
    }

    private static (string, string)[] Facts(params (string Name, string? Value)[] items) =>
        [.. items.Where(i => i.Value != null).Select(i => (i.Name, i.Value!))];
    internal static string When(DateTimeOffset at) => at.ToOffset(Brasilia).ToString("dd/MM 'às' HH:mm");

    public async Task<Acceptance> Notify(Notification item, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RouteCastDbContext>();
        var user = await db.Users.Where(u => u.Id == item.Recipient).Select(u => new { u.Email, u.Name }).SingleOrDefaultAsync(ct);
        if (user == null) return Acceptance.Unavailable;
        var content = new MailContent(item.Title, item.Title, item.Text, item.Action, new(accounts.BaseUri, item.Page),
            "Você recebeu esta mensagem porque participa desta operação no RouteCast. Para receber no celular, ative as notificações no seu perfil.")
        { Greeting = $"Olá, {user.Name}.", Facts = item.Facts };
        return await Send(user.Email, content, ct) ? Acceptance.Accepted : Acceptance.Unavailable;
    }

    private async Task<bool> Send(string to, MailContent content, CancellationToken ct)
    {
        if (to.EndsWith(".invalid", StringComparison.Ordinal)) return false;
        using var client = new SmtpClient(mail.Host, mail.Port) { EnableSsl = mail.Tls, Timeout = 15000 };
        if (mail.User != null) client.Credentials = new NetworkCredential(mail.User, mail.Password);
        using var message = new MailMessage(new MailAddress(mail.From, "RouteCast"), new MailAddress(to))
        { Subject = content.Subject, SubjectEncoding = Encoding.UTF8 };
        message.ReplyToList.Add(new MailAddress(mail.From, "RouteCast"));
        message.Headers.Add("Message-ID", $"<{Guid.NewGuid():N}@{message.From!.Host}>");
        message.Headers.Add("Auto-Submitted", "auto-generated");
        foreach (var (body, type) in new[] { (content.Plain(), MediaTypeNames.Text.Plain), (content.Html(), MediaTypeNames.Text.Html) })
        {
            var view = AlternateView.CreateAlternateViewFromString(body, Encoding.UTF8, type);
            view.TransferEncoding = TransferEncoding.QuotedPrintable;
            message.AlternateViews.Add(view);
        }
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
