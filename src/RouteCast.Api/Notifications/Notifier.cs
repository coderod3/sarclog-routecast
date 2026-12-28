using RouteCast.Api.Accounts;

namespace RouteCast.Api.Notifications;

public sealed record Notification(Guid Key, Guid Recipient, string Title, string Text, string Page, string Action,
    (string Name, string Value)[] Facts, DateTimeOffset? Until = null);
public enum Acceptance { Unavailable, Accepted, Uncertain }

public interface INotificationTransport
{
    Task<Acceptance> Push(Notification item, CancellationToken ct);
    Task<Acceptance> Email(Notification item, CancellationToken ct);
}

public sealed class Notifier(WebPush push, IServiceProvider services) : INotificationTransport
{
    public async Task<Acceptance> Push(Notification item, CancellationToken ct) =>
        await push.SendAsync(item.Recipient, new(item.Title, item.Text, item.Page, item.Key.ToString("N")), item.Until, ct)
            ? Acceptance.Accepted : Acceptance.Unavailable;

    public Task<Acceptance> Email(Notification item, CancellationToken ct) =>
        services.GetService<SmtpMail>() is { } mail ? mail.Notify(item, ct) : Task.FromResult(Acceptance.Unavailable);
}

public static class NotificationSetup
{
    public static void AddNotifications(this IServiceCollection services)
    {
        services.AddHttpClient("push", client => client.Timeout = TimeSpan.FromSeconds(10));
        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<WebPush>(sp, sp.GetRequiredService<IHttpClientFactory>().CreateClient("push")));
        services.AddSingleton<INotificationTransport, Notifier>();
    }
}
