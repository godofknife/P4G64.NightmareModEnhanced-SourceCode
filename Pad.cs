// Controller input in PS layout (0x2 L3, 0x4 R3, 0x100 L2, 0x200 R2, 0x1000 Triangle...).
// The game drops L3 / R3 when Steam Input is on, so those and the triggers are also read from XInput.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class Pad
{
    [Function(CallingConventions.Microsoft)] public delegate void PadUpdateFn();
    [StructLayout(LayoutKind.Sequential)]
    struct XState { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")] static extern uint XInput14(uint i, out XState s);
    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")] static extern uint XInput910(uint i, out XState s);

    static nint _s;
    static IHook<PadUpdateFn>? _update;
    static bool _useOld, _noXInput;
    static int _slot = -1, _retry;

    // True after pad input, false after keyboard input.
    public static bool UsingPad { get; private set; }
    // Unmasked game input snapshot captured right after PadUpdate runs (used by TutorialOverlay while blocking game input).
    internal static uint RawHeld { get; private set; }
    internal static uint RawPressed { get; private set; }
    internal static uint RawStickPressed { get; private set; }

    public static void Start() =>
        Mod.Scan("8B 05 ?? ?? ?? ?? 45 8B D9 89 05 ?? ?? ?? ?? 41 81 E3 0F FF 00 00 8B 05 ?? ?? ?? ?? 89 05 ?? ?? ?? ?? 41 8B C3 89 05 ?? ?? ?? ?? 44 89 05 ?? ?? ?? ?? 44 89 0D",
            "PadUpdate", a =>
            {
                _s = Mod.RipTarget(a + 0x35);   // mov [S], r9d
                nint fn = a - 0x77;
                if (*(uint*)fn == 0x245C8948 && *(byte*)(fn + 4) == 0x08)
                    _update = Mod.Hooks.CreateHook<PadUpdateFn>(OnUpdate, fn).Activate();
                else
                    Mod.Warn($"pad: PadUpdate prologue at 0x{fn:X} differs, input mask off");
            });

    static void OnUpdate()
    {
        _update!.OriginalFunction();
        if (_s == 0) return;
        RawHeld = *(uint*)_s;
        RawPressed = *(uint*)(_s + 4);
        RawStickPressed = *(uint*)(_s + 0x18);
        if (TutorialOverlay.ShouldBlockInput() || BatonPass.ShouldBlockInput() || BattleSwap.ShouldBlockInput())
        {
            *(uint*)(_s + 0x00) = 0;
            *(uint*)(_s + 0x04) = 0;
            *(uint*)(_s + 0x08) = 0;
            *(uint*)(_s + 0x14) = 0;
            *(uint*)(_s + 0x18) = 0;
            *(byte*)(_s + 0x10) = 0x80;
            *(byte*)(_s + 0x11) = 0x80;
        }
    }

    // One-frame signals in S: +4 pressed, +8 pressed + auto-repeat, +0x18 pressed incl. stick, +0xF0 / +0xF8 the same two for
    // buttons and stick merged (+0xF8 moves the battle list cursor, 0x1400FB5C0). PadUpdate rebuilds them every frame.
    static readonly int[] EdgeOffsets = { 0x04, 0x08, 0x18, 0xF0, 0xF8 };
    static readonly uint[] _edges = new uint[5];
    static bool _edgesHidden;

    // Hide the one-frame signals so an extra battle speed pass does not count the same press again.
    internal static void HideEdges()
    {
        if (_s == 0 || _edgesHidden) return;
        for (int i = 0; i < EdgeOffsets.Length; i++) { uint* p = (uint*)(_s + EdgeOffsets[i]); _edges[i] = *p; *p = 0; }
        _edgesHidden = true;
    }

    // Put them back after the last pass: the game runs more processes later in the same frame.
    internal static void RestoreEdges()
    {
        if (!_edgesHidden) return;
        for (int i = 0; i < EdgeOffsets.Length; i++) *(uint*)(_s + EdgeOffsets[i]) = _edges[i];
        _edgesHidden = false;
    }

    // Held buttons, PS layout (game state plus L3 / R3 from XInput).
    public static uint Held()
    {
        if (TutorialOverlay.ShouldBlockInput() || BatonPass.ShouldBlockInput() || BattleSwap.ShouldBlockInput()) return 0;   // guide open: features see no buttons (XInput L3/R3 too)
        uint b = _s == 0 ? 0 : *(uint*)_s;
        return HeldWith(b);
    }

    // Unmasked held buttons + XInput L3/R3/triggers (ignores TutorialOverlay mask and the stick chord filter).
    internal static uint UnmaskedHeld() => HeldWith(RawHeld, chord: false);

    // Held buttons for active choosers when Pad state is masked from the game (keeps stick chord filter).
    internal static uint ChooserHeld() => TutorialOverlay.ShouldBlockInput() ? 0 : HeldWith(RawHeld);

    // L3 + R3 opens the guide, so a single stick press only counts after a short delay or when it's released.
    const long ChordWindowMs = 90, ChordPulseMs = 70;
    const uint L3 = 0x0002, R3 = 0x0004;
    static bool _chord;
    static readonly long[] _downAt = { -1, -1 }, _pulseUntil = { 0, 0 };
    static readonly bool[] _passing = new bool[2];

    static uint ChordFilter(uint b)
    {
        uint chord = (uint)Mod.Cfg.TutorialButton;
        if ((chord & (L3 | R3)) != (L3 | R3)) return b;                   // guide combo is not L3 + R3: no filter
        long now = Environment.TickCount64;
        if ((b & (L3 | R3)) == (L3 | R3) && !_chord)
        {
            _chord = true;
            for (int i = 0; i < 2; i++) { _downAt[i] = -1; _passing[i] = false; _pulseUntil[i] = 0; }
        }
        if (_chord)
        {
            if ((b & (L3 | R3)) == 0) _chord = false;
            return b & ~(L3 | R3);
        }
        uint outb = b & ~(L3 | R3);
        for (int i = 0; i < 2; i++)
        {
            uint bit = i == 0 ? L3 : R3;
            if ((b & bit) != 0)
            {
                if (_downAt[i] < 0) _downAt[i] = now;
                if (now - _downAt[i] >= ChordWindowMs) _passing[i] = true;
            }
            else
            {
                if (_downAt[i] >= 0 && !_passing[i]) _pulseUntil[i] = now + ChordPulseMs;   // short solo tap
                _downAt[i] = -1; _passing[i] = false;
            }
            if (_passing[i] || now < _pulseUntil[i]) outb |= bit;
        }
        return outb;
    }

    static uint HeldWith(uint b, bool chord = true)
    {
        var x = XRead();
        // last input device (button prompts): XInput activity = pad; game buttons with an idle XInput = keyboard
        if (x.Buttons != 0 || x.LT > 0x80 || x.RT > 0x80 || Math.Abs((int)x.LX) > 12000 || Math.Abs((int)x.LY) > 12000) UsingPad = true;
        else if (b != 0) UsingPad = false;
        if ((x.Buttons & 0x40) != 0) b |= 0x0002;
        if ((x.Buttons & 0x80) != 0) b |= 0x0004;
        if (x.LT > 0x80) b |= 0x0100;
        if (x.RT > 0x80) b |= 0x0200;
        return chord ? ChordFilter(b) : b;
    }

    static uint Get(uint i, out XState s) => _useOld ? XInput910(i, out s) : XInput14(i, out s);

    // XInput state of the first connected pad (zero when none). Polling empty slots is slow: with no pad, look again
    // every ~120 calls.
    static XState XRead()
    {
        if (_noXInput) return default;
        try
        {
            XState s;
            if (_slot >= 0 && Get((uint)_slot, out s) == 0) return s;
            _slot = -1;
            if (_retry-- > 0) return default;
            _retry = 120;
            for (uint i = 0; i < 4; i++)
                if (Get(i, out s) == 0) { _slot = (int)i; _retry = 0; return s; }
        }
        catch (DllNotFoundException) { if (_useOld) _noXInput = true; else _useOld = true; }
        catch (EntryPointNotFoundException) { _noXInput = true; }
        return default;
    }
}
