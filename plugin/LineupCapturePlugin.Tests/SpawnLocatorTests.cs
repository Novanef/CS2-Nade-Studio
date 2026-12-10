using LineupCapturePlugin;
using Xunit;

namespace LineupCapturePlugin.Tests;

public class SpawnLocatorTests
{
    private static readonly SpawnInfo[] Spawns =
    {
        new(new Vec3(-1656, -1800, -267), 90f),
        new(new Vec3(-1776, -1800, -264), 45f),
        new(new Vec3(1000, 200, 0), -90f),
    };

    [Fact]
    public void Nearest_ReturnsClosestSpawnYaw()
    {
        var spawn = SpawnLocator.Nearest(Spawns, new Vec3(-1770, -1795, -262));

        Assert.Equal(45f, spawn!.Value.Yaw);
    }

    [Fact]
    public void Nearest_TooFar_ReturnsNull()
    {
        // Données de l'app décalées de la vraie entité (autre carte, spawns modifiés…) :
        // pas d'angle plutôt qu'un angle d'un autre spawn.
        var spawn = SpawnLocator.Nearest(Spawns, new Vec3(0, 0, 0));

        Assert.Null(spawn);
    }

    [Fact]
    public void Nearest_NoSpawn_ReturnsNull()
    {
        Assert.Null(SpawnLocator.Nearest(Array.Empty<SpawnInfo>(), new Vec3(0, 0, 0)));
    }
}
