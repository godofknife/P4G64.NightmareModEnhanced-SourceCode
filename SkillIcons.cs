// Element icons in the Persona skill list.
// Skill box draw is 0x140428D80, SkillIcon 0x14042A400 returns the sprite (67-75 element, 78 passive).
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;

namespace p4g64.nightmare;

static unsafe class SkillIcons
{
    const int AfterBox = 0x4DF, TextA = 0x68E, TextB = 0x6D9, DoubledDisp = 0x5EA, DrawCall = 0x45D;
    // Icon ~85% of the box height (sprite ~14.3 units, box ~15.5 tall); names move 8 units right and, on text path A,
    // draw at 59/64 of the game's size (120 -> 110, long names 110 -> 101) so even the longest name (box-wide) clears it.
    const float Scale = 0.85f, Dx = 129f, Dy = 1.6f, Shift = -8f;
    // Weak badge (c_main 0x1ED) in battle on the element icon's upper right corner (the name text keeps its room),
    // over a black copy 1 unit down-right so it reads on the red Fire icon. WeakTags.StatusRow decides. Measured live:
    // badge art centre = top-left + scale * (4.9, 4.2); 0.6 was a dot -> 0.85, centre (Dx + 13, Dy + 1.5).
    const float WkScale = 0.85f, WkDx = Dx + 13f - WkScale * 4.9f, WkDy = Dy + 1.5f - WkScale * 4.2f;
    // tint per battle-menu icon id 67..78 (Phys Fire Ice Elec Wind Almighty Light Dark Support - - Passive), 0xRRGGBB
    internal static readonly int[] IconTint = { 0xFF8A3D, 0xFF3B2F, 0x3FC8FF, 0xFFD400, 0x3EE07A, 0xC9A6FF, 0xFFF2A0, 0xC23BD9, 0x4FE0C8, 0xFFFFFF, 0xFFFFFF, 0xB8B8D0 };
    // sub-element tints in SubAffinity.Subs order: Slash, Pierce, Water, Earth
    // Slash / Pierce are physical, same colour as Strike (IconTint[0]); Water / Earth keep their own
    internal static readonly int[] SubTint = { 0xFF8A3D, 0xFF8A3D, 0x2E6BFF, 0xB07A3A };
    static readonly byte[] AfterBoxBytes = { 0xF3, 0x44, 0x0F, 0x10, 0xBC, 0x24, 0x90, 0x01, 0x00, 0x00 }; // movss xmm15,[rsp+0x190]
    static readonly byte[] TextABytes = { 0x41, 0x0F, 0x28, 0xD2, 0x48, 0x89, 0x44, 0x24, 0x30 };          // movaps xmm2,xmm10; mov [rsp+0x30],rax
    static readonly byte[] TextBBytes = { 0x0B, 0xDE, 0x48, 0x89, 0x44, 0x24, 0x30, 0x44, 0x8B, 0xCB };    // or ebx,esi; mov [rsp+0x30],rax; mov r9d,ebx

    // Own icons for Slash / Pierce / Water / Earth, sprites 163 / 167 / 168 / 169.
    static readonly int[] SubIconIds = { 163, 167, 168, 169 };
    static nint _skIcon;   // per skill id 0..1023: own icon id, 0 = game's icon

    static readonly List<IAsmHook> AsmHooks = new();

    public static void Start()
    {
        BattleHighlightTint();
        _skIcon = Marshal.AllocHGlobal(1024 * 4);
        int nSub = 0;
        for (int i = 0; i < 1024; i++)
        {
            int k = SubAffinity.SubOfSkill((ushort)i);
            *(int*)(_skIcon + i * 4) = k < 0 ? 0 : SubIconIds[k];
            if (k >= 0) nSub++;
        }
        DrawIconSubElement(nSub);
        ListIconColour();
        BattleItemIcons();
        if (!Mod.Cfg.SkillElementIcons) return;
        nint skillIcon = 0;
        Mod.Scan("40 53 48 83 EC 20 0F B7 D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? B8 D8 01 00 00 66 3B D8 72 0B B8 4E 00 00 00", "SkillIcon",
            a => skillIcon = a);
        Mod.Scan("48 8B C4 44 88 40 18 53 55 57 41 56 48 81 EC 38 01 00 00 0F 29 70 B8 0F 29 78 A8 44 0F 29 40 98 44 0F 29 48 88 44 0F 29 90 78 FF FF FF 44 0F 28 D1",
            "StatusSkillBox", f =>
            {
                if (skillIcon == 0) { Mod.Warn("Skill icons: SkillIcon not found, not patched."); return; }
                if (!Same(f + AfterBox, AfterBoxBytes) || !Same(f + TextA, TextABytes) || !Same(f + TextB, TextBBytes) ||
                    *(byte*)(f + DrawCall) != 0xE8 || *(ushort*)(f + DoubledDisp - 2) != 0x3D83)
                {
                    Mod.Warn("Skill icons: status skill box differs from the expected bytes, not patched.");
                    return;
                }
                Patch(f, skillIcon);
                Mod.Info("Skill icons: status skill list hooked");
            });
    }

