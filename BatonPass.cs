// Baton pass like P5R. On a One More, pick an ally and they take the turn right away.
// A receiver can pass again on their own One More, but everyone only gets one go per chain.
//
// Every unit has an action ctx: +0x38 unit, +0xC state, +0x18 next state, +0x1A extra turn state, +0x30 One More count.
// States: 1 STANDBY, 2 START, 5 COMMAND, 8 AI, 37 END (table 0x140A24C10, SetState 0x14005FC40).
// G+0x398 is the turn queue, slot 0 is whoever is acting. END moves slot 0 to the back.
// To pass, the giver goes to END and a copy of the receiver goes into slot 1. The copy is taken out again
// after their turn, so nobody loses their real place.
//
// The camera doesn't follow a pass by itself. Queueing task 0x28 and then 0x21 (what the R1 preview does) moves it.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class BatonPass
{
    [Function(CallingConventions.Microsoft)] public delegate nint StateFn(nint ctx);
    [Function(CallingConventions.Microsoft)] public delegate nint Sched();
    [Function(CallingConventions.Microsoft)] public delegate void SetStateFn(nint ctx, int state);
    [Function(CallingConventions.Microsoft)] public delegate nint CreateTaskFn(nint ctx, int type);
    [Function(CallingConventions.Microsoft)] public delegate void QueueTaskFn(nint task, int flag);
    [Function(CallingConventions.Microsoft)] public delegate int Damage(ushort skill, nint atk, nint tgt, ushort a4, ushort a5, ushort a6, int flags, byte kind);
    [Function(CallingConventions.Microsoft)] public delegate nint CursorModFn(nint a, nint sel);
    [Function(CallingConventions.Microsoft)] public delegate void CursorDrawFn(nint h, nint state, nint unit, nint pos);
    [Function(CallingConventions.Microsoft)] public delegate nint UnitPosFn(nint unit, nint outVec);
    [Function(CallingConventions.Microsoft)] public delegate int ProjectFn(nint vec, nint outPos);
    [Function(CallingConventions.Microsoft)] public delegate int BonePosFn(nint model, int bone, nint outVec);
    // game text draw 0x140454710: x*2, y*2 (1x battle units doubled), depth, rgba, 0, 1, ascii text, 0
    [Function(CallingConventions.Microsoft)] public delegate int TextFn(float x, float y, float z, uint rgba, byte a5, byte a6, nint text, int a8);
    static TextFn? _text;
    static nint _txtAvail, _txtSpeed;
    // WEAK above each ally in the receiver chooser whose Persona has a skill that hits a known weakness of a living
    // enemy (WeakTags.HasWeakSkill, checked once when the chooser opens). Setting WeakTags.
    static TextFn? _weakTextFn;
    static nint _txtWeak;
    static readonly List<bool> _candWeak = new();
    // Text and projected points share the 960x540 space. Model point 2 is the top of the head (world Y ~165-177;
    // 0 = waist ~100, 1 = chest); the text (~21 units tall, centred by flag 8) sits just above it.
    const float WeakDy = -24f;
    const int TextCentre = 8;
    static long _hintTick;     // last COMMAND update of a party member (ms)
    static bool _hintAvail;    // that COMMAND has One More and an able ally to pass to
    static readonly List<nint> _hintCands = new();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

    // Target ring on the current pick, drawn with the game's own cursor (0x1400EF4C0) and a private state.
    // Position is bone 0 of the model, or the unit position.
    static IHook<CursorModFn>? _cursorMod;
    static CursorDrawFn? _cursorDraw;
    static UnitPosFn? _unitPos;
    static ProjectFn? _project;
    static BonePosFn? _bonePos;
    static nint _mark, _markUnit, _markFor;
    static int _markLog;
    // cut-in: HUD face art of party member n is bank n-1 (0x1400FE630: bank = unit+0xA4 - 1, ids <= 8), sprite 1 = face,
    // sprite 2 = silhouette (tinted)
    static long _cutT0;
    static int _cutG, _cutR;

    static IHook<StateFn>? _cmd;
    static IHook<Sched>? _sched;
    static IHook<Damage>? _dmg;
    static SetStateFn? _setState;
    static CreateTaskFn? _createTask;
    static QueueTaskFn? _queueTask;
    static nint _focus;                       // receiver whose COMMAND updates move the camera (0x28, then 0x21)
    static int _focusStep;
    const int FocusBackAt = 6;                // COMMAND updates between task 0x28 and 0x21
    // swap camera: a swap that ends the turn is no action (G+0xC & 0x80000 stays clear), so the next actor's
    // START skips START_HOME and the camera stays on the swapped-in member. The next COMMAND (other ctx) gets the same
    // 0x28 / 0x21 pair as a baton receiver. Cancelled when a real action runs first (0x80000 set: START_HOME moves it).
    static nint _focusAfter;
    public static void FocusNextCommand(nint except) => _focusAfter = except;

    static readonly HashSet<nint> _chain = new();   // ctxs that took part in the current chain
    static readonly Dictionary<nint, int> _level = new(); // receiver stats -> chain level
    static nint _battle;
    static uint _prevPad;
    static bool _prevKey;
    // chooser
    const uint PadUp = 0x10, PadRight = 0x20, PadDown = 0x40, PadLeft = 0x80, PadOk = 0x2000, PadBack = 0x4000;
    const uint BlockMask = PadOk | PadBack | PadUp | PadDown | PadLeft | PadRight;
    static long _blockUntil;
    static bool _waitRelease;
    static uint _navEdge;                     // newly pressed pad bits since the last COMMAND update
    static nint _chooser;                     // giver while choosing
    static readonly List<nint> _cands = new();
    static int _sel, _camStep;
    static nint _receiver, _giver;            // last pass of the running chain (giver's COMMAND may still update once)
    internal static bool Choosing => _chooser != 0;

    public static void Start()
    {
        if (!Mod.Cfg.BatonPass) return;
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 48 8B F9 0F B7 DA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 0F B7 47 0C",
            "SetState", a => _setState = Mod.Hooks.CreateWrapper<SetStateFn>(a, out _));
        Mod.Scan("48 83 EC 28 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 0D ?? ?? ?? ?? 0F B7 91 88 03 00 00 F6 C2 01",
            "TurnScheduler", a => _sched = Mod.Hooks.CreateHook<Sched>(Scheduler, a).Activate());
        Mod.Scan("40 57 48 83 EC 40 48 8B F9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? F6 40 0C 80 0F 85 ?? ?? ?? ?? 48 89 5C 24 58 48 89 74 24 68",
            "TurnEndUpdate (baton)", a => _turnEnd = Mod.Hooks.CreateHook<StateFn>(TurnEnd, a).Activate());
        Mod.Scan("40 53 48 83 EC 20 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? F6 03 04 41 B3 03 74 25",
            "ExpiredBuff (baton)", a => _expired = Mod.Hooks.CreateHook<ExpiredFn>(Expired, a).Activate());
        // COMMAND update 0x140049970 (state table 0x140A24C10 = {init, update, name} x 42; 0x14004A050 is TARGET)
        Mod.Scan("48 89 5C 24 20 57 48 83 EC 30 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 15 ?? ?? ?? ?? 48 8B 82 E8 14 00 00",
            "CommandUpdate (baton)", a =>
            {
                // R1 release branch: mov edx, 0x21 (+0x241), call CreateTask (+0x287), call QueueTask (+0x29B)
                if (*(byte*)(a + 0x241) == 0xBA && *(int*)(a + 0x242) == 0x21 && *(byte*)(a + 0x287) == 0xE8 && *(byte*)(a + 0x29B) == 0xE8)
                {
                    _createTask = Mod.Hooks.CreateWrapper<CreateTaskFn>(Mod.RipTarget(a + 0x288), out _);
                    _queueTask = Mod.Hooks.CreateWrapper<QueueTaskFn>(Mod.RipTarget(a + 0x29C), out _);
                }
                else Mod.Error("baton pass: COMMAND camera task layout differs, camera will not follow the receiver");
                _cmd = Mod.Hooks.CreateHook<StateFn>(Command, a).Activate();
            });
        Mod.Scan("48 8B C4 66 44 89 48 20 66 89 48 08 53 57 41 54 41 55 48 81 EC F8 00 00 00 48 89 68 10 48 8D 0D",
            "DamageCalc (baton)", a => _dmg = Mod.Hooks.CreateHook<Damage>(Dmg, a).Activate());
        Mod.Scan("F6 83 98 00 00 00 02 74 ?? 48 8B 8B 60 0C 00 00 4C 8D 44 24 58 33 D2 E8 ?? ?? ?? ?? 85 C0 75 ?? 48 8D 54 24 58 48 8B CB E8 ?? ?? ?? ?? 48 8D 54 24 50 48 8D 4C 24 58 E8",
            "CursorPos (baton)", a =>
            {
                if (*(byte*)(a + 0xAB) != 0xE8) { Mod.Error("baton pass: cursor draw call differs, no receiver marker"); return; }
                _bonePos = Mod.Hooks.CreateWrapper<BonePosFn>(Mod.RipTarget(a + 0x18), out _);
                _unitPos = Mod.Hooks.CreateWrapper<UnitPosFn>(Mod.RipTarget(a + 0x29), out _);
                _project = Mod.Hooks.CreateWrapper<ProjectFn>(Mod.RipTarget(a + 0x38), out _);
                _cursorDraw = Mod.Hooks.CreateWrapper<CursorDrawFn>(Mod.RipTarget(a + 0xAC), out _);
                _mark = System.Runtime.InteropServices.Marshal.AllocHGlobal(0x40);
                _markUnit = System.Runtime.InteropServices.Marshal.AllocHGlobal(0x1000);
                new Span<byte>((void*)_markUnit, 0x1000).Clear();
            });
        Mod.Scan("40 57 41 57 48 81 EC 88 00 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 44 24 68 48 8D 0D ?? ?? ?? ?? 4C 8B FA E8 ?? ?? ?? ?? 49 8B 47 28 48 8B 78 48",
            "CursorModule (baton)", a => _cursorMod = Mod.Hooks.CreateHook<CursorModFn>(CursorModule, a).Activate());
        if (Mod.Cfg.BatonPassHint || Mod.Cfg.WeakTags)
            Mod.Scan("48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 70 0F 29 74 24 60 48 8D 0D ?? ?? ?? ?? 0F 29 7C 24 50 41 8B F1 44 0F 29 44 24 40 0F 28 F2 44 0F 28 C0 0F 28 F9 E8 ?? ?? ?? ?? 0F B7 05",
                "TextDraw (baton hint)", a =>
                {
                    var fn = Mod.Hooks.CreateWrapper<TextFn>(a, out _);
                    if (Mod.Cfg.WeakTags)
                    {
                        _weakTextFn = fn;
                        _txtWeak = System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi("WEAK");
                    }
                    if (!Mod.Cfg.BatonPassHint) return;
                    _text = fn;
                    _txtAvail = System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi("BATON PASS AVAILABLE");
                    _txtSpeed = System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi("R3 / F3: SPEED UP");
                });
    }

    static nint CursorModule(nint a, nint sel)
    {
        nint r = _cursorMod!.OriginalFunction(a, sel);
        try
        {
            if (_chooser != 0 && _cursorDraw != null && sel != 0) DrawMarker(sel);
            if (_chooser != 0 && _weakTextFn != null && _project != null) DrawWeak();
            if (_cutT0 != 0 && sel != 0) DrawCutIn(sel);
            if (_text != null && _chooser == 0 && _cutT0 == 0 && !BattleSwap.Choosing && sel != 0 && Environment.TickCount64 - _hintTick < 150) DrawHint(sel);
        }
        catch (Exception e) { Mod.Error("baton pass (marker): " + e.Message); }
        return r;
    }

    // Hints above the command menu. Own sprites in c_main01x2.spr, falls back to text if they're missing.
    const float HintX = 8f, HintY = 110f, RowDy = 9.5f, IconDx = 1.2f, IconDy = 0.7f, HS = 0.75f;
    const int SprBaton = 501, SprStickL = 512, SprStickR = 518, SprKeyB = 521, SprKeyF3 = 522;
    const int SprSwap = 524, SprL2 = 529, SprKeyV = 532;   // battle swap row
    static readonly int[] SprSpeed = { 504, 509, 510, 511 };
    static void DrawHint(nint sel)
    {
        nint h = *(nint*)(sel + 0x28);
        nint c = h == 0 ? 0 : *(nint*)(h + 0x48);
        if (c == 0 || !Mod.Cfg.HintSprites || !WeakTags.CanDraw)
        {
            if (Mod.Cfg.BattleSpeed > 1) _text!(10 * 2, 130 * 2, 0, 0xFFFFFFC8, 0, 1, _txtSpeed, 0);
            if (_hintAvail) _text!(10 * 2, 117 * 2, 0, 0xFFE600FF, 0, 1, _txtAvail, 0);
            return;
        }
        long s0 = *(long*)(c + 4), s1 = *(long*)(c + 0xC);
        *(long*)(c + 4) = 0; *(long*)(c + 0xC) = 0;
        try
        {
            bool pad = Pad.UsingPad;
            float y = HintY;
            if (_hintAvail)
            {
                Row(c, SprBaton, y, pad ? (Mod.Cfg.BatonPassButton == 0x0004 ? SprStickR : SprStickL)
                                       : (Mod.Cfg.BatonPassKey == 0x42 ? SprKeyB : -1));
                y += RowDy;
            }
            if (Mod.Cfg.BattleSwap && Environment.TickCount64 - BattleSwap.HintTick < 150)
            {
                Row(c, SprSwap, y, pad ? (Mod.Cfg.BattleSwapButton == 0x0100 ? SprL2 : -1) : (Mod.Cfg.BattleSwapKey == 0x56 ? SprKeyV : -1));
                y += RowDy;
            }
            if (Mod.Cfg.BattleSpeed > 1)
                Row(c, SprSpeed[Math.Clamp(BattleSpeed.Current, 1, 4) - 1], y, pad ? SprStickR : (Mod.Cfg.SpeedKey == 0x72 ? SprKeyF3 : -1));
        }
        finally { *(long*)(c + 4) = s0; *(long*)(c + 0xC) = s1; }
    }

    static void Row(nint c, int panel, float y, int icon)
    {
        WeakTags.DrawScaled(c, WeakTags.Bank, panel, HintX, y, HS, HS, 0xFF, 0xFFFFFF);
        if (icon >= 0) WeakTags.DrawScaled(c, WeakTags.Bank, icon, HintX + IconDx, y + IconDy, HS, HS, 0xFF, 0xFFFFFF);
    }

    const float CutC = 32f;   // face sprite canvas centre (1x units)
    static float Ease(float t) { t = Math.Clamp(t, 0f, 1f); return 1 - (1 - t) * (1 - t) * (1 - t); }
    static float Lerp(float a, float b, float t) => a + (b - a) * t;

    static void Face(nint c, int bank, float cx, float cy, float s, float a)
    {
        if (a <= 0) return;
        int al = (int)Math.Min(255, a);
        WeakTags.DrawScaled(c, bank, 2, cx - CutC * s + 3, cy - CutC * s + 3, s, s, (int)(al * 0.85f), 0x000000);
        float o = s * 1.07f;
        WeakTags.DrawScaled(c, bank, 2, cx - CutC * o, cy - CutC * o, o, o, al, 0xFFE600);
        WeakTags.DrawScaled(c, bank, 1, cx - CutC * s, cy - CutC * s, s, s, al, 0xFFFFFF);
    }

    // ~1 s: giver face slides in from the left, receiver from the right, burst on the hand-off, the receiver
    // takes the centre and fades.
    static void DrawCutIn(nint sel)
    {
        float t = (float)((System.Diagnostics.Stopwatch.GetTimestamp() - _cutT0) / (double)System.Diagnostics.Stopwatch.Frequency);
        if (t > 1.05f || t < 0) { _cutT0 = 0; return; }
        nint h = *(nint*)(sel + 0x28);
        nint c = h == 0 ? 0 : *(nint*)(h + 0x48);
        if (c == 0) return;
        long s0 = *(long*)(c + 4), s1 = *(long*)(c + 0xC);
        *(long*)(c + 4) = 0; *(long*)(c + 0xC) = 0;
        try
        {
            const float S = 2.2f, cy = 135f;
            float gx, ga = 255;
            if (t < 0.2f) gx = Lerp(-80, 170, Ease(t / 0.2f));
            else if (t < 0.45f) gx = 170 + 8 * (t - 0.2f) / 0.25f;
            else { gx = Lerp(178, -60, Ease((t - 0.45f) / 0.3f)); ga = 255 * (1 - (t - 0.45f) / 0.3f); }
            float rx, rs = S, ra = 255;
            if (t < 0.2f) rx = Lerp(560, 310, Ease(t / 0.2f));
            else if (t < 0.45f) rx = 310 - 8 * (t - 0.2f) / 0.25f;
            else { float k = Ease((t - 0.45f) / 0.25f); rx = Lerp(302, 240, k); rs = Lerp(S, 2.7f, k); }
            if (t > 0.8f) ra = 255 * (1 - (t - 0.8f) / 0.25f);
            if (t >= 0.18f && t < 0.5f)
            {
                float k = (t - 0.18f) / 0.32f, bs = S * (1 + 0.9f * k);
                WeakTags.DrawScaled(c, _cutR, 2, 240 - CutC * bs, cy - CutC * bs, bs, bs, (int)(200 * (1 - k)), 0xFFE600);
            }
            Face(c, _cutG, gx, cy, S, ga);
            Face(c, _cutR, rx, cy, rs, ra);
        }
        finally { *(long*)(c + 4) = s0; *(long*)(c + 0xC) = s1; }
    }

    // Game target ring on the current pick (private cursor state, restarted on every new pick).
    static void DrawMarker(nint sel)
    {
        if (_cands.Count == 0 || _sel >= _cands.Count) return;
        nint h = *(nint*)(sel + 0x28);
        nint c2d = h == 0 ? 0 : *(nint*)(h + 0x48);
        if (c2d == 0 || (*(byte*)c2d & 1) == 0) return;
        nint pick = _cands[_sel];
        nint u = *(nint*)(pick + 0x38);
        if (u == 0) return;
        if (pick != _markFor)
        {
            new Span<byte>((void*)_mark, 0x40).Clear();
            *(ushort*)(_mark + 2) = 1;                       // appear
            _markFor = pick;
        }
        float* p = stackalloc float[4];
        if (!ScreenPos(u, p)) return;
        long s0 = *(long*)(c2d + 4), s1 = *(long*)(c2d + 0xC);
        *(long*)(c2d + 4) = 0; *(long*)(c2d + 0xC) = 0;
        // _cursorDraw reads r14+0xCF0 (stats) for the target reticle HP bar while writing cursor animation only to r14+0xCB8.
        *(nint*)(_markUnit + 0xCF0) = *(nint*)(u + 0xCF0);
        try { _cursorDraw!(h, _mark, _markUnit, (nint)p); }
        finally { *(nint*)(_markUnit + 0xCF0) = 0; *(long*)(c2d + 4) = s0; *(long*)(c2d + 0xC) = s1; }
        if (Mod.Cfg.Debug && _markLog++ % 120 == 0)
            Mod.Debug($"baton marker: unit {*(ushort*)(u + 0xA4)} at {p[0]:0.#},{p[1]:0.#} state {*(ushort*)(_mark + 2)} flags 0x{*(ushort*)(_mark + 0x14):X}");
    }

    // Screen position (1x battle units) of the unit, as the target cursor module computes it: bone 0 of its
    // model, else the unit position. False when off screen.
    static bool ScreenPos(nint u, float* p, int point = 0)
    {
        float* w = stackalloc float[8];
        bool got = false;
        nint model = *(nint*)(u + 0xC60);
        if ((*(byte*)(u + 0x98) & 2) != 0 && model != 0) got = _bonePos!(model, point, (nint)w) != 0;
        if (!got && point != 0 && (*(byte*)(u + 0x98) & 2) != 0 && model != 0) got = _bonePos!(model, 0, (nint)w) != 0;
        if (!got) _unitPos!(u, (nint)w);
        return _project!((nint)w, (nint)p) != 0;
    }

    // WEAK (yellow, dark shadow) above every chooser candidate flagged when the chooser opened.
    static void DrawWeak()
    {
        float* p = stackalloc float[4];
        for (int i = 0; i < _cands.Count && i < _candWeak.Count; i++)
        {
            if (!_candWeak[i]) continue;
            nint u = *(nint*)(_cands[i] + 0x38);
            if (u == 0 || !ScreenPos(u, p, 2)) continue;
            float x = p[0], y = p[1] + WeakDy;
            _weakTextFn!(x + 1.5f, y + 1.5f, 0, 0x000000C0, 0, 1, _txtWeak, TextCentre);
            _weakTextFn!(x, y, 0, 0xFFE600FF, 0, 1, _txtWeak, TextCentre);
        }
    }

    static nint Stats(nint ctx) { nint u = *(nint*)(ctx + 0x38); return u == 0 ? 0 : *(nint*)(u + 0xCF0); }
    static byte Side(nint ctx) { nint u = *(nint*)(ctx + 0x38); return u == 0 ? (byte)0xFF : *(byte*)(u + 0xA2); }

    static void CheckBattle()
    {
        nint g = BossRules.CurrentG();
        if (g == _battle) return;
        _battle = g; _chain.Clear(); _level.Clear(); _chooser = 0; _cands.Clear(); _receiver = _giver = 0; _cutT0 = 0;
        _waitRelease = false; _blockUntil = 0;
        _focus = 0; _dups.Clear(); _dupHead.Clear(); _batonTurn.Clear();
        if (g != 0) DumpUnits(g, "battle start");
    }

    // Input is read once per frame in FrameTick (BattleSpeed frame hook) and latched until the next COMMAND update:
    // the COMMAND update is not guaranteed to run on the frame of the press. A latch with no COMMAND update during a
    // whole frame is dropped (no late pass after the menu closed).
    static bool _latch, _cmdSeen;
    static int _cmdCalls;

    static bool Pressed() { bool r = _latch; _latch = false; return r; }

    internal static bool ShouldBlockInput()
    {
        if (_chooser != 0) return true;
        if (_waitRelease)
        {
            if ((Pad.RawHeld & (BlockMask | (uint)Mod.Cfg.BatonPassButton)) == 0) _waitRelease = false;
            else return true;
        }
        return Environment.TickCount64 < _blockUntil;
    }

    // Once per frame, from the BattleSpeed frame hook.
    public static void FrameTick()
    {
        if (_cmd == null) return;
        // The next battle can get the same G address, so "g != _battle" alone misses a new battle: forget everything
        // while no battle runs (a battle won during a baton turn left freed units behind).
        if (BossRules.CurrentG() == 0) CheckBattle();
        uint pad = Pad.ChooserHeld();
        bool key = (GetAsyncKeyState(Mod.Cfg.BatonPassKey) & 0x8000) != 0;
        bool edge = ((pad & (uint)Mod.Cfg.BatonPassButton) != 0 && (_prevPad & (uint)Mod.Cfg.BatonPassButton) == 0) || (key && !_prevKey);
        _navEdge |= pad & ~_prevPad;
        _prevPad = pad; _prevKey = key;
        if (!_cmdSeen)
        {
            _latch = false;
            // the receiver left COMMAND (or never got there) mid camera move: finish it so the preview is not stuck
            if (_focus != 0 && _focusStep > 0) { CamTask(_focus, 0x21); _focus = 0; }
        }
        _cmdSeen = false;
        nint g = BossRules.CurrentG();
        if (_focusAfter != 0 && (g == 0 || (*(uint*)(g + 0xC) & 0x80000) != 0)) _focusAfter = 0;
        if (!edge || g == 0) return;
        _latch = true;
        if (!Mod.Cfg.Debug) return;
        var sb = new System.Text.StringBuilder($"baton probe: {(key ? "key" : "pad")}, command updates since last press {_cmdCalls}, extra list {(*(nint*)(g + 0x3F8) == 0 ? 0 : 1)}:");
        int n = 0;
        for (nint c = *(nint*)(g + 0x1C0); c != 0 && n < 12; c = *(nint*)(c + 0x520), n++)
            sb.Append($" [state {*(ushort*)(c + 0xC)} side {Side(c)} more {*(byte*)(c + 0x30)}]");
        Mod.Debug(sb.ToString());
        _cmdCalls = 0;
    }

    // Last COMMAND update (ms tick) and its ctx: proof that the battle menus are live (WeakTags.StatusRow).
    internal static long LastCommandTick;
    internal static nint LastCommandCtx;

    // True while the command wheel itself is the open battle menu. COMMAND also updates under the Persona, skill
    // and item menus. Same check as the game's 0x1400E3180: menu stack top [c+0x130] == root entry c+0x140.
    internal static bool AtCommandWheel(nint g)
    {
        nint msg = g == 0 ? 0 : *(nint*)(g + 0x14E8);
        nint c = msg == 0 ? 0 : *(nint*)(msg + 0x48);
        return c != 0 && *(nint*)(c + 0x130) == c + 0x140;
    }

    static nint Command(nint ctx)
    {
        LastCommandTick = Environment.TickCount64; LastCommandCtx = ctx;
        _cmdCalls++; _cmdSeen = true;
        try
        {
            CheckBattle();
            if (_focusAfter != 0 && ctx != _focusAfter && _focus == 0)
            {
                _focusAfter = 0; _focus = ctx; _focusStep = 0;
                Mod.Trace("battle swap: camera to next actor (COMMAND)");
            }
            if (ctx == _focus)
            {
                _focusStep++;
                if (_focusStep == 1) CamTask(ctx, 0x28);
                else if (_focusStep >= FocusBackAt) { CamTask(ctx, 0x21); _focus = 0; }
            }
            nint g = _battle;
            bool wheel = AtCommandWheel(g), press = Pressed() && wheel;
            if (_chooser != 0)
            {
                if (ctx != _chooser || g == 0) { _chooser = 0; _cands.Clear(); }
                else return Choose(g, ctx, press);
            }
            if (press) Mod.Debug($"baton pass: press seen by COMMAND, state {*(ushort*)(ctx + 0xC)} side {Side(ctx)} more {*(byte*)(ctx + 0x30)}");
            if (g != 0 && Side(ctx) == 0 && _text != null)
            {
                _hintTick = Environment.TickCount64;
                _hintAvail = false;
                if (wheel && *(byte*)(ctx + 0x30) > 0 && *(nint*)(g + 0x3F8) == 0) { Allies(g, ctx, _hintCands); _hintAvail = _hintCands.Count > 0; }
            }
            if (g != 0 && Side(ctx) == 0)
            {
                // a command that is not the current receiver's starts a new chain (with "not in the
                // chain" here, a chain of all 3 members never reset and every later press found no ally)
                if (ctx != _receiver && ctx != _giver && *(byte*)(ctx + 0x30) == 0) { _chain.Clear(); _level.Clear(); _receiver = 0; _giver = 0; }
                if (press) Mod.Debug($"baton pass: pressed, One More {*(byte*)(ctx + 0x30)}, extra-turn list {(*(nint*)(g + 0x3F8) == 0 ? "empty" : "busy")}");
                if (press && *(byte*)(ctx + 0x30) > 0 && *(nint*)(g + 0x3F8) == 0 && !BattleSwap.Choosing)
                {
                    Allies(g, ctx, _cands);
                    if (_cands.Count == 0) Mod.Debug("baton pass: no able ally in STANDBY");
                    else
                    {
                        _chooser = ctx; _sel = 0; _camStep = 0; _navEdge = 0; _markFor = 0;
                        _candWeak.Clear();
                        foreach (nint c in _cands) _candWeak.Add(_weakTextFn != null && WeakTags.HasWeakSkill(g, Stats(c)));
                        Mod.Debug($"baton pass: choose receiver ({_cands.Count} able, {_candWeak.FindAll(w => w).Count} with a Weak skill)");
                        DumpUnits(g, "chooser");
                        return 1;
                    }
                }
            }
        }
        catch (Exception e) { Mod.Error("baton pass: " + e.Message); }
        return _cmd!.OriginalFunction(ctx);
    }

    // Chooser step (giver's COMMAND update while choosing; the menu's own update is not run).
    static nint Choose(nint g, nint ctx, bool press)
    {
        uint e = _navEdge; _navEdge = 0;
        // camera preview of the current pick: 0x28 now, 0x21 a few updates later (same pair as the R1 preview)
        nint pick = _cands[_sel];
        if (_camStep == 0) CamTask(pick, 0x28);
        if (_camStep++ == FocusBackAt) CamTask(pick, 0x21);
        if ((e & PadBack) != 0)
        {
            _chooser = 0; _cands.Clear();
            _waitRelease = true; _blockUntil = Environment.TickCount64 + 160;
            CamTask(ctx, 0x28); CamTask(ctx, 0x21);
            Mod.Debug("baton pass: cancelled");
            return 1;
        }
        int d = (e & (PadRight | PadDown)) != 0 ? 1 : (e & (PadLeft | PadUp)) != 0 ? -1 : 0;
        if (d != 0 && _cands.Count > 1)
        {
            if (_camStep <= FocusBackAt) CamTask(pick, 0x21);
            _sel = (_sel + d + _cands.Count) % _cands.Count;
            _camStep = 0;
            return 1;
        }
        if (press || (e & PadOk) != 0)
        {
            if (_camStep <= FocusBackAt) CamTask(pick, 0x21);
            _chooser = 0; _cands.Clear();
            _waitRelease = true; _blockUntil = Environment.TickCount64 + 160;
            if (Pass(g, ctx, pick)) return 1;
        }
        return 1;
    }

    static bool Pass(nint g, nint ctx, nint b)
    {
        // must still be valid: giver at the head with One More, receiver able in STANDBY
        if (*(byte*)(ctx + 0x30) == 0 || *(ushort*)(b + 0xC) != 1 || *(nint*)(g + 0x3F8) != 0) { Mod.Debug("baton pass: state changed, no pass"); return false; }
        // SetState only requests END; END init runs later and moves the giver (head) to the back (0x1400AF9C0).
        // Put a receiver copy right behind the giver now, so it is the head once END has run, before the scheduler
        // can start anyone else (waiting loses the race).
        if (!InsertAt(g, 1, b)) { Mod.Debug("baton pass: queue full, no pass"); return false; }
        _dups.Add(b); _batonTurn[b] = Stats(b); _focus = b; _focusStep = 0; _receiver = b; _giver = ctx;
        _chain.Add(ctx); _chain.Add(b);
        int lvl = Math.Min(_chain.Count - 1, Mod.Cfg.BatonPassDamage.Length);
        nint bs = Stats(b);
        if (bs != 0) _level[bs] = lvl;
        nint gs = Stats(ctx);
        if (gs != 0) _level.Remove(gs);
        *(byte*)(ctx + 0x30) = 0;
        BattleSwap.CloseMenu(g);
        _setState!(ctx, 37);
        if (Mod.Cfg.BatonPassCutIn)
        {
            int gm = *(ushort*)(*(nint*)(ctx + 0x38) + 0xA4), rm = *(ushort*)(*(nint*)(b + 0x38) + 0xA4);
            if (gm is >= 1 and <= 8 && rm is >= 1 and <= 8) { _cutG = gm - 1; _cutR = rm - 1; _cutT0 = System.Diagnostics.Stopwatch.GetTimestamp(); }
        }
        Mod.Info($"Baton Pass -> unit {*(ushort*)(*(nint*)(b + 0x38) + 0xA4)} (level {lvl})");
        return true;
    }

    // Debug: every action ctx of the battle (list G+0x1C0) and the turn queue.
    static void DumpUnits(nint g, string why)
    {
        if (!Mod.Cfg.Debug) return;
        var sb = new System.Text.StringBuilder($"units ({why}) G=0x{g:X}:");
        int n = 0;
        for (nint c = *(nint*)(g + 0x1C0); c != 0 && n < 32; c = *(nint*)(c + 0x520), n++)
        {
            nint u = *(nint*)(c + 0x38);
            nint st = u == 0 ? 0 : *(nint*)(u + 0xCF0);
            sb.Append($" [ctx 0x{c:X} unit 0x{u:X} side {(u == 0 ? -1 : *(byte*)(u + 0xA2))} id {(u == 0 ? -1 : *(ushort*)(u + 0xA4))} f20 0x{*(uint*)(c + 0x20):X} st {*(ushort*)(c + 0xC)}" +
                      (st == 0 ? "" : $" member {*(ushort*)(st + 2)} hp {*(ushort*)(st + 8)} sf 0x{*(uint*)(st + 0xC):X}") + "]");
        }
        sb.Append(" queue:");
        nint* q = Q(g);
        for (int k = 0; k < QueueSlots && q[k] != 0; k++) sb.Append($" 0x{q[k]:X}");
        Mod.Debug(sb.ToString());
    }

    const int Queue = 0x398, QueueSlots = 12;
    static readonly HashSet<nint> _dups = new();     // receivers put at the queue head (second copy to remove later)

    static nint* Q(nint g) => (nint*)(g + Queue);
    static readonly HashSet<nint> _dupHead = new();  // copies that have been the head (baton turn started)

    // Battle camera task, as the COMMAND R1 preview does (0x28 = preview, 0x21 = back to the actor).
    static void CamTask(nint ctx, int type)
    {
        nint t = _createTask == null ? 0 : _createTask(ctx, type);
        if (t != 0) { *(nint*)(t + 0xA0) = *(nint*)ctx; _queueTask!(t, 0); }
    }

    // Able party members other than the giver, in queue order (each once); none while the giver has a status ailment.
    static void Allies(nint g, nint from, List<nint> into)
    {
        into.Clear();
        nint fs = Stats(from);
        if (fs == 0 || (*(uint*)(fs + 0xC) & 0x1FF) != 0) return;   // an ailing giver cannot pass (hint hidden too)
        nint* q = Q(g);
        for (int k = 0; k < QueueSlots; k++)
        {
            nint c = q[k];
            if (c == 0) break;
            if (c == from || Side(c) != 0 || _chain.Contains(c) || into.Contains(c)) continue;
            if ((*(uint*)(c + 0x20) & 9) != 9) continue;        // active unit
            if (*(ushort*)(c + 0xC) != 1) continue;             // STANDBY
            nint s = Stats(c);
            if (s == 0 || (*(uint*)(s + 0xC) & 0x1801FF) != 0 || *(ushort*)(s + 8) == 0) continue; // dead / down / ailment
            into.Add(c);
        }
    }

    static bool InsertAt(nint g, int at, nint b)
    {
        nint* q = Q(g);
        if (q[QueueSlots - 1] != 0) return false;           // full
        for (int k = QueueSlots - 1; k > at; k--) q[k] = q[k - 1];
        q[at] = b;
        return true;
    }

    // After a baton turn ends (copy no longer at the head), drop the copy END moved to the back.
    static void RemoveCopies(nint g)
    {
        if (_dups.Count == 0) return;
        nint* q = Q(g);
        foreach (nint b in _dups.ToArray())
        {
            // The scheduler can run before END has moved the giver out ([A, B, B, ...]): only a copy that has
            // been the head and is no longer the head is finished (otherwise it is removed too early).
            if (q[0] == b) { _dupHead.Add(b); continue; }       // baton turn (or its One More) running
            if (!_dupHead.Contains(b)) continue;                // baton turn not started yet
            int first = -1, last = -1;
            for (int k = 0; k < QueueSlots && q[k] != 0; k++) if (q[k] == b) { if (first < 0) first = k; last = k; }
            if (last > first)
            {
                for (int k = last; k < QueueSlots - 1; k++) q[k] = q[k + 1];
                q[QueueSlots - 1] = 0;
                Mod.Debug($"baton pass: extra queue copy of unit {*(ushort*)(*(nint*)(b + 0x38) + 0xA4)} removed");
            }
            _dups.Remove(b); _dupHead.Remove(b);
            // the last receiver's turn is over: the chain ends here (its damage bonus too)
            if (b == _receiver) { _receiver = _giver = 0; _chain.Clear(); _level.Clear(); }
        }
    }

    // Buff turns: a turn's END update (0x14005EE10) lowers the turns left (stats+0x25..0x2C, 16 nibbles) of every buff once
    // no One More is left, and START drops buffs that are at 0 (0x1400D1810 = first expired index, -1 none). A baton turn
    // is an extra turn, so the receiver paid twice per round. It now leaves the counters alone; the own turn still counts.
    [Function(CallingConventions.Microsoft)] public delegate sbyte ExpiredFn(nint stats);
    static IHook<StateFn>? _turnEnd;
    static IHook<ExpiredFn>? _expired;
    static readonly Dictionary<nint, nint> _batonTurn = new();   // receiver -> stats, until the baton turn has ended

    static nint TurnEnd(nint ctx)
    {
        nint st = _batonTurn.ContainsKey(ctx) ? Stats(ctx) : 0;
        if (st == 0) return _turnEnd!.OriginalFunction(ctx);
        ulong turns = *(ulong*)(st + 0x25);
        int ended = *(int*)(ctx + 0x28);                    // END counts it up when it finishes (the update can wait some frames)
        nint r = _turnEnd!.OriginalFunction(ctx);
        if (*(int*)(ctx + 0x28) != ended && *(ushort*)(ctx + 0x30) == 0)   // no One More / extra action left: baton turn over
        {
            Mod.Debug($"baton pass: buff turns kept 0x{turns:X} (END wrote 0x{*(ulong*)(st + 0x25):X})");
            *(ulong*)(st + 0x25) = turns;
            _batonTurn.Remove(ctx);
        }
        return r;
    }

    static sbyte Expired(nint stats)
    {
        if (_batonTurn.ContainsValue(stats)) return -1;     // stored value: never read a unit here, it can be freed
        return _expired!.OriginalFunction(stats);
    }

    static nint Scheduler()
    {
        try
        {
            nint g = BossRules.CurrentG();
            if (g == 0 || g != _battle) { _focus = 0; _dups.Clear(); _dupHead.Clear(); _batonTurn.Clear(); }
            else
            {
                RemoveCopies(g);
            }
        }
        catch (Exception e) { Mod.Error("baton pass (scheduler): " + e.Message); }
        return _sched!.OriginalFunction();
    }

    // stats+0x14: 0x80000 Power Charge, 0x100000 Mind Charge. Skill row +5: 1 physical (St), 2 magic (Ma), the same test as
    // the damage calc (0x1400D1EE2).
    static bool Charged(int skill, nint atk)
    {
        uint f = *(uint*)(atk + 0x14);
        int stat = SkillExpand.StatOf(skill);
        return stat == 1 ? (f & 0x80000) != 0 : stat == 2 && (f & 0x100000) != 0;
    }

    static int Dmg(ushort skill, nint atk, nint tgt, ushort a4, ushort a5, ushort a6, int flags, byte kind)
    {
        int r = _dmg!.OriginalFunction(skill, atk, tgt, a4, a5, a6, flags, kind);
        // r < 0 = damage (the calc returns -damage, +heal)
        if (r < 0 && atk != 0 && _level.TryGetValue(atk, out int lvl) && lvl > 0 && !Charged(skill, atk))
            r = (int)(r * Mod.Cfg.BatonPassDamage[lvl - 1]);
        GameOverLog.Hit(skill, atk, tgt, r);
        return r;
    }
}
