using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Data;

namespace RouteCast.Api.Notifications;

public sealed record PushMessage(string Title, string Body, string Page, string Tag);

public sealed class WebPush : IDisposable
{
    private static readonly TimeSpan DefaultLife = TimeSpan.FromHours(12);
    private readonly HttpClient http;
    private readonly IServiceScopeFactory scopes;
    private readonly TimeProvider clock;
    private readonly ILogger<WebPush> log;
    private readonly ECDsa? signer;
    private readonly string subject;
    public string? PublicKey { get; }

    public WebPush(HttpClient http, IConfiguration config, IServiceScopeFactory scopes, TimeProvider clock, ILogger<WebPush> log)
    {
        (this.http, this.scopes, this.clock, this.log) = (http, scopes, clock, log);
        var section = config.GetSection("Push");
        subject = section["Subject"] ?? config["Registry:BaseUrl"] ?? "https://localhost/";
        if (string.IsNullOrWhiteSpace(section["PublicKey"]) || string.IsNullOrWhiteSpace(section["PrivateKey"])) return;
        PublicKey = section["PublicKey"];
        signer = ECDsa.Create(Key(WebEncoders.Base64UrlDecode(PublicKey!), WebEncoders.Base64UrlDecode(section["PrivateKey"]!)));
    }

    public async Task<bool> SendAsync(Guid user, PushMessage message, DateTimeOffset? until, CancellationToken ct)
    {
        if (signer == null) return false;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RouteCastDbContext>();
        var devices = await db.Set<PushDevice>().AsNoTracking().Where(d => d.UserId == user).ToListAsync(ct);
        if (devices.Count == 0) return false;
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonSerializerOptions.Web);
        var life = until - clock.GetUtcNow() is { } left && left > TimeSpan.Zero ? left : DefaultLife;
        var answers = await Task.WhenAll(devices.Select(async d => (d.Id, Status: await PostAsync(d, payload, life, ct))));
        var gone = answers.Where(a => a.Status is HttpStatusCode.NotFound or HttpStatusCode.Gone).Select(a => a.Id).ToArray();
        if (gone.Length > 0) await db.Set<PushDevice>().Where(d => gone.Contains(d.Id)).ExecuteDeleteAsync(ct);
        return answers.Any(a => a.Status is >= HttpStatusCode.OK and < HttpStatusCode.MultipleChoices);
    }

    private async Task<HttpStatusCode?> PostAsync(PushDevice device, byte[] payload, TimeSpan life, CancellationToken ct)
    {
        try
        {
            using var local = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            using var request = new HttpRequestMessage(HttpMethod.Post, device.Endpoint)
            {
                Content = new ByteArrayContent(Encrypt(payload, WebEncoders.Base64UrlDecode(device.PublicKey),
                    WebEncoders.Base64UrlDecode(device.Secret), local, RandomNumberGenerator.GetBytes(16)))
            };
            request.Content.Headers.ContentType = new("application/octet-stream");
            request.Content.Headers.ContentEncoding.Add("aes128gcm");
            request.Headers.Add("TTL", ((int)life.TotalSeconds).ToString());
            request.Headers.Add("Urgency", "high");
            request.Headers.TryAddWithoutValidation("Authorization", $"vapid t={Token(new Uri(device.Endpoint))}, k={PublicKey}");
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) log.LogWarning("Push refused ({Status}).", (int)response.StatusCode);
            return response.StatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or CryptographicException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning("Push failed ({Error}).", e.GetType().Name);
            return null;
        }
    }

    private string Token(Uri endpoint)
    {
        static string Part(object value) => WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(value));
        var content = Part(new { typ = "JWT", alg = "ES256" }) + "." +
            Part(new { aud = endpoint.GetLeftPart(UriPartial.Authority), exp = clock.GetUtcNow().AddHours(12).ToUnixTimeSeconds(), sub = subject });
        byte[] signature;
        lock (signer!) signature = signer.SignData(Encoding.ASCII.GetBytes(content), HashAlgorithmName.SHA256);
        return content + "." + WebEncoders.Base64UrlEncode(signature);
    }

    private static ECParameters Key(byte[] point, byte[]? secret = null)
    {
        if (point.Length != 65 || point[0] != 4) throw new CryptographicException("Invalid P-256 point.");
        return new() { Curve = ECCurve.NamedCurves.nistP256, D = secret, Q = new() { X = point[1..33], Y = point[33..] } };
    }

    // RFC 8291, com o registro único da RFC 8188.
    internal static byte[] Encrypt(byte[] payload, byte[] receiver, byte[] secret, ECDiffieHellman local, byte[] salt)
    {
        var own = local.ExportParameters(false).Q;
        byte[] sender = [4, .. own.X!, .. own.Y!];
        using var remote = ECDiffieHellman.Create(Key(receiver));
        var shared = local.DeriveRawSecretAgreement(remote.PublicKey);
        var input = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, secret, [.. "WebPush: info\0"u8, .. receiver, .. sender]);
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, input, 16, salt, [.. "Content-Encoding: aes128gcm\0"u8]);
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, input, 12, salt, [.. "Content-Encoding: nonce\0"u8]);
        byte[] plain = [.. payload, 2];
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, cipher, tag);
        var size = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(size, 4096);
        return [.. salt, .. size, (byte)sender.Length, .. sender, .. cipher, .. tag];
    }

    public void Dispose() => signer?.Dispose();
}
