// Separate Analysis knowledge for Slash, Pierce, Water and Earth.
// The game has one bit per element, so a Slash hit would also reveal Strike and Pierce.
// Stored in AnalysisReveal.bin by a hash of the save, save files aren't changed.
// AnalysisSubKnown.bin is the old format and only gets read.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class SubKnowledge
{
    [Function(CallingConventions.Microsoft)] public delegate int KnownFn(ushort enemy, ushort element);
    [Function(CallingConventions.Microsoft)] public delegate void SetFn(ushort enemy, ushort element);
    [Function(CallingConventions.Microsoft)] public delegate void ClearFn(ushort enemy);
    [Function(CallingConventions.Microsoft)] public delegate void ClearAllFn();

    const int Ids = 1024;
    static readonly byte[] _bits = new byte[Ids * 2];   // [id] = variants, [Ids + id] = ailments (bit = column of the ailment view)
    static string _file = "", _store = "";
    static IHook<KnownFn>? _known;
    static IHook<SetFn>? _set;
    static IHook<ClearFn>? _clear;
    static IHook<ClearAllFn>? _clearAll;
    [Function(CallingConventions.Microsoft)] public delegate uint RollFn(ushort skill, nint attacker, nint target, uint result, nint a5, nint a6);
    [Function(CallingConventions.Microsoft)] public delegate nint WriteFn(nint a1, nint size, nint flags, nint a4, nint a5);
    [Function(CallingConventions.Microsoft)] public delegate void ReadFn(nint a1, nint data, nint size);
    [Function(CallingConventions.Microsoft)] public delegate void ResetFn();
    static IHook<WriteFn>? _write;
    static IHook<ReadFn>? _read;
    static IHook<ResetFn>? _reset;
    static nint* _gameBits;   // the game's known bits: enemy * 8 + element, 0x174 bytes
    static readonly byte[] _old = new byte[Ids];
    const int KeyStart = 0x34, KeyBytes = 0x34F00;   // skips the header; save data is 0x35351 bytes, the end holds only the checksum
    const int MaxSaves = 400, Rec = 16 + Ids * 2;   // record = MD5 + bits, newest last
    static IHook<RollFn>? _roll;
    static nint* _skills;   // skill table, 0x2C per skill: +0x1C mode (1 each ailment, 2 cure, 3 one at random), +0x20 ailment bits
    // skill ailment bit (Dizzy Rage Fear Mute Panic Poison Exhaust Enervate) -> ailment view column
    static readonly int[] AilColumn = { 4, 3, 2, 7, 0, 1, 5, 6 };
    static IAsmHook? _hit;
    // Analysis column (AnalysisStrip order) -> variant bit, -1 = column without variants
    static readonly int[] ColumnBit = { 1, 0, 2, -1, 3, 4, -1, 5, 6, -1, -1, -1 };

    public static void Start()
    {
        if (!AnalysisStrip.Active) return;
        _file = Path.Combine(Mod.ModDir, "AnalysisSubKnown.bin");
        _store = Path.Combine(Mod.ModDir, "AnalysisReveal.bin");
        try { if (File.Exists(_file)) { var b = File.ReadAllBytes(_file); Array.Copy(b, _old, Math.Min(b.Length, Ids)); } }
        catch (Exception e) { Mod.Error("sub knowledge: " + _file + " unreadable: " + e.Message); }
        var h = Mod.Hooks;
        Mod.Scan("0F B7 90 A4 00 00 00 0F BE C1 0F B7 C8 B8 01 00 00 00 44 8D 04 D1 48 8B 15 ?? ?? ?? ?? 45 8B C8 41 83 E0 1F",
            "AnalysisHitReveal", a =>
            {
                _gameBits = (nint*)Mod.RipTarget(a + 0x19);
                nint cb = (nint)(delegate* unmanaged<int, void>)&Hit;
                _hit = h.CreateAsmHook(new[]
                {
                    "use64",
                    "push rax", "push rcx", "push rdx", "push r8", "push r9", "push r10", "push r11",
                    "sub rsp, 0x88",                       // 7 pushes (56) + 0x88 = 0xC0: keeps 16-byte alignment
                    "movdqu [rsp + 0x20], xmm0", "movdqu [rsp + 0x30], xmm1", "movdqu [rsp + 0x40], xmm2",
                    "movdqu [rsp + 0x50], xmm3", "movdqu [rsp + 0x60], xmm4", "movdqu [rsp + 0x70], xmm5",
                    "mov ecx, r8d",
                    $"mov rax, {cb}",
                    "call rax",
                    "movdqu xmm0, [rsp + 0x20]", "movdqu xmm1, [rsp + 0x30]", "movdqu xmm2, [rsp + 0x40]",
                    "movdqu xmm3, [rsp + 0x50]", "movdqu xmm4, [rsp + 0x60]", "movdqu xmm5, [rsp + 0x70]",
                    "add rsp, 0x88",
                    "pop r11", "pop r10", "pop r9", "pop r8", "pop rdx", "pop rcx", "pop rax",
                }, a + 0x1D, AsmHookBehaviour.ExecuteFirst).Activate();
            });
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 0F B7 D9 48 8D 0D ?? ?? ?? ?? 0F B7 FA E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 44",
            "AnalysisSet", a => _set = h.CreateHook<SetFn>(Set, a).Activate());
        Mod.Scan("40 53 48 83 EC 20 0F B7 D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 15 ?? ?? ?? ?? 8B CB C1 E1 03 41 B9 01",
            "AnalysisClear", a => _clear = h.CreateHook<ClearFn>(Clear, a).Activate());
        Mod.Scan("48 83 EC 28 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 33 D2 8D 4A 05 0F 1F 40 00 48 89 10",
            "AnalysisClearAll", a => _clearAll = h.CreateHook<ClearAllFn>(ClearAll, a).Activate());
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 0F B7 D9 0F B7 FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? B9 04 40 00 00",
            "AnalysisKnown (sub)", a => _known = h.CreateHook<KnownFn>(Known, a).Activate());
        Mod.Scan("48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 20 0F B7 F1 41 0F B7 E9 48 8D 0D ?? ?? ?? ?? 49 8B F8 48 8B DA E8 ?? ?? ?? ?? 4C 6B C6 2C",
            "SkillAilments", a => { _skills = (nint*)Mod.RipTarget(a + 0x34); _roll = h.CreateHook<RollFn>(Roll, a).Activate(); });
        Mod.Scan("48 89 5C 24 08 48 89 74 24 18 48 89 7C 24 20 55 41 54 41 55 41 56 41 57 48 8B EC 48 83 EC 60 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 45 F8 48 8D 0D ?? ?? ?? ?? 41 8B F1 45 8B F8",
            "SaveWrite", a => _write = h.CreateHook<WriteFn>(Write, a).Activate());
        Mod.Scan("48 89 5C 24 08 48 89 74 24 10 44 89 44 24 18 57 48 83 EC 20 48 8D 0D ?? ?? ?? ?? 48 8B DA E8 ?? ?? ?? ?? 33 C9 48 8D 43 10",
            "SaveRead", a => _read = h.CreateHook<ReadFn>(Read, a).Activate());
        Mod.Scan("48 89 5C 24 10 48 89 6C 24 18 48 89 74 24 20 57 41 56 41 57 48 83 EC 20 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8D 15 ?? ?? ?? ?? 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05",
            "GameDataReset", a => _reset = h.CreateHook<ResetFn>(() => { _reset!.OriginalFunction(); Array.Clear(_bits); }, a).Activate());
        Mod.Info($"sub knowledge: own Analysis bits for Slash / Strike / Pierce, Ice / Water, Wind / Earth ");
    }

    static int Family(int el) => el switch { 0 => 0x07, 2 => 0x18, 4 => 0x60, _ => 0 };

    // Variant bit of element el hit as sub k (-1 = plain); 0 for elements without sub columns.
    static int Variant(int el, int k) => el switch
    {
        0 => k == 0 ? 0x02 : k == 1 ? 0x04 : 0x01,
        2 => k == 2 ? 0x10 : 0x08,
        4 => k == 3 ? 0x40 : 0x20,
        _ => 0,
    };

    static bool Own(int id, int el, int bit)
    {
        int fam = Family(el);
        if (fam == 0 || bit == 0 || (uint)id >= Ids) return true;
        int b = _bits[id] & fam;
        return b == 0 || (b & bit) != 0;
    }

    // Known state of enemy id for element el as sub k (-1 = plain): game bit and own variant bit.
    public static bool KnownSub(ushort id, int el, int k, int gameKnown) =>
        gameKnown != 0 && (_known == null || Own(id, el, Variant(el, k)));

    // Rise's weakness reveal (RiseScan)
    const int GameIds = 0x174;
    static readonly byte[] _seen = new byte[GameIds];   // game bits hidden while the reveal runs
    public static int VariantBit(int el, int k) => _known == null ? 0 : Variant(el, k);
    public static void MarkRevealed(int id, int bits) => Mark(id, bits);
    public static bool GameKnows(int id, int el) => _gameBits != null && *_gameBits != 0 && (uint)id < GameIds && (((byte*)*_gameBits)[id] >> el & 1) != 0;
    // This variant was known before the reveal started (its game bit is hidden now).
    public static bool Hidden(int id, int el, int bit) => (uint)id < GameIds && (_seen[id] >> el & 1) != 0 && (_bits[id] & bit) != 0;

    // The game skips an element it knows. Where only some variants are known, hide its bit so the others are checked.
    public static bool HidePartlyKnown()
    {
        Array.Clear(_seen);
        if (_known == null || _gameBits == null || *_gameBits == 0) return false;
        byte* g = (byte*)*_gameBits; bool any = false;
        for (int id = 0; id < GameIds; id++)
            foreach (int el in new[] { 0, 2, 4 })
            {
                int own = _bits[id] & Family(el);
                if ((g[id] >> el & 1) == 0 || own == 0 || own == Family(el)) continue;
                _seen[id] |= (byte)(1 << el); g[id] &= (byte)~(1 << el); any = true;
            }
        return any;
    }

    public static void Unhide()
    {
        if (_gameBits == null || *_gameBits == 0) return;
        byte* g = (byte*)*_gameBits;
        for (int id = 0; id < GameIds; id++) g[id] |= _seen[id];
        Array.Clear(_seen);
    }

    static bool Mark(int id, int bits)
    {
        if ((uint)id >= Ids * 2 || (_bits[id] | bits) == _bits[id]) return false;
        _bits[id] |= (byte)bits;
        return true;
    }

    static byte[] Key(nint data) => System.Security.Cryptography.MD5.HashData(new ReadOnlySpan<byte>((void*)(data + KeyStart), KeyBytes));

    static int Find(byte[] all, byte[] key)
    {
        for (int o = all.Length - Rec; o >= 0; o -= Rec) if (all.AsSpan(o, 16).SequenceEqual(key)) return o;
        return -1;
    }

    static byte[] ReadStore()
    {
        if (!File.Exists(_store)) return Array.Empty<byte>();
        var b = File.ReadAllBytes(_store);
        return b.Length % Rec == 0 ? b : b[..(b.Length / Rec * Rec)];
    }

    // The game made save data: keep our bits under its hash.
    static nint Write(nint a1, nint size, nint flags, nint a4, nint a5)
    {
        nint data = _write!.OriginalFunction(a1, size, flags, a4, a5);
        try
        {
            if (data == 0 || _bits.All(b => b == 0)) return data;   // nothing to keep (also the empty data made at the title)
            byte[] key = Key(data + 4), all = ReadStore();
            int at = Find(all, key);
            var list = new List<byte>(all.Length + Rec);
            list.AddRange(all);
            if (at >= 0) list.RemoveRange(at, Rec);
            if (list.Count >= MaxSaves * Rec) list.RemoveRange(0, list.Count - (MaxSaves - 1) * Rec);
            list.AddRange(key); list.AddRange(_bits);
            File.WriteAllBytes(_store + ".tmp", list.ToArray());
            File.Move(_store + ".tmp", _store, true);
            Mod.Debug($"sub knowledge: stored for save {Convert.ToHexString(key, 0, 4)} ({list.Count / Rec} saves)");
        }
        catch (Exception e) { Mod.Error("sub knowledge (save): " + e.Message); }
        return data;
    }

    // The game reads save data: take the bits stored with it. A save without an entry (made before this
    // feature) gets the old shared bits, but only for elements the save itself knows, and no ailments.
    static void Read(nint a1, nint data, nint size)
    {
        byte[]? key = null;
        try { if (data != 0) key = Key(data); } catch (Exception e) { Mod.Error("sub knowledge (load): " + e.Message); }
        _read!.OriginalFunction(a1, data, size);
        try
        {
            if (key == null) return;
            var all = ReadStore();
            int at = Find(all, key);
            Array.Clear(_bits);
            if (at >= 0) Array.Copy(all, at + 16, _bits, 0, _bits.Length);
            else if (_gameBits != null && *_gameBits != 0)
                for (int id = 0; id < 0x174; id++)
                    foreach (int el in new[] { 0, 2, 4 })
                        if ((((byte*)*_gameBits)[id] >> el & 1) != 0) _bits[id] |= (byte)(_old[id] & Family(el));
            Mod.Debug($"sub knowledge: load {Convert.ToHexString(key, 0, 4)} size 0x{size:X}: {(at >= 0 ? "own entry" : "no entry, old shared bits")}, " +
                      $"{_bits.Take(Ids).Count(b => b != 0)} enemies, {_bits.Skip(Ids).Count(b => b != 0)} with ailments");
        }
        catch (Exception e) { Mod.Error("sub knowledge (load): " + e.Message); }
    }

    // A party skill that can inflict an ailment reveals that ailment's column, also when it fails or the target is immune. A skill
    // that picks one ailment at random only reveals the one that landed.
    static uint Roll(ushort skill, nint attacker, nint target, uint result, nint a5, nint a6)
    {
        uint r = _roll!.OriginalFunction(skill, attacker, target, result, a5, a6);
        try
        {
            if ((result & 6) != 0 || attacker == 0 || target == 0 || (*(byte*)attacker & 4) != 0 || (*(byte*)target & 4) == 0) return r;
            byte* s = (byte*)(*_skills + skill * 0x2C);
            uint bits = s[0x1C] switch { 1 => s[0x20], 3 => r & s[0x20], _ => 0u };
            int known = 0, id = *(ushort*)(target + 2);
            for (int i = 0; i < 8; i++) if ((bits & 1u << i) != 0) known |= 1 << AilColumn[i];
            if (known != 0 && id < Ids && Mark(Ids + id, known)) Mod.Debug($"ailment known: enemy {id} skill {skill} -> 0x{_bits[Ids + id]:X2}");
        }
        catch (Exception e) { Mod.Error("sub knowledge (ailment roll): " + e.Message); }
        return r;
    }

    [UnmanagedCallersOnly]
    static void Hit(int bit)
    {
        try
        {
            int id = bit >> 3, el = bit & 7, k = SubAffinity.Current;
            int v = Variant(el, k);
            if (v == 0) return;
            if (Mark(id, v)) Mod.Debug($"sub knowledge: enemy {id} el {el} sub {k} -> 0x{_bits[id]:X2}");
        }
        catch (Exception e) { Mod.Error("sub knowledge (hit): " + e.Message); }
    }

    static void Set(ushort enemy, ushort el)
    {
        _set!.OriginalFunction(enemy, el);
        try { Mark(enemy, Family(el)); } catch (Exception e) { Mod.Error("sub knowledge (set): " + e.Message); }
    }

    static void Clear(ushort enemy)
    {
        _clear!.OriginalFunction(enemy);
        if (enemy < Ids && (_bits[enemy] | _bits[Ids + enemy]) != 0) _bits[enemy] = _bits[Ids + enemy] = 0;
    }

    static void ClearAll()
    {
        _clearAll!.OriginalFunction();
        Array.Clear(_bits);
    }

    // True once Known 0x1400993F0 is hooked (Analysis ailment view needs it).
    public static bool Hooked => _known != null;
    static readonly ushort[] VanillaEls = { 0, 1, 2, 3, 4, 6, 7 };

    static int Known(ushort enemy, ushort el)
    {
        // Analysis ailment view: an ailment column is known once the party used that ailment on the enemy (Roll) or all 7 vanilla affinities are known
        // (game bits only; elements 8+ must never reach the game's bit array, it is enemy*8 + el).
        if (AnalysisStrip.AilmentElement() >= 0 || AnalysisStrip.AilmentColumn())
        {
            int col = AnalysisStrip.AilmentElement() - 8;
            if (col >= 0 && enemy < Ids && (_bits[Ids + enemy] & 1 << col) != 0) return 1;
            try { foreach (var e in VanillaEls) if (_known!.OriginalFunction(enemy, e) == 0) return 0; return 1; }
            catch (Exception ex) { Mod.Error("sub knowledge (ailment): " + ex.Message); return 0; }
        }
        int r = _known!.OriginalFunction(enemy, el);
        if (r == 0) return 0;
        try
        {
            int c = AnalysisStrip.CurrentColumn();
            if (c >= 0 && ColumnBit[c] >= 0 && !Own(enemy, el, 1 << ColumnBit[c])) return 0;
        }
        catch (Exception e) { Mod.Error("sub knowledge (known): " + e.Message); }
        return r;
    }
}
