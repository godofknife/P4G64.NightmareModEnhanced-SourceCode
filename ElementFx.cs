// Break and Wall for Water, Earth, Light and Dark. The game only has counters for the four main elements.
// 759-762 Break, 763-766 Break on all enemies, 767-770 Wall, 771-774 Wall on all allies.
namespace p4g64.nightmare;

static class ElementFx
{
    public const int Water = 0, Earth = 1, Light = 2, Dark = 3;
    static readonly Dictionary<nint, int[]> _fx = new();   // [0..3] break turns, [4..7] cover turns
    static nint _battle;
    static readonly Dictionary<int, (int El, bool Wall)> _skills = new();

    public static void Init(IEnumerable<int> lightBreak, IEnumerable<int> darkBreak)
    {
        for (int k = 0; k < 4; k++)
        {
            _skills[759 + k] = (k, false); _skills[763 + k] = (k, false);
            _skills[767 + k] = (k, true); _skills[771 + k] = (k, true);
        }
        foreach (int s in lightBreak) _skills[s] = (Light, false);
        foreach (int s in darkBreak) _skills[s] = (Dark, false);
    }

    static void Check()
    {
        nint g = BossRules.CurrentG();
        if (g != _battle) { _fx.Clear(); _battle = g; }
    }

    // Battle retry restarts in place with the same G: drop every counter.
    public static void Reset() => _fx.Clear();

    public static bool IsFxSkill(int skill) => _skills.ContainsKey(skill);

    public static void Mark(int skill, nint stats, int turns)
    {
        if (stats == 0 || !_skills.TryGetValue(skill, out var e)) return;
        Check();
        if (!_fx.TryGetValue(stats, out var t)) _fx[stats] = t = new int[8];
        t[e.El + (e.Wall ? 4 : 0)] = turns;
        Mod.Debug($"element fx: {(e.Wall ? "cover" : "break")} el {e.El} on 0x{stats:X} for {turns}");
    }

    // Start of a unit's own action: its counters go down by one.
    public static void Tick(nint stats)
    {
        Check();
        if (stats != 0 && _fx.TryGetValue(stats, out var t))
            for (int i = 0; i < t.Length; i++) if (t[i] > 0) t[i]--;
    }

    // Affinity word r of stats for element el (Water / Earth / Light / Dark) with Break / Cover applied.
    public static uint Apply(nint stats, int el, uint r)
    {
        if (stats == 0 || el < 0 || el > 3) return r;
        Check();
        if (!_fx.TryGetValue(stats, out var t)) return r;
        if (t[el] > 0 && (r & 0x17000000) != 0) r = (r & 0xE8FF0000) | 0x64;
        if (t[el + 4] > 0 && ((r & 0x08000000) != 0 || (r & 0xFF000000) == 0)) r = (r & 0xFF0000) | 0x10000032;
        return r;
    }

    // Game element 6 / 7 -> Light / Dark, else -1.
    public static int OfGameElement(int el) => el == 6 ? Light : el == 7 ? Dark : -1;

    // SubAffinity sub index (Slash 0, Pierce 1, Water 2, Earth 3) -> Water / Earth, else -1.
    public static int OfSub(int k) => k == 2 ? Water : k == 3 ? Earth : -1;

    public static void SelfTest()
    {
        static void Ck(bool ok) { if (!ok) throw new Exception("element fx self-test failed"); }
        Init(Array.Empty<int>(), Array.Empty<int>());
        nint s = 0x1234560; _battle = BossRules.CurrentG(); _fx.Clear();
        Mark(761, s, 3);                                           // Light Break
        Ck(Apply(s, Light, 0x01000000) == 0x64);                   // Null -> neutral
        Ck(Apply(s, Dark, 0x01000000) == 0x01000000);              // Dark untouched
        Mark(767, s, 2);                                           // Cyan Wall (Water)
        Ck(Apply(s, Water, 0x0800007D) == 0x10000032);             // Weak -> Resist
        Ck(Apply(s, Water, 0x02000000) == 0x02000000);             // Repel stays
        Tick(s); Tick(s);
        Ck(Apply(s, Water, 0x0800007D) == 0x0800007D);             // Cover over after 2 actions
        Ck(Apply(s, Light, 0x01000000) == 0x64);                   // Break still 1 turn
        _fx.Clear();
    }
}