    // The highlighted row tints icons with 0x1B, which is black on black with our icons. Use white.
    // Only change the icon tint, the name color uses the same register.
    static readonly List<IAsmHook> _tintHooks = new();
    static void BattleHighlightTint()
    {
        Mod.Scan("BB FF 00 00 00 B8 1B 00 00 00 0F 45 D8", "BattleIconHighlight", a =>
        {
            int n = 0;
            for (nint p = a; p < a + 0x800; p++)
                if (*(uint*)p == 0xFFBB && *(ulong*)(p + 5) == 0xD8450F0000001BB8UL)
                    for (nint q = p; q < p + 0xC0; q++)
                        if (*(ulong*)q == 0x000000E824848B44UL)          // mov r8d, [rsp+0xE8]
                        {
                            _tintHooks.Add(Mod.Hooks.CreateAsmHook(new[]
                            {
                                "use64", "cmp r8b, 0x1B", "jne nmTintDone", "or r8d, 0xFFFFFF", "nmTintDone:",
                            }, q, AsmHookBehaviour.ExecuteAfter).Activate());
                            n++; break;
                        }
            Mod.Info($"Skill icons: battle highlight icon tint hooked ({n} of 2)");
        });
    }

    // DrawSkillIcon has SkillIcon inlined. All cases end up at 0x14042A5D2 with the sprite in edx and the skill in edi.
    static void DrawIconSubElement(int nSub)
    {
        if (nSub == 0) { Mod.Info("Skill icons: no sub-element skills, draw hook skipped"); return; }
        Mod.Scan("BA 4B 00 00 00 0F B6 84 24 B3 00 00 00 0F 57 C0 8B 3D", "DrawSkillIcon (sub-element)", a =>
        {
            AsmHooks.Add(Mod.Hooks.CreateAsmHook(new[]
            {
                "use64",
                "push rax",
                "push rcx",
                "cmp edx, 67",
                "jb nmSiSkip",
                "cmp edx, 77",
                "ja nmSiSkip",
                "movzx eax, di",
                "cmp eax, 0x400",
                "jae nmSiSkip",
                $"mov rcx, {_skIcon}",
                "mov eax, [rcx + rax*4]",
                "test eax, eax",
                "jz nmSiSkip",
                "mov edx, eax",
                "nmSiSkip:",
                "pop rcx",
                "pop rax",
            }, a + 5, AsmHookBehaviour.ExecuteFirst).Activate());
            Mod.Info($"Skill icons: own Slash / Pierce / Water / Earth icon for {nSub} skills (battle + camp menu)");
        });
    }

    // Tints the icons in the battle and camp skill lists. Multiplied with the game's color, so rows without enough SP still go grey.
    static nint _listTint;
    static void ListIconColour()
    {
        if (!Mod.Cfg.SkillListIconColours) return;
        _listTint = Marshal.AllocHGlobal(256 * 4);
        new Span<byte>((void*)_listTint, 256 * 4).Clear();
        for (int i = 0; i < IconTint.Length; i++) if (IconTint[i] != 0xFFFFFF) ((int*)_listTint)[67 + i] = IconTint[i];
        for (int k = 0; k < SubIconIds.Length; k++) ((int*)_listTint)[SubIconIds[k]] = SubTint[k];
        Mod.Scan("88 5C 24 28 F3 0F 11 74 24 20 C7 05 ?? ?? ?? ?? 00 00 00 00 E8", "DrawSkillIcon (colour)", a =>
        {
            var asm = new List<string> { "use64", "push rax", "push rcx", "push r8",
                "cmp edx, 0x100", "jae nmLcOut",
                $"mov rcx, {_listTint}", "mov r8d, [rcx + rdx*4]", "test r8d, r8d", "jz nmLcOut" };
            // pushes moved rsp by 0x18: B [rsp+0x50], G [rsp+0x48], R [rsp+0x40]
            foreach (int off in new[] { 0x50, 0x48, 0x40 })
                asm.AddRange(new[] { $"movzx ecx, byte [rsp + 0x{off:X}]", "movzx eax, r8b", "imul ecx, eax", "add ecx, 0xFF", "shr ecx, 8",
                    $"mov [rsp + 0x{off:X}], cl", "shr r8d, 8" });
            asm.AddRange(new[] { "nmLcOut:", "pop r8", "pop rcx", "pop rax" });
            AsmHooks.Add(Mod.Hooks.CreateAsmHook(asm.ToArray(), a, AsmHookBehaviour.ExecuteAfter).Activate());
            Mod.Info("Skill icons: element colours on the battle skill list + camp Skill menu");
        });
    }

