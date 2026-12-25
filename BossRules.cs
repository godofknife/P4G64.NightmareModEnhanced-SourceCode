// Boss battle rules: no instant kills on bosses, no All-Out Attack.
// A battle counts as a boss battle if its ENCOUNT flags have 0x2 / 0x20 / 0x200 / 0x400.
//
// Instant kill: AilmentRoll 0x1400D2840 returns 0x80000 for it, cleared if the target is an enemy.
// All-Out: G+0xC bits 16 / 17 are cleared around the command states and CanAllOutAttack (0x140047D00) returns 0.
// Changing only the state (34 -> 2) gave two extra turns, it's kept as a fallback.
// Shadow Mitsuo is the exception, breaking his shell still allows one.
//
// The broken shell (271) stays in battle hidden and keeps getting turns. Its stand up motion can't play until it's rebuilt
// (G+0x11D0 == 3), so a shell that is down hangs the battle. ClearShellDown takes care of that.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class BossRules
{
    [Function(CallingConventions.Microsoft)] public delegate uint AilmentRoll(ushort skill, nint atk, nint tgt, uint flags);

    static nint _gPtr, _encPtr;
    static IHook<AilmentRoll>? _ail;
    [Function(CallingConventions.Microsoft)] public delegate nint StateFn(nint ctx);
    static readonly List<IHook<StateFn>> _aoa = new();
    static IAsmHook? _aiTarZero;
    [Function(CallingConventions.Microsoft)] public delegate nint SetStateFn(nint ctx, int state);
    static IHook<SetStateFn>? _setState;
    [Function(CallingConventions.Microsoft)] public delegate int CanAllOutFn(nint ctx);
    static IHook<CanAllOutFn>? _canAllOut;
    static IHook<StateFn>? _shellBreak;
    static int _shell;      // 0 none, 1 the shell broke (Shadow Mitsuo not down yet), 2 he is down because of it

    public static void ResetBattle() => _shell = 0;

    static void ClearShellDown(nint ctx)
    {
        nint g = CurrentG(), u = ctx == 0 ? 0 : *(nint*)(ctx + 0x38);
        if (g == 0 || u == 0 || *(byte*)(u + 0xA2) != 1 || *(ushort*)(u + 0xA4) != 271) return;
        nint st = *(nint*)(u + 0xCF0);
        if (st == 0 || (*(uint*)(st + 0xC) & 0x100000) == 0) return;
        *(uint*)(st + 0xC) &= ~0x100000u;
        Mod.Trace("boss rules: Down cleared from Mitsuo's broken shell");
    }

    static bool ShellDown()
    {
        nint g = CurrentG();
        if (_shell == 0 || g == 0) return false;
        if (*(ushort*)(g + 0x11D0) != 0) { _shell = 0; return false; }    // he is building the shell again
        for (nint u = *(nint*)(g + 0x1D8); u != 0; u = *(nint*)(u + 0xD00))
        {
            if (*(ushort*)(u + 0xA4) != 262) continue;
            nint st = *(nint*)(u + 0xCF0);
            if (st == 0) break;
            if ((*(uint*)(st + 0xC) & 0x100000) != 0) { _shell = 2; return true; }
            if (_shell == 2) _shell = 0;        // up again
            return false;
        }
        return false;
    }

    public static void Start()
    {
        Mod.Scan("48 8B 15 ?? ?? ?? ?? 0F B7 8A 20 12 00 00 48 8B 84 CA 50 12 00 00 66 FF C1", "BattleInitWave", a =>
        {
            if (*(ushort*)(a + 0x2F) != 0x8B48 || *(byte*)(a + 0x31) != 0x05) { Mod.Error("boss rules: INIT layout differs"); return; }
            _gPtr = Mod.RipTarget(a + 3);
            _encPtr = Mod.RipTarget(a + 0x32);
        });
        // Vanilla AI_TAR_RND (0x140064F50) crash guard: if a single-target cure/support skill (e.g. Patra 0xC7 in Hand AI)
        // finds 0 valid targets ([rbp+0x168] == 0), 0x14006523C executes `div ecx` with ecx=0 (0xC0000094). Fall back to
        // self ([rbp+0x100] = rbp, count = 1) so the vanilla count==1 fast path runs safely instead of crashing.
        Mod.Scan("44 0F B7 B5 68 01 00 00 66 44 3B F6 75 0C 49 8B 07 48 89 45 48 E9 4A 02 00 00", "AiTarRnd (div0 guard)", a =>
            _aiTarZero = Mod.Hooks.CreateAsmHook(new[]
            {
                "use64",
                "cmp word [rbp + 0x168], 0",
                "jne .ok",
                "mov [rbp + 0x100], rbp",
                "mov word [rbp + 0x168], 1",
                ".ok:",
            }, a, AsmHookBehaviour.ExecuteFirst).Activate());
        if (Mod.Cfg.NoInstakillOnBosses)
            Mod.Scan("66 89 4C 24 08 53 55 56 41 54 41 57 48 81 EC 80 00 00 00 0F B7 D9 45 8B E1 48 8D 0D", "AilmentRoll",
                a => _ail = Mod.Hooks.CreateHook<AilmentRoll>(Ailment, a).Activate());
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 48 8B F9 0F B7 DA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 0F B7 47 0C", "SetState (boss rules)",
            a => _setState = Mod.Hooks.CreateHook<SetStateFn>(SetState, a).Activate());
        if (Mod.Cfg.NoAllOutInBossBattles)
        {
            void Gate(string pat, string name) => Mod.Scan(pat, name, a =>
            {
                IHook<StateFn>? h = null;
                h = Mod.Hooks.CreateHook<StateFn>(ctx => { MaskAllOut(); nint r = h!.OriginalFunction(ctx); MaskAllOut(); return r; }, a).Activate();
                _aoa.Add(h);
            });
            Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 15 ?? ?? ?? ?? 48 8B BA B8 01 00 00 48 8B 47 38 4C 8B 80 F0 0C 00 00 41 8B 40 0C 0F BA E0 13 0F 82",
                "CanAllOutAttack (no all-out)", a => _canAllOut = Mod.Hooks.CreateHook<CanAllOutFn>(CanAllOut, a).Activate());
            Mod.Scan("48 89 5C 24 10 48 89 6C 24 18 56 57 41 56 48 83 EC 60 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 44 24 50 48 8B F9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 33 ED 48 8B CF 81 48 0C 00 00 40 00 66 83 48 1C 23 66 89 A8 D0 11 00 00",
                "MitsuoShellBreak", a => _shellBreak = Mod.Hooks.CreateHook<StateFn>(ctx =>
                {
                    _shell = 1;
                    Mod.Debug("boss rules: Mitsuo's shell broke, All-Out allowed while he is down");
                    ClearShellDown(ctx);        // before the event picks the hidden shell's pose
                    return _shellBreak!.OriginalFunction(ctx);
                }, a).Activate());
            Gate("40 57 48 83 EC 60 48 8B F9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 4C 8B 0D", "CommandInit 0x140049410");
            Gate("48 89 5C 24 20 57 48 83 EC 30 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 15 ?? ?? ?? ?? 48 8B 82 E8 14 00 00", "CommandUpdate 0x140049970");
            Gate("48 89 5C 24 10 48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 30 48 8B F1 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 45 33 F6 48 8D BE 00 01 00 00", "TargetInit");
            Gate("48 89 5C 24 20 55 56 57 48 83 EC 30 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? E8 ?? ?? ?? ?? F7 05 ?? ?? ?? ?? 00 08 00 00", "TargetUpdate");
        }
    }

    static nint SetState(nint ctx, int state)
    {
        try
        {
            ShellDown();    // every state change: notices when he is up again
            if ((ushort)state == 2 && CurrentG() is var g && g != 0 && *(ushort*)(g + 0x11D0) != 3) ClearShellDown(ctx);
        }
        catch (Exception e) { Mod.Error("boss rules (shell): " + e.Message); }
        LogRefusal(ctx, (ushort)state);
        if ((ushort)state == 34 && Mod.Cfg.NoAllOutInBossBattles)
        {
            try
            {
                if (ctx != 0 && *(ushort*)(ctx + 0xC) == 1 && IsNoAllOutBattle())
                {
                    // START jumps to ctx+0x18. The scheduler normally sets it (5 party, 8 AI), a stale value crashes.
                    nint u = *(nint*)(ctx + 0x38);
                    ushort next = 8;
                    if (u != 0 && *(byte*)(u + 0xA2) == 0)
                    {
                        nint st = *(nint*)(u + 0xCF0);
                        int mode = st == 0 ? 4 : *(ushort*)(st + 2) == 1 ? 4 : *(sbyte*)(st + 0x10);
                        next = (ushort)(mode == 4 ? 5 : 8);
                    }
                    *(ushort*)(ctx + 0x18) = next;
                    state = 2;
                    Mod.Trace("boss rules: All-Out prompt replaced by a normal extra turn");
                }
            }
            catch (Exception e) { Mod.Error("boss rules (all-out turn): " + e.Message); }
        }
        return _setState!.OriginalFunction(ctx, state);
    }

    static int CanAllOut(nint ctx)
    {
        try { if (IsNoAllOutBattle()) return _answer = 0; }
        catch (Exception e) { Mod.Error("boss rules (can all-out): " + e.Message); }
        return _answer = _canAllOut!.OriginalFunction(ctx);
    }

    // A party member got One More but no All-Out Attack: END (37) goes to END HOME (38), with All-Out it goes to STANDBY.
    // The line shows what the check saw. Answer -1 = never asked, the action itself did not count as a knockdown.
    static int _answer = -1;

    static void LogRefusal(nint ctx, ushort state)
    {
        if (state == 2) _answer = -1;
        if (state != 38 || ctx == 0 || *(ushort*)(ctx + 0xC) != 37 || *(byte*)(ctx + 0x30) == 0) return;
        try
        {
            nint g = CurrentG(), me = *(nint*)(ctx + 0x38);
            if (g == 0 || me == 0 || *(byte*)(me + 0xA2) != 0) return;
            var sb = new System.Text.StringBuilder($"no All-Out: battle 0x{EncounterId():X}, rule {IsNoAllOutBattle()}, answer {_answer}, unit {*(ushort*)(me + 0xA4)} action {*(ushort*)(ctx + 0xAC)} skill 0x{*(ushort*)(ctx + 0xAE):X}");
            int n = 0;
            for (nint c = *(nint*)(g + 0x1C0); c != 0 && n < 32; c = *(nint*)(c + 0x520), n++)
            {
                nint u = *(nint*)(c + 0x38), st = u == 0 ? 0 : *(nint*)(u + 0xCF0);
                if (st == 0) continue;
                sb.Append($" [{(*(byte*)(u + 0xA2) == 1 ? "enemy" : "party")} {*(ushort*)(u + 0xA4)} use {*(uint*)(c + 0x20):X} show {*(uint*)(u + 0x9C):X} hp {*(ushort*)(st + 8)} status {*(uint*)(st + 0xC):X}]");
            }
            Mod.Trace(sb.ToString());
        }
        catch (Exception e) { Mod.Error("boss rules (all-out log): " + e.Message); }
    }

    static void MaskAllOut()
    {
        try
        {
            nint g = CurrentG();
            if (g == 0 || (*(uint*)(g + 0xC) & 0x30000) == 0 || !IsNoAllOutBattle()) return;
            *(uint*)(g + 0xC) &= ~0x30000u;
        }
        catch (Exception e) { Mod.Error("boss rules (all-out): " + e.Message); }
    }

    // Battle global G, 0 outside battle.
    public static nint CurrentG() => _gPtr == 0 ? 0 : *(nint*)_gPtr;

    // Flags of the running encounter, or -1 outside battle.
    public static int EncounterFlags()
    {
        if (_gPtr == 0 || _encPtr == 0) return -1;
        nint g = *(nint*)_gPtr, enc = *(nint*)_encPtr;
        if (g == 0 || enc == 0) return -1;
        nint wave = *(nint*)(g + 0x1218);
        if (wave == 0) return -1;
        ushort id = *(ushort*)(wave + 0x10);
        if (id >= 944) return -1;
        return *(ushort*)(enc + id * 0x18);
    }

    // Running encounter id, or -1 outside battle.
    public static int EncounterId()
    {
        if (_gPtr == 0) return -1;
        nint g = *(nint*)_gPtr;
        if (g == 0) return -1;
        nint wave = *(nint*)(g + 0x1218);
        return wave == 0 ? -1 : *(ushort*)(wave + 0x10);
    }

    // True when the unit is one of the 5 starting enemies of the running encounter.
    public static bool StartsInEncounter(ushort unit)
    {
        int id = EncounterId();
        nint enc = _encPtr == 0 ? 0 : *(nint*)_encPtr;
        if (id < 0 || id >= 944 || enc == 0) return false;
        ushort* list = (ushort*)(enc + id * 0x18 + 8);
        for (int i = 0; i < 5; i++) if (list[i] == unit) return true;
        return false;
    }

    // Mini-bosses too. Ids from the mod's battle\boss\eXXX.bin files (setting NoAllOutEncounters).
    // Only the All-Out rule uses the list; the instant-kill block keeps IsBossBattle (verified, unchanged).
    static HashSet<int>? _noAllOut;
    static bool IsNoAllOutBattle()
    {
        int id = EncounterId();
        if (id == 0x206) return !ShellDown();   // Shadow Mitsuo: only boss with an All-Out Attack, after his shell broke
        if (IsBossBattle()) return true;
        _noAllOut ??= new HashSet<int>(Mod.Cfg.NoAllOutEncounters
            .Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => int.TryParse(s.Trim().TrimStart('e', 'E'), System.Globalization.NumberStyles.HexNumber, null, out int v) ? v : -1));
        return id >= 0 && _noAllOut.Contains(id);
    }

    public static bool IsBossBattle()
    {
        int f = EncounterFlags();
        return f > 0 && (f & 0x8000) == 0 && (f & 0x0622) != 0;
    }

    static uint Ailment(ushort skill, nint atk, nint tgt, uint flags)
    {
        uint r = _ail!.OriginalFunction(skill, atk, tgt, flags);
        if ((r & 0x80000) == 0 || tgt == 0) return r;
        try
        {
            if ((*(byte*)tgt & 4) != 0 && IsBossBattle())
            {
                Mod.Debug($"instant kill blocked, skill 0x{skill:X}, encounter flags 0x{EncounterFlags():X}");
                r &= ~0x80000u;
            }
        }
        catch (Exception e) { Mod.Error("boss rules: " + e.Message); }
        return r;
    }
}
