using System.Runtime.InteropServices;
// Slash, Pierce, Water and Earth affinities.
// In the engine these skills are still Phys / Ice / Wind, only the target's resistance is looked up in ExtraAffinities.xlsx.
// No entry means the parent affinity is used.
// Raw words: 0x100 Nul, 0x200 Rpl, 0x400 Dr, 0x800 Wk, 0x1000 Str, low byte = % / 5
// Enemies *(0x140EC0970)[id*16 + el], Personas *(0x140EC0988)[id*16 + el]
// During an action the getter puts the sub word in, calls the original and restores it.
// AI scripts can ask for a sub with elements 16-19.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;
using Reloaded.Hooks.Definitions.Enums;

namespace p4g64.nightmare;

static unsafe class SubAffinity
{
    public static readonly (string Name, short Parent)[] Subs = { ("Slash", 0), ("Pierce", 0), ("Water", 2), ("Earth", 4) };
    // AI scripts pass this + 0 Slash, 1 Pierce, 2 Water, 3 Earth. Not supported by AI_CHK_EN_HAS_WEAK_BUTNOTGUARDING_*.
    public const short AiElementBase = 16;

    [Function(CallingConventions.Microsoft)] public delegate nint ExecAction(nint ctx);
    [Function(CallingConventions.Microsoft)] public delegate uint Affinity(nint stats, short element);
    [Function(CallingConventions.Microsoft)] public delegate nint GetPersona(ushort member);

    sealed class SubData { public readonly HashSet<ushort> Skills = new(); public readonly Dictionary<ushort, ushort> Enemy = new(), Persona = new(); }
    static readonly SubData[] _d = Subs.Select(_ => new SubData()).ToArray();
    static readonly Dictionary<ushort, int> _basic = new();     // member id -> sub index of the normal attack
    static readonly Dictionary<ushort, int> _enemyBasic = new();  // UNIT id -> sub index (sheet "Enemy Basic Attack")

    static IHook<ExecAction>? _exec;
    static IHook<Affinity>? _aff, _raw;
    [Function(CallingConventions.Microsoft)] public delegate int UsedElement(nint unit, int element);
    static IHook<UsedElement>? _used;
    // AI_*_USES_ELEMENT_SKILL( SkillOnly + element 0-7 ) = true only for a real skill. The plain 0-7 check also
    // accepts a normal attack, Guard (skill id 0 = Physical) and items (item id read as a skill id).
    public const int SkillOnly = 100;
    static GetPersona? _persona;
    static nint _enemyTbl, _personaTbl, _unitSeg0;
    const int UnitStride = 60, UnitSkillsOff = 14, UnitMax = 368;
    internal static void SetUnitSeg0(nint g0) => _unitSeg0 = g0;
    static int _ctx = -1;
    static nint _actor;

    // Passives 896-919: (Strike, Slash, Pierce, Water, Earth, Almighty) x (Resist, Null, Repel, Drain).
    // Ice / Wind passives don't cover Water / Earth, _noParent turns them off in the getter.
    public const int PassiveFirst = 896, PassiveGroups = 6, AlmightyGroup = 5, Almighty = 5;
    static nint _noParent;
    static IAsmHook? _mergeHook;
    static byte* _masakados;     // bit number in the game's "bts ebx, n" for Masakados: 0x18 Null, 0x1C Resist (Masakados.expatch)
    // What Masakados (0x1FB) gives right now, as a passive bit.
    public static uint MasakadosBit => _masakados == null ? 0x10000000u : 1u << (*_masakados & 31);

