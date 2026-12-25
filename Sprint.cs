// Hold Circle to move faster. Scales the movement step at 0x1402F16B3, before collision, so walls still work.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;

namespace p4g64.nightmare;

static unsafe class Sprint
{
    static IAsmHook? _hook;
    static nint _mem;                    // +0 int active, +4 float factor
    const uint BackButton = 0x4000;      // Circle on a western pad = Back, keyboard C

    public static void Start()
    {
        if (!Mod.Cfg.Sprint) return;
        _mem = Marshal.AllocHGlobal(16);
        *(int*)_mem = 0;
        *(float*)(_mem + 4) = (float)Math.Clamp(Mod.Cfg.SprintSpeed, 1.0, 4.0);
        Mod.Scan("F3 0F 59 C9 F3 0F 58 C2 F3 0F 58 C1 E8 ?? ?? ?? ?? 48 8B 4B 18 F3 0F 10 5B 34 F2 0F 10 89 60 03 00 00",
            "PlayerStep", a =>
            {
                nint site = a + 0x11;                     // mov rcx,[rbx+0x18]; movss xmm3,[rbx+0x34] (9 bytes, no rip)
                _hook = Mod.Hooks.CreateAsmHook(new[]
                {
                    "use64",
                    $"mov rax, {_mem}",
                    "cmp dword [rax], 0",
                    "je .skip",
                    "movss xmm1, [rax+4]",
                    "mulss xmm0, xmm1",
                    "movss xmm2, [rbp-0x39]", "mulss xmm2, xmm1", "movss [rbp-0x39], xmm2",
                    "movss xmm2, [rbp-0x35]", "mulss xmm2, xmm1", "movss [rbp-0x35], xmm2",
                    "movss xmm2, [rbp-0x31]", "mulss xmm2, xmm1", "movss [rbp-0x31], xmm2",
                    ".skip:",
                }, site, AsmHookBehaviour.ExecuteFirst).Activate();
                Mod.Info($"sprint: hold Circle / Back (C) for x{*(float*)(_mem + 4):0.0#} speed");
            });
    }

    // Once per frame (BattleSpeed frame-loop hook): latch the button state for the movement hook.
    public static void FrameTick()
    {
        if (_mem == 0) return;
        *(int*)_mem = (Pad.Held() & BackButton) != 0 ? 1 : 0;
    }
}
