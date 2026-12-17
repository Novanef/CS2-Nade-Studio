using LineupCapturePlugin;
using Xunit;

namespace LineupCapturePlugin.Tests;

public class GrenadeTrackerTests
{
    private static readonly Vec3 Ground = new(100, 200, 10);
    private static readonly Vec3 MidAir = new(110, 205, 60);

    [Fact]
    public void NoDetonationYet_ReturnsNull()
    {
        var tracker = new GrenadeTracker();

        Assert.Null(tracker.LastDetonation);
    }

    [Fact]
    public void EachDetonation_GetsAnIncreasingSequence()
    {
        var tracker = new GrenadeTracker();

        tracker.RecordDetonation("smoke", new Vec3(1, 2, 3));
        var first = tracker.LastDetonation!;
        tracker.RecordDetonation("flash", new Vec3(4, 5, 6));
        var second = tracker.LastDetonation!;

        Assert.True(second.Sequence > first.Sequence);
        Assert.Equal("flash", second.GrenadeType);
        Assert.Equal(new Vec3(4, 5, 6), second.Position);
    }

    [Fact]
    public void NoThrowYet_LastThrowIsNull()
    {
        var tracker = new GrenadeTracker();

        Assert.Null(tracker.LastThrow);
    }

    [Fact]
    public void ThrowFromTheGround_KeepsCurrentPositionAndAngles()
    {
        var tracker = new GrenadeTracker();

        tracker.RecordThrow(Ground, pitch: -12.5f, yaw: 90f, onGround: true, time: 10.0);

        Assert.Equal(new LastThrow(Ground, -12.5f, 90f), tracker.LastThrow);
    }

    [Fact]
    public void JumpThrow_UsesPositionAtJumpAndAnglesAtRelease()
    {
        var tracker = new GrenadeTracker();

        tracker.RecordJump(Ground, time: 10.0);
        tracker.RecordThrow(MidAir, pitch: -30f, yaw: 45f, onGround: false, time: 10.3);

        Assert.Equal(new LastThrow(Ground, -30f, 45f), tracker.LastThrow);
    }

    [Fact]
    public void ThrowInTheAirLongAfterTheJump_FallsBackToCurrentPosition()
    {
        // Saut trop ancien (chute depuis une caisse, par exemple) : la position du saut
        // n'a plus rien à voir avec ce lancer.
        var tracker = new GrenadeTracker();

        tracker.RecordJump(Ground, time: 10.0);
        tracker.RecordThrow(MidAir, pitch: 0f, yaw: 0f, onGround: false, time: 10.0 + GrenadeTracker.JumpWindowSeconds + 0.1);

        Assert.Equal(MidAir, tracker.LastThrow!.Position);
    }

    [Fact]
    public void ThrowInTheAirWithoutAnyJump_FallsBackToCurrentPosition()
    {
        var tracker = new GrenadeTracker();

        tracker.RecordThrow(MidAir, pitch: 0f, yaw: 0f, onGround: false, time: 5.0);

        Assert.Equal(MidAir, tracker.LastThrow!.Position);
    }

    [Fact]
    public void JumpIsConsumedByTheThrow_NextAirThrowDoesNotReuseIt()
    {
        var tracker = new GrenadeTracker();

        tracker.RecordJump(Ground, time: 10.0);
        tracker.RecordThrow(MidAir, 0f, 0f, onGround: false, time: 10.2);
        tracker.RecordThrow(new Vec3(0, 0, 80), 0f, 0f, onGround: false, time: 10.4);

        Assert.Equal(new Vec3(0, 0, 80), tracker.LastThrow!.Position);
    }

    [Theory]
    [InlineData("hegrenade", DamageKind.He)]
    [InlineData("inferno", DamageKind.Fire)]
    [InlineData("molotov", DamageKind.Fire)]
    [InlineData("incgrenade", DamageKind.Fire)]
    [InlineData("ak47", DamageKind.Weapon)]
    [InlineData("knife", DamageKind.Weapon)]
    [InlineData("", DamageKind.None)]
    public void ClassifiesDamageWeapon(string weapon, DamageKind expected)
    {
        Assert.Equal(expected, GrenadeTracker.ClassifyDamageWeapon(weapon));
    }
}

