// Sorts item lists by category, then name: field menu, shops and battle.
// Shops go through the qsort compare functions, the menu and battle lists are sorted after the game builds them.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class ItemSort
{
    [Function(CallingConventions.Microsoft)] public delegate int CmpFn(nint a, nint b);
    [Function(CallingConventions.Microsoft)] public delegate nint BattleFn(nint ctx, nint unit);

    const int MaxId = 0xA00, Row = 0x44, Names = 0x2A820, NameLen = 0x18;
    const uint CatKinds = 0x10000 | 0x80000 | 0x400000 | 0x800000;   // battle items, skill cards, fish, crops
    static readonly long[] _key = new long[MaxId];    // kind << 32 | category << 16 | name rank
    static readonly ushort[] _skill = new ushort[MaxId];
    static bool _skillsLoaded, _catDone;
    // game element (0 Strike .. 7 Dark, 8-15 ailments, 16 Recovery, 17 Support, 18 Special) -> place in the list
    // 0 Healing, 1 Slash, 2 Strike, 3 Pierce, 4 Fire, 5 Ice, 6 Water, 7 Elec, 8 Wind, 9 Earth, 10 Almighty, 11 Light, 12 Dark,
    // 13-20 ailments, 21 Support, 22 Special, 23 passive cards, 24 no skill
    static readonly byte[] CatOfElement = { 2, 4, 5, 7, 8, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 0, 21, 22 };
    static readonly byte[] CatOfSub = { 1, 3, 6, 9 };   // Slash, Pierce, Water, Earth
    static IHook<CmpFn>? _menu, _shopNew, _shopNewOnly, _marie;
    static IHook<BattleFn>? _battle;
    [Function(CallingConventions.Microsoft)] public delegate void FieldFn(nint menu);
    static IHook<FieldFn>? _field;

    internal static ushort SkillOf(int id)
    {
        if (!_skillsLoaded) EnsureSkills();
        return (uint)id < MaxId ? _skill[id] : (ushort)0;
    }

    static byte[]? EnsureSkills()
    {
        string p = Path.Combine(Mod.ModDir, @"FEmulator\PAK\init_free.bin\init\itemtbl.bin");
        if (!File.Exists(p)) return null;
        byte[] d = File.ReadAllBytes(p);
        if (d.Length < Names + MaxId * NameLen) return null;
        for (int i = 0; i < MaxId; i++)
        {
            uint kind = BitConverter.ToUInt32(d, 0x10 + i * Row + 4);
            _skill[i] = (kind & CatKinds) != 0 ? BitConverter.ToUInt16(d, 0x10 + i * Row + 0x24) : (ushort)0;
        }
        _skillsLoaded = true;
        return d;
    }

    public static void Start()
    {
        byte[]? d = EnsureSkills();
        if (!Mod.Cfg.ItemSortByName) return;
        if (d == null) { Mod.Error("item sort: itemtbl.bin not found or too short, off"); return; }
        var names = new string[MaxId];
        for (int i = 0; i < MaxId; i++)
        {
            int o = Names + i * NameLen, n = 0;
            while (n < NameLen && d[o + n] != 0) n++;
            names[i] = System.Text.Encoding.Latin1.GetString(d, o, n);
        }
        var order = Enumerable.Range(0, MaxId).OrderBy(i => names[i], StringComparer.OrdinalIgnoreCase).ThenBy(i => i).ToArray();
        for (int r = 0; r < MaxId; r++)
        {
            int id = order[r];
            _key[id] = ((long)BitConverter.ToUInt32(d, 0x10 + id * Row + 4) << 32) | (uint)r;
            uint kind = (uint)(_key[id] >> 32);
            if ((kind & CatKinds) != 0) _key[id] |= 24L << 16;
        }

        var h = Mod.Hooks;
        const string Pro = "48 89 5C 24 08 57 48 83 EC 20 ";
        Mod.Scan(Pro + "48 8B F9 48 8B DA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 4C 0F BF 57 04 4C 0F BF 4B 04",
            "ItemMenuSort (itemsort)", a => _menu = h.CreateHook<CmpFn>(Menu, a).Activate());
        Mod.Scan(Pro + "48 8B F9 48 8B DA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 0F B7 47 08 44 0F B7 43 08 83 E0 01",
            "ShopSortNewId (itemsort)", a => _shopNew = h.CreateHook<CmpFn>(ShopNew, a).Activate());
        Mod.Scan(Pro + "48 8B D9 48 8B FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 0F B7 4B 08 0F B7 47 08 83 E1 01",
            "ShopSortNew (itemsort)", a => _shopNewOnly = h.CreateHook<CmpFn>(ShopNewOnly, a).Activate());
        Mod.Scan(Pro + "48 8B F9 48 8B DA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 0F B7 47 04 44 0F B7 43 04 83 E0 01",
            "MarieSort (itemsort)", a => _marie = h.CreateHook<CmpFn>(Marie, a).Activate());
        Mod.Scan("48 89 5C 24 10 48 89 6C 24 18 48 89 74 24 20 48 89 4C 24 08 57 41 54 41 55 41 56 41 57 48 83 EC 30 4C 8B E9 0F 29 74 24 20 48 8D 0D ?? ?? ?? ?? 48 8B F2",
            "BattleCommandLists (itemsort)", a => _battle = h.CreateHook<BattleFn>(Battle, a).Activate());
        Mod.Scan("48 89 4C 24 08 53 55 56 41 55 41 57 48 83 EC 20 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 33 ED 0F B7 F5 E8",
            "FieldItemList (itemsort)", a => _field = h.CreateHook<FieldFn>(Field, a).Activate());
        Mod.Info("item sort: item lists by kind, then category, then name (field menu, shops, Marie, battle)");
    }

    // The skill table and the sub-element lists load after Start(): categories are filled in at the first sort.
    static void Categories()
    {
        _catDone = true;
        var seen = new int[25];
        for (int i = 0; i < MaxId; i++)
        {
            if (_skill[i] == 0) continue;
            int sub = SubAffinity.SubOfSkill(_skill[i]), e = SkillExpand.ElementOf(_skill[i]);
            int c = sub >= 0 ? CatOfSub[sub] : e >= 0 && e < CatOfElement.Length ? CatOfElement[e] : 23;
            _key[i] = _key[i] & ~0xFFFF0000L | (long)c << 16;
            seen[c]++;
        }
        Mod.Info("item sort: categories ready, items per category " + string.Join(" ", seen));
    }

    // kind, then category, then name, then id. Ids outside the table keep the game's id order.
    public static int ByName(int a, int b)
    {
        if ((uint)a >= MaxId || (uint)b >= MaxId) return a - b;
        if (!_catDone) Categories();
        return _key[a].CompareTo(_key[b]);
    }

    static int Id(nint e, int off) => *(ushort*)(e + off);
    static int New(nint e, int off) => *(ushort*)(e + off) & 1;

    static int Menu(nint a, nint b) => ByName(Id(a, 4), Id(b, 4));
    static int ShopNew(nint a, nint b) => New(b, 8) - New(a, 8) is int f && f != 0 ? f : ByName(Id(a, 4), Id(b, 4));
    static int ShopNewOnly(nint a, nint b) => New(b, 8) - New(a, 8) is int f && f != 0 ? f : ByName(Id(a, 4), Id(b, 4));
    static int Marie(nint a, nint b) => New(b, 4) - New(a, 4) is int f && f != 0 ? f : ByName(Id(a, 0), Id(b, 0));

    static void Field(nint menu)
    {
        _field!.OriginalFunction(menu);
        try
        {
            int n = *(ushort*)(menu + 0x283E);
            if (n < 2 || n > 0xA00) return;
            var span = new Span<uint>((void*)(menu + 0x3E), n);
            for (int i = 0; i < n;)
            {
                long kind = (ushort)span[i] < MaxId ? _key[(ushort)span[i]] >> 32 : -1;
                int j = i + 1;
                while (j < n && ((ushort)span[j] < MaxId ? _key[(ushort)span[j]] >> 32 : -1) == kind) j++;
                if (j - i > 1) span[i..j].Sort((x, y) => ByName((ushort)x, (ushort)y));
                i = j;
            }
        }
        catch (Exception e) { Mod.Error("item sort (field): " + e.Message); }
    }

    static nint Battle(nint ctx, nint unit)
    {
        nint r = _battle!.OriginalFunction(ctx, unit);
        try
        {
            int n = *(ushort*)(unit + 0x152C);
            if (n > 1 && n <= 0x200)
                new Span<uint>((void*)(unit + 0xD2C), n).Sort((x, y) => ByName((ushort)x, (ushort)y));
        }
        catch (Exception e) { Mod.Error("item sort (battle): " + e.Message); }
        return r;
    }
}