    public static void Start()
    {
        string file = Path.Combine(Mod.ModDir, "ExtraAffinities.xlsx");
        if (!Load(file)) return;
        Mod.Info("sub-affinities: " + string.Join(", ", Subs.Select((s, k) => $"{s.Name} {_d[k].Skills.Count} skills/{_d[k].Enemy.Count} enemies/{_d[k].Persona.Count} Personas")) + $", basic attack {_basic.Count}, enemy basic attack {_enemyBasic.Count}");
        Mod.Scan("48 89 5C 24 18 55 57 41 54 41 56 41 57 48 83 EC 20 48 8B F9 44 0F BF F2 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 45 33 FF 41 8B EE",
            "AffinityGetter (sub)", a =>
            {
                if (*(byte*)(a + 0x6C) != 0xE8 || *(byte*)(a + 0x78) != 0xE8 || *(ushort*)(a + 0x8E) != 0x8B48)
                { Mod.Error("sub-affinities: getter layout differs, off"); return; }
                _persona = Mod.Hooks.CreateWrapper<GetPersona>(Mod.RipTarget(a + 0x6D), out _);
                _enemyTbl = Mod.RipTarget(a + 0x91);
                nint pf = Mod.RipTarget(a + 0x79);
                if (*(ushort*)(pf + 0x1C) != 0x8B48) { Mod.Error("sub-affinities: Persona table read differs, off"); return; }
                _personaTbl = Mod.RipTarget(pf + 0x1F);
                _aff = Mod.Hooks.CreateHook<Affinity>(Aff, a).Activate();
            });
        // Rain Leg Musha: Analysis showed Resist for Slash / Pierce, but hits were BLOCK. The
        // Analysis badge 0x1400DFEB0 reads the enemy table directly through 0x1400D3520(stats, el), not this
        // getter, so it always showed the parent. Same swap on that read. Top level: a Scan inside a Scan callback never runs.
        _noParent = Marshal.AllocHGlobal(1);
        *(byte*)_noParent = 0;
        // Masakados check ... "test r13w, r13w; mov r13, [rsp+0x58]" (9 bytes, no branch) right before the merge.
        Mod.Scan("BA FB 01 00 00 48 8B CF E8 ?? ?? ?? ?? 85 C0 74 04 0F BA EB 18 66 45 85 ED 4C 8B 6C 24 58",
            "AffinityGetter passive merge (sub)", a => { _masakados = (byte*)a + 20; _mergeHook = Mod.Hooks.CreateAsmHook(new[]
            {
                "use64", "push rax", $"mov rax, {_noParent}", "cmp byte [rax], 0", "je nmNoParOut", "xor ebx, ebx",
                "nmNoParOut:", "pop rax",
            }, a + 0x15, AsmHookBehaviour.ExecuteFirst).Activate(); });
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 48 8B D9 48 0F BF FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 0F B7 4B 04 48 C1 E1 04",
            "EnemyAffinityRaw (sub)", r => _raw = Mod.Hooks.CreateHook<Affinity>(RawAff, r).Activate());
        Mod.Scan("48 89 5C 24 20 56 57 41 55 41 56 41 57 48 81 EC 70 01 00 00 0F 29 B4 24 60 01 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 30 01 00 00 4C 8B E9",
            "ExecuteAction (sub)", a => _exec = Mod.Hooks.CreateHook<ExecAction>(Exec, a).Activate());
        // Element of a unit's last action, behind AI_MY / ALLY_OR_SELF / EN _USES_ELEMENT_SKILL.
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 48 8B D9 8B FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 4B 38 0F B7 93 BE 00 00 00 48 8B 89 F0 0C 00 00 E8",
            "AI UsedElement (sub)", a => _used = Mod.Hooks.CreateHook<UsedElement>(Used, a).Activate());
    }

    // 16-19 = used a Slash / Pierce / Water / Earth skill, 100-107 = used a skill of element 0-7 that has no
    // sub (so 100 = Strike, 102 = Ice but not Water, 104 = Wind but not Earth): every skill answers to exactly one value.
    // 116 / 117 = the game's own 16 (healing) and 17 (support), which 16-19 above cover up. Action kind +0xBC: 2 = skill; +0xBE = its id.
    static int Used(nint unit, int el)
    {
        bool sub = el >= AiElementBase && el < AiElementBase + Subs.Length, strict = el >= SkillOnly && el < SkillOnly + 8;
        if (el is SkillOnly + 0x10 or SkillOnly + 0x11) return _used!.OriginalFunction(unit, el - SkillOnly);
        if (!sub && !strict) return _used!.OriginalFunction(unit, el);
        int kind = *(ushort*)(unit + 0xBC); ushort id = *(ushort*)(unit + 0xBE);
        int hit = kind != 2 ? 0 : sub ? (SubOfSkill(id) == el - AiElementBase ? 1 : 0) : SubOfSkill(id) < 0 ? _used!.OriginalFunction(unit, el - SkillOnly) : 0;
        Mod.Debug($"ai used element {el}: kind {kind} skill {id} -> {hit}");
        return hit;
    }

    // Sub index of a party member's normal attack (sheet "Basic Attack"), -1 = plain Phys.
    public static int BasicSub(nint stats) =>
        stats != 0 && (*(byte*)stats & 4) == 0 && _basic.TryGetValue(*(ushort*)(stats + 2), out int b) ? b : -1;

    // Skill ids listed for sub-affinity k (Skills sheet).
    public static IEnumerable<ushort> SkillsOf(int k) => _d[k].Skills;

    // Sub index of the action running now (-1 = plain element or no action).
    public static int Current => _ctx;

    public static int SubOfSkill(ushort skill)
    {
        for (int k = 0; k < Subs.Length; k++) if (_d[k].Skills.Contains(skill)) return k;
        return -1;
    }

    // Affinity of stats for element el as a sub-affinity skill of index sub (-1 = plain element) would see it,
    // through getter (a wrapper of the game getter, so this module's hook does the swap).
    public static uint Query(nint stats, short el, int sub, Func<nint, short, uint> getter)
    {
        if (sub < 0 || _aff == null) return getter(stats, el);
        int prev = _ctx; nint prevActor = _actor;
        _ctx = sub; _actor = 0;
        try { return getter(stats, el); }
        finally { _ctx = prev; _actor = prevActor; }
    }

    // Runs f with sub-affinity k as the current context (target words swapped like a sub skill hitting it).
    public static void WithSub(int k, Action f)
    {
        if (k < 0 || _aff == null) { f(); return; }
        int prev = _ctx; nint prevActor = _actor;
        _ctx = k; _actor = 0;
        try { f(); }
        finally { _ctx = prev; _actor = prevActor; }
    }

    // Persona status: affinity of a Persona (pointer as the status builder gets it, pid at +2) for sub k,
    // through getter(persona, parent element) with the Persona table word swapped for the sub word (if it has one).
    public static uint PersonaQuery(nint persona, int k, Func<nint, ushort, uint> getter)
    {
        ushort parent = (ushort)Subs[k].Parent;
        ushort* slot = null; ushort old = 0;
        try
        {
            if (_personaTbl != 0 && persona != 0 && _d[k].Persona.TryGetValue(*(ushort*)(persona + 2), out ushort w))
            {
                nint pt = *(nint*)_personaTbl;
                if (pt != 0) { slot = (ushort*)pt + *(ushort*)(persona + 2) * 16 + parent; old = *slot; *slot = w; }
            }
        }
        catch (Exception e) { Mod.Error("sub-affinities (status): " + e.Message); slot = null; }
        try { return getter(persona, parent); }
        finally { if (slot != null) *slot = old; }
    }

    static nint Exec(nint ctx)
    {
        int prev = _ctx; nint prevActor = _actor;
        try
        {
            int k = -1;
            nint unit = *(nint*)(ctx + 0x38);
            nint st = unit == 0 ? 0 : *(nint*)(unit + 0xCF0);
            if (*(ushort*)(ctx + 0xAC) == 1)
            {
                if (st != 0 && (*(byte*)st & 4) == 0 && _basic.TryGetValue(*(ushort*)(st + 2), out int b)) k = b;
                // Enemy: battle unit +0xA4 = UNIT id (stats+4 changes with AI_CHANGE_AFFINITY_SET, so not that one).
                else if (st != 0 && (*(byte*)st & 4) != 0 && _enemyBasic.TryGetValue(*(ushort*)(unit + 0xA4), out int e)) k = e;
            }
            else k = SubOfSkill(*(ushort*)(ctx + 0xAE));
            _ctx = k; _actor = st;
        }
        catch (Exception e) { Mod.Error("sub-affinities (exec): " + e.Message); }
        try { return _exec!.OriginalFunction(ctx); }
        finally { _ctx = prev; _actor = prevActor; }
    }

    static ushort* Slot(nint stats, int k, out ushort word, bool enemy = false)
    {
        word = 0;
        short el = Subs[k].Parent;
        if (enemy || (*(byte*)stats & 4) != 0)
        {
            if (_enemyTbl == 0) return null;
            ushort id = *(ushort*)(stats + 4);
            nint t = *(nint*)_enemyTbl;
            return t != 0 && _d[k].Enemy.TryGetValue(id, out word) ? (ushort*)t + id * 16 + el : null;
        }
        nint p = _persona!(*(ushort*)(stats + 2));
        if (p == 0) return null;
        ushort pid = *(ushort*)(p + 2);
        nint pt = *(nint*)_personaTbl;
        return pt != 0 && _d[k].Persona.TryGetValue(pid, out word) ? (ushort*)pt + pid * 16 + el : null;
    }

    static uint Aff(nint stats, short el)
    {
        if (RiseScan.Active) return RiseRead(stats, el, Aff);
        int g = Group(stats, el);
        uint r = Swap(stats, el, _aff!);
        if (g < 0 || stats == 0) return r;
        if ((*(byte*)stats & 4) != 0)
            return StatusStrip.ApplyPassive(r, EnemyOwnBits(*(ushort*)(stats + 4), g));
        if (_persona == null) return r;
        try
        {
            nint p = _persona(*(ushort*)(stats + 2));
            return p == 0 ? r : StatusStrip.ApplyPassive(r, OwnBits(p, g));
        }
        catch (Exception e) { Mod.Error("sub passives: " + e.Message); return r; }
    }

    // Passive group of this affinity read: AI sub element 16-19 or the running sub skill on its parent
    // element -> Slash 1 / Pierce 2 / Water 3 / Earth 4; any other Phys read = Strike 0; else -1.
    // Persona of a party unit's stats (0 for enemies or when the lookup is not hooked).
    public static nint PersonaOf(nint stats) =>
        stats == 0 || (*(byte*)stats & 4) != 0 || _persona == null ? 0 : _persona(*(ushort*)(stats + 2));

    static int Group(nint stats, short el)
    {
        if (el >= AiElementBase && el < AiElementBase + Subs.Length) return el - AiElementBase + 1;
        int k = _ctx;
        if (k >= 0 && stats != _actor && el == Subs[k].Parent) return k + 1;
        return el == 0 ? 0 : el == Almighty ? AlmightyGroup : -1;
    }

    // Passive bits (getter format: 28 Resist, 24 Null, 25 Repel, 26 Drain) of the Persona's own sub passives
    // for group g, plus Masakados for Water / Earth (their parent passives are cleared by the merge hook).
    public static uint OwnBits(nint persona, int g)
    {
        uint bits = 0;
        ushort* sk = (ushort*)(persona + 0xC);
        for (int i = 0; i < 9; i++)
        {
            int id = i < 8 ? sk[i] : EquipFix.AccessorySkill(persona);
            if (id == 0x1FB && g >= 3 && g != AlmightyGroup) bits |= MasakadosBit;
            int d = id - PassiveFirst - g * 4;
            if (d >= 0 && d < 4) bits |= d switch { 0 => 0x10000000u, 1 => 0x01000000u, 2 => 0x02000000u, _ => 0x04000000u };
        }
        return bits;
    }

    // Raw enemy read, used by the Analysis panel. There's no action running then, so the sub comes from the column.
    public static bool RawHooked => _raw != null;

    static ushort* EnemySkillsPtr(ushort enemyId)
    {
        if (_unitSeg0 == 0 || enemyId >= UnitMax) return null;
        nint t = *(nint*)_unitSeg0;
        return t == 0 ? null : (ushort*)(t + enemyId * UnitStride + UnitSkillsOff);
    }

    static uint EnemyOwnBits(ushort enemyId, int g)
    {
        if (g < 0) return 0;
        ushort* sk = EnemySkillsPtr(enemyId);
        if (sk == null) return 0;
        uint bits = 0;
        for (int i = 0; i < 8; i++)
        {
            int id = sk[i];
            if (id == 0x1FB && g >= 3 && g != AlmightyGroup) bits |= MasakadosBit;
            int d = id - PassiveFirst - g * 4;
            if (d >= 0 && d < 4) bits |= d switch { 0 => 0x10000000u, 1 => 0x01000000u, 2 => 0x02000000u, _ => 0x04000000u };
        }
        return bits;
    }

    // Passive bits from an enemy's UNIT.TBL seg 0 Battle Skills[0..7] so Analysis reflects enemy passives like Resist Physical.
    static uint EnemyPassiveBits(ushort enemyId, short el, int sub, bool ailment)
    {
        ushort* sk = EnemySkillsPtr(enemyId);
        if (sk == null) return 0;
        uint bits = 0;
        if (ailment)
        {
            int k = el - 8;
            if (k is < 0 or >= 8) return 0;
            for (int i = 0; i < 8; i++)
            {
                int id = sk[i];
                if (id == 0) continue;
                if (id == StatusStrip.AilRes[k]) bits |= 0x10000000u;
                if (id == 0x1FB) bits |= MasakadosBit;
                if (id == StatusStrip.AilNul[k] || (id == 0x1FA && StatusStrip.AilUnshaken[k])) bits |= 0x01000000u;
            }
            return bits;
        }
        if (el is < 0 or > 7) return 0;
        if (sub < 2)
        {
            for (int i = 0; i < 8; i++)
            {
                int id = sk[i];
                if (id == 0) continue;
                if (id == 0x1FB && el != Almighty) bits |= MasakadosBit;
                for (int k = 0; k < 4; k++) if (StatusStrip.PassiveIds[el][k] == id) bits |= StatusStrip.PassiveBit[k];
            }
        }
        int g = sub >= 0 ? sub + 1 : el == 0 ? 0 : el == Almighty ? AlmightyGroup : -1;
        return bits | EnemyOwnBits(enemyId, g);
    }

    // Read made by Rise's weakness reveal: as the sub element of the skill it checks.
    static uint RiseRead(nint stats, short el, Affinity read)
    {
        int prev = _ctx; nint prevActor = _actor;
        _ctx = RiseScan.Sub; _actor = 0; RiseScan.Active = false;
        try { return RiseScan.Note(stats, el, read(stats, el)); }
        finally { _ctx = prev; _actor = prevActor; RiseScan.Active = true; }
    }

    static uint RawAff(nint stats, short el)
    {
        if (RiseScan.Active) return RiseRead(stats, el, RawAff);
        // Analysis ailment view: the column reads the ailment word (element 8..15) instead.
        int ae = AnalysisStrip.AilmentElement();
        if (ae >= 0)
        {
            uint aw = _raw!.OriginalFunction(stats, (short)ae);
            if (Mod.Cfg.PassiveAffinity && stats != 0)
                aw = StatusStrip.ApplyPassive(aw, EnemyPassiveBits(*(ushort*)(stats + 4), (short)ae, -1, true));
            return AnalysisStrip.AilmentWord(aw);
        }
        // Analysis panel: show active passives & Break / Wall like a hit would see it (BreakWallView.cs).
        uint r = RawAffSub(stats, el);
        // Sub columns (Water, Earth) are not covered by Ice / Wind Break or Wall; they show their own
        // Water / Earth Break + Cover (ElementFx), Light / Dark columns theirs.
        if (AnalysisStrip.CurrentColumn() < 0) return r;
        int sub = AnalysisStrip.CurrentSub();
        if (Mod.Cfg.PassiveAffinity && stats != 0)
            r = StatusStrip.ApplyPassive(r, EnemyPassiveBits(*(ushort*)(stats + 4), el, sub, false));
        if (sub >= 0) { int e = ElementFx.OfSub(sub); return e < 0 ? r : ElementFx.Apply(stats, e, r); }
        int le = ElementFx.OfGameElement(el);
        if (le >= 0) return ElementFx.Apply(stats, le, r);
        try { return BreakWallView.Apply(stats, el, r); }
        catch (Exception e) { Mod.Error("break/wall view: " + e.Message); return r; }
    }

    static uint RawAffSub(nint stats, short el)
    {
        int col = _ctx < 0 ? AnalysisStrip.CurrentSub() : -1;
        if (col < 0) return Swap(stats, el, _raw!, true);
        int prev = _ctx; nint prevActor = _actor;
        _ctx = col; _actor = 0;
        try { return Swap(stats, el, _raw!, true); }
        finally { _ctx = prev; _actor = prevActor; }
    }

    static uint Swap(nint stats, short el, IHook<Affinity> hook, bool enemy = false)
    {
        int k = _ctx;
        // Enemy AI scripts: element 16-19 = Slash / Pierce / Water / Earth (AiElementBase). 8-15 are the ailment slots.
        if (el >= AiElementBase && el < AiElementBase + Subs.Length && stats != 0) { k = el - AiElementBase; el = Subs[k].Parent; }
        else if (k < 0 || stats == 0 || stats == _actor || el != Subs[k].Parent) return hook.OriginalFunction(stats, el);
        ushort* slot = null; ushort old = 0;
        try
        {
            slot = Slot(stats, k, out ushort w, enemy);
            if (slot != null) { old = *slot; *slot = w; }
        }
        catch (Exception e) { Mod.Error("sub-affinities: " + e.Message); slot = null; }
        // Ice / Wind Break and Wall do not cover Water / Earth: their counters read as 0 for this call.
        ushort cnt = 0; bool masked = false;
        try { masked = BreakWallView.Mask(stats, el, out cnt); }
        catch (Exception e) { Mod.Error("sub-affinities (break mask): " + e.Message); }
        bool noParent = k >= 2 && _noParent != 0;   // Water / Earth: no Ice / Wind passives
        try
        {
            if (noParent) *(byte*)_noParent = 1;
            uint r = hook.OriginalFunction(stats, el);
            if (noParent) *(byte*)_noParent = 0;
            int e = ElementFx.OfSub(k);   // Water / Earth Break + Cover (ElementFx.cs)
            return e < 0 ? r : ElementFx.Apply(stats, e, r);
        }
        finally
        {
            if (noParent) *(byte*)_noParent = 0;
            if (slot != null) *slot = old;
            if (masked) BreakWallView.Unmask(stats, el, cnt);
        }
    }

    // --- ExtraAffinities.xlsx (plain zip + XML, no Excel library; readable while open in Excel) ---
    static bool Load(string path)
    {
        if (!File.Exists(path)) { Mod.Info($"{path} not found, sub-affinities off."); return false; }
        try
        {
            var skillOwner = new HashSet<ushort>();
            foreach (var (name, rows) in Xlsx.Read(path))
            {
                var kind = name.Trim().ToLowerInvariant();
                if (kind is not ("skills" or "enemies" or "personas" or "basic attack" or "enemy basic attack")) continue;
                if (rows.Count == 0) continue;
                int id = rows[0].FindIndex(h => h.Trim().Equals("ID", StringComparison.OrdinalIgnoreCase));
                if (id < 0) continue;
                var cols = Subs.Select(s => rows[0].FindIndex(h => h.Trim().Equals(s.Name, StringComparison.OrdinalIgnoreCase))).ToArray();
                for (int i = 1; i < rows.Count; i++)
                {
                    string a = Cell(rows[i], id);
                    if (a.Length == 0) continue;
                    for (int k = 0; k < Subs.Length; k++)
                    {
                        string v = cols[k] < 0 ? "" : Cell(rows[i], cols[k]);
                        if (v.Length == 0) continue;
                        try
                        {
                            ushort n = ushort.Parse(a);
                            bool yes = v.Equals("yes", StringComparison.OrdinalIgnoreCase);
                            if (kind == "basic attack") { if (yes && !_basic.ContainsKey(n)) _basic[n] = k; }
                            else if (kind == "enemy basic attack") { if (yes && !_enemyBasic.ContainsKey(n)) _enemyBasic[n] = k; }
                            else if (kind == "skills") { if (yes && skillOwner.Add(n)) _d[k].Skills.Add(n); }
                            else (kind == "enemies" ? _d[k].Enemy : _d[k].Persona)[n] = Word(v);
                        }
                        catch (Exception e) { Mod.Error($"ExtraAffinities {name} row {i + 1} {Subs[k].Name} skipped: {e.Message}"); }
                    }
                }
            }
        }
        catch (Exception e) { Mod.Error($"{path} unreadable ({e.Message}), sub-affinities off."); return false; }
        return true;
    }

    static string Cell(List<string> row, int i) => Xlsx.Cell(row, i);

    // "Weak", "Resist" ... or with an own damage % like the parent columns: "Weak 260%", "Resist 5%".
    static ushort Word(string a)
    {
        string[] p = a.ToLowerInvariant().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        ushort w = p[0] switch
        {
            "-" or "neutral" => 0x0014,   // low byte = %/5: 0x14 = 100%. 0x0000 read as 0% -> every hit did 1 damage
            "wk" or "weak" => 0x0800,
            "str" or "resist" => 0x1000,
            "nul" or "null" => 0x0100,
            "rpl" or "repel" => 0x0200,
            "dr" or "drain" => 0x0400,
            _ => throw new FormatException($"'{a}': use Weak Resist Null Repel Drain or Neutral"),
        };
        return p.Length < 2 ? w : (ushort)(w & 0xFF00 | Math.Clamp(int.Parse(p[1].TrimEnd('%')) / 5, 1, 255));
    }
}
