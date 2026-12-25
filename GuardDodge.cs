// Lets guarding units dodge. The evade roll (0x1400D4650) skips the check for guard at 0x1400D499A.
namespace p4g64.nightmare;

static class GuardDodge
{
    public static void Start()
    {
        if (!Mod.Cfg.GuardDodge) return;
        Mod.Scan("8B 43 0C 0F BA E0 14 0F 82 ?? ?? ?? ?? 0F B7 13 66 85 D7 0F 85 ?? ?? ?? ?? 80 F9 64", "GuardEvade",
            a => Mod.WriteBytes(a + 0x13, new byte[] { 0x66, 0x0F, 0x1F, 0x44, 0x00, 0x00 }));
    }
}
