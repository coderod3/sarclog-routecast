using RouteCast.Domain.Planning;
using RouteCast.Domain.Risk;
using Xunit;

namespace RouteCast.Domain.Tests.Registry;

public class OperationsTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;
    [Theory]
    [InlineData("24.999", false)]
    [InlineData("25", true)]
    [InlineData("26", true)]
    public void ExactDelta(string amount, bool alert)
    {
        var delta = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(alert, Operations.Alert(RiskLevel.Low, 0, RiskLevel.Moderate, delta, [], []) != null);
    }

    [Fact]
    public void WarningIdentityAndBand()
    {
        var notice = new Bulletin("fixture", 1, OfficialWeatherWarning.Orange, At, At.AddHours(1));
        string? Compare(Bulletin current) => Operations.Alert(RiskLevel.High, 60, RiskLevel.High, 60, [notice], [current]);
        Assert.Null(Compare(notice));
        Assert.Null(Compare(notice with { Severity = OfficialWeatherWarning.Yellow }));
        Assert.NotNull(Compare(notice with { Segment = 0 }));
        Assert.NotNull(Compare(notice with { Identity = "new" }));
        Assert.NotNull(Compare(notice with { Severity = OfficialWeatherWarning.Red }));
        Assert.NotNull(Compare(notice with { Until = At.AddHours(2) }));
        Assert.NotNull(Operations.Alert(RiskLevel.Moderate, 30, RiskLevel.High, 51, [], []));
        Assert.Null(Operations.Alert(RiskLevel.High, 50, RiskLevel.High, 74, [], []));
        Assert.False(Operations.Notify(RiskLevel.Moderate));
        Assert.True(Operations.Notify(RiskLevel.High));
        Assert.True(Operations.Notify(RiskLevel.Critical));
    }

    [Fact]
    public void FinalCheckIsUnique()
    {
        var period = TimeSpan.FromHours(6);
        Assert.Equal([At.AddHours(6), At.AddHours(12)], Operations.Checks(At, At.AddHours(14), period));
        Assert.Equal([At], Operations.Checks(At, At.AddMinutes(45), period));
        Assert.Empty(Operations.Checks(At, At, period));
    }

    [Fact]
    public void ShiftAcrossMidnightAndTccExample()
    {
        var entry = At.AddHours(9).AddMinutes(35);
        Assert.Equal(At.AddHours(9).AddMinutes(47), Operations.Shift(entry, At, At.AddMinutes(12)));
        Assert.Equal(At.AddHours(9).AddMinutes(17), Operations.Shift(entry.AddMinutes(-30), At, At.AddMinutes(12)));
        Assert.Equal(At.AddMinutes(-1), Operations.Shift(At.AddMinutes(2), At, At.AddMinutes(-3)));
    }
}
