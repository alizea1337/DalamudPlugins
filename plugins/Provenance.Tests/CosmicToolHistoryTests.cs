using System;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

public class CosmicToolHistoryTests
{
    private static readonly DateTime Now = DateTime.UnixEpoch;

    [Fact]
    public void LoadedResearchCanBeReadOnAttachButAnOldCharactersModuleCannotBeReused()
    {
        var session = new CosmicResearchSession();
        Assert.True(session.CanRead(11, researchLoaded: true, planetReady: false));
        Assert.False(session.CanRead(0, true, false));
        Assert.False(session.CanRead(22, true, false));
        Assert.False(session.CanRead(22, false, false));
        Assert.True(session.CanRead(22, true, false));
        Assert.True(session.CanRead(33, true, true));
    }

    [Fact]
    public void Restores_each_characters_tool_and_all_research_types_including_known_zero()
    {
        var history = new CosmicToolHistory();
        var amounts = new[] { 0, 7, 31, 6, 9, 1, 44 };
        Assert.True(history.Remember(11, 8, new ToolProgress(8, 3, 5, amounts), Now));
        Assert.True(history.Remember(22, 8, null, Now));
        amounts[2] = 900;
        var stored = DalamudConfigJson.Reload(history);
        var record = stored.For(11, 8)!;
        Assert.Equal(3, record.Tool!.Held);
        Assert.Equal(5, record.Tool.Unlocked);
        Assert.Equal(new[] { 0, 7, 31, 6, 9, 1, 44 }, record.Tool.Current);
        Assert.Equal(Now, record.ConfirmedUtc);
        Assert.NotNull(stored.For(22, 8));
        Assert.Null(stored.For(22, 8)!.Tool);
        Assert.Null(stored.For(11, 9));
        Assert.Null(stored.For(0, 8));
    }

    [Fact]
    public void Reads_nested_tool_records_written_by_the_plugin_assembly()
    {
        var history = DalamudConfigJson.Read<CosmicToolHistory>("""
            {"$type":"Provenance.Modules.Cosmic.Logic.CosmicToolHistory, Provenance","Characters":{
              "$type":"System.Collections.Generic.Dictionary`2[[System.UInt64, System.Private.CoreLib],[System.Collections.Generic.Dictionary`2[[System.UInt32, System.Private.CoreLib],[Provenance.Modules.Cosmic.Logic.ConfirmedTool, Provenance]], System.Private.CoreLib]], System.Private.CoreLib",
              "41":{"$type":"System.Collections.Generic.Dictionary`2[[System.UInt32, System.Private.CoreLib],[Provenance.Modules.Cosmic.Logic.ConfirmedTool, Provenance]], System.Private.CoreLib",
                "8":{"$type":"Provenance.Modules.Cosmic.Logic.ConfirmedTool, Provenance","ConfirmedUtc":"1970-01-01T00:00:00Z",
                  "Tool":{"$type":"Provenance.Modules.Cosmic.Logic.ToolProgress, Provenance","ClassJob":8,"Held":3,"Unlocked":5,"Current":[0,7,31,6,9,1,44]}}}}}
            """);
        var record = Assert.IsType<ConfirmedTool>(history.For(41, 8));
        Assert.Equal(Now, record.ConfirmedUtc);
        Assert.Equal((8u, 3, 5), (record.Tool!.ClassJob, record.Tool.Held, record.Tool.Unlocked));
        Assert.Equal(new[] { 0, 7, 31, 6, 9, 1, 44 }, record.Tool.Current);
    }

    [Fact]
    public void New_confirmations_refresh_the_time_and_only_value_changes_request_an_immediate_save()
    {
        var history = new CosmicToolHistory();
        ToolProgress Tool(int value) => new(18, 4, 8, [value, 0, 0, 0, 0, 0, 0]);
        Assert.False(history.Remember(0, 18, Tool(7), Now));
        Assert.True(history.Remember(42, 18, Tool(7), Now));
        Assert.False(history.Remember(42, 18, Tool(7), Now.AddSeconds(5)));
        Assert.Equal(Now.AddSeconds(5), history.For(42, 18)!.ConfirmedUtc);
        Assert.True(history.Remember(42, 18, Tool(25), Now.AddMinutes(1)));
        Assert.Equal(25, history.For(42, 18)!.Tool!.Have(0));
    }
}
