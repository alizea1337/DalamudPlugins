using Dalamud.Plugin.Services;
using Gambit.Logic;
using Lumina.Excel.Sheets;

namespace Gambit.Game;

internal sealed class Catalog
{
    private readonly Dictionary<Card, Entry[]> faces;
    private readonly TripleTriadCard[] cards;
    private readonly IUnlockState unlocks;
    private readonly IClientState client;
    private long next;
    public Entry[] Rows { get; private set; }
    public Card[] Pool { get; }
    public RuleNames Labels { get; }
    public bool Loaded { get; private set; }
    public int Owned { get; private set; }
    public int Revision { get; private set; }

    public Catalog(IDataManager data, IUnlockState unlocks, IClientState client)
    {
        this.unlocks = unlocks;
        this.client = client;
        var rules = data.GetExcelSheet<TripleTriadRule>().Where(r => r.RowId is > 0 and <= 15);
        var labels = new Dictionary<string, Rules>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rules) labels.TryAdd(r.Name.ExtractText().Trim(), (Rules)(1 << (int)r.RowId));
        Labels = new(labels);
        var names = data.GetExcelSheet<TripleTriadCard>(Dalamud.Game.ClientLanguage.English);
        var german = data.GetExcelSheet<TripleTriadCard>(Dalamud.Game.ClientLanguage.German);
        var rows = new List<Entry>();
        var source = new List<TripleTriadCard>();
        foreach (var row in data.GetExcelSheet<TripleTriadCardResident>())
        {
            if (row.RowId == 0 || !names.TryGetRow(row.RowId, out var card)) continue;
            var name = card.Name.ExtractText().Trim();
            var stars = (int)row.TripleTriadCardRarity.RowId;
            var type = (int)row.TripleTriadCardType.RowId;
            if (name.Length == 0 || stars is < 1 or > 5 || type is < 0 or > 4 ||
                row.Top is < 1 or > 10 || row.Bottom is < 1 or > 10 ||
                row.Left is < 1 or > 10 || row.Right is < 1 or > 10) continue;
            var translated = german.TryGetRow(row.RowId, out var de) ? de.Name.ExtractText().Trim() : "";
            rows.Add(new((int)row.RowId, name, stars, new(row.Top, row.Right, row.Bottom, row.Left, type), false,
                translated.Length == 0 ? name : translated));
            source.Add(card);
        }
        cards = source.ToArray();
        Rows = rows.ToArray();
        Pool = Rows.Select(e => e.Face).ToArray();
        faces = Rows.GroupBy(e => e.Face).ToDictionary(g => g.Key, g => g.ToArray());
    }

    public bool Known(Card face) => faces.ContainsKey(face);
    public Entry? Unique(Card face) => faces.GetValueOrDefault(face) is [var entry] ? entry : null;

    public void Refresh(long now)
    {
        if (!client.IsLoggedIn)
        {
            if (Loaded) { Loaded = false; Revision++; }
            next = 0;
            return;
        }
        if (now < next) return;
        next = now + 2500;
        int owned = 0;
        bool changed = !Loaded;
        for (int i = 0; i < cards.Length; i++)
        {
            bool registered = unlocks.IsTripleTriadCardUnlocked(cards[i]);
            if (registered) owned++;
            if (Rows[i].Owned == registered) continue;
            Rows[i] = Rows[i] with { Owned = registered };
            changed = true;
        }
        if (changed) Revision++;
        Loaded = true;
        Owned = owned;
    }
}
