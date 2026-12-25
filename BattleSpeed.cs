// Battle speed 1x / 2x / 3x on R3 or F3.
// The process loop is inlined in the frame function (0x1403DAE79 - 0x1403DAEDF). We hook the end of it and jump back up
// to run extra passes. If the draw buffer gets too full the extra passes are skipped for that frame.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;

namespace p4g64.nightmare;

static unsafe class BattleSpeed
{
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

    static IAsmHook? _hook;
    static int* _again;
    static int _speed = 1, _left = -1, _done;
    static nint _sprTbl, _sprIdx, _procHead; // sprite buffer table/index, main process list head
    static long _sprLogged;
    static bool _active;                     // in battle or Velvet Room fusion/compendium this frame
    internal static int Current => _speed;
    static uint _prevPad;
    static long _r3DownMs;
    static bool _prevKey;
    static readonly bool[] _keys = new bool[256];

    public static void Start()
    {
        // sprite writer 0x1405350EF: mov r10,[table]; movsxd r9,[index]; ... ecx = [r10+r9*16+0xC]; lea eax,[rcx+0x60]
        Mod.Scan("4C 8B 15 ?? ?? ?? ?? 4C 63 0D ?? ?? ?? ?? 49 8B D1 48 C1 E2 04 42 8B 4C 12 0C 8B E9 8D 41 60",
            "SpriteBuffer", a => { _sprTbl = Mod.RipTarget(a + 3); _sprIdx = Mod.RipTarget(a + 10); });
        Mod.Scan("48 89 7B 24 48 85 F6 75 A7 48 8B 1D ?? ?? ?? ?? 48 85 DB 74 5A 66 66 66 0F 1F 84 00 00 00 00 00 48 8B CB 48 89 1D ?? ?? ?? ?? E8 ?? ?? ?? ?? 85 C0 74 1A",
            "FrameProcessLoop", a =>
            {
                nint loop = a + 9, site = a + 0x6F;
                if (*(byte*)site != 0x48 || *(ushort*)(site + 1) != 0x1D8B) { Mod.Error("battle speed: frame loop layout differs, off"); return; }
                _procHead = Mod.RipTarget(a + 12);
                _again = (int*)Marshal.AllocHGlobal(4);
                *_again = 0;
                nint cb = (nint)(delegate* unmanaged<void>)&Frame;
                _hook = Mod.Hooks.CreateAsmHook(new[]
                {
                    "use64",
                    "push rax", "push rcx", "push rdx", "push r8", "push r9", "push r10", "push r11",
                    "sub rsp, 0x88",                       // 7 pushes (56) + 0x88 = 0xC0: keeps 16-byte alignment
                    "movdqu [rsp + 0x20], xmm0", "movdqu [rsp + 0x30], xmm1", "movdqu [rsp + 0x40], xmm2",
                    "movdqu [rsp + 0x50], xmm3", "movdqu [rsp + 0x60], xmm4", "movdqu [rsp + 0x70], xmm5",
                    $"mov rax, {cb}",
                    "call rax",
                    "movdqu xmm0, [rsp + 0x20]", "movdqu xmm1, [rsp + 0x30]", "movdqu xmm2, [rsp + 0x40]",
                    "movdqu xmm3, [rsp + 0x50]", "movdqu xmm4, [rsp + 0x60]", "movdqu xmm5, [rsp + 0x70]",
                    "add rsp, 0x88",
                    "pop r11", "pop r10", "pop r9", "pop r8", "pop rdx", "pop rcx",
                    $"mov rax, {(nint)_again}",
                    "cmp dword [rax], 0",
                    "pop rax",                             // pop leaves the flags alone
                    "je bspeed_done",
                    "push rax",
                    $"mov rax, {loop}",
                    "xchg rax, [rsp]",                     // rax restored, loop start on the stack
                    "ret",
                    "bspeed_done:",
                }, site, AsmHookBehaviour.ExecuteFirst).Activate();
                Mod.Info("battle speed: frame loop hooked");
            });
    }

    // True when any keyboard key changed since last frame.
    static bool KeysChanged()
    {
        bool changed = false;
        for (int vk = 8; vk < 0xFF; vk++)
        {
            bool down = (GetAsyncKeyState(vk) & 0x8000) != 0;
            if (down != _keys[vk]) { changed = true; _keys[vk] = down; }
        }
        return changed;
    }

    [UnmanagedCallersOnly]
    static void Frame()
    {
        *_again = 0;
        try
        {
            if (_left < 0)                     // first pass of this frame
            {
                SkillExpand.FrameTick();
                BatonPass.FrameTick();
                BattleSwap.FrameTick();
                McDeath.FrameTick();
                SkillCards.FrameTick();
                MargaretFight.FrameTick();
                Sprint.FrameTick();
                GuardRegen.FrameTick();
                AnalysisStrip.FrameTick();
                StatusStrip.FrameTick();
                TutorialOverlay.FrameTick();
                AutoDialogue.FrameTick();
                _left = Passes() - 1;
                _done = 1;
            }
            if (_left > 0 && !TutorialOverlay.IsOpen && _active && SpriteRoom()) { _left--; _done++; Pad.HideEdges(); *_again = 1; return; }
            _left = -1;
            Pad.RestoreEdges();
            SocialPoints.Draw();
            AutoDialogue.Draw();
            TutorialOverlay.Draw();
        }
        catch (Exception e) { _left = -1; Pad.RestoreEdges(); Mod.Error("battle speed: " + e.Message); }
    }

