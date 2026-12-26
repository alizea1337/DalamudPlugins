namespace Provenance.Modules.Logbook.Logic;

internal enum LogOutputAction { Craft, Gather, Rod, Spear, Buy }

internal static class LogOutputMessages
{
    /// <summary>The installed LogMessage sheet names the item in integer parameter 0. Some rows also
    /// report other characters and require a positive local-player relationship. A count index of -1 means one.</summary>
    public static (LogOutputAction Action, int CountIndex)? Read(uint row, bool? localSource)
        => localSource == false ? null : row switch
        {
            1049 when localSource == true => (LogOutputAction.Gather, -1),
            1050 when localSource == true => (LogOutputAction.Gather, 1),
            1053 => (LogOutputAction.Gather, -1),
            1054 => (LogOutputAction.Gather, 1),
            1156 when localSource == true => (LogOutputAction.Craft, -1),
            1157 when localSource == true => (LogOutputAction.Craft, 1),
            1158 => (LogOutputAction.Craft, -1),
            1159 => (LogOutputAction.Craft, 1),
            3512 when localSource == true => (LogOutputAction.Rod, -1),
            3559 when localSource == true => (LogOutputAction.Rod, 3),
            3576 => (LogOutputAction.Spear, -1),
            3577 => (LogOutputAction.Spear, 3),
            _ => null,
        };
}
