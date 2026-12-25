// WEAK badge on skills that hit a known weakness of an enemy in battle.
// Skill rows: 0x1400E57F6 / 0x1400E5BFF.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class WeakTags
{
    [Function(CallingConventions.Microsoft)] public delegate void DrawFn(nint ctx, int bank, int id, float x, float y, int r, int g, int b, int a);
    [Function(CallingConventions.Microsoft)] public delegate int KnownFn(ushort enemy, ushort element);
    [Function(CallingConventions.Microsoft)] public delegate short ElemFn(nint atk, ushort skill);
    [Function(CallingConventions.Microsoft)] public delegate uint AffFn(nint stats, short element);

    public const int Bank = 0xB, Weak = 0x1ED, Resist = 0x1EE, Null = 0x1EF, Repel = 0x1F0, Drain = 0x1EC, Unknown = 0x1F3;
    // row badge
    const float RowScale = 1.1f, RowDx = 148f - 20f * RowScale, RowDy = 16.45f - 17f * RowScale + 3.5f;
    // battle item row: x+0 bottle (16 tall), x+180 'x', x+203 qty -> Weak badge right beside qty, clear of scrollbar
    const float ItemWeakScale = 0.95f, ItemWeakDx = 219f, ItemWeakDy = 8.5f - 8.5f * ItemWeakScale;
    // target cursor badge, centered on the ring
    const float TgtScale = 1.8f, TgtDx = -10f * TgtScale + 3f, TgtDy = -8.5f * TgtScale + 2.5f;
    const float TgtUnkScale = 1.65f, TgtUnkDx = -8f * TgtUnkScale + 3f, TgtUnkDy = -7.5f * TgtUnkScale + 2.5f;

    static DrawFn? _draw;
    static KnownFn? _known;
    static ElemFn? _elem;
    static AffFn? _aff;
    static readonly List<IAsmHook> _hooks = new();
    static nint _ring;                   // last target-ring draws: +0 x,y of bank 9 id 127, +8 x,y of id 33 (1x units)
    static long _lastLog;

    public static void Start()
    {
        if (!Mod.Cfg.WeakTags) return;
        Mod.Scan("48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 40 48 8B F1 0F 29 74 24 30 48 8D 0D ?? ?? ?? ?? 0F 28 F3 41 8B D8 8B FA",
            "BattleDrawSprite (tags)", a => _draw = Mod.Hooks.CreateWrapper<DrawFn>(a, out _));
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 0F B7 D9 0F B7 FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? B9 04 40 00 00",
            "AnalysisKnown", a => _known = Mod.Hooks.CreateWrapper<KnownFn>(a, out _));
        Mod.Scan("48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 41 54 41 55 41 56 41 57 48 83 EC 40 48 8B F1 0F 29 74 24 30 48 8D 0D ?? ?? ?? ?? 41 0F B7 D9 45 0F B7 F8 4C 8B E2",
            "HitRoll (tags)", a =>
            {
                if (*(byte*)(a + 0x86) != 0xE8) { Mod.Error("weak tags: element call differs, off"); return; }
                _elem = Mod.Hooks.CreateWrapper<ElemFn>(Mod.RipTarget(a + 0x87), out _);
            });
        // wrapper at the getter's entry: runs through the SubAffinity / SkillRules hooks like a game call
        Mod.Scan("48 89 5C 24 18 55 57 41 54 41 56 41 57 48 83 EC 20 48 8B F9 44 0F BF F2 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 45 33 FF 41 8B EE",
            "AffinityGetter (tags)", a => _aff = Mod.Hooks.CreateWrapper<AffFn>(a, out _));

        _ring = System.Runtime.InteropServices.Marshal.AllocHGlobal(16);
        Mod.Scan("48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 40 48 8B F1 0F 29 74 24 30 48 8D 0D ?? ?? ?? ?? 0F 28 F3 41 8B D8 8B FA",
            "BattleDrawSprite (ring)", a => _hooks.Add(Mod.Hooks.CreateAsmHook(new[]
            {
                "use64",
                "cmp edx, 9", "jne nmRingOut",
                "push rax", "push rcx",
                $"mov rax, {_ring}",
                "cmp r8d, 127", "je nmRing0",
                "cmp r8d, 33", "jne nmRingPop",
                "add rax, 8",
                "nmRing0:",
                "movss [rax], xmm3",
                "mov ecx, [rsp + 0x38]",
                "mov [rax + 4], ecx",
                "nmRingPop:",
                "pop rcx", "pop rax",
                "nmRingOut:",
            }, a, AsmHookBehaviour.ExecuteFirst).Activate()));
        nint tcb = (nint)(delegate* unmanaged<nint, nint, nint, void>)&Target;
        // target cursor draw piece (0x1400EF6D9..): rbp -> cursor screen position {x, y} (1x units), r14 = targeted
        // unit, r15 = battle 2D ctx; both cursor paths meet at "mov r15, [rsp+0xB0]" (sig + 0xF)
        Mod.Scan("F3 0F 11 44 24 20 E8 ?? ?? ?? ?? 0F B7 46 14 4C 8B BC 24 B0 00 00 00 48 8B B4 24 E8 00 00 00 A8 02", "TargetCursor",
            a => _hooks.Add(Mod.Hooks.CreateAsmHook(new[]
            {
                "use64",
                "push rax", "push rcx", "push rdx", "push r8", "push r9", "push r10", "push r11",
                "sub rsp, 0x98",
                "movdqu [rsp + 0x30], xmm0", "movdqu [rsp + 0x40], xmm1", "movdqu [rsp + 0x50], xmm2",
                "movdqu [rsp + 0x60], xmm3", "movdqu [rsp + 0x70], xmm4", "movdqu [rsp + 0x80], xmm5",
                "mov rcx, r15", "mov rdx, r14", "mov r8, rbp",
                $"mov rax, {tcb}", "call rax",
                "movdqu xmm0, [rsp + 0x30]", "movdqu xmm1, [rsp + 0x40]", "movdqu xmm2, [rsp + 0x50]",
                "movdqu xmm3, [rsp + 0x60]", "movdqu xmm4, [rsp + 0x70]", "movdqu xmm5, [rsp + 0x80]",
                "add rsp, 0x98",
                "pop r11", "pop r10", "pop r9", "pop r8", "pop rdx", "pop rcx", "pop rax",
            }, a + 0xF, AsmHookBehaviour.ExecuteFirst).Activate()));

        nint cb = (nint)(delegate* unmanaged<nint, int, float, float, int, void>)&Row;
        Mod.Scan("41 B8 2E 01 00 00 E8 ?? ?? ?? ?? 83 BC 24 10 01 00 00 00 44 0F 28 54 24 70", "SkillRowA",
            a => _hooks.Add(Mod.Hooks.CreateAsmHook(Stub(cb, "r12d", "sil"), a + 11, AsmHookBehaviour.ExecuteFirst).Activate()));
        Mod.Scan("41 B8 2E 01 00 00 E8 ?? ?? ?? ?? 83 BC 24 10 01 00 00 00 F3 41 0F 58 F0", "SkillRowB",
            a => _hooks.Add(Mod.Hooks.CreateAsmHook(Stub(cb, "r14d", "bpl"), a + 11, AsmHookBehaviour.ExecuteFirst).Activate()));

        nint icb = (nint)(delegate* unmanaged<nint, int, float, float, int, void>)&ItemRow;
        Mod.Scan("40 88 74 24 20 E8 ?? ?? ?? ?? 66 83 7D 00 02 74 09", "ItemRowA (tags)",
            a => _hooks.Add(Mod.Hooks.CreateAsmHook(ItemStub(icb, "rdi", "r15b"), a + 10, AsmHookBehaviour.ExecuteFirst).Activate()));
        Mod.Scan("40 88 6C 24 20 E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? F3 44 0F 58 05", "ItemRowB (tags)",
            a => _hooks.Add(Mod.Hooks.CreateAsmHook(ItemStub(icb, "rsi", "r15b"), a + 10, AsmHookBehaviour.ExecuteFirst).Activate()));
    }

    static string[] ItemStub(nint cb, string ctxReg, string alpha) => new[]
    {
        "use64",
        "push rax", "push rcx", "push rdx", "push r8", "push r9", "push r10", "push r11",
        "sub rsp, 0x98",
        "movdqu [rsp + 0x30], xmm0", "movdqu [rsp + 0x40], xmm1", "movdqu [rsp + 0x50], xmm2",
        "movdqu [rsp + 0x60], xmm3", "movdqu [rsp + 0x70], xmm4", "movdqu [rsp + 0x80], xmm5",
        $"movzx eax, {alpha}",
        "mov [rsp + 0x20], rax",
        "movzx edx, r14w",
        $"mov rcx, {ctxReg}",
        "movaps xmm2, xmm9",
        "movaps xmm3, xmm8",
        $"mov rax, {cb}",
        "call rax",
        "movdqu xmm0, [rsp + 0x30]", "movdqu xmm1, [rsp + 0x40]", "movdqu xmm2, [rsp + 0x50]",
        "movdqu xmm3, [rsp + 0x60]", "movdqu xmm4, [rsp + 0x70]", "movdqu xmm5, [rsp + 0x80]",
        "add rsp, 0x98",
        "pop r11", "pop r10", "pop r9", "pop r8", "pop rdx", "pop rcx", "pop rax",
    };

    // Calls cb(r15 ctx, skill, x xmm7, y xmm6, alpha) keeping every volatile register.
    static string[] Stub(nint cb, string skill, string alpha) => new[]
    {
        "use64",
        "push rax", "push rcx", "push rdx", "push r8", "push r9", "push r10", "push r11",
        "sub rsp, 0x98",                                   // 7 pushes + 0x98 = 0xD0 (16-byte aligned)
        "movdqu [rsp + 0x30], xmm0", "movdqu [rsp + 0x40], xmm1", "movdqu [rsp + 0x50], xmm2",
        "movdqu [rsp + 0x60], xmm3", "movdqu [rsp + 0x70], xmm4", "movdqu [rsp + 0x80], xmm5",
        $"movzx eax, {alpha}",
        "mov [rsp + 0x20], rax",
        $"mov edx, {skill}",
        "movzx edx, dx",
        "mov rcx, r15",
        "movaps xmm2, xmm7",
        "movaps xmm3, xmm6",
        $"mov rax, {cb}",
        "call rax",
        "movdqu xmm0, [rsp + 0x30]", "movdqu xmm1, [rsp + 0x40]", "movdqu xmm2, [rsp + 0x50]",
        "movdqu xmm3, [rsp + 0x60]", "movdqu xmm4, [rsp + 0x70]", "movdqu xmm5, [rsp + 0x80]",
        "add rsp, 0x98",
        "pop r11", "pop r10", "pop r9", "pop r8", "pop rdx", "pop rcx", "pop rax",
    };

    public static bool CanDraw => _draw != null;
    internal static bool Ready => _draw != null && _known != null && _elem != null && _aff != null;

    // Sprite from bank 0xB at 1x position (x, y) = top-left, drawn at scale s.
    public static void DrawScaled(nint ctx, int id, float x, float y, float s, int alpha) => DrawScaled(ctx, Bank, id, x, y, s, s, alpha, 0xFFFFFF);

    // Sprite bank/id with its top-left at 1x (x, y), scaled sx / sy about that corner.
    public static void DrawScaled(nint ctx, int bank, int id, float x, float y, float s, float t, int alpha, int rgb)
    {
        int r = (rgb >> 16) & 0xFF, gr = (rgb >> 8) & 0xFF, b = rgb & 0xFF;
        if (_draw == null) return;
        float* f = (float*)ctx;
        float sx = f[5], sy = f[6];                               // +0x14, +0x18
        if (sx != 1f || sy != 1f || s == 0f || t == 0f) { _draw(ctx, bank, id, x, y, r, gr, b, alpha); return; }
        // want screen = origin + 2*pos; scaled path gives (1-s)*pivot*0.5 + origin + s*2*pos'
        float px = (2 * x - (1 - s) * f[3] * 0.5f) / (2 * s);      // pivot +0xC
        float py = (2 * y - (1 - t) * f[4] * 0.5f) / (2 * t);      // pivot +0x10
        f[5] = s; f[6] = t;
        try { _draw(ctx, bank, id, px, py, r, gr, b, alpha); }
        finally { f[5] = sx; f[6] = sy; }
    }

    // Like DrawScaled, but also inside a ctx that is already scaled (S): draws at S*s about the same pivot,
    // top-left where the ctx would put (x, y).
    public static void DrawScaledIn(nint ctx, int bank, int id, float x, float y, float s, int alpha, int rgb)
    {
        if (_draw == null || s <= 0f) return;
        float* f = (float*)ctx;
        float sx = f[5], sy = f[6];
        if (sx == 1f && sy == 1f) { DrawScaled(ctx, bank, id, x, y, s, s, alpha, rgb); return; }
        float nx = sx * s, ny = sy * s;
        // screen = (1-S)*P*0.5 + O + S*2*pos  ->  same screen with S' = S*s: pos' = (2*S*pos + (S'-S)*P*0.5) / (2*S')
        float px = (2 * sx * x + (nx - sx) * f[3] * 0.5f) / (2 * nx);
        float py = (2 * sy * y + (ny - sy) * f[4] * 0.5f) / (2 * ny);
        f[5] = nx; f[6] = ny;
        try { _draw(ctx, bank, id, px, py, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF, alpha); }
        finally { f[5] = sx; f[6] = sy; }
    }

    static nint Stats(nint c) { nint u = *(nint*)(c + 0x38); return u == 0 ? 0 : *(nint*)(u + 0xCF0); }

    // Element of skill for the current actor (queue head), -1 when it has none (support, passive).
    public static int Element(nint g, ushort skill)
    {
        // Not >= 0x1D8 (vanilla table): that gives no tag for any new skill (ids 640-1023, SKILL.TBL grown to 1024)
        if (skill == 0 || skill >= 0x400) return -1;
        nint head = *(nint*)(g + 0x398);
        return ElementOf(head == 0 ? 0 : Stats(head), skill);
    }

    // Element of skill used by the unit with stats st, -1 when it has none.
    static int ElementOf(nint st, ushort skill)
    {
        if (st == 0 || skill == 0 || skill >= 0x400) return -1;
        int el = _elem!(st, skill);
        return el is >= 0 and <= 7 ? el : -1;
    }

    // True when skill, used by the unit with stats st, hits a known weakness of a living enemy.
    static bool HitsWeak(nint g, nint st, ushort skill)
    {
        int el = ElementOf(st, skill);
        if (el < 0) return false;
        int sub = SubAffinity.SubOfSkill(skill);
        foreach (var (est, uid) in LivingEnemies(g))
            if ((KnownAffinity(est, uid, el, sub) & (1u << 27)) != 0) return true;
        return false;
    }

    // True when one of the 8 skills of the party unit's Persona hits a known weakness of a living enemy.
    public static bool HasWeakSkill(nint g, nint st)
    {
        if (!Ready || g == 0 || st == 0) return false;
        nint p = SubAffinity.PersonaOf(st);
        if (p == 0) return false;
        for (int i = 0; i < 8; i++)
        {
            ushort id = ((ushort*)(p + 0xC))[i];
            if (id != 0 && HitsWeak(g, st, id)) return true;
        }
        return false;
    }

    // Persona status skill box (SkillIcons hook): 1 = draw the Weak badge on this skill. Battle only; the
    // skill is checked for the current actor (the protagonist in the battle Persona menu).
    [UnmanagedCallersOnly]
    internal static int StatusRow(int skill)
    {
        try
        {
            if (!Ready) return 0;
            // The same status page is drawn on the after-battle level-up / new-skill screens, while G is still set but
            // the dead enemies' units are freed: reading them closed the game. Only while the actor's COMMAND
            // update is running (battle Persona menu) are the ctx list and its units safe to read.
            if (Environment.TickCount64 - BatonPass.LastCommandTick > 250) return 0;
            nint g = BossRules.CurrentG();
            nint head = g == 0 ? 0 : *(nint*)(g + 0x398);
            if (head == 0 || head != BatonPass.LastCommandCtx) return 0;
            return HitsWeak(g, Stats(head), (ushort)skill) ? 1 : 0;
        }
        catch (Exception e) { Mod.Error("weak tags (status): " + e.Message); return 0; }
    }

    // Affinity bits of an enemy for skill (sub word for sub skills), 0 when not known yet.
    // Knowledge bits track permanent unit+0xA4 while _aff reads live stats+4 (may change via AI_CHANGE_AFFINITY_SET).
    public static uint KnownAffinity(nint enemyStats, ushort unitId, int el, int sub)
    {
        if (!SubKnowledge.KnownSub(unitId, el, sub, _known!(unitId, (ushort)el))) return 0;
        return SubAffinity.Query(enemyStats, (short)el, sub, (st, e) => _aff!(st, e));
    }

    static readonly List<(nint Stats, ushort UnitId)> _enemies = new();

    // Stats and permanent unit IDs of living enemies (reused list).
    public static List<(nint Stats, ushort UnitId)> LivingEnemies(nint g)
    {
        _enemies.Clear();
        int n = 0;
        for (nint c = *(nint*)(g + 0x1C0); c != 0 && n < 32; c = *(nint*)(c + 0x520), n++)
        {
            nint u = *(nint*)(c + 0x38);
            if (u == 0 || *(byte*)(u + 0xA2) == 0) continue;            // party side
            if ((*(uint*)(c + 0x20) & 9) != 9) continue;                // active unit
            nint st = *(nint*)(u + 0xCF0);
            if (st == 0 || (*(byte*)st & 4) == 0 || *(ushort*)(st + 8) == 0) continue;
            _enemies.Add((st, *(ushort*)(u + 0xA4)));
        }
        return _enemies;
    }

    [UnmanagedCallersOnly]
    static void Row(nint ctx, int skill, float x, float y, int alpha)
    {
        try
        {
            if (!Ready || ctx == 0) return;
            nint g = BossRules.CurrentG();
            if (g == 0) return;
            nint head = *(nint*)(g + 0x398);
            if (head != 0 && HitsWeak(g, Stats(head), (ushort)skill))
                DrawScaled(ctx, Weak, x + RowDx, y + RowDy, RowScale, alpha);
        }
        catch (Exception e) { Mod.Error("weak tags: " + e.Message); }
    }

    [UnmanagedCallersOnly]
    static void ItemRow(nint ctx, int itemId, float x, float y, int alpha)
    {
        try
        {
            if (!Ready || ctx == 0) return;
            ushort skill = ItemSort.SkillOf(itemId);
            if (skill == 0) return;
            nint g = BossRules.CurrentG();
            if (g == 0) return;
            nint head = *(nint*)(g + 0x398);
            if (head != 0 && HitsWeak(g, Stats(head), skill))
                DrawScaled(ctx, Weak, x + ItemWeakDx, y + ItemWeakDy, ItemWeakScale, alpha);
        }
        catch (Exception e) { Mod.Error("weak tags (item): " + e.Message); }
    }

    // Badge sprite for affinity bits, game strip order (Repel, Weak, Resist, Null, Drain); 0 = none.
    public static int BadgeOf(uint aff) =>
        (aff & (1u << 25)) != 0 ? Repel : (aff & (1u << 27)) != 0 ? Weak : (aff & (1u << 28)) != 0 ? Resist :
        (aff & (1u << 24)) != 0 ? Null : (aff & (1u << 26)) != 0 ? Drain : 0;

    [DllImport("kernel32.dll")] static extern bool IsBadReadPtr(nint p, nuint n);

    // True when unit is the unit of one of the battle's action ctxs (no blind dereference of a register).
    static bool IsBattleUnit(nint g, nint unit)
    {
        int n = 0;
        for (nint c = *(nint*)(g + 0x1C0); c != 0 && n < 32; c = *(nint*)(c + 0x520), n++)
            if (*(nint*)(c + 0x38) == unit) return true;
        return false;
    }

    // Reading r14 / rbp blindly closes the game (fail-fast in coreclr =
    // access violation inside this callback) as soon as the target cursor came up. r14 / rbp are now checked first.
    [UnmanagedCallersOnly]
    static void Target(nint ctx, nint unit, nint pos)
    {
        try
        {
            if (!Ready || ctx == 0 || unit == 0 || pos == 0) return;
            nint g = BossRules.CurrentG();
            if (g == 0 || !IsBattleUnit(g, unit) || IsBadReadPtr(pos, 8)) return;
            nint head = *(nint*)(g + 0x398);
            if (head == 0 || *(ushort*)(head + 0xC) != 6) return;          // actor in TARGET
            nint st = *(nint*)(unit + 0xCF0);
            if (st == 0 || (*(byte*)st & 4) == 0) return;                  // enemies only
            int el, sub = -1;
            if (*(ushort*)(head + 0xAC) == 1) { el = 0; sub = SubAffinity.BasicSub(Stats(head)); }   // normal attack = Phys (or the member's Slash / Pierce)
            else
            {
                ushort skill = *(ushort*)(head + 0xAE);
                el = Element(g, skill);
                sub = SubAffinity.SubOfSkill(skill);
            }
            if (el < 0) return;
            ushort uid = *(ushort*)(unit + 0xA4);
            float x = *(float*)pos, y = *(float*)(pos + 4);
            if (!SubKnowledge.KnownSub(uid, el, sub, _known!(uid, (ushort)el)))
            {
                DrawScaled(ctx, Bank, Unknown, x + TgtUnkDx + 1.2f, y + TgtUnkDy + 1.2f, TgtUnkScale, TgtUnkScale, 0xD0, 0x101010);
                DrawScaled(ctx, Bank, Unknown, x + TgtUnkDx, y + TgtUnkDy, TgtUnkScale, TgtUnkScale, 0xFF, 0xFFE870);
                return;
            }
            int id = BadgeOf(SubAffinity.Query(st, (short)el, sub, (s, e) => _aff!(s, e)));
            if (id == 0) return;
            if (Mod.Cfg.Debug && Environment.TickCount64 - _lastLog > 1500)
            {
                _lastLog = Environment.TickCount64;
                float* f = (float*)ctx, r = (float*)_ring;
                Mod.Debug($"target badge: pos {x:0.#},{y:0.#} ring127 {r[0]:0.#},{r[1]:0.#} ring33 {r[2]:0.#},{r[3]:0.#} ctx {f[1]:0.##} {f[2]:0.##} {f[3]:0.##} {f[4]:0.##} {f[5]:0.###} {f[6]:0.###}");
            }
            DrawScaled(ctx, id, x + TgtDx, y + TgtDy, TgtScale, 0xFF);
        }
        catch (Exception e) { Mod.Error("weak tags (target): " + e.Message); }
    }
}
