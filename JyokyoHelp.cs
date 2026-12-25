// Skill effect text in battle. Reads skill/datJyokyoHelp.txt ("skill id | message id") from every enabled mod.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;
using Reloaded.Mod.Interfaces;
using Reloaded.Mod.Interfaces.Internal;

namespace p4g64.nightmare;

static class JyokyoHelp
{
    [Function(CallingConventions.Microsoft)] public delegate int GetMsgNo(nint a1, int skillId);
    static IHook<GetMsgNo>? _hook;
    static readonly Dictionary<int, int> Redirect = new();

    public static void Start(IModLoader loader)
    {
        Load(Path.Combine(Mod.ModDir, "skill", "datJyokyoHelp.txt"));
        foreach (var m in loader.GetActiveMods())
            if (!string.Equals(m.Generic.ModId, "p4g64.NightmareMod", StringComparison.OrdinalIgnoreCase))
                Load(Path.Combine(loader.GetDirectoryForModId(m.Generic.ModId), "skill", "datJyokyoHelp.txt"));
        loader.ModLoading += (IModV1 _, IModConfigV1 cfg) =>
            Load(Path.Combine(loader.GetDirectoryForModId(cfg.ModId), "skill", "datJyokyoHelp.txt"));

        Mod.Scan("48 89 74 24 ?? 57 41 54 41 55 41 56 41 57 48 83 EC 20 4C 8B F9 48 63 FA", "GetJyokyoHelpMessageNo",
            a => _hook = Mod.Hooks.CreateHook<GetMsgNo>(Hook, a).Activate());
    }

    static void Load(string file)
    {
        if (!File.Exists(file)) return;
        int n = 0;
        foreach (var raw in File.ReadAllLines(file))
        {
            var parts = raw.Split('|');
            if (parts.Length != 2 || !int.TryParse(parts[0].Trim(), out var k) || !int.TryParse(parts[1].Trim(), out var v)) continue;
            Redirect[k] = v; n++;
        }
        Mod.Info($"{n} skill text redirects from {file}");
    }

    static int Hook(nint a1, int skillId)
    {
        int r = _hook!.OriginalFunction(a1, skillId);
        return skillId > 0 && Redirect.TryGetValue(skillId, out var v) ? v : r;
    }
}