    // Battle item list rows (two variants: ItemRowA 0x1400E608C, ItemRowB 0x1400E637C) draw the generic white bottle
    // icon at (x, y) via 0x1400DBE50. For elemental attack / Break consumables, replace the bottle sprite (r8d) and
    // colour args ([rsp+0x28/0x30/0x38]) in-place with the matching 32x32 element icon so zero width is added.
    const int ItemCount = 0xA00;
    static nint _itemIcon;
    static nint _itemIconReady;

    [UnmanagedCallersOnly]
    static void InitItemIcons()
    {
        if (SkillExpand.ElementOf(1) < 0) return;
        for (int id = 0; id < ItemCount; id++)
        {
            ushort sk = ItemSort.SkillOf(id);
            if (sk == 0) continue;
            int sprite = 0, rgb = 0;
            int brk = sk switch { 236 => 1, 237 => 2, 238 => 4, 239 => 3, 69 => 1, 759 => -3, 760 => -4, 763 => -3, 764 => -4, _ => 0 };
            if (brk > 0) { sprite = 67 + brk; rgb = IconTint[brk]; }
            else if (brk < 0) { int s = -brk - 1; sprite = SubIconIds[s]; rgb = SubTint[s]; }
            else
            {
                int sub = SubAffinity.SubOfSkill(sk);
                if (sub >= 0) { sprite = SubIconIds[sub]; rgb = SubTint[sub]; }
                else
                {
                    int el = SkillExpand.ElementOf(sk);
                    if (el is >= 0 and <= 7) { sprite = 67 + el; rgb = IconTint[el]; }
                    else if ((el is >= 8 and <= 18) || sk == 443) { sprite = 75; rgb = IconTint[8]; }
                }
            }
            if (sprite != 0) ((int*)_itemIcon)[id] = (rgb & 0xFFFFFF) | (sprite << 24);
        }
        *(byte*)_itemIconReady = 1;
    }

    static string[] ItemIconStub(nint initFn) => ItemIconSwapStub(initFn, "r14w", "r8d", false);

    // DrawItemIcon (0x140418860): shared by Shiroku Shop and other item lists; replaces only generic bottle sprite 0x3F.
    static string[] ShopItemIconStub(nint initFn) => ItemIconSwapStub(initFn, "di", "edx", true);