public class FireDamageAggregatorTests
{
    [Fact]
    public void DamageIsSummedPerVictim_AndReleasedAfterAQuietPeriod()
    {
        var aggregator = new FireDamageAggregator();

        aggregator.Add(victim: 1, damage: 8, time: 10.0);
        aggregator.Add(victim: 1, damage: 7, time: 10.5);
        aggregator.Add(victim: 2, damage: 4, time: 10.5);

        Assert.Empty(aggregator.Flush(now: 11.0)); // encore dans le feu
        var released = aggregator.Flush(now: 10.5 + FireDamageAggregator.QuietSeconds);

        Assert.Equal(new[] { (1, 15), (2, 4) }, released.OrderBy(r => r.Victim).Select(r => (r.Victim, r.Total)));
    }

    [Fact]
    public void FlushedVictimIsNotReleasedTwice()
    {
        var aggregator = new FireDamageAggregator();
        aggregator.Add(victim: 1, damage: 8, time: 10.0);

        aggregator.Flush(now: 20.0);

        Assert.Empty(aggregator.Flush(now: 30.0));
    }

    [Fact]
    public void NewFireAfterRelease_StartsANewTotal()
    {
        var aggregator = new FireDamageAggregator();
        aggregator.Add(victim: 1, damage: 8, time: 10.0);
        aggregator.Flush(now: 20.0);

        aggregator.Add(victim: 1, damage: 3, time: 21.0);

        Assert.Equal(3, aggregator.Flush(now: 30.0).Single().Total);
    }
}

public class BotStatsMessagesTests
{
    [Fact]
    public void FlashMessage_ShowsDurationWithTwoDecimals()
    {
        Assert.Equal("Flash : Bot Albert aveuglé 2.31 s", BotStatsMessages.Flash("Bot Albert", 2.3149f));
    }

    [Fact]
    public void HeMessage()
    {
        Assert.Equal("HE : 57 dégâts sur Bot Albert", BotStatsMessages.He("Bot Albert", 57));
    }

    [Fact]
    public void FireMessage()
    {
        Assert.Equal("Molotov : 34 dégâts sur Bot Albert", BotStatsMessages.Fire("Bot Albert", 34));
    }

    [Fact]
    public void FireMessage_LethalForAFullHealthEnemy()
    {
        Assert.Equal("Molotov : 112 dégâts sur Bot Albert — mortel", BotStatsMessages.Fire("Bot Albert", 112));
    }

    [Fact]
    public void ShotMessage_ShowsWeaponHitGroupAndDamage()
    {
        Assert.Equal("AK-47 : 27 dégâts (torse) sur Bot Albert", BotStatsMessages.Shot("ak47", 2, "Bot Albert", 27));
    }

    [Fact]
    public void ShotMessage_LethalFromOneHundredDamage()
    {
        // Un ennemi a 100 PV : 100 dégâts ou plus le tuent.
        Assert.Equal("AK-47 : 109 dégâts (tête) sur Bot Albert — mortel", BotStatsMessages.Shot("ak47", 1, "Bot Albert", 109));
        Assert.Equal("AWP : 100 dégâts (ventre) sur Bot Albert — mortel", BotStatsMessages.Shot("awp", 3, "Bot Albert", 100));
    }

    [Fact]
    public void ShotMessage_UnknownHitGroupIsOmitted()
    {
        Assert.Equal("Couteau : 40 dégâts sur Bot Albert", BotStatsMessages.Shot("knife", 0, "Bot Albert", 40));
    }

    // Couleurs du chat : des marqueurs lisibles à la place des codes de couleur CS2 pour
    // vérifier ce qui est coloré, et où le texte revient à la couleur par défaut.
    private static readonly ChatStyle Markers = new(
        Default: "<d>", Label: "<label>", Value: "<val>", Part: "<part>", Name: "<name>", Lethal: "<lethal>");

