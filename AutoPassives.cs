// New passives 920-930.
// 920-922 Auto-Sukunda / Rakunda / Tarunda (one random enemy), 923-925 same for all enemies
// 926 Auto-Debilitate, 927 Auto-Madebilitate, 928-930 Repair 1-3 (15 / 30 / 45 HP every turn)
// Debuffs go in right after the game's own auto buffs (0x1400B3795) using BuffApply 0x1400D0660(stats, index, delta).
// Index 0 + 1 attack, 3 defense, 2 + 4 hit / evasion. Repair hooks the regen check at turn start, 0x14004887D.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class AutoPassives
{
    public const int DebuffFirst = 920, RepairFirst = 928, Last = 930;
    static readonly int[] RepairHp = { 15, 30, 45 };
    // per debuff passive: (all enemies, Agility, Defense, Attack)
    static readonly (bool All, bool Agi, bool Def, bool Atk)[] Debuffs =
    {
        (false, true, false, false), (false, false, true, false), (false, false, false, true),
        (true, true, false, false), (true, false, true, false), (true, false, false, true),
        (false, true, true, true), (true, true, true, true),
    };

    [Function(CallingConventions.Microsoft)] public delegate byte BuffFn(nint stats, byte index, sbyte delta);
    static BuffFn? _buff;
    static IAsmHook? _start, _turn;

    public static void Start()
    {
        if (!Mod.Cfg.AutoPassives) return;
        Mod.Scan("48 89 5C 24 18 55 56 57 48 83 EC 20 48 8B F1 41 0F B6 F8 48 8D 0D ?? ?? ?? ?? 0F B6 EA",
            "BuffApply", a => _buff = Mod.Hooks.CreateWrapper<BuffFn>(a, out _), null);
        Mod.Scan("49 83 C4 10 49 83 ED 01 4C 89 6C 24 50 0F 85 ?? ?? ?? ?? 4C 8B 45 88 41 BC 01 00 00 00",
            "BattleStartAutoBuffs", a =>
            {
                _start = Mod.Hooks.CreateAsmHook(Stub((nint)(delegate* unmanaged<void>)&OnBattleStart, ""), a + 0x13,
                    AsmHookBehaviour.ExecuteFirst).Activate();
                Mod.Info("auto passives: battle start hooked");
            });
        Mod.Scan("40 38 77 31 75 ?? 48 8B 4F 38 48 8B 89 F0 0C 00 00 E8 ?? ?? ?? ?? EB 02 8B C6 48 8B CF 89 87 C0 04 00 00",
            "TurnStartRegen", a =>
            {
                _turn = Mod.Hooks.CreateAsmHook(Stub((nint)(delegate* unmanaged<nint, void>)&OnTurnStart, "mov rcx, rdi"), a + 6,
                    AsmHookBehaviour.ExecuteFirst).Activate();
                Mod.Info("auto passives: turn start hooked");
            });
    }

    static string[] Stub(nint cb, string arg) => new[]
    {
        "use64",
        "push rax", "push rcx", "push rdx", "push r8", "push r9", "push r10", "push r11",
        "sub rsp, 0x88",                       // 7 pushes (56) + 0x88 = 0xC0: keeps 16-byte alignment
        "movdqu [rsp + 0x20], xmm0", "movdqu [rsp + 0x30], xmm1", "movdqu [rsp + 0x40], xmm2",
        "movdqu [rsp + 0x50], xmm3", "movdqu [rsp + 0x60], xmm4", "movdqu [rsp + 0x70], xmm5",
        arg == "" ? "nop" : arg,
        $"mov rax, {cb}",
        "call rax",
        "movdqu xmm0, [rsp + 0x20]", "movdqu xmm1, [rsp + 0x30]", "movdqu xmm2, [rsp + 0x40]",
        "movdqu xmm3, [rsp + 0x50]", "movdqu xmm4, [rsp + 0x60]", "movdqu xmm5, [rsp + 0x70]",
        "add rsp, 0x88",
        "pop r11", "pop r10", "pop r9", "pop r8", "pop rdx", "pop rcx", "pop rax",
    };

    // Own passive ids (first..last) the party unit's Persona carries.
    static List<int> Owned(nint stats, int first, int last)
    {
        var r = new List<int>();
        nint p = SubAffinity.PersonaOf(stats);
        if (p == 0) return r;
        for (int i = 0; i < 8; i++)
        {
            int id = ((ushort*)(p + 0xC))[i];
            if (id >= first && id <= last) r.Add(id);
        }
        return r;
    }

    [UnmanagedCallersOnly]
    static void OnBattleStart()
    {
        try
        {
            nint g = BossRules.CurrentG();
            if (g == 0 || _buff == null) return;
            var party = new List<nint>();
            var foes = new List<nint>();
            for (int side = 0; side < 2; side++)
            {
                int n = 0;
                for (nint u = *(nint*)(g + 0x1C8 + side * 0x10); u != 0 && n < 16; u = *(nint*)(u + 0xD00), n++)
                {
                    nint st = *(nint*)(u + 0xCF0);
                    if (st == 0 || *(ushort*)(st + 8) == 0) continue;
                    ((*(byte*)st & 4) != 0 ? foes : party).Add(st);
                }
            }
            if (foes.Count == 0) return;
            bool agi = false, def = false, atk = false;          // every enemy
            var one = new List<(bool Agi, bool Def, bool Atk)>(); // one random enemy each
            foreach (var st in party)
                foreach (int id in Owned(st, DebuffFirst, RepairFirst - 1))
                {
                    var d = Debuffs[id - DebuffFirst];
                    if (d.All) { agi |= d.Agi; def |= d.Def; atk |= d.Atk; }
                    else one.Add((d.Agi, d.Def, d.Atk));
                }
            if (agi || def || atk) foreach (var st in foes) Lower(st, agi, def, atk);
            foreach (var d in one) Lower(foes[Random.Shared.Next(foes.Count)], d.Agi, d.Def, d.Atk);
        }
        catch (Exception e) { Mod.Error("auto passives (battle start): " + e.Message); }
    }

    static void Lower(nint st, bool agi, bool def, bool atk)
    {
        if (atk) { _buff!(st, 0, -1); _buff(st, 1, -1); }
        if (def) _buff!(st, 3, -1);
        if (agi) { _buff!(st, 2, -1); _buff(st, 4, -1); }
        Mod.Trace($"auto passives: enemy {*(ushort*)(st + 4)} down{(atk ? " At" : "")}{(def ? " Df" : "")}{(agi ? " Ag" : "")}");
    }

    [UnmanagedCallersOnly]
    static void OnTurnStart(nint ctx)
    {
        try
        {
            var add = GuardRegen.AddHp;
            if (ctx == 0 || add == null) return;
            nint u = *(nint*)(ctx + 0x38);
            nint st = u == 0 ? 0 : *(nint*)(u + 0xCF0);
            if (st == 0 || *(ushort*)(st + 8) == 0) return;
            int hp = 0;
            foreach (int id in Owned(st, RepairFirst, Last)) hp = Math.Max(hp, RepairHp[id - RepairFirst]);
            if (hp == 0) return;
            add(st, hp);
            GuardRegen.Popup(u, hp, 0);
            Mod.Trace($"repair: unit {*(ushort*)(u + 0xA4)} +{hp} HP");
        }
        catch (Exception e) { Mod.Error("auto passives (repair): " + e.Message); }
    }
}
