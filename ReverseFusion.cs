// Fusion Search can use compendium Personas for every ingredient, not just one.
// params[3] & 0x80 makes the list builder 0x140244620 put the compendium in both lists.
// That's too many triples to check, so for 3 Persona recipes list A only has your own Personas.
// The last results are kept, opening the search again is instant.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class ReverseFusion
{
    [Function(CallingConventions.Microsoft)] public delegate void BuildListsFn(nint lists, nint prms);
    [Function(CallingConventions.Microsoft)] public delegate short CopyResultsFn(nint outBuf, nint prms);
    [Function(CallingConventions.Microsoft)] public delegate int SearchStepFn(nint results, nint lists, nint progress);

    const int Entry = 0x278, StockOff = 0xA34, StockSize = 0x30;
    static IHook<BuildListsFn>? _build;
    static IHook<CopyResultsFn>? _copy;
    static IHook<SearchStepFn>? _step;
    static volatile nint _cutLists;    // lists block of the running search whose list A still has to be cut (0 = done)
    static nint* _stock, _flags;
    static long _t0;
    static ulong _key, _cacheKey;      // hash of the lists of the running search / of the cached results
    static volatile bool _hit;         // running search is answered from the cache
    static byte[]? _cache; static short _cacheN;

    public static void Init()
    {
        if (!Mod.Cfg.ReverseCompendium) return;
        var h = Mod.Hooks;
        Mod.Scan("48 8B 0D ?? ?? ?? ?? 41 B8 30 00 00 00 48 0F BF C0 48 81 C1 34 0A 00 00", "PersonaStock (revfusion)",
            a => _stock = (nint*)Mod.RipTarget(a + 3));
        Mod.Scan("48 83 EC 28 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 45 33 C9 8B 88 40 02 00 00 F6 C1 04",
            "StockCapacityFlags (revfusion)", a => _flags = (nint*)Mod.RipTarget(a + 0x13));
        Mod.Scan("48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 48 8B D9 48 8B FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 80 7F 03 00 48 8B CB 7D 25",
            "FusionSearchLists (revfusion)", a => _build = h.CreateHook<BuildListsFn>(Build, a).Activate());
        Mod.Scan("48 89 5C 24 18 48 89 74 24 20 57 B8 50 86 03 00 E8", "FusionSearchCopy (revfusion)",
            a => _copy = h.CreateHook<CopyResultsFn>(Copy, a).Activate());
        Mod.Scan("48 89 5C 24 20 55 56 57 41 54 41 55 41 56 41 57 48 8D AC 24 70 FE FF FF 48 81 EC 90 02 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 85 70 01 00 00",
            "FusionSearchStep (revfusion)", a => _step = h.CreateHook<SearchStepFn>(Step, a).Activate());
    }

    static int Step(nint results, nint lists, nint progress)
    {
        if (_hit)
        {
            // results state (job arg, = state+0x7590): 0x140 entries of 0x278, count u16 at +0x31600; both screen readers
            // (copy 0x140244AE0 and category lists 0x140244910) sort and read it from there
            _hit = false;
            new Span<byte>((void*)results, 0x140 * Entry).Clear();
            fixed (byte* src = _cache) Buffer.MemoryCopy(src, (void*)results, 0x140 * Entry, _cache!.Length);
            *(short*)(results + 0x31600) = _cacheN;
            _cutLists = 0;
            Mod.Info($"revfusion: {_cacheN} results from the cache (lists unchanged), {Environment.TickCount64 - _t0} ms");
            return 1;
        }
        Cut(lists);
        int r = _step!.OriginalFunction(results, lists, progress);
        Cut(lists);
        return r;
    }

    static bool _stepSeen;
    static void Cut(nint lists)
    {
        nint want = _cutLists;
        if (!_stepSeen) { _stepSeen = true; Mod.Debug($"revfusion: step lists 0x{lists:X} want 0x{want:X} flags 0x{*(byte*)(lists + 0x7003):X}"); }
        if (want == 0 || want != lists || (*(byte*)(lists + 0x7003) & 4) == 0) return;
        short n = *(short*)(lists + 0x700C), stock = 0;
        while (stock < n && (*(byte*)(lists + stock * 0x38 + 0x34) & 1) != 0) stock++;
        *(short*)(lists + 0x700C) = stock;
        _cutLists = 0;
        Mod.Debug($"revfusion: 3-Persona pass on stock {stock} x list {*(short*)(lists + 0x700E)}, {Environment.TickCount64 - _t0} ms so far");
    }

    static void Build(nint lists, nint prms)
    {
        bool on = _stock != null && _flags != null && _copy != null;
        if (on) *(byte*)(prms + 3) |= 0x80;
        _build!.OriginalFunction(lists, prms);
        if (!on) return;
        // Bit 0 keeps one entry per result. Pairs and triples together take over a minute, so pairs run first and list A is cut for the triples.
        _key = Hash(lists, prms);
        _hit = Mod.Cfg.FusionSearchCache && _cache != null && _key == _cacheKey;
        byte f0 = *(byte*)(lists + 0x7003);
        *(byte*)(lists + 0x7003) = (byte)((f0 | 3) & ~4);
        *(byte*)(prms + 3) |= 1;
        _t0 = Environment.TickCount64;
        _cutLists = _step != null ? lists : 0;
        _stepSeen = false;
        Mod.Debug($"revfusion: search lists {*(short*)(lists + 0x700C)} / {*(short*)(lists + 0x700E)} (stock + compendium), flags 0x{f0:X} -> 0x{*(byte*)(lists + 0x7003):X}");
    }

    static ulong Hash(nint lists, nint prms)
    {
        ulong h = 14695981039346656037UL;
        void Mix(byte* p, int n) { for (int i = 0; i < n; i++) h = (h ^ p[i]) * 1099511628211UL; }
        short a = *(short*)(lists + 0x700C), b = *(short*)(lists + 0x700E);
        Mix((byte*)(lists + 0x700C), 4);
        Mix((byte*)lists, Math.Clamp((int)a, 0, 256) * 0x38);
        Mix((byte*)(lists + 0x3800), Math.Clamp((int)b, 0, 256) * 0x38);
        Mix((byte*)prms, 12);
        return h;
    }

    // Stock: *(stock) + 0xA34 + i * 0x30, +0 bit 0 used, +2 Persona id. Capacity by flags +0x240: 4 -> 12, 2 -> 10,
    // 1 -> 8, else 6 (0x1400D76C0).
    static int Capacity()
    {
        uint f = *(uint*)(*_flags + 0x240);
        return (f & 4) != 0 ? 12 : (f & 2) != 0 ? 10 : (f & 1) != 0 ? 8 : 6;
    }

    static short Copy(nint outBuf, nint prms)
    {
        short n = _copy!.OriginalFunction(outBuf, prms);
        try
        {
            if (_stock == null || _flags == null || *_stock == 0 || *_flags == 0 || n <= 0) return n;
            nint st = *_stock + StockOff;
            int cap = Capacity(), used = 0;
            Span<ushort> owned = stackalloc ushort[12];
            for (int i = 0; i < cap; i++)
                if ((*(byte*)(st + i * StockSize) & 1) != 0) owned[used++] = *(ushort*)(st + i * StockSize + 2);
            int free = cap - used, kept = 0, dropped = 0, withComp = 0;
            for (int e = 0; e < n; e++)
            {
                nint p = outBuf + e * Entry;
                ushort kind = *(ushort*)(p + 0x274);
                int count = kind == 0 ? 2 : kind == 1 ? 3 : 6;
                int summons = 0;
                for (int k = 0; k < count; k++)
                {
                    ushort id = *(ushort*)(p + 0x30 + k * 0x30 + 2);
                    if (id == 0) break;
                    bool have = false;
                    for (int s = 0; s < used; s++) if (owned[s] == id) { have = true; break; }
                    if (!have) summons++;
                }
                if (summons > 1 && summons > free) { dropped++; continue; }
                if (summons > 0) withComp++;
                if (kept != e) Buffer.MemoryCopy((void*)p, (void*)(outBuf + kept * Entry), Entry, Entry);
                kept++;
            }
            for (int e = kept; e < n; e++) new Span<byte>((void*)(outBuf + e * Entry), Entry).Clear();
            Mod.Info($"revfusion: {kept} results ({withComp} use compendium Personas), {dropped} hidden (stock {used}/{cap}), {Environment.TickCount64 - _t0} ms");
            if (Mod.Cfg.FusionSearchCache)
            {
                _cache = new byte[kept * Entry]; _cacheN = (short)kept; _cacheKey = _key;
                fixed (byte* dst = _cache) Buffer.MemoryCopy((void*)outBuf, dst, _cache.Length, _cache.Length);
            }
            return (short)kept;
        }
        catch (Exception ex) { Mod.Error("revfusion: " + ex.Message); return n; }
    }
}