    [Fact]
    public void StyledShotMessage_ColorsEachPart()
    {
        Assert.Equal(
            "<label>AK-47<d> : <val>109<d> dégâts (<part>tête<d>) sur <name>Bot Albert<d><lethal> — mortel<d>",
            BotStatsMessages.Shot("ak47", 1, "Bot Albert", 109, Markers));
    }

    [Fact]
    public void StyledFlashMessage()
    {
        Assert.Equal(
            "<label>Flash<d> : <name>Bot Albert<d> aveuglé <val>2.31 s<d>",
            BotStatsMessages.Flash("Bot Albert", 2.3149f, Markers));
    }

    [Fact]
    public void StyledGrenadeMessages_WithoutLethalSuffixBelowOneHundred()
    {
        Assert.Equal("<label>HE<d> : <val>57<d> dégâts sur <name>Bot Albert<d>", BotStatsMessages.He("Bot Albert", 57, Markers));
        Assert.Equal("<label>Molotov<d> : <val>34<d> dégâts sur <name>Bot Albert<d>", BotStatsMessages.Fire("Bot Albert", 34, Markers));
    }

    [Theory]
    [InlineData("ak47", "AK-47")]
    [InlineData("m4a1", "M4A4")]
    [InlineData("m4a1_silencer", "M4A1-S")]
    [InlineData("usp_silencer", "USP-S")]
    [InlineData("deagle", "Desert Eagle")]
    [InlineData("weapon_awp", "AWP")]
    [InlineData("knife_t", "Couteau")]
    [InlineData("mystery_gun", "mystery_gun")]
    public void WeaponDisplayNames(string raw, string expected)
    {
        Assert.Equal(expected, BotStatsMessages.WeaponName(raw));
    }

    [Theory]
    // player_hurt donne le nom fusionné par le moteur (hkp2000 pour l'USP-S, m4a1 pour la
    // M4A1-S...) : le vrai nom vient de la VData de l'arme en main du tireur.
    [InlineData("hkp2000", "weapon_hkp2000", "weapon_usp_silencer", "weapon_usp_silencer")]
    [InlineData("m4a1", "weapon_m4a1", "weapon_m4a1_silencer", "weapon_m4a1_silencer")]
    [InlineData("deagle", "weapon_deagle", "weapon_revolver", "weapon_revolver")]
    [InlineData("m4a1", "weapon_m4a1", "weapon_m4a1", "m4a1")]
    // Arme en main différente (changée entre le tir et l'événement, dégâts d'une grenade...) :
    // nom de l'événement gardé.
    [InlineData("hkp2000", "weapon_ak47", "weapon_ak47", "hkp2000")]
    [InlineData("ak47", null, null, "ak47")]
    public void ShotWeapon_UsesActiveWeaponSpawnName(string eventWeapon, string? activeDesignerName, string? activeSpawnName, string expected)
    {
        Assert.Equal(expected, BotStatsMessages.ShotWeapon(eventWeapon, activeDesignerName, activeSpawnName));
    }

    [Fact]
    public void ShotMessage_WithResolvedSpawnName_ShowsRealWeapon()
    {
        var weapon = BotStatsMessages.ShotWeapon("hkp2000", "weapon_hkp2000", "weapon_usp_silencer");

        Assert.Equal("USP-S : 35 dégâts (torse) sur Bot Albert", BotStatsMessages.Shot(weapon, 2, "Bot Albert", 35));
    }

    [Theory]
    [InlineData(1, "tête")]
    [InlineData(2, "torse")]
    [InlineData(3, "ventre")]
    [InlineData(4, "bras gauche")]
    [InlineData(5, "bras droit")]
    [InlineData(6, "jambe gauche")]
    [InlineData(7, "jambe droite")]
    [InlineData(8, "cou")]
    [InlineData(0, null)]
    [InlineData(10, null)]
    public void HitGroupLabels(int hitGroup, string? expected)
    {
        Assert.Equal(expected, BotStatsMessages.HitGroupLabel(hitGroup));
    }
}
