using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using RouteCast.Api.Notifications;
using RouteCast.Api.Routing;
using Xunit;

namespace RouteCast.Domain.Tests.Registry;

public class WebPushTests
{
    [Fact]
    public void EncryptionMatchesRfc8291Example()
    {
        static byte[] D(string value) => WebEncoders.Base64UrlDecode(value);
        var sender = D("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
        using var local = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = D("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"),
            Q = new() { X = sender[1..33], Y = sender[33..] }
        });
        var message = WebPush.Encrypt("When I grow up, I want to be a watermelon"u8.ToArray(),
            D("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4"),
            D("BTBZMqHH6r4Tts7J_aSIgg"), local, D("DGv6ra1nlYgDCS1FRnbzlw"));
        Assert.Equal("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN",
            WebEncoders.Base64UrlEncode(message));
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/x", true)]
    [InlineData("https://web.push.apple.com/x", true)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/x", true)]
    [InlineData("http://fcm.googleapis.com/x", false)]
    [InlineData("https://fcm.googleapis.com.example.com/x", false)]
    [InlineData("https://evilfcm.googleapis.com/x", false)]
    [InlineData("https://127.0.0.1/x", false)]
    [InlineData(null, false)]
    public void OnlyKnownPushServicesAreCalled(string? endpoint, bool trusted) => Assert.Equal(trusted, PushEndpoints.Trusted(endpoint));

    [Fact]
    public void SegmentsAreNamedAfterCities()
    {
        Assert.Equal("Limeira – Campinas", Localities.Between(new(-22.565, -47.40), new(-22.905, -47.06)));
        Assert.Equal("Campinas", Localities.Between(new(-22.90, -47.06), new(-22.91, -47.07)));
        Assert.Null(Localities.Near(new(-30, -30)));
    }
}
