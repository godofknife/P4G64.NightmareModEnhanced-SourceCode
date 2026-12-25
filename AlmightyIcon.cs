// Adds Almighty as an 8th column to the affinity strip.
// Strip draw: 0x14041A700 / 0x14041AC80. Labels are sprites 0x1E4 + i, badges come from the u32 at info + 0x1C + i*4
// (bit 24 Nul, 25 Rpl, 26 Dr, 27 Wk, 28 Str). The info builder is 0x140419B40.
// The orange background (0x1D8) only fits 7 columns, so it gets drawn a second time 28 units to the right.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class AlmightyIcon
{
    [Function(CallingConventions.Microsoft)] public delegate void BuildInfo(nint persona, nint info, int mode);
    [Function(CallingConventions.Microsoft)] public delegate uint PersonaAff(nint persona, ushort element);
    [Function(CallingConventions.Microsoft)] public delegate void Strip(long xy, float z, byte alpha, nint info, short mode, nint a6, nint a7);

    const ushort Almighty = 5;
    const int LabelOff = 0x1D6, AffReadOff = 0x2F2, LoopEndOff = 0x3BA;
    const int AlmightySprite = 72;
    const int BgCallEnd = 0x171, BgXDisp = 0x134, BgYDisp = 0x122;
    // Analysis: sprite 72 sat ~2 units left of its badge box; 6 overshot (~4 units right).
    const float ColumnStep = 28f, AnalysisDx = 2f;
    // Status strip: sprite 72 sat ~1.5 units left of its column; label draw call at fn+0x223.
    const int LabelCallOff = 0x21C;
    const float StatusDx = 1.5f;
    static readonly byte[] LabelCall = { 0xF3, 0x44, 0x0F, 0x11, 0x5C, 0x24, 0x20, 0xE8 }; // movss [rsp+0x20],xmm11; call
    static readonly byte[] BgAfter = { 0x44, 0x0F, 0xB6, 0x64, 0x24, 0x76, 0x45, 0x0F, 0x28, 0xD4 }; // movzx r12d,[rsp+0x76]; movaps xmm10,xmm12
    static readonly byte[] Label = { 0x8D, 0x95, 0xE4, 0x01, 0x00, 0x00, 0xF3, 0x0F, 0x11, 0x7C, 0x24, 0x68 }; // lea edx,[rbp+0x1E4]; movss [rsp+0x68],xmm7
    static readonly byte[] AffRead = { 0x41, 0x8B, 0x07, 0x0F, 0xBA, 0xE0, 0x19, 0x73 };   // mov eax,[r15]; bt eax,0x19; jae
    static readonly byte[] LoopEnd = { 0x49, 0x83, 0xC7, 0x04, 0x83, 0xFD, 0x07, 0x0F, 0x82 }; // add r15,4; cmp ebp,7; jb

    static IHook<BuildInfo>? _build;
    static IHook<Strip>? _strip1, _strip2;
    static PersonaAff? _aff;
    static readonly List<IAsmHook> AsmHooks = new();
    static readonly Dictionary<nint, uint> ByInfo = new();
    static int* _vars;   // [0] loop limit, [1] almighty value, +8 u16 {5}, +16 bg x, +20 bg y (floats), +24 Analysis dx, +28 status dx
    static nint _drawSprite;

    public static void Start()
    {
        if (!Mod.Cfg.AlmightyIcon) return;
        _vars = (int*)Marshal.AllocHGlobal(32);
        *(float*)((nint)_vars + 24) = AnalysisDx;
        *(float*)((nint)_vars + 28) = StatusDx;
        _vars[0] = 7; _vars[1] = 0;
        var h = Mod.Hooks;
        // Analysis panel, 0x1400E17E4. After the 7th column rsi points at a table with just element 5 and the loop runs once more.
        if (!AnalysisStrip.Active) Mod.Scan("FF C3 48 83 C6 02 83 FB 07 0F 82", "AnalysisLoopEnd", a =>
        {
            nint tab = (nint)_vars + 8;
            *(ushort*)tab = Almighty;
            AsmHooks.Add(Mod.Hooks.CreateAsmHook(new[]
            {
                "use64",
                "inc ebx",
                "add rsi, 2",
                "cmp ebx, 7",
                "jne nmAlmDone",
                $"mov rsi, {tab}",
                "cmp ebx, 8",
                "nmAlmDone:",
            }, a, AsmHookBehaviour.DoNotExecuteOriginal).Activate());
            Mod.Info("Almighty icon: Analysis panel hooked");
        });
        // sprite 491 (0x1E4 + 7) now holds an Almighty label in the strip style,
        // so the old redirect 491 -> skill icon 72 is gone (icon 72 has a dark-filled glyph: dark on the strip).
    }
}
