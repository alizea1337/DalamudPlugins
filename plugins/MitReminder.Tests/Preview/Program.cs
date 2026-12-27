using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using MitReminder.Preview;
using MitReminder.UI;

var folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../obj/screens"));
Directory.CreateDirectory(folder);
var temp = Path.Combine(folder, Guid.NewGuid().ToString("N"));
var profiles = new Profiles(temp);
var plan = EncounterData.For("M9S").Template() with
{
    Profile = "R2 · Practice",
    Jobs = new() { ["MT"] = "DRK", ["OT"] = "GNB", ["H1"] = "SCH", ["H2"] = "WHM",
        ["M1"] = "SAM", ["M2"] = "DRG", ["R1"] = "RDM", ["R2"] = "MCH" },
    Uses = [new("p1-b384-1", "MT", "Reprisal", -3000), new("p1-b384-1", "M1", "Feint", -3000),
        new("p1-b37f-1", "R2", "Tactician", -2000), new("p1-b374-1", "H2", "Temperance", -3000)]
};
var id = profiles.Add(plan);
profiles.Remember("M9S", id, "R2", false);
var sample = Exchange.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "m12s.json")));
profiles.Add(sample with { Profile = "Static A" });
try
{
    Show("M9S", 1402, 550, 1);
    Show("M12S", 1350, 705, 1);
    Show("M9S", 985, 554, 1);
    Show("M9S", 1280, 720, 1.25f);
    Show("M9S", 1440, 900, 1.25f);
}
finally
{
    File.Delete(Path.Combine(temp, "plans-v1.json"));
    File.Delete(Path.Combine(temp, "plans-v1.json.bak"));
    Directory.Delete(temp);
}
Console.WriteLine("Previews in " + folder);

void Show(string name, int width, int height, float scale)
{
    using var renderer = new Renderer(width, height, scale);
    var raid = new Raid();
    using var window = new Window(profiles, raid) { Open = true };

    void Frame()
    {
        window.OnFrame(false);
        ImGui.NewFrame();
        if (window.Open)
        {
            ImGui.SetNextWindowPos(Vector2.Zero);
            ImGui.SetNextWindowSize(new Vector2(width, height));
        }
        window.Draw(scale, null, []);
        ImGui.Render();
    }

    void Capture(string file)
    {
        for (int i = 0; i < 4; i++)
            Frame();
        renderer.Save(Path.Combine(folder, file + "-" + width + ".png"));
    }

    void Click(float x, float y)
    {
        var io = ImGui.GetIO();
        io.AddMousePosEvent(x, y);
        Frame();
        io.AddMouseButtonEvent(0, true);
        Frame();
        io.AddMouseButtonEvent(0, false);
        Frame();
        io.AddMousePosEvent(-1, -1);
        Frame();
    }

    var encounter = Encounter.Find(name)!;
    raid.Observe(encounter.Territory, encounter.Duty, name == "M9S" ? "MCH" : "RDM", 100);
    window.Open = false;
    Capture(name + "-entry");
    Click(width / 2f + 64, height / 2f + (name == "M9S" ? 160 : 178) * scale);
    if (raid.Visit.Slot != (name == "M9S" ? "R2" : "M1"))
        throw new InvalidOperationException($"Role confirmation failed for {name} at {width}.");
    window.Open = true;
    if (name == "M9S" && width == 1402)
    {
        Frame();
        Frame();
        Click(820, 207);
    }
    Capture(name);
}
