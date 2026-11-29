using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Provenance.Core.Data;

namespace Provenance.Modules.Tribes.Data;

/// <summary>
/// The allied societies' part of the game catalogue. They take a while to read (every society quest's script and
/// text), and only the Tribes page and its run need them, so they're read on their own after the catalogue is ready
/// instead of holding it up for everyone. Until then <see cref="Tribes"/> is empty and <see cref="Read"/> false.
/// </summary>
internal sealed class TribeCatalog
{
    private volatile TribeData tribes = new();
    private volatile bool read;

    /// <summary>
    /// Allied societies: societies, givers, quests and what they ask, ranks, shops and achievements. Empty until they're
    /// read, shortly after the rest of the catalogue (<see cref="Read"/>).
    /// </summary>
    public TribeData Tribes => tribes;

    /// <summary>The allied societies have been read (or failed to be); until then <see cref="Tribes"/> is empty.</summary>
    public bool Read => read;

    /// <summary>Starts reading them, on a thread of their own.</summary>
    public void ReadLater()
        => Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                tribes = TribeData.Build();
                Services.Log.Information("Allied societies read in {Ms} ms", sw.ElapsedMilliseconds);
            }
            catch (Exception e)
            {
                Services.Log.Error(e, "Couldn't read the allied societies");
            }
            finally
            {
                read = true;
            }
        });
}

/// <summary>The allied societies as the Tribes module asks a catalogue for them.</summary>
internal static class TribeCatalogAccess
{
    /// <summary>The allied societies read with this catalogue; empty until they're read (<see cref="TribesRead"/>).</summary>
    public static TribeData Tribes(this GameCatalog catalog) => catalog.Part<TribeCatalog>().Tribes;

    /// <summary>The allied societies have been read (or failed to be).</summary>
    public static bool TribesRead(this GameCatalog catalog) => catalog.Part<TribeCatalog>().Read;
}