    static string[] ItemIconSwapStub(nint initFn, string idReg16, string spriteReg32, bool onlyBottle)
    {
        var asm = new List<string> { "use64" };
        if (onlyBottle) { asm.Add($"cmp {spriteReg32}, 0x3F"); asm.Add("jne nmIiDone"); }
        asm.AddRange(new[]
        {
            "push rax", "push rcx",
            $"mov rcx, {_itemIconReady}",
            "cmp byte [rcx], 0",
            "jne nmIiReady",
            "push rdx", "push r8", "push r9", "push r10", "push r11",
            "sub rsp, 0x88",
            "movdqu [rsp + 0x20], xmm0", "movdqu [rsp + 0x30], xmm1", "movdqu [rsp + 0x40], xmm2",
            "movdqu [rsp + 0x50], xmm3", "movdqu [rsp + 0x60], xmm4", "movdqu [rsp + 0x70], xmm5",
            $"mov rax, {initFn}", "call rax",
            "movdqu xmm0, [rsp + 0x20]", "movdqu xmm1, [rsp + 0x30]", "movdqu xmm2, [rsp + 0x40]",
            "movdqu xmm3, [rsp + 0x50]", "movdqu xmm4, [rsp + 0x60]", "movdqu xmm5, [rsp + 0x70]",
            "add rsp, 0x88",
            "pop r11", "pop r10", "pop r9", "pop r8", "pop rdx",
            "nmIiReady:",
            $"movzx eax, {idReg16}",
            $"cmp eax, {ItemCount}",
            "jae nmIiOut",
            $"mov rcx, {_itemIcon}",
            "mov eax, [rcx + rax*4]",
            "test eax, eax",
            "jz nmIiOut",
            "mov ecx, eax",
            "shr ecx, 24",
            $"mov {spriteReg32}, ecx",
            "mov [rsp + 0x48], al",
            "shr eax, 8",
            "mov [rsp + 0x40], al",
            "shr eax, 8",
            "mov [rsp + 0x38], al",
            "nmIiOut:",
            "pop rcx", "pop rax",
        });
        if (onlyBottle) asm.Add("nmIiDone:");
        return asm.ToArray();
    }

    static void BattleItemIcons()
    {
        if (!Mod.Cfg.SkillListIconColours && !Mod.Cfg.SkillElementIcons) return;
        _itemIcon = Marshal.AllocHGlobal(ItemCount * 4);
        new Span<byte>((void*)_itemIcon, ItemCount * 4).Clear();
        _itemIconReady = Marshal.AllocHGlobal(4);
        *(int*)_itemIconReady = 0;
        nint initFn = (nint)(delegate* unmanaged<void>)&InitItemIcons;
        int n = 0;
        Mod.Scan("40 88 74 24 28 F3 44 0F 11 44 24 20 C7 87 B8 00 00 00 00 00 48 42 E8 ?? ?? ?? ??", "ItemIconA", a =>
        {
            AsmHooks.Add(Mod.Hooks.CreateAsmHook(ItemIconStub(initFn), a + 12, AsmHookBehaviour.ExecuteFirst).Activate());
            if (++n == 2) Mod.Info("Skill icons: battle item element icons hooked (2 of 2)");
        });
        Mod.Scan("40 88 6C 24 28 F3 44 0F 11 44 24 20 C7 86 B8 00 00 00 00 00 48 42 E8 ?? ?? ?? ??", "ItemIconB", a =>
        {
            AsmHooks.Add(Mod.Hooks.CreateAsmHook(ItemIconStub(initFn), a + 12, AsmHookBehaviour.ExecuteFirst).Activate());
            if (++n == 2) Mod.Info("Skill icons: battle item element icons hooked (2 of 2)");
        });
        Mod.Scan("88 44 24 40 0F B6 84 24 B2 00 00 00 88 44 24 38 0F B6 84 24 B1 00 00 00 88 44 24 30 88 5C 24 28 F3 0F 11 74 24 20 E8", "DrawItemIcon", a =>
        {
            AsmHooks.Add(Mod.Hooks.CreateAsmHook(ShopItemIconStub(initFn), a + 32, AsmHookBehaviour.ExecuteFirst).Activate());
            Mod.Info("Skill icons: shop/menu item element icons hooked");
        });
    }

    static bool Same(nint a, byte[] b) => new ReadOnlySpan<byte>((void*)a, b.Length).SequenceEqual(b);

