// Smaller font for help texts so longer descriptions fit in the box.
// Font ids: 0 = 32, 1 = 27 (normal help text), 2 = 20, 3 = 18, 4 = 15 units. 5 and up crash.
// Up to 3 lines use font 2, 4 lines font 3, more than that font 4.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;

namespace p4g64.nightmare;

static unsafe class HelpFont
{
    static readonly List<IAsmHook> Hooks = new();

    public static void Start()
    {
        if (!Mod.Cfg.HelpSmallFont) return;
        Mod.Scan("48 89 5C 24 08 48 89 74 24 10 57 48 81 EC 80 00 00 00 0F 29 74 24 70 48 8D 0D ?? ?? ?? ?? 0F 29 7C 24 60 41 8B F9 44 0F 29 44 24 50 0F 28 F2 44 0F 28 C0 0F 28 F9 E8 ?? ?? ?? ?? 48 63 9C 24 C8 00 00 00 48 8D 05",
            "DrawMessage (help font)", draw =>
            {
                Hook(draw, Mod.RipTarget(draw + 0x46), "D");
                Mod.Info("help font: DrawMessage hooked (help texts font 2 / 3 / 4)");
            });
        // separate scan (a Scan added inside another scan's callback never runs: the scanner has already finished)
        Mod.Scan("40 53 48 83 EC 70 0F 29 74 24 60 48 8D 0D ?? ?? ?? ?? 0F 29 7C 24 50 41 8B D9 44 0F 29 44 24 40 0F 28 F2 44 0F 28 C0 0F 28 F9 E8 ?? ?? ?? ?? 48 63 84 24 B8 00 00 00 48 8D 0D",
            "LayoutMessage (help font)", lay =>
            {
                Hook(lay, Mod.RipTarget(lay + 0x3A), "L");
                Mod.Info("help font: LayoutMessage hooked");
            });
    }

    static void Hook(nint at, nint tbl, string p)
    {
        Hooks.Add(Mod.Hooks.CreateAsmHook(new[]
        {
            "use64",
            "push rax", "push rcx", "push rdx", "push r8",          // entry args now at +0x20
            "cmp byte [rsp + 0x48], 1",                             // font
            $"jne nmHf{p}Done",
            "movsxd rax, dword [rsp + 0x60]",                       // bank slot
            "cmp rax, 32",
            $"jae nmHf{p}Done",
            "shl rax, 6",
            $"mov rcx, {tbl}",
            "mov rax, [rcx + rax]",
            "test rax, rax",
            $"jz nmHf{p}Done",
            "mov rax, [rax + 8]",                                   // BMD header
            "test rax, rax",
            $"jz nmHf{p}Done",
            "mov ecx, [rsp + 0x68]",                                // message index
            "cmp ecx, [rax + 0x14]",
            $"jae nmHf{p}Done",
            "shl rcx, 4",
            "mov rax, [rax + rcx + 0x38]",
            "test rax, rax",
            $"jz nmHf{p}Done",
            "cmp dword [rax], 0x6C696B73",                          // "skil"
            $"jne nmHf{p}ChkItem",
            "cmp word [rax + 4], 0x5F6C",                           // "l_" -> skill_ / skill_card_
            $"je nmHf{p}Match",
            $"jmp nmHf{p}Done",
            $"nmHf{p}ChkItem:",
            "cmp dword [rax], 0x6D657469",                          // "item"
            $"jne nmHf{p}ChkWeap",
            "cmp byte [rax + 4], 0x5F",                             // "item_"
            $"je nmHf{p}Match",
            "cmp byte [rax + 4], 0x32",                             // "item2"
            $"je nmHf{p}Match",
            $"jmp nmHf{p}Done",
            $"nmHf{p}ChkWeap:",
            "cmp dword [rax], 0x70616577",                          // "weap"
            $"jne nmHf{p}ChkArm",
            "cmp word [rax + 4], 0x6E6F",                           // "on" -> weapon_ / weapon2_
            $"je nmHf{p}Match",
            $"jmp nmHf{p}Done",
            $"nmHf{p}ChkArm:",
            "cmp dword [rax], 0x6F6D7261",                          // "armo"
            $"jne nmHf{p}ChkAcc",
            "cmp word [rax + 4], 0x5F72",                           // "r_" -> armor_
            $"je nmHf{p}Match",
            $"jmp nmHf{p}Done",
            $"nmHf{p}ChkAcc:",
            "cmp dword [rax], 0x65636361",                          // "acce"
            $"jne nmHf{p}Done",
            "cmp dword [rax + 4], 0x726F7373",                      // "ssor" -> accessory_
            $"jne nmHf{p}Done",
            $"nmHf{p}Match:",
            "mov rcx, [rax + 0x20]",
            "mov edx, [rax + 0x28]",
            "test rcx, rcx",
            $"jz nmHf{p}Done",
            "cmp edx, 0x400",
            $"ja nmHf{p}Done",
            "xor r8d, r8d",
            $"nmHf{p}Loop:",
            "test edx, edx",
            $"jz nmHf{p}Count",
            "cmp byte [rcx], 0x0A",
            $"jne nmHf{p}Next",
            "inc r8d",
            $"nmHf{p}Next:",
            "inc rcx",
            "dec edx",
            $"jmp nmHf{p}Loop",
            $"nmHf{p}Count:",
            "mov al, 2",
            "cmp r8d, 4",
            $"jb nmHf{p}Set",
            "mov al, 3",
            "cmp r8d, 5",
            $"jb nmHf{p}Set",
            "mov al, 4",
            $"nmHf{p}Set:",
            "mov [rsp + 0x48], al",
            $"nmHf{p}Done:",
            "pop r8", "pop rdx", "pop rcx", "pop rax",
        }, at, AsmHookBehaviour.ExecuteFirst).Activate());
    }
}
