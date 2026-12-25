// The battle goes on when the MC dies, it's only lost when everyone is down.
// 0x1400AE240 checks for member id 1, that cmove is NOPed. The field would still end the game with a dead MC,
// so he gets 1 HP at the end of a won battle. Pending extra turns of dead units are removed too, they hang the battle.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class McDeath
{
    [Function(CallingConventions.Microsoft)] public delegate nint StateUpdate(nint s);
    static IHook<StateUpdate>? _end, _deadInit;
    static nint* _party;

    public static void Init()
    {
        if (!Mod.Cfg.McDeathNoGameOver) return;
        Mod.Scan("41 38 A8 A2 00 00 00 75 08 66 39 70 02 44 0F 44 CD", "BattleEndCheck MC dead", a =>
            Mod.WriteBytes(a + 13, new byte[] { 0x0F, 0x1F, 0x40, 0x00 }));
        Mod.Scan("4C 8B 0D ?? ?? ?? ?? 44 0F B7 C7 0F 1F 40 00", "PartyTable (mc death)", a => _party = (nint*)Mod.RipTarget(a + 3));
        Mod.Scan("48 83 EC 28 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 83 B8 C0 01 00 00 00 74 07 33 C0 48 83 C4 28 C3 48 8B 88 F8 15 00 00 48 85 C9 74 17 E8",
            "BattleEndUpdate (mc death)", a => _end = Mod.Hooks.CreateHook<StateUpdate>(End, a).Activate());
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 30 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 7B 38 48 8B CB E8 ?? ?? ?? ?? 0F B6 97 A2 00 00 00",
            "ActorDeadInit (mc death)", a => _deadInit = Mod.Hooks.CreateHook<StateUpdate>(DeadInit, a).Activate());
    }

    static long _lastLog;
    public static void FrameTick()
    {
        if (_deadInit == null) return;
        try
        {
            nint g = BossRules.CurrentG();
            if (g == 0) return;
            nint* x = (nint*)(g + 0x3F8);
            if (x[0] == 0) return;
            // Crash cause (stack McDeath.DeadParty <- FrameTick <- BattleSpeed.Frame): at battle end the
            // units are freed but the list keeps their ctx pointers; reading them faulted (fatal in managed code). Only
            // entries that are live units (in the unit chain G+0x1C0) are looked at; anything else is left untouched.
            int n = 0;
            for (int i = 0; i < 12; i++)
            {
                nint c = x[i];
                if (c != 0 && IsLiveCtx(g, c) && DeadParty(c))
                {
                    nint u = *(nint*)(c + 0x38);
                    if (Environment.TickCount64 - _lastLog > 2000) { _lastLog = Environment.TickCount64; Mod.Info($"dead unit {*(ushort*)(u + 0xA4)} removed from the extra-turn list (softlock fix, frame check)"); }
                    continue;
                }
                x[n++] = c;
            }
            for (int i = n; i < 12; i++) x[i] = 0;
        }
        catch (Exception e) { Mod.Error("mc death (frame): " + e.Message); }
    }

    static bool IsLiveCtx(nint g, nint ctx)
    {
        int n = 0;
        for (nint c = *(nint*)(g + 0x1C0); c != 0 && n < 32; c = *(nint*)(c + 0x520), n++)
            if (c == ctx) return true;
        return false;
    }

    static bool DeadParty(nint ctx)
    {
        nint u = *(nint*)(ctx + 0x38);
        if (u == 0 || *(byte*)(u + 0xA2) != 0) return false;
        nint s = *(nint*)(u + 0xCF0);
        return s != 0 && ((*(uint*)(s + 0xC) & 0x80000) != 0 || *(ushort*)(s + 8) == 0);
    }

    static nint DeadInit(nint ctx)
    {
        nint r = _deadInit!.OriginalFunction(ctx);
        try
        {
            nint g = BossRules.CurrentG();
            if (g == 0) return r;
            nint* x = (nint*)(g + 0x3F8);
            int n = 0;
            for (int i = 0; i < 12; i++) if (x[i] != ctx) x[n++] = x[i];
            if (n < 12)
            {
                for (int i = n; i < 12; i++) x[i] = 0;
                nint u = *(nint*)(ctx + 0x38);
                Mod.Info($"dead unit {(u != 0 ? *(ushort*)(u + 0xA4) : 0)} removed from the extra-turn list (softlock fix)");
            }
        }
        catch (Exception e) { Mod.Error("mc death (dead init): " + e.Message); }
        return r;
    }

    static nint End(nint s)
    {
        try
        {
            nint g = BossRules.CurrentG();
            if (g != 0 && _party != null && *_party != 0 && *(ushort*)(g + 0x20) != 2)
            {
                nint mc = *_party;   // member 1
                if ((*(uint*)(mc + 0xC) & 0x80000) != 0 || *(ushort*)(mc + 8) == 0)
                {
                    *(uint*)(mc + 0xC) &= ~0x80000u;
                    if (*(ushort*)(mc + 8) == 0) *(ushort*)(mc + 8) = 1;
                    Mod.Info($"MC was down at the end of a won battle (result {*(ushort*)(g + 0x20)}): revived with 1 HP");
                }
            }
        }
        catch (Exception e) { Mod.Error("mc death: " + e.Message); }
        return _end!.OriginalFunction(s);
    }
}
