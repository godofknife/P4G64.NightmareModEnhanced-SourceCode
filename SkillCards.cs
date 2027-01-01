// Skill cards outside of 0x600-0x6FF.
// The game only knows 256 cards. Without this the extra ones can't be sold or listed, and registering one writes
// past the card bits into the party data.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class SkillCards
{
    [Function(CallingConventions.Microsoft)] public delegate int IntFn(int a);
    [Function(CallingConventions.Microsoft)] public delegate int Int2Fn(int a, int b);
    [Function(CallingConventions.Microsoft)] public delegate int CanEquipFn(short id, short member, int slot);
    [Function(CallingConventions.Microsoft)] public delegate nint RegFn(int id);
    [Function(CallingConventions.Microsoft)] public delegate void BuyFn(nint list, int tab);
    [Function(CallingConventions.Microsoft)] public delegate nint TabFn(nint outBuf, int tab);

    static IHook<IntFn>? _index, _count, _isReg;
    static IHook<Int2Fn>? _id;
    static IHook<CanEquipFn>? _canEquip;
    static IHook<RegFn>? _reg;
    static IHook<BuyFn>? _buy;
    static IAsmHook? _helpHook, _equipHook;
    static ushort* _helpIdx;                  // per item id: help msg index for extra cards, 0xFFFF = keep the game's
    static TabFn? _tabChars;
    static nint* _tbl, _elem, _counts, _money, _newFlags;

    const int MaxId = 0xA00, Cap = 0xC00 / 12;
    static nint _built;                       // item table base the list was built from
    static readonly short[] _k = new short[MaxId];
    static ushort[] _extra = Array.Empty<ushort>();

    public static void Start()
    {
        if (!Mod.Cfg.SkillCards) return;
        var h = Mod.Hooks;
        Mod.Scan("40 53 48 83 EC 20 48 0F BF D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 45 33 C0",
            "CardIndex (cards)", a => { _tbl = (nint*)Mod.RipTarget(a + 25); _index = h.CreateHook<IntFn>(Index, a).Activate(); });
        Mod.Scan("40 53 48 83 EC 20 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 33 D2 83 FB 07",
            "TabCount (cards)", a => _count = h.CreateHook<IntFn>(Count, a).Activate());
        Mod.Scan("48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 8B F1 8B DA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 8B CE",
            "TabId (cards)", a => _id = h.CreateHook<Int2Fn>(Id, a).Activate());
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 48 0F BF D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 8B 3D ?? ?? ?? ??",
            "CardRegister (cards)", a => _reg = h.CreateHook<RegFn>(Register, a).Activate());
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 0F B7 D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 3D ?? ?? ?? ?? 0F B7 CB",
            "CardRegistered (cards)", a => _isReg = h.CreateHook<IntFn>(IsRegistered, a).Activate());
        Mod.Scan("48 89 5C 24 08 48 89 6C 24 18 56 57 41 54 41 56 41 57 48 81 EC 80 00 00 00",
            "TabChars (cards)", a => _tabChars = h.CreateWrapper<TabFn>(a, out _));
        // buy list: globals read at fixed offsets inside it (each a "mov rax/rdi, [rip+x]", checked)
        Mod.Scan("48 89 4C 24 08 53 55 57 48 83 EC 60 48 8B F9 0F BF DA 48 8D 0D", "MarieBuyList (cards)", a =>
        {
            nint* G(int off) => *(byte*)(a + off) == 0x48 && *(byte*)(a + off + 1) == 0x8B ? (nint*)Mod.RipTarget(a + off + 3)
                : throw new Exception($"buy list +0x{off:X} is not a rip load");
            _elem = G(0x100); _counts = G(0x13A); _money = G(0x146); _newFlags = G(0x165);
            _buy = h.CreateHook<BuyFn>(Buy, a).Activate();
        });
        // Help text of an extra card. Hooked here and not in 0x14019F1D0, other code uses that as an array index.
        _helpIdx = (ushort*)System.Runtime.InteropServices.Marshal.AllocHGlobal(MaxId * 2);
        new Span<ushort>(_helpIdx, MaxId).Fill(0xFFFF);
        Mod.Scan("44 8B 8C 24 90 00 00 00 0F 28 D6 89 4C 24 40 89 44 24 38", "ItemHelpIndex (cards)", a =>
            _helpHook = h.CreateAsmHook(new[]
            {
                "use64",
                $"cmp rbx, {MaxId}",
                "jae nmCardHelpDone",
                $"mov r9, {(nint)_helpIdx}",
                "movzx r9d, word [r9 + rbx*2]",
                "cmp r9d, 0xFFFF",
                "je nmCardHelpDone",
                "mov ecx, r9d",
                "nmCardHelpDone:",
            }, a, Reloaded.Hooks.Definitions.Enums.AsmHookBehaviour.ExecuteFirst).Activate());
        // Extra cards in 0x990..0x9E3 sit inside the extended weapon range (0x900..0x9FF); GetEquipSlot (0x14019F280)
        // defaults to 0 (Weapon) for category 6, so owned cards appeared in Teddie's (and others') Weapon equip list.
        Mod.Scan("48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 48 0F BF D9 41 8B F8 48 8D 0D ?? ?? ?? ?? 0F B7 F2",
            "CanEquipItem (cards)", a => _canEquip = h.CreateHook<CanEquipFn>(CanEquip, a).Activate());
        Mod.Scan("48 8B 05 ?? ?? ?? ?? 48 6B CF 44 8B 4C 01 30 44 0F A3 E1 73 47 0F B7 CB E8",
            "EquipListCheck (cards)", a => _equipHook = h.CreateAsmHook(new[]
            {
                "use64",
                "cmp dword [rcx + rax], 6",
                "je nmEqCard",
                "mov ecx, [rcx + rax + 0x30]",
                "bt ecx, r12d",
                "jmp nmEqDone",
                "nmEqCard:",
                "clc",
                "nmEqDone:",
            }, a + 11, Reloaded.Hooks.Definitions.Enums.AsmHookBehaviour.DoNotExecuteOriginal).Activate());
    }

    // (Re)build the extra card list from the live item table. Same order as (by id).
    static bool Ready()
    {
        nint t = _tbl == null ? 0 : *_tbl;
        if (t == 0) return false;
        if (t == _built) return true;
        var l = new List<ushort>();
        for (int i = 0; i < MaxId; i++)
        {
            _k[i] = -1;
            nint e = t + i * 0x44;
            if (*(int*)e == 6 && (i < 0x600 || i >= 0x700) && *(ushort*)(e + 0x24) != 0) { _k[i] = (short)l.Count; l.Add((ushort)i); }
        }
        _extra = l.ToArray(); _built = t;
        if (_helpIdx != null) for (int i = 0; i < MaxId; i++) _helpIdx[i] = _k[i] >= 0 ? (ushort)(0x100 + _k[i]) : (ushort)0xFFFF;
        Mod.Info($"skill cards: {_extra.Length} cards outside 0x600-0x6FF");
        return true;
    }

    // Per frame (BattleSpeed frame hook, game thread). The item menu listed an owned extra card
    // without calling any hook that runs Ready(), so the help table (_helpIdx) was still empty and card 0x87C showed
    // help 0x7C. Building it here means it is ready before any menu opens (one compare per frame once built).
    public static void FrameTick()
    {
        if (_tbl == null || _helpIdx == null) return;
        try
        {
            Ready();
            // Kougaon card moved 0x600 -> 0x8E6; a save still owning 0x600 ("Blank") gets them back
            byte* c = _counts == null ? null : *(byte**)_counts;
            if (c != null && c[0x600] != 0 && _k[0x8E6] >= 0)
            {
                int n = c[0x600]; c[0x8E6] = (byte)Math.Min(99, c[0x8E6] + n); c[0x600] = 0;
                Mod.Info($"skill cards: {n} old Kougaon card(s) (item 0x600, shown as Blank) moved to 0x8E6");
            }
        }
        catch (Exception e) { Mod.Error("skill cards (frame): " + e.Message); }
    }

    static int K(int id) => (uint)(ushort)id < MaxId && Ready() ? _k[(ushort)id] : -1;

    static int Index(int id)
    {
        int k = K(id);
        return k >= 0 ? 0x100 + k : _index!.OriginalFunction(id);
    }

    static int Count(int tab)
    {
        int r = _count!.OriginalFunction(tab);
        return tab == 7 && Ready() && _extra.Length > 0 ? 0x100 + _extra.Length : r;
    }

    static int Id(int tab, int idx)
    {
        if (tab == 7 && idx >= 0x100 && Ready())
            return idx - 0x100 < _extra.Length ? _extra[idx - 0x100] : 0x600;
        int r = _id!.OriginalFunction(tab, idx);
        // the weapon / consumable extension ranges (0x8xx, 0x9xx) hold some of the cards: keep them out of those tabs
        return tab != 7 && K(r) >= 0 ? Hidden(tab) : r;
    }

    // Empty item that the other tabs show for an extra card. The normal blank 0x300 is Barrija in this mod, 0x839 is unused.
    const int SpareConsumable = 0x839;
    static int _spareOk;                      // 0 unchecked, 1 ok, -1 not blank (logged)

    static int Hidden(int tab)
    {
        if (tab == 4)
        {
            if (_spareOk == 0)
            {
                nint e = *_tbl + SpareConsumable * 0x44;
                bool blank = *(int*)e != 6 && *(uint*)(e + 0x34) <= 100;
                _spareOk = blank ? 1 : -1;
                if (blank) Mod.Trace($"skill cards: consumable tab hides cards as blank 0x{SpareConsumable:X}");
                else Mod.Error($"skill cards: item 0x{SpareConsumable:X} is no longer blank (category {*(int*)e}, price {*(uint*)(e + 0x34)}); hidden cards show as item 0x300 in shops. Pick another spare id.");
            }
            if (_spareOk > 0) return SpareConsumable;
        }
        return _id!.OriginalFunction(tab, 0);
    }

    static int CanEquip(short id, short member, int slot) => K(id) >= 0 ? 0 : _canEquip!.OriginalFunction(id, member, slot);
    static nint Register(int id) => K(id) >= 0 ? 1 : _reg!.OriginalFunction(id);
    static int IsRegistered(int id) => K(id) >= 0 ? 1 : _isReg!.OriginalFunction(id);

    static void Buy(nint list, int tab)
    {
        _buy!.OriginalFunction(list, tab);
        try
        {
            // id 0x600 is the game's "Register all" row marker (0x1402879F0). A save that registered card 0x600 while this
            // mod's itemtbl made it a real card (Kougaon, moved to 0x8E6) would list it: drop it.
            {
                int c0 = *(int*)(list + 0xC00), w = 0;
                for (int i = 0; i < c0; i++)
                    if (*(ushort*)(list + i * 12) != 0x600) { if (w != i) Buffer.MemoryCopy((void*)(list + i * 12), (void*)(list + w * 12), 12, 12); w++; }
                if (w != c0) { *(int*)(list + 0xC00) = w; Mod.Trace($"skill cards: buy tab {tab}: dropped {c0 - w} id 0x600 (Register all marker)"); }
            }
            if (!Ready() || _extra.Length == 0) return;
            byte* buf = stackalloc byte[32];
            nint r = _tabChars!((nint)buf, tab);
            byte* chars = *(byte**)r; long nChars = *(long*)(r + 8);
            int cnt = *(int*)(list + 0xC00), added = 0, skipped = 0;
            nint t = *_tbl;
            foreach (ushort id in _extra)
            {
                nint e = t + id * 0x44;
                int price = *(int*)(e + 0x34);
                ushort skill = *(ushort*)(e + 0x24);
                if (price <= 0) continue;
                byte el = *(byte*)(*_elem + skill * 2);
                bool match = false;
                for (long c = 0; c < nChars; c++) if (chars[c] == el) { match = true; break; }
                if (!match) continue;
                if (cnt >= Cap) { skipped++; continue; }
                byte* p = (byte*)(list + cnt * 12);
                new Span<byte>(p, 12).Clear();
                *(ushort*)p = id;
                int left = 99 - *(byte*)(*_counts + id), afford = (ushort)(*(int*)*_money / price);
                *(ushort*)(p + 2) = (ushort)Math.Min(left, afford);
                byte* nf = (byte*)(*_newFlags + id);
                if ((*nf & 1) != 0) { *(ushort*)(p + 4) |= 1; *nf |= 2; }
                *(int*)(p + 8) = price;
                cnt++; added++;
            }
            if (added == 0) return;
            // the game's order: new first, then price, then id, all descending (comparator 0x1402875A0)
            var span = new Span<Entry>((void*)list, cnt);
            if (Mod.Cfg.ItemSortByName)   // same order as ItemSort's Marie comparator: new first, then name
                span.Sort((a, b) => (b.Flags & 1) - (a.Flags & 1) is int f && f != 0 ? f : ItemSort.ByName(a.Id, b.Id));
            else
                span.Sort((a, b) => (b.Flags & 1) - (a.Flags & 1) is int f && f != 0 ? f : b.Price != a.Price ? b.Price.CompareTo(a.Price) : b.Id - a.Id);
            *(int*)(list + 0xC00) = cnt;
            Mod.Debug($"skill cards: buy tab {tab} chars [{string.Join(",", Enumerable.Range(0, (int)nChars).Select(c => chars[c]))}] +{added} -> {cnt}" + (skipped > 0 ? $", {skipped} over the {Cap} cap" : ""));
        }
        catch (Exception e) { Mod.Error("skill cards (buy): " + e.Message); }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 2)]
    struct Entry { public ushort Id, Max, Flags, Pad; public int Price; }
}
