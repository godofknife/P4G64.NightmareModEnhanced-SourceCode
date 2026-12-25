using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Reloaded.Mod.Interfaces;
using System.Text.Json.Serialization;

namespace p4g64.nightmare;

// NightmareSettings.json in the mod folder. Written with defaults when missing.
public class Settings : IUpdatableConfigurable
{
    // Reloaded "Configure Mod" page (Configurator.cs). Changes apply at the next game start.
    [JsonIgnore, Browsable(false)] public string ConfigName { get; set; } = "Nightmare Settings (restart the game to apply)";
    [JsonIgnore, Browsable(false)] public Action Save { get; set; } = () => { };
#pragma warning disable CS0067
    [Browsable(false)] public event Action<IUpdatableConfigurable>? ConfigurationUpdated;
#pragma warning restore CS0067

    [DisplayName("Level Cap Mode"), Category("2. Difficulty and EXP"), Display(Order = 201), Description("Off, Vanilla, Nightmare or Custom.")]
    public string LevelCapMode { get; set; } = "Nightmare";
    // Custom caps per deadline: Yukiko's Castle, Bathhouse, Marukyu, Void Quest, Secret Lab, Heaven, Magatsu Inaba, Hollow Forest, after.
    [Browsable(false)]
    public int[] CustomLevelCaps { get; set; } = { 17, 27, 37, 47, 57, 67, 77, 87, 99 };
    [DisplayName("Party EXP Share"), Category("2. Difficulty and EXP"), Display(Order = 202), Description("EXP for party members not in the battle, as a share of what they would get in it. 0 = off.")]
    public double PartyExpShare { get; set; } = 1.0;
    [DisplayName("Persona EXP Share"), Category("2. Difficulty and EXP"), Display(Order = 203), Description("EXP for the protagonist's other Personas. 0 = off. Growth skills give the higher of the two.")]
    public double PersonaExpShare { get; set; } = 0.5;
    [DisplayName("Downed Members Get EXP"), Category("2. Difficulty and EXP"), Display(Order = 204), Description("Party members knocked out at the end of battle also get the share.")]
    public bool DownedMembersGetExp { get; set; } = false;
    [DisplayName("Endure HP"), Category("2. Difficulty and EXP"), Display(Order = 205), Description("HP after Endure / Survive skills (vanilla 1). Never above max HP.")]
    public int EndureHp { get; set; } = 250;
    // Enemy unit IDs that keep the vanilla 1 HP Endure (scripted boss phases).
    [Browsable(false)]
    public int[] EndureVanillaUnits { get; set; } = { 262, 271 };
    [DisplayName("Battle Retry"), Category("1. Game over and retry"), Display(Order = 101), Description("After a party wipe, offer to restart the battle from turn 1 with the HP / SP / items it started with.")]
    public bool BattleRetry { get; set; } = true;
    [DisplayName("MC Death No Game Over"), Category("1. Game over and retry"), Display(Order = 102), Description("The protagonist dying does not end the battle: game over only when every party member is down. A down MC gets 1 HP after a won battle.")]
    public bool McDeathNoGameOver { get; set; } = true;
    [DisplayName("Game Over Skip Velvet Room"), Category("1. Game over and retry"), Display(Order = 103), Description("Game over skips the Velvet Room scene and goes straight to the title screen.")]
    public bool GameOverSkipVelvetRoom { get; set; } = true;
    [DisplayName("Reverse Compendium"), Category("6. Field and menus"), Display(Order = 601), Description("Reverse compendium fusion: the Velvet Room fusion Search also lists recipes whose ingredients all come from the compendium (registered Personas), each summoned for its compendium fee when you fuse. Off = vanilla Search.")]
    public bool ReverseCompendium { get; set; } = true;
    [DisplayName("Fusion Search Cache"), Category("6. Field and menus"), Display(Order = 602), Description("Re-opening the fusion Search with an unchanged stock / compendium shows the last results at once.")]
    public bool FusionSearchCache { get; set; } = true;
    [DisplayName("Hollow Forest Guard"), Category("7. Fixes and technical"), Display(Order = 701), Description("Hollow Forest: never swap the inventory in twice or out twice (fixes lost or swapped items).")]
    public bool HollowForestGuard { get; set; } = true;
    [DisplayName("Money Box Yen Shift"), Category("7. Fixes and technical"), Display(Order = 702), Description("Shop money box: move the yen sign left when the money has 8 digits (it overlapped the first digit).")]
    public bool MoneyBoxYenShift { get; set; } = true;
    [DisplayName("Crash Log"), Category("7. Fixes and technical"), Display(Order = 703), Description("Write crash addresses to Nightmare-trace.txt (the game itself closes silently on a crash).")]
    public bool CrashLog { get; set; } = true;
    [DisplayName("Skill Cards"), Category("6. Field and menus"), Display(Order = 603), Description("Skill cards outside item ids 0x600-0x6FF (custom + new-skill cards): sold by Marie, listed in the inventory card tab.")]
    public bool SkillCards { get; set; } = true;
    [DisplayName("Skip Telemetry"), Category("7. Fixes and technical"), Display(Order = 704), Description("Skip the port's start-up telemetry request (a dead telemetry server makes the game hang ~2 min at boot, then quit).")]
    public bool SkipTelemetry { get; set; } = true;
    [DisplayName("Equip Fix"), Category("7. Fixes and technical"), Display(Order = 705), Description("Equipment bonuses the game ignores work: weapon / armor STR..LUK, accessory effects, Vow / Pin % on any slot.")]
    public bool EquipFix { get; set; } = true;

