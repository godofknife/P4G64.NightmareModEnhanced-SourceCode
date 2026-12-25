// 12 column Analysis panel, same order as the status page. Needs AnalysisSubColumns, else AlmightyIcon does 8 columns.
// Column loop is at 0x1400E17E4 (ebx = column, rsi = u16 element table), badge draw 0x1400DFEB0.
// rsi is pointed at our own 12 entry table. Slash / Pierce / Water / Earth use the parent element there and
// SubAffinity swaps the actual value in.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class AnalysisStrip
{
    [Function(CallingConventions.Microsoft)] public delegate void BadgeFn(nint ctx, nint stats, ushort element, float x, float y);
    [Function(CallingConventions.Microsoft)] public delegate uint RawAffFn(nint stats, short element);
    static RawAffFn? _rawAff;

    // V: +0 in loop, +4 column, +8 k, +12 gap, +16 first-step fix, +20 pivot y, +24 u16 table[12], +48 labels[12],
    // +96 subs[12], +144 saved ctx floats (+0xC..+0x18), +160 saved flag, +164 Almighty label dx, +168 seam,
    // +172 column count (12, ailment view 8), +176 loop-start counter (FrameTick: Analysis on screen)
    static nint V;
    static IHook<BadgeFn>? _badge;
    static readonly List<IAsmHook> Hooks = new();
    const int N = 12, LabelBase = 0x700;
    static readonly ushort[] Elements = { 0, 0, 0, 1, 2, 2, 3, 4, 4, 6, 7, 5 };
    static readonly int[] Labels = { 460, 0x1E4, 464, 0x1E5, 0x1E6, 468, 0x1E7, 0x1E8, 483, 0x1E9, 0x1EA, 491 };   // 491 = own Almighty label; was skill icon 72 (dark fill)
    static readonly int[] Subs = { 0, -1, 1, -1, -1, 2, -1, -1, 3, -1, -1, -1 };
    static readonly long[] LabelSites = { 0x1400E1893, 0x1400E1AB3, 0x1400E1B4C, 0x1400E1BE8, 0x1400E1CAC, 0x1400E1DE0,
                                          0x1400E2006, 0x1400E209F, 0x1400E213B, 0x1400E2205, 0x1400E2282, 0x1400E22F6 };
    static readonly byte[] LeaLabel = { 0x44, 0x8D, 0x83, 0xE4, 0x01, 0x00, 0x00 };

    public static bool Active => Mod.Cfg.AlmightyIcon && Mod.Cfg.AnalysisSubColumns && StatusStrip.SubLabelsPresent();

    public static void Start()
    {
        if (!Active) return;
        V = Marshal.AllocHGlobal(256);
        new Span<byte>((void*)V, 256).Clear();
        *(float*)(V + 8) = (float)Math.Clamp(Mod.Cfg.AnalysisScale, 0.5, 1.0);
        *(float*)(V + 12) = 12f;
        *(float*)(V + 16) = 28f - 35f;      // first step 35 -> 28 (even Slash / Strike / Pierce)
        *(float*)(V + 20) = 4f * 139f;      // pivot y = middle of labels + wells
        *(float*)(V + 164) = 2f;
        *(float*)(V + 168) = 2f;                // seam overlap (1x units), tuned live
        *(int*)(V + 172) = N;
        _ailOk = Mod.Cfg.AilmentView && AilLabelsPresent();
        for (int i = 0; i < N; i++)
        {
            ((ushort*)(V + 24))[i] = Elements[i];
            ((int*)(V + 48))[i] = Labels[i];
            ((int*)(V + 96))[i] = Subs[i];
        }
        Mod.Debug($"analysis strip: V at 0x{V:X} (k float at +8, gap +12)");
        var h = Mod.Hooks;

        Mod.Scan("48 8D 35 ?? ?? ?? ?? F3 0F 10 3D ?? ?? ?? ?? 45 0F 28 CC F3 44 0F 10 3D ?? ?? ?? ?? F3 44 0F 5C", "AnalysisTable", a =>
        {
            nint img = (nint)(a - 0x1400E17E4L);                 // image delta (sites are listed at the default image base)
            foreach (var s in LabelSites)
                if (!new ReadOnlySpan<byte>((void*)(nint)(s + img), 7).SequenceEqual(LeaLabel)) { Mod.Error($"analysis strip: label site 0x{s:X} differs, off"); return; }
            Hooks.Add(h.CreateAsmHook(new[]
            {
                "use64",
                $"mov rax, {V}",
                "lea rsi, [rax + 24]",
                "mov dword [rax], 1",
                "mov dword [rax + 4], 0",
                "inc dword [rax + 176]",
                // uniform scale about (first column x, label y) when k != 1 and the ctx is unscaled
                "mov ecx, [rax + 8]", "cmp ecx, 0x3F800000", "je nmAnNoScale",
                "cmp dword [rdi + 0x14], 0x3F800000", "jne nmAnNoScale",
                "cmp dword [rdi + 0x18], 0x3F800000", "jne nmAnNoScale",
                "mov rcx, [rdi + 0xC]", "mov [rax + 144], rcx",
                "mov rcx, [rdi + 0x14]", "mov [rax + 152], rcx",
                "mov dword [rax + 160], 1",
                "movss xmm0, xmm11", "addss xmm0, xmm0", "addss xmm0, xmm0", "movss [rdi + 0xC], xmm0",
                "mov ecx, [rax + 20]", "mov [rdi + 0x10], ecx",
                "mov ecx, [rax + 8]", "mov [rdi + 0x14], ecx", "mov [rdi + 0x18], ecx",
                "nmAnNoScale:",
            }, a, AsmHookBehaviour.DoNotExecuteOriginal).Activate());
            foreach (var s in LabelSites) Mod.WriteBytes((nint)(s + img), new byte[] { 0x44, 0x8D, 0x83, LabelBase & 0xFF, LabelBase >> 8, 0x00, 0x00 });
        });

        Mod.Scan("FF C3 48 83 C6 02 83 FB 07 0F 82", "AnalysisLoopEnd (12)", a =>
            Hooks.Add(h.CreateAsmHook(new[]
            {
                "use64",
                "inc ebx",
                "add rsi, 2",
                "push rax",
                "push rcx",
                $"mov rax, {V}",
                "mov [rax + 4], ebx",
                "cmp ebx, 1", "jne nmAnB1", "addss xmm11, [rax + 16]", "nmAnB1:",
                "cmp ebx, 3", "jne nmAnB2", "addss xmm11, [rax + 12]", "nmAnB2:",
                "cmp ebx, [rax + 172]", "jb nmAnB3",
                "mov dword [rax], 0",
                "cmp dword [rax + 160], 0", "je nmAnB3",
                "mov rcx, [rax + 144]", "mov [rdi + 0xC], rcx",
                "mov rcx, [rax + 152]", "mov [rdi + 0x14], rcx",
                "mov dword [rax + 160], 0",
                "nmAnB3:",
                "cmp ebx, [rax + 172]",
                "pop rcx",
                "pop rax",
            }, a, AsmHookBehaviour.DoNotExecuteOriginal).Activate()));

        // labels: 0x700 + column -> our sprite (bank 0xB); Almighty (72) sits ~2 units left of its box
        Mod.Scan("48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 40 48 8B F1 0F 29 74 24 30 48 8D 0D ?? ?? ?? ?? 0F 28 F3 41 8B D8 8B FA",
            "BattleDrawSprite (analysis)", a => Hooks.Add(h.CreateAsmHook(new[]
            {
                "use64",
                "cmp edx, 0xB", "jne nmAnLOut",
                // well right pieces 0x1DB: moved left by V+168 inside the Analysis loop so they overlap the seam
                "cmp r8d, 0x1DB", "jne nmAnNoSeam",
                "push rax", $"mov rax, {V}", "cmp dword [rax], 0", "je nmAnSeamPop", "subss xmm3, [rax + 168]", "nmAnSeamPop:", "pop rax",
                "jmp nmAnLOut",
                "nmAnNoSeam:",
                $"cmp r8d, {LabelBase}", "jb nmAnLOut",
                $"cmp r8d, {LabelBase + N - 1}", "ja nmAnLOut",
                "push rax",
                $"mov rax, {V}",
                $"sub r8d, {LabelBase}",
                "mov r8d, [rax + r8*4 + 48]",
                "cmp r8d, 72", "jne nmAnLPop", "addss xmm3, [rax + 164]",
                "nmAnLPop:",
                "pop rax",
                "nmAnLOut:",
            }, a, AsmHookBehaviour.ExecuteFirst).Activate()));

        Mod.Scan("48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 70 48 8B F1 0F 29 74 24 60 48 8D 0D ?? ?? ?? ?? 0F 29 7C 24 50 0F 28 F3 41 0F B7 D8",
            "AnalysisBadge", a => _badge = h.CreateHook<BadgeFn>(Badge, a).Activate());
        // Damage % under each badge (setting AffinityPercent): same read the badge uses (0x1400D3520, enemy table word ->
        // low16 %; SubAffinity / Break / Wall hooks on it apply), so number and badge always agree.
        if (Mod.Cfg.AffinityPercent)
            Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 48 8B D9 48 0F BF FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 0F B7 4B 04 48 C1 E1 04",
                "EnemyAffinityRaw (percent)", a => _rawAff = h.CreateWrapper<RawAffFn>(a, out _));
        Mod.Info($"analysis strip: {N} columns (Slash Strike Pierce | Fire Ice Water Elec Wind Earth Light Dark Almighty), scale {*(float*)(V + 8):0.##}");
    }

    // Sub index of the Analysis column being drawn (inside the panel loop only), else -1. The loop draws
    // badges through 0x1400DFEB0 and 0x1400E0020; both read 0x1400D3520, which SubAffinity swaps with this.
    public static int CurrentSub()
    {
        if (V == 0 || *(int*)V == 0) return -1;
        int c = *(int*)(V + 4);
        return c is >= 0 and < N ? ((int*)(V + 96))[c] : -1;
    }

    // Analysis column being drawn (inside the panel loop only), else -1.
    public static int CurrentColumn()
    {
        if (V == 0 || *(int*)V == 0) return -1;
        int c = *(int*)(V + 4);
        return c is >= 0 and < N ? c : -1;
    }

    // Ailment view: the first 8 columns show the ailments (elements 8-15).
    // The element table stays 0-7, the reveal data only has room for those. RawAff does the redirect.
    static readonly int[] AilLabels = { 443, 453, 457, 573, 580, 587, 591, 600 };
    static bool _ailOk, _ail, _prevBtn, _prevKey;
    static int _lastCnt, _idle;
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

    static bool AilLabelsPresent()
    {
        try
        {
            string f = Path.Combine(Mod.ModDir, "FEmulator", "PAK", "init_free.bin", "init", "camp.arc", "c_main01x2.spr");
            var d = File.ReadAllBytes(f);
            int soff = BitConverter.ToInt32(d, 0x1C), n = BitConverter.ToUInt16(d, 0x16);
            foreach (int id in AilLabels)
            {
                if (id >= n) return false;
                int o = BitConverter.ToInt32(d, soff + id * 8 + 4);
                if (System.Text.Encoding.ASCII.GetString(d, o + 4, 6) != "NM ail") return false;
            }
            return true;
        }
        catch { return false; }
    }

    // Ailment element (8..15) of the Analysis column being drawn in the ailment view, else -1.
    public static int AilmentElement()
    {
        if (!_ail || V == 0 || *(int*)V == 0) return -1;
        int c = *(int*)(V + 4);
        return c is >= 0 and < 8 ? 8 + c : -1;
    }

    // Ailment word as the badge can show it: the Ailment Immune flag (table bit 0x2000) has no badge of its own in
    // the game and the roll treats it like Null, so it is shown as Null.
    public static uint AilmentWord(uint w) => (w & 0x20000000) != 0 ? w & ~0x1E000000u | 0x01000000u : w;

    // True inside the Analysis loop while the ailment view is on.
    public static bool AilmentColumn() => _ail && V != 0 && *(int*)V != 0;

    static void SetAil(bool on)
    {
        if (on && (!SubAffinity.RawHooked || !SubKnowledge.Hooked)) { Mod.Warn("analysis ailment view: needs the sub-affinity and sub-knowledge hooks, off"); _ailOk = false; return; }
        _ail = on;
        for (int i = 0; i < N; i++)
        {
            ((int*)(V + 48))[i] = on && i < 8 ? AilLabels[i] : Labels[i];
            ((int*)(V + 96))[i] = on ? -1 : Subs[i];
        }
        *(float*)(V + 12) = on ? 0f : 12f;
        *(int*)(V + 172) = on ? 8 : N;
    }

    // Per frame (BattleSpeed frame loop): toggle while Analysis is on screen; back to affinities once it closes.
    public static void FrameTick()
    {
        if (!_ailOk || V == 0) return;
        try
        {
            int cnt = *(int*)(V + 176);
            bool shown = cnt != _lastCnt;
            _lastCnt = cnt;
            if (!shown) { if (_ail && ++_idle > 30) SetAil(false); _prevBtn = _prevKey = false; return; }
            _idle = 0;
            int bmask = Mod.Cfg.AilmentViewButton, vk = Mod.Cfg.AilmentViewKey;
            bool btn = bmask != 0 && (Pad.Held() & (uint)bmask) != 0;
            bool key = vk is > 0 and < 256 && (GetAsyncKeyState(vk) & 0x8000) != 0;
            if ((btn && !_prevBtn) || (key && !_prevKey)) { SetAil(!_ail); Mod.Debug($"analysis: ailment view {(_ail ? "on" : "off")}"); }
            _prevBtn = btn; _prevKey = key;
        }
        catch (Exception e) { Mod.Error("analysis ailment view: " + e.Message); _ailOk = false; }
    }

    static long _lastLog;
    static void Badge(nint ctx, nint stats, ushort element, float x, float y)
    {
        int sub = -1;
        try { if (*(int*)V != 0) { int c = *(int*)(V + 4); if (c is >= 0 and < N) sub = ((int*)(V + 96))[c]; } }
        catch { sub = -1; }
        if (Mod.Cfg.Debug && Environment.TickCount64 - _lastLog > 3000)
        {
            _lastLog = Environment.TickCount64;
            try { Mod.Debug($"analysis badge: el {element} sub {sub} stats 0x{stats:X} b0 0x{*(byte*)stats:X} id {*(ushort*)(stats + 4)}"); } catch { }
        }
        if (sub < 0) _badge!.OriginalFunction(ctx, stats, element, x, y);
        else SubAffinity.WithSub(sub, () => _badge!.OriginalFunction(ctx, stats, element, x, y));
        if (_rawAff != null) Percent(ctx, stats, element, x, y);
    }

    // Badge cell (1x units): digits centred under it, dark shadow first (green
    // panel: pale red / white need it).
    internal const float PctDx = 12.5f, PctDy = 16f, PctScale = 0.55f, DigitStep = 11f, Shadow = 0.7f;

    static bool _ailUpLogged;

    static void Percent(nint ctx, nint stats, ushort element, float x, float y)
    {
        try
        {
            uint a = _rawAff!(stats, (short)element);   // inside the loop: column / sub context still set
            if ((a & 0x07000000) != 0) return;            // Null / Repel / Drain: the badge says it all
            int pct = (int)(a & 0xFFFF);
            // Ailment columns (elements 8-15): the roll 0x1400D29F6 multiplies by 1.5 while the target's stats+0x1F
            // high nibble (signed 4-bit) is 1-7 = Ailment Susceptibility up (Stagnant Air). Show the same.
            if (AilmentElement() >= 8 && stats != 0)   // element stays 0..7 here, RawAff redirects the column (fix)
            {
                int n = *(byte*)(stats + 0x1F) >> 4;
                if (n >= 1 && n <= 7)
                {
                    pct = pct * 3 / 2;
                    if (!_ailUpLogged) { _ailUpLogged = true; Mod.Info($"analysis: ailment susceptibility up on target ({n} turns) -> x1.5 shown"); }
                }
            }
            DrawPercent(ctx, pct, x + PctDx, y + PctDy);
        }
        catch (Exception e) { Mod.Error("analysis percent: " + e.Message); }
    }

    // "%" value in bank 0xB digits (ids 2-11), centred on cx, top at y. Weak red, resist blue, else white.
    internal static void DrawPercent(nint ctx, int pct, float cx, float y)
    {
        pct = Math.Clamp(pct, 0, 9999);   // ailment words reach 0xFF = 1275 % (Wondrous Magus Panic)
        string t = pct.ToString();
        int rgb = pct > 100 ? 0xFF5A4A : pct < 100 ? 0x8FD8FF : 0xFFFFFF;
        float step = DigitStep * PctScale, x = cx - t.Length * step / 2f;
        float x0 = x;
        foreach (char c in t) { WeakTags.DrawScaledIn(ctx, 0xB, 2 + (c - '0'), x + Shadow, y + Shadow, PctScale, 0xFF, 0x101010); x += step; }
        x = x0;
        foreach (char c in t) { WeakTags.DrawScaledIn(ctx, 0xB, 2 + (c - '0'), x, y, PctScale, 0xFF, rgb); x += step; }
    }
}
