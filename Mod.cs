// P4G Nightmare Mod - entry point, starts all the modules.
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using Reloaded.Hooks.ReloadedII.Interfaces;
using Reloaded.Memory.SigScan.ReloadedII.Interfaces;
using Reloaded.Mod.Interfaces;
using Reloaded.Mod.Interfaces.Internal;

namespace p4g64.nightmare;

public class Mod : IMod
{
    internal static ILogger Log = null!;
    internal static IReloadedHooks Hooks = null!;
    internal static Settings Cfg = new();
    internal static nint Base;
    internal static string ModDir = "";
    static IStartupScanner _scanner = null!;

    public void StartEx(IModLoaderV1 loaderApi, IModConfigV1 modConfig)
    {
        var loader = (IModLoader)loaderApi;
        Log = (ILogger)loader.GetLogger();
        ModDir = loader.GetDirectoryForModId(modConfig.ModId);
        try
        {
            using (var p = Process.GetCurrentProcess()) Base = p.MainModule!.BaseAddress;
            loader.GetController<IReloadedHooks>().TryGetTarget(out var hooks);
            loader.GetController<IStartupScanner>().TryGetTarget(out var scanner);
            if (hooks == null || scanner == null) { Error("reloaded.sharedlib.hooks or Reloaded.Memory.SigScan missing, nothing patched."); return; }
            Hooks = new SafeHooks(hooks); _scanner = scanner;
            Cfg = Settings.Load(Path.Combine(ModDir, "NightmareSettings.json"));

            var active = loader.GetActiveMods().Select(m => m.Generic.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var old in new[] { "p4g64.patch.levelcap", "p4g64.patch.jyokyohelp", "p4g64.patch.CustomMaxHPSP" })
                if (active.Contains(old)) Warn($"{old} is enabled. Nightmare now does this itself; disable {old}.");
            bool otherShare = active.Contains("p4g64.expShare");
            if (Cfg.Sprint && active.Contains("p4g64.sprint")) Warn("p4g64.sprint is enabled: Nightmare has its own sprint now (hold Circle / C). Disable p4g64.sprint (or set Sprint false).");
            if (active.Contains("p4g64.customSubMenu")) Warn("p4g64.customSubMenu is enabled: it also replaces the dungeon menu (F), so Nightmare's \"Change party\" entry may not show. Disable it to use Nightmare's.");
            if (otherShare) Warn("p4g64.expShare is enabled: Nightmare EXP share is off so EXP is not given twice. Disable p4g64.expShare to use the Nightmare one.");

            Run("crashlog", CrashLog.Start);
            Run("pad", Pad.Start);
            Run("jyokyohelp", () => JyokyoHelp.Start(loader));
            Run("maxhpsp", MaxHpSp.Start);
            Run("levelexp", () => LevelExp.Start(!otherShare));
            Run("endure", Endure.Start);
            Run("almighty", AlmightyIcon.Start);
            Run("statusstrip", StatusStrip.Start);
            Run("analysisstrip", AnalysisStrip.Start);
            Run("battleretry", BattleRetry.Init);
            Run("mcdeath", McDeath.Init);
            Run("revfusion", ReverseFusion.Init);
            Run("skillcards", SkillCards.Start);
            Run("itemsort", ItemSort.Start);
            Run("telemetry", Telemetry.Init);
            Run("resisticons", ResistIcons.Start);
            Run("magiccrit", MagicCrit.Start);
            Run("equipfix", EquipFix.Start);
            Run("fusiondiscard", FusionDiscard.Start);
            Run("costumetown", () => CostumeLive.Start(loader));
            Run("enemyvoice", EnemyVoice.Start);
            Run("bgmfix", BgmFix.Start);
            Run("helpfont", HelpFont.Start);
            Run("guarddodge", GuardDodge.Start);
            Run("guardregen", GuardRegen.Start);
            Run("autopassives", AutoPassives.Start);
            Run("gameoverskip", GameOverSkip.Start);
            Run("cutinroll", CutInRoll.Start);
            Run("risescan", RiseScan.Start);
            Run("hollowforest", HollowForest.Start);
            Run("moneybox", MoneyBox.Start);
            Run("arcanabonus", ArcanaBonus.Start);
            Run("bossrules", BossRules.Start);
            Run("hpbar", HpBar.Start);
            Run("bosscamera", BossCamera.Start);
            Run("multihit", MultiHit.Start);
            Run("enemymultihit", EnemyMultiHit.Start);
            Run("summoncap", SummonCap.Start);
            Run("enemymindamage", EnemyMinDamage.Start);
            Run("margaretfight", MargaretFight.Start);
            Run("skillrules", SkillRules.Start);
            Run("battlespeed", BattleSpeed.Start);
            Run("saveanywhere", SaveAnywhere.Start);
            Run("batonpass", BatonPass.Start);
            Run("battleswap", BattleSwap.Start);
            Run("subaffinity", SubAffinity.Start);
            Run("breakwall self-test", BreakWallView.SelfTest);
            Run("element fx self-test", ElementFx.SelfTest);
            Run("subknowledge", SubKnowledge.Start);
            Run("subevade", SubEvade.Start);      // after subaffinity: reads its Earth / Water skill lists
            Run("boostpassives", BoostPassives.Start);   // after subaffinity: reads its skill lists
            Run("posehold", PoseHold.Start);
            Run("skillicons", SkillIcons.Start);   // after subaffinity: its colour table reads the sub-element skill lists
            Run("skillexpand", SkillExpand.Start);
            Run("escapeexp", EscapeExp.Start);
            Run("weaktags", WeakTags.Start);
            Run("buffturns", BuffTurns.Start);
            // PartySwap.cs (RM_PARTY reload signal) is not started: the native model reload crashes in normal field mode.
            Run("sprint", Sprint.Start);
            Run("damagelog", DamageLog.Start);
            Run("tutorialoverlay", TutorialOverlay.Start);
            Run("socialpoints", SocialPoints.Start);
            Run("autodialogue", AutoDialogue.Start);
        }
        catch (Exception e) { Error("start failed: " + e); }
    }

