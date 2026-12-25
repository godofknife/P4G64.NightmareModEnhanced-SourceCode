# P4G Nightmare Mod - source

Code for `p4g64.NightmareMod.dll` (Persona 4 Golden, Steam 64 bit, Reloaded-II).

## Building

You need the .NET 8 SDK or newer and Reloaded-II with these mods installed: reloaded.sharedlib.hooks, p4gpc.inaba, crifs.v2.hook, reloaded.universal.fileemulationframework.

    dotnet build p4g64.nightmare.csproj -c Release

If a reference is missing, check the paths at the top of the csproj. Copy these from `bin` to `Mods\p4g64.NightmareMod` while the game is closed:

- `p4g64.NightmareMod.dll`, `.deps.json`, `.runtimeconfig.json`
- `CriFs.V2.Hook.Interfaces.dll`, `CriFsV2Lib.Definitions.dll`, `FileEmulationFramework.Interfaces.dll`

`data\MaxHpSp.json` goes in the mod folder, the two costume lists go in its `data` folder.

This is only the DLL. Enemy AI, events and tables are in the mod itself (`FEmulator`, `P5REssentials`, the xlsx files).

## Files

| Area | Files |
|---|---|
| Startup, settings, input | Mod, Settings, Configurator, Pad, Xlsx |
| Turns | BatonPass, BattleSwap, SwapFollowers, BuffTurns, BattleSpeed |
| Losing and retry | BattleRetry, McDeath, GameOverSkip, GameOverLog |
| Bosses | BossRules, BossCamera, MargaretFight, PoseHold, SummonCap, HpBar |
| Damage and hits | MagicCrit, MultiHit, EnemyMultiHit, EnemyMinDamage, GuardDodge, GuardRegen, Endure, EquipFix, DamageLog |
| Slash / Pierce / Water / Earth | SubAffinity, SubKnowledge, SubEvade, ElementFx, BreakWallView |
| Skills | SkillExpand, SkillRules, SkillCards, AutoPassives, BoostPassives |
| Battle and status UI | AnalysisStrip, StatusStrip, AlmightyIcon, ResistIcons, SkillIcons, WeakTags, JyokyoHelp, HelpFont, CutInRoll, RiseScan |
| Level and EXP | LevelExp, EscapeExp, MaxHpSp |
| Velvet Room, social | ReverseFusion, FusionDiscard, ArcanaBonus, SocialPoints |
| Field and menus | Sprint, SaveAnywhere, ItemSort, HollowForest, MoneyBox, AutoDialogue, TutorialOverlay, AilmentIconArt |
| Costumes outside battle | CostumeLive, CostumeBuild |
| Sound | BgmFix, EnemyVoice |
| Misc | CrashLog, Telemetry, PartySwap (not used) |

Addresses in the comments are for the current Steam exe. Most hooks use signatures, a missing one is printed in red in the Reloaded console.

## Uses

Reloaded-II, Reloaded.Hooks and Reloaded.Memory.SigScan (Reloaded Project), CriFs.V2.Hook and FileEmulationFramework (Sewer56 and contributors).
