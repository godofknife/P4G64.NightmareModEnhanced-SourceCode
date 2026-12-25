// Fixes the enemy HP bar above 32767 HP. The bar code reads HP as signed 16 bit in three places.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;

namespace p4g64.nightmare;

static class HpBar
{
    static readonly List<IAsmHook> _hooks = new();

    public static void Start()
    {
        const string reset = "0F BF 59 08 E8 ?? ?? ?? ?? 98 66 0F 6E CB 0F 5B C9 66 44 89 B7 B0 0C 00 00 C7 87 A0 0C 00 00 00 00 80 BF 66 0F 6E C0 0F 5B C0 F3 0F 5E C8 F3 0F 11 8F A4 0C 00 00 48 8B BF 00 0D 00 00 48 85 FF 75 A8 48 83 C6 10 48 83 ED 01 75 8A 48 8B 5C 24 30 ";
        Mod.Scan(reset + "8D 45 01", "HpBarReset 1", Reset);
        Mod.Scan(reset + "48 8B 6C 24 38 48 8B 74 24 40", "HpBarReset 2", Reset);
        Mod.Scan("0F B7 59 08 E8 ?? ?? ?? ?? 0F B7 C8 0F B7 47 0A 66 85 C0 74 14 66 03 D8 66 3B D9 7E 05 0F B7 D9 EB 07 66 85 DB 79 02 33 DB 0F BF C3 48 8B 5C 24 30 66 0F 6E C8 0F BF C1",
            "HpBarChange", a =>
            {
                // at "test ax, ax; je; add bx, ax": ebx = HP, ecx = max HP (both zero-extended), ax = signed change
                _hooks.Add(Mod.Hooks.CreateAsmHook(new[]
                {
                    "use64",
                    "cwde",
                    "add ebx, eax",
                    "jns @f",
                    "xor ebx, ebx",
                    "@@:",
                    "cmp ebx, ecx",
                    "cmova ebx, ecx",
                }, a + 0x10, AsmHookBehaviour.DoNotExecuteOriginal).Activate());
                Mod.WriteBytes(a + 0x1B, new byte[] { 0xEB, 0x0C });    // skip the 16-bit clamp (jle -> jmp to the conversion)
                Mod.WriteBytes(a + 0x2A, new byte[] { 0xB7 });          // movsx eax, bx -> movzx
                Mod.WriteBytes(a + 0x36, new byte[] { 0xB7 });          // movsx eax, cx -> movzx
            });
    }

    // "cwde; movd xmm1, ebx; cvtdq2ps xmm1, xmm1" (8 bytes) with both values zero-extended
    static void Reset(nint a) => _hooks.Add(Mod.Hooks.CreateAsmHook(new[]
    {
        "use64",
        "movzx eax, ax",
        "movzx ebx, bx",
        "movd xmm1, ebx",
        "cvtdq2ps xmm1, xmm1",
    }, a + 9, AsmHookBehaviour.DoNotExecuteOriginal).Activate());
}
