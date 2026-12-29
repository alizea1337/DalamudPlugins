using Provenance.Core.Logic.Nav.Links;
using Xunit;

namespace Provenance.Tests;

public class ZoneUnlockTests
{
    private static ZoneCrystal Aetheryte(string name, bool attuned = false) => new(name, IsAetheryte: true, attuned);
    private static ZoneCrystal Shard(string name, bool mainAttuned = true, bool attuned = false, bool gate = false)
        => new(name, IsAetheryte: false, attuned, gate, "Ul'dah - Steps of Nald", mainAttuned);

    [Fact]
    public void AZoneWithAnAetheryteGivesItsName()
        => Assert.Equal("Mor Dhona can't be reached yet (attune to the aetheryte Revenant's Toll there first)",
            ZoneUnlock.Advice("Mor Dhona", "Mor Dhona", [Aetheryte("Revenant's Toll")], listRead: true));

    [Fact]
    public void AZoneWithSeveralGivesThemAllAndLeavesOutTheGateOnlyArrivedThrough()
        => Assert.Equal("Lakeland can't be reached yet (attune to the aetheryte Fort Jobb or The Ostall Imperative there first)",
            ZoneUnlock.Advice("Lakeland", "Norvrandt", [Aetheryte("Fort Jobb"), Aetheryte("The Ostall Imperative"), Shard("Tessellation", gate: true)], listRead: true));

    [Fact]
    public void AZoneWithOnlyAShardGivesTheShardAndItsCity()
        => Assert.Equal("Ul'dah - Steps of Thal can't be reached yet (attune to an aethernet shard there first, such as Gladiators' Guild in Ul'dah)",
            ZoneUnlock.Advice("Ul'dah - Steps of Thal", "Ul'dah", [Shard("Gladiators' Guild"), Shard("Miners' Guild")], listRead: true));

    [Fact]
    public void WithoutTheCitysOwnAetheryteAShardIsNoHelpYet()
        => Assert.Equal("Ul'dah - Steps of Thal can't be reached yet (attune to the aetheryte Ul'dah - Steps of Nald first)",
            ZoneUnlock.Advice("Ul'dah - Steps of Thal", "Ul'dah", [Shard("Gladiators' Guild", mainAttuned: false, attuned: true)], listRead: true));

    [Fact]
    public void ATripThatMayNotTakeTheAethernetGetsNoAdviceAboutAShard()
        => Assert.Null(ZoneUnlock.Advice("Ul'dah - Steps of Thal", "Ul'dah", [Shard("Gladiators' Guild")], listRead: true, useAethernet: false));

    [Fact]
    public void NothingIsAdvisedWithoutKnowingWhatIsMissing()
    {
        // The teleport list isn't read yet: everything would look locked.
        Assert.Null(ZoneUnlock.Advice("Mor Dhona", "Mor Dhona", [Aetheryte("Revenant's Toll")], listRead: false));
        // Attuned and still out of reach: something else is in the way.
        Assert.Null(ZoneUnlock.Advice("Mor Dhona", "Mor Dhona", [Aetheryte("Revenant's Toll", attuned: true)], listRead: true));
        Assert.Null(ZoneUnlock.Advice("Ul'dah - Steps of Thal", "Ul'dah", [Shard("Gladiators' Guild", attuned: true), Shard("Miners' Guild")], listRead: true));
        // A gate has no crystal to attune to, and a housing district's stones have no name and no city.
        Assert.Null(ZoneUnlock.Advice("The Dravanian Hinterlands", "Dravania", [Shard("Prologue Gate", gate: true)], listRead: true));
        Assert.Null(ZoneUnlock.Advice("Mist", "La Noscea", [new ZoneCrystal("", IsAetheryte: false, Attuned: false)], listRead: true));
        Assert.Null(ZoneUnlock.Advice("The Diadem", "", [], listRead: true));
    }
}
