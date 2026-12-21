using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

public class VoyageStoreTests
{
    // 1,766,296,800 opens a sailing (an even UTC hour); the voyage ends within its two hours.
    private const long Sailing = 1_766_296_800;
    private static VoyageRecord Voyage(long at, uint points = 13_171)
        => new(at, 12, [], [], points, null, [], null, null, [], null, null, null, null);

    private readonly List<VoyageRecord> file = [];
    private int failLoads, failSaves, loads, saves;
    private bool failDelete;
    private readonly VoyageStore store;

    public VoyageStoreTests()
        => store = new VoyageStore(
            () => { loads++; return failLoads-- > 0 ? null : file.ToArray(); },
            r => { saves++; if (failSaves-- > 0) return false; file.Add(r); return true; },
            () => { if (failDelete) return false; file.Clear(); return true; });

    [Fact]
    public void A_voyage_waits_until_the_book_could_be_read_and_is_then_written_once()
    {
        failLoads = 2;
        store.Tick(0);
        store.Add(Voyage(Sailing + 3_000), 0.5);
        store.Tick(0.5);
        Assert.Empty(file);
        Assert.Equal(0, saves);
        store.Tick(VoyageStore.Spacing);
        Assert.Empty(file);
        store.Tick(2 * VoyageStore.Spacing);
        Assert.Single(file);
        Assert.Single(store.Records);
        Assert.Empty(store.Pending);
        store.Tick(5 * VoyageStore.Spacing);
        Assert.Single(file);
        Assert.Equal(VoyageTrouble.None, store.Trouble);
    }

    [Fact]
    public void A_voyage_the_book_already_holds_once_it_is_read_is_not_written_again()
    {
        file.Add(Voyage(Sailing + 3_000));
        failLoads = 1;
        store.Tick(0);
        store.Add(Voyage(Sailing + 3_100), 0.5);
        store.Tick(VoyageStore.Spacing);
        Assert.Single(file);
        Assert.Single(store.Records);
        Assert.Empty(store.Pending);
        Assert.Equal(0, saves);
    }

    [Fact]
    public void The_book_is_read_at_most_once_per_spacing_and_given_up_after_the_last_try()
    {
        failLoads = 99;
        for (var t = 0.0; t < 60; t += 0.1) store.Tick(t);
        Assert.Equal(VoyageStore.Tries, loads);
        Assert.False(store.Loaded);
        Assert.Equal(VoyageTrouble.Unreadable, store.Trouble);
    }

    [Fact]
    public void A_voyage_that_failed_to_save_is_kept_and_saved_on_a_later_try()
    {
        store.Tick(0);
        failSaves = 1;
        store.Add(Voyage(Sailing + 3_000), 1);
        store.Tick(1);
        Assert.Empty(file);
        Assert.Single(store.Pending);
        store.Tick(1 + VoyageStore.Spacing);
        Assert.Single(file);
        Assert.Single(store.Records);
        Assert.Empty(store.Pending);
    }

    [Fact]
    public void A_voyage_that_never_saves_stays_in_memory_and_raises_a_warning_until_a_new_voyage_brings_new_tries()
    {
        store.Tick(0);
        failSaves = 99;
        store.Add(Voyage(Sailing + 3_000), 1);
        for (var t = 1.0; t < 60; t += 0.1) store.Tick(t);
        Assert.Equal(VoyageStore.Tries, saves);
        Assert.Single(store.Pending);
        Assert.Empty(store.Records);
        Assert.Equal(VoyageTrouble.Unsaved, store.Trouble);

        failSaves = 0;
        store.Add(Voyage(Sailing + 7_200 + 3_000), 61);
        store.Tick(61);
        Assert.Equal(2, file.Count);
        Assert.Equal(VoyageTrouble.None, store.Trouble);
    }

    [Fact]
    public void A_second_voyage_of_the_same_sailing_is_not_added()
    {
        store.Tick(0);
        store.Add(Voyage(Sailing + 3_000), 1);
        store.Tick(1);
        store.Add(Voyage(Sailing + 3_100), 2);
        store.Tick(2 + VoyageStore.Spacing);
        Assert.Single(file);
    }

    [Fact]
    public void After_a_clear_the_cleared_voyage_is_not_added_again_but_the_next_sailing_is()
    {
        store.Tick(0);
        store.Add(Voyage(Sailing - 7_200 + 3_000), 1);
        store.Add(Voyage(Sailing + 3_000), 1);
        store.Tick(1);
        Assert.True(store.Clear());
        Assert.Empty(store.Records);
        Assert.Empty(file);

        store.Add(Voyage(Sailing + 3_100), 2);
        store.Tick(2);
        Assert.Empty(file);
        store.Add(Voyage(Sailing + 7_200 + 3_000), 3);
        store.Tick(3);
        Assert.Single(file);
    }

    [Fact]
    public void A_failed_clear_keeps_the_records()
    {
        store.Tick(0);
        store.Add(Voyage(Sailing + 3_000), 1);
        store.Tick(1);
        failDelete = true;
        Assert.False(store.Clear());
        Assert.Single(store.Records);
    }

    [Fact]
    public void A_clear_while_the_book_could_not_be_read_leaves_an_empty_book_to_write_to()
    {
        failLoads = 99;
        for (var t = 0.0; t < 60; t += 1) store.Tick(t);
        Assert.True(store.Clear());
        Assert.True(store.Loaded);
        Assert.Equal(VoyageTrouble.None, store.Trouble);
        store.Add(Voyage(Sailing + 3_000), 61);
        store.Tick(61);
        Assert.Single(file);
        Assert.Equal(new uint?[] { 13_171 }, store.Records.Select(r => r.Points));
    }
}
