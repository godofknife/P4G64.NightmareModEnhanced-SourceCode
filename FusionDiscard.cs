// Release a Persona from the fusion list.
// S = fusion screen: +0xF0 fusion type, +0x230 rows (12 x 0x18), +0x710 pair matrix, +0x742 ingredients picked.
// Only allowed while nothing is picked yet. List draw is 0x140229190.
using System.Diagnostics;
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class FusionDiscard
{
    [Function(CallingConventions.Microsoft)] public delegate nint ListFn(nint screen);
    [Function(CallingConventions.Microsoft)] public delegate int RemoveFn(short slot);
    [Function(CallingConventions.Microsoft)] public delegate int RowsFn(nint rows);

    static IHook<ListFn>? _list;
    static RemoveFn? _remove;
    static RowsFn? _rows;
    static nint _saveVar;
    static readonly Stopwatch Held = new();
    static int _heldCursor = -1;
    static bool _fired;
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

    public static void Start()
    {
        if (!Mod.Cfg.FusionDiscard) return;
        Mod.Scan("48 89 5C 24 10 57 48 83 EC 20 0F B7 D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 66 85 DB 78 05 E8 ?? ?? ?? ?? 4C 8B 05 ?? ?? ?? ?? 48 0F BF C3 48 8D 3C 40",
            "FusionRemovePersona", a =>
            {
                _saveVar = Mod.RipTarget(a + 0x26);
                _remove = Mod.Hooks.CreateWrapper<RemoveFn>(a, out _);
            });
        Mod.Scan("48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 20 48 8B F1 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 33 ED 33 D2 41 B8 20 01 00 00",
            "FusionListRows", a => _rows = Mod.Hooks.CreateWrapper<RowsFn>(a, out _));
        Mod.Scan("40 53 55 48 81 EC E8 01 00 00 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 8B 8B E8 00 00 00 85 C9 79 11 48 8B 43 08 48",
            "FusionListDraw", a => _list = Mod.Hooks.CreateHook<ListFn>(ListHook, a).Activate());
    }

    static nint ListHook(nint s)
    {
        try { Tick(s); }
        catch (Exception e) { Mod.Error("fusion discard: " + e.Message); Held.Reset(); _fired = true; }
        return _list!.OriginalFunction(s);
    }

    static bool Pressed()
    {
        int vk = Mod.Cfg.FusionDiscardKey, bm = Mod.Cfg.FusionDiscardButton;
        bool key = vk is > 0 and < 256 && (GetAsyncKeyState(vk) & 0x8000) != 0;
        bool btn = bm != 0 && (Pad.Held() & (uint)bm) != 0;
        return key || btn;
    }

    static void Tick(nint s)
    {
        if (_remove == null || _rows == null || _saveVar == 0) return;
        if (*(short*)(s + 0xF0) != 0 || *(short*)(s + 0xF2) != 0 || *(short*)(s + 0x742) != 0)
        {
            Held.Reset(); _heldCursor = -1; _fired = false;
            return;
        }
        TutorialOverlay.NotifyFusion();
        if (!Pressed())
        {
            Held.Reset(); _heldCursor = -1; _fired = false;
            return;
        }
        if (_fired) return;                                   // one discard per press
        int cursor = *(short*)(s + 0x744);
        if (cursor != _heldCursor) { _heldCursor = cursor; Held.Restart(); return; }
        if (Held.ElapsedMilliseconds < 1000) return;
        _fired = true;
        Held.Reset();
        Discard(s, cursor);
    }

    static void Discard(nint s, int cursor)
    {
        int count = *(short*)(s + 0x740);
        if (count < 2 || cursor < 0 || cursor >= count || count > 12) { Mod.Info($"fusion discard: refused (count {count}, cursor {cursor})"); return; }
        nint save = *(nint*)_saveVar;
        if (save == 0) return;
        nint stock = save + 0xA34;
        nint entry = *(nint*)(s + 0x238 + cursor * 0x18);
        long off = entry - stock;
        if (entry == 0 || off < 0 || off % 0x30 != 0 || off / 0x30 >= 12 || (*(byte*)entry & 1) == 0)
        { Mod.Error($"fusion discard: row {cursor} does not point into the stock, refused"); return; }
        short slot = (short)(off / 0x30);
        short equipped = *(short*)(save + 0xA30);
        ushort pid = *(ushort*)(entry + 2);
        if (slot == equipped) { Mod.Info($"fusion discard: Persona {pid} is equipped, refused"); return; }
        int used = 0;
        for (int i = 0; i < 12; i++) if ((*(byte*)(stock + i * 0x30) & 1) != 0) used++;
        if (used < 2) return;

        if (_remove!(slot) == 0) { Mod.Error($"fusion discard: RemovePersona({slot}) failed"); return; }
        int n = _rows!(s + 0x230);
        ushort* m = (ushort*)(s + 0x710);
        for (int i = 0; i < 12; i++)
        {
            uint v = i < cursor ? m[i] : (i + 1 < 12 ? m[i + 1] : 0u);
            uint lo = v & ((1u << cursor) - 1), hi = (v >> (cursor + 1)) << cursor;
            m[i] = i < n ? (ushort)(lo | hi) : (ushort)0;
        }
        *(short*)(s + 0x740) = (short)n;
        *(short*)(s + 0x74C + 0x2A) = (short)n;
        if (cursor >= n)
        {
            *(short*)(s + 0x744) = (short)(n - 1);
            if (*(short*)(s + 0x74C + 0x2E) == cursor) *(short*)(s + 0x74C + 0x2E) = (short)(n - 1);
        }
        Mod.Info($"fusion discard: released Persona {pid} (slot {slot}, row {cursor}); list {count} -> {n}, equipped slot now {*(short*)(save + 0xA30)}");
    }
}
