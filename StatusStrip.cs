// 12 column affinity strip on the Persona status page.
// Strip draw 0x14041A700 / 0x14041AC80, column loop ebp = 0..6. Everything is scaled down to fit next to the art.
// Only draws coming from inside the strip code are touched.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class StatusStrip
{
    [Function(CallingConventions.Microsoft)] public delegate void BuildInfo(nint persona, nint info, int mode);
    [Function(CallingConventions.Microsoft)] public delegate uint PersonaAff(nint persona, ushort element);
    [Function(CallingConventions.Microsoft)] public delegate void DrawSpriteFn(nint ctx, int id, float x, float y, float z, byte r, byte g, byte b, byte a, float sx, float sy, float a12, float a13, float a14);
    [Function(CallingConventions.Microsoft)] public delegate void Strip(long xy, float z, byte alpha, nint info, short mode, nint a6, nint a7);

    const int PctOff = 0x3A5;   // after the badge DrawSprite call: test ebp,ebp; jne +6; movaps xmm0,xmm14 (8 bytes)
    static readonly byte[] PctBytes = { 0x85, 0xED, 0x75, 0x06, 0x41, 0x0F, 0x28, 0xC6, 0xEB, 0x04 };
    const int LabelOff = 0x1D6, AffReadOff = 0x2F2, LoopEndOff = 0x3BA, LabelCallOff = 0x21C, BgCallEnd = 0x171, EndOff = 0x438;
    const int BgXDisp = 0x134, BgYDisp = 0x122;
    static readonly byte[] Label = { 0x8D, 0x95, 0xE4, 0x01, 0x00, 0x00, 0xF3, 0x0F, 0x11, 0x7C, 0x24, 0x68 };
    static readonly byte[] AffRead = { 0x41, 0x8B, 0x07, 0x0F, 0xBA, 0xE0, 0x19, 0x73 };
    static readonly byte[] LoopEnd = { 0x49, 0x83, 0xC7, 0x04, 0x83, 0xFD, 0x07, 0x0F, 0x82 };
    static readonly byte[] LabelCall = { 0xF3, 0x44, 0x0F, 0x11, 0x5C, 0x24, 0x20, 0xE8 };
    static readonly byte[] BgAfter = { 0x44, 0x0F, 0xB6, 0x64, 0x24, 0x76, 0x45, 0x0F, 0x28, 0xD4 };
    static readonly byte[] EndBytes = { 0x0F, 0xB6, 0x44, 0x24, 0x72, 0x41, 0x0F, 0x28, 0xD8 };

    // Shared block (V): offsets used by the asm below.
    const int VLimit = 0, VOn = 4, VK = 8, VOx = 12, VOy = 16, VDy = 20, VCap = 24, VDx72 = 28, VLabels = 32, VValues = 80,
              VBgX = 128, VBgY = 132, VExtra = 136, VCount = 140, VCur = 144, VStep = 148, VInExtra = 152, VGap = 156,
              VPieceX = 160, VS1 = 200, VS2 = 208, VCol0 = 216, VSeam = 220, VWell = 256, VAil = 320, VDrawn = 324;   // VAil: ailment view on, VDrawn: strip draw counter   // VWell: int[16] box rgb per column (0 = grey)
    const float FirstStep = 35f, ColumnStep = 28f, StatusDx72 = 1.5f, PanelH = 33f, PhysGap = 12f;   // gap after the 3 physical columns
    const int Almighty = 5, AlmightySprite = 491;   // own strip label; was skill icon 72
    static readonly int[] SubSprites = { 460, 464, 468, 483 };

    static nint V, PB;   // PB: badge registers for the % callback (+0 ctx, +8 col, +12 x, +16 y, +20 z, +24 sx, +28 w7, +32 alpha)
    static DrawSpriteFn? _ds;
    static nint _drawSprite;
    static bool _subs;
    static IHook<BuildInfo>? _build;
    static IHook<Strip>? _strip1, _strip2;
    static PersonaAff? _aff;
    static readonly List<IAsmHook> AsmHooks = new();
    static readonly Dictionary<nint, uint[]> ByInfo = new();   // info -> {Almighty, Slash, Pierce, Water, Earth}
    static readonly Dictionary<nint, nint> StatsByInfo = new();   // info -> battle stats of the Persona's wearer (Break / Wall), battle only
    static readonly Dictionary<nint, float[]> CutByInfo = new();   // info -> damage factor of the wearer's gear per element 0..4
    static nint* _party;   // member n at *_party + (n - 1) * 0x84, Persona at +0x54; the MC's Personas are in the stock
    static readonly Dictionary<nint, uint[]> OwnByInfo = new();   // info -> own sub passive bits per group (SubAffinity.OwnBits)

    // column -> (vanilla index 0..6, or -1 Almighty, or -2-k sub k)
    static readonly int[] Cols12 = { -2, 0, -3, 1, 2, -4, 3, 4, -5, 5, 6, -1 };
    static readonly int[] Cols8 = { 0, 1, 2, 3, 4, 5, 6, -1 };

    // label sprite 460..491 -> 0xRRGGBB (0 = white); same colour set as the skill icons (SkillIcons.IconTint / SubTint)
    static readonly nint LabelTint = MakeLabelTint();
    static nint MakeLabelTint()
    {
        nint t = Marshal.AllocHGlobal(32 * 4);
        new Span<byte>((void*)t, 32 * 4).Clear();
        if (!Mod.Cfg.AffinityLabelColours) return t;
        int[] vanilla = { 0, 1, 2, 3, 4, 6, 7 };   // label 0x1E4 + i (Phys Fire Ice Elec Wind Light Dark) -> IconTint index
        for (int i = 0; i < 7; i++) ((int*)t)[0x1E4 + i - 460] = SkillIcons.IconTint[vanilla[i]];
        ((int*)t)[AlmightySprite - 460] = SkillIcons.IconTint[5];
        for (int k = 0; k < 4; k++) ((int*)t)[SubSprites[k] - 460] = SkillIcons.SubTint[k];
        return t;
    }

    public static void Start()
    {
        if (!Mod.Cfg.AlmightyIcon) return;
        _subs = SubLabelsPresent();
        if (!_subs) Mod.Warn("status strip: the mod's c_main01x2.spr has no Slash / Pierce / Water / Earth labels, 8 columns only.");
        V = Marshal.AllocHGlobal(512);
        new Span<byte>((void*)V, 512).Clear();
        *(int*)(V + VLimit) = 7;
        *(float*)(V + VDx72) = StatusDx72;
        *(float*)(V + VStep) = ColumnStep;
        *(float*)(V + VSeam) = 2f;
        Mod.Debug($"status strip: V at 0x{V:X} (seam shift float at +{VSeam})");
        var h = Mod.Hooks;
        Mod.Scan("48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 20 48 8B F1 41 8B E8", "PersonaInfoBuild",
            a => _build = h.CreateHook<BuildInfo>(Build, a).Activate());
        Mod.Scan("4C 8B 0D ?? ?? ?? ?? 44 0F B7 C7 0F 1F 40 00", "PartyTable (status)", a => _party = (nint*)Mod.RipTarget(a + 3));
        Mod.Scan("48 8B CE E8 ?? ?? ?? ?? 48 83 C7 02 89 03", "PersonaAffinity", a => _aff = h.CreateWrapper<PersonaAff>(Mod.RipTarget(a + 4), out _));
        Mod.Scan("66 89 44 24 20 73 07 E8 ?? ?? ?? ?? EB 05 E8 ?? ?? ?? ??", "StatusStrip", a =>
        {
            nint s2 = Mod.RipTarget(a + 8), s1 = Mod.RipTarget(a + 15);
            if (!Check(s1) || !Check(s2)) return;
            _drawSprite = Mod.RipTarget(s1 + BgCallEnd - 4);
            *(float*)(V + VBgX) = *(float*)Mod.RipTarget(s1 + BgXDisp);
            *(float*)(V + VBgY) = *(float*)Mod.RipTarget(s1 + BgYDisp);
            *(nint*)(V + VS1) = s1;
            *(nint*)(V + VS2) = s2;
            HookDraw();
            Patch(s1); Patch(s2);
            if (Mod.Cfg.AffinityPercent && Same(s1 + PctOff, PctBytes) && Same(s2 + PctOff, PctBytes))
            {
                _ds = h.CreateWrapper<DrawSpriteFn>(_drawSprite, out _);
                PB = Marshal.AllocHGlobal(64);
                PatchPercent(s1); PatchPercent(s2);
            }
            _strip1 = h.CreateHook<Strip>((xy, z, al, info, mode, a6, a7) => Draw(_strip1!, xy, z, al, info, mode, a6, a7), s1).Activate();
            _strip2 = h.CreateHook<Strip>((xy, z, al, info, mode, a6, a7) => Draw(_strip2!, xy, z, al, info, mode, a6, a7), s2).Activate();
            Mod.Info($"status strip: {(_subs ? 12 : 8)} affinity columns, scale {Scale():0.##}");
        });
    }

    static float Scale() => _subs ? (float)Math.Clamp(Mod.Cfg.StatusStripScale, 0.5, 1.0) : 1f;

    internal static bool SubLabelsPresent()
    {
        try
        {
            string f = Path.Combine(Mod.ModDir, "FEmulator", "PAK", "init_free.bin", "init", "camp.arc", "c_main01x2.spr");
            if (!File.Exists(f)) return false;
            var d = File.ReadAllBytes(f);
            if (d.Length < 0x20 || d[8] != (byte)'S' || d[9] != (byte)'P' || d[10] != (byte)'R') return false;
            int soff = BitConverter.ToInt32(d, 0x1C), n = BitConverter.ToUInt16(d, 0x16);
            foreach (int id in SubSprites)
            {
                if (id >= n) return false;
                int o = BitConverter.ToInt32(d, soff + id * 8 + 4);
                if (BitConverter.ToInt32(d, o + 0x5C) <= BitConverter.ToInt32(d, o + 0x54)) return false;   // x2 > x1
            }
            return true;
        }
        catch { return false; }
    }

    static bool Same(nint a, byte[] b) => new ReadOnlySpan<byte>((void*)a, b.Length).SequenceEqual(b);

    static bool Check(nint fn)
    {
        bool ok = Same(fn + LabelOff, Label) && Same(fn + AffReadOff, AffRead) && Same(fn + LoopEndOff, LoopEnd) &&
                  Same(fn + BgCallEnd, BgAfter) && Same(fn + LabelCallOff, LabelCall) && Same(fn + EndOff, EndBytes) &&
                  *(byte*)(fn + BgCallEnd - 5) == 0xE8;
        if (!ok) Mod.Warn($"status strip: strip at 0x{fn:X} differs from the expected bytes, not patched.");
        return ok;
    }

    // DrawSprite entry: transform + palette while V+VOn != 0 and the caller is the strip body (or our extra panel pieces).
    // Entry stack: [rsp] return, caller [rsp+n] = [rsp+n+8]; after "push rax; push r11" add 16: return +0x10,
    // r +0x40, g +0x48, b +0x50, sx +0x60, sy +0x68. In the column loop ebp is the column index (gap after column 2).
    static void HookDraw()
    {
        nint fn = _drawSprite;
        AsmHooks.Add(Mod.Hooks.CreateAsmHook(new[]
        {
            "use64",
            "push rax",
            "push r11",
            $"mov rax, {V}",
            "cmp dword [rax + 4], 0",
            "je nmOut",
            // 0x1D7 (drawn at fn+0x438) is NOT a strip end cap: it is the box behind the stat labels St..Lu (0x1E2,
            // fn+0x49E, vanilla yellow). Vanilla orange is invisible on this build -> dark, own place and size kept.
            "cmp edx, 0x1D7", "jne nmNotBox",
            "mov byte [rsp + 0x40], 0x38", "mov byte [rsp + 0x48], 0x38", "mov byte [rsp + 0x50], 0x38", "jmp nmOut",
            "nmNotBox:",
            $"cmp dword [rax + {VInExtra}], 0", "jne nmPal",
            "mov r11, [rsp + 0x10]", $"sub r11, [rax + {VS1}]", $"cmp r11, 0x{BgCallEnd:X}", "jb nmT2", $"cmp r11, 0x{EndOff:X}", "jbe nmIn",
            "nmT2:",
            "mov r11, [rsp + 0x10]", $"sub r11, [rax + {VS2}]", $"cmp r11, 0x{BgCallEnd:X}", "jb nmOut", $"cmp r11, 0x{EndOff:X}", "ja nmOut",
            "nmIn:",
            $"cmp r11, 0x{BgCallEnd:X}", "je nmPal",
            $"cmp r11, 0x{LoopEndOff:X}", "ja nmPal",
            // column 0 sits one wider step (35 vs 28) left of column 1 in vanilla: close that gap
            "test ebp, ebp", "jnz nmC1", $"addss xmm2, [rax + {VCol0}]", "jmp nmPal", "nmC1:",
            "cmp ebp, 3", "jb nmPal",
            $"addss xmm2, [rax + {VGap}]",
            // palette
            "nmPal:",
            $"cmp dword [rax + {VAil}], 0", "je nmNoAilL",
            "cmp edx, 443", "je nmWhiteN", "cmp edx, 453", "je nmWhiteN", "cmp edx, 457", "je nmWhiteN", "cmp edx, 573", "je nmWhiteN",
            "cmp edx, 580", "je nmWhiteN", "cmp edx, 587", "je nmWhiteN", "cmp edx, 591", "je nmWhiteN", "cmp edx, 600", "je nmWhiteN",
            "jmp nmNoAilL",
            "nmWhiteN:", "mov byte [rsp + 0x40], 0xFF", "mov byte [rsp + 0x48], 0xFF", "mov byte [rsp + 0x50], 0xFF", "jmp nmGeo",
            "nmNoAilL:",
            "cmp edx, 0x1E4", "jb nmP2", "cmp edx, 0x1EA", "ja nmP2", "jmp nmWhite",
            "nmP2:", "cmp edx, 491", "je nmWhite", "cmp edx, 460", "je nmWhite", "cmp edx, 464", "je nmWhite", "cmp edx, 468", "je nmWhite", "cmp edx, 483", "je nmWhite",
            // 0x1DA = well left part (stretched), 0x1DB = right end pieces; where they meet the dark palette shows a
            // seam. The right pieces move left by VSeam to overlap it (hiding them cut the box).
            "nmP3:", "cmp edx, 0x1DA", "je nmWell", "cmp edx, 0x1DB", "jne nmP4", $"subss xmm2, [rax + {VSeam}]", "jmp nmWell", "nmP4:",
            "cmp edx, 0x1D8", "je nmPanel", "cmp edx, 0x1D7", "je nmPanel",
            "cmp edx, 0x9E", "je nmDash", "jmp nmGeo",
            "nmWhite:", "mov byte [rsp + 0x40], 0xFF", "mov byte [rsp + 0x48], 0xFF", "mov byte [rsp + 0x50], 0xFF",
            // Colourful labels (party status page only; Analysis strip is another function): per-label
            // colour from LabelTint (sprite 460..491, 0 = stay white)
            "push rcx", $"mov rcx, {LabelTint}", "push rdx", "sub edx, 460", "mov ecx, [rcx + rdx*4]", "pop rdx", "test ecx, ecx", "jz nmLtW",
            "mov [rsp + 0x58], cl", "shr ecx, 8", "mov [rsp + 0x50], cl", "shr ecx, 8", "mov [rsp + 0x48], cl",
            "nmLtW:", "pop rcx", "jmp nmGeo",
            "nmWell:",
            // A column changed by a passive skill gets its own box colour (V+VWell[col], 0 = grey)
            "cmp ebp, 16", "jae nmWellG", $"mov r11d, [rax + rbp*4 + {VWell}]", "test r11d, r11d", "jz nmWellG",
            "mov [rsp + 0x50], r11b", "shr r11d, 8", "mov [rsp + 0x48], r11b", "shr r11d, 8", "mov [rsp + 0x40], r11b", "jmp nmGeo",
            "nmWellG:", "mov byte [rsp + 0x40], 0x60", "mov byte [rsp + 0x48], 0x60", "mov byte [rsp + 0x50], 0x60", "jmp nmGeo",
            "nmPanel:",
            "mov byte [rsp + 0x40], 0x38", "mov byte [rsp + 0x48], 0x38", "mov byte [rsp + 0x50], 0x38", "jmp nmGeo",
            "nmDash:", "mov byte [rsp + 0x40], 0xC8", "mov byte [rsp + 0x48], 0xC8", "mov byte [rsp + 0x50], 0xC8",
            // geometry: end cap moves to the last column, then x/y/scale about (ox, oy)
            "nmGeo:",
            "subss xmm2, [rax + 12]", "mulss xmm2, [rax + 8]", "addss xmm2, [rax + 12]",
            "subss xmm3, [rax + 16]", "mulss xmm3, [rax + 8]", "addss xmm3, [rax + 16]", "addss xmm3, [rax + 20]",
            "movss xmm0, [rsp + 0x60]", "mulss xmm0, [rax + 8]", "movss [rsp + 0x60], xmm0",
            "movss xmm0, [rsp + 0x68]", "mulss xmm0, [rax + 8]", "movss [rsp + 0x68], xmm0",
            "nmOut:",
            "pop r11",
            "pop rax",
        }, fn, AsmHookBehaviour.ExecuteFirst).Activate());
    }

    static void Patch(nint fn)
    {
        // extra panel pieces for columns past 7 + the gap (same stack arguments the game used for its panel draw);
        // piece j at BgX + VPieceX[j]
        AsmHooks.Add(Mod.Hooks.CreateAsmHook(new[]
        {
            "use64",
            $"mov rax, {V}",
            "mov ecx, [rax + 136]",
            "test ecx, ecx",
            "jz nmDone",
            "mov dword [rax + 140], 0",
            $"mov dword [rax + {VInExtra}], 1",
            "nmAgain:",
            "movss [rsp + 0x20], xmm11",
            "mov [rsp + 0x28], bl",
            "mov eax, ebx", "shr eax, 8", "mov [rsp + 0x30], al",
            "mov eax, ebx", "shr eax, 16", "mov [rsp + 0x38], al",
            "mov [rsp + 0x40], r14b",
            "movss [rsp + 0x48], xmm6", "movss [rsp + 0x50], xmm6",
            "movss [rsp + 0x58], xmm7", "movss [rsp + 0x60], xmm7", "movss [rsp + 0x68], xmm7",
            $"mov rax, {V}",
            "mov ecx, [rax + 140]",
            $"movss xmm2, [rax + rcx*4 + {VPieceX}]", "addss xmm2, [rax + 128]", "addss xmm2, xmm12",
            "movss xmm3, [rax + 132]", "addss xmm3, xmm8",
            "mov rcx, rsi",
            "mov edx, 0x1D8",
            $"mov rax, {_drawSprite}",
            "call rax",
            $"mov rax, {V}",
            "inc dword [rax + 140]",
            "mov ecx, [rax + 140]",
            "cmp ecx, [rax + 136]",
            "jb nmAgain",
            $"mov dword [rax + {VInExtra}], 0",
            "nmDone:",
        }, fn + BgCallEnd, AsmHookBehaviour.ExecuteFirst).Activate());
        AsmHooks.Add(Mod.Hooks.CreateAsmHook(new[]
        {
            "use64",
            $"mov rax, {V}",
            "mov edx, [rax + rbp*4 + 32]",
            "movss [rsp + 0x68], xmm7",
        }, fn + LabelOff, AsmHookBehaviour.DoNotExecuteOriginal).Activate());
        AsmHooks.Add(Mod.Hooks.CreateAsmHook(new[]
        {
            "use64",
            "cmp edx, 72",
            "jne @f",
            $"mov rax, {V + VDx72}",
            "addss xmm2, [rax]",
            "@@:",
        }, fn + LabelCallOff, AsmHookBehaviour.ExecuteFirst).Activate());
        AsmHooks.Add(Mod.Hooks.CreateAsmHook(new[]
        {
            "use64",
            $"mov rax, {V}",
            "mov eax, [rax + rbp*4 + 80]",
            "bt eax, 0x19",
        }, fn + AffReadOff, AsmHookBehaviour.DoNotExecuteOriginal).Activate());
        AsmHooks.Add(Mod.Hooks.CreateAsmHook(new[]
        {
            "use64",
            "add r15, 4",
            "push rax",
            $"mov rax, {V}",
            "cmp ebp, [rax]",
            "pop rax",
        }, fn + LoopEndOff, AsmHookBehaviour.DoNotExecuteOriginal).Activate());
        // (no hook at fn+EndOff any more: the flag stays on until Draw() returns so the stat labels at fn+0x49E are
        // recoloured; geometry / palette are limited to callers in fn+0x171..fn+0x438 by the return-address check)
    }

    // % under each badge. After the badge draw: xmm9 badge x, xmm13 column top, xmm11 z, r14b alpha, rsi ctx.
    static void PatchPercent(nint fn)
    {
        nint cb = (nint)(delegate* unmanaged<nint, void>)&PercentCb;
        AsmHooks.Add(Mod.Hooks.CreateAsmHook(new[]
        {
            "use64",
            "push rax", "push rcx", "push rdx", "push r8", "push r9", "push r10", "push r11",
            "sub rsp, 0x88",
            "movdqu [rsp + 0x20], xmm0", "movdqu [rsp + 0x30], xmm1", "movdqu [rsp + 0x40], xmm2",
            "movdqu [rsp + 0x50], xmm3", "movdqu [rsp + 0x60], xmm4", "movdqu [rsp + 0x70], xmm5",
            $"mov rcx, {PB}",
            "mov [rcx], rsi", "mov [rcx + 8], ebp",
            "movss [rcx + 12], xmm9", "movss [rcx + 16], xmm13", "movss [rcx + 20], xmm11",
            "movss [rcx + 24], xmm6", "movss [rcx + 28], xmm7", "movzx eax, r14b", "mov [rcx + 32], eax",
            $"mov rax, {cb}",
            "call rax",
            "movdqu xmm0, [rsp + 0x20]", "movdqu xmm1, [rsp + 0x30]", "movdqu xmm2, [rsp + 0x40]",
            "movdqu xmm3, [rsp + 0x50]", "movdqu xmm4, [rsp + 0x60]", "movdqu xmm5, [rsp + 0x70]",
            "add rsp, 0x88",
            "pop r11", "pop r10", "pop r9", "pop r8", "pop rdx", "pop rcx", "pop rax",
            "test ebp, ebp", "jne nmPctA", "movaps xmm0, xmm14", "jmp nmPctB", "nmPctA:", "movaps xmm0, xmm15", "nmPctB:",
        }, fn + PctOff, AsmHookBehaviour.DoNotExecuteOriginal).Activate());
    }

    // Dark band behind the numbers. It has to use the same texture as the digits (camp sprite 27) or the batching draws it on top.
    const float PctDx = 5f, PanelBottom = 16.5f, BandH = 12f, PctScale = 0.7f, PctStep = 12f, BandCapDx = 0.5f;
    const float BandSprH = 20f, BandSolidY = 0.1f;
    const int BandSprite = 27;
    static readonly float[] PctX = new float[16], PctY = new float[16];
    static readonly int[] PctVal = new int[16];

    static void Draw1(nint ctx, int id, float x, float y, float z, int rgb, byte a, float sx, float sy, float w7) =>
        _ds!(ctx, id, x, y, z, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, a, sx, sy, w7, w7, w7);

    [UnmanagedCallersOnly]
    static void PercentCb(nint b)
    {
        try
        {
            if (_ds == null || *(int*)(V + VOn) == 0) return;
            int col = *(int*)(b + 8), n = *(int*)(V + VLimit);
            if (col < 0 || col >= n || n > PctVal.Length) return;
            nint ctx = *(nint*)b;
            float z = *(float*)(b + 20), sc0 = *(float*)(b + 24), w7 = *(float*)(b + 28);
            byte alpha = (byte)*(int*)(b + 32);
            float cx = *(float*)(b + 12) + PctDx, top = *(float*)(b + 16) + PanelBottom;
            if (col == 0) cx += *(float*)(V + VCol0); else if (col >= 3) cx += *(float*)(V + VGap);
            uint a = ((uint*)(V + VValues))[col];
            PctX[col] = cx; PctY[col] = top - 1f;
            PctVal[col] = (a & 0x07000000) != 0 ? -1 : Math.Clamp((int)(a & 0xFFFF), 0, 999);   // Null / Repel / Drain: none
            if (col != n - 1) return;
            *(int*)(V + VInExtra) = 1;
            try
            {
                float sy = (BandH + 1f) / (BandSprH * (1f - 2f * BandSolidY));
                float bandX = *(float*)(V + VOx) + *(float*)(V + VBgX) + *(float*)(V + VCap) + BandCapDx;
                Draw1(ctx, BandSprite, bandX, top - 1f - BandSolidY * BandSprH * sy, z, 0x383838, alpha, sc0, sy * sc0, w7);
                float sc = sc0 * PctScale, step = PctStep * PctScale;
                for (int c = 0; c < n; c++)
                {
                    int pct = PctVal[c];
                    if (pct < 0) continue;
                    int rgb = pct > 100 ? 0xFF6A5A : pct < 100 ? 0x7FC8FF : 0xFFFFFF;
                    string t = pct.ToString();
                    float x = PctX[c] - t.Length * step / 2f;
                    foreach (char ch in t) { Draw1(ctx, 2 + (ch - '0'), x, PctY[c], z, rgb, alpha, sc, sc, w7); x += step; }
                }
            }
            finally { *(int*)(V + VInExtra) = 0; }
        }
        catch (Exception e) { Mod.Error("status percent: " + e.Message); }
    }

    static void Build(nint persona, nint info, int mode)
    {
        _build!.OriginalFunction(persona, info, mode);
        try
        {
            if (persona == 0 || info == 0 || _aff == null) return;
            var v = new uint[5 + 8];
            v[0] = _aff(persona, Almighty);
            for (int k = 0; k < 4; k++) v[k + 1] = SubAffinity.PersonaQuery(persona, k, (p, e) => _aff(p, e));
            if (Mod.Cfg.PassiveAffinity) PassiveBits(persona, v, 5);
            if (_ailOk)
            {
                Array.Resize(ref v, AilAt + 16);
                for (int k = 0; k < 8; k++)
                {
                    uint b = AnalysisStrip.AilmentWord(_aff(persona, (ushort)(8 + k)));
                    v[AilAt + k] = b;
                    v[AilAt + 8 + k] = Mod.Cfg.PassiveAffinity ? ApplyPassive(b, AilmentPassive(persona, k)) : b;
                }
            }
            ByInfo[info] = v;
            StatsByInfo[info] = Wearer(persona);
            if (Mod.Cfg.PassiveAffinity) CutByInfo[info] = EquipFix.Cuts(persona); else CutByInfo.Remove(info);
            if (Mod.Cfg.PassiveAffinity)
            {
                var own = new uint[SubAffinity.PassiveGroups];
                for (int g = 0; g < own.Length; g++) own[g] = SubAffinity.OwnBits(persona, g);
                OwnByInfo[info] = own;
            }
            else OwnByInfo.Remove(info);
        }
        catch (Exception e) { Mod.Error("status strip (build): " + e.Message); }
    }

    // Passives and equipment, same rules as the battle getter 0x1400D35B0. Masakados covers everything but Almighty.
    const int PassiveWell = 0x6E48A8;   // violet box: "changed by a passive"
    internal static readonly int[][] PassiveIds =
    {
        new[] { 0x1D8, 0x1D9, 0x1DA, 0x1DB }, new[] { 0x1DC, 0x1DD, 0x1DE, 0x1DF }, new[] { 0x1E0, 0x1E1, 0x1E2, 0x1E3 },
        new[] { 0x1E4, 0x1E5, 0x1E6, 0x1E7 }, new[] { 0x1E8, 0x1E9, 0x1EA, 0x1EB }, new[] { -1, -1, -1, -1 },
        new[] { 0x1EC, 0x1ED, 0x1EE, -1 }, new[] { 0x1EF, 0x1F0, 0x1F1, -1 },
    };
    internal static readonly uint[] PassiveBit = { 0x10000000, 0x01000000, 0x02000000, 0x04000000 };   // Resist Null Repel Drain
    static readonly int[] VanillaElement = { 0, 1, 2, 3, 4, 6, 7 };   // label 0x1E4 + i -> element

    // Battle stats of the member who wears this Persona (a stock Persona = the MC), 0 outside battle.
    static nint Wearer(nint persona)
    {
        if (BossRules.CurrentG() == 0 || _party == null || *_party == 0) return 0;
        long d = persona - *_party;
        return *_party + (nint)(d >= 0x84 && d < 8 * 0x84 ? d / 0x84 * 0x84 : 0);
    }

    // Column col (Cols12 code) with the wearer's active Break / Wall, like a hit would see it.
    static uint BreakWall(nint stats, int col, uint r)
    {
        if (stats == 0) return r;
        int sub = col <= -2 ? -2 - col : -1;
        if (sub >= 0) return ElementFx.Apply(stats, ElementFx.OfSub(sub), r);
        short el = (short)ParentOf(col);
        int fx = ElementFx.OfGameElement(el);
        return fx >= 0 ? ElementFx.Apply(stats, fx, r) : BreakWallView.Apply(stats, el, r);
    }

    static int ParentOf(int col) => col >= 0 ? VanillaElement[col] : col == -1 ? Almighty : SubAffinity.Subs[-2 - col].Parent;

    // v[at + el] = passive bits of the Persona's 8 skills (Persona +0xC) for element el 0..7.
    static void PassiveBits(nint persona, uint[] v, int at)
    {
        ushort* sk = (ushort*)(persona + 0xC);
        for (int el = 1; el < 5; el++) v[at + el] |= EquipFix.GearBits(persona, el);
        for (int i = 0; i < 9; i++)
        {
            int id = i < 8 ? sk[i] : EquipFix.AccessorySkill(persona);
            if (id == 0) continue;
            for (int el = 0; el < 8; el++)
            {
                if (id == 0x1FB && el != Almighty) v[at + el] |= SubAffinity.MasakadosBit;
                for (int k = 0; k < 4; k++) if (PassiveIds[el][k] == id) v[at + el] |= PassiveBit[k];
            }
        }
    }

    internal static uint ApplyPassive(uint esi, uint ebx)
    {
        if (ebx == 0) return esi;
        if ((ebx & 0x10000000) != 0 && (esi & 0x07000000) == 0) esi = (esi & 0xF7FF0032) | 0x10000032;
        if ((ebx & 0x01000000) != 0 && (esi & 0x06000000) == 0) esi = (esi & 0xE7FF0064) | 0x01000064;
        if ((ebx & 0x02000000) != 0 && (esi & 0x04000000) == 0) esi = (esi & 0xE6FF0064) | 0x02000064;
        if ((ebx & 0x04000000) != 0) esi = (esi & 0xE4FF0064) | 0x04000064;
        return esi;
    }

    // Ailment view, same toggle as in Analysis.
    const int AilAt = 13;
    internal static readonly int[] AilRes = { 0x246, 0x245, 0x247, 0x24A, 0x24B, 0x248, 0x249, 0x24C };
    internal static readonly int[] AilNul = { 0x1F2, 0x1F7, 0x1F5, 0x1F6, 0x1F8, 0x1F3, 0x1F9, 0x1F4 };
    internal static readonly bool[] AilUnshaken = { true, false, true, true, false, false, true, true };
    static readonly int[] AilLabels = { 443, 453, 457, 573, 580, 587, 591, 600 };
    static readonly bool _ailOk = Mod.Cfg.AilmentView;
    static bool _ail, _prevBtn, _prevKey;
    static int _lastDrawn, _idle;
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

    static uint AilmentPassive(nint persona, int k)
    {
        uint bits = EquipFix.GearBits(persona, 8 + k);
        ushort* sk = (ushort*)(persona + 0xC);
        for (int i = 0; i < 9; i++)
        {
            int id = i < 8 ? sk[i] : EquipFix.AccessorySkill(persona);
            if (id == AilRes[k]) bits |= 0x10000000;
            if (id == 0x1FB) bits |= SubAffinity.MasakadosBit;
            if (id == AilNul[k] || (id == 0x1FA && AilUnshaken[k])) bits |= 0x01000000;
        }
        return bits;
    }

    // Per frame (BattleSpeed frame loop): toggle while the strip is on screen; back to affinities when it is gone.
    public static void FrameTick()
    {
        if (!_ailOk || V == 0) return;
        try
        {
            int cnt = *(int*)(V + VDrawn);
            bool shown = cnt != _lastDrawn;
            _lastDrawn = cnt;
            if (!shown) { if (_ail && ++_idle > 30) _ail = false; _prevBtn = _prevKey = false; return; }
            _idle = 0;
            TutorialOverlay.NotifyStatus();
            int bmask = Mod.Cfg.AilmentViewButton, vk = Mod.Cfg.AilmentViewKey;
            bool btn = bmask != 0 && (Pad.Held() & (uint)bmask) != 0;
            bool key = vk is > 0 and < 256 && (GetAsyncKeyState(vk) & 0x8000) != 0;
            if ((btn && !_prevBtn) || (key && !_prevKey)) { _ail = !_ail; Mod.Debug($"status strip: ailment view {(_ail ? "on" : "off")}"); }
            _prevBtn = btn; _prevKey = key;
        }
        catch (Exception e) { Mod.Error("status ailment view: " + e.Message); _ail = false; }
    }

    static void Draw(IHook<Strip> hook, long xy, float z, byte alpha, nint info, short mode, nint a6, nint a7)
    {
        (*(int*)(V + VDrawn))++;
        try { Setup(xy, info); }
        catch (Exception e) { Mod.Error("status strip: " + e.Message); Vanilla(info); }
        try { hook.OriginalFunction(xy, z, alpha, info, mode, a6, a7); }
        finally { *(int*)(V + VOn) = 0; }
    }

    static void Vanilla(nint info)
    {
        for (int i = 0; i < 7; i++) { ((int*)(V + VLabels))[i] = 0x1E4 + i; ((uint*)(V + VValues))[i] = info == 0 ? 0 : *(uint*)(info + 0x1C + i * 4); }
        new Span<byte>((void*)(V + VWell), 64).Clear();
        *(int*)(V + VAil) = 0;
        *(int*)(V + VLimit) = 7; *(int*)(V + VExtra) = 0; *(float*)(V + VCap) = 0; *(float*)(V + VGap) = 0; *(float*)(V + VCol0) = 0;
        *(float*)(V + VK) = 1f; *(float*)(V + VDy) = 0;
        *(int*)(V + VOn) = info == 0 ? 0 : 1;
    }

    static void SetupAilments(long xy, uint[] extra)
    {
        const int n = 8;
        int* labels = (int*)(V + VLabels);
        uint* values = (uint*)(V + VValues);
        for (int c = 0; c < n; c++)
        {
            labels[c] = AilLabels[c];
            values[c] = extra[AilAt + 8 + c];
            ((int*)(V + VWell))[c] = values[c] != extra[AilAt + c] ? PassiveWell : 0;
        }
        float k = Scale();
        *(int*)(V + VLimit) = n;
        ((float*)(V + VPieceX))[0] = ColumnStep;
        *(int*)(V + VExtra) = 1;
        *(float*)(V + VGap) = 0;
        *(float*)(V + VCol0) = 0;
        *(float*)(V + VCap) = (n - 7) * ColumnStep;
        *(float*)(V + VK) = k;
        *(float*)(V + VOx) = BitConverter.Int32BitsToSingle((int)(xy & 0xFFFFFFFF));
        *(float*)(V + VOy) = BitConverter.Int32BitsToSingle((int)(xy >> 32)) + *(float*)(V + VBgY);
        *(float*)(V + VDy) = (1f - k) * PanelH / 2f;
        *(int*)(V + VAil) = 1;
        *(int*)(V + VOn) = 1;
    }

    static void Setup(long xy, nint info)
    {
        if (info == 0 || !ByInfo.TryGetValue(info, out var extra)) { Vanilla(info); return; }
        *(int*)(V + VAil) = 0;
        if (_ail && extra.Length >= AilAt + 16) { SetupAilments(xy, extra); return; }
        var cols = _subs ? Cols12 : Cols8;
        int* labels = (int*)(V + VLabels);
        uint* values = (uint*)(V + VValues);
        for (int c = 0; c < cols.Length; c++)
        {
            int s = cols[c];
            if (s >= 0) { labels[c] = 0x1E4 + s; values[c] = *(uint*)(info + 0x1C + s * 4); }
            else if (s == -1) { labels[c] = AlmightySprite; values[c] = extra[0]; }
            else { int sub = -2 - s; labels[c] = SubSprites[sub]; values[c] = extra[sub + 1]; }
            uint before = values[c];
            // Water / Earth skip the Ice / Wind passives; every Phys-type column adds its own sub passives
            int g = s == 0 ? 0 : s <= -2 ? -2 - s + 1 : s == -1 ? SubAffinity.AlmightyGroup : -1;
            if (g < 3 || g == SubAffinity.AlmightyGroup) values[c] = ApplyPassive(values[c], extra[5 + ParentOf(s)]);
            if (g >= 0 && OwnByInfo.TryGetValue(info, out var own)) values[c] = ApplyPassive(values[c], own[g]);
            if (CutByInfo.TryGetValue(info, out var cut) && ParentOf(s) < cut.Length && (values[c] & 0x07000000) == 0)
                values[c] = (values[c] & 0xFFFF0000) | (uint)Math.Round((values[c] & 0xFFFF) * cut[ParentOf(s)]);
            ((int*)(V + VWell))[c] = values[c] != before ? PassiveWell : 0;
            if (StatsByInfo.TryGetValue(info, out var st)) values[c] = BreakWall(st, s, values[c]);
        }
        int n = cols.Length;
        float k = Scale();
        *(int*)(V + VLimit) = n;
        float gap = _subs ? PhysGap : 0f;
        int pieces = 0;
        for (int j = 1; j <= n - 7; j++) ((float*)(V + VPieceX))[pieces++] = j * ColumnStep;
        if (gap > 0) ((float*)(V + VPieceX))[pieces++] = (n - 7) * ColumnStep + gap;
        *(int*)(V + VExtra) = pieces;
        *(float*)(V + VGap) = gap;
        *(float*)(V + VCol0) = _subs ? FirstStep - ColumnStep : 0f;
        *(float*)(V + VCap) = (n - 7) * ColumnStep + gap;
        *(float*)(V + VK) = k;
        *(float*)(V + VOx) = BitConverter.Int32BitsToSingle((int)(xy & 0xFFFFFFFF));
        *(float*)(V + VOy) = BitConverter.Int32BitsToSingle((int)(xy >> 32)) + *(float*)(V + VBgY);
        *(float*)(V + VDy) = (1f - k) * PanelH / 2f;
        *(int*)(V + VOn) = 1;
    }
}
