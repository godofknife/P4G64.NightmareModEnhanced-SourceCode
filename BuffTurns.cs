// Shows the turns left next to the buff arrows.
// Levels are 4 bit values from stats+0x1C, turns left from stats+0x25. Attack 0 / 1, defense 3, hit 2 / 4.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;

namespace p4g64.nightmare;

static unsafe class BuffTurns
{
    static IAsmHook? _hook;
    const float Scale = 0.6f, Dx = 12f, Dy = 4f, Step = 11f * Scale;
    static readonly float[] ArrowX = { 251f, 299f, 347f };
    static readonly int[][] Groups = { new[] { 0, 1 }, new[] { 3 }, new[] { 2, 4 } };   // At, Df, Hit

    public static void Start()
    {
        if (!Mod.Cfg.BuffTurns || !Mod.Cfg.WeakTags) return;   // digits drawn through WeakTags' sprite helper
        Mod.Scan("88 44 24 28 F3 44 0F 11 4C 24 20 E8 ?? ?? ?? ?? 0F B6 44 24 70 45 8B C4 F3 0F 10 1D", "NameBarBuffArrows", a =>
        {
            nint cb = (nint)(delegate* unmanaged<nint, nint, float, int, void>)&Draw;
            _hook = Mod.Hooks.CreateAsmHook(new[]
            {
                "use64",
                "push rax", "push rcx", "push rdx", "push r8", "push r9", "push r10", "push r11",
                "sub rsp, 0x88",                       // 7 pushes (56) + 0x88 = 0xC0: keeps 16-byte alignment
                "movdqu [rsp + 0x20], xmm0", "movdqu [rsp + 0x30], xmm1", "movdqu [rsp + 0x40], xmm2",
                "movdqu [rsp + 0x50], xmm3", "movdqu [rsp + 0x60], xmm4", "movdqu [rsp + 0x70], xmm5",
                "mov rcx, rbp",
                "mov rdx, rbx",
                "movss xmm2, xmm9",
                "movzx r9d, dil",
                $"mov rax, {cb}",
                "call rax",
                "movdqu xmm0, [rsp + 0x20]", "movdqu xmm1, [rsp + 0x30]", "movdqu xmm2, [rsp + 0x40]",
                "movdqu xmm3, [rsp + 0x50]", "movdqu xmm4, [rsp + 0x60]", "movdqu xmm5, [rsp + 0x70]",
                "add rsp, 0x88",
                "pop r11", "pop r10", "pop r9", "pop r8", "pop rdx", "pop rcx", "pop rax",
            }, a + 0x10, AsmHookBehaviour.ExecuteFirst).Activate();
            Mod.Info("buff turns: turns left shown next to At / Df / Hit");
        });
    }

    static int Level(nint st, int i)
    {
        int v = *(byte*)(st + 0x1C + i / 2);
        v = (i & 1) != 0 ? v >> 4 : v & 0xF;
        return v <= 7 ? v : v - 15;
    }

    static int Turns(nint st, int i)
    {
        int v = *(byte*)(st + 0x25 + i / 2);
        return (i & 1) != 0 ? v >> 4 : v & 0xF;
    }

    static long _lastLog;

    [UnmanagedCallersOnly]
    static void Draw(nint ctx, nint st, float y, int alpha)
    {
        try
        {
            if (ctx == 0 || st == 0) return;
            bool any = false;
            for (int g = 0; g < Groups.Length; g++)
            {
                int turns = 0;
                foreach (int i in Groups[g]) if (Level(st, i) != 0) turns = Math.Max(turns, Turns(st, i));
                if (turns <= 0) continue;
                any = true;
                float x = ArrowX[g] + Dx;
                if (turns >= 10) { WeakTags.DrawScaled(ctx, 0xB, 2 + turns / 10, x, y + Dy, Scale, Scale, alpha, 0xFFFFFF); x += Step; }
                WeakTags.DrawScaled(ctx, 0xB, 2 + turns % 10, x, y + Dy, Scale, Scale, alpha, 0xFFFFFF);
            }
            if (any && Mod.Cfg.Debug && Environment.TickCount64 - _lastLog > 5000)
            {
                _lastLog = Environment.TickCount64;
                Mod.Debug($"buff turns: lv {*(uint*)(st + 0x1C):X6} turns {*(uint*)(st + 0x25):X6}");
            }
        }
        catch (Exception e) { Mod.Error("buff turns: " + e.Message); }
    }
}
