using LineupCapturePlugin;
using Xunit;

namespace LineupCapturePlugin.Tests;

public class FlightTimerTests
{
    [Fact]
    public void Detonation_ReturnsTimeSinceLaunch()
    {
        var timer = new FlightTimer();
        timer.Launched("smoke", 10.0);

        var flight = timer.Detonated("smoke", 12.84);

        Assert.Equal(2.84, flight!.Value, precision: 3);
    }

    [Fact]
    public void Detonation_WithoutLaunch_ReturnsNull()
    {
        Assert.Null(new FlightTimer().Detonated("flash", 5.0));
    }

    [Fact]
    public void TwoGrenadesOfSameType_MatchedInLaunchOrder()
    {
        var timer = new FlightTimer();
        timer.Launched("he", 1.0);
        timer.Launched("he", 2.0);

        Assert.Equal(1.6, timer.Detonated("he", 2.6)!.Value, precision: 3);
        Assert.Equal(1.6, timer.Detonated("he", 3.6)!.Value, precision: 3);
        Assert.Null(timer.Detonated("he", 4.0));
    }

    [Fact]
    public void DifferentTypes_AreTrackedSeparately()
    {
        var timer = new FlightTimer();
        timer.Launched("smoke", 1.0);
        timer.Launched("flash", 2.0);

        Assert.Equal(1.5, timer.Detonated("flash", 3.5)!.Value, precision: 3);
        Assert.Equal(4.0, timer.Detonated("smoke", 5.0)!.Value, precision: 3);
    }

    [Fact]
    public void StaleLaunch_IsDropped()
    {
        // Grenade jamais détonée (effacée par .clearnades, molotov éteinte...) : ne doit
        // pas être appariée à la détonation d'un lancer bien plus tardif.
        var timer = new FlightTimer();
        timer.Launched("molotov", 0.0);
        timer.Launched("molotov", 100.0);

        Assert.Equal(2.0, timer.Detonated("molotov", 102.0)!.Value, precision: 3);
    }

    [Fact]
    public void Clear_ForgetsPendingLaunches()
    {
        var timer = new FlightTimer();
        timer.Launched("decoy", 1.0);

        timer.Clear();

        Assert.Null(timer.Detonated("decoy", 2.0));
    }

    [Theory]
    [InlineData("smokegrenade_projectile", "smoke")]
    [InlineData("flashbang_projectile", "flash")]
    [InlineData("hegrenade_projectile", "he")]
    [InlineData("molotov_projectile", "molotov")]
    [InlineData("decoy_projectile", "decoy")]
    [InlineData("prop_dynamic", null)]
    public void ProjectileType_FromDesignerName(string designerName, string? expected)
    {
        Assert.Equal(expected, FlightTimer.ProjectileType(designerName));
    }

    [Theory]
    [InlineData("smoke", 2.844, "Smoke : vol 2.84 s")]
    [InlineData("flash", 1.6, "Flash : vol 1.60 s")]
    [InlineData("he", 1.6, "HE : vol 1.60 s")]
    [InlineData("molotov", 1.25, "Molotov : vol 1.25 s")]
    [InlineData("decoy", 3.0, "Decoy : vol 3.00 s")]
    public void FlightMessage(string type, double seconds, string expected)
    {
        Assert.Equal(expected, BotStatsMessages.Flight(type, seconds));
    }

    [Fact]
    public void StyledFlightMessage_ColorsLabelAndValue()
    {
        var style = new ChatStyle("<d>", "<l>", "<v>", "<p>", "<n>", "<x>");

        Assert.Equal("<l>Smoke<d> : vol <v>2.84 s<d>", BotStatsMessages.Flight("smoke", 2.84, style));
    }
}