    [DisplayName("Own Skill Effects"), Category("7. Fixes and technical"), Display(Order = 706), Description("New skills play their own effect file skill/<own id>.pac (Anim column = own id). Off = the Like skill's effect.")]
    public bool OwnSkillEffects { get; set; } = true;
    [DisplayName("Skill Element Icons"), Category("5. Battle display"), Display(Order = 501), Description("Element icon in front of each skill in the Persona status skill list.")]
    public bool SkillElementIcons { get; set; } = true;
    [DisplayName("Resist Icons"), Category("5. Battle display"), Display(Order = 502), Description("Draw the resist icon badges (Dr / Wk / Str / Nul / Rpl) in their own colours instead of the page tint.")]
    public bool ResistIcons { get; set; } = true;
    // Almighty (and Slash / Pierce / Water / Earth) columns on the Persona status strip and the Analysis panel.
    [DisplayName("Almighty Icon"), Category("5. Battle display"), Display(Order = 503), Description("Almighty (and Slash / Pierce / Water / Earth) columns on the Persona status strip and the Analysis panel.")]
    public bool AlmightyIcon { get; set; } = true;
    // Size of the 12-column Persona status strip (1.0 = vanilla size; 0.72 keeps it clear of the Persona art).
    [DisplayName("Status Strip Scale"), Category("5. Battle display"), Display(Order = 504), Description("Size of the 12-column Persona status strip (1.0 = vanilla size; 0.72 keeps it clear of the Persona art).")]
    public double StatusStripScale { get; set; } = 0.72;
    [DisplayName("Magic Crit"), Category("3. Battle rules"), Display(Order = 301), Description("Fire / Ice / Elec / Wind / Almighty magic skills can land critical hits (vanilla: physical only).")]
    public bool MagicCrit { get; set; } = true;
    [DisplayName("Rise No Almighty Reveal"), Category("3. Battle rules"), Display(Order = 302), Description("Rise does not try to reveal an Almighty weakness (vanilla softlocks there: the reveal panel has no Almighty slot).")]
    public bool RiseNoAlmightyReveal { get; set; } = true;
    [DisplayName("Enemy Voice Channels"), Category("7. Fixes and technical"), Display(Order = 707), Description("Battles with 4-6 different enemy models: each keeps its own voice (vanilla has 3 enemy voice channels; the 4th model spoke with another one's voice).")]
    public bool EnemyVoiceChannels { get; set; } = true;
    [DisplayName("BGME Stutter Fix"), Category("7. Fixes and technical"), Display(Order = 708), Description("Play BGME/Ryo custom .hca tracks from RAM at max voice priority so skill SFX bursts do not steal or stutter BGM.")]
    public bool BgmStutterFix { get; set; } = true;
    [DisplayName("Help Small Font"), Category("5. Battle display"), Display(Order = 505), Description("Skill help texts drawn in a smaller font (20 instead of 27; 18 / 15 for the longest texts) so they fit the help box.")]
    public bool HelpSmallFont { get; set; } = true;
    [DisplayName("Guard Regen Percent"), Category("3. Battle rules"), Display(Order = 303), Description("A party member who starts guarding gets this % of max HP and max SP back (0 = off).")]
    public int GuardRegenPercent { get; set; } = 10;
    [DisplayName("Guard Regen Popup"), Category("3. Battle rules"), Display(Order = 304), Description("Guard regen shows the healed HP / SP number (the game's own heal popup, like Invigorate).")]
    public bool GuardRegenPopup { get; set; } = true;
    [DisplayName("Auto Debuff and Repair Passives"), Category("3. Battle rules"), Display(Order = 314), Description("Own passive skills: Auto-Sukunda / Rakunda / Tarunda (one random foe), Auto-Masukunda / Marakunda / Matarunda (all foes), Auto-Debilitate / Madebilitate (all three down) at battle start; Repair 1 / 2 / 3 heal 15 / 30 / 45 HP at the start of the owner's turn. Off = these skills do nothing.")]
    public bool AutoPassives { get; set; } = true;
    [DisplayName("Boost Percent"), Category("3. Battle rules"), Display(Order = 315), Description("Damage bonus in % of every Boost passive (Fire, Ice, Elec, Wind, Water, Earth, Slash, Strike, Pierce, Physical, Light, Dark).")]
    public int BoostPercent { get; set; } = 15;
    [DisplayName("Amp Percent"), Category("3. Battle rules"), Display(Order = 316), Description("Damage bonus in % of every Amp passive. One Boost and one Amp multiply; two of the same tier count once.")]
    public int AmpPercent { get; set; } = 30;
    [DisplayName("Cut-In Every Knockdown"), Category("3. Battle rules"), Display(Order = 305), Description("The character cut-in plays on every knockdown (vanilla rolls 50 % even with Always Cut-in).")]
    public bool CutInEveryKnockdown { get; set; } = true;
    [DisplayName("Strict Element Evade"), Category("3. Battle rules"), Display(Order = 306), Description("Evade / Dodge Wind and Ice passives work only vs real Wind / Ice, not vs Earth / Water skills (which run as Wind / Ice inside the engine).")]
    public bool StrictElementEvade { get; set; } = true;
    [DisplayName("Skill List Icon Colors"), Category("5. Battle display"), Display(Order = 506), Description("Element icons in the battle skill list and the camp Skill menu drawn in element colours (else white tiles).")]
    public bool SkillListIconColours { get; set; } = true;
    [DisplayName("Affinity Label Colors"), Category("5. Battle display"), Display(Order = 507), Description("Affinity labels on the Persona status page drawn in element colours (else white tiles). Analysis strip unchanged.")]
    public bool AffinityLabelColours { get; set; } = true;
    [DisplayName("Item Sort By Name"), Category("6. Field and menus"), Display(Order = 604), Description("Item lists (field Item menu, shops, Marie's cards, battle Item list) sorted by item kind, then element (Healing first), then name (else the game's id order).")]
    public bool ItemSortByName { get; set; } = true;
    [DisplayName("Guard Dodge"), Category("3. Battle rules"), Display(Order = 307), Description("Guarding units can still dodge (vanilla: guard = never dodge).")]
    public bool GuardDodge { get; set; } = true;
    [DisplayName("No Instakill On Bosses"), Category("3. Battle rules"), Display(Order = 308), Description("Instant kill (Hama / Mudo or an instant-kill rider on any skill) never kills enemies in boss battles.")]
    public bool NoInstakillOnBosses { get; set; } = true;
    [DisplayName("No All-Out In Boss Battles"), Category("3. Battle rules"), Display(Order = 309), Description("No All-Out Attack in boss battles, even with every enemy down.")]
    public bool NoAllOutInBossBattles { get; set; } = true;
    [DisplayName("No All-Out Encounters"), Category("3. Battle rules"), Display(Order = 310), Description("Extra encounter ids (hex) with no All-Out Attack: mini-bosses and bosses (battle\\boss\\eXXX.bin files).")]
    public string NoAllOutEncounters { get; set; } =
        "200 201 202 203 204 205 206 207 208 209 20A 20B 20C 20D 20E 20F 210 211 212 213 214 216 217 " +
        "32B 32C 32D 32E 32F 330 331 332 333 334 3A9 3AA 3AB 3AE 3AF";
    [DisplayName("Multi-Hit Per Hit"), Category("3. Battle rules"), Display(Order = 311), Description("Multi-hit skills roll hit or miss for every hit (vanilla: all or nothing).")]
    public bool MultiHitPerHit { get; set; } = true;
    [DisplayName("Enemy Multi-Hit Damage"), Category("3. Battle rules"), Display(Order = 311), Description("Enemy multi-hit skills keep at least a third of their damage on every hit (vanilla: a flat 30 is taken off every hit, so weak hits do 1 damage).")]
    public bool EnemyMultiHitFloor { get; set; } = true;
    [DisplayName("Enemy Minimum Damage"), Category("3. Battle rules"), Display(Order = 311), Description("Every enemy attack or skill that hits a party member does at least this much damage, whatever the levels are. Every hit of a multi-hit skill does it. Not in the tutorial fight, Shadow Yosuke, Shadow Chie and Yukiko's Castle (its mini-boss and Shadow Yukiko still do). 0 = off.")]
    public int EnemyMinDamage { get; set; } = 50;
    [DisplayName("Most Enemies In Battle"), Category("3. Battle rules"), Display(Order = 311), Description("Enemies cannot summon more than this many living enemies. With no free place they attack instead. 0 = off.")]
    public int MaxEnemies { get; set; } = 5;
    [DisplayName("Margaret Fight In First Playthrough"), Category("3. Battle rules"), Display(Order = 311), Description("Margaret's challenge on 3/20 also comes without New Game+. All optional dungeon bosses must be beaten and her Social Link must be at rank 10. Off = New Game+ needed, like vanilla.")]
    public bool MargaretFirstPlaythrough { get; set; } = true;
    // Skill ids whose hits ignore Null / Repel / Drain / Resist (Weak stays).
    [Browsable(false)]
    public int[] PierceSkills { get; set; } = Array.Empty<int>();
    // Passive skill ids: a unit that has one pierces affinities with every attack.
    [Browsable(false)]
    public int[] PiercePassives { get; set; } = Array.Empty<int>();
    // Skill ids that break the targets' Light resistances (like Fire Break) for BreakTurns of their actions.
    [Browsable(false)]
    public int[] LightBreakSkills { get; set; } = Array.Empty<int>();
    // Skill ids that break the targets' Dark resistances.
    [Browsable(false)]
    public int[] DarkBreakSkills { get; set; } = Array.Empty<int>();
    [DisplayName("Break Turns"), Category("3. Battle rules"), Display(Order = 312), Description("")]
    public int BreakTurns { get; set; } = 3;
    // Ailment skill ids that inflict Zombie instead of their own ailment: healing damages a zombie.
    [Browsable(false)]
    public int[] ZombieSkills { get; set; } = Array.Empty<int>();
    [DisplayName("Zombie Turns"), Category("3. Battle rules"), Display(Order = 313), Description("")]
    public int ZombieTurns { get; set; } = 3;
    [DisplayName("Battle Speed"), Category("4. Battle controls"), Display(Order = 401), Description("Highest battle speed; R3 / SpeedKey cycles 1x .. this (1 = feature off).")]
    public int BattleSpeed { get; set; } = 3;
    [DisplayName("Speed Key"), Category("4. Battle controls"), Display(Order = 402), Description("Keyboard key (Windows virtual-key code) that also cycles battle speed. 0x72 = F3.")]
    public int SpeedKey { get; set; } = 0x72;
    [DisplayName("Speed Stays On"), Category("4. Battle controls"), Display(Order = 403), Description("Keep the speed-up on from one battle to the next.")]
    public bool SpeedStaysOn { get; set; } = true;
    [DisplayName("Velvet Room Speed"), Category("4. Battle controls"), Display(Order = 404), Description("Allow R3 / SpeedKey speed-up (up to BattleSpeed) inside Velvet Room fusion, level-up, and Compendium screens.")]
    public bool VelvetSpeed { get; set; } = true;
    [DisplayName("Save Anywhere"), Category("6. Field and menus"), Display(Order = 605), Description("R2 (or SaveKey, default F5) in the field opens the save menu anywhere.")]
    public bool SaveAnywhere { get; set; } = true;
    [DisplayName("Save Key"), Category("6. Field and menus"), Display(Order = 606), Description("Keyboard key (Windows virtual-key code) that also opens the save menu in the field. 0x74 = F5.")]
    public int SaveKey { get; set; } = 0x74;
    [DisplayName("Baton Pass"), Category("4. Battle controls"), Display(Order = 404), Description("Baton pass during a One More (BatonPassButton on the pad, PS layout bits; BatonPassKey on the keyboard).")]
    public bool BatonPass { get; set; } = true;
    [DisplayName("Baton Pass Button"), Category("4. Battle controls"), Display(Order = 405), Description("0x0002 = L3, 0x0001 = Select, 0x0100 = L2, 0x0200 = R2.")]
    public int BatonPassButton { get; set; } = 0x0002;
    [DisplayName("Baton Pass Key"), Category("4. Battle controls"), Display(Order = 406), Description("Windows virtual-key code, 0x42 = B.")]
    public int BatonPassKey { get; set; } = 0x42;
    // Damage multiplier for the 1st / 2nd / 3rd receiver of a chain.
    [Browsable(false)]
    public double[] BatonPassDamage { get; set; } = { 1.03, 1.05, 1.07 };
    [DisplayName("Baton Pass Cut-In"), Category("4. Battle controls"), Display(Order = 407), Description("Baton pass cut-in: giver and receiver HUD faces meet, receiver takes the centre (~1 s, drawn over the battle).")]
    public bool BatonPassCutIn { get; set; } = true;
    [DisplayName("Baton Pass Hint"), Category("4. Battle controls"), Display(Order = 408), Description("Text above the battle command menu: \"BATON PASS AVAILABLE\" (One More + able ally) and the R3 / F3 speed-up hint.")]
    public bool BatonPassHint { get; set; } = true;
    [DisplayName("Hint Sprites"), Category("4. Battle controls"), Display(Order = 409), Description("Baton / speed hint as own sprite panels with pad or keyboard button icons (off = plain game text).")]
    public bool HintSprites { get; set; } = true;
    [DisplayName("Battle Swap"), Category("4. Battle controls"), Display(Order = 410), Description("Battle party swap: in a party member's COMMAND (not the protagonist) BattleSwapButton (pad, PS layout bits; default L2 0x100) or BattleSwapKey (default V 0x56) opens a reserve chooser (Left / Right, OK, Back).")]
    public bool BattleSwap { get; set; } = true;   // stats / skills / HUD / turn swap; body model stays
    [DisplayName("Battle Swap Button"), Category("4. Battle controls"), Display(Order = 411), Description("")]
    public int BattleSwapButton { get; set; } = 0x0100;
    [DisplayName("Battle Swap Key"), Category("4. Battle controls"), Display(Order = 412), Description("")]
    public int BattleSwapKey { get; set; } = 0x56;
    [DisplayName("Battle Swap Uses Turn"), Category("4. Battle controls"), Display(Order = 413), Description("true: the swap ends the turn (default); false: the incoming member acts in the same turn.")]
    public bool BattleSwapUsesTurn { get; set; } = true;
    // Debug: also re-run the game's unit / Persona init on a swap (closed the game in tests).
    [Browsable(false)]
    public bool BattleSwapFullInit { get; set; } = false;
    [DisplayName("Battle Swap Persona"), Category("4. Battle controls"), Display(Order = 414), Description("The swapped-in member brings their own Persona (summon model / skills owner) and voice entry.")]
    public bool BattleSwapPersona { get; set; } = true;
    [DisplayName("Battle Swap Model"), Category("4. Battle controls"), Display(Order = 415), Description("Load the incoming member's battle model on a swap and show it in place of the outgoing member's body.")]
    public bool BattleSwapModel { get; set; } = true;
    [DisplayName("Skill Expand"), Category("7. Fixes and technical"), Display(Order = 708), Description("Skill ids up to 1023 from NewSkills.xlsx (new actives 640-895, new passives 896-1023). Off when the file has no rows.")]
    public bool SkillExpand { get; set; } = true;
    // EXP from enemies defeated before escaping, in percent (0 = vanilla: nothing).
    [DisplayName("Escape EXP Percent"), Category("2. Difficulty and EXP"), Display(Order = 206), Description("EXP from enemies defeated before escaping, in percent (0 = vanilla: nothing).")]
    public int EscapeExpPercent { get; set; } = 50;
    [DisplayName("Escape Loot"), Category("2. Difficulty and EXP"), Display(Order = 207), Description("After an escape also keep the money (same percent as EscapeExpPercent) and item drops of enemies defeated before it.")]
    public bool EscapeLoot { get; set; } = true;
    [DisplayName("Level Up Heal"), Category("2. Difficulty and EXP"), Display(Order = 208), Description("A party member who levels up after a battle gets full HP and SP.")]
    public bool LevelUpHeal { get; set; } = true;
    // Battle: Wk badge on skills that hit a known weakness (skill list, Persona menu skills), the affinity badge on the
    // target (P5R style) and WEAK above baton pass allies who have such a skill.
    [DisplayName("Weak Tags"), Category("5. Battle display"), Display(Order = 508), Description("Battle: Weak badge on skills that hit a known weakness (skill list and Persona menu skills), the affinity badge on the target (P5R style), and WEAK above baton pass allies who have such a skill.")]
    public bool WeakTags { get; set; } = true;
    // Battle name bar: turns left on buffs / debuffs as a small number next to At / Df / Hit (needs WeakTags).
    [DisplayName("Buff Turns"), Category("5. Battle display"), Display(Order = 509), Description("Battle name bar: turns left on buffs / debuffs as a small number next to At / Df / Hit (needs WeakTags).")]
    public bool BuffTurns { get; set; } = true;
    // Dungeon: "Change battle tactics" in the Teddie / Rise menu also offers "Change party members" (script + model reload).
    [DisplayName("Party Swap"), Category("6. Field and menus"), Display(Order = 607), Description("Dungeon: \"Change battle tactics\" in the Teddie / Rise menu also offers \"Change party members\" (script + model reload).")]
    public bool PartySwap { get; set; } = true;
    // Field: hold Circle / Back (keyboard C) to move faster. Speed factor 1.0 - 3.0.
    [DisplayName("Sprint"), Category("6. Field and menus"), Display(Order = 608), Description("Field: hold Circle / Back (keyboard C) to move faster. Speed factor 1.0 - 3.0.")]
    public bool Sprint { get; set; } = true;
    [DisplayName("Sprint Speed"), Category("6. Field and menus"), Display(Order = 609), Description("")]
    public double SprintSpeed { get; set; } = 2.2;
    [DisplayName("Fusion Discard"), Category("6. Field and menus"), Display(Order = 610), Description("Velvet Room, Normal fusion, \"Select 1st Persona\" list: HOLD FusionDiscardKey (default Delete) or FusionDiscardButton (default R3) for 1 second to release the highlighted Persona for good. The equipped Persona and the last one cannot be released. Leave and re-enter the list to refresh pair circles.")]
    public bool FusionDiscard { get; set; } = true;
    [DisplayName("Fusion Discard Key"), Category("6. Field and menus"), Display(Order = 611), Description("Keyboard key for fusion discard (Windows virtual-key code, 0x2E = Delete).")]
    public int FusionDiscardKey { get; set; } = 0x2E;
    [DisplayName("Fusion Discard Button"), Category("6. Field and menus"), Display(Order = 612), Description("Pad button for fusion discard (PS layout bits: 4 = R3, 0 = off).")]
    public int FusionDiscardButton { get; set; } = 0x0004;
    [DisplayName("Costume In Town"), Category("6. Field and menus"), Display(Order = 613), Description("Applies to all 7 party members; Default keeps vanilla clothes. Reloads on area change.")]
    public bool CostumeTown { get; set; } = true;
    // Battle Analysis: 12 affinity columns (Slash / Pierce / Water / Earth added) like the Persona status strip.
    [DisplayName("Analysis Sub Columns"), Category("5. Battle display"), Display(Order = 510), Description("Battle Analysis: 12 affinity columns (Slash / Pierce / Water / Earth added) like the Persona status strip.")]
    public bool AnalysisSubColumns { get; set; } = true;
    [DisplayName("Analysis Scale"), Category("5. Battle display"), Display(Order = 511), Description("")]
    public double AnalysisScale { get; set; } = 0.76;
    [DisplayName("Affinity Percent"), Category("5. Battle display"), Display(Order = 512), Description("Damage % in small digits under each affinity badge (battle Analysis, Persona status). Null / Repel / Drain show none.")]
    public bool AffinityPercent { get; set; } = true;
    [DisplayName("Passive Affinity"), Category("5. Battle display"), Display(Order = 513), Description("Persona status page: the affinity strip includes the Persona's Resist / Null / Repel / Absorb passive skills (same rules as battle). Changed columns get a violet box.")]
    public bool PassiveAffinity { get; set; } = true;
    [DisplayName("Ailment View"), Category("5. Battle display"), Display(Order = 514), Description("Battle Analysis: AilmentViewButton (pad, PS layout bits, default L3 = 2) or AilmentViewKey (default T = 0x54) switches the strip to the 8 ailments with their chance % (Null / Repel / Drain = immune). An ailment shows once your party used it on that enemy, or once all 7 vanilla affinities of that enemy are known.")]
    public bool AilmentView { get; set; } = true;
    [DisplayName("Boss Camera"), Category("5. Battle display"), Display(Order = 517), Description("Camera in story boss battles. The game uses fixed shots made for the boss. 0 = game default. 1 = normal battle shots while a summoned enemy acts (Prince Charming and others), and a target select camera that follows the highlighted enemy. 2 = normal battle shots for everyone.")]
    public int BossCamera { get; set; } = 1;
    [DisplayName("Ailment View Button"), Category("5. Battle display"), Display(Order = 515), Description("Pad button for the ailment view (PS layout bits: 2 = L3).")]
    public int AilmentViewButton { get; set; } = 0x0002;
    [DisplayName("Ailment View Key"), Category("5. Battle display"), Display(Order = 516), Description("Keyboard key for the ailment view (Windows virtual-key code, 0x54 = T).")]
    public int AilmentViewKey { get; set; } = 0x54;
    [DisplayName("Tutorial Overlay"), Category("6. Field and menus"), Display(Order = 614), Description("In-game Nightmare Guide: every Nightmare feature on 11 pages, opened with TutorialKey (F1).")]
    public bool TutorialOverlay { get; set; } = true;
    [DisplayName("Tutorial Auto Popup"), Category("6. Field and menus"), Display(Order = 615), Description("Off by default. On: show the matching guide page once by itself (first party battle, Persona Status, Velvet Room Fusion). Saved in NightmareTutorials.json, never in P4G saves.")]
    public bool TutorialAutoPopup { get; set; } = false;   // no guide without a key press
    [DisplayName("Tutorial Key"), Category("6. Field and menus"), Display(Order = 616), Description("Keyboard key that opens or closes the Nightmare Guide overlay (VK code, 0x70 = F1, 0 = off).")]
    public int TutorialKey { get; set; } = 0x70;
    [DisplayName("Tutorial Pad Buttons"), Category("6. Field and menus"), Display(Order = 617), Description("Pad buttons pressed together that open or close the Nightmare Guide (PS layout bits: 0x0006 = L3 + R3, 0 = off).")]
    public int TutorialButton { get; set; } = 0x0006;
    [DisplayName("Hangout Arcana Bonus"), Category("6. Field and menus"), Display(Order = 618), Description("Social Link hangouts always get the bonus points of a matching-arcana Persona, even when you carry none (off = vanilla: only with a Persona of that arcana).")]
    public bool HangoutArcanaBonus { get; set; } = true;
    [DisplayName("Social Stat Points"), Category("6. Field and menus"), Display(Order = 619), Description("Status page: show each social stat's points and the points needed for the next rank (for example 25/55) next to its corner of the chart. Needs Tutorial Overlay on (it draws the text).")]
    public bool SocialStatPoints { get; set; } = true;
    [DisplayName("Auto Dialogue"), Category("6. Field and menus"), Display(Order = 620), Description("Press L2 / F2 while a dialogue is open to switch auto-advance on or off. Each page waits for its voice line, or for a reading time based on its length. Answers are never picked for you.")]
    public bool AutoDialogue { get; set; } = true;
    [DisplayName("Auto Dialogue Key"), Category("6. Field and menus"), Display(Order = 621), Description("Keyboard key that switches auto dialogue (VK code, 0x71 = F2, 0 = off).")]
    public int AutoDialogueKey { get; set; } = 0x71;
    [DisplayName("Auto Dialogue Pad Button"), Category("6. Field and menus"), Display(Order = 622), Description("Pad button that switches auto dialogue outside battle (PS layout bits: 0x0100 = L2, 0 = off).")]
    public int AutoDialogueButton { get; set; } = 0x0100;
    [DisplayName("Auto Dialogue Letter Time"), Category("6. Field and menus"), Display(Order = 623), Description("Reading time per letter in milliseconds (45 = normal, lower = faster).")]
    public int AutoDialogueLetterMs { get; set; } = 45;
    [DisplayName("Debug"), Category("7. Fixes and technical"), Display(Order = 709), Description("")]
    public bool Debug { get; set; } = false;

    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    [JsonIgnore, Browsable(false)] public static bool LoadFailed { get; private set; }

    public static void Write(string path, Settings s) => File.WriteAllText(path, JsonSerializer.Serialize(s, Opt));

    public static Settings Load(string path)
    {
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Opt) ?? new Settings();
            var s = new Settings();
            File.WriteAllText(path, JsonSerializer.Serialize(s, Opt));
            return s;
        }
        catch (Exception e)
        {
            LoadFailed = true;   // Configurator then never saves over the user's broken file
            try { Mod.Error($"NightmareSettings.json could not be read ({e.Message}), using defaults."); } catch { }   // no logger in the launcher
            return new Settings();
        }
    }
}
