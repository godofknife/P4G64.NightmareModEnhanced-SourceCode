// Makes equipment bonuses work that the game ignores.
// Weapon / armor stats and accessory stat effects count (0x1400D69D0), and effects on accessories are found
// by has 0x1400CFD50 / count 0x1400CFE50. Also fixes weapon ailments that pointed at skill rows this mod uses for other skills.
// itemtbl entry: 0x44 bytes, +0x14 stats, +0x28 effect id, +0x2A effect value.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class EquipFix
{
    [Function(CallingConventions.Microsoft)] public delegate byte StatBonus(nint persona, ushort stat);
    [Function(CallingConventions.Microsoft)] public delegate int Has(nint unit, ushort id);
    [Function(CallingConventions.Microsoft)] public delegate ushort Count(nint unit, ushort id);
    [Function(CallingConventions.Microsoft)] public delegate ushort SlotEff(nint unit, ushort slot);
    [Function(CallingConventions.Microsoft)] public delegate float AccVal(nint unit);

    static IHook<StatBonus>? _stat;
    static IHook<Has>? _has;
    static IHook<Count>? _count;
    static IHook<SlotEff>? _slot;
    static IHook<AccVal>? _acc;
    static nint _itemVar, _memberVar, _ownerVar;
    static nint* _party;     // party info: stock Personas at +0xA34, 12 x 0x30
    static float _pending = -1;
    static int _sitesPatched;
    static readonly HashSet<int> Logged = new();

    static readonly int[] RawOff = { 0x14, 0x18, 0x16, 0x1A, 0x1C };   // stat 0..4 = St Ma En Ag Lu
    static readonly int[] StatBase = { 0x01, 0x0B, 0x06, 0x10, 0x15 };  // +1..+5 ids per stat
    static readonly int[] StatTen = { 0x56, 0x58, 0x57, 0x59, 0x5A };   // +10 per stat

    public static void Start()
    {
        if (!Mod.Cfg.EquipFix) return;
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 48 8B D9 0F B7 FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? F6 03 04 74 0D 33 C0 48 8B 5C 24 30 48 83 C4 20 5F C3 48 0F BF 43 02 4C 8B 05",
            "EquipHas", a =>
            {
                if (*(ushort*)(a + 0x33) != 0x8B4C || *(ushort*)(a + 0x41) != 0x0348 || *(byte*)(a + 0x43) != 0x15)
                { Mod.Error("equip fix: has() layout differs, off"); return; }
                _itemVar = Mod.RipTarget(a + 0x36);
                _memberVar = Mod.RipTarget(a + 0x44);
                _has = Mod.Hooks.CreateHook<Has>(HasHook, a).Activate();
            });
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 48 8B D9 0F B7 FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? F6 03 04 74 0D 33 C0 48 8B 5C 24 30 48 83 C4 20 5F C3 0F B7 4B 02 0F B7 D7",
            "EquipCount", a => _count = Mod.Hooks.CreateHook<Count>(CountHook, a).Activate());
        Mod.Scan("48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 48 8B D9 0F B7 F2 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 0F B7 4B 02 BA C0 00 00 00",
            "EquipStatBonus", a =>
            {
                if (*(ushort*)(a + 0x45) != 0x8B48 || *(byte*)(a + 0x47) != 0x05) { Mod.Error("equip fix: stat bonus layout differs, stats off"); return; }
                _ownerVar = Mod.RipTarget(a + 0x48);
                _stat = Mod.Hooks.CreateHook<StatBonus>(StatHook, a).Activate();
            });
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 48 8B D9 0F B7 FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? F6 03 04 74 0D 33 C0 48 8B 5C 24 30 48 83 C4 20 5F C3 48 0F BF 43 02 48 8B 5C 24 30 48 6B C8 42",
            "EquipSlotEff", a => { _slot = Mod.Hooks.CreateHook<SlotEff>(SlotHook, a).Activate(); TryPatchSites(); });
        Mod.Scan("40 53 48 83 EC 20 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? F6 03 04 74 09 0F 57 C0 48 83 C4 20 5B C3 48 0F BF 43 02 48 69 C8 84 00 00 00",
            "EquipAccVal", a => _acc = Mod.Hooks.CreateHook<AccVal>(AccHook, a).Activate());
        Mod.Scan("48 8B 15 ?? ?? ?? ?? 66 89 87 ?? ?? ?? ??", "PartyInfo (equip)", a => _party = (nint*)Mod.RipTarget(a + 3));
        Mod.Scan("44 8B 4C 24 58 B9 90 01 00 00 4C 8B C7 48 8B D3 E8", "EquipWeaponAilment", a => _ailSite = a);
        // Vow (attacker, rsi) and Pin (target, r14) sites: patch only after the slotEff hook is live (Mod.Scan order
        // is not guaranteed: sites found first wait in PendingSites until the hook exists).
        foreach (int id in new[] { 0xBD, 0xBE, 0xBF, 0xC0 })
            Mod.Scan($"BA 02 00 00 00 48 8B CE 41 0F 28 F0 E8 ?? ?? ?? ?? B9 {id:X2} 00 00 00 66 3B C1 75 10", $"EquipVow{id:X2}", a => Site(a, id));
        foreach (int id in new[] { 0xC1, 0xC2, 0xC3, 0xC4 })
            Mod.Scan($"BA 02 00 00 00 49 8B CE E8 ?? ?? ?? ?? B9 {id:X2} 00 00 00 66 3B C1 75 12", $"EquipPin{id:X2}", a => Site(a, id));
    }

    static readonly List<(nint, int)> PendingSites = new();

    static void Site(nint a, int id)
    {
        lock (PendingSites) PendingSites.Add((a, id));
        TryPatchSites();
    }

    // The patched "mov edx, 0x1xx" must never reach the vanilla slotEff (it would read past the record): patch once the hook exists.
    static void TryPatchSites()
    {
        lock (PendingSites)
        {
            if (_slot == null) return;
            foreach (var (a, id) in PendingSites)
            {
                Mod.WriteBytes(a + 1, BitConverter.GetBytes(0x100 + id));
                _sitesPatched++;
            }
            PendingSites.Clear();
        }
        if (_sitesPatched == 8) Mod.Info("equip fix: 8 vow / pin sites patched");
    }

    static short* Equip(int member) => (short*)(*(nint*)_memberVar + member * 0x84 - 0x38);

    static byte* Item(short id)
    {
        if (id <= 0 || id >= 0xA00) return null;
        nint t = *(nint*)_itemVar;
        return t == 0 ? null : (byte*)(t + id * 0x44);
    }

    static ushort Eff(byte* it) => it == null ? (ushort)0 : *(ushort*)(it + 0x28);

    static int MemberOf(nint unit) => (*(byte*)unit & 4) != 0 ? -1 : *(short*)(unit + 2);

    static int HasHook(nint unit, ushort id)
    {
        int r = _has!.OriginalFunction(unit, id);
        if (r != 0) return r;
        try
        {
            int m = MemberOf(unit);
            if (m >= 0 && id != 0x8B && Eff(Item(Equip(m)[2])) == id)
            {
                if (Logged.Add(0x20000 + id)) Mod.Info($"equip fix: accessory effect {id:X} on (member {m})");
                return 1;
            }
        }
        catch (Exception e) { Mod.Error("equip fix has: " + e.Message); }
        return r;
    }

    static ushort CountHook(nint unit, ushort id)
    {
        ushort r = _count!.OriginalFunction(unit, id);
        try
        {
            int m = MemberOf(unit);
            if (m >= 0 && id != 0x8B && Eff(Item(Equip(m)[2])) == id)
            {
                if (Logged.Add(0x30000 + id)) Mod.Info($"equip fix: accessory count {id:X} +1 (member {m})");
                r++;
            }
        }
        catch (Exception e) { Mod.Error("equip fix count: " + e.Message); }
        return r;
    }

    static byte StatHook(nint persona, ushort stat)
    {
        byte r = _stat!.OriginalFunction(persona, stat);
        if (stat > 4) return r;
        try
        {
            int m = PersonaOwner(persona);
            if (m < 0) return r;
            short* eq = Equip(m);
            int add = 0;
            for (int s = 0; s < 2; s++) { byte* it = Item(eq[s]); if (it != null) add += *(short*)(it + RawOff[stat]); }
            int e = Eff(Item(eq[2]));
            if (e >= StatBase[stat] && e <= StatBase[stat] + 4) add += e - StatBase[stat] + 1;
            else if (e == StatTen[stat]) add += 10;
            else if (e >= 0x3F && e <= 0x43) add += e - 0x3F + 1;
            else if (e == 0x8B) add += 10;
            if (add == 0) return r;
            if (Logged.Add(m * 1000 + stat * 100 + add)) Mod.Info($"equip fix: member {m} stat {stat} base {r} + {add} (weapon {eq[0]:X} armor {eq[1]:X} acc {eq[2]:X})");
            return (byte)Math.Clamp(r + add, 0, 255);
        }
        catch (Exception ex) { Mod.Error("equip fix stats: " + ex.Message); return r; }
    }

    static bool WeaponOnly(int e) => (e >= 0x24 && e <= 0x3B) || (e >= 0x5C && e <= 0x5E);

    static ushort SlotHook(nint unit, ushort slot)
    {
        if (slot < 0x100)
        {
            ushort r = _slot!.OriginalFunction(unit, slot);
            if (slot != 0) return r;
            try
            {
                int m = MemberOf(unit);
                if (m < 0) return r;
                short* eq = Equip(m);
                for (int s = 0; s < 3; s++)
                {
                    byte* it = Item(eq[s]); int e = Eff(it);
                    if (!WeaponOnly(e)) continue;
                    WeaponAilment(e, *(short*)(it + 0x2A));
                    return (ushort)e;
                }
            }
            catch (Exception e) { Mod.Error("equip fix slot: " + e.Message); }
            return r;
        }
        // Patched vow / pin site: slot = 0x100 + wanted id. Sum the value over weapon, armor, accessory.
        int want = slot - 0x100;
        _pending = -1;
        try
        {
            int m = MemberOf(unit);
            if (m < 0) return 0;
            short* eq = Equip(m);
            int sum = 0;
            for (int s = 0; s < 3; s++)
            {
                byte* it = Item(eq[s]);
                if (Eff(it) == want) sum += *(short*)(it + 0x2A);
            }
            if (sum == 0) return 0;
            // Pin is "1 - value": past 100 % damage turns into healing. Cap at the mod's best single item (Pin 90, Vow 100).
            sum = Math.Min(sum, want >= 0xC1 ? 90 : 100);
            if (Logged.Add(0x10000 + want * 1000 + sum)) Mod.Info($"equip fix: member {m} {(want >= 0xC1 ? "pin" : "vow")} {want:X} = {sum} %");
            _pending = sum / 100f;
            return (ushort)want;
        }
        catch (Exception e) { Mod.Error("equip fix vow/pin: " + e.Message); return 0; }
    }

    const int AilFirst = 868, AilCount = 27;     // own rows, last free ids of the active range
    static readonly byte[] AilFlag = { 0x10, 0x20, 0x04, 0x02, 0x01, 0x40, 0x80, 0x08, 0xFE };
    static readonly ushort[] AilElement = { 8, 9, 10, 11, 12, 13, 14, 15, 0xFFFF };
    static readonly byte[] AilChance = { 10, 30, 40 };
    static nint _ailSite;
    static bool _ailPatched;

    // Called from the game's own slot-0 read, right before it picks the ailment skill id.
    static void WeaponAilment(int e, int value)
    {
        byte* row = SkillExpand.ActiveRow(AilFirst);
        if (_ailSite == 0 || row == null) return;
        if (!_ailPatched)
        {
            var at = new List<nint>();
            for (nint p = _ailSite; p < _ailSite + 0x2C0 && at.Count < AilCount; p++)
                if (*(byte*)p == 0xB9 && *(int*)(p + 1) == 0x190 + at.Count && *(ushort*)(p + 5) == 0x8B4C) at.Add(p + 1);
            if (at.Count != AilCount) { Mod.Error($"equip fix: {at.Count} of {AilCount} weapon ailment sites, off"); _ailSite = 0; return; }
            for (int i = 0; i < AilCount; i++) Mod.WriteBytes(at[i], BitConverter.GetBytes(AilFirst + i));
            _ailPatched = true;
            Mod.Info("equip fix: weapon ailments on own skill rows");
        }
        int n = e >= 0x5C ? 24 + e - 0x5C : e - 0x24, kind = n / 3;
        row = SkillExpand.ActiveRow(AilFirst + n);
        new Span<byte>(row, 0x2C).Clear();
        row[4] = row[5] = 2; row[8] = 1; row[0xD] = 2; row[0x12] = 100; row[0x13] = row[0x14] = 1;
        row[0x1C] = (byte)(kind == 8 ? 3 : 1);
        row[0x1D] = (byte)(value > 0 ? Math.Min(value, 99) : AilChance[n % 3]);
        row[0x20] = AilFlag[kind];
        *SkillExpand.ElementWord(AilFirst + n) = AilElement[kind];
    }

    // Member who wears this Persona: party Personas 0xC0-0xD7 by owner, any other = the protagonist.
    static int PersonaOwner(nint persona)
    {
        int id = *(ushort*)(persona + 2);
        return id >= 0xC0 && id <= 0xD7 ? *(short*)(*(nint*)_ownerVar + (id - 0xC0) * 0x26E) : 1;
    }

    // Equipment of the wearer, null when nobody wears it (compendium and fusion previews are not in the stock).
    static short* Gear(nint persona)
    {
        if (persona == 0 || _itemVar == 0 || _memberVar == 0 || _ownerVar == 0 || _party == null) return null;
        int id = *(ushort*)(persona + 2);
        if (id is < 0xC0 or > 0xD7)
        {
            long d = persona - *_party - 0xA34;
            if (d < 0 || d >= 12 * 0x30) return null;
        }
        int m = PersonaOwner(persona);
        return m is > 0 and < 9 ? Equip(m) : null;
    }

    // Passive skill of the wearer's accessory (the game adds it to the Persona's 8), 0 = none.
    public static int AccessorySkill(nint persona)
    {
        short* eq = Gear(persona);
        byte* it = eq == null ? null : Item(eq[2]);
        return it == null ? 0 : *(ushort*)(it + 0x24);
    }

    // Gear effect ids run Fire, Ice, Wind, Elec; game elements run 1 Fire, 2 Ice, 3 Elec, 4 Wind.
    static int GearOrder(int el) => el == 3 ? 3 : el == 4 ? 2 : el - 1;

    // Resist / Repel / Drain bits from gear effects: element 1-4, or 8-15 for ailments.
    public static uint GearBits(nint persona, int el)
    {
        short* eq = Gear(persona);
        if (eq == null) return 0;
        uint bits = 0;
        for (int s = 0; s < 3; s++)
        {
            int e = Eff(Item(eq[s]));
            if (el >= 8) { if (e == 0x4B + el - 8) bits |= 0x10000000; continue; }
            int o = GearOrder(el);
            if (e == 0x90 + o) bits |= 0x10000000;
            else if (e == 0x94 + o) bits |= 0x02000000;
            else if (e == 0x98 + o) bits |= 0x04000000;
        }
        return bits;
    }

    static readonly float[] CutStep = { 0.9f, 0.8f, 0.7f };

    // Damage factor of the wearer's gear for Physical, Fire, Ice, Elec, Wind (Reduce ... Damage effects and Pins).
    public static float[] Cuts(nint persona)
    {
        var cut = new float[] { 1, 1, 1, 1, 1 };
        short* eq = Gear(persona);
        if (eq == null) return cut;
        for (int el = 0; el < 5; el++)
        {
            int o = el == 0 ? 0 : GearOrder(el), pin = 0;
            uint seen = 0;      // the game asks "has it", so the same effect twice counts once
            for (int s = 0; s < 3; s++)
            {
                byte* it = Item(eq[s]); int e = Eff(it);
                if (el > 0 && e == 0xC1 + o) pin += *(short*)(it + 0x2A);
                if (el == 0 ? e is >= 0x5F and <= 0x61 : e is >= 0x6E and <= 0x70) seen |= 1u << (e - (el == 0 ? 0x5F : 0x6E));
                if (el > 0 && e >= 0x62 + o * 3 && e < 0x65 + o * 3) seen |= 8u << (e - 0x62 - o * 3);
            }
            for (int i = 0; i < 6; i++) if ((seen >> i & 1) != 0) cut[el] *= CutStep[i % 3];
            cut[el] *= 1f - Math.Min(pin, 90) / 100f;
        }
        return cut;
    }

    static float AccHook(nint unit)
    {
        if (_pending >= 0) { float v = _pending; _pending = -1; return v; }
        return _acc!.OriginalFunction(unit);
    }

}
