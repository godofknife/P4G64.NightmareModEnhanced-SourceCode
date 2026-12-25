// Keeps the resist icons (sprites 492-496) in their own colors. The page tint would recolor them.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;

namespace p4g64.nightmare;

static class ResistIcons
{
    const int BadgeOff = 0x399;
    static readonly byte[] BadgeBytes = { 0xF3, 0x44, 0x0F, 0x11, 0x5C, 0x24, 0x20, 0xE8 };   // movss [rsp+0x20],xmm11; call
    static readonly List<IAsmHook> AsmHooks = new();

    public static void Start()
    {
        if (!Mod.Cfg.ResistIcons) return;
        Mod.Scan("66 89 44 24 20 73 07 E8 ?? ?? ?? ?? EB 05 E8 ?? ?? ?? ??", "StatusStrip", a =>
        {
            foreach (var fn in new[] { Mod.RipTarget(a + 8), Mod.RipTarget(a + 15) })
            {
                if (!Same(fn + BadgeOff, BadgeBytes)) { Mod.Warn($"Resist icons: strip at 0x{fn:X} differs, not patched."); continue; }
                AsmHooks.Add(Mod.Hooks.CreateAsmHook(new[]
                {
                    "use64",
                    "cmp edx, 0x1EC",
                    "jb @f",
                    "cmp edx, 0x1F0",
                    "ja @f",
                    "mov byte [rsp + 0x28], 0xFF",
                    "mov byte [rsp + 0x30], 0xFF",
                    "mov byte [rsp + 0x38], 0xFF",
                    "@@:",
                }, fn + BadgeOff, AsmHookBehaviour.ExecuteFirst).Activate());
            }
            Mod.Info("Resist icons: status strip hooked");
        });
        Mod.Scan("48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 40 48 8B F1 0F 29 74 24 30 48 8D 0D ?? ?? ?? ?? 0F 28 F3 41 8B D8 8B FA", "BattleDrawSprite", a =>
            AsmHooks.Add(Mod.Hooks.CreateAsmHook(new[]
            {
                "use64",
                "cmp edx, 0xB",
                "jne @f",
                "cmp r8d, 0x1EC",
                "jb @f",
                "cmp r8d, 0x1F0",
                "ja @f",
                "mov byte [rsp + 0x30], 0xFF",
                "mov byte [rsp + 0x38], 0xFF",
                "mov byte [rsp + 0x40], 0xFF",
                "@@:",
            }, a, AsmHookBehaviour.ExecuteFirst).Activate()));
    }

    static unsafe bool Same(nint a, byte[] b) => new ReadOnlySpan<byte>((void*)a, b.Length).SequenceEqual(b);
}
