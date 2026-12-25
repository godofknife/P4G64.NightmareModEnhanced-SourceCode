// Skips the telemetry requests at startup and shutdown. The game can hang on them for minutes if the server doesn't answer.
namespace p4g64.nightmare;

static unsafe class Telemetry
{
    const string Head = "BA 27 27 00 00 48 8B CB E8 ?? ?? ?? ?? 48 8B CB E8 ?? ?? ?? ?? 48 8B CB E8 ?? ?? ?? ?? ";
    static nint _perform;

    public static void Init()
    {
        if (!Mod.Cfg.SkipTelemetry) return;
        Mod.Scan(Head + "90 48 8D", "Telemetry open", a => Skip(a, "session open"));
        Mod.Scan(Head + "E8", "Telemetry close", a => Skip(a, "session close"));
    }

    static void Skip(nint a, string what)
    {
        nint call = a + 0x10, target = Mod.RipTarget(call + 1);
        if (*(byte*)call != 0xE8 || (_perform != 0 && target != _perform)) { Mod.Error($"telemetry ({what}): call site differs, left alone"); return; }
        _perform = target;
        Mod.WriteBytes(call, new byte[] { 0x31, 0xC0, 0x0F, 0x1F, 0x00 });
        Mod.Info($"telemetry {what} request skipped (no wait on codefusion.technology)");
    }
}