    // Sprite buffer bytes used / size this frame; (0, 0) when the table is unknown. Used by the guide icons.
    internal static (uint used, uint size) SpriteUse()
    {
        if (_sprTbl == 0) return (0, 0);
        nint tbl = *(nint*)_sprTbl;
        if (tbl == 0) return (0, 0);
        nint e = tbl + *(int*)_sprIdx * 16;
        return (*(uint*)(e + 0xC), *(uint*)(e + 8));
    }

    // True if one more pass (estimated as the average pass so far) keeps the sprite buffer at or below 75 %.
    // False when the buffer table is unknown: no extra pass is safer than a crash.
    static bool SpriteRoom()
    {
        if (_sprTbl == 0) return false;
        nint tbl = *(nint*)_sprTbl;
        if (tbl == 0) return false;
        nint e = tbl + *(int*)_sprIdx * 16;
        uint used = *(uint*)(e + 0xC), size = *(uint*)(e + 8);
        if (size != 0 && used + used / (uint)_done <= size / 4 * 3) return true;
        if (Environment.TickCount64 - _sprLogged > 2000)
        {
            _sprLogged = Environment.TickCount64;
            Mod.Trace($"battle speed: sprite buffer {used * 100 / Math.Max(size, 1u)} % after {_done} pass(es), extra pass skipped");
        }
        return false;
    }

    // True when a Velvet Room fusion / compendium process (fclcmb*, fclcom*, fcl_cmb*, fclbook, fclSearch) is live.
    static bool InVelvet()
    {
        if (_procHead == 0) return false;
        nint p = *(nint*)_procHead;
        for (int n = 0; p != 0 && n < 128; n++, p = *(nint*)(p + 0x50))
        {
            byte* s = (byte*)p;
            if (s[0] != (byte)'f' || s[1] != (byte)'c' || s[2] != (byte)'l') continue;
            byte a = s[3], b = s[4], c = s[5];
            if ((a == 'c' && b == 'm' && c == 'b') ||
                (a == 'c' && b == 'o' && c == 'm') ||
                (a == '_' && b == 'c' && c == 'm') ||
                (a == 'b' && b == 'o' && c == 'o') ||
                (a == 'S' && b == 'e' && c == 'a'))
                return true;
        }
        return false;
    }

    // Process loop passes for this frame.
    static int Passes()
    {
        if (Mod.Cfg.BattleSpeed <= 1) { _active = false; return 1; }
        uint pad = Pad.Held();
        bool l3 = (pad & 0x0002) != 0;
        bool r3 = (pad & 0x0004) != 0;
        bool r3Down = r3 && (_prevPad & 0x0004) == 0 && !l3;
        bool r3Up = !r3 && (_prevPad & 0x0004) != 0;
        if (l3) _r3DownMs = 0;                                         // L3+R3 = Nightmare Guide, never cycle speed
        else if (r3Down) _r3DownMs = Environment.TickCount64;
        bool padChanged = pad != _prevPad;
        _prevPad = pad;
        bool keyChanged = KeysChanged();
        bool key = _keys[Mod.Cfg.SpeedKey & 0xFF];
        bool keyEdge = key && !_prevKey;
        _prevKey = key;
        bool inBattle = BossRules.CurrentG() != 0;
        bool inVelvet = !inBattle && Mod.Cfg.VelvetSpeed && InVelvet();
        _active = inBattle || inVelvet;
        // Battle: R3 press (ignoring L3+R3). Velvet: short R3 tap (< 400 ms on release) so 1 s hold stays FusionDiscard only.
        bool padEdge = inBattle ? r3Down : (r3Up && _r3DownMs != 0 && Environment.TickCount64 - _r3DownMs < 400);
        if (r3Up) _r3DownMs = 0;
        if (inBattle && (padChanged || keyEdge)) Mod.Debug($"input: pad 0x{pad:X} key {key}");
        if ((padEdge || keyEdge) && _active)
        {
            // same as P5R2: each press cycles 1x -> 2x -> ... -> BattleSpeed -> 1x
            _speed = _speed >= Mod.Cfg.BattleSpeed ? 1 : _speed + 1;
            Mod.Info($"{(inVelvet ? "velvet" : "battle")} speed x{_speed}");
        }
        if (!_active) { if (_speed > 1 && !Mod.Cfg.SpeedStaysOn) _speed = 1; return 1; }
        if (_speed <= 1 || padChanged || keyChanged) return 1;
        return _speed;
    }
}
