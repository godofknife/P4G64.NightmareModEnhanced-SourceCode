// Swap a party member in battle (L2 or V). The new member takes over the turn.
// Creating a 5th unit crashes the game, so the current unit is reused: stats, Persona, member entry and party list
// are pointed at the new member and model task 0x1400C8CC0 loads the body.
// SwapFollowers handles the field side.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class BattleSwap
{
    [Function(CallingConventions.Microsoft)] public delegate nint StateFn(nint ctx);
    [Function(CallingConventions.Microsoft)] public delegate void SetStateFn(nint ctx, int state);
    [Function(CallingConventions.Microsoft)] public delegate nint PersonaOfFn(ushort member);
    [Function(CallingConventions.Microsoft)] public delegate void UnitInitFn(nint unit, int id);
    [Function(CallingConventions.Microsoft)] public delegate nint ModelTaskFn(nint unit, int id, int kind);
    [Function(CallingConventions.Microsoft)] public delegate void QueueTaskFn(nint task, int flag);
    [Function(CallingConventions.Microsoft)] public delegate nint CursorModFn(nint a, nint sel);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool IsBadReadPtr(nint p, nuint n);
    static nint _c2d;                         // battle 2D ctx seen by the cursor module (face banks at +0x30 + bank*8)

    // HUD face bank of member id loaded? (the HUD panel draws bank id-1 natively; an unloaded bank = AV)
    static bool FaceLoaded(ushort id)
    {
        if (_c2d == 0) return false;
        nint b = *(nint*)(_c2d + 0x30 + (id - 1) * 8);
        return b != 0 && !IsBadReadPtr(b, 0x40);
    }

    const uint PadUp = 0x10, PadRight = 0x20, PadDown = 0x40, PadLeft = 0x80, PadOk = 0x2000, PadBack = 0x4000;
    const uint BlockMask = PadOk | PadBack | PadUp | PadDown | PadLeft | PadRight;
    static long _blockUntil;
    static bool _waitRelease;
    // battle members (P4G member ids): 2 Yosuke, 3 Chie, 4 Yukiko, 6 Kanji, 7 Naoto, 8 Teddie (1 = protagonist, 5 = Rise)
    static readonly ushort[] Members = { 2, 3, 4, 6, 7, 8 };

    static IHook<StateFn>? _cmd;
    static IHook<CursorModFn>? _cursorMod;
    static IAsmHook? _faceAsm, _guard;
    static SetStateFn? _setState;
    static PersonaOfFn? _personaOf;
    static UnitInitFn? _unitInit;
    static ModelTaskFn? _modelTask;
    static QueueTaskFn? _queueTask;
    [Function(CallingConventions.Microsoft)] public delegate void MsgFn(nint msg);
    static MsgFn? _menuClose1, _menuClose2;
    [Function(CallingConventions.Microsoft)] public delegate int SndRegFn(int ch, int size, nint data);
    [Function(CallingConventions.Microsoft)] public delegate int SndBindFn(int ch, int slot);
    static SndRegFn? _sndReg;
    static SndBindFn? _sndBind;
    static MsgFn? _weaponAttach, _personaUnload;
    static nint _modelLists;                  // 0x146248560: model list heads per kind (1 = characters, 7 = weapons)
    static nint* _party, _memberTable, _partyInfo, _scene;

    static uint _prevPad, _navEdge;
    static bool _prevKey, _latch, _cmdSeen;
    static nint _chooser;
    // Last COMMAND frame (ms) where a swap was possible: BatonPass draws the "SWAP MEMBER" hint row.
    public static long HintTick;
    public static bool Choosing => _chooser != 0;
    static long _hintCheck;
    static readonly List<ushort> _hintList = new();
    static readonly List<ushort> _cands = new();
    static int _sel;

    public static void Start()
    {
        var h = Mod.Hooks;
        // COMMAND exit 0x140049A61 (before its SetState): msg = G+0x14E8; [msg+0x48]+0x5390 &= ~1; 0x1400FBF70(msg);
        // 0x1400E3240(msg); [msg+0x48]+0x54E0 &= ~2 = command wheel + TV frame closed. Also used by BatonPass.Pass.
        Mod.Scan("66 21 A9 90 53 00 00 48 8B 8A E8 14 00 00 E8 ?? ?? ?? ?? 48 8B 0D ?? ?? ?? ?? 48 8B 89 E8 14 00 00 E8",
            "CommandMenuClose (swap)", a =>
            {
                _menuClose1 = h.CreateWrapper<MsgFn>(Mod.RipTarget(a + 15), out _);
                _menuClose2 = h.CreateWrapper<MsgFn>(Mod.RipTarget(a + 34), out _);
            });
        if (!Mod.Cfg.BattleSwap) return;
        SwapFollowers.Start();
        // follower unregister 0x14031A117: "movzx ecx, [rcx]; call 0x1404105F0(handle)" = remove a scene object
        Mod.Scan("0F B7 09 E8 ?? ?? ?? ?? 48 8B 43 58 33 F6 48 89 73 60", "SceneObjectRemove (swap)",
            a => _removeObj = (delegate* unmanaged<ushort, void>)Mod.RipTarget(a + 4));
        // 0x1404F09A0 doesn't check the parent model for null, and it is null for a moment while the new model loads.
        // Take the early exit then.
        Mod.Scan("45 8B 3E 49 8B 9E F8 02 00 00 0F 84 ?? ?? ?? ?? 48 85 DB 0F 84", "AttachUpdate guard (swap)", a =>
            _guard = h.CreateAsmHook(new[] { "use64", "cmp qword [r14 + 8], 0", "jne @f", "xor ebx, ebx", "@@:" },
                a + 0x10, Reloaded.Hooks.Definitions.Enums.AsmHookBehaviour.ExecuteFirst).Activate());
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 48 8B F9 0F B7 DA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 0F B7 47 0C",
            "SetState (swap)", a => _setState = h.CreateWrapper<SetStateFn>(a, out _));
        Mod.Scan("4C 8B 0D ?? ?? ?? ?? 44 0F B7 C7 0F 1F 40 00", "PartyTable (swap)", a => _party = (nint*)Mod.RipTarget(a + 3));
        Mod.Scan("48 8B 15 ?? ?? ?? ?? 66 89 87 ?? ?? ?? ??", "PartyInfo (swap)", a => _partyInfo = (nint*)Mod.RipTarget(a + 3));
        // Create 0x1400473D2: Persona of member (0x1400D6E80), unit alloc, unit init 0x1400CBC50
        Mod.Scan("41 0F B7 CE E8 ?? ?? ?? ?? 48 8B 8F 78 0C 00 00 44 0F B7 68 02 48 85 C9 75 11 B1 02 E8 ?? ?? ?? ?? 48 89 87 78 0C 00 00 48 8B C8 41 8B D5 E8",
            "UnitCreatePersona (swap)", a =>
            {
                _personaOf = h.CreateWrapper<PersonaOfFn>(Mod.RipTarget(a + 5), out _);
                _unitInit = h.CreateWrapper<UnitInitFn>(Mod.RipTarget(a + 0x2F), out _);
            });
        // Persona unload 0x1400483D0(ctx): queues task 0x112 that frees the model of ctx's Persona unit
        Mod.Scan("40 53 48 83 EC 20 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 43 38 48 8B 88 78 0C 00 00 E8 ?? ?? ?? ?? 48 8B 0B B2 01",
            "PersonaUnload (swap)", a => _personaUnload = h.CreateWrapper<MsgFn>(a, out _));
        // Scene object root *(0x140AA8098) (model task update 0x1400C878F): +8 = per-type object lists, type 1 = characters
        Mod.Scan("48 8B 05 ?? ?? ?? ?? 41 BA FF 03 00 00 4C 8B B7 60 0C 00 00", "SceneObjects (swap)", a => _scene = (nint*)Mod.RipTarget(a + 3));
        Mod.Scan("66 41 83 FE 0B 7D 17 41 0F BF C6 FF C8 48 98 48 8D 0C 80 48 8B 05", "MemberTable (swap)", a => _memberTable = (nint*)Mod.RipTarget(a + 0x16));
        // UNIT_CREATE init 0x1400B2086: model load task for a party unit with no field model
        Mod.Scan("41 B8 36 00 00 00 0F B7 D7 48 8B CB E8 ?? ?? ?? ?? 41 0F B6 D7 48 8B C8 48 8B D8 C6 00 04 4C 89 70 08 E8",
            "ModelTask (swap)", a =>
            {
                _modelTask = h.CreateWrapper<ModelTaskFn>(Mod.RipTarget(a + 13), out _);
                // UNIT_CREATE "lea rcx, [model lists + 8]" 0x39 bytes before (list of side 0 = kind 1)
                if (*(ushort*)(a - 0x39) == 0x8D48 && *(byte*)(a - 0x37) == 0x0D) _modelLists = Mod.RipTarget(a - 0x36) - 8;
                _queueTask = h.CreateWrapper<QueueTaskFn>(Mod.RipTarget(a + 35), out _);
            });
        // HUD face loader 0x1400DD58B (battle panel pak btlpanel.bin, names b_p_k01..08x2.spr at 0x14090B2B0, bank 4 = Rise
        // has none): loads bank n only when 0x1400CC020(0, n+1) finds a party unit. Load every member's face (not bank 4)
        // so a swapped-in member's HUD panel has its art (an unloaded bank is a null sprite bank -> AV in the draw).
        Mod.Scan("8D 57 01 33 C9 E8 ?? ?? ?? ?? 48 85 C0 74 50 48 8B 05", "HudFaceLoad (swap)", a =>
            _faceAsm = h.CreateAsmHook(new[] { "use64", "cmp edi, 4", "je @f", "mov eax, 1", "@@:" }, a + 10,
                Reloaded.Hooks.Definitions.Enums.AsmHookBehaviour.ExecuteFirst).Activate());
        Mod.Scan("48 89 5C 24 20 57 48 83 EC 30 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 15 ?? ?? ?? ?? 48 8B 82 E8 14 00 00",
            "CommandUpdate (swap)", a => _cmd = h.CreateHook<StateFn>(Command, a).Activate());
        // Sound bank register 0x1404FC610(ch, size, data) and slot bind 0x1404FCA40(ch, slot) (swap voice, see Voice)
        Mod.Scan("48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 41 56 41 57 48 83 EC 20 48 63 F1 49 8B E8 48 8D 0D ?? ?? ?? ?? 44 8B F2 E8",
            "SoundRegister (swap)", a =>
            {
                _sndReg = h.CreateWrapper<SndRegFn>(a, out _);
                // "imul rdi, rsi, 0x238; lea r15, [channel table]" at +0x2D: channel table 0x15E3FEBC0 (+0x210 bank, +0x220 ACB handle)
                if (*(uint*)(a + 0x2D) == 0x38FE6948 && *(ushort*)(a + 0x34) == 0x8D4C) _channels = Mod.RipTarget(a + 0x37);
            });
        Mod.Scan("48 89 5C 24 10 57 48 83 EC 20 8B F9 48 63 DA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 83 FF FF 74 1B 8B CF E8",
            "SoundBind (swap)", a => _sndBind = h.CreateWrapper<SndBindFn>(a, out _));
        // Weapon attach 0x1403EAB90(model): equipped weapon of the member -> kind-7 model on the character model
        Mod.Scan("48 89 5C 24 18 57 48 81 EC 40 01 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 30 01 00 00 48 8B F9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 66 83 BF 04 04 00 00 01",
            "WeaponAttach (swap)", a => _weaponAttach = h.CreateWrapper<MsgFn>(a, out _));
        Mod.Scan("40 57 41 57 48 81 EC 88 00 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 44 24 68 48 8D 0D ?? ?? ?? ?? 4C 8B FA E8 ?? ?? ?? ?? 49 8B 47 28 48 8B 78 48",
            "CursorModule (swap)", a => _cursorMod = h.CreateHook<CursorModFn>(CursorModule, a).Activate());
    }

    static bool Ready => _setState != null && _party != null && _partyInfo != null && _personaOf != null && _unitInit != null
                         && _memberTable != null && _modelTask != null && _queueTask != null;

    internal static bool ShouldBlockInput()
    {
        if (_chooser != 0) return true;
        if (_waitRelease)
        {
            if ((Pad.RawHeld & BlockMask) == 0) _waitRelease = false;
            else return true;
        }
        return Environment.TickCount64 < _blockUntil;
    }

    // Once per frame, from the BattleSpeed frame hook.
    public static void FrameTick()
    {
        if (_cmd == null) return;
        uint pad = Pad.ChooserHeld();
        bool key = (GetAsyncKeyState(Mod.Cfg.BattleSwapKey) & 0x8000) != 0;
        bool edge = ((pad & (uint)Mod.Cfg.BattleSwapButton) != 0 && (_prevPad & (uint)Mod.Cfg.BattleSwapButton) == 0) || (key && !_prevKey);
        _navEdge |= pad & ~_prevPad;
        _prevPad = pad; _prevKey = key;
        if (!_cmdSeen) { _latch = false; if (_chooser != 0) { _chooser = 0; _cands.Clear(); } }
        _cmdSeen = false;
        if (edge && BossRules.CurrentG() != 0) _latch = true;
        if (_showUnit != 0) ShowNewBody();
        if (_rebind.Count > 0)
        {
            // the channel takes a few frames to load the bank; the bind is refused (-1) until then
            bool late = Environment.TickCount64 - _rebindT0 > 10000;
            for (int i = _rebind.Count - 1; i >= 0; i--)
            {
                int ch = _rebind[i];
                if (_sndBind!(ch, ch) == 0) { Mod.Trace($"battle swap: voice channel {ch} bound"); _rebind.RemoveAt(i); }
                else if (late) { Mod.Trace($"battle swap: voice channel {ch} never ready, not bound"); _rebind.RemoveAt(i); }
            }
        }
    }

    // The model task doesn't set up sound, so the new model would talk with someone else's voice.
    // model+0xEA0: +0 bank, +0x10 size, +0x14 channel. The party uses channels 9-12.
    static readonly List<int> _rebind = new();
    static nint _channels;
    // Sound channel table (0x238 B per channel, +0x210 = loaded bank), 0 if not found.
    internal static nint Channels => _channels;
    // Never register a bank twice, CRI fails to load it and Ryo crashes on the null handle.
    static int ChannelWithBank(nint bank)
    {
        if (_channels == 0) return -2;
        // state 0 = unloaded: the bank pointer there is stale
        for (int c = 0; c < 16; c++) if (*(int*)(_channels + c * 0x238) != 0 && *(nint*)(_channels + c * 0x238 + 0x210) == bank) return c;
        return -1;
    }

    // Call before freeing a party model. Freeing the last user of a sound unloads its channel, which may belong to someone else by now.
    // Keeping it leaks one voice bank (~170 KB).
    internal static void KeepVoiceChannel(nint model)
    {
        nint snd = *(nint*)(model + 0xEA0);
        if (_channels == 0 || snd == 0) return;
        int ch = *(int*)(snd + 0x14);
        if (ch < 0 || ch >= 16 || *(nint*)(_channels + ch * 0x238 + 0x210) == *(nint*)snd) return;
        ++*(int*)(snd + 0x18);
        Mod.Debug($"battle swap: voice channel {ch} belongs to another member now, kept");
    }
    static long _rebindT0;

    // Without this a swapped-in Kanji / Teddie has no weapon. The model task found the member's cached field model and
    // took the instance path (0x1404F2270), which skips the weapon attach 0x1403EAB90 that the build path calls for
    // kind-1 models. Attach it when the new model has no kind-7 child.
    static void Weapon(nint model)
    {
        if (_weaponAttach == null || _modelLists == 0 || model == 0) return;
        int n = 0;
        for (nint w = *(nint*)(_modelLists + 7 * 8); w != 0 && n < 64; w = *(nint*)(w + 0xFC0), n++)
            if (*(nint*)(w + 0x10) == model) return;
        _weaponAttach(model);
        Mod.Trace($"battle swap: weapon attached to model 0x{model:X}");
    }

    // Give every party model its own channel. If the bank is already on a free party channel it stays there.
    static void Voice(nint g)
    {
        if (_sndReg == null || _sndBind == null || _channels == 0 || g == 0) { Mod.Trace("battle swap: voice not checked (sound functions not found)"); return; }
        var models = new List<(nint snd, ushort id)>();
        int n = 0;
        for (nint c = *(nint*)(g + 0x1C0); c != 0 && n < 32; c = *(nint*)(c + 0x520), n++)
        {
            nint u = Unit(c);
            if (u == 0 || *(byte*)(u + 0xA2) != 0) continue;
            nint m = *(nint*)(u + 0xC60), snd = m == 0 ? 0 : *(nint*)(m + 0xEA0);
            if (snd != 0 && *(nint*)snd != 0 && *(int*)(snd + 0x10) > 0) models.Add((snd, *(ushort*)(u + 0xA4)));
        }
        var claimed = new bool[13];
        var todo = new List<(nint snd, ushort id)>();
        foreach (var x in models)
        {
            int have = ChannelWithBank(*(nint*)x.snd);
            if (have >= 9 && have <= 12 && !claimed[have]) { claimed[have] = true; Assign(x.snd, x.id, have, false); }
            else if (have >= 0) Mod.Trace($"battle swap: voice of {x.id} is loaded on channel {have} (taken or not a party channel), left as is");
            else todo.Add(x);
        }
        foreach (var x in todo)
        {
            int f = 9; while (f <= 12 && claimed[f]) f++;
            if (f > 12) { Mod.Trace($"battle swap: no free party voice channel for {x.id}"); break; }
            claimed[f] = true;
            Assign(x.snd, x.id, f, true);
        }
    }

    static void Assign(nint snd, ushort id, int ch, bool register)
    {
        int before = *(int*)(snd + 0x14);
        *(int*)(snd + 0x14) = ch;
        nint t = EnemyVoice.PartyTable;     // allocator bookkeeping: channel 9 + i belongs to this member
        if (t != 0) { *(ushort*)(t + (ch - 9) * 8 + 4) = 1; *(ushort*)(t + (ch - 9) * 8 + 6) = id; }
        if (!register) { if (before != ch) Mod.Trace($"battle swap: voice of {id} on channel {ch} (was {before}), already loaded"); return; }
        int r = _sndReg!(ch, *(int*)(snd + 0x10), *(nint*)snd);
        lock (_rebind) if (!_rebind.Contains(ch)) _rebind.Add(ch);
        _rebindT0 = Environment.TickCount64;
        Mod.Trace($"battle swap: voice of {id} on channel {ch} (was {before}), bank 0x{*(nint*)snd:X} size {*(int*)(snd + 0x10)} registered ({r})");
    }

    // The game draws the scene object (type 1 list, handle = member id | 0x400), not unit+0xC60.
    // Bit 2 of obj+0x28 is visible, move it to the new body.
    static nint _showUnit;
    static ushort _showOld, _showNew;
    static long _showT0;

    static nint SceneObj(ushort handle)
    {
        if (_scene == null || *_scene == 0) return 0;
        nint lists = *(nint*)(*_scene + 8);
        if (lists == 0) return 0;
        int n = 0;
        for (nint o = *(nint*)(lists + 8); o != 0 && n < 64; o = *(nint*)(o + 0x150), n++)
            if (*(ushort*)o == handle) return o;
        return 0;
    }

    static delegate* unmanaged<ushort, void> _removeObj;

    // Removes scene objects that still draw this model (the outgoing member's battle object is orphaned by the swap).
    internal static void DropSceneObjects(nint model)
    {
        if (_removeObj == null || _scene == null || *_scene == 0) return;
        nint lists = *(nint*)(*_scene + 8);
        if (lists == 0) return;
        nint o = *(nint*)(lists + 8);
        for (int n = 0; o != 0 && n < 64; n++)
        {
            nint next = *(nint*)(o + 0x150);
            if (*(nint*)(o + 0x190) == model) { Mod.Debug($"battle swap: object 0x{*(ushort*)o:X} of the outgoing member removed"); _removeObj(*(ushort*)o); }
            o = next;
        }
    }

    static void ShowNewBody()
    {
        nint u = _showUnit, m = *(nint*)(u + 0xC60);
        ushort h = *(ushort*)(u + 0xC5A);
        // the task writes unit+0xC5A when it registers: the new handle, or 0 when that handle already exists (a member
        // swapped out earlier in this battle and back in: its old object is reused for the new model)
        nint o = SceneObj(_showNew);
        if (m == 0 || h == _showOld || o == 0)
        {
            if (Environment.TickCount64 - _showT0 > 5000) { Mod.Trace($"battle swap: object 0x{_showNew:X} not registered, body not switched"); _showUnit = 0; }
            return;
        }
        if (h == 0) { *(nint*)(o + 0x190) = m; *(ushort*)(u + 0xC5A) = _showNew; }
        *(uint*)(o + 0x28) |= 2;
        nint old = SceneObj(_showOld);
        if (old != 0) *(uint*)(old + 0x28) &= ~2u;
        Mod.Trace($"battle swap: body shown (object 0x{_showNew:X} on, 0x{_showOld:X} {(old != 0 ? "off" : "not found")})");
        _showUnit = 0;
    }

    static nint Stats(ushort id) => *_party + (id - 1) * 0x84;
    static nint Unit(nint ctx) => *(nint*)(ctx + 0x38);

    static bool InBattle(nint g, ushort id)
    {
        int n = 0;
        for (nint c = *(nint*)(g + 0x1C0); c != 0 && n < 32; c = *(nint*)(c + 0x520), n++)
        {
            nint u = Unit(c);
            if (u != 0 && *(byte*)(u + 0xA2) == 0 && *(ushort*)(u + 0xA4) == id) return true;
        }
        return false;
    }

    static void Reserves(nint g, List<ushort> into)
    {
        into.Clear();
        foreach (ushort id in Members)
        {
            if (InBattle(g, id) || !LevelExp.Available((short)id)) continue;
            nint s = Stats(id);
            if (*(ushort*)(s + 8) == 0 || (*(uint*)(s + 0xC) & 0x80000) != 0) continue;  // dead
            if (!FaceLoaded(id)) { Mod.Debug($"battle swap: member {id} face bank not loaded, skipped"); continue; }
            into.Add(id);
        }
    }

    static nint Command(nint ctx)
    {
        _cmdSeen = true;
        try
        {
            nint g = BossRules.CurrentG();
            bool wheel = BatonPass.AtCommandWheel(g), press = _latch && wheel; _latch = false;
            if (_pending != 0)
            {
                if (ctx == _pending) { WaitModel(ctx); return 1; }
                _pending = 0;
            }
            if (_chooser != 0)
            {
                if (ctx == _chooser && g != 0) return Choose(g, ctx, press);
                _chooser = 0; _cands.Clear();
            }
            nint u = Unit(ctx);
            // hint row "SWAP MEMBER" (drawn by BatonPass.DrawHint): a party member other than the MC, with a reserve
            if (wheel && Ready && u != 0 && *(byte*)(u + 0xA2) == 0 && *(ushort*)(u + 0xA4) != 1)
            {
                if (Environment.TickCount64 - _hintCheck > 250) { _hintCheck = Environment.TickCount64; Reserves(g, _hintList); }
                if (_hintList.Count > 0) HintTick = Environment.TickCount64;
            }
            if (press && g != 0 && Ready && u != 0 && *(byte*)(u + 0xA2) == 0 && *(ushort*)(u + 0xA4) != 1 && !BatonPass.Choosing)
            {
                if (Mod.Cfg.Debug && _c2d != 0)
                {
                    var sb = new System.Text.StringBuilder("battle swap: face banks");
                    for (int k = 0; k < 12; k++) sb.Append($" {k}:0x{*(nint*)(_c2d + 0x30 + k * 8):X}");
                    Mod.Trace(sb.ToString());
                }
                Reserves(g, _cands);
                Mod.Trace($"battle swap: pressed by unit {*(ushort*)(u + 0xA4)}, reserves [{string.Join(",", _cands)}]");
                if (_cands.Count > 0) { _chooser = ctx; _sel = 0; _navEdge = 0; return 1; }
            }
        }
        catch (Exception e) { Mod.Error("battle swap: " + e.Message); _chooser = 0; }
        return _cmd!.OriginalFunction(ctx);
    }

    static nint Choose(nint g, nint ctx, bool press)
    {
        uint e = _navEdge; _navEdge = 0;
        if ((e & PadBack) != 0) { _chooser = 0; _cands.Clear(); _waitRelease = true; _blockUntil = Environment.TickCount64 + 160; Mod.Debug("battle swap: cancelled"); return 1; }
        int d = (e & (PadRight | PadDown)) != 0 ? 1 : (e & (PadLeft | PadUp)) != 0 ? -1 : 0;
        if (d != 0 && _cands.Count > 1) { _sel = (_sel + d + _cands.Count) % _cands.Count; return 1; }
        if (press || (e & PadOk) != 0)
        {
            ushort id = _cands[_sel];
            _chooser = 0; _cands.Clear();
            _waitRelease = true; _blockUntil = Environment.TickCount64 + 160;
            Swap(g, ctx, id);
        }
        return 1;
    }

    static void Swap(nint g, nint ctx, ushort id)
    {
        nint u = Unit(ctx);
        ushort old = *(ushort*)(u + 0xA4);
        nint s = Stats(id);
        Mod.Trace($"battle swap: {old} -> {id}, unit 0x{u:X} stats 0x{s:X} old stats 0x{*(nint*)(u + 0xCF0):X} persona unit 0x{*(nint*)(u + 0xC78):X}");
        // battle party node and field party list
        for (int i = 0; i < 4; i++)
        {
            nint node = *(nint*)(g + 0x1230 + i * 8);
            if (node != 0 && *(nint*)(node + 8) == *(nint*)(u + 0xCF0)) { *(nint*)(node + 8) = s; SwapFollowers.Swapped(node, id); }
        }
        nint pi = *_partyInfo;
        if (pi != 0) for (int i = 0; i < 3; i++) if (*(ushort*)(pi + 4 + i * 2) == old) *(ushort*)(pi + 4 + i * 2) = id;
        Mod.Trace("battle swap: step 1 party lists done");
        *(nint*)(u + 0xCF0) = s;
        // Full re-init (0x1400CBC50 on the unit and its Persona unit, c+0x490) closed the game every time
        // (all steps returned, exit a moment later, no dump). Minimal identity change only unless
        // BattleSwapFullInit is set.
        *(ushort*)(u + 0xA4) = id;
        *(ushort*)(s + 2) = id;
        // In a One More the summon (0x1400543A8) reuses a Persona model that is still loaded (Persona unit+0x98 bit 2)
        // without comparing its id, so the outgoing member's Persona appeared. Free it before the id changes, as the
        // game's own Persona change (0x14005BC50) does.
        nint oldPersona = *(nint*)(u + 0xC78);
        if (Mod.Cfg.BattleSwapPersona && oldPersona != 0 && (*(byte*)(oldPersona + 0x98) & 2) != 0)
        {
            _personaUnload?.Invoke(ctx);
            Mod.Trace("battle swap: loaded Persona model unload queued");
        }
        if (Mod.Cfg.BattleSwapFullInit)
        {
            _unitInit!(u, id);
            nint pu = *(nint*)(u + 0xC78), p = _personaOf!(id);
            if (pu != 0 && p != 0) _unitInit(pu, *(ushort*)(p + 2));
            if (*_memberTable != 0) *(nint*)(ctx + 0x490) = *_memberTable + (id - 1) * 20;
        }
        Mod.Trace("battle swap: step 2 identity set");
        // Persona and member entry have to change too, or Chie summons Yosuke's Persona. A full unit init crashes here.
        if (Mod.Cfg.BattleSwapPersona && !Mod.Cfg.BattleSwapFullInit)
        {
            nint pu = *(nint*)(u + 0xC78), p = _personaOf!(id);
            if (pu != 0 && p != 0)
            {
                ushort pid = *(ushort*)(p + 2), before = *(ushort*)(pu + 0xA4);
                _unitInit!(pu, pid);
                Mod.Trace($"battle swap: Persona unit {before} -> {*(ushort*)(pu + 0xA4)} (member {id} Persona {pid})");
            }
            if (*_memberTable != 0) *(nint*)(ctx + 0x490) = *_memberTable + (id - 1) * 20;
        }
        _pending = ctx; _oldModel = *(nint*)(u + 0xC60); _pendT0 = Environment.TickCount64;
        if (!Mod.Cfg.BattleSwapModel) { Mod.Trace("battle swap: model reload skipped (BattleSwapModel off)"); return; }
        // The model task (0x1400C8430) needs a unit without a model, so detach the old one first.
        // The old model stays in memory until the battle ends.
        nint oldModel = *(nint*)(u + 0xC60);
        if (oldModel != 0) *(nint*)(u + 0xC60) = 0;
        _oldModel = 0;
        _showOld = *(ushort*)(u + 0xC5A); _showNew = (ushort)((id & 0x3FF) | 0x400); _showT0 = Environment.TickCount64;
        nint t = _modelTask!(u, id, 0x36);
        if (t != 0) _showUnit = u;
        if (t != 0) { *(byte*)t = 4; *(nint*)(t + 8) = 0; _queueTask!(t, 1); }
        Mod.Trace($"battle swap: step 5 model task 0x{t:X} queued");
    }

    // The model task replaces unit+0xC60 over a few frames: START (camera / menu on the unit) only after that
    // (SetState right after queueing the task closed the game).
    static nint _pending, _oldModel;
    static long _pendT0;
    static void WaitModel(nint ctx)
    {
        nint m = *(nint*)(Unit(ctx) + 0xC60);
        bool done = m != 0 && m != _oldModel;
        if (!done && Environment.TickCount64 - _pendT0 < 3000) return;
        _pending = 0;
        if (done) { Voice(BossRules.CurrentG()); Weapon(m); }
        // The new member starts the turn over. Don't set G+0xC & 0x80000 to move the camera, nothing clears it and the battle hangs.
        if (Mod.Cfg.BattleSwapUsesTurn) { nint g = BossRules.CurrentG(); if (g != 0) CloseMenu(g); BatonPass.FocusNextCommand(ctx); }
        _setState!(ctx, Mod.Cfg.BattleSwapUsesTurn ? 37 : 2);
        Mod.Trace($"battle swap: model 0x{m:X} ({(done ? "loaded" : "timeout")}), state set");
    }

    // Without this the command wheel and TV frame stay on screen after a swap that ends the turn.
    // A vanilla action leaves COMMAND through the close sequence above; the swap's SetState 37 skipped it.
    internal static void CloseMenu(nint g)
    {
        nint msg = *(nint*)(g + 0x14E8);
        if (msg == 0 || _menuClose1 == null || _menuClose2 == null) return;
        nint m2 = *(nint*)(msg + 0x48);
        if (m2 != 0) *(ushort*)(m2 + 0x5390) &= 0xFFFE;
        _menuClose1(msg);
        _menuClose2(msg);
        m2 = *(nint*)(msg + 0x48);
        // ~2: command wheel + TV frame closed. |0x100: right-side party panel shown. Rise's YELL
        // (actor state 25, init 0x14005A060 clears 0x100, its update 0x14005A200 sets it back) was cut short by the
        // swap ending the turn -> panel stayed hidden. Setting 0x100 brings it back.
        if (m2 != 0) *(uint*)(m2 + 0x54E0) = (*(uint*)(m2 + 0x54E0) & ~2u) | 0x100;
    }

    static nint CursorModule(nint a, nint sel)
    {
        nint r = _cursorMod!.OriginalFunction(a, sel);
        try
        {
            if (sel != 0) { nint h = *(nint*)(sel + 0x28); if (h != 0) _c2d = *(nint*)(h + 0x48); }
            if (_chooser != 0 && sel != 0 && _cands.Count > 0) Draw(sel);
        }
        catch (Exception e) { Mod.Error("battle swap (draw): " + e.Message); }
        return r;
    }

    // Picked reserve's HUD face (bank id-1) in the middle, neighbours small and dim on each side.
    static void Draw(nint sel)
    {
        nint h = *(nint*)(sel + 0x28);
        nint c = h == 0 ? 0 : *(nint*)(h + 0x48);
        if (c == 0) return;
        long s0 = *(long*)(c + 4), s1 = *(long*)(c + 0xC);
        *(long*)(c + 4) = 0; *(long*)(c + 0xC) = 0;
        try
        {
            const float C = 32f, cx = 240, cy = 120;
            int n = _cands.Count;
            if (n > 1)
            {
                float k = 1.1f;
                int l = _cands[(_sel + n - 1) % n] - 1, rr = _cands[(_sel + 1) % n] - 1;
                WeakTags.DrawScaled(c, l, 1, cx - 90 - C * k, cy - C * k, k, k, 140, 0xFFFFFF);
                WeakTags.DrawScaled(c, rr, 1, cx + 90 - C * k, cy - C * k, k, k, 140, 0xFFFFFF);
            }
            int b = _cands[_sel] - 1;
            float s = 2.2f, o = s * 1.07f;
            WeakTags.DrawScaled(c, b, 2, cx - C * s + 3, cy - C * s + 3, s, s, 215, 0x000000);
            WeakTags.DrawScaled(c, b, 2, cx - C * o, cy - C * o, o, o, 255, 0x40C0FF);
            WeakTags.DrawScaled(c, b, 1, cx - C * s, cy - C * s, s, s, 255, 0xFFFFFF);
        }
        finally { *(long*)(c + 4) = s0; *(long*)(c + 0xC) = s1; }
    }
}
