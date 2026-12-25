// Max HP / SP per level from MaxHpSp.json. 0 keeps the game's value.
// Game table: 100 levels x 11 slots x (u16 HP, u16 SP).
// Slots: 1 MC, 2 Yosuke, 3 Chie, 4 Yukiko, 5 Kanji, 6 Rise, 7 Teddie, 8 Naoto
using System.Text.Json;

namespace p4g64.nightmare;

static class MaxHpSp
{
    static readonly string[] Slots = { "", "Protagonist", "Yosuke", "Chie", "Yukiko", "Kanji", "Rise", "Teddie", "Naoto" };

    public static void Start()
    {
        var file = Path.Combine(Mod.ModDir, "MaxHpSp.json");
        if (!File.Exists(file)) file = Path.Combine(Mod.ModDir, "Config.json");
        if (!File.Exists(file)) { Mod.Warn("MaxHpSp.json missing in the mod folder, max HP/SP table left as is."); return; }
        Mod.Info("max HP/SP from " + Path.GetFileName(file));
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var hp = Read(doc.RootElement, "MaxHp");
        var sp = Read(doc.RootElement, "MaxSp");

        Mod.Scan("48 8D 05 ?? ?? ?? ?? 48 01 F9 0F B7 4C ?? ?? 0F B7 F9 8B 0D ?? ?? ?? ??", "HP/SP table", a =>
        {
            nint table = Mod.RipTarget(a + 3) - 44;
            int n = 0;
            // Row = level (game reads level*11+slot). Row 0 is not HP data (other values live there): never written.
            for (int lv = 1; lv < 100; lv++)
                for (int slot = 1; slot < Slots.Length; slot++)
                {
                    nint e = table + (lv * 11 + slot) * 4;
                    if (hp.TryGetValue(Slots[slot], out var h) && lv < h.Length && h[lv] > 0) { Mod.WriteBytes(e, BitConverter.GetBytes(h[lv])); n++; }
                    if (sp.TryGetValue(Slots[slot], out var s) && lv < s.Length && s[lv] > 0) { Mod.WriteBytes(e + 2, BitConverter.GetBytes(s[lv])); n++; }
                }
            Mod.Info($"max HP/SP table: {n} values written");
        });
    }

    static Dictionary<string, ushort[]> Read(JsonElement root, string name)
    {
        var d = new Dictionary<string, ushort[]>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty(name, out var obj) || obj.ValueKind != JsonValueKind.Object) return d;
        foreach (var p in obj.EnumerateObject())
            d[p.Name] = p.Value.EnumerateArray().Select(x => (ushort)Math.Clamp(x.GetInt32(), 0, 65535)).ToArray();
        return d;
    }
}
