// Retry a lost battle from turn 1 with the HP / SP / items you had going in.
//
// Battle states (0x140A303F0): 5 UNIT_CREATE, 7 START, 8 ACTION, 9 REVIVAL_MES, 10 REVIVAL, 14 LOSE, 15 FADE_OUT, 16 END.
// A loss is sent to REVIVAL_MES for the Yes / No box. Yes lets the battle run through LOSE and FADE_OUT as usual,
// then END returns to UNIT_CREATE instead of closing the battle. The field never finds out it was lost.
// G, the party table and the item counts are saved at the first UNIT_CREATE and written back.
// No on the retry box brings up the Moon Tsukubame box if you own one.
//
// G+0x10F0..0x118F (boss file and motions) must not be restored or bosses lose their animations.
// Izanami -> Izanami-no-Okami is a single battle, so a loss in the second form restarts in the second form.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class BattleRetry
{
    [Function(CallingConventions.Microsoft)] public delegate nint Start(nint request);
    [Function(CallingConventions.Microsoft)] public delegate int StateUpdate(nint state);
    [Function(CallingConventions.Microsoft)] public delegate void StateInit(nint state);
    [Function(CallingConventions.Microsoft)] public delegate void FreeFn(nint p);

    const int GSize = 0x1670, PartySize = 10 * 0x84, ItemSize = 0xA00;
    const int CtxLo = 0x458, CtxHi = 0x480;               // battle state ctx inside G: never restored
    const int EncPtr = 0x1218, EncIndex = 0x1220, Units = 0x1C0, EndAlloc = 0x15F8;
    const int StRevivalMes = 9, StRevival = 10, StLose = 14, StAction = 8, StUnitCreate = 5;
    static readonly byte[] SafetyTest = { 0xF7, 0x80, 0x00, 0x02, 0x00, 0x00, 0x00, 0x20, 0x00, 0x00 }; // test [rax+0x200], 0x2000
    const int TsukubameId = 0x31E;

    static IHook<Start>? _start;
    static IHook<StateUpdate>? _action, _revMes, _end;
    static IHook<StateInit>? _unitCreate, _startInit;
    static FreeFn? _endFree;
    [Function(CallingConventions.Microsoft)] public delegate nint StatInit(nint stats, byte enemy, ushort id);
    static StatInit? _statInit;
    const int Transformed = 0x11DC, SecondFormFlag = 5631, Izanami = 267, IzanamiNoOkami = 270;

    static bool SecondForm(nint g) => _statInit != null && BossRules.EncounterId() == 0x20B && *(int*)(g + Transformed) != 0;

    static void StartSecondForm(nint g)
    {
        nint slots = *(nint*)(*(nint*)(g + EncPtr) + 8);
        for (int i = 0; i < EncSlots; i++)
        {
            nint s = slots + i * EncSlotSize;
            if (*(ushort*)(s + 2) != Izanami) continue;
            _statInit!(s, 1, IzanamiNoOkami);
            *(int*)(g + Transformed) = 1;
            if (_flags != null && *_flags != null) (*_flags)[SecondFormFlag / 8] |= 1 << SecondFormFlag % 8;
            Mod.Trace($"Battle retry: second form kept (unit {*(ushort*)(s + 2)}, HP {*(ushort*)(s + 8)})");
            return;
        }
        Mod.Warn("Battle retry: Izanami's slot not found, first form again");
    }
    // Flags reset on a retry: 5568-5631 (the game's battle flags) and the ones our boss AI uses.
    // Don't add 810, dungeon.flow uses it for a door.
    static byte** _flags;
    static readonly int[] AiFlags = { 800, 801, 802, 803, 804, 805, 806, 807, 808, 809, 811, 812, 813, 815, 816, 820,
        900, 901, 1300, 1301, 1302, 1303, 1304, 1305, 1306, 1307, 1308, 1309, 1310, 1311, 1312, 1313, 1314, 1315, 1316,
        1317, 1318, 1319, 1403, 1405, 1406, 1713, 1801, 1802, 1805, 1806 };
    static readonly bool[] _aiSnap = new bool[AiFlags.Length];
    static readonly byte[] _battleSnap = new byte[64 / 8];     // flags 5568-5631 = bytes 696..703
    const int BattleFlagByte = 5568 / 8;
    static void CopyFlags(bool restore)
    {
        if (_flags == null || *_flags == null) return;
        byte* f = *_flags;
        var live = new Span<byte>(f + BattleFlagByte, _battleSnap.Length);
        if (restore) _battleSnap.CopyTo(live); else live.CopyTo(_battleSnap);
        for (int i = 0; i < AiFlags.Length; i++)
        {
            byte* b = f + AiFlags[i] / 8; byte m = (byte)(1 << (AiFlags[i] % 8));
            if (!restore) _aiSnap[i] = (*b & m) != 0;
            else if (_aiSnap[i]) *b |= m; else *b &= (byte)~m;
        }
    }
    const int BossLo = 0x10F0, BossHi = 0x1190;   // boss file + motion slots: RestoreG leaves them as they are
    static IAsmHook? _asm, _msgAsm;
    static int* _msgFlag;                   // != 0: REVIVAL_MES shows the retry text (message 2), 0: the item text (1)
    static int* _flag;                      // 1 while a restart is pending: END init keeps the message process
    static nint* _fade;
    static bool _fadeIn;                    // restarted, screen still to be faded back in

    // The game's fade-in (RESULT init): only from the held state 3; LOSE's 30-frame fade-out may still be running.
    static void TryFadeIn()
    {
        if (!_fadeIn || _fade == null || *_fade == 0) return;
        nint f = *_fade;
        if (*(int*)(f + 4) != 3) return;
        *(uint*)f &= ~1u;
        *(int*)(f + 8) = 1;
        *(int*)(f + 0xC) = 20;
        *(float*)(f + 0x10) = 20f;
        *(int*)(f + 4) = 4;
        _fadeIn = false;
        Mod.Trace("Battle retry: fading back in");
    }
    static nint* _g, _party, _items;
    static readonly byte[] _gSnap = new byte[GSize], _partySnap = new byte[PartySize], _itemSnap = new byte[ItemSize];
    static bool _armed, _valid, _declined, _pending, _msgPatched;
    static int _refusals;                   // retry prompts refused in this loss (1 -> Tsukubame / LOSE)
    static bool _tsuku;                     // the prompt now on screen is the Tsukubame one
    static int _retries;
    // Losing hides the party HUD (+0x54E0 bit 0) and nothing turns it back on.
    const int HudFlags = 0x54E0;
    static uint _hudSnap;
    static bool _hudRestore;
    static nint HudCtx(nint g)
    {
        nint p = g == 0 ? 0 : *(nint*)(g + 0x14E8);
        return p == 0 ? 0 : *(nint*)(p + 0x48);
    }
    static void RestoreHud()
    {
        nint c = HudCtx(G);
        if (c == 0) return;
        uint before = *(uint*)(c + HudFlags);
        *(uint*)(c + HudFlags) = (before & ~3u) | (_hudSnap & 3u);
        if (before != *(uint*)(c + HudFlags)) Mod.Trace($"Battle retry: HUD flags 0x{before:X} -> 0x{*(uint*)(c + HudFlags):X}");
    }

    public static void Init()
    {
        if (!Mod.Cfg.BattleRetry) return;
        var h = Mod.Hooks;
        Mod.Scan("48 8B 15 ?? ?? ?? ?? 48 89 9A E8 14 00 00", "BattleGlobal", a => _g = (nint*)Mod.RipTarget(a + 3));
        Mod.Scan("4C 8B 1D ?? ?? ?? ?? BB C0 15 00 00 66 90", "ScriptFlags", a => _flags = (byte**)Mod.RipTarget(a + 3));
        Mod.Scan("4C 8B 0D ?? ?? ?? ?? 44 0F B7 C7 0F 1F 40 00", "PartyTable", a => _party = (nint*)Mod.RipTarget(a + 3));
        Mod.Scan("40 53 48 83 EC 20 48 0F BF D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 0F B6 04 03 48 83 C4 20 5B C3", "ItemCounts",
            a => _items = (nint*)Mod.RipTarget(a + 25));
        Mod.Scan("48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 40 48 8B E9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 45 33 F6 44 89 B0 F4 01 00 00",
            "BattleStart", a => _start = h.CreateHook<Start>(StartHook, a).Activate());
        Mod.Scan("48 8B C4 41 57 48 83 EC 60 48 89 58 08 48 8D 0D ?? ?? ?? ?? 48 89 68 10 48 89 70 18 48 89 78 F0 4C 89 70 D8 E8 ?? ?? ?? ?? 48 8B 0D ?? ?? ?? ?? 33 ED 44 8B F5 F7 41 0C 00 00 00 20",
            "BattleUnitCreateInit", a => _unitCreate = h.CreateHook<StateInit>(UnitCreateHook, a).Activate());
        Mod.Scan("48 83 EC 28 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 83 B8 C0 01 00 00 00 74 07 33 C0 48 83 C4 28 C3 48 8B 88 F8 15 00 00 48 85 C9 74 17 E8",
            "BattleEndUpdate", a =>
            {
                _endFree = h.CreateWrapper<FreeFn>(Mod.RipTarget(a + 0x35), out _);
                _end = h.CreateHook<StateUpdate>(EndHook, a).Activate();
            });
        Mod.Scan("44 0F B7 C6 B2 01 48 8B CB E8 ?? ?? ?? ?? 66 FF 47 02 48 8B C3", "EnemyStatInit", a =>
            _statInit = h.CreateWrapper<StatInit>(Mod.RipTarget(a + 10), out _));
        // END init kills the battle message process (made by battle start, before the snapshot) and zeroes G+0x14E8;
        // a restarted battle needs it, so while a restart is pending the kill is skipped ("mov rbx,[rdx+0x14E8]" -> 0,
        // the next "test rbx,rbx; je" then jumps past the kill and the store).
        Mod.Scan("48 8B 9A E8 14 00 00 48 8B 7C 24 60 48 85 DB 74", "BattleEndInitMsgKill", a =>
        {
            _flag = (int*)System.Runtime.InteropServices.Marshal.AllocHGlobal(8);
            *_flag = 0;
            _asm = h.CreateAsmHook(new[]
            {
                "use64",
                "mov rbx, [rdx + 0x14E8]",
                $"mov rax, {(nint)_flag}",
                "cmp dword [rax], 0",
                "je @f",
                "xor ebx, ebx",
                "@@:",
            }, a, Reloaded.Hooks.Definitions.Enums.AsmHookBehaviour.DoNotExecuteOriginal).Activate();
        });
        // Screen fade object *(0x1451EDF58): +0 flags, +4 state (0 idle, 1 start fade-out, 3 held, 4 start fade-in), +8 mode,
        // +0xC frames, +0x10 frames as float. LOSE fades out to white; RESULT init (here) is the game's own fade-in.
        Mod.Scan("48 8B 05 ?? ?? ?? ?? 48 85 C0 74 25 83 78 04 03 75 1F 83 20 FE C7 40 08 01 00 00 00 C7 40 0C 0C 00 00 00",
            "ScreenFade", a => _fade = (nint*)Mod.RipTarget(a + 3));
        // START init 0x1400B4120 (state 7, intro camera): fade in here, not at the restart, so the unit spawn and LOSE's
        // death camera stay hidden behind the white (fading in at the restart shows both).
        Mod.Scan("48 83 EC 48 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 0D ?? ?? ?? ?? F6 41 10 01 0F 84 F7 00 00 00 48 8B 81 18 12 00 00",
            "BattleStartStateInit", a => _startInit = h.CreateHook<StateInit>(s =>
            {
                _startInit!.OriginalFunction(s);
                TryFadeIn();
                if (_hudRestore) { _hudRestore = false; try { RestoreHud(); } catch (Exception e) { Mod.Error("Battle retry (HUD): " + e.Message); } }
            }, a).Activate());
        Mod.Scan("48 89 5C 24 10 48 89 6C 24 18 48 89 7C 24 20 41 56 48 83 EC 20 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 1D ?? ?? ?? ?? F6 43 0C 80",
            "BattleActionUpdate", a => _action = h.CreateHook<StateUpdate>(ActionHook, a).Activate());
        Mod.Scan("48 83 EC 28 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? B9 01 00 00 00 E8 ?? ?? ?? ?? 83 3D ?? ?? ?? ?? 00 7C 22 80 3D ?? ?? ?? ?? 00 48 8B 05 ?? ?? ?? ?? 74 04 3C 02 74 0E 0F BE C0 85 C0 74 07 33 C0 48 83 C4 28 C3 0F BE 05",
            "RevivalMesUpdate", a => _revMes = h.CreateHook<StateUpdate>(RevMesHook, a).Activate());
        Mod.Scan("48 8B 05 ?? ?? ?? ?? B9 00 00 00 00 F7 80 00 02 00 00 00 20 00 00 0F 95 C1 FF C1 E8", "RevivalMesText", a =>
        {
            if (!new ReadOnlySpan<byte>((void*)(a + 12), SafetyTest.Length).SequenceEqual(SafetyTest)) { Mod.Warn("Battle retry: prompt text check differs, not patched."); return; }
            _msgFlag = (int*)System.Runtime.InteropServices.Marshal.AllocHGlobal(8);
            *_msgFlag = 1;
            // "test [rax+0x200], 0x2000" -> ZF from our flag (setne cl; inc ecx follow: flag != 0 -> message 2).
            _msgAsm = h.CreateAsmHook(new[]
            {
                "use64",
                "push rax",
                $"mov rax, {(nint)_msgFlag}",
                "cmp dword [rax], 0",
                "pop rax",
            }, a + 12, Reloaded.Hooks.Definitions.Enums.AsmHookBehaviour.DoNotExecuteOriginal).Activate();
            _msgPatched = true;
        });
    }

    static nint G => _g == null ? 0 : *_g;
    static bool Ready => _g != null && _party != null && _items != null && _msgPatched && _unitCreate != null && _end != null && _endFree != null && _asm != null;
    static void SetPending(bool on) { _pending = on; if (_flag != null) *_flag = on ? 1 : 0; }

    static nint StartHook(nint request)
    {
        // A new battle: the next first UNIT_CREATE takes the snapshot. Battles without a request (debug menu) get no retry.
        _armed = request != 0; _valid = false; _declined = false; _retries = 0; _fadeIn = false; SetPending(false);
        _refusals = 0; _tsuku = false; SetMsg(true); _encSnaps.Clear(); BossRules.ResetBattle(); GameOverLog.Reset();
        return _start!.OriginalFunction(request);
    }

    // Enemy stats are in the encounter record, *(G+0x1218)+8, 6 x 0x34 bytes. UNIT_CREATE doesn't reset slots in use,
    // so they're saved and restored as well.
    const int EncSlots = 6, EncSlotSize = 0x34, EncHead = 0x10;
    static readonly List<(nint Enc, byte[] Head, nint Slots, byte[] Data)> _encSnaps = new();

    static void SnapEncounter(nint g)
    {
        nint enc = *(nint*)(g + EncPtr);
        if (enc == 0 || _encSnaps.Any(s => s.Enc == enc)) return;
        nint slots = *(nint*)(enc + 8);
        if (slots == 0) return;
        _encSnaps.Add((enc, new ReadOnlySpan<byte>((void*)enc, EncHead).ToArray(), slots,
                       new ReadOnlySpan<byte>((void*)slots, EncSlots * EncSlotSize).ToArray()));
    }

    static void RestoreEncounters()
    {
        foreach (var s in _encSnaps)
        {
            if (*(nint*)(s.Enc + 8) != s.Slots) continue;   // record reused for something else: leave it
            s.Head.CopyTo(new Span<byte>((void*)s.Enc, EncHead));
            s.Data.CopyTo(new Span<byte>((void*)s.Slots, EncSlots * EncSlotSize));
        }
        Mod.Trace($"Battle retry: {_encSnaps.Count} encounter record(s) reset (enemy stat slots)");
    }

    static void UnitCreateHook(nint state)
    {
        try { if (_valid || _armed) { nint g0 = G; if (g0 != 0) SnapEncounter(g0); } }
        catch (Exception e) { Mod.Error("Battle retry (enemy snapshot): " + e.Message); }
        try
        {
            nint g = G;
            if (_armed && Ready && g != 0 && *_party != 0 && *_items != 0)
            {
                new ReadOnlySpan<byte>((void*)g, GSize).CopyTo(_gSnap);
                new ReadOnlySpan<byte>((void*)*_party, PartySize).CopyTo(_partySnap);
                new ReadOnlySpan<byte>((void*)*_items, ItemSize).CopyTo(_itemSnap);
                nint hc = HudCtx(g);
                _hudSnap = hc != 0 ? *(uint*)(hc + HudFlags) : 0;
                CopyFlags(false);
                _valid = true;
            }
            _armed = false;   // later UNIT_CREATEs (next waves, our restarts) keep the first snapshot
        }
        catch (Exception e) { Mod.Error("Battle retry (snapshot): " + e.Message); _valid = false; }
        _unitCreate!.OriginalFunction(state);
    }

    static void SetMsg(bool retryText) { if (_msgFlag != null) *_msgFlag = retryText ? 1 : 0; }

    // Item count table *(0x141165930) (byte per item id, the same table REVIVAL decrements 0x31E in).
    static int ItemCount(int id) => _items == null || *_items == 0 ? 0 : *(byte*)(*_items + id);

    static int ActionHook(nint state)
    {
        int r = _action!.OriginalFunction(state);
        TryFadeIn();   // fallback when LOSE's fade-out was still running at the restart
        try
        {
            nint g = G;
            if ((r == StLose || r == StRevivalMes) && g != 0 && *(ushort*)(g + 0x20) == 2)
            {
                GameOverLog.Lost(g);
                uint f10 = *(uint*)(g + 0x10);
                // No snapshot, story loss (bit 29), or scripted battle end (bit 28, AI_FUNCTION_010A e.g. Shadow Rise): vanilla.
                if (!_valid || _declined || (f10 & 0x30000000) != 0) { SetMsg(false); return r; }
                if (_refusals < 1) { _tsuku = false; SetMsg(true); return StRevivalMes; }
                bool owned = r == StRevivalMes || ItemCount(TsukubameId) > 0;
                if (!_tsuku && owned)
                {
                    _tsuku = true; SetMsg(false);
                    Mod.Debug("Battle retry: retry refused, Moon Tsukubame prompt");
                    return StRevivalMes;
                }
                _declined = true;
                if (r == StRevivalMes) *(uint*)(g + 0xC) &= ~0x800000u;
                return StLose;
            }
        }
        catch (Exception e) { Mod.Error("Battle retry (action): " + e.Message); }
        return r;
    }

    static int RevMesHook(nint state)
    {
        int r = _revMes!.OriginalFunction(state);
        try
        {
            if (!_valid) return r;
            if (r == StAction)
            {
                if (_tsuku) { _tsuku = false; _declined = true; Mod.Debug("Battle retry: Tsukubame declined, game over"); }
                else { _refusals++; Mod.Debug($"Battle retry: declined ({_refusals})"); }
            }
            else if (r == StRevival && _tsuku)
            {
                // Vanilla Tsukubame revival (uses the item). A later wipe offers the retry again.
                _tsuku = false; _refusals = 0; SetMsg(true);
                Mod.Debug("Battle retry: Moon Tsukubame used");
                return r;
            }
            else if (r == StRevival)
            {
                // Yes: go on the way No does (ACTION -> LOSE -> FADE_OUT -> END); REVIVAL_MES's own tasks expect REVIVAL
                // after a Yes, so FADE_OUT straight from here crashed. END then restarts instead of releasing the arena.
                nint g = G;
                if (g != 0) *(uint*)(g + 0xC) &= ~0x800000u;
                SetPending(true); _declined = true;
                Mod.Trace("Battle retry: Yes, restarting after the units are freed");
                return StAction;
            }
        }
        catch (Exception e) { Mod.Error("Battle retry (prompt): " + e.Message); }
        return r;
    }

    static int EndHook(nint state)
    {
        try
        {
            nint g = G;
            if (_pending && _valid && g != 0 && *(nint*)(g + Units) == 0 && *_party != 0 && *_items != 0)
            {
                SetPending(false);
                Mod.Trace($"Battle retry: units freed, msg {*(nint*)(g + 0x14E8):X}, restoring");
                // END's own cleanup before the arena release: free G+0x15F8 when the battle made it.
                nint extra = *(nint*)(g + EndAlloc);
                if (extra != 0 && extra != BitConverter.ToInt64(_gSnap, EndAlloc)) { _endFree!(extra); *(nint*)(g + EndAlloc) = 0; }
                bool second = SecondForm(g);
                RestoreG(g);
                RestoreEncounters();
                GameOverLog.Reset(); ElementFx.Reset(); SkillRules.ResetBattle(); BossRules.ResetBattle();   // DLL-side turn counters (same G on retry)
                CopyFlags(true);                               // AI script flags back to battle start
                if (second) StartSecondForm(g);
                _partySnap.CopyTo(new Span<byte>((void*)*_party, PartySize));
                _itemSnap.CopyTo(new Span<byte>((void*)*_items, ItemSize));
                RestoreHud(); _hudRestore = true;   // again at START init, in case a late hide task set it
                _declined = false; _refusals = 0; _tsuku = false; SetMsg(true);
                _retries++;
                Mod.Trace($"Battle retry: battle restarted in place ({_retries}), fade state {(_fade != null && *_fade != 0 ? *(int*)(*_fade + 4) : -1)}");
                _fadeIn = true;   // done by START init (intro camera); ACTION is the fallback
                return StUnitCreate;
            }
        }
        catch (Exception e) { Mod.Error("Battle retry (restart): " + e.Message); }
        return _end!.OriginalFunction(state);
    }

    // Put G back to its first-UNIT_CREATE state. Counters, flags and results go back. Pointers: one made after the
    // snapshot (snapshot 0) belonged to the lost battle, which END has freed -> back to 0; one that existed at the snapshot
    // and changed keeps its current value (logged, so a crash can be matched to it).
    static void RestoreG(nint g)
    {
        var kept = new System.Text.StringBuilder();
        int zeroed = 0;
        fixed (byte* snap = _gSnap)
        {
            for (int o = 0; o < GSize; o += 8)
            {
                if (o + 8 > CtxLo && o < CtxHi) continue;
                if (o >= BossLo && o < BossHi) continue;
                long cur = *(long*)(g + o), old = *(long*)(snap + o);
                if (cur == old) continue;
                if (old == 0 && LooksLikePointer(cur)) { *(long*)(g + o) = 0; zeroed++; continue; }
                if (LooksLikePointer(cur) || LooksLikePointer(old)) { kept.Append($" +{o:X}:{old:X}->{cur:X}"); continue; }
                *(long*)(g + o) = old;
            }
            *(long*)(g + EncPtr) = *(long*)(snap + EncPtr);       // first wave again
            *(ushort*)(g + EncIndex) = *(ushort*)(snap + EncIndex);
        }
        Mod.Trace($"Battle retry: G restored, {zeroed} new pointers cleared, kept:{kept}");
    }

    // Low dword 0 = packed flags in the high dword (G+0xF18 0x600000000), not a heap pointer.
    static bool LooksLikePointer(long v) => v >= 0x10000 && v < 0x800000000000 && (v & 7) == 0 && (uint)v != 0;
}
