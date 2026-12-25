// One log line per lost battle: encounter, turn, last hit on the MC, enemy HP left.
namespace p4g64.nightmare;

static unsafe class GameOverLog
{
    static string _hit = "";
    static int _actUnit, _actSkill;
    static bool _logged;

    public static void Reset() { _hit = ""; _actUnit = _actSkill = 0; _logged = false; }

    // Damage calc result (negative = damage).
    public static void Hit(int skill, nint atk, nint tgt, int r)
    {
        if (r >= 0 || atk == 0 || tgt == 0 || (*(ushort*)tgt & 4) != 0 || *(ushort*)(tgt + 2) != 1) return;
        _hit = $"unit {*(ushort*)(atk + 2)}{((*(ushort*)atk & 4) != 0 ? "" : " (party)")} with skill {skill} for {-r} (HP {*(ushort*)(tgt + 8)})";
    }

    public static void Action(nint stats, int skill)
    {
        if (stats == 0) return;
        _actUnit = *(ushort*)(stats + 2); _actSkill = skill;
    }

    public static void Lost(nint g)
    {
        if (_logged) return;
        _logged = true;
        var foes = new System.Text.StringBuilder();
        nint* q = (nint*)(g + 0x398);                       // turn queue, 12 slots; a unit can be queued twice
        var seen = new HashSet<nint>();
        for (int k = 0; k < 12 && q[k] != 0; k++)
        {
            nint u = *(nint*)(q[k] + 0x38);
            nint s = u == 0 ? 0 : *(nint*)(u + 0xCF0);
            if (s == 0 || *(byte*)(u + 0xA2) != 1 || !seen.Add(s)) continue;
            foes.Append($" {*(ushort*)(s + 2)}: {*(ushort*)(s + 8)}/{Endure.MaxHp(s)}");
        }
        Mod.Info($"GAME OVER: encounter {BossRules.EncounterId()}, turn {*(int*)(g + 0x38C)}, protagonist hit by {(_hit == "" ? "nothing" : _hit)}, " +
                 $"last action unit {_actUnit} skill {_actSkill} | enemies{foes}");
    }
}