    static void Run(string name, Action a)
    {
        try { a(); } catch (Exception e) { Error($"{name} failed: {e}"); }
    }

    // Counts the scans so a missing signature shows up at launch.
    // A scan added from inside another scan's callback never runs.
    static int _registered, _expected = -1, _done, _missingCount;
    [ThreadStatic] static bool _inCallback;
    static readonly List<string> _problems = new();

    internal static void Scan(string pattern, string name, Action<nint> found, Action? missing = null)
    {
        if (_inCallback || _expected >= 0)
            Error($"STARTUP CHECK: Mod.Scan \"{name}\" registered after the startup scan started (inside a scan callback?) - it will never run. Move it to the module's Start().");
        Interlocked.Increment(ref _registered);
        _scanner.AddMainModuleScan(pattern, r =>
        {
            if (_expected < 0) _expected = _registered;     // first callback: the scanner has every top-level scan
            _inCallback = true;
            try
            {
                if (!r.Found) { Error($"signature not found: {name}"); lock (_problems) { _problems.Add("missing " + name); _missingCount++; } missing?.Invoke(); return; }
                try { found(Base + r.Offset); }
                catch (Exception e) { Error($"{name}: {e}"); lock (_problems) _problems.Add("failed " + name); missing?.Invoke(); }
            }
            finally
            {
                _inCallback = false;
                if (Interlocked.Increment(ref _done) == _expected) Summary();
            }
        });
    }

    static void Summary()
    {
        lock (_problems)
        {
            if (_problems.Count == 0) Info($"STARTUP CHECK OK: all {_expected} signatures found and applied.");
            else Error($"STARTUP CHECK: {_expected - _problems.Count}/{_expected} OK, {_missingCount} missing, {_problems.Count - _missingCount} failed: {string.Join("; ", _problems)}");
        }
    }

    // Address of a rip-relative global, given the address of its 4-byte displacement.
    internal static unsafe nint RipTarget(nint dispAddr) => dispAddr + 4 + *(int*)dispAddr;

    [DllImport("kernel32.dll")] static extern bool VirtualProtect(nint addr, nuint size, uint prot, out uint old);

    internal static unsafe void WriteBytes(nint addr, ReadOnlySpan<byte> bytes)
    {
        VirtualProtect(addr, (nuint)bytes.Length, 0x40, out var old);
        bytes.CopyTo(new Span<byte>((void*)addr, bytes.Length));
        VirtualProtect(addr, (nuint)bytes.Length, old, out _);
    }

    internal static void Info(string s) => Log.WriteLineAsync("[Nightmare] " + s);
    internal static void Debug(string s) { if (Cfg.Debug) Log.WriteLineAsync("[Nightmare] " + s); }
    // Written at once (not queued), so the last line before a crash is in the log.
    // Also written straight to its own file: the game's crash handler ends the process silently and the Reloaded log
    // loses its last lines.
    internal static void Trace(string s)
    {
        Log.WriteLine("[Nightmare] " + s);
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Reloaded-Mod-Loader-II", "Logs");
            File.AppendAllText(Path.Combine(dir, "Nightmare-trace.txt"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {s}{Environment.NewLine}");
        }
        catch { }
    }
    internal static void Warn(string s) => Log.WriteLineAsync("[Nightmare] " + s, Color.Yellow);
    internal static void Error(string s) => Log.WriteLineAsync("[Nightmare] " + s, Color.Red);

    public void Suspend() { }
    public void Resume() { }
    public void Unload() { }
    public bool CanUnload() => false;
    public bool CanSuspend() => false;
    public Action Disposing { get; } = () => { };
}
