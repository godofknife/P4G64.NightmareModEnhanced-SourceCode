// Level cap per deadline, and EXP share for benched members and Personas.
// SetupResultsExp(results, info) fills the results screen: +0x8 Persona EXP, +0x38 level up data, +0x69A party members.
// Both features change the same numbers, that's why they're in one file.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class LevelExp
{
    [Function(CallingConventions.Microsoft)] public delegate void SetupResults(nint results, nint info);
    [Function(CallingConventions.Microsoft)] public delegate void GiveParty(nint results);
    [Function(CallingConventions.Microsoft)] public delegate nint ResultsUpdate(nint process);
    [Function(CallingConventions.Microsoft)] public delegate void AddStat(nint stats, int amount);
    [Function(CallingConventions.Microsoft)] public delegate int CalcExp(int level, nint info);
    [Function(CallingConventions.Microsoft)] public delegate int AdjustPartyExp(nint info, int gain, int member);
    [Function(CallingConventions.Microsoft)] public delegate int AdjustExp(int gain, int one);
    [Function(CallingConventions.Microsoft)] public delegate uint RequiredExp(nint persona, ushort level);
    [Function(CallingConventions.Microsoft)] public delegate void GenerateLevelUp(nint persona, nint changes, int gain);
    [Function(CallingConventions.Microsoft)] public delegate void ApplyLevelUp(nint persona, nint changes);
    [Function(CallingConventions.Microsoft)] public delegate nint GetMemberPersona(short member);
    [Function(CallingConventions.Microsoft)] public delegate byte IsMemberAvailable(short member);

    const int ChangesSize = 0x88, PersonaSize = 0x30, StockSlots = 12;
    const int PiStockSlot = 0xA30, PiStock = 0xA34, PiInParty = 4;

    static IHook<SetupResults>? _setup;
    static IHook<GiveParty>? _give;
    static IHook<ResultsUpdate>? _update, _screen;
    static AddStat? _addHp, _addSp;
    static nint* _stats;                         // member n at *_stats + (n - 1) * 0x84
    static readonly int[] _before = new int[9];  // level per member at setup, 0 = not watched
    static CalcExp? _calc; static AdjustPartyExp? _adjParty; static AdjustExp? _adj; static RequiredExp? _req;
    static GenerateLevelUp? _gen; static ApplyLevelUp? _apply; static GetMemberPersona? _persona; static IsMemberAvailable? _avail;
    static nint* _partyInfo; static ushort** _days;
    static nint _cap2, _cap3, _cap4, _cap5;
    static int _writtenCap = -1;
    static bool _share;
    static readonly Dictionary<short, int> Pending = new();

    // Deadline days (first day after each dungeon) and caps.
    static readonly ushort[] Deadlines = { 47, 84, 118, 168, 218, 250, 317, 353 };
    static readonly int[] VanillaCaps = { 15, 25, 35, 45, 55, 65, 75, 77, 90 };
    static readonly int[] NightmareCaps = { 17, 27, 37, 47, 57, 67, 77, 87, 99 };

    public static void Start(bool share)
    {
        _share = share;
        var h = Mod.Hooks;
        Mod.Scan("48 89 54 24 ?? 48 89 4C 24 ?? 53 55 56 57 41 54 41 56", "SetupResultsExp", a => _setup = h.CreateHook<SetupResults>(Setup, a).Activate());
        Mod.Scan("48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 41 56 41 57 48 83 EC 20 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 4C 8D B3 ?? ?? ?? ??", "GivePartyExp",
            a => _give = h.CreateHook<GiveParty>(Give, a).Activate());
        Mod.Scan("48 89 5C 24 18 48 89 6C 24 20 56 48 83 EC 40 48 8B E9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 5D 48 BE 01 00 00 00 33 C9", "ResultsUpdate",
            a => _update = h.CreateHook<ResultsUpdate>(Update, a).Activate());
        Mod.Scan("48 89 5C 24 10 48 89 6C 24 18 48 89 74 24 20 57 41 56 41 57 48 81 EC A0 00 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 90 00 00 00 48 8B E9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 5D 48 48 8D 0D ?? ?? ?? ?? 45 33 F6",
            "LevelUpScreen", a => _screen = h.CreateHook<ResultsUpdate>(Screen, a).Activate());
        if (Mod.Cfg.LevelUpHeal)
        {
            const string add = "48 89 5C 24 08 57 48 83 EC 20 48 8B F9 8B DA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 0F B7 57 ";
            Mod.Scan(add + "08 48 8B CF 03 D3", "AddHP (level up)", a => _addHp = h.CreateWrapper<AddStat>(a, out _));
            Mod.Scan(add + "0A 48 8B CF 03 D3", "AddSP (level up)", a => _addSp = h.CreateWrapper<AddStat>(a, out _));
            Mod.Scan("4C 8B 0D ?? ?? ?? ?? 44 0F B7 C7 0F 1F 40 00", "PartyTable (level up)", a => _stats = (nint*)Mod.RipTarget(a + 3));
        }
        Mod.Scan("48 89 5C 24 ?? 48 89 74 24 ?? 57 48 83 EC 30 8B F1 48 8B FA", "CalcExp", a => _calc = h.CreateWrapper<CalcExp>(a, out _));
        // Both adjust functions share their prologue with other functions: take them from their calls in SetupResultsExp.
        Mod.Scan("44 0F B7 C7 8B D0 E8 ?? ?? ?? ?? 44 8B F8", "AdjustPartyExp", a => _adjParty = h.CreateWrapper<AdjustPartyExp>(Mod.RipTarget(a + 7), out _));
        Mod.Scan("BE 01 00 00 00 41 8B C8 8B D6 E8", "AdjustExp", a => _adj = h.CreateWrapper<AdjustExp>(Mod.RipTarget(a + 11), out _));
        Mod.Scan("48 89 5C 24 ?? 57 48 83 EC 20 48 89 CF 0F B7 DA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 66 8B 05 ?? ?? ?? ??", "RequiredExp", a => _req = h.CreateWrapper<RequiredExp>(a, out _));
        Mod.Scan("48 89 5C 24 ?? 48 89 54 24 ?? 48 89 4C 24 ?? 55 56 57 41 54 41 55 41 56 41 57 48 83 EC 30", "GenerateLevelUp", a => _gen = h.CreateWrapper<GenerateLevelUp>(a, out _));
        Mod.Scan("48 8B D6 48 8B CB E8 ?? ?? ?? ?? 48 81 C6 88 00 00 00", "ApplyLevelUp", a => _apply = h.CreateWrapper<ApplyLevelUp>(Mod.RipTarget(a + 7), out _));
        Mod.Scan("40 53 48 83 EC 20 0F B7 D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 66 83 FB 01 75 ?? 48 8B 15 ?? ?? ?? ?? 48 0F BF 82 ?? ?? ?? ??", "GetMemberPersona",
            a => _persona = h.CreateWrapper<GetMemberPersona>(a, out _));
        Mod.Scan("40 53 48 83 EC 20 0F BF D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 33 D2", "IsMemberAvailable", a => _avail = h.CreateWrapper<IsMemberAvailable>(a, out _));
        // party info = *(0x141165900) (one load: SetupResultsExp 0x1401014B6 mov rdx,[g]; movzx ebx,[rdx+0xA30])
        Mod.Scan("48 8B 15 ?? ?? ?? ?? 66 89 87 ?? ?? ?? ??", "PartyInfo", a => _partyInfo = (nint*)Mod.RipTarget(a + 3));
        Mod.Scan("48 8B 0D ?? ?? ?? ?? 4C 8D 1D ?? ?? ?? ?? 49 89 C2", "Day", a => _days = (ushort**)Mod.RipTarget(a + 3));
        Mod.Scan("83 F8 63 73 ?? 8B 75 ??", "LevelCap persona", a => _cap2 = a + 2);
        Mod.Scan("83 FE 63 73 ?? 8B 5D ?? 8D 56 ?? 48 8B CD E8 ?? ?? ?? ?? 42 8D 0C ?? 3B C1 7F ?? 48 63 44 24 ??", "LevelCap party", a => _cap3 = a + 2);
        Mod.Scan("83 FE 63 73 ?? 8B 5D ?? 8D 56 ?? 48 8B CD E8 ?? ?? ?? ?? 42 8D 0C ?? 3B C1 7F ?? 83 0F 10", "LevelCap navigator", a => _cap4 = a + 2);
        Mod.Scan("BD 63 00 00 00 44 3B 14 ??", "LevelCap protagonist", a => _cap5 = a + 1);
    }

    static bool Ready => _calc != null && _adjParty != null && _adj != null && _req != null && _gen != null && _apply != null
                         && _persona != null && _avail != null && _partyInfo != null;

    static int CurrentCap()
    {
        string mode = Mod.Cfg.LevelCapMode;
        if (mode.Equals("Off", StringComparison.OrdinalIgnoreCase) || _days == null || *_days == null) return 99;
        ushort day = **_days;
        int i = 0;
        while (i < Deadlines.Length && day > Deadlines[i]) i++;
        int[] caps = mode.Equals("Vanilla", StringComparison.OrdinalIgnoreCase) ? VanillaCaps
                   : mode.Equals("Custom", StringComparison.OrdinalIgnoreCase) && Mod.Cfg.CustomLevelCaps.Length == 9 ? Mod.Cfg.CustomLevelCaps
                   : NightmareCaps;
        return Math.Clamp(caps[i], 1, 99);
    }

    static void WriteCap(int cap)
    {
        if (cap == _writtenCap) return;
        byte[] b = { (byte)cap };
        foreach (var a in new[] { _cap2, _cap3, _cap4, _cap5 }) if (a != 0) Mod.WriteBytes(a, b);
        _writtenCap = cap;
        Mod.Debug($"level cap {cap}");
    }

    static int Exp(nint p) => *(int*)(p + 8);
    static int Level(nint p) => *(byte*)(p + 4);

    // Largest gain that does not take the Persona past the cap (0 at or above it).
    static int Room(nint p, int cap)
    {
        if (Level(p) >= cap) return 0;
        long room = (long)_req!(p, (ushort)cap) - Exp(p);
        return (int)Math.Clamp(room, 0, int.MaxValue);
    }

    static bool LevelsUp(nint p, int gain) => Level(p) < 99 && (long)Exp(p) + gain >= _req!(p, (ushort)(Level(p) + 1));

    static void Regenerate(nint p, nint changes, int gain, bool always)
    {
        new Span<byte>((void*)changes, ChangesSize).Clear();
        if (always || LevelsUp(p, gain)) _gen!(p, changes, gain);
    }

    // Joined and available (the game's own check), false when not set up yet.
    internal static bool Available(short m) => _avail != null && _avail(m) != 0;

    static nint StockPersona(int slot)
    {
        nint pi = *_partyInfo;
        nint p = pi + PiStock + slot * PersonaSize;
        return (*(byte*)p & 1) != 0 ? p : 0;
    }

    static int PersonaGain(int level, nint info)
    {
        long g = _adj!(_calc!(level, info), 1);
        g = g * *(int*)(info + 0x5C) / 100;
        return (int)Math.Clamp(g, g > 0 ? 1 : 0, 99999);
    }

    static void Setup(nint results, nint info)
    {
        int cap = 99;
        try { cap = CurrentCap(); if (!Mod.Cfg.LevelCapMode.Equals("Off", StringComparison.OrdinalIgnoreCase)) WriteCap(cap); }
        catch (Exception e) { Mod.Error("level cap: " + e.Message); }

        _setup!.OriginalFunction(results, info);
        Pending.Clear();
        for (short m = 1; m <= 8; m++) _before[m] = MemberLevel(m);
        if (!Ready || *_partyInfo == 0) return;
        try
        {
            short equippedSlot = *(short*)(*_partyInfo + PiStockSlot);
            // 1. Protagonist Personas: clamp game gains to the cap, then add the share for unequipped ones.
            for (int s = 0; s < StockSlots; s++)
            {
                nint p = StockPersona(s);
                if (p == 0 || Level(p) >= cap) continue;
                int* gain = (int*)(results + 8 + s * 4);
                nint changes = results + 0x38 + s * ChangesSize;
                bool equipped = s == equippedSlot;
                int want = *gain;
                if (!equipped && Mod.Cfg.PersonaExpShare > 0)
                    want = Math.Max(want, (int)(PersonaGain(Level(p), info) * Mod.Cfg.PersonaExpShare));
                int g = Math.Min(want, Room(p, cap));
                if (g == *gain) continue;                       // no share to add and not over the cap
                *gain = g;
                Regenerate(p, changes, g, equipped);
                if (LevelsUp(p, g)) *(int*)results |= 8;
                Mod.Debug($"Persona slot {s} id {*(short*)(p + 2)} Lv{Level(p)} gain {g}");
            }
            // 2. Party members on the results screen: clamp to the cap.
            for (int k = 0; k < 4; k++)
            {
                short m = *(short*)(results + 0x69A + k * 2);
                int* gain = (int*)(results + 0x6A4 + k * 4);
                if (m <= 1 || *gain <= 0) continue;
                nint p = _persona!(m);
                int g = Math.Min(*gain, Room(p, cap));
                if (g == *gain) continue;
                *gain = g;
                Regenerate(p, results + 0x6B4 + k * ChangesSize, g, false);
                Mod.Debug($"member {m} clamped to {g}");
            }
            // 3. Party members not in the battle: work out their gain now, give it after the game gives EXP.
            if (_share && Mod.Cfg.PartyExpShare > 0)
                for (short m = 2; m <= 8; m++)
                {
                    if (OnScreen(results, m) || (!Mod.Cfg.DownedMembersGetExp && InParty(m)) || _avail!(m) == 0) continue;
                    nint p = _persona!(m);
                    if (Level(p) >= cap) continue;
                    int g = (int)(_adjParty!(info, _calc!(Level(p), info), m) * Mod.Cfg.PartyExpShare);
                    g = Math.Min(g, Room(p, cap));
                    if (g > 0) Pending[m] = g;
                }
        }
        catch (Exception e) { Mod.Error("results EXP: " + e); }
    }

    static bool OnScreen(nint results, short m)
    {
        for (int k = 0; k < 4; k++) if (*(short*)(results + 0x69A + k * 2) == m) return true;
        return false;
    }

    static bool InParty(short m)
    {
        nint pi = *_partyInfo;
        for (int k = 0; k < 3; k++) if (*(short*)(pi + PiInParty + k * 2) == m) return true;
        return false;
    }

    // Level of a joined member, 0 when the heal is off or not ready.
    static int MemberLevel(short m)
    {
        if (_addHp == null || _addSp == null || _stats == null || *_stats == 0 || !Ready) return 0;
        if (m == 1) return *(byte*)(*_stats + 6);
        return _avail!(m) != 0 ? Level(_persona!(m)) : 0;
    }

    // A benched member with a level-up waiting, 0 when none.
    static short NextBenched()
    {
        int cap = CurrentCap();
        foreach (var (m, gain) in Pending)
        {
            nint p = _persona!(m);
            if (LevelsUp(p, Math.Min(gain, Room(p, cap)))) return m;
        }
        return 0;
    }

    static nint Screen(nint process)
    {
        try
        {
            nint d = *(nint*)(process + 0x48);
            int state = *(int*)(d + 4);
            if (Pending.Count > 0 && Ready && (state is 0 or 1)) ShowBenched(*(nint*)(d + 0x70) + 0x74, d, state);
        }
        catch (Exception e) { Mod.Error("benched level up: " + e); }
        return _screen!.OriginalFunction(process);
    }

    static void ShowBenched(nint results, nint d, int state)
    {
        int first = state == 0 ? 0 : *(int*)(d + 0x68);
        for (int k = first; k < 4; k++)
            if (*(short*)(results + 0x69A + k * 2) != 0 && *(byte*)(results + 0x6B4 + k * ChangesSize) != 0) return;   // still one to show
        if (NextBenched() == 0) return;
        // The slots left over only have EXP to add: do it here, as the screen would.
        for (int k = first; k < 4; k++)
        {
            short m = *(short*)(results + 0x69A + k * 2);
            if (m != 0) *(int*)(_persona!(m) + 8) += *(int*)(results + 0x6A4 + k * 4);
        }
        int cap = CurrentCap();
        for (int k = 0; k < 4; k++)
        {
            short m = NextBenched();
            nint changes = results + 0x6B4 + k * ChangesSize;
            *(short*)(results + 0x69A + k * 2) = m;
            *(int*)(results + 0x6A4 + k * 4) = 0;
            new Span<byte>((void*)changes, ChangesSize).Clear();
            if (m == 0) continue;
            nint p = _persona!(m);
            int g = Math.Min(Pending[m], Room(p, cap));
            Pending.Remove(m);
            *(int*)(results + 0x6A4 + k * 4) = g;
            _gen!(p, changes, g);
            Mod.Debug($"member {m} +{g} EXP, level-up screen from Lv{Level(p)}");
        }
        *(int*)(d + 0x68) = 0;
    }

    static nint Update(nint process)
    {
        try
        {
            // States 5-7 choose the next screen from the flags: ask for the party level-up screen.
            nint d = *(nint*)(process + 0x48);
            if (_screen != null && Pending.Count > 0 && Ready && d != 0 && *(int*)(d + 4) is >= 5 and <= 7 && NextBenched() != 0)
                *(int*)(d + 0x74) |= 0x10;
        }
        catch (Exception e) { Mod.Error("benched level up: " + e.Message); }
        nint r = _update!.OriginalFunction(process);
        try
        {
            nint data = *(nint*)(process + 0x48);
            if (Pending.Count > 0 && data != 0 && *(int*)(data + 4) == 9) GivePending();
            for (short m = 1; m <= 8; m++)
            {
                if (_before[m] == 0) continue;
                int lv = MemberLevel(m);
                if (lv <= _before[m]) continue;
                nint s = *_stats + (m - 1) * 0x84;
                *(uint*)(s + 0xC) &= ~0x80000u;      // knocked out
                _addHp!(s, 9999); _addSp!(s, 9999);  // both stop at the maximum
                Mod.Debug($"level up heal: member {m} Lv{_before[m]} -> Lv{lv}, HP {*(ushort*)(s + 8)} SP {*(ushort*)(s + 10)}");
                _before[m] = lv;
            }
        }
        catch (Exception e) { Mod.Error("level up heal: " + e.Message); }
        return r;
    }

    static void Give(nint results)
    {
        _give!.OriginalFunction(results);
        GivePending();
    }

    static void GivePending()
    {
        if (Pending.Count == 0 || !Ready) return;
        try
        {
            int cap = CurrentCap();
            byte* buf = stackalloc byte[ChangesSize];
            foreach (var (m, gain) in Pending)
            {
                nint p = _persona!(m);
                int g = Math.Min(gain, Room(p, cap));
                if (g <= 0) continue;
                bool up = LevelsUp(p, g);
                new Span<byte>(buf, ChangesSize).Clear();
                if (up) _gen!(p, (nint)buf, g);
                *(int*)(p + 8) += g;
                if (up) _apply!(p, (nint)buf);
                Mod.Debug($"member {m} +{g} EXP{(up ? $" -> Lv{Level(p)}" : "")}");
            }
        }
        catch (Exception e) { Mod.Error("EXP share: " + e); }
        finally { Pending.Clear(); }
    }
}
