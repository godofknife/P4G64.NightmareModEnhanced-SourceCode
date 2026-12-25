// Boss fights use fixed camera shots made for the boss, which look at nothing when a summoned enemy acts.
// 0x14003FB80(id) picks the boss version of a shot. BossCamera: 0 game default, 1 normal shots for summons, 2 always normal.
// 0x14007ECB0 asks again every frame, so the choice is kept until the next shot.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class BossCamera
{
    [Function(CallingConventions.Microsoft)] public delegate void StartFn(ushort id, nint ctx, int flag);
    [Function(CallingConventions.Microsoft)] public delegate nint BossShotFn(ushort id);
    [Function(CallingConventions.Microsoft)] public delegate int IsBossFn(nint stats);
    [Function(CallingConventions.Microsoft)] public delegate nint ActionPlanFn(nint ctx);
    static IHook<StartFn>? _start;
    static IHook<BossShotFn>? _shot;
    static IHook<ActionPlanFn>? _plan;
    static IsBossFn? _isBoss;
    static nint _effPtr;   // global holding EFFECT.TBL pointer (12 B per active skill, +4 = flags)
    static bool _normal;

    public static void Start()
    {
        // Follow-up / cutscene skills (e.g. 0x104-0x109 Chair Crusher, Dragon Kick) set EFFECT.TBL+4 bit 0x40 to skip
        // the generic action camera (0x19/0x1A). When cast via an item (ctx+0xAC == 3), no follow-up cutscene runs, so
        // the camera stays static. Temporarily clear bit 0x40 for item actions only; real follow-ups stay untouched.
        Mod.Scan("4C 8B DC 55 41 57 49 8D AB B8 FD FF FF 48 81 EC 38 03 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89",
            "ActionPlan (item cam)", a =>
            {
                if (*(byte*)(a + 0x196) == 0x48 && *(byte*)(a + 0x197) == 0x8B && *(byte*)(a + 0x198) == 0x05)
                    _effPtr = a + 0x196 + 7 + *(int*)(a + 0x199);
                _plan = Mod.Hooks.CreateHook<ActionPlanFn>(ItemActionCam, a).Activate();
            });
        if (Mod.Cfg.BossCamera == 0) return;
        Mod.Scan("40 53 48 83 EC 20 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? F6 03 04 74 20 0F B7 43 02 48 6B C8 3C",
            "IsBoss (camera)", a => _isBoss = Mod.Hooks.CreateWrapper<IsBossFn>(a, out _));
        Mod.Scan("40 53 48 83 EC 20 0F B7 D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 15 ?? ?? ?? ?? F6 42 10 10 74 60",
            "BossShot", a => _shot = Mod.Hooks.CreateHook<BossShotFn>(id => _normal ? 0 : _shot!.OriginalFunction(id), a).Activate());
        Mod.Scan("48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 0F B7 D9 41 8B F8 48 8D 0D ?? ?? ?? ?? 48 8B F2 E8 ?? ?? ?? ?? 0F B7 CB E8",
            "CameraStart", a => _start = Mod.Hooks.CreateHook<StartFn>(Shot, a).Activate());
    }

    static nint ItemActionCam(nint ctx)
    {
        uint* fl = null; uint orig = 0;
        if (ctx != 0 && _effPtr != 0 && *(ushort*)(ctx + 0xAC) == 3)
        {
            ushort sk = *(ushort*)(ctx + 0xAE);
            nint eff = *(nint*)_effPtr;
            if (eff != 0 && SkillExpand.IsActive(sk))
            {
                uint* p = (uint*)(eff + sk * 12 + 4);
                if ((*p & 0x40u) != 0)
                {
                    fl = p; orig = *p; *p = orig & ~0x40u;
                    if (Mod.Cfg.Debug) Mod.Debug($"item cam: cleared 0x40 for skill 0x{sk:X} (orig 0x{orig:X})");
                }
            }
        }
        try { return _plan!.OriginalFunction(ctx); }
        finally { if (fl != null) *fl = orig; }
    }

    static void Shot(ushort id, nint ctx, int flag)
    {
        bool normal = false;
        try { normal = Mod.Cfg.BossCamera >= 2 || Summoned(ctx) || id == TargetShot; }
        catch (Exception e) { Mod.Error("boss camera: " + e.Message); }
        _normal = normal;
        if (Mod.Cfg.Debug) Mod.Debug($"camera 0x{id:X} ctx 0x{ctx:X} normal {normal}");
        _start!.OriginalFunction(id, ctx, flag);
    }

    // Target select shot. The normal one follows the highlighted unit; the boss one is fixed on the boss, so with
    // BossCamera >= 1 target select always uses the normal one.
    const ushort TargetShot = 0x22;

    // The acting unit is an enemy, but not a boss the encounter starts with (Boss flag = UNIT bit 2; Prince
    // Charming has it too, so the flag alone is not enough).
    static bool Summoned(nint ctx)
    {
        nint unit = ctx == 0 ? 0 : *(nint*)(ctx + 0x38);
        if (unit == 0 || _isBoss == null || *(byte*)(unit + 0xA2) == 0) return false;
        nint stats = *(nint*)(unit + 0xCF0);
        return stats != 0 && (_isBoss(stats) == 0 || !BossRules.StartsInEncounter(*(ushort*)(stats + 2)));
    }
}
