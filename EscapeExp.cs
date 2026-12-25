// EXP for enemies you beat before escaping.
// Escaping clears the results at 0x1400B448A. The EXP is saved before that and put back at 0x1400B449C.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;

namespace p4g64.nightmare;

static unsafe class EscapeExp
{
    static IAsmHook? _save, _restore;

    public static void Start()
    {
        int pct = Math.Clamp(Mod.Cfg.EscapeExpPercent, 0, 100);
        if (pct == 0) return;
        Mod.Scan("83 FA 03 75 66 33 D2 48 8D 8B A0 12 00 00 44 8D 42 6C E8 ?? ?? ?? ?? 81 63 0C FF FF FF DF", "BattleEndEscape", a =>
        {
            bool loot = Mod.Cfg.EscapeLoot;
            nint save = Marshal.AllocHGlobal(24);
            new Span<byte>((void*)save, 24).Clear();
            // escape only (cmp edx,3 / jne skips it); rax, rcx, rdx, r8 are overwritten right after (memset args / call)
            _save = Mod.Hooks.CreateAsmHook(new[]
            {
                "use64",
                "mov eax, [rbx + 0x12A4]",
                "test eax, eax",
                "jle esc_zero",
                $"imul eax, eax, {pct}",
                "cdq",
                "mov ecx, 100",
                "idiv ecx",
                "test eax, eax",
                "jnz esc_store",
                "mov eax, 1",
                "jmp esc_store",
                "esc_zero:",
                "xor eax, eax",
                "esc_store:",
                $"mov rcx, {save}",
                "mov [rcx], eax",
                // EscapeLoot: money x pct at +4, drops (16 bytes from info+0x24) at +8
                "mov eax, [rbx + 0x12A8]",
                $"imul eax, eax, {pct}",
                "cdq",
                "mov ecx, 100",
                "idiv ecx",
                $"mov rcx, {save}",
                "mov [rcx + 4], eax",
                "mov rax, [rbx + 0x12C4]",
                "mov [rcx + 8], rax",
                "mov rax, [rbx + 0x12CC]",
                "mov [rcx + 16], rax",
            }, a + 5, AsmHookBehaviour.ExecuteFirst).Activate();
            // join of win and escape paths (rbx = G in both)
            string[] restore =
            [
                "use64",
                "cmp word [rbx + 0x20], 3",
                "jne esc_done",
                "push rax",
                "push rcx",
                $"mov rcx, {save}",
                "mov eax, [rcx]",
                "mov [rbx + 0x12A4], eax",
                .. (loot ? new[]
                {
                    "mov eax, [rcx + 4]",
                    "mov [rbx + 0x12A8], eax",
                    "mov rax, [rcx + 8]",
                    "mov [rbx + 0x12C4], rax",
                    "mov rax, [rcx + 16]",
                    "mov [rbx + 0x12CC], rax",
                } : Array.Empty<string>()),
                "pop rcx",
                "pop rax",
                "esc_done:",
            ];
            _restore = Mod.Hooks.CreateAsmHook(restore, a + 0x17, AsmHookBehaviour.ExecuteFirst).Activate();
            Mod.Info($"escape EXP: {pct}% of defeated enemies' EXP after escaping" + (loot ? $", money {pct}% + their item drops" : ""));
        });
    }
}
