// Auto-advance for dialogue. L2 / F2 while a dialogue is open.
// Waits for the voice line or a reading time, then sets the game's own "next page" request (0x1451FE5B4).
// Answer lists do not read that request, so choices stay with the player.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class AutoDialogue
{
    [Function(CallingConventions.Microsoft)] public delegate void StepFn(nint window);
    [Function(CallingConventions.Microsoft)] public delegate int LogOpenFn();

    const long BaseMs = 800, SettleMs = 600, OpenMs = 200, OffShownMs = 1200;
    const uint OwnInputOff = 1u << 26, OwnTimer = 1u << 27;

    static IHook<StepFn>? _step;
    static LogOpenFn? _logOpen;
    static int* _next, _voiceState, _voiceOn;
    static nint _onText, _offText;
    static bool _on, _prevKey, _prevButton;
    static long _openAt, _offAt = -OffShownMs;

    // NOTE: one page tracked; two windows waiting at the same time would restart each other's wait
    static nint _window;
    static short _page;
    static long _start, _ready;

    public static void Start()
    {
        if (!Mod.Cfg.AutoDialogue) return;
        _onText = Marshal.StringToHGlobalAnsi("AUTO");
        _offText = Marshal.StringToHGlobalAnsi("AUTO OFF");
        Mod.Scan("83 3D ?? ?? ?? ?? 08 74 ?? 83 3D ?? ?? ?? ?? 00 74 ?? 48 8B C3 48 83 C4 20 5B C3", "DialogueVoiceState", a =>
        {
            _voiceState = (int*)(a + 7 + *(int*)(a + 2));
            _voiceOn = (int*)(a + 16 + *(int*)(a + 11));
        });
        Mod.Scan("48 83 EC 28 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 85 C0 74 14 48 8B 40 48 F6 40 0C 08 74 0A B8 01 00 00 00",
            "DialogueLogOpen", a => _logOpen = Mod.Hooks.CreateWrapper<LogOpenFn>(a, out _));
        Mod.Scan("40 53 48 83 EC 30 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 80 7B 40 01 0F 85", "DialogueStep", a =>
        {
            if (*(ushort*)(a + 0x122) != 0x058B) { Mod.Error("auto dialogue: step code differs, off"); return; }
            _next = (int*)Mod.RipTarget(a + 0x124);
            _step = Mod.Hooks.CreateHook<StepFn>(Step, a).Activate();
        });
    }

    static void Step(nint w)
    {
        bool asked = false;
        try { asked = PageDone(w); }
        catch (Exception e) { Mod.Error("auto dialogue: " + e.Message); }
        int before = *_next;
        if (asked) *_next = 1;
        _step!.OriginalFunction(w);
        if (asked && *_next != 0) *_next = before;   // not taken (page on hold): leave no request of ours behind
    }

    // True when auto is on and this page has been up long enough to read (and hear).
    static bool PageDone(nint w)
    {
        if (*(byte*)(w + 0x40) != 1) return false;
        long now = Environment.TickCount64;
        short page = *(short*)(w + 0x48);
        if (w != _window || page != _page || now - _openAt > OpenMs) { _window = w; _page = page; _start = now; _ready = 0; }
        _openAt = now;

        uint flags = *(uint*)w;
        short list = *(short*)(w + 0x7C);
        bool voice = _voiceState == null || *_voiceState == 8 || *_voiceOn != 0;
        if ((flags & 7) != 4 || (flags & (OwnInputOff | OwnTimer)) != 0 || list is 1 or 2 || voice
            || TutorialOverlay.IsOpen || _logOpen == null || _logOpen() != 0)
        {
            _ready = 0;
            return false;
        }
        if (_ready == 0) _ready = now;
        return _on && now - _ready >= SettleMs && now - _start >= BaseMs + (long)Letters(w) * Mod.Cfg.AutoDialogueLetterMs;
    }

    static int Letters(nint w)
    {
        nint text = *(nint*)(w + 0x38);
        int sum = 0;
        if (text != 0)
            for (nint line = *(nint*)(text + 0x40); line != 0; line = *(nint*)(line + 0x38)) sum += *(int*)(line + 0x18);
        return sum;
    }

    // Once per frame: the switch. The pad button stays with Battle Party Swap in battle, the key works there too.
    public static void FrameTick()
    {
        if (_step == null) return;
        bool key = TutorialOverlay.KeyDown(Mod.Cfg.AutoDialogueKey) && TutorialOverlay.IsForeground();
        bool button = (Pad.Held() & (uint)Mod.Cfg.AutoDialogueButton) != 0;
        bool hit = (key && !_prevKey) || (button && !_prevButton && BossRules.CurrentG() == 0);
        _prevKey = key;
        _prevButton = button;
        long now = Environment.TickCount64;
        if (!hit || now - _openAt > OpenMs || TutorialOverlay.IsOpen) return;
        _on = !_on;
        if (!_on) _offAt = now;
        Mod.Info($"auto dialogue: {(_on ? "on" : "off")}");
    }

    // Frame end: marker at the top left while a dialogue is open.
    public static void Draw()
    {
        long now = Environment.TickCount64;
        nint text = _on && now - _openAt <= OpenMs ? _onText : !_on && now - _offAt < OffShownMs ? _offText : 0;
        if (text == 0) return;
        TutorialOverlay.Text(29f, 25f, 0x000000FF, 3, text);
        TutorialOverlay.Text(28f, 24f, 0xFFE000FF, 3, text);
    }
}
