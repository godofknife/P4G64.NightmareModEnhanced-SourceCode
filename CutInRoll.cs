// Cut-in on every knockdown.
// 0x1400546AE has a 50% roll ("and ecx, 1"), patched to always be 1. The je at 0x140054672 skips physical skills, NOPed.
namespace p4g64.nightmare;

static class CutInRoll
{
    public static void Start()
    {
        if (!Mod.Cfg.CutInEveryKnockdown) return;
        Mod.Scan("66 83 F8 02 0F 85 ?? ?? ?? ?? 33 C9 E8 ?? ?? ?? ?? 8B C8 83 E1 01", "CutInRoll",
            a => Mod.WriteBytes(a + 0x11, new byte[] { 0xB9, 0x01, 0x00, 0x00, 0x00 }));
        Mod.Scan("48 8B 05 ?? ?? ?? ?? 48 8B 4D 38 80 7C 01 05 01 0F 84 ?? ?? ?? ?? 49 8B CF E8", "CutInPhysical",
            a => Mod.WriteBytes(a + 0x10, new byte[] { 0x66, 0x0F, 0x1F, 0x44, 0x00, 0x00 }));
    }
}
