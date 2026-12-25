// Opens the save menu in the field with R2 or F5.
// Borrows the camp menu trigger (0x1402E7390) and starts the save process instead.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class SaveAnywhere
{
    [Function(CallingConventions.Microsoft)] public delegate int Trigger(nint ctx);
    [Function(CallingConventions.Microsoft)] public delegate nint Alloc(int kind, int size);

    static IHook<Trigger>? _trig;
    static readonly List<IAsmHook> _asm = new();
    static nint _pad, _status, _busy, _fnA, _name, _upd, _dtor;
    static delegate* unmanaged<nint, int, nint, nint, nint, nint, nint, nint> _create;
    static Alloc? _alloc;
    static bool _request;
    static uint _prevPad;

    public static void Start()
    {
        if (!Mod.Cfg.SaveAnywhere) return;
        Mod.Scan("48 83 EC 48 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 0F 57 C0 F3 0F 10 88 24 02 00 00 0F 2E C8 7A 6B 75 69 33 C0 89 05",
            "NS_SAVE", a =>
            {
                if (*(byte*)(a + 0x37) != 0xE8 || *(byte*)(a + 0x7C) != 0xE8 || *(ushort*)(a + 0x81) != 0x05C7)
                { Mod.Error("save anywhere: NS_SAVE layout differs, off"); return; }
                _status = Mod.RipTarget(a + 0x2D);
                _alloc = Mod.Hooks.CreateWrapper<Alloc>(Mod.RipTarget(a + 0x38), out _);
                _fnA = Mod.RipTarget(a + 0x44);
                _name = Mod.RipTarget(a + 0x55);
                _dtor = Mod.RipTarget(a + 0x63);
                _upd = Mod.RipTarget(a + 0x73);
                _create = (delegate* unmanaged<nint, int, nint, nint, nint, nint, nint, nint>)Mod.RipTarget(a + 0x7D);
                _busy = Mod.RipTarget(a + 0x83) + 4;
            });
        Mod.Scan("40 53 48 83 EC 20 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? F7 05 ?? ?? ?? ?? 00 10 00 00 74 2D 48 8B 43",
            "CampTrigger", a =>
            {
                _pad = Mod.RipTarget(a + 0x17) + 4;      // test dword [rip+d], imm32: rip = end of the imm32
                _trig = Mod.Hooks.CreateHook<Trigger>(Trig, a).Activate();
            });
        nint cb = (nint)(delegate* unmanaged<nint, int, nint, nint, nint, nint, nint, nint>)&Create;
        void Site(string pat, int off, string name) => Mod.Scan(pat, name, a =>
        {
            nint s = a + off;
            if (*(byte*)s != 0xE8 || *(ushort*)(s + 5) != 0x8B48 || *(byte*)(s + 7) != 0xF0) { Mod.Error($"save anywhere: {name} differs"); return; }
            _asm.Add(Mod.Hooks.CreateAsmHook(new[] { "use64", $"mov rax, {cb}", "call rax", "mov rsi, rax" }, s, AsmHookBehaviour.DoNotExecuteOriginal).Activate());
        });
        Site("BA C7 00 00 00 48 8D 05 ?? ?? ?? ?? 48 89 44 24 20 E8 ?? ?? ?? ?? 48 8B F0 48 85 C0 74 0B 48 8B D0 49 8B CE E8", 0x11, "CampCreateSystem");
        Site("48 89 44 24 20 BA C7 00 00 00 E8 ?? ?? ?? ?? 48 8B F0 48 85 C0 74 0B 48 8B D0 49 8B CE E8", 0xA, "CampCreateMain");
    }

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    static bool _prevKey;
    const uint SaveButton = 0x0200;   // R2 (PadUpdate: platform bit 16 -> 0x200)

    static int Trig(nint ctx)
    {
        uint pad = _pad == 0 ? 0 : *(uint*)_pad;
        uint held = Pad.Held();                 // R2 may not reach the game's own word (see Pad.cs)
        bool key = (GetAsyncKeyState(Mod.Cfg.SaveKey) & 0x8000) != 0;
        bool start = ((held & SaveButton) != 0 && (_prevPad & SaveButton) == 0) || (key && !_prevKey);
        _prevPad = held; _prevKey = key;
        if (start) Mod.Debug("save anywhere: R2 / SaveKey pressed");
        int r = _trig!.OriginalFunction(ctx);
        if (r == 1 || !start || _create == null || (pad & 0x1000) != 0) return r;
        try
        {
            *(uint*)_pad = pad | 0x1000;
            r = _trig.OriginalFunction(ctx);
            *(uint*)_pad = pad;
            if (r == 1) { _request = true; Mod.Debug("save anywhere: R2 -> save menu"); }
        }
        catch (Exception e) { *(uint*)_pad = pad; Mod.Error("save anywhere: " + e.Message); }
        return r;
    }

    [UnmanagedCallersOnly]
    static nint Create(nint name, int prio, nint r8, nint r9, nint upd, nint dtor, nint param)
    {
        if (!_request) return _create(name, prio, r8, r9, upd, dtor, param);
        _request = false;
        try
        {
            nint p = _alloc!(1, 0x48);
            if (p == 0) return _create(name, prio, r8, r9, upd, dtor, param);
            *(nint*)(p + 0x38) = _fnA;
            *(int*)(p + 8) = 1;
            *(int*)_status = 0;
            nint h = _create(_name, 0xF, 0, 0, _upd, _dtor, p);
            *(int*)_busy = 1;
            return h;
        }
        catch (Exception e) { Mod.Error("save anywhere: " + e.Message); return _create(name, prio, r8, r9, upd, dtor, param); }
    }
}
