// Moves the yen sign in the shop money box so it doesn't overlap 8 digit amounts.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using System.Runtime.InteropServices;

namespace p4g64.nightmare;

static unsafe class MoneyBox
{
    const float YenShift = 30f;
    static IAsmHook? _hook;
    static float* _shift;

    public static void Start()
    {
        if (!Mod.Cfg.MoneyBoxYenShift) return;
        _shift = (float*)Marshal.AllocHGlobal(4);
        *_shift = YenShift;
        // addss xmm9,[rip+x]; subss xmm6,xmm12; subss xmm11,xmm12 (hooked); movaps xmm12,[rsp+70]; subss xmm9,xmm5
        Mod.Scan("F3 44 0F 58 0D ?? ?? ?? ?? F3 41 0F 5C F4 F3 45 0F 5C DC 44 0F 28 64 24 70 F3 44 0F 5C CD",
            "MoneyBoxYen", a =>
            {
                _hook = Mod.Hooks.CreateAsmHook(new[]
                {
                    "use64",
                    "cmp dword [rbx+0xC], 10000000",
                    "jl nmYenDone",
                    "push rax",
                    $"mov rax, {(nint)_shift}",
                    "subss xmm11, dword [rax]",
                    "pop rax",
                    "nmYenDone:",
                }, a + 14, AsmHookBehaviour.ExecuteAfter).Activate();
                Mod.Info("money box: yen shift hooked");
            });
    }
}
