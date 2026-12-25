// Guarding restores some HP and SP, once per guard.
// Checked every frame: heal when the guard bit (stats+0, 0x200) turns on. Uses the game's AddHP / AddSP.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class GuardRegen
{
    [Function(CallingConventions.Microsoft)] public delegate void AddFn(nint stats, int amount);
    [Function(CallingConventions.Microsoft)] public delegate ushort MaxFn(nint stats);

    [Function(CallingConventions.Microsoft)] public delegate nint CreateFn(int type, int size);
    [Function(CallingConventions.Microsoft)] public delegate void QueueFn(nint task, int flag);

    static AddFn? _addHp, _addSp;
    // Game AddHP (clamps to max HP); null until found.
    public static AddFn? AddHp => _addHp;
    static CreateFn? _create;
    static QueueFn? _queue;
    static nint _cbA, _cbB, _cbC;
    static MaxFn? _maxHp, _maxSp;
    static readonly HashSet<nint> _guarding = new();
    static nint _g;

    public static void Start()
    {
        const string head = "48 89 5C 24 08 57 48 83 EC 20 48 8B F9 8B DA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 0F B7 57 ";
        var h = Mod.Hooks;
        Mod.Scan(head + "08 48 8B CF 03 D3", "AddHP (guard regen)", a =>
        {
            _addHp = h.CreateWrapper<AddFn>(a, out _);
            if (*(byte*)(a + 0x2B) == 0xE8) _maxHp = h.CreateWrapper<MaxFn>(Mod.RipTarget(a + 0x2C), out _);
        });
        Mod.Scan(head + "0A 48 8B CF 03 D3", "AddSP (guard regen)", a =>
        {
            _addSp = h.CreateWrapper<AddFn>(a, out _);
            if (*(byte*)(a + 0x2B) == 0xE8) _maxSp = h.CreateWrapper<MaxFn>(Mod.RipTarget(a + 0x2C), out _);
        });
        if (!Mod.Cfg.GuardRegenPopup) return;
        Mod.Scan("BA 48 00 00 00 B9 0A 05 00 00 E8 ?? ?? ?? ?? 48 8B C8 48 8D 05 ?? ?? ?? ?? 48 89 81 A8 00 00 00 " +
                 "48 8D 05 ?? ?? ?? ?? 48 89 81 B0 00 00 00 48 8D 05 ?? ?? ?? ?? 48 89 81 B8 00 00 00 " +
                 "48 8B 81 C8 00 00 00 48 8D 50 10 48 85 D2 74 0F 0F 10 45 C8", "HealPopup (guard regen)", a =>
        {
            if (*(byte*)(a + 0x95) != 0xE8) return;
            _cbA = Mod.RipTarget(a + 0x15); _cbB = Mod.RipTarget(a + 0x23); _cbC = Mod.RipTarget(a + 0x31);
            _create = h.CreateWrapper<CreateFn>(Mod.RipTarget(a + 0xB), out _);
            _queue = h.CreateWrapper<QueueFn>(Mod.RipTarget(a + 0x96), out _);
        });
    }

    public static void Popup(nint u, int hp, int sp)
    {
        if (_create == null || _queue == null) return;
        try
        {
            nint t = _create(0x50A, 0x48);
            if (t == 0) return;
            *(nint*)(t + 0xA8) = _cbA; *(nint*)(t + 0xB0) = _cbB; *(nint*)(t + 0xB8) = _cbC;
            nint p = *(nint*)(t + 0xC8);
            if (p == 0) return;
            new Span<byte>((void*)p, 0x48).Clear();
            *(nint*)p = u; *(nint*)(p + 8) = u;
            *(int*)(p + 0x10) = hp; *(int*)(p + 0x14) = sp;
            *(int*)(p + 0x30) = -1; *(int*)(p + 0x38) = 0x10000; *(ushort*)(p + 0x40) = 8;
            *(byte*)t = 4; *(long*)(t + 8) = 0; *(byte*)(t + 0x87) &= 0xDF;
            _queue(t, 3);
        }
        catch (Exception e) { Mod.Error("guard regen popup: " + e.Message); }
    }

    public static void FrameTick()
    {
        if (Mod.Cfg.GuardRegenPercent <= 0 || _addHp == null || _addSp == null || _maxHp == null || _maxSp == null) return;
        try
        {
            nint g = BossRules.CurrentG();
            if (g != _g) { _guarding.Clear(); _g = g; }
            if (g == 0) return;
            int n = 0;
            for (nint c = *(nint*)(g + 0x1C0); c != 0 && n < 32; c = *(nint*)(c + 0x520), n++)
            {
                nint u = *(nint*)(c + 0x38);
                if (u == 0 || *(byte*)(u + 0xA2) != 0) continue;
                nint st = *(nint*)(u + 0xCF0);
                if (st == 0) continue;
                bool guard = (*(ushort*)st & 0x200) != 0;
                if (!guard) { _guarding.Remove(st); continue; }
                if (!_guarding.Add(st) || *(ushort*)(st + 8) == 0) continue;
                int pct = Mod.Cfg.GuardRegenPercent;
                int hp = _maxHp(st) * pct / 100, sp = _maxSp(st) * pct / 100;
                _addHp(st, hp);
                _addSp(st, sp);
                Mod.Trace($"guard regen: unit {*(ushort*)(u + 0xA4)} +{hp} HP +{sp} SP");
                Popup(u, hp, sp);
            }
        }
        catch (Exception e) { Mod.Error("guard regen: " + e.Message); }
    }
}