    static void Patch(nint f, nint skillIcon)
    {
        // v: +0 icon drawn this slot, +4 scale, +8 dx, +12 dy, +16 name shift, +20 skill, +24 icon, +28 tint,
        // +32 Weak badge scale, +36 dx, +40 dy
        nint v = Marshal.AllocHGlobal(48);
        // colour table: per skill id 0..1023, 0xRRGGBB | 0x1000000 (0 = take the icon's element colour)
        nint skTint = Marshal.AllocHGlobal(1024 * 4), icTint = Marshal.AllocHGlobal(IconTint.Length * 4);
        for (int i = 0; i < 1024; i++) { int k = SubAffinity.SubOfSkill((ushort)i); *(int*)(skTint + i * 4) = k < 0 ? 0 : SubTint[k] | 0x1000000; }
        for (int i = 0; i < IconTint.Length; i++) *(int*)(icTint + i * 4) = IconTint[i];
        *(int*)v = 0;
        *(float*)(v + 4) = Scale; *(float*)(v + 8) = Dx; *(float*)(v + 12) = Dy; *(float*)(v + 16) = Shift;
        *(float*)(v + 32) = WkScale; *(float*)(v + 36) = WkDx; *(float*)(v + 40) = WkDy;
        nint weakCb = (nint)(delegate* unmanaged<int, int>)&WeakTags.StatusRow;
        nint drawSprite = Mod.RipTarget(f + DrawCall + 1);
        nint doubled = Mod.RipTarget(f + DoubledDisp) + 1;   // "cmp dword [rip+d], 0": target is relative to the end (+1 for the imm8)
        var h = Mod.Hooks;
        AsmHooks.Add(h.CreateAsmHook(new[]
        {
            "use64",
            $"mov rax, {v}",
            "mov dword [rax], 0",
            "movzx eax, bpl",
            "cmp ax, word [r13 + 0x68]",
            "jae nmSkSkip",
            "lea rcx, [rax + rax*2]",
            "movzx ecx, word [r13 + rcx*4 + 0xA]",
            "test ecx, ecx",
            "jz nmSkSkip",
            $"mov rax, {v}",
            "mov [rax + 20], ecx",           // skill id for the colour lookup
            $"mov rax, {skillIcon}",
            "call rax",
            "cmp eax, 0",
            "jle nmSkSkip",
            "cmp eax, 0x100",
            "jae nmSkSkip",
            // sub-element skill: own icon (table from Start)
            $"mov rcx, {v}",
            "mov edx, [rcx + 20]",
            "and edx, 0x3FF",
            $"mov r8, {_skIcon}",
            "mov r9d, [r8 + rdx*4]",
            "test r9d, r9d",
            "cmovnz eax, r9d",
            "mov [rcx + 24], eax",           // icon id
            // tint: per-skill (sub-element) colour, else per-icon colour, else white
            "mov edx, [rcx + 20]",
            "and edx, 0x3FF",
            $"mov r8, {skTint}",
            "mov r9d, [r8 + rdx*4]",
            "test r9d, r9d",
            "jnz nmSkHave",
            "mov r9d, 0xFFFFFF",
            "lea edx, [rax - 67]",
            $"cmp edx, {IconTint.Length}",
            "jae nmSkHave",
            $"mov r8, {icTint}",
            "mov r9d, [r8 + rdx*4]",
            "nmSkHave:",
            "mov [rcx + 28], r9d",
            // 1) shadow: black, 1 unit down-right
            "mov edx, [rcx + 24]",
            "movss [rsp + 0x20], xmm10",
            "mov byte [rsp + 0x28], 0",
            "mov byte [rsp + 0x30], 0",
            "mov byte [rsp + 0x38], 0",
            "mov [rsp + 0x40], dil",
            "movss xmm0, [rcx + 4]",
            "movss [rsp + 0x48], xmm0",
            "movss [rsp + 0x50], xmm0",
            "xorps xmm0, xmm0",
            "movss [rsp + 0x58], xmm0",
            "movss [rsp + 0x60], xmm0",
            "movss [rsp + 0x68], xmm0",
            "mov eax, 0x3F800000",           // 1.0f
            "movd xmm1, eax",
            "movss xmm2, [rcx + 8]",
            "addss xmm2, xmm8",
            "addss xmm2, xmm1",
            "movss xmm3, [rcx + 12]",
            "addss xmm3, xmm12",
            "addss xmm3, xmm1",
            "mov rcx, r14",
            $"mov rax, {drawSprite}",
            "call rax",
            // 2) icon in its colour
            $"mov rcx, {v}",
            "mov edx, [rcx + 24]",
            "mov eax, [rcx + 28]",
            "mov [rsp + 0x38], al",           // B
            "shr eax, 8",
            "mov [rsp + 0x30], al",           // G
            "shr eax, 8",
            "mov [rsp + 0x28], al",           // R
            "movss [rsp + 0x20], xmm10",
            "mov [rsp + 0x40], dil",
            "movss xmm0, [rcx + 4]",
            "movss [rsp + 0x48], xmm0",
            "movss [rsp + 0x50], xmm0",
            "xorps xmm0, xmm0",
            "movss [rsp + 0x58], xmm0",
            "movss [rsp + 0x60], xmm0",
            "movss [rsp + 0x68], xmm0",
            "movss xmm2, [rcx + 8]",
            "addss xmm2, xmm8",
            "movss xmm3, [rcx + 12]",
            "addss xmm3, xmm12",
            "mov rcx, r14",
            $"mov rax, {drawSprite}",
            "call rax",
            $"mov rax, {v}",
            "mov dword [rax], 1",
            "nmSkSkip:",
            // Weak badge when the skill hits a known weakness (battle only, WeakTags.StatusRow). Volatile registers
            // are free here: the icon path above calls the sprite draw too.
            "movzx eax, bpl",
            "cmp ax, word [r13 + 0x68]",
            "jae nmWkOut",
            "lea rcx, [rax + rax*2]",
            "movzx ecx, word [r13 + rcx*4 + 0xA]",
            "test ecx, ecx",
            "jz nmWkOut",
            $"mov rax, {weakCb}",
            "call rax",
            "test eax, eax",
            "jz nmWkOut",
            // 1) black copy 1 unit down-right
            "mov edx, 0x1ED",
            "movss [rsp + 0x20], xmm10",
            "mov byte [rsp + 0x28], 0",
            "mov byte [rsp + 0x30], 0",
            "mov byte [rsp + 0x38], 0",
            "mov [rsp + 0x40], dil",
            $"mov rcx, {v}",
            "movss xmm0, [rcx + 32]",
            "movss [rsp + 0x48], xmm0",
            "movss [rsp + 0x50], xmm0",
            "xorps xmm0, xmm0",
            "movss [rsp + 0x58], xmm0",
            "movss [rsp + 0x60], xmm0",
            "movss [rsp + 0x68], xmm0",
            "mov eax, 0x3F800000",           // 1.0f
            "movd xmm1, eax",
            "movss xmm2, [rcx + 36]",
            "addss xmm2, xmm8",
            "addss xmm2, xmm1",
            "movss xmm3, [rcx + 40]",
            "addss xmm3, xmm12",
            "addss xmm3, xmm1",
            "mov rcx, r14",
            $"mov rax, {drawSprite}",
            "call rax",
            // 2) the badge in its own colours
            "mov edx, 0x1ED",
            "movss [rsp + 0x20], xmm10",
            "mov byte [rsp + 0x28], 0xFF",
            "mov byte [rsp + 0x30], 0xFF",
            "mov byte [rsp + 0x38], 0xFF",
            "mov [rsp + 0x40], dil",
            $"mov rcx, {v}",
            "movss xmm0, [rcx + 32]",
            "movss [rsp + 0x48], xmm0",
            "movss [rsp + 0x50], xmm0",
            "xorps xmm0, xmm0",
            "movss [rsp + 0x58], xmm0",
            "movss [rsp + 0x60], xmm0",
            "movss [rsp + 0x68], xmm0",
            "movss xmm2, [rcx + 36]",
            "addss xmm2, xmm8",
            "movss xmm3, [rcx + 40]",
            "addss xmm3, xmm12",
            "mov rcx, r14",
            $"mov rax, {drawSprite}",
            "call rax",
            "nmWkOut:",
        }, f + AfterBox, AsmHookBehaviour.ExecuteFirst).Activate());
        AsmHooks.Add(h.CreateAsmHook(new[]
        {
            "use64",
            "push rax",
            "push rcx",
            $"mov rax, {v}",
            "cmp dword [rax], 0",
            "je nmSkA",
            "movss xmm0, [rax + 16]",
            $"mov rcx, {doubled}",
            "cmp dword [rcx], 0",
            "je nmSkA1",
            "addss xmm0, xmm0",
            "nmSkA1:",
            "addss xmm11, xmm0",
            "mov eax, [rsp + 0x50]",          // text size arg [rsp+0x40] (+0x10 for the two pushes)
            "imul eax, eax, 59",
            "shr eax, 6",
            "mov [rsp + 0x50], eax",
            "nmSkA:",
            "pop rcx",
            "pop rax",
        }, f + TextA, AsmHookBehaviour.ExecuteFirst).Activate());
        AsmHooks.Add(h.CreateAsmHook(new[]
        {
            "use64",
            "push rax",
            $"mov rax, {v}",
            "cmp dword [rax], 0",
            "je nmSkB",
            "addss xmm0, [rax + 16]",
            "nmSkB:",
            "pop rax",
        }, f + TextB, AsmHookBehaviour.ExecuteFirst).Activate());
    }
}
