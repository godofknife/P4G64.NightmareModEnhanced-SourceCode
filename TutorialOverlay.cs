// Nightmare Guide on F1. Drawn with the game's own rectangle and text functions (960x540).
using System.Runtime.InteropServices;
using System.Text.Json;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class TutorialOverlay
{
    [Function(CallingConventions.Microsoft)] public delegate void DrawRectFn(nint rgba, nint rect, float z, int setupState);
    [Function(CallingConventions.Microsoft)] public delegate int TextFn(float x, float y, float z, uint rgba, byte a5, byte fontId, nint asciiText, int a8);

    [Function(CallingConventions.Microsoft)] public delegate nint FindFn(nint bndrhn, nint path, nint finfo, int* exist);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hWnd, out uint pid);

    record struct Entry(nint Title, nint Key, nint Desc1, nint Desc2);
    record struct Page(nint Title, nint Counter, Entry[] Entries);
    sealed class SeenState { public bool Battle { get; set; } public bool Status { get; set; } public bool Fusion { get; set; } }

    const int PageBattleControls = 4, PageStatus = 6, PageVelvet = 8;
    const int TrigBattle = 0, TrigStatus = 1, TrigFusion = 2, TriggerHoldFrames = 10;
    const uint ColDark = 0x141418FF, ColYellow = 0xFFE000FF, ColCyan = 0x8CE6FFFF, ColWhite = 0xE8EAF0FF, ColMuted = 0x9AA3B2FF;
    // Layout (960x540 virtual). Card 60..900 x 22..518; entries from EntryY0, EntryH apart.
    const float CardX = 60f, CardY = 22f, CardW = 840f, CardH = 496f, HeadH = 44f, TextX = 96f, KeyX = 600f,
                EntryY0 = 82f, EntryH = 78f, TitleDy = 0f, Desc1Dy = 24f, Desc2Dy = 44f;

    static DrawRectFn? _drawRect;
    static TextFn? _text;
    static nint _rgbaBuf, _rectBuf, _footerKeyPtr, _footerPadPtr;
    static Page[] _pages = Array.Empty<Page>();
    static SeenState _seen = new();
    static string _statePath = "";
    static bool _ready, _waitRelease;
    static int _page, _battleStreak, _statusStreak, _fusionStreak;
    static bool _statusSeenThisFrame, _fusionSeenThisFrame;
    // Welcome popup on New Game. Loading title/mode_init.arc means a new game was started.
    // Title state: 16 / 17 internet popup, 5 difficulty box, 7 Yes / No, 8 confirmed.
    const int WelcomeDelayFrames = 40;   // FrameTick runs ~120/s: list visible first
    const long WelcomeMinShowMs = 2500;  // otherwise a fast press closes the card at once
    static long _welcomeShownAt;
    static IHook<FindFn>? _find;
    static IAsmHook? _stateHook;
    static nint _titleState;             // 1 byte, title mode state copied by the asm hook (0xFF = none yet)
    static int _welcomeStage;            // 0 idle, 1 armed (mode_init.arc loaded on New Game)
    static int _lastTitleState = -1;
    static bool _welcome;
    static int _welcomeIn;
    static nint _wTitle, _wL1, _wL2, _wL3, _wL4, _wFootKey, _wFootPad;
    static bool _prevToggle, _prevLeft, _prevRight, _prevClose;

    internal static bool IsOpen { get; private set; }
    internal static bool ShouldBlockInput() => IsOpen || _waitRelease;
    internal static void NotifyStatus() => _statusSeenThisFrame = true;
    internal static void NotifyFusion() => _fusionSeenThisFrame = true;
    // Draws ASCII text (960 x 540 virtual space) through the game's TextDraw; no-op until it is found.
    internal static void Text(float x, float y, uint rgba, byte font, nint ascii) => _text?.Invoke(x, y, 0f, rgba, 0, font, ascii, 0);

    public static void Start()
    {
        if (!Mod.Cfg.TutorialOverlay) return;
        _statePath = Path.Combine(Mod.ModDir, "NightmareTutorials.json");
        LoadState();

        Mod.Scan("4C 8B DC 53 55 48 81 EC D8 00 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 A0 00 00 00 49 89 73 18 49 89 7B 20",
            "TutorialDrawRect2D", a => _drawRect = Mod.Hooks.CreateWrapper<DrawRectFn>(a, out _));
        Mod.Scan("48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 70 0F 29 74 24 60 48 8D 0D ?? ?? ?? ?? 0F 29 7C 24 50 41 8B F1 44 0F 29 44 24 40 0F 28 F2 44 0F 28 C0 0F 28 F9 E8 ?? ?? ?? ?? 0F B7 05",
            "TutorialTextDraw", a => _text = Mod.Hooks.CreateWrapper<TextFn>(a, out _));

        _titleState = Marshal.AllocHGlobal(1);
        *(byte*)_titleState = 0xFF;
        Mod.Scan("48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 40 49 8B F9 49 8B D8 48 8B F2 48 8B E9 4D 85 C9 74 04 41 83 21 00",
            "criFsBinder_Find (new game hint)", a => _find = Mod.Hooks.CreateHook<FindFn>(Find, a).Activate());
        // movsx rax, word [rdi] / cmp eax, 0x13 (7 bytes, no branch) at the title state switch.
        Mod.Scan("48 0F BF 07 83 F8 13 0F 87 ?? ?? ?? ?? 48 8D 15 ?? ?? ?? ?? 41 BE 02 00 00 00 8B 8C 82",
            "title state switch (new game hint)", a => _stateHook = Mod.Hooks.CreateAsmHook(new[]
            {
                "use64", "push rax", "push rcx", "movzx eax, word [rdi]", $"mov rcx, {_titleState}", "mov byte [rcx], al",
                "pop rcx", "pop rax",
            }, a, AsmHookBehaviour.ExecuteFirst).Activate());

        _wTitle = Ansi("WELCOME TO NIGHTMARE");
        _wL1 = Ansi("This mod changes Persona 4 Golden in many ways:");
        _wL2 = Ansi("new battle rules, skills, controls, menus and fixes.");
        _wL3 = Ansi("Press F1 (pad: L3 + R3) to open the Nightmare Guide.");
        _wL4 = Ansi("It lists every new feature and the keys to use it.");
        _wFootKey = Ansi("F1: open the guide now       Enter / Esc: close");
        _wFootPad = Ansi("L3 + R3: open the guide now     Circle / Cross: close");
        _rgbaBuf = Marshal.AllocHGlobal(4);
        _rectBuf = Marshal.AllocHGlobal(16);
        BuildPages();
        _footerKeyPtr = Ansi("Left / Right: page     F1 / Esc: close");
        _footerPadPtr = Ansi("D-Pad or L1 / R1: page     L3 + R3 / Circle: close");
        _ready = true;
        Mod.Info($"tutorial overlay: ready ({_pages.Length} pages, F1 toggle, auto popup {(Mod.Cfg.TutorialAutoPopup ? "on" : "off")})");
    }

    static nint Ansi(string s) => Marshal.StringToHGlobalAnsi(s);

    static nint Find(nint bndrhn, nint path, nint finfo, int* exist)
    {
        try
        {
            string? s = path == 0 ? null : Marshal.PtrToStringAnsi(path);
            if (s != null && s.EndsWith("title/mode_init.arc", StringComparison.OrdinalIgnoreCase) && (Mod.Cfg.TutorialKey != 0 || Mod.Cfg.TutorialButton != 0))
            {
                _welcomeStage = 1;
                _lastTitleState = -1;
                *(byte*)_titleState = 0xFF;
                Mod.Info("tutorial overlay: new game (mode_init.arc) -> welcome hint armed");
            }
        }
        catch (Exception e) { Mod.Error("tutorial find: " + e.Message); }
        return _find!.OriginalFunction(bndrhn, path, finfo, exist);
    }

    internal static bool IsForeground()
    {
        nint hw = GetForegroundWindow();
        if (hw == 0) return false;
        GetWindowThreadProcessId(hw, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    internal static bool KeyDown(int vk) => vk is > 0 and < 256 && (GetAsyncKeyState(vk) & 0x8000) != 0;

    // Runs once per frame from BattleSpeed.FrameTick.
    public static void FrameTick()
    {
        bool statusNow = _statusSeenThisFrame; _statusSeenThisFrame = false;
        bool fusionNow = _fusionSeenThisFrame; _fusionSeenThisFrame = false;
        if (!_ready || _drawRect == null || _text == null || !Mod.Cfg.TutorialOverlay) return;

        bool fg = IsForeground();
        uint pad = Pad.RawHeld | Pad.RawStickPressed;

        uint combo = (uint)Mod.Cfg.TutorialButton;
        bool toggleDown = (fg && KeyDown(Mod.Cfg.TutorialKey)) || (combo != 0 && (Pad.UnmaskedHeld() & combo) == combo);
        bool leftDown = (fg && (KeyDown(0x25) || KeyDown(0x41) || KeyDown(0x51))) || (pad & 0x0480) != 0;   // Left/A/Q or DPad-L/L1
        bool rightDown = (fg && (KeyDown(0x27) || KeyDown(0x44) || KeyDown(0x45))) || (pad & 0x0820) != 0;  // Right/D/E or DPad-R/R1
        bool closeDown = (fg && (KeyDown(0x1B) || KeyDown(0x43) || KeyDown(0x20) || KeyDown(0x0D))) || (pad & 0x6000) != 0; // Esc/C/Space/Enter or Circle/Cross

        bool toggleEdge = toggleDown && !_prevToggle;
        bool leftEdge = leftDown && !_prevLeft;
        bool rightEdge = rightDown && !_prevRight;
        bool closeEdge = closeDown && !_prevClose;

        _prevToggle = toggleDown; _prevLeft = leftDown; _prevRight = rightDown; _prevClose = closeDown;

        if (_waitRelease)
        {
            if (Pad.UnmaskedHeld() == 0 && !toggleDown && !leftDown && !rightDown && !closeDown) _waitRelease = false;
        }

        if (IsOpen && _welcome)
        {
            if (toggleEdge) { _welcome = false; _page = 0; Mod.Info("tutorial overlay: welcome -> guide"); }
            else if (closeEdge && Environment.TickCount64 - _welcomeShownAt >= WelcomeMinShowMs)
            {
                _welcome = false; IsOpen = false; _waitRelease = true;
                Mod.Info($"tutorial overlay: welcome hint closed after {(Environment.TickCount64 - _welcomeShownAt) / 1000.0:F1} s");
            }
            return;
        }

        if (_welcomeStage == 1)
        {
            int st = *(byte*)_titleState;
            if (st != _lastTitleState)
            {
                Mod.Info($"tutorial overlay: title state {_lastTitleState} -> {st}");
                _lastTitleState = st;
                if (st == 5 || st == 6)               // "Please select the difficulty" box / list: the internet popup is done
                {
                    _welcomeStage = 0;
                    _welcomeIn = WelcomeDelayFrames;
                }
                else if (st == 8) _welcomeStage = 0;      // difficulty already confirmed without the list: give up
            }
        }

        if (!IsOpen && _welcomeIn > 0 && --_welcomeIn == 0)
        {
            _welcome = true;
            IsOpen = true;
            _welcomeShownAt = Environment.TickCount64;
            Mod.Info("tutorial overlay: welcome hint shown");
            return;
        }

        if (IsOpen)
        {
            if (leftEdge) _page = (_page + _pages.Length - 1) % _pages.Length;
            else if (rightEdge) _page = (_page + 1) % _pages.Length;
            else if (toggleEdge || closeEdge)
            {
                IsOpen = false;
                _waitRelease = true;
                Mod.Info("tutorial overlay: closed");
            }
            return;
        }

        if (toggleEdge)
        {
            OpenAt(_page, markTrigger: -1);
            Mod.Info("tutorial overlay: opened by key");
            return;
        }

        if (!Mod.Cfg.TutorialAutoPopup || _waitRelease) return;

        // Trigger 1: first real party combat turn (2+ party units and an ally on COMMAND, skipping Shadow Yosuke tutorial).
        if (!_seen.Battle && IsRealPartyCommand())
        {
            if (++_battleStreak >= TriggerHoldFrames) { OpenAt(PageBattleControls, TrigBattle); Mod.Info("tutorial overlay: auto popup (first party battle)"); return; }
        }
        else _battleStreak = 0;

        // Trigger 2: Persona Status strip open.
        if (!_seen.Status && statusNow)
        {
            if (++_statusStreak >= TriggerHoldFrames) { OpenAt(PageStatus, TrigStatus); Mod.Info("tutorial overlay: auto popup (Persona status)"); return; }
        }
        else _statusStreak = 0;

        // Trigger 3: Velvet Room Normal Fusion 1st Persona list open.
        if (!_seen.Fusion && fusionNow)
        {
            if (++_fusionStreak >= TriggerHoldFrames) { OpenAt(PageVelvet, TrigFusion); Mod.Info("tutorial overlay: auto popup (Velvet fusion)"); return; }
        }
        else _fusionStreak = 0;
    }

    static bool IsRealPartyCommand()
    {
        nint g = BossRules.CurrentG();
        if (g == 0) return false;
        int party = 0;
        bool inCmd = false;
        int n = 0;
        for (nint c = *(nint*)(g + 0x1C0); c != 0 && n < 16; c = *(nint*)(c + 0x520), n++)
        {
            nint u = *(nint*)(c + 0x38);
            if (u == 0 || *(byte*)(u + 0xA2) != 0) continue;
            party++;
            if (*(ushort*)(c + 0xC) == 5) inCmd = true;
        }
        return party >= 2 && inCmd;
    }

    static void OpenAt(int page, int markTrigger)
    {
        _page = Math.Clamp(page, 0, _pages.Length - 1);
        IsOpen = true;
        _battleStreak = _statusStreak = _fusionStreak = 0;
        if (markTrigger < 0) return;
        if (markTrigger == TrigBattle) _seen.Battle = true;
        else if (markTrigger == TrigStatus) _seen.Status = true;
        else if (markTrigger == TrigFusion) _seen.Fusion = true;
        SaveState();
    }

    // Draws the open guide page on top of the frame right before P4G flushes 2D sprites.
    public static void Draw()
    {
        if (!IsOpen || !_ready || _drawRect == null || _text == null) return;
        try
        {
            if (_welcome) { DrawWelcome(); return; }
            Rect(0f, 0f, 960f, 540f, 0, 0, 0, 170);                                   // dim the game
            Rect(CardX - 2, CardY - 2, CardW + 4, CardH + 4, 255, 224, 0, 255);        // yellow frame
            Rect(CardX, CardY, CardW, CardH, 22, 24, 32, 248);                         // card
            Rect(CardX, CardY, CardW, HeadH, 255, 224, 0, 255);                        // header
            var p = _pages[_page];
            _text(TextX - 16f, CardY + 11f, 0f, ColDark, 0, 2, p.Title, 0);
            _text(CardX + CardW - 104f, CardY + 11f, 0f, ColDark, 0, 2, p.Counter, 0);

            float y = EntryY0;
            foreach (var e in p.Entries)
            {
                Rect(TextX - 14f, y + 2f, 4f, e.Desc2 != 0 ? 62f : 42f, 255, 224, 0, 230);   // accent bar
                _text(TextX, y + TitleDy, 0f, ColYellow, 0, 2, e.Title, 0);
                if (e.Key != 0)
                {
                    Rect(KeyX - 8f, y - 2f, CardX + CardW - KeyX - 10f, 22f, 52, 58, 76, 255);   // key chip
                    _text(KeyX, y + TitleDy + 1f, 0f, ColCyan, 0, 3, e.Key, 0);
                }
                _text(TextX, y + Desc1Dy, 0f, ColWhite, 0, 3, e.Desc1, 0);
                if (e.Desc2 == AilRowMark) DrawAilRow(TextX, y + Desc2Dy);
                else if (e.Desc2 != 0) _text(TextX, y + Desc2Dy, 0f, ColWhite, 0, 3, e.Desc2, 0);
                y += EntryH;
            }

            float fy = CardY + CardH - 30f;
            Rect(CardX, fy - 6f, CardW, 1f, 255, 224, 0, 120);                         // footer line
            _text(TextX - 16f, fy, 0f, ColMuted, 0, 3, Pad.UsingPad ? _footerPadPtr : _footerKeyPtr, 0);
            float dx = CardX + CardW - 24f - 18f * _pages.Length;
            for (int i = 0; i < _pages.Length; i++)                                    // page dots
                if (i == _page) Rect(dx + 18f * i, fy + 3f, 12f, 12f, 255, 224, 0, 255);
                else Rect(dx + 18f * i + 2f, fy + 5f, 8f, 8f, 110, 116, 132, 255);
        }
        catch (Exception e) { Mod.Error("tutorial draw: " + e.Message); IsOpen = false; }
    }

    static void DrawWelcome()
    {
        const float x = 140f, y = 150f, w = 680f, h = 240f, tx = 172f;
        Rect(0f, 0f, 960f, 540f, 0, 0, 0, 150);
        Rect(x - 2, y - 2, w + 4, h + 4, 255, 224, 0, 255);
        Rect(x, y, w, h, 22, 24, 32, 248);
        Rect(x, y, w, 44f, 255, 224, 0, 255);
        _text!(tx - 12f, y + 11f, 0f, ColDark, 0, 2, _wTitle, 0);
        Rect(tx - 14f, y + 62f, 4f, 42f, 255, 224, 0, 230);
        _text(tx, y + 62f, 0f, ColWhite, 0, 3, _wL1, 0);
        _text(tx, y + 84f, 0f, ColWhite, 0, 3, _wL2, 0);
        _text(tx, y + 124f, 0f, ColYellow, 0, 2, _wL3, 0);
        _text(tx, y + 150f, 0f, ColWhite, 0, 3, _wL4, 0);
        Rect(x, y + h - 42f, w, 1f, 255, 224, 0, 120);
        _text(tx - 12f, y + h - 32f, 0f, ColMuted, 0, 3, Pad.UsingPad ? _wFootPad : _wFootKey, 0);
    }

    static void Rect(float x, float y, float w, float h, byte r, byte g, byte b, byte a)
    {
        byte* c = (byte*)_rgbaBuf;
        c[0] = r; c[1] = g; c[2] = b; c[3] = a;
        float* rc = (float*)_rectBuf;
        rc[0] = x; rc[1] = y; rc[2] = w; rc[3] = h;
        _drawRect!(_rgbaBuf, _rectBuf, 0f, 1);
    }

    static nint A(string? t) => t == null ? 0 : Ansi(t);

    static Page P(string title, params (string title, string? key, string d1, string? d2)[] es)
        => new(Ansi(title), 0, es.Select(e => new Entry(Ansi(e.title), A(e.key), Ansi(e.d1), e.d2 == AilNames ? AilRowMark : A(e.d2))).ToArray());

    // Ailment View entry: Desc2 = icon + name row. Icons = the strip labels,
    // drawn as DrawRect2D runs from AilmentIconArt.cs (no sprite bank: safe on any screen). Falls back to the plain
    // names line when the sprite buffer is past 60 %.
    const string AilNames = "Panic, Poison, Fear, Rage, Dizzy, Exhaust, Enervate, Mute.";
    static readonly nint AilRowMark = -1;
    static readonly string[] AilShort = { "Panic", "Poison", "Fear", "Rage", "Dizzy", "Exhaust", "Enervate", "Mute" };
    static nint[] _ailName = Array.Empty<nint>();
    static nint _ailNamesPtr;
    static bool _ailLogged;
    const float AilIcon = 20f, AilGap = 5f, AilSpace = 14f, AilCharW = 10.3f;

    static void DrawAilRow(float x, float y)
    {
        var (used, size) = BattleSpeed.SpriteUse();
        if (size != 0 && used > size / 10 * 6) { _text!(x, y, 0f, ColWhite, 0, 3, _ailNamesPtr, 0); return; }
        float cell = AilIcon / AilmentIconArt.N;
        for (int i = 0; i < 8; i++)
        {
            byte[] r = AilmentIconArt.Runs[i];
            for (int k = 0; k + 2 < r.Length; k += 3)
                Rect(x + r[k + 1] * cell, y - 2.5f + r[k] * cell, r[k + 2] * cell, cell, 220, 222, 228, 255);
            x += AilIcon + AilGap;
            _text!(x, y, 0f, ColWhite, 0, 3, _ailName[i], 0);
            x += AilShort[i].Length * AilCharW + AilSpace;
        }
        if (!_ailLogged && size != 0)
        {
            _ailLogged = true;
            var (u2, _) = BattleSpeed.SpriteUse();
            Mod.Info($"tutorial overlay: ailment icons drawn, sprite buffer {used * 100 / size} % -> {u2 * 100 / size} % ({u2 - used} bytes)");
        }
    }

    // Every Nightmare feature, oldest first by area. Keep lines <= 66 chars, titles <= 30, keys <= 22 (fixed columns).
    static void BuildPages()
    {
        _ailNamesPtr = Ansi(AilNames);
        _ailName = AilShort.Select(Ansi).ToArray();
        _pages = new[]
        {
            P("NIGHTMARE GUIDE  -  Difficulty",
                ("Nightmare Enemies", null, "Enemy stats, skills and AI are reworked. 12 Persona 3", "Maya Shadows are restored across all dungeon floors."),
                ("Level Caps & Level Up", null, "Your level stops at the cap of the current story deadline.", "A level up restores full HP and SP."),
                ("EXP Share", null, "Bench party members get 100% of the battle EXP.", "Your other Personas get 50%. Downed members get none."),
                ("Escape Keeps Rewards", null, "Running away keeps 50% of the EXP, yen and drops", "of the enemies you already defeated."),
                ("Endure 250 HP", null, "Endure / Survive skills leave you at 250 HP, not 1.", null)),
            P("NIGHTMARE GUIDE  -  Game Over & Retry",
                ("Battle Retry", null, "After a party wipe: restart the battle from turn 1", "with the HP, SP and items you started it with."),
                ("MC Down Is Not Game Over", null, "The battle goes on while any party member stands.", "A downed MC gets back up after the battle."),
                ("Quick Game Over", null, "Game Over skips the Velvet Room scene and goes", "straight to the title screen."),
                ("After-Battle Heal", null, "After each battle your SP pays to refill missing HP,", "downed members too. With low SP you heal only part."),
                ("Guard Regen & Dodge", null, "Starting to guard restores 10% of max HP and SP.", "Guarding units can still dodge attacks.")),
            P("NIGHTMARE GUIDE  -  Battle Rules",
                ("Magic Criticals", null, "Fire, Ice, Elec, Wind and Almighty magic can land", "critical hits (vanilla: physical only)."),
                ("Multi-Hit Per Hit", null, "Multi-hit skills roll hit or miss for every hit.", "Weak enemy hits no longer drop to 1 damage (setting)."),
                ("Boss Rules", null, "No instant kills or All-Out Attack on bosses. One 1 More.", "Shadow Mitsuo: All-Out only when his shell breaks."),
                ("Cut-In Every Knockdown", null, "The character cut-in plays on every knockdown.", null),
                ("Strict Element Evade", null, "Evade / Dodge Wind and Ice only work against real", "Wind and Ice, not against Earth and Water.")),
            P("NIGHTMARE GUIDE  -  Elements & Skills",
                ("12 Affinities", null, "Slash, Pierce, Water and Earth join the 8 vanilla", "elements. Enemies have their own weak / resist to them."),
                ("New Skills & Items", null, "155 new actives, 51 passives + 22 Water / Earth", "attack items at Shiroku. Magician card upgrades them."),
                ("Break & Wall", null, "Water / Earth / Light / Dark Break and Wall skills.", "Break and Wall last 3 of the target's turns."),
                ("Skill Cards", null, "Marie sells cards for custom and new skills.", "They show in the inventory card tab."),
                ("Rebalanced Personas", null, "Party Persona skills re-picked by real damage,", "so their power grows steadily with level.")),
            P("NIGHTMARE GUIDE  -  Battle Controls",
                ("Baton Pass", "B  /  L3  (1 More)", "Pass a 1 More: 1.03x / 1.05x / 1.07x, not with Charge.", "Allies with a weak-hitting skill show a WEAK tag."),
                ("Battle Party Swap", "V  /  L2  (ally turn)", "On an ally's COMMAND: swap in a bench member", "with their own Persona. The swap uses the turn."),
                ("Battle & Velvet Speed", "F3  /  Tap R3", "Cycles 1x, 2x, 3x in battle and Velvet Room", "fusion, level-up and Compendium. Stays on."),
                ("Ailment View", "T  /  L3  (Analysis)", "Switches Analysis to the 8 ailments with their", "chance %. Use an ailment on a foe to reveal it."),
                ("Rise Fix", null, "Her weak hint covers Slash, Pierce, Water and Earth.", "Almighty is left out: the vanilla game froze there.")),
            P("NIGHTMARE GUIDE  -  Battle Display",
                ("Weak Tags & Target ?", null, "Wk / ! marks weak skills, items and status skills.", "Target cursor shows ? (unknown), weak or resist."),
                ("Buff Turns", null, "Small numbers next to At / Df / Hit show how many", "turns each buff or debuff has left."),
                ("12-Column Analysis", null, "Enemy Analysis shows all 12 affinities, enemy passives", "and active Break / Wall. Boss camera follows targets."),
                ("Damage %", null, "Small % under each badge: red = weak, blue = resist,", "white = normal. Null / Repel / Drain show none."),
                ("Coloured Icons", null, "Skills, battle items and Shiroku Store consumables", "show coloured element / support (+) and resist icons.")),
            P("NIGHTMARE GUIDE  -  Persona Status",
                ("12-Column Status Strip", null, "The Persona status page shows all 12 affinities", "with the damage % under each one."),
                ("Passive Affinity", null, "Resist / Null / Repel / Absorb passive skills count.", "Changed columns get a violet box."),
                ("Ailment View", "T  /  L3", "Switches the strip to the 8 ailments.", "Panic, Poison, Fear, Rage, Dizzy, Exhaust, Enervate, Mute."),
                ("Skill Element Icons", null, "Each skill in the list shows its element icon.", null),
                ("Readable Help", null, "Help texts use a smaller font and wrap inside", "the help box.")),
            P("NIGHTMARE GUIDE  -  Field & Menus",
                ("Quick Travel & Friends", "Square  /  F  (town)", "Quick-travel across all Inaba areas/shops, World Map", "sub-menus, or Find a Friend to jump to ready Links."),
                ("Save Anywhere & Sprint", "R2 / F5,  Circle / C", "R2 / F5 opens the save menu anywhere in the field.", "Hold Circle / C to move 2.2x faster."),
                ("Dungeon Party Change", "Teddie / Rise menu", "Change the battle party inside a dungeon.", null),
                ("Costumes In Town", null, "All 7 party members wear their equipped costume", "outside battle. It shows after the next area change."),
                ("Item Sort", null, "Item lists, shops and Marie's cards are sorted", "by kind, element, then name (Healing first).")),
            P("NIGHTMARE GUIDE  -  Velvet Room & Equipment",
                ("Fusion Discard", "Hold Del / R3  1 s", "Normal Fusion 1st list: hold to release a Persona.", "Tap R3 / F3 cycles 1x-3x speed in Velvet Room."),
                ("Reverse Compendium", null, "Fusion Search also lists recipes made only from", "compendium Personas (each summoned for its fee)."),
                ("Fusion Search Cache", null, "Re-opening Search with no changes shows the", "last results at once."),
                ("Equipment Fix", null, "Weapon / armor stat bonuses and accessory effects", "now apply. Vow / Pin % work in any slot."),
                ("Max HP / SP", null, "Party max HP and SP per level follow the", "Nightmare table (MaxHpSp.json).")),
            P("NIGHTMARE GUIDE  -  Fixes & Settings",
                ("Bug Fixes", null, "Hollow Forest items, 8-digit yen, enemy voices, boot", "telemetry hang, and BGME/Ryo skill-cast BGM stutter."),
                ("Crash Log", null, "Crash addresses go to Nightmare-trace.txt", "in the mod folder."),
                ("Settings", null, "Reloaded-II > Nightmare > Configure Mod.", "Restart the game after a change."),
                ("This Guide", "F1  /  L3 + R3", "Opens and closes this guide at any time.", "It never opens by itself unless you turn that on."),
                ("Saves Stay Safe", null, "The guide and settings never write to your P4G save.", null)),
            P("NIGHTMARE GUIDE  -  Social Life",
                ("Hangout Arcana Bonus", null, "Hangouts always give the matching-arcana Persona", "bonus, even when you carry none (setting)."),
                ("Social Stat Points", "Status page", "Each social stat shows its points and the points", "for the next rank, for example 25/55."),
                ("Margaret's Requests", "Velvet Room", "New Personas, each with a Nightmare skill.", "Marie sells the cards. Higher ranks cost more."),
                ("Margaret's Challenge", "March 20", "No New Game+ needed (setting). Beat every optional", "dungeon boss and reach rank 10 with her first."),
                ("Auto Dialogue", "F2  /  L2  (dialogue)", "Pages advance by themselves after the voice line", "or a reading time. You still pick every answer.")),
            P("NIGHTMARE GUIDE  -  Passives",
                ("Auto Debuff Passives", null, "Battle start: Auto-Sukunda, -Debilitate ... lower", "1 random foe. The Ma- versions lower all foes."),
                ("Boost & Amp Passives", null, "Boost +15%, Amp +30%, now for physical, Water, Earth,", "Light and Dark too. One Boost and one Amp multiply."),
                ("Repair & Almighty Passives", null, "Repair 1 / 2 / 3: +15 / 30 / 45 HP each own turn.", "Resist / Null / Repel / Drain Almighty now exist."),
                ("Magician Transmutations", "Shuffle Time", "Magician card upgrades custom Water, Earth, Slash,", "Pierce, Break / Wall and new passive skills smoothly.")),
        };
        for (int i = 0; i < _pages.Length; i++) _pages[i] = _pages[i] with { Counter = Ansi($"{i + 1} / {_pages.Length}") };
    }

    static void LoadState()
    {
        try
        {
            if (File.Exists(_statePath))
                _seen = JsonSerializer.Deserialize<SeenState>(File.ReadAllText(_statePath)) ?? new SeenState();
        }
        catch { _seen = new SeenState(); }
    }

    static void SaveState()
    {
        try
        {
            string tmp = _statePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_seen, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _statePath, overwrite: true);
        }
        catch (Exception e) { Mod.Warn("tutorial save: " + e.Message); }
    }
}
