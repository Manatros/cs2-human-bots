using System.Text.Json;
using System.Text.Json.Serialization;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using CssTimer = CounterStrikeSharp.API.Modules.Timers.Timer;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

// Skill, aggression and teamwork are written on a readable 0..100 scale in this file.
// ApplyBotProfile converts them to the 0..1 range BotController validates.
public sealed record RankSpec(
    string Id,
    string Label,
    int Elo,
    float Skill,
    float ReactionTime,
    float AttackDelay,
    float AimFocusInitial,
    float AimFocusDecay,
    float AimFocusOffsetScale,
    float AimFocusInterval,
    float LookStiffNormal,
    float LookDampNormal,
    float LookStiffAtk,
    float LookDampAtk,
    float BaseAggression,
    float BaseTeamwork,
    double ProbBodyAim,
    double ProbMixedAim,
    double EcoDiscipline,
    double DefuseKitProb,
    double ProbNadesOff,
    double ProbNadesLess,
    double ProbNadesNormal,
    double AwpProb,
    double BanditExploration
);

public enum RankTier { Low, Mid, High, Pro }

public sealed class PersonalitySpec
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("role")] public string Role { get; set; } = "";
    [JsonPropertyName("style")] public string Style { get; set; } = "neutral";
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    // "team" | "solo" | "baiter" | "tilt" (everything except "team" counts as an ego player)
    [JsonPropertyName("temperament")] public string Temperament { get; set; } = "team";
    [JsonPropertyName("skillDelta")] public float SkillDelta { get; set; }
    [JsonPropertyName("reactionDelta")] public float ReactionDelta { get; set; }
    [JsonPropertyName("focusScale")] public float FocusScale { get; set; } = 1.0f;
    [JsonPropertyName("aggressionDelta")] public float AggressionDelta { get; set; }
    [JsonPropertyName("teamworkDelta")] public float TeamworkDelta { get; set; }
    [JsonPropertyName("ecoDisciplineDelta")] public double EcoDisciplineDelta { get; set; }
    [JsonPropertyName("ignoresTeamCalls")] public bool IgnoresTeamCalls { get; set; }
    [JsonPropertyName("prefersAwp")] public bool PrefersAwp { get; set; }
    [JsonPropertyName("prefersSmgs")] public bool PrefersSmgs { get; set; }
    [JsonPropertyName("prefersKits")] public bool PrefersKits { get; set; }
    [JsonPropertyName("weightLow")] public double WeightLow { get; set; } = 1.0;
    [JsonPropertyName("weightMid")] public double WeightMid { get; set; } = 1.0;
    [JsonPropertyName("weightHigh")] public double WeightHigh { get; set; } = 1.0;
    [JsonPropertyName("weightPro")] public double WeightPro { get; set; } = 1.0;
    // 0 = unlimited
    [JsonPropertyName("maxPerTeam")] public int MaxPerTeam { get; set; }
    // Consecutive lost rounds until this player tilts (0 = never)
    [JsonPropertyName("tiltAfterLosses")] public int TiltAfterLosses { get; set; }
    [JsonPropertyName("saveBias")] public double SaveBias { get; set; } = 0.35;
    [JsonPropertyName("dropBias")] public double DropBias { get; set; } = 0.50;
    [JsonPropertyName("burstScale")] public double BurstScale { get; set; } = 1.0;
    [JsonPropertyName("smokePushChance")] public double SmokePushChance { get; set; } = 0.28;
    [JsonPropertyName("overRotateChance")] public double OverRotateChance { get; set; } = 0.20;
    [JsonPropertyName("stubbornAnchorChance")] public double StubbornAnchorChance { get; set; } = 0.08;
    [JsonPropertyName("knifeSprintChance")] public double KnifeSprintChance { get; set; } = 0.85;
    // Multipliers on the rank-based chance for duel crouches, A-D strafes between bursts and shoulder jiggles.
    [JsonPropertyName("crouchDuelScale")] public double CrouchDuelScale { get; set; } = 1.0;
    [JsonPropertyName("strafeDuelScale")] public double StrafeDuelScale { get; set; } = 1.0;
    [JsonPropertyName("jiggleScale")] public double JiggleScale { get; set; } = 1.0;
    // Multipliers for psychological/micro plays (fake plant/defuse/reload, trigger discipline), clutch focus and callout frequency.
    [JsonPropertyName("fakePlayScale")] public double FakePlayScale { get; set; } = 1.0;
    [JsonPropertyName("clutchScale")] public double ClutchScale { get; set; } = 1.0;
    [JsonPropertyName("commChattiness")] public double CommChattiness { get; set; } = 1.0;
    [JsonPropertyName("ctWeaponPref")] public string[] CtWeaponPref { get; set; } = [];
    [JsonPropertyName("tWeaponPref")] public string[] TWeaponPref { get; set; } = [];
    // Bought when this player breaks a team eco. ctForceWeaponPref replaces it on CT;
    // weapons the current side cannot buy are skipped.
    [JsonPropertyName("forceWeaponPref")] public string[] ForceWeaponPref { get; set; } = [];
    [JsonPropertyName("ctForceWeaponPref")] public string[] CtForceWeaponPref { get; set; } = [];

    // Collects unknown property names so typos can be reported instead of being ignored silently.
    [JsonExtensionData] public Dictionary<string, JsonElement>? ExtraFields { get; set; }

    [JsonIgnore]
    public bool IsEgo => IgnoresTeamCalls
        || Style.Equals("selfish", StringComparison.OrdinalIgnoreCase)
        || !Temperament.Equals("team", StringComparison.OrdinalIgnoreCase);

    public double WeightForElo(int elo) => HumanBotsPlugin.TierOf(elo) switch
    {
        RankTier.Low => WeightLow,
        RankTier.Mid => WeightMid,
        RankTier.High => WeightHigh,
        _ => WeightPro
    };

    public string[] ForcePrefFor(bool isCt) => isCt && CtForceWeaponPref.Length > 0 ? CtForceWeaponPref : ForceWeaponPref;
}

// Everything a bot keeps for the whole match, including across the halftime side swap.
public sealed class BotIdentity
{
    public required PersonalitySpec Personality { get; set; }
    public required string Role { get; set; }
    public string? RankOverride { get; set; }
    // Match-to-match form factor (-0.07 = cold match, +0.07 = hot match)
    public float FormDelta { get; set; }
    public string PlayerName { get; set; } = "";
    public int? UserId { get; set; }
    // Side this bot's stack started on; puts replacements into the right stack after halftime.
    public bool? OriginCt { get; set; }
    // Set through humanbots_slot; not overwritten by a new team stack.
    public bool Pinned { get; set; }
    public int LossStreak { get; set; }
    public int MatchKills { get; set; }
    public int MatchDeaths { get; set; }
    public int DryStreak { get; set; } // consecutive rounds with 0 kills
    public int TiltLevel { get; set; } // 0 = composed, 1 = annoyed, 2 = full tilt
    public int LastTiltChatRound { get; set; } = -99;
    public int LastChatRound { get; set; } = -99;
}

public sealed class TacticArm
{
    public int Plays { get; set; }
    public int Wins { get; set; }
}

internal enum HoldKind { None, Smoke, SmokeFade, Abort, Save, FakePlant, FakeDefuse, Bait, TriggerDisc }
internal enum ChatPriority { Low, Normal, High, ClutchHandoff }
internal enum VoiceCue
{
    None, Go, Hold, Fallback, Regroup, OnMyWay, Planting, Defusing, CoverMe,
    Blinded, SniperWarning, Contact, Clutch, NiceShot, Thanks, Negative, BombTicking, RoundWin
}

// Micro-decision state of one bot, valid for a single round.
internal sealed class BotRoundState
{
    public required int Slot { get; init; }
    public required bool IsCt { get; init; }
    public required RankSpec Rank { get; init; }
    public required PersonalitySpec Pers { get; init; }
    public RankTier Tier => HumanBotsPlugin.TierOf(Rank.Elo);
    public double FunSmokePush { get; set; }

    // Profile layers (0..100 scale), combined in RefreshProfile
    public float RawAgg { get; init; } // rank + personality + tilt, before the macro tactic
    public float RawTw { get; init; }
    public double TiltSmokePush { get; init; }
    public float BaseFocus { get; init; } // AimFocusInitial of the round-start profile
    public float BaseAgg { get; set; }
    public float BaseTw { get; set; }
    public float OrderAgg { get; set; } // human or IGL order
    public float OrderTw { get; set; }
    public float OrderUntil { get; set; }
    public float TimingAgg { get; set; }
    public float TimingTw { get; set; }
    public float PlantAgg { get; set; }
    public float PlantTw { get; set; }
    public float ClutchAgg { get; set; }
    public float ClutchTw { get; set; }
    public bool ClutchActive { get; set; }
    public float AbortUntil { get; set; }
    public float RotateUntil { get; set; }
    public float RepositionUntil { get; set; }
    public float AlertUntil { get; set; }
    public bool FocusChanged { get; set; } // AimFocusInitial currently differs from BaseFocus
    public bool Stubborn { get; set; }
    public bool IsDecoy { get; set; }
    public bool IsLurkSplit { get; set; }

    public bool KnifeLocked { get; set; }
    public float KnifeUntil { get; set; }
    public bool ReloadCancelLocked { get; set; }
    public long WeaponLockToken { get; set; } // 0 = shared lock (BotController 0.9.2)

    // View control, only with a BotController newer than 0.9.2
    public long ViewToken { get; set; }
    public bool ViewIsLookAt { get; set; }
    public float ViewUntil { get; set; }
    public float NextAwarenessAt { get; set; }
    public float NextFlashTurnAt { get; set; }

    public HoldKind Hold { get; set; }
    public long MoveId { get; set; } = -1;
    public long WalkId { get; set; } = -1;
    public long SuppressAttackId { get; set; }
    public float HoldUntil { get; set; }
    public float HoldEnemyDist { get; set; }

    public HashSet<int> SmokesDecided { get; } = new();
    public HashSet<int> SmokesFadeDecided { get; } = new();
    public bool SaveRolled { get; set; }

    // Psychological / micro-play trackers
    public bool FakePlantDone { get; set; }
    public int FakeDefusesDone { get; set; }
    public bool StickCalled { get; set; }
    public int FakeReloadsDone { get; set; }
    public float NextFakeReloadAt { get; set; }
    public float NextTriggerDiscAt { get; set; }
    public float NextWideSwingAt { get; set; }
    public float NextAntiFlashAt { get; set; }

    // Realistic per-round chat pacing & kills
    public float LastChatAt { get; set; } = -99f;
    public int ChatLinesThisRound { get; set; }
    public int KillsThisRound { get; set; }

    public int Shots { get; set; }
    public int BurstCap { get; set; }
    public string BurstWeapon { get; set; } = "";
    public float LastShotAt { get; set; } = -10f;
    public float LastHurtAt { get; set; } = -10f;

    // Combat movement. StrafeHandle (0 = none) belongs to an A-D strafe or, if Jiggling, a shoulder jiggle.
    public long StrafeHandle { get; set; }
    public bool Jiggling { get; set; }
    public float StrafeUntil { get; set; }
    public float StrafeDir { get; set; } = 1f; // +1 = left, -1 = right
    public float NextStrafeAt { get; set; }
    public float NextJiggleAt { get; set; }
    public long CrouchId { get; set; }
    public float CrouchUntil { get; set; }
    public float NextCrouchAt { get; set; }
    public int CrouchBullet { get; set; } // bullet of the current burst that may trigger a crouch
}

internal readonly record struct ActiveSmoke(int Id, Vector3 Pos, float ExpiresAt);
internal readonly record struct Unit(CCSPlayerController Ctrl, int Slot, bool IsCt, Vector3 Pos);
internal readonly record struct Loadout(string? Primary, int PrimaryDef, int SecondaryDef, int Armor, bool Helmet, bool Defuser);
// Key is null when the side has no bots, so nothing is learned from human-only teams.
internal readonly record struct TeamInfo(RankSpec Avg, bool Mixed, string? Key);
internal readonly record struct TacticRoles(HashSet<int> Decoys, int Lurker, HashSet<int> Aggressors);

internal sealed class TeamBuy
{
    public required bool IsCt { get; init; }
    public required bool IsPistol { get; init; }
    public required bool ShouldEco { get; init; }
    public string? Fun { get; init; }
    public BuyOverride Override { get; init; }
    public int? HeroSlot { get; set; }
    public bool AwpTaken { get; set; }
    public int Kits { get; set; }
    public HashSet<int> GotDrop { get; } = new();
    public List<int> EcoBreakers { get; } = new();
}

public sealed partial class HumanBotsPlugin : BasePlugin
{
    public override string ModuleName => "HumanBots";
    public override string ModuleVersion => "1.4.0";
    public override string ModuleAuthor => "Manatros";
    public override string ModuleDescription => "Human-calibrated ranked CS2 bots (Premier 5k-25k, Comp S2-GE, Pro) with 19 extensible JSON personalities, macro/micro/clutch strats, realistic team callouts and per-round bandit learning.";

    private static readonly PluginCapability<IBotControllerApi> BotCtrlCap = new("botcontroller:api");
    private IBotControllerApi? _api;
    private bool _apiMissingLogged;
    private readonly Random _rng = new();

    private RankSpec? _defaultRank;
    private string[]? _teamTRanks;
    private string[]? _teamCtRanks;
    private bool _tStackDirty;
    private bool _ctStackDirty;
    private int _chatLevel = 1; // 0 = off, 1 = realistic paced callouts, 2 = verbose
    private bool _voiceEnabled = true; // built-in CS2 agent radio voicelines via EmitSound
    private bool _allChatEnabled = true; // rare realistic matchmaking all-chat (glhf, ns, gh, gg)
    private readonly Dictionary<int, BotIdentity> _identities = new();
    private List<PersonalitySpec> _personalities = new();
    private Dictionary<string, PersonalitySpec> _byId = new(StringComparer.OrdinalIgnoreCase);

    private string _curTTactic = "Default";
    private string _curCtTactic = "Standard_Hold";
    private string? _funT;
    private string? _funCt;
    private string? _curTRankKey;
    private string? _curCtRankKey;
    private RankTier _tTier = RankTier.Mid;
    private RankTier _ctTier = RankTier.Mid;
    private int _roundNo;

    // ---- round-scoped state, always cleared through EndRoundControl ----
    private readonly Dictionary<int, BotRoundState> _round = new();
    private readonly List<ActiveSmoke> _smokes = new();
    private readonly List<(float At, Vector3 Pos)> _tDeaths = new();
    private readonly Dictionary<(int Attacker, int Victim), int> _roundDamage = new();
    private CssTimer? _monitor;
    private int _roundGen; // invalidates timer callbacks that belong to an older round
    private float _roundLiveAt;
    private float _roundTimeSec = 115f;
    private float _c4Timer = 40f;
    private bool _bombPlanted;
    private float _bombPlantedAt;
    private Vector3? _bombPos;
    private bool _lateExecTriggered;
    private float _fakeHitPivotAt;
    private bool _fakeHitPivoted;
    private bool _abortRolled;
    private int _contactCount;
    private int _contactLastSlot = -1;
    private float _contactFirstAt;
    private float _contactLastAt;
    private Vector3 _contactPos;
    private bool _contactHandled;
    private float _timescale = 1f;
    private List<Unit> _cachedUnits = [];

    // ---- clutch & radio silence state, per round ----
    private bool _tClutchActive;
    private bool _ctClutchActive;
    private int _tClutchSlot = -1;
    private int _ctClutchSlot = -1;
    private int _tClutchVs;
    private int _ctClutchVs;
    private bool _tClutchSilence;
    private bool _ctClutchSilence;
    private bool _tBackseatUsed;
    private bool _ctBackseatUsed;

    // ---- team chat & voice pacing, per round ----
    private float _lastTeamChatT = -99f;
    private float _lastTeamChatCt = -99f;
    private int _teamChatCountT;
    private int _teamChatCountCt;
    private float _lastVoiceT = -99f;
    private float _lastVoiceCt = -99f;
    private int _lastAllChatRound = -99;

    // ---- combat movement & micro-play counters, per match ----
    private int _crouchDips;
    private int _adStrafes;
    private int _jiggles;
    private int _wideSwings;
    private int _fakePlants;
    private int _fakeDefuses;
    private int _fakeReloads;
    private int _reloadEvents;
    private int _triggerDiscs;
    private int _smokeFades;
    private int _antiFlashes;
    private int _clutches;

    // ---- SetBotProfile diagnostics ----
    private long _nextProfileWarnMs;
    private int _suppressedProfileWarns;
    private bool _readbackT;
    private bool _readbackCt;
    private readonly Dictionary<string, (long NextMs, int Suppressed)> _apiWarns = new();

    private Dictionary<string, TacticArm> _arms = new();
    private string StatePath => Path.Combine(ModuleDirectory, "tactics_state.json");
    private string PersonalitiesPath => Path.Combine(ModuleDirectory, "personalities.json");

    private const float MonitorInterval = 0.4f;
    private const float SmokeLifetime = 17.5f;
    private const float SmokeNearDist = 240f;
    private const float SmokeInsideDist = 110f; // already walking through: stopping in the middle would look wrong
    private const float SmokeEnemyDist = 360f;
    private const float FarFromContactDist = 1400f;
    private const float SaveMinBombDist = 1300f;
    private const float SaveMinBombDistHurt = 1750f; // below 50 HP the C4 blast still kills further out
    private const float SaveEnemyDist = 550f;
    private const float BurstMinEnemyDist = 420f;
    private const float CrouchMinEnemyDist = 250f;
    private const float CrouchMaxEnemyDist = 1600f;
    private const float JiggleMinEnemyDist = 520f;
    private const float JiggleMaxEnemyDist = 1050f;
    private const float JiggleLeg = 0.16f;
    private const float JiggleQuietTime = 1.5f; // no jiggle this soon after shooting or being hit
    private const float StrafeBrake = 0.04f;
    private const float FakePlantMaxEnemyDist = 1550f;
    private const float FakeDefuseMaxEnemyDist = 1750f;
    private const ulong InAttack = (ulong)PlayerButtons.Attack;
    private const ulong InUse = (ulong)PlayerButtons.Use;
    private const ulong InSpeed = (ulong)PlayerButtons.Speed;
    private const ulong InDuck = (ulong)PlayerButtons.Duck;

    private static readonly string[] CoreRoles = ["entry", "awper", "rifler", "lurker", "support"];
    private static readonly string[] TTactics =
        ["Default", "Fast_Exec", "Slow_Contact", "Split_Mid", "Aggro_Rush", "Fake_Hit", "Lurk_Split", "Late_Exec"];
    private static readonly string[] CtTactics =
        ["Standard_Hold", "Passive_Retake", "Aggro_Info", "Heavy_Anchor", "Gamble_Stack", "Anti_Eco_Long", "Double_Aggro"];

    private static readonly HashSet<string> TOnlyWeapons = new(StringComparer.OrdinalIgnoreCase)
        { "ak47", "galilar", "sg556", "mac10", "tec9", "glock", "sawedoff", "g3sg1" };
    private static readonly HashSet<string> CtOnlyWeapons = new(StringComparer.OrdinalIgnoreCase)
        { "m4a1", "m4a1_silencer", "aug", "famas", "mp9", "fiveseven", "usp_silencer", "hkp2000", "mag7", "scar20" };
    private static readonly HashSet<string> Rifles = new(StringComparer.OrdinalIgnoreCase)
        { "ak47", "m4a1", "m4a1_silencer", "aug", "sg556", "galilar", "famas", "awp", "scar20", "g3sg1" };
    private static readonly HashSet<string> OtherPrimaries = new(StringComparer.OrdinalIgnoreCase)
        { "ssg08", "p90", "mp9", "mac10", "mp7", "mp5sd", "ump45", "bizon", "nova", "xm1014", "mag7", "sawedoff", "m249", "negev" };
    private static readonly HashSet<string> Pistols = new(StringComparer.OrdinalIgnoreCase)
        { "glock", "usp_silencer", "hkp2000", "p250", "cz75a", "fiveseven", "tec9", "deagle", "elite", "revolver" };
    private static bool IsKnownWeapon(string w) => Rifles.Contains(w) || OtherPrimaries.Contains(w) || Pistols.Contains(w);
    // Automatic rifles and SMGs only; snipers, pistols and shotguns have their own pacing.
    private static readonly HashSet<string> BurstWeapons = new(StringComparer.OrdinalIgnoreCase)
        { "ak47", "m4a1", "m4a1_silencer", "aug", "sg556", "galilar", "famas", "p90", "mp9", "mac10", "mp7", "mp5sd", "ump45", "bizon" };

    private static readonly Dictionary<string, RankSpec> Ranks = new(StringComparer.OrdinalIgnoreCase)
    {
        // Premier 5k steps — aim mix tuned from cal6 measurements towards real human CS2 demos [P]
        ["p5k"]  = new("p5k",  "Premier 5k",  5000,  38f, 0.36f, 0.28f, 13.5f, 0.55f, 0.52f, 0.22f,  95f, 22f,  135f, 24f, 47f, 45f, 0.95, 0.05, 0.40, 0.20, 0.78, 0.22, 0.00, 0.25, 2.2),
        ["p10k"] = new("p10k", "Premier 10k",10000,  56f, 0.25f, 0.18f,  9.5f, 0.42f, 0.36f, 0.16f, 210f, 28f,  320f, 30f, 51f, 62f, 0.62, 0.38, 0.60, 0.45, 0.48, 0.47, 0.05, 0.40, 1.7),
        ["p15k"] = new("p15k", "Premier 15k",15000,  74f, 0.15f, 0.10f,  6.5f, 0.30f, 0.22f, 0.10f, 520f, 34f,  780f, 34f, 54f, 76f, 0.36, 0.64, 0.78, 0.65, 0.20, 0.55, 0.25, 0.55, 1.3),
        ["p20k"] = new("p20k", "Premier 20k",20000,  88f, 0.08f, 0.04f,  3.8f, 0.18f, 0.11f, 0.05f,1300f, 40f, 1700f, 38f, 58f, 88f, 0.22, 0.78, 0.90, 0.85, 0.05, 0.35, 0.60, 0.70, 1.0),
        ["p25k"] = new("p25k", "Premier 25k+",25000, 96f, 0.04f, 0.02f,  2.2f, 0.10f, 0.05f, 0.03f,2200f, 44f, 2500f, 40f, 61f, 95f, 0.15, 0.85, 0.95, 0.95, 0.00, 0.15, 0.70, 0.75, 0.8),
        // Dedicated Tier-1 Pro tier (above human Global, target ~58-62% HS like HLTV/BLAST benchmarks)
        ["pro"]  = new("pro",  "Tier-1 Pro", 32000, 100f, 0.015f,0.00f,  0.9f, 0.04f, 0.02f, 0.015f,2900f,45f, 3000f, 40f, 64f, 99f, 0.02, 0.80, 0.99, 0.98, 0.00, 0.00, 0.55, 0.88, 0.6),
        // Competitive every 3rd rank (Silver II .. Global Elite)
        ["c_s2"]  = new("c_s2",  "Silver II",         3000, 28f, 0.44f, 0.35f, 16.0f, 0.65f, 0.62f, 0.26f,  75f, 20f,  100f, 22f, 45f, 35f, 0.98, 0.02, 0.30, 0.10, 0.92, 0.08, 0.00, 0.15, 2.5),
        ["c_se"]  = new("c_se",  "Silver Elite",      6000, 44f, 0.32f, 0.24f, 12.0f, 0.50f, 0.46f, 0.20f, 130f, 24f,  180f, 26f, 48f, 50f, 0.88, 0.12, 0.46, 0.28, 0.68, 0.32, 0.00, 0.30, 2.0),
        ["c_gn2"] = new("c_gn2", "Gold Nova II",     10000, 58f, 0.23f, 0.17f,  9.0f, 0.40f, 0.34f, 0.15f, 240f, 29f,  360f, 30f, 51f, 64f, 0.62, 0.38, 0.64, 0.48, 0.42, 0.50, 0.08, 0.42, 1.6),
        ["c_mg1"] = new("c_mg1", "Master Guardian I",14000, 71f, 0.16f, 0.11f,  7.0f, 0.32f, 0.24f, 0.11f, 460f, 33f,  680f, 33f, 54f, 74f, 0.44, 0.56, 0.76, 0.62, 0.24, 0.52, 0.24, 0.52, 1.35),
        ["c_dmg"] = new("c_dmg", "DMG",              18000, 83f, 0.10f, 0.06f,  4.6f, 0.22f, 0.14f, 0.06f, 980f, 38f, 1350f, 36f, 57f, 84f, 0.28, 0.72, 0.86, 0.80, 0.08, 0.42, 0.50, 0.65, 1.1),
        ["c_lem"] = new("c_lem", "LEM",              22500, 92f, 0.06f, 0.03f,  3.0f, 0.14f, 0.08f, 0.04f,1750f, 42f, 2100f, 39f, 60f, 92f, 0.18, 0.82, 0.93, 0.90, 0.00, 0.25, 0.65, 0.72, 0.9),
        ["c_ge"]  = new("c_ge",  "Global Elite",     26000, 97f, 0.04f, 0.02f,  2.0f, 0.09f, 0.05f, 0.025f,2300f,44f, 2600f, 40f, 62f, 96f, 0.14, 0.86, 0.96, 0.95, 0.00, 0.10, 0.70, 0.78, 0.75),
    };

    private bool IsEnabled => _defaultRank != null || _teamTRanks != null || _teamCtRanks != null || _identities.Values.Any(x => x.RankOverride != null);

    public static RankTier TierOf(int elo) => elo switch
    {
        < 9000 => RankTier.Low,
        < 18000 => RankTier.Mid,
        < 29000 => RankTier.High,
        _ => RankTier.Pro
    };

    private static void Log(string msg) => Server.PrintToConsole($"[HumanBots] {msg}\n");

    // ==================================================================
    // Lifecycle
    // ==================================================================

    public override void Load(bool hotReload)
    {
        LoadPersonalities();
        LoadTranslations();
        LoadState();
        RegisterEventHandler<EventRoundStart>(OnRoundStart);
        RegisterEventHandler<EventRoundFreezeEnd>(OnRoundFreezeEnd);
        RegisterEventHandler<EventBombBeginplant>(OnBombBeginPlant);
        RegisterEventHandler<EventBombPlanted>(OnBombPlanted);
        RegisterEventHandler<EventBombBegindefuse>(OnBombBeginDefuse);
        RegisterEventHandler<EventRoundEnd>(OnRoundEnd);
        RegisterEventHandler<EventCsWinPanelMatch>(OnMatchEnd);
        RegisterEventHandler<EventPlayerHurt>(OnPlayerHurt);
        RegisterEventHandler<EventPlayerDeath>(OnPlayerDeath);
        RegisterEventHandler<EventPlayerBlind>(OnPlayerBlind);
        RegisterEventHandler<EventWeaponFire>(OnWeaponFire);
        RegisterEventHandler<EventWeaponReload>(OnWeaponReload);
        RegisterEventHandler<EventSmokegrenadeDetonate>(OnSmokeDetonate);
        RegisterEventHandler<EventPlayerDisconnect>(OnPlayerDisconnect);
        RegisterListener<Listeners.OnMapStart>(OnMapStart);
        RegisterArbiter();
        RegisterCombatIntel();
        RegisterOrders();
        Log($"Loaded v{ModuleVersion} ({_personalities.Count} personalities, {Ranks.Count} ranks, {TTactics.Length}T/{CtTactics.Length}CT macro strats)");
    }

    public override void OnAllPluginsLoaded(bool hotReload) => ResolveApi();

    public override void Unload(bool hotReload)
    {
        EndRoundControl();
        if (IsEnabled || _savedCvars.Count > 0) RestoreEngineDefaults();
        SaveState();
    }

    private void OnMapStart(string mapName)
    {
        _monitor = null; // STOP_ON_MAPCHANGE already removed the native timers
        _iglTimer = null;
        _siteA = _siteB = null;
        EndRoundControl();
        bool wasEnabled = IsEnabled;
        ResetMatch();
        // humanbots_slot overrides end with the map; restore defaults only if HumanBots was actually active.
        if (wasEnabled && !IsEnabled) RestoreEngineDefaults();
        SaveState();
    }

    // Fresh match: new characters, new form, stacks assigned from the starting sides again.
    private void ResetMatch()
    {
        _identities.Clear();
        _roundNo = 0;
        _lastAllChatRound = -99;
        _crouchDips = _adStrafes = _jiggles = _wideSwings = 0;
        _fakePlants = _fakeDefuses = _fakeReloads = _reloadEvents = _triggerDiscs = _smokeFades = _antiFlashes = _clutches = 0;
        _readbackT = _readbackCt = false;
        _curTRankKey = _curCtRankKey = null;
        _funT = _funCt = null;
        _preAims = _soundAlerts = _flashTurns = 0;
        _econ.Reset();
        _roundHistory.Clear();
        ClearQueuedOrders();
    }

    private void RestoreEngineDefaults()
    {
        RestoreAimCvars();
        Server.ExecuteCommand("bot_aim mixed");
        Server.ExecuteCommand("bot_nades normal");
        Server.ExecuteCommand("bot_defense_rush_chance 10");
        try { _api?.ClearAllBuyPlans(); }
        catch (Exception ex) { Log($"WARNING could not clear buy plans: {ex.Message}"); }
    }

    // Resolved again every round so a hot-reloaded BotController does not leave a dead reference behind.
    private IBotControllerApi? ResolveApi()
    {
        try { _api = BotCtrlCap.Get(); }
        catch { _api = null; }
        BindOptionalApi();

        if (_api != null) _apiMissingLogged = false;
        else if (!_apiMissingLogged)
        {
            _apiMissingLogged = true;
            Log("ERROR BotControllerApi (capability 'botcontroller:api') not found. Install or enable BotController; bot profiles, buy plans and micro-decisions stay inactive until then.");
        }
        return _api;
    }

    // An upstream API failure must not take down an event hook. At most one line per call type every 15 s.
    private void WarnApi(string call, int slot, Exception ex)
    {
        long now = Environment.TickCount64;
        var (nextMs, suppressed) = _apiWarns.GetValueOrDefault(call);
        if (now < nextMs) { _apiWarns[call] = (nextMs, suppressed + 1); return; }
        string where = slot >= 0 ? $" slot={slot}" : "";
        string more = suppressed > 0 ? $" (+{suppressed} more since the last warning)" : "";
        Log($"WARNING BotController {call} failed:{where} {ex.Message}{more}");
        _apiWarns[call] = (now + 15000, 0);
    }

    // ==================================================================
    // Commands
    // ==================================================================

    private bool IsAuthorized(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (HasConfigRights(caller)) return true;
        Answer(cmd, "[HumanBots] server console, @css/root admin, or offline LAN host only");
        return false;
    }

    // CS2 names the listen-server host's own connection "loopback:<n>".
    private static bool IsLoopback(string? ip) =>
        string.IsNullOrEmpty(ip)
        || ip.StartsWith("127.0.0.1", StringComparison.Ordinal)
        || ip.StartsWith("[::1]", StringComparison.Ordinal)
        || ip.StartsWith("::1", StringComparison.Ordinal)
        || ip.StartsWith("loopback", StringComparison.Ordinal);

    [ConsoleCommand("humanbots_rank", "Set global bot rank (p5k..p25k, c_s2..c_ge, pro, off)")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdRank(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (IsAuthorized(caller, cmd)) SetGlobalRank(cmd.ArgCount >= 2 ? cmd.GetArg(1) : null, Answerer(cmd));
    }

    private void SetGlobalRank(string? value, Action<string> reply)
    {
        if (value == null)
        {
            reply($"[HumanBots] rank={_defaultRank?.Id ?? "off"} | available: {string.Join(", ", Ranks.Keys)}");
            return;
        }
        var arg = value.Trim().ToLowerInvariant();
        bool off = arg is "off" or "none";
        RankSpec? spec = null;
        if (!off && !Ranks.TryGetValue(arg, out spec))
        {
            reply($"[HumanBots] unknown rank '{arg}'");
            return;
        }

        ApplyRankSetup(spec, null, null);
        if (spec == null)
        {
            EndRoundControl();
            RestoreEngineDefaults();
            _curTRankKey = _curCtRankKey = null;
            _roundNo = 0;
            _econ.Reset();
            ClearQueuedOrders();
            SaveState();
            reply("[HumanBots] disabled, engine cvars restored");
            return;
        }
        reply($"[HumanBots] rank set to {spec.Id} ({spec.Label}), team stacks cleared, applies from next round");
    }

    // Replaces the whole rank configuration; every bot gets a new identity at the next round start.
    private void ApplyRankSetup(RankSpec? defaultRank, string[]? tStack, string[]? ctStack)
    {
        _defaultRank = defaultRank;
        _teamTRanks = tStack;
        _teamCtRanks = ctStack;
        _tStackDirty = _ctStackDirty = false;
        _identities.Clear();
        _readbackT = _readbackCt = false;
    }

    [ConsoleCommand("humanbots_team_t", "Set mixed-rank 5-stack for T team, e.g. p5k,p10k,p15k,p20k,p25k")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdTeamT(CCSPlayerController? caller, CommandInfo cmd) { if (IsAuthorized(caller, cmd)) SetTeamRanks(cmd, isCt: false); }

    [ConsoleCommand("humanbots_team_ct", "Set mixed-rank 5-stack for CT team, e.g. c_s2,c_gn2,c_mg1,c_dmg,pro")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdTeamCt(CCSPlayerController? caller, CommandInfo cmd) { if (IsAuthorized(caller, cmd)) SetTeamRanks(cmd, isCt: true); }

    private void SetTeamRanks(CommandInfo cmd, bool isCt)
    {
        string side = isCt ? "CT" : "T";
        if (cmd.ArgCount < 2)
        {
            var cur = isCt ? _teamCtRanks : _teamTRanks;
            Answer(cmd, $"[HumanBots] {side} stack: {(cur == null ? "default" : string.Join(",", cur))}");
            return;
        }
        var parts = cmd.GetArg(1).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            Answer(cmd, $"[HumanBots] empty {side} stack, expected e.g. p5k,p10k,p15k,p20k,p25k");
            return;
        }
        foreach (var p in parts)
        {
            if (!Ranks.ContainsKey(p))
            {
                Answer(cmd, $"[HumanBots] unknown rank '{p}' in stack");
                return;
            }
        }
        parts = parts.Select(p => Ranks[p].Id).ToArray();
        if (isCt) { _teamCtRanks = parts; _ctStackDirty = true; }
        else { _teamTRanks = parts; _tStackDirty = true; }
        _defaultRank ??= Ranks["p15k"];
        Answer(cmd, $"[HumanBots] {side} mixed stack set: {string.Join(", ", parts)} (kept through halftime)");
    }

    [ConsoleCommand("humanbots_slot", "Configure one bot slot: humanbots_slot <slot> <rank> [personality_id]")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdSlot(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        if (cmd.ArgCount < 3 || !int.TryParse(cmd.GetArg(1), out int slot) || slot is < 0 or > 63)
        {
            Answer(cmd, "Usage: humanbots_slot <slot 0-63> <rank> [personality_id]");
            return;
        }
        var rk = cmd.GetArg(2).Trim();
        if (!Ranks.TryGetValue(rk, out var spec)) { Answer(cmd, $"[HumanBots] unknown rank '{rk}'"); return; }

        _identities.TryGetValue(slot, out var old);
        PersonalitySpec pers;
        if (cmd.ArgCount >= 4)
        {
            var wanted = cmd.GetArg(3).Trim();
            if (!_byId.TryGetValue(wanted, out var found))
            {
                Answer(cmd, $"[HumanBots] WARNING unknown personality '{wanted}', slot {slot} not changed. See humanbots_personalities.");
                return;
            }
            pers = found;
        }
        else pers = old?.Personality ?? PickPersonality("rifler", spec.Elo, [], egoCap: 0);

        _identities[slot] = new BotIdentity
        {
            Personality = pers,
            Role = pers.Role,
            RankOverride = spec.Id,
            FormDelta = old?.FormDelta ?? NextForm(),
            PlayerName = old?.PlayerName ?? "",
            UserId = old?.UserId,
            OriginCt = old?.OriginCt,
            LossStreak = old?.LossStreak ?? 0,
            LastChatRound = old?.LastChatRound ?? -99,
            Pinned = true
        };
        Answer(cmd, $"[HumanBots] slot {slot} -> rank={spec.Id}, personality={pers.Id} ({pers.Name}), applies from next round");
    }

    [ConsoleCommand("humanbots_chat", "Realistic team-only bot callouts: humanbots_chat 0 (off) | 1 (paced) | 2 (verbose)")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdChat(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (IsAuthorized(caller, cmd)) SetChatLevel(cmd.ArgCount >= 2 ? cmd.GetArg(1) : null, Answerer(cmd));
    }

    private void SetChatLevel(string? value, Action<string> reply)
    {
        if (value != null)
        {
            var arg = value.Trim();
            if (arg is not ("0" or "1" or "2")) { reply("Usage: humanbots_chat 0|1|2"); return; }
            _chatLevel = int.Parse(arg);
        }
        reply($"[HumanBots] chat={_chatLevel} ({(_chatLevel == 0 ? "off" : _chatLevel == 1 ? "paced" : "verbose")})");
    }

    [ConsoleCommand("humanbots_voice", "Native CS2 radio voicelines for bot callouts: humanbots_voice 0|1")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdVoice(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (IsAuthorized(caller, cmd)) SetVoice(cmd.ArgCount >= 2 ? cmd.GetArg(1) : null, Answerer(cmd));
    }

    private void SetVoice(string? value, Action<string> reply)
    {
        if (value != null)
        {
            var arg = value.Trim();
            if (arg is not ("0" or "1")) { reply("Usage: humanbots_voice 0|1"); return; }
            _voiceEnabled = arg == "1";
        }
        reply($"[HumanBots] voice={(_voiceEnabled ? 1 : 0)}");
    }

    [ConsoleCommand("humanbots_allchat", "Rare realistic matchmaking all-chat (glhf, ns, gh, gg): humanbots_allchat 0|1")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdAllChat(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (IsAuthorized(caller, cmd)) SetAllChat(cmd.ArgCount >= 2 ? cmd.GetArg(1) : null, Answerer(cmd));
    }

    private void SetAllChat(string? value, Action<string> reply)
    {
        if (value != null)
        {
            var arg = value.Trim();
            if (arg is not ("0" or "1")) { reply("Usage: humanbots_allchat 0|1"); return; }
            _allChatEnabled = arg == "1";
        }
        reply($"[HumanBots] allchat={(_allChatEnabled ? 1 : 0)}");
    }

    [ConsoleCommand("humanbots_personalities", "List all loaded personalities from personalities.json")]
    public void CmdPersonalities(CCSPlayerController? caller, CommandInfo cmd)
    {
        foreach (var p in _personalities)
            Answer(cmd, $"  {p.Id,-18} | {p.Role,-7} | {p.Style,-10} | {p.Temperament,-6} | {p.Name} (skill{p.SkillDelta:+0;-0;0}, agg{p.AggressionDelta:+0;-0;0}, tw{p.TeamworkDelta:+0;-0;0})");
    }

    [ConsoleCommand("humanbots_roster", "Print active bot ranks, personalities and match form")]
    public void CmdRoster(CCSPlayerController? caller, CommandInfo cmd)
    {
        foreach (var line in RosterLines()) Answer(cmd, line);
    }

    private IEnumerable<string> RosterLines()
    {
        foreach (var b in GetBots().OrderBy(p => p.Team).ThenBy(p => p.Slot))
        {
            var id = _identities.GetValueOrDefault(b.Slot);
            yield return $"  [{b.Team}] slot={b.Slot} {b.PlayerName,-16} | rank={id?.RankOverride ?? _defaultRank?.Id ?? "?"} | role={id?.Role ?? "?"} | {id?.Personality.Id ?? "?"} ({id?.Personality.Name ?? "?"}) | form={(id?.FormDelta ?? 0f):+0.0%;-0.0%;0%}";
        }
    }

    // ==================================================================
    // Round flow
    // ==================================================================

    private HookResult OnMatchEnd(EventCsWinPanelMatch @event, GameEventInfo info)
    {
        bool wasEnabled = IsEnabled;
        if (wasEnabled) AnnounceMatchEnd();
        EndRoundControl();
        // New match -> fresh daily form & new character draw
        ResetMatch();
        SaveState();
        // Only humanbots_slot overrides were active, and they end with the match.
        if (wasEnabled && !IsEnabled) RestoreEngineDefaults();
        return HookResult.Continue;
    }

    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        EndRoundControl();
        if (!IsEnabled)
        {
            // The last humanbots_slot bot left: nothing is active any more, so hand the engine back.
            if (_savedCvars.Count > 0) RestoreEngineDefaults();
            return HookResult.Continue;
        }
        _roundNo++;
        _timescale = ReadTimescale();

        var api = ResolveApi();
        var map = Server.MapName;
        var allBots = GetBots().OrderBy(p => p.Slot).ToList();
        AssignIdentities(allBots);

        var bots = allBots.Where(p => p.PawnIsAlive).ToList();
        var tBots = bots.Where(b => b.Team == CsTeam.Terrorist).ToList();
        var ctBots = bots.Where(b => b.Team == CsTeam.CounterTerrorist).ToList();

        // Effective match average rank for global engine cvars (bot_aim, bot_nades)
        var avgRank = DescribeTeam(bots).Avg;
        var tInfo = DescribeTeam(tBots);
        var ctInfo = DescribeTeam(ctBots);
        _tTier = TierOf(tInfo.Avg.Elo);
        _ctTier = TierOf(ctInfo.Avg.Elo);
        _roundTimeSec = ReadRoundTimeSeconds();
        _c4Timer = ReadC4Timer();
        ApplyAimCvars(avgRank);
        EconRoundStart(tBots, ctBots);

        // 1. Per-round aim mix calibrated to human HS% curve
        double roll = _rng.NextDouble();
        string aimMode = roll < avgRank.ProbBodyAim ? "body"
                       : roll < avgRank.ProbBodyAim + avgRank.ProbMixedAim ? "mixed"
                       : "head";
        Server.ExecuteCommand($"bot_aim {aimMode}");

        // 2. Per-round NadeSystem throttle (controls Nades/Rd on stock & custom maps despite TrySpawnInstantGrenade)
        double nRoll = _rng.NextDouble();
        string nadeMode = nRoll < avgRank.ProbNadesOff ? "off"
                        : nRoll < avgRank.ProbNadesOff + avgRank.ProbNadesLess ? "less"
                        : nRoll < avgRank.ProbNadesOff + avgRank.ProbNadesLess + avgRank.ProbNadesNormal ? "normal"
                        : "more";
        Server.ExecuteCommand($"bot_nades {nadeMode}");

        // 3. Per-round UCB1 bandit tactics. The keys are kept so OnRoundEnd rewards exactly these arms.
        _curTRankKey = tInfo.Key;
        _curCtRankKey = ctInfo.Key;
        _curTTactic = PickTactic(map, tInfo.Key ?? tInfo.Avg.Id, "T", TTactics, tInfo.Avg.BanditExploration);
        _curCtTactic = PickTactic(map, ctInfo.Key ?? ctInfo.Avg.Id, "CT", CtTactics, ctInfo.Avg.BanditExploration);
        _funT = RollFunStrat(tBots, tInfo, isCt: false);
        _funCt = RollFunStrat(ctBots, ctInfo, isCt: true);

        // Economy-aware sanity check: never call "Anti_Eco_Long" when CTs themselves are broke, or when Ts are full-buying rich.
        if (_funCt == null && ctBots.Count > 0)
        {
            double ctAvg = ctBots.Average(Money);
            // The T side is judged by what CTs could know, never by its real money.
            bool tFullBuy = _econ.Expected(enemyCt: false) is EnemyBuy.Full or EnemyBuy.Unknown;
            if (_curCtTactic == "Anti_Eco_Long" && (ctAvg < 3400.0 || tFullBuy))
                _curCtTactic = ctAvg < 3400.0 ? "Gamble_Stack" : "Standard_Hold";
            else if (ctAvg < 3200.0 && ctAvg > 900.0 && _curCtTactic == "Standard_Hold" && _rng.NextDouble() < 0.35)
                _curCtTactic = "Gamble_Stack";
        }

        AdoptQueuedOrder(isCt: false);
        AdoptQueuedOrder(isCt: true);
        Server.ExecuteCommand($"bot_defense_rush_chance {DefenseRushChance(_curCtTactic, _funCt)}");

        TeamBuy? tBuy = null, ctBuy = null;
        if (api != null)
        {
            try { api.ClearAllBuyPlans(); }
            catch (Exception ex) { WarnApi("ClearAllBuyPlans", -1, ex); }
            tBuy = ApplyTeam(api, tBots, isCt: false, _curTTactic, _funT, TakeQueuedBuy(isCt: false));
            ctBuy = ApplyTeam(api, ctBots, isCt: true, _curCtTactic, _funCt, TakeQueuedBuy(isCt: true));
            ActivateOrder(isCt: false);
            ActivateOrder(isCt: true);
        }

        SchedulePreRoundComms(tBots, ctBots, tBuy, ctBuy);
        PublishIglState("freeze");
        return HookResult.Continue;
    }

    private static int DefenseRushChance(string tactic, string? fun) => fun != null ? 0 : tactic switch
    {
        "Aggro_Info" => 35,
        "Double_Aggro" => 26,
        "Heavy_Anchor" => 4,
        "Gamble_Stack" => 2,
        "Passive_Retake" or "Anti_Eco_Long" => 0,
        _ => 10
    };

    private HookResult OnRoundFreezeEnd(EventRoundFreezeEnd @event, GameEventInfo info)
    {
        if (!IsEnabled) return HookResult.Continue;
        _roundLiveAt = Server.CurrentTime;
        if (_funT == null && _curTTactic == "Fake_Hit")
            _fakeHitPivotAt = _roundLiveAt + Between(12.0, 18.0);
        Log($"R{_roundNo} map={Server.MapName} T={_funT ?? _curTTactic} CT={_funCt ?? _curCtTactic}");
        Log($"R{_roundNo} enemy economy as observed: {_econ.Describe(enemyCt: false)} | {_econ.Describe(enemyCt: true)}");
        // Configs executed after the round start would otherwise win for the whole round.
        if (_aimCvarRank is { } cvarRank) ApplyAimCvars(cvarRank);

        if (_api == null || _round.Count == 0) return HookResult.Continue;
        // Orders from freeze time: rotations only make sense once players can move.
        ActivateOrder(isCt: false);
        ActivateOrder(isCt: true);
        _monitor?.Kill();
        int gen = _roundGen;
        _monitor = AddTimer(MonitorInterval, () => OnMonitorTick(gen), TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
        StartKnifeSprints();
        return HookResult.Continue;
    }

    private HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        int w = @event.Winner;
        bool hadTClutch = _tClutchActive;
        bool hadCtClutch = _ctClutchActive;
        var roundKills = _round.ToDictionary(kv => kv.Key, kv => kv.Value.KillsThisRound);
        if (IsEnabled)
        {
            EconRoundEnd(@event);
            if (w is 2 or 3) RememberRound(w == 2);
        }
        EndRoundControl();
        if (!IsEnabled) return HookResult.Continue;
        if (_roundNo % 5 == 0)
            Log($"micro stats: crouches={_crouchDips} ad={_adStrafes} jiggles={_jiggles} wide={_wideSwings} fake_plant={_fakePlants} fake_def={_fakeDefuses} fake_rel={_fakeReloads}/{_reloadEvents} trig_disc={_triggerDiscs} smoke_fade={_smokeFades} anti_flash={_antiFlashes} clutches={_clutches} pre_aim={_preAims} sound_alert={_soundAlerts} flash_turn={_flashTurns} arb_preempt={_arbiter.Preemptions} arb_denied={_arbiter.Denials}");
        if (w != 2 && w != 3) return HookResult.Continue;
        bool tWon = w == 2;

        var allBots = GetBots().ToList();
        foreach (var bot in allBots)
        {
            if (!_identities.TryGetValue(bot.Slot, out var id)) continue;
            bool won = (bot.Team == CsTeam.Terrorist) == tWon;
            int rkKills = roundKills.GetValueOrDefault(bot.Slot);
            id.LossStreak = won ? 0 : id.LossStreak + 1;
            id.DryStreak = rkKills > 0 ? 0 : id.DryStreak + 1;
            UpdateBotTilt(id, won, rkKills);
        }

        AnnounceRoundEndReactions(allBots, tWon, hadTClutch, hadCtClutch);

        // A fun strat replaced the picked tactic, so its result says nothing about that arm.
        string map = Server.MapName;
        if (_curTRankKey != null && _funT == null) RecordArm(map, _curTRankKey, "T", _curTTactic, tWon);
        if (_curCtRankKey != null && _funCt == null) RecordArm(map, _curCtRankKey, "CT", _curCtTactic, !tWon);
        _curTRankKey = _curCtRankKey = null;
        if (_roundNo % 5 == 0) SaveState();
        return HookResult.Continue;
    }

    private void UpdateBotTilt(BotIdentity id, bool won, int roundKills)
    {
        var pers = id.Personality;
        RankTier tier = TierOf(RankOf(id).Elo);
        bool stoic = tier == RankTier.Pro || pers.Id is "igl_captain" or "support_defensive";

        if (won && roundKills >= 2) { id.TiltLevel = 0; return; }
        if (won) { id.TiltLevel = Math.Max(0, id.TiltLevel - 1); return; }

        int lossThresh = pers.TiltAfterLosses > 0 ? pers.TiltAfterLosses : (stoic ? 5 : 3);
        bool badStats = (id.MatchDeaths >= 4 && id.MatchKills == 0)
                     || (id.MatchDeaths - id.MatchKills >= 4)
                     || id.DryStreak >= 4;
        int maxTilt = stoic ? 1 : 2;
        if (id.LossStreak >= lossThresh + 2 || (id.LossStreak >= lossThresh && badStats))
            id.TiltLevel = Math.Min(maxTilt, Math.Max(id.TiltLevel, 2));
        else if (id.LossStreak >= lossThresh || badStats)
            id.TiltLevel = Math.Min(maxTilt, Math.Max(id.TiltLevel, 1));
    }

    private HookResult OnPlayerDisconnect(EventPlayerDisconnect @event, GameEventInfo info)
    {
        var p = @event.Userid;
        if (p == null || !p.IsValid) return HookResult.Continue;
        int slot = p.Slot;
        if (_round.Remove(slot, out var st)) ReleaseAll(st);
        _identities.Remove(slot);
        return HookResult.Continue;
    }

    // Single exit for everything that locks or freezes a bot during a round.
    private void EndRoundControl()
    {
        _roundGen++;
        _monitor?.Kill();
        _monitor = null;
        foreach (var st in _round.Values) ReleaseAll(st);
        _round.Clear();
        _arbiter.Clear();
        ClearCombatIntel();
        ClearRoundOrders();
        _smokes.Clear();
        _tDeaths.Clear();
        _roundDamage.Clear();
        _roundLiveAt = 0f;
        _bombPlanted = false;
        _bombPlantedAt = 0f;
        _bombPos = null;
        _lateExecTriggered = false;
        _fakeHitPivotAt = 0f;
        _fakeHitPivoted = false;
        _abortRolled = false;
        _contactCount = 0;
        _contactLastSlot = -1;
        _contactHandled = false;
        _tClutchActive = _ctClutchActive = false;
        _tClutchSlot = _ctClutchSlot = -1;
        _tClutchVs = _ctClutchVs = 0;
        _tClutchSilence = _ctClutchSilence = false;
        _tBackseatUsed = _ctBackseatUsed = false;
        _lastTeamChatT = _lastTeamChatCt = -99f;
        _teamChatCountT = _teamChatCountCt = 0;
        _lastVoiceT = _lastVoiceCt = -99f;
        _cachedUnits = [];
    }

    // ==================================================================
    // Bot identities: rank, role, personality and form for a whole match
    // ==================================================================

    private static IEnumerable<CCSPlayerController> GetBots() =>
        Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && !p.IsHLTV);

    private void AssignIdentities(List<CCSPlayerController> bots)
    {
        // A different bot took over this slot (both checks: hider plugins may rename a bot mid-match).
        foreach (var bot in bots)
        {
            if (!_identities.TryGetValue(bot.Slot, out var id)) continue;
            bool sameUser = id.UserId != null && id.UserId == bot.UserId;
            bool sameName = id.PlayerName.Length > 0 && id.PlayerName == bot.PlayerName;
            bool neverBound = id.UserId == null && id.PlayerName.Length == 0; // humanbots_slot before the bot joined
            if (!sameUser && !sameName && !neverBound) _identities.Remove(bot.Slot);
        }

        var tBots = bots.Where(b => b.Team == CsTeam.Terrorist).ToList();
        var ctBots = bots.Where(b => b.Team == CsTeam.CounterTerrorist).ToList();

        // A newly set stack redraws that side and makes the current sides the new starting sides.
        if (_tStackDirty || _ctStackDirty)
        {
            foreach (var bot in bots)
            {
                bool isCt = bot.Team == CsTeam.CounterTerrorist;
                if (!_identities.TryGetValue(bot.Slot, out var id)) continue;
                if ((isCt ? _ctStackDirty : _tStackDirty) && !id.Pinned) _identities.Remove(bot.Slot);
                else id.OriginCt = isCt;
            }
            _tStackDirty = _ctStackDirty = false;
        }

        AssignTeam(tBots, isCt: false);
        AssignTeam(ctBots, isCt: true);

        foreach (var bot in bots)
        {
            if (!_identities.TryGetValue(bot.Slot, out var id)) continue;
            id.PlayerName = bot.PlayerName;
            id.UserId = bot.UserId;
        }
    }

    private void AssignTeam(List<CCSPlayerController> team, bool isCt)
    {
        var known = team.Where(b => _identities.ContainsKey(b.Slot)).Select(b => _identities[b.Slot]).ToList();
        foreach (var k in known) k.OriginCt ??= isCt;
        var fresh = team.Where(b => !_identities.ContainsKey(b.Slot)).ToList();
        if (fresh.Count == 0) return;

        // Replacements join the stack their new teammates started in, not the one of the current side.
        int fromCt = known.Count(k => k.OriginCt == true);
        int fromT = known.Count - fromCt;
        bool originCt = fromCt == fromT ? isCt : fromCt > fromT;

        // 1. Rank: take the stack entries that nobody on the team holds yet.
        var stack = originCt ? _teamCtRanks : _teamTRanks;
        var freeRanks = new List<string>();
        if (stack is { Length: > 0 })
        {
            for (int i = 0; i < Math.Max(team.Count, stack.Length); i++) freeRanks.Add(stack[i % stack.Length]);
            foreach (var k in known.Where(k => !k.Pinned && k.RankOverride != null)) freeRanks.Remove(k.RankOverride!);
        }
        var draft = new List<(CCSPlayerController Bot, string? Rank, RankSpec Spec)>();
        for (int i = 0; i < fresh.Count; i++)
        {
            string? rank = stack is { Length: > 0 }
                ? (i < freeRanks.Count ? freeRanks[i] : stack[_rng.Next(stack.Length)])
                : null;
            draft.Add((fresh[i], rank, rank != null ? Ranks[rank] : _defaultRank ?? Ranks["p15k"]));
        }

        // 2. Role: independent of the stack index; stronger players get awper/entry a bit more often.
        var roles = DealRoles(draft.Select(d => d.Spec.Elo).ToList(), known.Select(k => k.Role));

        // 3. Personality: weighted by rank, limited by maxPerTeam and the team ego cap.
        var elos = known.Select(k => RankOf(k).Elo).Concat(draft.Select(d => d.Spec.Elo)).ToList();
        bool mixed = known.Select(k => RankOf(k).Id).Concat(draft.Select(d => d.Spec.Id)).Distinct().Count() > 1;
        int egoCap = mixed ? 1 : TierOf((int)elos.Average()) switch
        {
            RankTier.Low => 2,
            RankTier.Pro => 0,
            _ => 1
        };
        var taken = known.Select(k => k.Personality).ToList();
        for (int i = 0; i < draft.Count; i++)
        {
            var (bot, rank, spec) = draft[i];
            var pers = PickPersonality(roles[i], spec.Elo, taken, egoCap);
            taken.Add(pers);
            var id = new BotIdentity { Personality = pers, Role = roles[i], RankOverride = rank, FormDelta = NextForm(), OriginCt = originCt };
            _identities[bot.Slot] = id;
            Log($"Assigned {bot.Team} slot={bot.Slot} ({bot.PlayerName}) -> rank={spec.Id} role={id.Role} char={pers.Id} ({pers.Name}/{pers.Style}) form={id.FormDelta:+0.0%;-0.0%;0%}");
        }
    }

    // Returns one role per entry of elos.
    private string[] DealRoles(List<int> elos, IEnumerable<string> usedRoles)
    {
        int n = elos.Count;
        var used = usedRoles.ToList();
        var deal = new List<string>();
        while (deal.Count < n)
        {
            // One lap deals every core role the team is missing; small teams fill entry/awper/rifler first.
            deal.AddRange(CoreRoles.Where(role => !used.Remove(role)).ToList()
                .OrderBy(role => role is "entry" or "awper" or "rifler" ? 0 : 1)
                .ThenBy(_ => _rng.Next())
                .Take(n - deal.Count));
        }
        // Star roles pick their player first.
        deal = deal.OrderBy(role => role is "awper" ? 0 : role is "entry" ? 1 : 2).ToList();

        int min = elos.Min(), span = Math.Max(1, elos.Max() - min);
        var result = new string[n];
        var free = Enumerable.Range(0, n).ToList();
        foreach (var role in deal)
        {
            bool star = role is "awper" or "entry";
            double Weight(int i) => star ? 1.0 + 1.5 * (elos[i] - min) / span : 1.0;
            double r = _rng.NextDouble() * free.Sum(Weight);
            int pick = free[^1];
            foreach (int i in free)
            {
                r -= Weight(i);
                if (r <= 0) { pick = i; break; }
            }
            free.Remove(pick);
            // Half of all low-rank teams have no dedicated AWPer.
            result[pick] = role == "awper" && elos[pick] < 9000 && _rng.NextDouble() < 0.5 ? "rifler" : role;
        }
        return result;
    }

    private PersonalitySpec PickPersonality(string role, int elo, List<PersonalitySpec> taken, int egoCap)
    {
        int egos = taken.Count(p => p.IsEgo);
        bool Fits(PersonalitySpec p) =>
            p.WeightForElo(elo) > 0
            && (p.MaxPerTeam <= 0 || taken.Count(t => t.Id == p.Id) < p.MaxPerTeam)
            && (!p.IsEgo || egos < egoCap);
        bool HasRole(PersonalitySpec p, string r) => p.Role.Equals(r, StringComparison.OrdinalIgnoreCase);

        var pool = _personalities.Where(p => HasRole(p, role) && Fits(p)).ToList();
        if (pool.Count == 0) pool = _personalities.Where(p => HasRole(p, "rifler") && Fits(p)).ToList();
        if (pool.Count == 0) pool = _personalities.Where(Fits).ToList();
        if (pool.Count == 0) pool = _personalities.Where(p => !p.IsEgo).ToList();
        return WeightedPick(pool.Count > 0 ? pool : _personalities, elo);
    }

    private PersonalitySpec WeightedPick(List<PersonalitySpec> pool, int elo)
    {
        double total = pool.Sum(p => Math.Max(0.0, p.WeightForElo(elo)));
        if (total <= 0) return pool[_rng.Next(pool.Count)];
        double r = _rng.NextDouble() * total;
        foreach (var p in pool)
        {
            r -= Math.Max(0.0, p.WeightForElo(elo));
            if (r <= 0) return p;
        }
        return pool[^1];
    }

    private float NextForm() => (float)((_rng.NextDouble() - 0.5) * 0.14); // -7% to +7% match form

    private RankSpec RankOf(BotIdentity id) =>
        id.RankOverride != null && Ranks.TryGetValue(id.RankOverride, out var r) ? r : _defaultRank ?? Ranks["p15k"];

    private RankSpec GetBotRank(CCSPlayerController bot) =>
        _identities.TryGetValue(bot.Slot, out var id) ? RankOf(id) : _defaultRank ?? Ranks["p15k"];

    private static RankSpec ClosestRankByElo(int elo) => Ranks.Values.OrderBy(r => Math.Abs(r.Elo - elo)).First();

    private TeamInfo DescribeTeam(List<CCSPlayerController> team)
    {
        if (team.Count == 0) return new TeamInfo(_defaultRank ?? Ranks["p15k"], false, null);
        var ranks = team.Select(GetBotRank).ToList();
        if (ranks.All(r => r.Id == ranks[0].Id)) return new TeamInfo(ranks[0], false, ranks[0].Id);
        int elo = (int)ranks.Average(r => r.Elo);
        return new TeamInfo(ClosestRankByElo(elo), true, $"mixed_{(int)Math.Round(elo / 5000.0) * 5}k");
    }

    // ==================================================================
    // Fun strats
    // ==================================================================

    private string? RollFunStrat(List<CCSPlayerController> team, TeamInfo info, bool isCt)
    {
        if (team.Count < 3) return null;
        double chance = info.Mixed ? 0.05 : TierOf(info.Avg.Elo) switch
        {
            RankTier.Low => 0.08,
            RankTier.Mid => 0.05,
            RankTier.High => 0.02,
            _ => 0.0
        };
        if (_rng.NextDouble() >= chance) return null;
        if (isCt) return "Fun_CT_4Stack";

        double avgMoney = team.Average(Money);
        var options = new List<string> { "Fun_Tour_De_Map" };
        if (avgMoney >= 1400) options.Add("Fun_Deagle_Mid");
        if (avgMoney >= 3000) options.Add("Fun_P90_Rush");
        return options[_rng.Next(options.Count)];
    }

    private static (float Agg, float Tw, double SmokePush) FunMods(string? fun) => fun switch
    {
        "Fun_P90_Rush" => (18f, 8f, 0.45),
        "Fun_Deagle_Mid" => (10f, 0f, 0.15),
        "Fun_Tour_De_Map" => (-8f, 15f, 0.0),
        "Fun_CT_4Stack" => (-4f, 15f, -0.10),
        _ => (0f, 0f, 0.0)
    };

    private static string FunCall(string fun) => fun switch
    {
        "Fun_P90_Rush" => "P90 rush, don't stop, don't think",
        "Fun_Deagle_Mid" => "deagles only, all mid",
        "Fun_Tour_De_Map" => "tour de map, everyone stick together",
        _ => "4 stack this one, trust me"
    };

    // ==================================================================
    // Team setup: profile, economy and buy plans
    // ==================================================================

    private static int Money(CCSPlayerController bot) => bot.InGameMoneyServices?.Account ?? 800;

    private TeamBuy? ApplyTeam(IBotControllerApi api, List<CCSPlayerController> team, bool isCt, string tactic, string? fun, BuyOverride buyOverride)
    {
        if (team.Count == 0) return null;

        var loadouts = team.ToDictionary(b => b.Slot, ReadLoadout);
        var buy = MakeTeamBuy(team, loadouts, isCt, fun, buyOverride);
        if (!buy.IsPistol && !buy.ShouldEco && fun is not ("Fun_P90_Rush" or "Fun_Deagle_Mid"))
            ShareRifles(team, loadouts, buy);

        // Hero AK macro play: on T eco rounds (Mid+), one rich star/rifler buys AK + Kevlar while teammates play pistols/trade.
        if (!isCt && buy.ShouldEco && !buy.IsPistol && fun == null && buyOverride == BuyOverride.Auto)
        {
            double heroChance = _tTier switch { RankTier.Low => 0.0, RankTier.Mid => 0.42, _ => 0.65 };
            if (_rng.NextDouble() < heroChance)
            {
                var candidate = team
                    .Where(b => Money(b) >= 3350 && loadouts[b.Slot].Primary == null && _identities.TryGetValue(b.Slot, out _))
                    .OrderByDescending(b => _identities[b.Slot].Personality.Role is "entry" or "rifler" ? 1 : 0)
                    .ThenByDescending(Money)
                    .FirstOrDefault();
                if (candidate != null) buy.HeroSlot = candidate.Slot;
            }
        }

        var roles = PickTacticRoles(team, isCt, tactic, fun);

        foreach (var bot in team)
        {
            if (!_identities.TryGetValue(bot.Slot, out var id)) continue;
            var rk = RankOf(id);
            var pers = id.Personality;
            bool tilted = id.TiltLevel >= 1 || (pers.TiltAfterLosses > 0 && id.LossStreak >= pers.TiltAfterLosses);
            bool heavyTilt = id.TiltLevel >= 2;

            // Small per-round variance around the bot's consistent match character + daily form
            float roundNoise = (float)((_rng.NextDouble() - 0.5) * 6.0);
            float formSkill = rk.Skill * id.FormDelta;
            float formReact = -rk.ReactionTime * id.FormDelta;

            // CTs hold pre-aimed angles slightly faster and less recklessly than Ts
            float sideBaseAgg = isCt ? Math.Clamp(rk.BaseAggression * 0.65f, 26f, 60f) : rk.BaseAggression;
            float ctHoldReactMul = isCt ? 0.85f : 1.0f;

            // Dynamic tilt pushes bots into impatient aggression and lower teamwork.
            float tiltAgg = heavyTilt ? 14f : (tilted ? 6f : 0f);
            float tiltTw = heavyTilt ? -18f : (tilted ? -8f : 0f);
            bool isLurk = bot.Slot == roles.Lurker;
            var st = new BotRoundState
            {
                Slot = bot.Slot,
                IsCt = isCt,
                Rank = rk,
                Pers = pers,
                RawAgg = sideBaseAgg + pers.AggressionDelta + tiltAgg + roundNoise,
                RawTw = rk.BaseTeamwork + pers.TeamworkDelta + tiltTw,
                TiltSmokePush = heavyTilt ? 0.16 : (tilted ? 0.06 : 0.0),
                BaseFocus = Math.Max(0.5f, rk.AimFocusInitial * pers.FocusScale * (1.0f - id.FormDelta)),
                IsDecoy = roles.Decoys.Contains(bot.Slot),
                IsLurkSplit = isLurk,
                Stubborn = isLurk,
                StrafeDir = _rng.Next(2) == 0 ? 1f : -1f
            };
            ApplyTacticToState(st, tactic, fun, roles.Aggressors.Contains(bot.Slot));

            var patch = new BotProfilePatch
            {
                Fields = BotProfileFields.Skill | BotProfileFields.ReactionTime | BotProfileFields.AttackDelay
                       | BotProfileFields.AimFocusInitial | BotProfileFields.AimFocusDecay
                       | BotProfileFields.AimFocusOffsetScale | BotProfileFields.AimFocusInterval
                       | BotProfileFields.LookStiffNormal | BotProfileFields.LookDampNormal
                       | BotProfileFields.LookStiffAtk | BotProfileFields.LookDampAtk
                       | BotProfileFields.Aggression | BotProfileFields.Teamwork,
                Skill = Math.Clamp(rk.Skill + pers.SkillDelta + formSkill + roundNoise * 0.5f, 5f, 100f),
                ReactionTime = Math.Max(0.01f, (rk.ReactionTime + pers.ReactionDelta + formReact) * ctHoldReactMul),
                AttackDelay = Math.Max(0.0f, (rk.AttackDelay + pers.ReactionDelta * 0.5f) * ctHoldReactMul),
                AimFocusInitial = st.BaseFocus,
                AimFocusDecay = rk.AimFocusDecay,
                AimFocusOffsetScale = rk.AimFocusOffsetScale,
                AimFocusInterval = rk.AimFocusInterval,
                LookStiffNormal = rk.LookStiffNormal,
                LookDampNormal = rk.LookDampNormal,
                LookStiffAtk = rk.LookStiffAtk,
                LookDampAtk = rk.LookDampAtk,
                Aggression = st.BaseAgg,
                Teamwork = st.BaseTw,
            };
            if (ApplyBotProfile(api, bot.Slot, in patch, "round start")) ConfirmProfileOnce(api, bot, in patch, isCt);

            _round[bot.Slot] = st;

            bool brokeEco = false;
            var plan = BuildBuyPlan(rk, pers, Money(bot), loadouts[bot.Slot], buy, buy.GotDrop.Contains(bot.Slot), buy.HeroSlot == bot.Slot, tilted, out brokeEco);
            if (brokeEco) buy.EcoBreakers.Add(bot.Slot);
            ScheduleBuyPlan(api, bot, plan);
        }
        return buy;
    }

    private TeamBuy MakeTeamBuy(List<CCSPlayerController> team, Dictionary<int, Loadout> loadouts, bool isCt, string? fun, BuyOverride buyOverride)
    {
        double avgMoney = team.Average(Money);
        bool isPistol = avgMoney <= 900 && loadouts.Values.All(l => l.Primary == null);
        double ecoThresh = isCt ? 3550.0 : 3400.0;
        // A saved gun counts like the money it would cost, otherwise survivors drag the team into an eco.
        double avgWorth = team.Average(b => Money(b) + (loadouts[b.Slot].Primary is { } gun ? Math.Min(WeaponCost(gun), 2900) : 0));
        return new TeamBuy
        {
            IsCt = isCt,
            IsPistol = isPistol,
            ShouldEco = !isPistol && buyOverride switch
            {
                BuyOverride.Eco or BuyOverride.Save => true,
                BuyOverride.Force or BuyOverride.Full => false,
                _ => avgWorth < ecoThresh
            },
            Fun = buyOverride == BuyOverride.Auto ? fun : null,
            Override = buyOverride,
            AwpTaken = loadouts.Values.Any(l => l.Primary == "awp"),
            Kits = loadouts.Values.Count(l => l.Defuser)
        };
    }

    // Special macro roles: Fake_Hit (decoys), Lurk_Split (solo lurker) and Double_Aggro (2 pushers).
    private TacticRoles PickTacticRoles(List<CCSPlayerController> team, bool isCt, string tactic, string? fun)
    {
        var roles = new TacticRoles(new HashSet<int>(), -1, new HashSet<int>());
        if (fun != null || team.Count < 3) return roles;
        var known = team.Where(b => _identities.ContainsKey(b.Slot)).ToList();
        if (!isCt && tactic == "Fake_Hit")
        {
            int decoys = team.Count >= 5 ? 2 : 1;
            foreach (var d in known.OrderByDescending(b => _identities[b.Slot].Personality.AggressionDelta).Take(decoys)) roles.Decoys.Add(d.Slot);
        }
        else if (!isCt && tactic == "Lurk_Split")
        {
            var lurker = known.OrderBy(b => _identities[b.Slot].Personality.Role == "lurker" ? 0 : 1)
                .ThenBy(b => _identities[b.Slot].Personality.TeamworkDelta)
                .FirstOrDefault();
            if (lurker != null) roles = roles with { Lurker = lurker.Slot };
        }
        else if (isCt && tactic == "Double_Aggro")
        {
            foreach (var p in known.Where(b => !_identities[b.Slot].Personality.IgnoresTeamCalls)
                .OrderByDescending(b => _identities[b.Slot].Personality.AggressionDelta).Take(2)) roles.Aggressors.Add(p.Slot);
        }
        return roles;
    }

    private static (float Agg, float Tw, double SmokePush) TacticMods(string tactic) => tactic switch
    {
        "Aggro_Rush" => (16f, 8f, 0.20),
        "Fast_Exec" => (14f, 14f, 0.0),
        "Aggro_Info" => (16f, 0f, 0.0),
        "Split_Mid" => (4f, 14f, 0.0),
        "Slow_Contact" => (-10f, -6f, -0.18),
        "Passive_Retake" => (-10f, 14f, 0.0),
        "Heavy_Anchor" => (-12f, 14f, 0.0),
        "Late_Exec" => (-14f, 12f, 0.0),
        "Anti_Eco_Long" => (-16f, 12f, -0.18),
        "Gamble_Stack" => (-6f, 20f, 0.0),
        _ => (0f, 0f, 0.0)
    };

    // Per-player shifts for structured team plays
    private static (float Agg, float Tw) TacticRoleMods(string tactic, BotRoundState st, bool aggressor) => tactic switch
    {
        "Fake_Hit" => st.IsDecoy ? (18f, -10f) : (-12f, 14f),
        "Lurk_Split" => st.IsLurkSplit ? (-18f, -22f) : (10f, 14f),
        "Double_Aggro" => aggressor ? (20f, 16f) : (-10f, 10f),
        _ => (0f, 0f)
    };

    // Selfish / SoloQ Hero bots ignore team tactic calls and play their own game!
    private static void ApplyTacticToState(BotRoundState st, string tactic, string? fun, bool aggressor)
    {
        var mods = st.Pers.IgnoresTeamCalls ? (Agg: 0f, Tw: 0f, SmokePush: 0.0) : fun != null ? FunMods(fun) : TacticMods(tactic);
        var role = st.Pers.IgnoresTeamCalls || fun != null ? (Agg: 0f, Tw: 0f) : TacticRoleMods(tactic, st, aggressor);
        st.BaseAgg = Math.Max(8f, SoftCap(st.RawAgg + mods.Agg + role.Agg));
        st.BaseTw = Math.Clamp(st.RawTw + mods.Tw + role.Tw, 5f, 100f);
        st.FunSmokePush = mods.SmokePush + st.TiltSmokePush;
    }

    // Values above 85 are compressed so rank + personality + tactic still differ instead of all hitting 100.
    private static float SoftCap(float v) => v <= 85f ? v : Math.Min(100f, 85f + (v - 85f) * 0.4f);

    private void ScheduleBuyPlan(IBotControllerApi api, CCSPlayerController bot, string? plan)
    {
        int slot = bot.Slot;
        int gen = _roundGen;
        var userId = bot.UserId;
        int seq = _buyPlanSeq[slot] = _buyPlanSeq.GetValueOrDefault(slot) + 1;

        void Send(IBotControllerApi a)
        {
            try
            {
                if (plan == null) a.SetBuySkip(slot);
                else a.SetBuyPlan(slot, plan);
            }
            catch (Exception ex) { WarnApi(plan == null ? "SetBuySkip" : "SetBuyPlan", slot, ex); }
        }

        Send(api);
        // Sent again after BotBuy's own round-start handler had its turn.
        AddTimer(0.25f, () =>
        {
            if (gen != _roundGen || seq != _buyPlanSeq.GetValueOrDefault(slot) || !IsEnabled || _api == null) return; // a newer plan won
            var b = Utilities.GetPlayerFromSlot(slot);
            if (b == null || !b.IsValid || !b.IsBot || b.UserId != userId || !b.PawnIsAlive) return;
            Send(_api);
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    private static Loadout ReadLoadout(CCSPlayerController bot)
    {
        var none = new Loadout(null, -1, -1, 0, false, false);
        try
        {
            var pawn = bot.PlayerPawn.Value;
            if (pawn == null || !pawn.IsValid) return none;

            string? primary = null;
            int primaryDef = -1, secondaryDef = -1;
            var weapons = pawn.WeaponServices?.MyWeapons;
            if (weapons != null)
            {
                foreach (var handle in weapons)
                {
                    var weapon = handle.Value;
                    if (weapon == null || !weapon.IsValid) continue;
                    string name = ShortName(weapon.DesignerName);
                    if (Rifles.Contains(name) || OtherPrimaries.Contains(name))
                    {
                        primary = name;
                        primaryDef = weapon.AttributeManager.Item.ItemDefinitionIndex;
                    }
                    else if (Pistols.Contains(name)) secondaryDef = weapon.AttributeManager.Item.ItemDefinitionIndex;
                }
            }

            bool helmet = false, defuser = false;
            if (pawn.ItemServices is { } services && services.Handle != nint.Zero)
            {
                var items = new CCSPlayer_ItemServices(services.Handle);
                helmet = items.HasHelmet;
                defuser = items.HasDefuser;
            }
            return new Loadout(primary, primaryDef, secondaryDef, pawn.ArmorValue, helmet, defuser);
        }
        catch (Exception ex)
        {
            Log($"WARNING could not read inventory of slot {bot.Slot}: {ex.Message}");
            return none;
        }
    }

    private static string ShortName(string designerName) =>
        designerName.StartsWith("weapon_", StringComparison.Ordinal) ? designerName["weapon_".Length..] : designerName;

    // Virtual weapon drop: a rich teammate pays the rifle of a broke one before buy plans are built.
    private void ShareRifles(List<CCSPlayerController> team, Dictionary<int, Loadout> loadouts, TeamBuy buy)
    {
        int cost = buy.IsCt ? 2900 : 2700;
        bool HasRifle(CCSPlayerController b) => loadouts[b.Slot].Primary is { } gun && Rifles.Contains(gun);
        // The donor must keep a rifle: already holding one, or still able to pay rifle + kevlar afterwards.
        bool CanDonate(CCSPlayerController b) => Money(b) >= 5200 && (HasRifle(b) || Money(b) - cost >= cost + 650);

        var donors = new Queue<CCSPlayerController>(team.Where(CanDonate).OrderByDescending(Money)
            .Where(b => _identities.TryGetValue(b.Slot, out var id) && _rng.NextDouble() < id.Personality.DropBias));
        foreach (var broke in team.Where(b => Money(b) < 2400 && !HasRifle(b)).OrderBy(Money).ToList())
        {
            if (donors.Count == 0) return;
            var donor = donors.Dequeue();
            var from = donor.InGameMoneyServices;
            var to = broke.InGameMoneyServices;
            if (from == null || to == null) continue;

            from.Account = Math.Max(0, from.Account - cost);
            to.Account = Math.Min(16000, to.Account + cost);
            NotifyMoneyChanged(donor);
            NotifyMoneyChanged(broke);
            buy.GotDrop.Add(broke.Slot);
            TeamChat(donor, Pick(
                $"dropped you {(buy.IsCt ? "an M4" : "an AK")}, {broke.PlayerName}",
                $"{broke.PlayerName} got you {(buy.IsCt ? "an M4" : "an AK")}",
                $"here's {(buy.IsCt ? "an M4" : "an AK")} {broke.PlayerName}"), ChatPriority.High);
            int gen = _roundGen;
            var receiver = broke;
            AddTimer(0.95f, () =>
            {
                if (gen == _roundGen && receiver.IsValid)
                    TeamChat(receiver, Pick("ty", "thanks", "ty bro", "appreciated"), ChatPriority.Normal, cue: VoiceCue.Thanks);
            }, TimerFlags.STOP_ON_MAPCHANGE);
        }
    }

    private static void NotifyMoneyChanged(CCSPlayerController bot)
    {
        // Only refreshes the scoreboard/HUD; the account itself is already changed.
        try { Utilities.SetStateChanged(bot, "CCSPlayerController", "m_pInGameMoneyServices"); }
        catch (Exception ex) { Log($"WARNING money HUD update failed: {ex.Message}"); }
    }

    // Returns the buy aliases for this bot, or null when it should not buy anything.
    private string? BuildBuyPlan(RankSpec rk, PersonalitySpec pers, int money, Loadout have, TeamBuy team, bool gotDrop, bool isHeroAk, bool tilted, out bool brokeEco)
    {
        brokeEco = false;
        var items = new List<string>();
        int budget = money;
        bool isCt = team.IsCt;
        string? Plan() => items.Count > 0 ? string.Join(" ", items) : null;

        if (team.IsPistol)
        {
            if (rk.Skill >= 65f && pers.PrefersKits && isCt && budget >= 700) { items.Add("defuser"); items.Add("smokegrenade"); team.Kits++; }
            else if (rk.Skill < 55f && pers.Style == "aggressive" && _rng.NextDouble() < 0.35 && budget >= 700) items.Add("deagle");
            else if (budget >= 650 && have.Armor < 50) items.Add("vest");
            return Plan();
        }

        bool keepsRifle = have.Primary != null && Rifles.Contains(have.Primary);
        if (team.Override == BuyOverride.Save && !pers.IgnoresTeamCalls) return null;

        if (team.Fun is "Fun_P90_Rush" or "Fun_Deagle_Mid" && !pers.IgnoresTeamCalls && !keepsRifle)
        {
            string[] fun = team.Fun == "Fun_P90_Rush" ? ["p90", "mac10", "deagle"] : ["deagle"];
            BuyForced(items, ref budget, fun, have, isCt);
            return Plan();
        }

        // Hero AK on team eco: one player buys AK + Kevlar while teammates eco & play for trades.
        if (isHeroAk && !isCt && !keepsRifle && budget >= 3350)
        {
            items.Add("ak47");
            budget -= 2700;
            AddArmor(items, ref budget, have, wantHelmet: false);
            return Plan();
        }

        double effEcoDisc = Math.Clamp(rk.EcoDiscipline + pers.EcoDisciplineDelta - (tilted ? 0.30 : 0.0), 0.15, 0.99);
        if (team.Override == BuyOverride.Eco && !pers.IgnoresTeamCalls) effEcoDisc = Math.Max(effEcoDisc, 0.95); // called by a human or the IGL
        if (team.ShouldEco)
        {
            // Whoever saved a gun only protects it.
            if (have.Primary != null)
            {
                if (keepsRifle) AddArmor(items, ref budget, have, wantHelmet: false);
                return Plan();
            }
            if (_rng.NextDouble() < effEcoDisc)
            {
                if (budget >= 2400 && !pers.PrefersAwp) items.Add("p250");
                return Plan();
            }
            // Individual eco break (ego player, wildcard or low-elo force buy)
            brokeEco = true;
            var force = pers.ForcePrefFor(isCt);
            if (force.Length > 0)
            {
                BuyForced(items, ref budget, force, have, isCt);
                return Plan();
            }
            if (budget >= 3000 && pers.PrefersSmgs && rk.Skill < 65f) return "vest p90";
            if (isCt && budget >= 1900) return "vest mp9";
            if (!isCt && budget >= 1700) return "vest mac10";
            return budget >= 700 ? "deagle" : null;
        }

        // Realistic CS2 armor economy: CTs buy Kevlar only (650$) when they expect AKs and budget < 4600$ (saves 350$ for M4/AUG!)
        bool wantHelmet = WantsHelmet(rk, budget, isCt);

        if (!keepsRifle)
        {
            string? picked = PickPrimary(rk, pers, budget, have, team, gotDrop);
            if (picked != null)
            {
                items.Add(picked);
                budget -= WeaponCost(picked);
                if (picked == "awp") team.AwpTaken = true;
            }
        }
        AddArmor(items, ref budget, have, wantHelmet);

        // Realistic CT defuse kits: max 2-3 per team (support/anchors prioritize)
        int maxKits = rk.Skill >= 75f ? 3 : 2;
        double kitChance = pers.PrefersKits ? Math.Min(0.98, rk.DefuseKitProb + 0.25) : rk.DefuseKitProb * 0.6;
        if (isCt && !have.Defuser && budget >= 400 && team.Kits < maxKits && _rng.NextDouble() < kitChance)
        {
            items.Add("defuser");
            team.Kits++;
        }
        return Plan();
    }

    // Full-buy primary. Kevlar is reserved first, except for the AWP and for a dropped rifle.
    private string? PickPrimary(RankSpec rk, PersonalitySpec pers, int budget, Loadout have, TeamBuy team, bool gotDrop)
    {
        bool isCt = team.IsCt;
        if (gotDrop) return isCt ? "m4a1_silencer" : "ak47";
        int reserve = have.Armor >= 50 ? 0 : 650;
        var prefs = isCt ? pers.CtWeaponPref : pers.TWeaponPref;

        // One roll decides about the AWP; a failed roll also removes it from the preference list.
        // $4750 is enough: a glass-cannon AWP is a normal buy, armor follows from what is left.
        bool wantsAwp = pers.PrefersAwp || prefs.Contains("awp", StringComparer.OrdinalIgnoreCase);
        if (wantsAwp && !team.AwpTaken && budget >= WeaponCost("awp") && _rng.NextDouble() < rk.AwpProb) return "awp";

        // A saved SMG/shotgun/scout is only replaced by a real rifle.
        bool upgradeOnly = have.Primary != null;
        foreach (var raw in prefs)
        {
            var w = raw.ToLowerInvariant();
            if (w == "awp" || !CanBuy(w, isCt)) continue;
            if (w == "p90" && rk.Skill >= 72f) continue; // High ranks rarely buy P90 on full buys
            if (upgradeOnly && !Rifles.Contains(w)) continue;
            if (budget >= WeaponCost(w) + reserve) return w;
        }

        string[] fallback = isCt ? ["m4a1_silencer", "famas", "mp9", "p250"] : ["ak47", "galilar", "mac10", "p250"];
        foreach (var w in fallback)
        {
            if (upgradeOnly && !Rifles.Contains(w)) continue;
            if (budget >= WeaponCost(w) + reserve) return w;
        }
        return null;
    }

    // Force buy: first preference that still leaves kevlar money, otherwise the first affordable one.
    private static void BuyForced(List<string> items, ref int budget, string[] prefs, Loadout have, bool isCt)
    {
        int money = budget;
        int reserve = have.Armor >= 50 ? 0 : 650;
        var usable = prefs.Select(p => p.ToLowerInvariant()).Where(p => CanBuy(p, isCt)).ToList();
        string? picked = usable.FirstOrDefault(p => money >= WeaponCost(p) + reserve) ?? usable.FirstOrDefault(p => money >= WeaponCost(p));
        if (picked == null) return;
        items.Add(picked);
        budget -= WeaponCost(picked);
        AddArmor(items, ref budget, have, wantHelmet: false);
    }

    private static void AddArmor(List<string> items, ref int budget, Loadout have, bool wantHelmet)
    {
        bool worn = have.Armor < 50;
        if (wantHelmet && !have.Helmet)
        {
            // Helmet alone costs $350 on top of undamaged kevlar.
            int cost = have.Armor >= 100 ? 350 : 1000;
            if (budget >= cost && (worn || cost == 350)) { items.Add("vesthelm"); budget -= cost; return; }
        }
        if (worn && budget >= 650) { items.Add("vest"); budget -= 650; }
    }

    private static bool CanBuy(string w, bool isCt) => isCt ? !TOnlyWeapons.Contains(w) : !CtOnlyWeapons.Contains(w);

    // Must cover every weapon in Rifles, OtherPrimaries and Pistols.
    private static int WeaponCost(string w) => w switch
    {
        // Rifles and snipers
        "awp" => 4750, "scar20" => 5000, "g3sg1" => 5000, "aug" => 3300, "sg556" => 3000,
        "m4a1" => 3000, "m4a1_silencer" => 2900, "ak47" => 2700, "famas" => 2050, "galilar" => 1800, "ssg08" => 1700,
        // SMGs
        "p90" => 2350, "mp7" => 1500, "mp5sd" => 1500, "bizon" => 1400, "mp9" => 1250, "ump45" => 1200, "mac10" => 1050,
        // Shotguns and machine guns
        "xm1014" => 2000, "mag7" => 1300, "sawedoff" => 1100, "nova" => 1050, "m249" => 5200, "negev" => 1700,
        // Pistols
        "deagle" => 700, "revolver" => 600, "cz75a" => 500, "tec9" => 500, "fiveseven" => 500,
        "p250" => 300, "elite" => 300, "glock" => 200, "hkp2000" => 200, "usp_silencer" => 200,
        _ => 2900
    };

    // ==================================================================
    // Bot profile access
    // ==================================================================

    private static BotProfilePatch ToEngineScale(in BotProfilePatch patch)
    {
        var p = patch;
        p.Skill = Math.Clamp(p.Skill / 100f, 0.01f, 1.0f);
        p.Aggression = Math.Clamp(p.Aggression / 100f, 0.01f, 1.0f);
        p.Teamwork = Math.Clamp(p.Teamwork / 100f, 0.01f, 1.0f);
        p.AimFocusDecay = Math.Clamp(p.AimFocusDecay, 0.01f, 0.99f);
        p.AimFocusOffsetScale = Math.Clamp(p.AimFocusOffsetScale, 0.01f, 0.95f);
        return p;
    }

    // The only place that calls SetBotProfile. BotController rejects the whole patch if a single
    // field is out of range, so a false result means nothing at all was applied.
    private bool ApplyBotProfile(IBotControllerApi api, int slot, in BotProfilePatch patch, string context)
    {
        var scaled = ToEngineScale(in patch);
        string error = "returned false";
        try
        {
            if (api.SetBotProfile(slot, in scaled)) return true;
        }
        catch (Exception ex) { error = ex.Message; }

        long now = Environment.TickCount64;
        if (now < _nextProfileWarnMs) { _suppressedProfileWarns++; return false; }
        string more = _suppressedProfileWarns > 0 ? $" (+{_suppressedProfileWarns} more since the last warning)" : "";
        Log($"WARNING SetBotProfile failed: slot={slot} context='{context}' fields={scaled.Fields}: {error}{more}");
        _suppressedProfileWarns = 0;
        _nextProfileWarnMs = now + 15000;
        return false;
    }

    private void ConfirmProfileOnce(IBotControllerApi api, CCSPlayerController bot, in BotProfilePatch patch, bool isCt)
    {
        if (isCt ? _readbackCt : _readbackT) return;
        if (isCt) _readbackCt = true; else _readbackT = true;

        string side = isCt ? "CT" : "T";
        try
        {
            if (!api.GetBotProfile(bot.Slot, out var got))
            {
                Log($"WARNING profile readback {side} slot={bot.Slot}: GetBotProfile returned false");
                return;
            }
            var want = ToEngineScale(in patch);
            bool ok = Math.Abs(got.Skill - want.Skill) < 0.005f
                   && Math.Abs(got.Aggression - want.Aggression) < 0.005f
                   && Math.Abs(got.Teamwork - want.Teamwork) < 0.005f
                   && Math.Abs(got.ReactionTime - want.ReactionTime) < 0.005f;
            Log($"Profile readback {side} slot={bot.Slot} ({bot.PlayerName}) {(ok ? "OK" : "MISMATCH")}: "
                + FormattableString.Invariant($"skill={got.Skill:0.00}/{want.Skill:0.00} agg={got.Aggression:0.00}/{want.Aggression:0.00} tw={got.Teamwork:0.00}/{want.Teamwork:0.00} react={got.ReactionTime:0.000}/{want.ReactionTime:0.000} (got/want)"));
        }
        catch (Exception ex) { Log($"WARNING profile readback {side} slot={bot.Slot} failed: {ex.Message}"); }
    }

    // Combines the round's base profile with all active mid-round reactions.
    private void RefreshProfile(BotRoundState st, string context)
    {
        if (_api == null) return;
        float now = Server.CurrentTime;
        float agg = st.BaseAgg + st.TimingAgg + st.PlantAgg + st.ClutchAgg + st.OrderAgg
                  - (now < st.AbortUntil ? 25f : 0f)
                  + (now < st.RepositionUntil ? 14f : 0f);
        float tw = st.BaseTw + st.TimingTw + st.PlantTw + st.ClutchTw + st.OrderTw;
        if (now < st.RotateUntil) { agg = 82f; tw = 95f; }
        if (st.Stubborn) tw = 8f;

        var fields = BotProfileFields.Teamwork | BotProfileFields.Aggression;
        float focus = st.BaseFocus;
        // Slight focus tightening in clutches for composed players and after hearing somebody.
        bool clutchFocus = st.ClutchActive && st.Tier != RankTier.Low;
        bool alert = now < st.AlertUntil;
        if (clutchFocus) focus *= (float)Math.Clamp(1.0 - 0.12 * st.Pers.ClutchScale, 0.75, 1.0);
        if (alert) focus *= st.Tier switch { RankTier.Low => 0.95f, RankTier.Mid => 0.90f, _ => 0.86f };
        if (clutchFocus || alert || st.FocusChanged)
        {
            fields |= BotProfileFields.AimFocusInitial;
            focus = Math.Max(0.5f, focus);
            st.FocusChanged = clutchFocus || alert;
        }

        var patch = new BotProfilePatch
        {
            Fields = fields,
            Aggression = Math.Clamp(agg, 8f, 100f),
            Teamwork = Math.Clamp(tw, 5f, 100f),
            AimFocusInitial = focus
        };
        ApplyBotProfile(_api, st.Slot, in patch, context);
    }

    // ==================================================================
    // Micro-decisions: shared helpers
    // ==================================================================

    private static List<Unit> Snapshot()
    {
        var units = new List<Unit>();
        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || p.IsHLTV || !p.PawnIsAlive) continue;
            if (p.Team != CsTeam.Terrorist && p.Team != CsTeam.CounterTerrorist) continue;
            if (PositionOf(p) is not { } pos) continue;
            units.Add(new Unit(p, p.Slot, p.Team == CsTeam.CounterTerrorist, pos));
        }
        return units;
    }

    private static Vector3? PositionOf(CCSPlayerController? p)
    {
        if (p == null || !p.IsValid) return null;
        var pawn = p.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid) return null;
        var o = pawn.AbsOrigin;
        return o == null ? null : new Vector3(o.X, o.Y, o.Z);
    }

    private static float NearestEnemy(List<Unit> units, bool isCt, Vector3 pos)
    {
        float best = float.MaxValue;
        foreach (var u in units)
            if (u.IsCt != isCt) best = Math.Min(best, Vector3.Distance(u.Pos, pos));
        return best;
    }

    private float Between(double lo, double hi) => (float)(lo + _rng.NextDouble() * (hi - lo));

    private static float ReadTimescale()
    {
        try
        {
            float ts = ConVar<float>.Find("host_timescale")?.Value ?? 1f;
            return ts > 0.01f ? ts : 1f;
        }
        catch { return 1f; }
    }

    private static float ReadRoundTimeSeconds()
    {
        try
        {
            float mins = ConVar<float>.Find("mp_roundtime_defuse")?.Value ?? 0f;
            if (mins <= 0.1f) mins = ConVar<float>.Find("mp_roundtime")?.Value ?? 1.92f;
            return Math.Clamp(mins * 60f, 30f, 300f);
        }
        catch { return 115f; }
    }

    private static float ReadC4Timer()
    {
        try
        {
            float s = ConVar<float>.Find("mp_c4timer")?.Value ?? 40f;
            return Math.Clamp(s, 15f, 90f);
        }
        catch { return 40f; }
    }

    private float RoundTimeLeft(float now) => _roundLiveAt > 0f ? Math.Max(0f, _roundTimeSec - (now - _roundLiveAt)) : _roundTimeSec;
    private float C4TimeLeft(float now) => _bombPlanted ? Math.Max(0f, _c4Timer - (now - _bombPlantedAt)) : _c4Timer;

    private void ReleaseAttackSuppression(BotRoundState st)
    {
        long id = st.SuppressAttackId;
        st.SuppressAttackId = 0;
        if (id == 0 || _api == null) return;
        try { _api.CancelUsercmdSuppression(st.Slot, id); }
        catch (Exception ex) { WarnApi("CancelUsercmdSuppression", st.Slot, ex); }
    }

    private void ReleaseReloadLock(BotRoundState st, bool rearm)
    {
        if (!st.ReloadCancelLocked) return;
        st.ReloadCancelLocked = false;
        if (_api == null) return;
        try
        {
            UnlockWeapon(st, OwnReload);
            if (!rearm) return;
            var bot = Utilities.GetPlayerFromSlot(st.Slot);
            if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return;
            var have = ReadLoadout(bot);
            int def = have.PrimaryDef > 0 ? have.PrimaryDef : have.SecondaryDef;
            if (def > 0) _api.SwitchBotWeapon(st.Slot, def);
        }
        catch (Exception ex) { WarnApi("Unlock/ReloadCancel", st.Slot, ex); }
    }

    // BotController times button input in real milliseconds; accelerated bot runs need that corrected.
    private int RealMs(float gameSeconds) => Math.Max(15, (int)(gameSeconds * 1000f / _timescale));

    private bool StartHold(BotRoundState st, HoldKind kind, float seconds, float cancelEnemyDist, bool walk)
    {
        if (_api == null) return false;
        var priority = HoldPriority(kind);
        float now = Server.CurrentTime;
        if (!_arbiter.CanAcquire(st.Slot, BotResource.Movement, priority, now)) return false;
        ReleaseHold(st);
        ReleaseKnife(st, rearm: true);
        ReleaseSideStep(st);
        ReleaseCrouch(st);
        try
        {
            long id = _api.StartUsercmdMovement(st.Slot, 0f, 0f);
            if (id <= 0) return false;
            st.MoveId = id;
            st.WalkId = walk ? _api.InjectUsercmd(st.Slot, InSpeed, RealMs(seconds)) : -1;
        }
        catch (Exception ex)
        {
            WarnApi("StartUsercmdMovement/InjectUsercmd", st.Slot, ex);
            ReleaseHold(st); // the movement may already be active
            return false;
        }
        st.Hold = kind;
        st.HoldUntil = now + seconds;
        st.HoldEnemyDist = cancelEnemyDist;
        _arbiter.TryAcquire(st.Slot, BotResource.Movement, priority, OwnHold, seconds + LeaseSlack, now, () => ReleaseHold(st));
        return true;
    }

    private void ReleaseHold(BotRoundState st)
    {
        long move = st.MoveId, walk = st.WalkId;
        st.Hold = HoldKind.None;
        st.MoveId = st.WalkId = -1;
        _arbiter.Release(st.Slot, BotResource.Movement, OwnHold);
        _arbiter.Release(st.Slot, BotResource.Fire, OwnTrigger);
        ReleaseAttackSuppression(st);
        if (_api == null) return;
        try
        {
            if (move > 0) _api.CancelUsercmdMovement(st.Slot, move);
            if (walk > 0) _api.CancelUsercmdInjection(st.Slot, walk);
        }
        catch (Exception ex) { WarnApi("CancelUsercmd", st.Slot, ex); }
    }

    private void ReleaseKnife(BotRoundState st, bool rearm)
    {
        if (!st.KnifeLocked) return;
        st.KnifeLocked = false;
        if (_api == null) return;
        try
        {
            UnlockWeapon(st, OwnKnife);
            if (!rearm) return;
            // Unlocking only allows the switch; draw the gun now instead of waiting for the bot AI.
            var bot = Utilities.GetPlayerFromSlot(st.Slot);
            if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return;
            var have = ReadLoadout(bot);
            int def = have.PrimaryDef > 0 ? have.PrimaryDef : have.SecondaryDef;
            if (def > 0) _api.SwitchBotWeapon(st.Slot, def);
        }
        catch (Exception ex) { WarnApi("Unlock/SwitchBotWeapon", st.Slot, ex); }
    }

    private void ReleaseAll(BotRoundState st)
    {
        ReleaseHold(st);
        ReleaseKnife(st, rearm: false);
        ReleaseReloadLock(st, rearm: false);
        ReleaseSideStep(st);
        ReleaseCrouch(st);
        StopView(st);
        _arbiter.ReleaseSlot(st.Slot);
    }

    // ==================================================================
    // Micro-decisions: 0.4s monitor
    // ==================================================================

    private void OnMonitorTick(int gen)
    {
        if (gen != _roundGen || !IsEnabled || _api == null || _round.Count == 0) return;
        float now = Server.CurrentTime;
        var units = Snapshot();
        _cachedUnits = units;
        _smokes.RemoveAll(s => now >= s.ExpiresAt);
        _arbiter.Expire(now);
        ReactToFirstContact(units, now);
        UpdateMacroTimings(units, now);

        int tAlive = units.Count(u => !u.IsCt);
        int ctAlive = units.Count - tAlive;
        foreach (var u in units)
        {
            if (!_round.TryGetValue(u.Slot, out var st)) continue;
            try
            {
                if (!u.Ctrl.IsBot || u.Ctrl.HasBeenControlledByPlayerThisRound) { ReleaseAll(st); continue; }
                float enemy = NearestEnemy(units, u.IsCt, u.Pos);

                if (st.KnifeLocked && (now >= st.KnifeUntil || enemy <= KnifeContactRange(st.Tier))) ReleaseKnife(st, rearm: true);
                if (st.Hold != HoldKind.None && (now >= st.HoldUntil || enemy < st.HoldEnemyDist)) ReleaseHold(st);
                // Normally the step's own timer releases it; a movement handle never expires by itself.
                if (st.StrafeHandle != 0 && now >= st.StrafeUntil + 0.1f) ReleaseSideStep(st);
                ExpireReactions(st, now);

                if (_bombPlanted && st.IsCt) ConsiderSave(st, u, enemy, tAlive - ctAlive);
                else if (st.Hold == HoldKind.None) ConsiderSmoke(st, u, enemy, now);

                if (st.Hold == HoldKind.None) ConsiderTriggerDiscipline(st, u, enemy, now);
                ConsiderJiggleOrWideSwing(st, u, units, enemy, now);
                ConsiderAwareness(st, u, now);
            }
            catch (Exception ex)
            {
                ReleaseAll(st);
                Log($"WARNING micro-decision failed for slot {u.Slot}: {ex.Message}");
            }
        }
    }

    private void ExpireReactions(BotRoundState st, float now)
    {
        bool changed = false;
        if (st.RotateUntil > 0 && now >= st.RotateUntil) { st.RotateUntil = 0; changed = true; }
        if (st.AbortUntil > 0 && now >= st.AbortUntil) { st.AbortUntil = 0; changed = true; }
        if (st.RepositionUntil > 0 && now >= st.RepositionUntil) { st.RepositionUntil = 0; changed = true; }
        if (st.AlertUntil > 0 && now >= st.AlertUntil) { st.AlertUntil = 0; changed = true; }
        if (st.OrderUntil > 0 && now >= st.OrderUntil) { st.OrderUntil = 0; st.OrderAgg = st.OrderTw = 0f; changed = true; }
        if (changed) RefreshProfile(st, "reaction expired");
    }

    // Mid-round macro phase shifts: Late_Exec crunch and Fake_Hit pivot to the open site.
    private void UpdateMacroTimings(List<Unit> units, float now)
    {
        if (_bombPlanted || _roundLiveAt <= 0f || _funT != null) return;

        if (_curTTactic == "Late_Exec" && !_lateExecTriggered && now - _roundLiveAt >= 42f)
        {
            _lateExecTriggered = true;
            var ts = new List<CCSPlayerController>();
            foreach (var u in units)
            {
                if (u.IsCt || !_round.TryGetValue(u.Slot, out var st) || st.Pers.IgnoresTeamCalls) continue;
                st.TimingAgg = +26f;
                st.TimingTw = +16f;
                RefreshProfile(st, "late exec crunch");
                ts.Add(u.Ctrl);
            }
            if (ts.Count >= 2)
                TeamCall(ts, Pick("time to hit, pop util and go!", "late exec now, group and push", "under a minute, let's execute now"), ChatPriority.High, cue: VoiceCue.Go);
        }
        else if (_curTTactic == "Fake_Hit" && !_fakeHitPivoted && _fakeHitPivotAt > 0f && now >= _fakeHitPivotAt)
        {
            _fakeHitPivoted = true;
            var mainPack = new List<CCSPlayerController>();
            foreach (var u in units)
            {
                if (u.IsCt || !_round.TryGetValue(u.Slot, out var st) || st.Pers.IgnoresTeamCalls || st.IsDecoy) continue;
                st.TimingAgg = +24f;
                st.TimingTw = +10f;
                RefreshProfile(st, "fake hit pivot");
                mainPack.Add(u.Ctrl);
            }
            if (mainPack.Count >= 2)
                TeamCall(mainPack, Pick("fake sold, hit the open site now!", "they rotated, go go go!", "rotates pulled, commit now"), ChatPriority.High, cue: VoiceCue.Go);
        }
    }

    // ---- knife sprint ----

    private static float KnifeContactRange(RankTier tier) => tier switch
    {
        RankTier.Low => 550f,
        RankTier.Mid => 850f,
        _ => 1100f
    };

    private void StartKnifeSprints()
    {
        float now = Server.CurrentTime;
        var units = Snapshot();
        _cachedUnits = units;
        foreach (var u in units)
        {
            if (!_round.TryGetValue(u.Slot, out var st)) continue;
            if (_rng.NextDouble() >= st.Pers.KnifeSprintChance) continue;
            if (NearestEnemy(units, u.IsCt, u.Pos) <= KnifeContactRange(st.Tier)) continue;
            float sprint = st.Tier switch
            {
                RankTier.Low => Between(6.0, 9.0), // sometimes far too long
                RankTier.Mid => Between(3.5, 5.5),
                _ => Between(4.5, 6.5)
            };
            if (!LockWeapon(st, LockTarget.Slot3, ArbPriority.Tactics, OwnKnife, sprint, () => ReleaseKnife(st, rearm: false))) continue;
            st.KnifeLocked = true;
            st.KnifeUntil = now + sprint;
        }
    }

    // ---- smoke: push or wait ----

    private HookResult OnSmokeDetonate(EventSmokegrenadeDetonate @event, GameEventInfo info)
    {
        if (_round.Count > 0)
            _smokes.Add(new ActiveSmoke(@event.Entityid, new Vector3(@event.X, @event.Y, @event.Z), Server.CurrentTime + SmokeLifetime));
        return HookResult.Continue;
    }

    private void ConsiderSmoke(BotRoundState st, Unit u, float enemy, float now)
    {
        foreach (var smoke in _smokes)
        {
            float dist = Vector3.Distance(smoke.Pos, u.Pos);
            float timeLeft = smoke.ExpiresAt - now;

            // Smoke fade / edge play: in the final ~3s before a smoke clears, walk-hold the edge to catch opponents off guard.
            if (timeLeft is > 0.6f and <= 3.2f && dist is >= 130f and <= 400f && !st.SmokesFadeDecided.Contains(smoke.Id))
            {
                st.SmokesFadeDecided.Add(smoke.Id);
                double fadeChance = st.Tier switch { RankTier.Low => 0.0, RankTier.Mid => 0.14, RankTier.High => 0.28, _ => 0.36 };
                if (enemy > 280f && Roll(fadeChance, st.Pers.FakePlayScale))
                {
                    if (StartHold(st, HoldKind.SmokeFade, Math.Min(2.3f, timeLeft), 300f, walk: true))
                    {
                        _smokeFades++;
                        if (_rng.NextDouble() < 0.35)
                            TeamChat(u.Ctrl, Pick("playing smoke fade", "holding smoke edge, about to clear", "waiting on smoke fade"), ChatPriority.Low);
                    }
                    return;
                }
            }

            if (dist > SmokeNearDist || st.SmokesDecided.Contains(smoke.Id)) continue;
            if (enemy < SmokeEnemyDist) return; // in a fight; decide later
            st.SmokesDecided.Add(smoke.Id);
            if (dist < SmokeInsideDist) continue;

            double tierMul = st.Tier switch { RankTier.Low => 1.4, RankTier.Mid => 1.1, RankTier.High => 0.85, _ => 0.75 };
            double push = Math.Clamp(st.Pers.SmokePushChance * tierMul + st.FunSmokePush, 0.02, 0.95);
            if (_rng.NextDouble() < push) continue;

            float wait = Math.Min(Between(3.5, 7.5), timeLeft);
            if (wait > 0.5f && StartHold(st, HoldKind.Smoke, wait, SmokeEnemyDist, walk: true))
            {
                if (_rng.NextDouble() < 0.22)
                    TeamChat(u.Ctrl, Pick("waiting out smoke", "smoked off, holding a sec", "respecting smoke"), ChatPriority.Low);
            }
            return;
        }
    }

    // ---- fake plant (bait peek) ----

    private HookResult OnBombBeginPlant(EventBombBeginplant @event, GameEventInfo info)
    {
        if (!IsEnabled || _api == null || _bombPlanted) return HookResult.Continue;
        var planter = @event.Userid;
        if (planter == null || !planter.IsValid || !planter.IsBot || !_round.TryGetValue(planter.Slot, out var st))
            return HookResult.Continue;
        ReserveObjective(st, 3.6f); // full plant time; released on abort, death or a fake
        if (st.FakePlantDone) return HookResult.Continue;

        float now = Server.CurrentTime;
        // Never fake-plant when the round clock is running out!
        if (RoundTimeLeft(now) < 14f) return HookResult.Continue;

        var units = _cachedUnits.Count > 0 ? _cachedUnits : Snapshot();
        int ctAlive = units.Count(u => u.IsCt);
        if (ctAlive == 0 || PositionOf(planter) is not { } pos) return HookResult.Continue;

        float enemy = NearestEnemy(units, isCt: false, pos);
        if (enemy is < 220f or > FakePlantMaxEnemyDist) return HookResult.Continue;

        double chance = st.Tier switch { RankTier.Low => 0.06, RankTier.Mid => 0.22, RankTier.High => 0.38, _ => 0.48 };
        if (_tClutchActive) chance += 0.16;
        if (!Roll(Math.Min(chance, 0.80), st.Pers.FakePlayScale)) return HookResult.Continue;

        st.FakePlantDone = true;
        int gen = _roundGen;
        int slot = planter.Slot;
        var userId = planter.UserId;
        float tapDur = Between(0.42, 0.65);

        AddTimer(tapDur, () =>
        {
            if (gen != _roundGen || _bombPlanted || _api == null) return;
            if (!_round.TryGetValue(slot, out var s)) return;
            var bot = Utilities.GetPlayerFromSlot(slot);
            if (bot == null || !bot.IsValid || !bot.IsBot || bot.UserId != userId || !bot.PawnIsAlive) return;
            if (bot.HasBeenControlledByPlayerThisRound) return;

            var have = ReadLoadout(bot);
            int def = have.PrimaryDef > 0 ? have.PrimaryDef : have.SecondaryDef;
            if (def <= 0) return;

            ReleaseObjective(slot);
            try { _api.SwitchBotWeapon(slot, def); }
            catch (Exception ex) { WarnApi("SwitchBotWeapon/FakePlant", slot, ex); return; }

            float hold = Between(1.9, 3.1);
            StartHold(s, HoldKind.FakePlant, hold, cancelEnemyDist: 380f, walk: true);
            _fakePlants++;
            TeamChat(bot, Pick(
                "faking plant, holding swing",
                "tapped bomb to bait peek",
                "fake plant, watch push",
                "fake planting, ready for peek"), ChatPriority.High, allowInClutch: true, cue: VoiceCue.Planting);
        }, TimerFlags.STOP_ON_MAPCHANGE);

        return HookResult.Continue;
    }

    // ---- fake defuse / tap bomb & stick decision ----

    private HookResult OnBombBeginDefuse(EventBombBegindefuse @event, GameEventInfo info)
    {
        if (!IsEnabled || _api == null || !_bombPlanted) return HookResult.Continue;
        var defuser = @event.Userid;
        if (defuser == null || !defuser.IsValid || !defuser.IsBot || !_round.TryGetValue(defuser.Slot, out var st))
            return HookResult.Continue;

        float now = Server.CurrentTime;
        var units = _cachedUnits.Count > 0 ? _cachedUnits : Snapshot();
        int tAlive = units.Count(u => !u.IsCt);
        if (tAlive == 0) return HookResult.Continue;

        float c4Left = C4TimeLeft(now);
        float needed = @event.Haskit ? 5.0f : 10.0f;
        ReserveObjective(st, needed + 0.3f);

        // Time is tight: commit and stick the defuse, never fake!
        if (c4Left < needed + 4.5f)
        {
            if (!st.StickCalled)
            {
                st.StickCalled = true;
                TeamChat(defuser, @event.Haskit
                    ? Pick("sticking with kit, cover me!", "no time, sticking it!", "sticking bomb!")
                    : Pick("no kit, sticking it!", "have to stick, cover!", "sticking defuse!"),
                    ChatPriority.High, allowInClutch: true, cue: VoiceCue.CoverMe);
            }
            return HookResult.Continue;
        }

        int maxFakes = st.Tier is RankTier.High or RankTier.Pro ? 2 : 1;
        if (st.FakeDefusesDone >= maxFakes)
        {
            if (!st.StickCalled)
            {
                st.StickCalled = true;
                TeamChat(defuser, Pick("sticking it now", "actually sticking, cover me"), ChatPriority.High, allowInClutch: true, cue: VoiceCue.Defusing);
            }
            return HookResult.Continue;
        }

        if (PositionOf(defuser) is not { } pos) return HookResult.Continue;
        float enemy = NearestEnemy(units, isCt: true, pos);
        if (enemy is < 200f or > FakeDefuseMaxEnemyDist) return HookResult.Continue;

        double chance = st.Tier switch { RankTier.Low => 0.08, RankTier.Mid => 0.25, RankTier.High => 0.45, _ => 0.58 };
        if (_ctClutchActive) chance += 0.18;
        if (st.FakeDefusesDone > 0) chance *= 0.45;
        if (!Roll(Math.Min(chance, 0.85), st.Pers.FakePlayScale))
        {
            if (!st.StickCalled && _rng.NextDouble() < 0.55)
            {
                st.StickCalled = true;
                TeamChat(defuser, Pick("sticking bomb, hold for me", "on bomb, sticking it"), ChatPriority.High, allowInClutch: true, cue: VoiceCue.Defusing);
            }
            return HookResult.Continue;
        }

        st.FakeDefusesDone++;
        int gen = _roundGen;
        int slot = defuser.Slot;
        var userId = defuser.UserId;
        float tapDur = Between(0.32, 0.55);

        AddTimer(tapDur, () =>
        {
            if (gen != _roundGen || !_bombPlanted || _api == null) return;
            if (!_round.TryGetValue(slot, out var s)) return;
            var bot = Utilities.GetPlayerFromSlot(slot);
            if (bot == null || !bot.IsValid || !bot.IsBot || bot.UserId != userId || !bot.PawnIsAlive) return;
            if (bot.HasBeenControlledByPlayerThisRound) return;

            ReleaseObjective(slot);
            float hold = Between(2.0, 3.2);
            long supId;
            try { supId = _api.StartUsercmdSuppression(slot, InUse); }
            catch (Exception ex) { WarnApi("StartUsercmdSuppression/FakeDefuse", slot, ex); return; }
            if (supId <= 0) return;

            if (!StartHold(s, HoldKind.FakeDefuse, hold, cancelEnemyDist: 340f, walk: true))
            {
                try { _api.CancelUsercmdSuppression(slot, supId); } catch { }
                return;
            }
            s.SuppressAttackId = supId;
            _fakeDefuses++;
            TeamChat(bot, Pick(
                "tapped bomb, holding peek",
                "fake defuse, ready for swing",
                "tapping it, watch angle",
                "faked defuse"), ChatPriority.High, allowInClutch: true, cue: VoiceCue.Defusing);
        }, TimerFlags.STOP_ON_MAPCHANGE);

        return HookResult.Continue;
    }

    // ---- fake reload (sound bait) ----

    private HookResult OnWeaponReload(EventWeaponReload @event, GameEventInfo info)
    {
        if (!IsEnabled || _api == null || _round.Count == 0) return HookResult.Continue;
        var bot = @event.Userid;
        if (bot == null || !bot.IsValid || !bot.IsBot || !_round.TryGetValue(bot.Slot, out var st))
            return HookResult.Continue;
        _reloadEvents++;

        float now = Server.CurrentTime;
        if (st.Tier == RankTier.Low || st.FakeReloadsDone >= 2 || now < st.NextFakeReloadAt) return HookResult.Continue;
        if (st.Hold != HoldKind.None || st.KnifeLocked || st.ReloadCancelLocked) return HookResult.Continue;

        var weapon = bot.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
        if (weapon == null || !weapon.IsValid) return HookResult.Continue;
        string wName = ShortName(weapon.DesignerName);
        // Never fake-reload an empty/near-empty mag.
        if (!BurstWeapons.Contains(wName) || weapon.Clip1 < 6) return HookResult.Continue;
        if (PositionOf(bot) is not { } pos || _cachedUnits.Count == 0) return HookResult.Continue;

        float enemy = NearestEnemy(_cachedUnits, st.IsCt, pos);
        if (enemy is < 280f or > 980f) return HookResult.Continue;

        double chance = st.Tier switch { RankTier.Mid => 0.12, RankTier.High => 0.26, _ => 0.36 };
        if (!Roll(chance, st.Pers.FakePlayScale)) return HookResult.Continue;

        st.FakeReloadsDone++;
        st.NextFakeReloadAt = now + 14f;
        int gen = _roundGen;
        int slot = bot.Slot;
        var userId = bot.UserId;
        int weaponDef = weapon.AttributeManager.Item.ItemDefinitionIndex;

        AddTimer(Between(0.28, 0.42), () =>
        {
            if (gen != _roundGen || _api == null || !_round.TryGetValue(slot, out var s)) return;
            var b = Utilities.GetPlayerFromSlot(slot);
            if (b == null || !b.IsValid || !b.IsBot || b.UserId != userId || !b.PawnIsAlive || b.HasBeenControlledByPlayerThisRound) return;

            if (s.KnifeLocked || !LockWeapon(s, LockTarget.Slot3, ArbPriority.Combat, OwnReload, 0.1f, () => ReleaseReloadLock(s, rearm: true))) return;
            s.ReloadCancelLocked = true;

            AddTimer(0.08f, () =>
            {
                if (gen != _roundGen || _api == null || !_round.TryGetValue(slot, out var s2)) return;
                if (!s2.ReloadCancelLocked) return; // already released by hurt/death/takeover
                s2.ReloadCancelLocked = false;
                try
                {
                    UnlockWeapon(s2, OwnReload);
                    var b2 = Utilities.GetPlayerFromSlot(slot);
                    if (b2 == null || !b2.IsValid || !b2.IsBot || b2.UserId != userId || !b2.PawnIsAlive || b2.HasBeenControlledByPlayerThisRound) return;
                    _api.SwitchBotWeapon(slot, weaponDef);
                    StartHold(s2, HoldKind.Bait, Between(1.3, 2.1), cancelEnemyDist: 320f, walk: true);
                    _fakeReloads++;
                    if (_rng.NextDouble() < 0.45)
                        TeamChat(b2, Pick("fake reload, baiting peek", "baited reload, holding"), ChatPriority.Low, allowInClutch: true);
                }
                catch (Exception ex) { WarnApi("Unlock/FakeReload", slot, ex); }
            }, TimerFlags.STOP_ON_MAPCHANGE);
        }, TimerFlags.STOP_ON_MAPCHANGE);

        return HookResult.Continue;
    }

    // ---- trigger discipline (lurk & post-plant patience) ----

    private void ConsiderTriggerDiscipline(BotRoundState st, Unit u, float enemy, float now)
    {
        if (_api == null || st.Tier == RankTier.Low || now < st.NextTriggerDiscAt) return;
        if (st.Hold != HoldKind.None || st.KnifeLocked || now - st.LastShotAt < 5.0f || now - st.LastHurtAt < 5.0f) return;
        if (enemy is < 360f or > 740f || !CanStep(u.Ctrl)) return;
        // Gun in hand only: never suppress attack while planting C4 or throwing utility.
        if (ActiveWeapon(u.Ctrl) is not { } gun || !IsKnownWeapon(gun)) return;

        bool postPlantT = _bombPlanted && !st.IsCt && C4TimeLeft(now) > 12f;
        bool lurking = st.Pers.Role == "lurker" || st.IsLurkSplit || st.Pers.Style == "defensive";
        if (!postPlantT && !lurking) return;

        double chance = st.Tier switch { RankTier.Mid => 0.06, RankTier.High => 0.14, _ => 0.22 };
        if (st.Pers.Role == "lurker" || postPlantT) chance *= 1.5;
        if (!Roll(Math.Min(chance, 0.40), st.Pers.FakePlayScale)) return;

        if (!_arbiter.CanAcquire(st.Slot, BotResource.Fire, ArbPriority.Tactics, now)) return;
        float dur = Between(0.75, 1.35);
        long supId;
        try { supId = _api.StartUsercmdSuppression(st.Slot, InAttack); }
        catch (Exception ex) { WarnApi("StartUsercmdSuppression", st.Slot, ex); return; }
        if (supId <= 0) return;

        if (!StartHold(st, HoldKind.TriggerDisc, dur, cancelEnemyDist: 260f, walk: true))
        {
            try { _api.CancelUsercmdSuppression(st.Slot, supId); } catch { }
            return;
        }
        st.SuppressAttackId = supId;
        _arbiter.TryAcquire(st.Slot, BotResource.Fire, ArbPriority.Tactics, OwnTrigger, dur + LeaseSlack, now, () => ReleaseHold(st));
        st.NextTriggerDiscAt = now + Between(12.0, 18.0);
        _triggerDiscs++;

        if (_rng.NextDouble() < 0.42)
            TeamChat(u.Ctrl, postPlantT
                ? Pick("hiding, playing time", "holding fire, playing bomb")
                : Pick("trigger discipline, letting him pass", "holding fire, waiting for timing", "lurking behind, wait"),
                ChatPriority.Normal, allowInClutch: true, cue: VoiceCue.Hold);
    }

    // ---- anti-flash reaction ----

    private HookResult OnPlayerBlind(EventPlayerBlind @event, GameEventInfo info)
    {
        if (!IsEnabled || _api == null || _round.Count == 0) return HookResult.Continue;
        var victim = @event.Userid;
        if (victim == null || !victim.IsValid || !victim.IsBot || !_round.TryGetValue(victim.Slot, out var st))
            return HookResult.Continue;

        float now = Server.CurrentTime;
        if (@event.BlindDuration < 1.25f || now < st.NextAntiFlashAt) return HookResult.Continue;
        st.NextAntiFlashAt = now + 4.5f;

        // Higher ranks react to being full-blinded by tucking/ducking into cover instead of standing still.
        double reactChance = st.Tier switch { RankTier.Low => 0.10, RankTier.Mid => 0.40, RankTier.High => 0.72, _ => 0.88 };
        if (_rng.NextDouble() < reactChance && CanStep(victim))
        {
            ReleaseHold(st);
            ReleaseSideStep(st);
            StopView(st);
            float dir = TuckDirection(st, victim, now);
            float dur = Math.Clamp(@event.BlindDuration * 0.35f, 0.38f, 0.80f);
            if (StartSideStep(st, dir, dur * 0.75f, exitMove: 0f, dur * 0.25f, jiggle: false, ArbPriority.EmergencyReflex))
                _antiFlashes++;
            if (now >= st.NextCrouchAt && _rng.NextDouble() < 0.45) TryCrouch(st, victim, now, ArbPriority.EmergencyReflex);
        }

        if (_rng.NextDouble() < 0.45)
        {
            string where = PlaceNameOf(victim);
            string line = where.Length > 0
                ? Pick($"full blind {where}!", $"flashed {where}, tucking", $"blind {where}!")
                : Pick("full blind!", "flashed, falling back!", "blind!");
            TeamChat(victim, line, ChatPriority.Normal, cue: VoiceCue.Blinded);
        }
        return HookResult.Continue;
    }

    // ---- first contact: over-rotation and stubborn anchors ----

    private void RecordContact(CCSPlayerController victim, CCSPlayerController? attacker)
    {
        if (_contactHandled || _contactCount >= 2 || _round.Count == 0) return;
        if (attacker == null || !attacker.IsValid || attacker.Team == victim.Team) return; // fall damage, team damage
        if (PositionOf(victim) is not { } pos) return;

        float now = Server.CurrentTime;
        // A lethal hit fires hurt and death for the same shot.
        if (victim.Slot == _contactLastSlot && now - _contactLastAt < 0.05f) return;
        _contactLastSlot = victim.Slot;
        _contactLastAt = now;

        if (_contactCount++ == 0) { _contactPos = pos; _contactFirstAt = now; }
        else if (Vector3.Distance(_contactPos, pos) < 900f) _contactPos = (_contactPos + pos) / 2f;
    }

    private void ReactToFirstContact(List<Unit> units, float now)
    {
        // Second event or a short delay: nobody rotates on the very first bullet.
        if (_contactHandled || _contactCount == 0 || (_contactCount < 2 && now - _contactFirstAt < 1.2f)) return;
        _contactHandled = true;
        if (_bombPlanted) return;

        foreach (var u in units)
        {
            if (!u.IsCt || !_round.TryGetValue(u.Slot, out var st)) continue;
            if (Vector3.Distance(u.Pos, _contactPos) <= FarFromContactDist) continue;

            if (_rng.NextDouble() < st.Pers.StubbornAnchorChance)
            {
                st.Stubborn = true;
                RefreshProfile(st, "stubborn anchor");
                continue;
            }
            double tierMul = st.Tier switch { RankTier.Low => 1.6, RankTier.Mid => 1.2, RankTier.High => 0.5, _ => 0.25 };
            double tacticMul = _funCt == null && _curCtTactic is "Gamble_Stack" or "Heavy_Anchor" ? 0.35 : 1.0;
            if (_rng.NextDouble() >= Math.Clamp(st.Pers.OverRotateChance * tierMul * tacticMul, 0.0, 0.9)) continue;
            st.RotateUntil = now + (st.Tier is RankTier.Low or RankTier.Mid ? Between(12, 18) : Between(7, 11));
            RefreshProfile(st, "over-rotation");
            string where = PlaceNameNear(_contactPos, units);
            TeamChat(u.Ctrl, where.Length > 0
                ? Pick($"rotating to {where}", $"helping {where}", $"coming {where}!")
                : Pick("rotating!", "coming to help", "on my way"), ChatPriority.Normal, cue: VoiceCue.OnMyWay);
        }
    }

    // ---- push abort ----

    private void ConsiderPushAbort(int victimSlot, Vector3 deathPos)
    {
        float now = Server.CurrentTime;
        bool cluster = _tDeaths.Any(d => now - d.At <= 14f && Vector3.Distance(d.Pos, deathPos) < 950f);
        _tDeaths.Add((now, deathPos));
        if (!cluster || _abortRolled || _bombPlanted) return;
        _abortRolled = true;

        var units = Snapshot().Where(u => u.Slot != victimSlot).ToList();
        var listeners = units.Where(u => !u.IsCt && _round.TryGetValue(u.Slot, out var s) && !s.Pers.IgnoresTeamCalls).ToList();
        if (listeners.Count == 0) return;

        double chance = _tTier switch { RankTier.Low => 0.10, RankTier.Mid => 0.35, _ => 0.65 };
        if (listeners.Any(u => _round[u.Slot].Pers.Id == "igl_captain")) chance += 0.15;
        if (_funT == "Fun_P90_Rush") chance *= 0.2;
        if (_rng.NextDouble() >= chance) return;

        foreach (var u in listeners)
        {
            var st = _round[u.Slot];
            st.AbortUntil = now + Between(10, 14);
            RefreshProfile(st, "push abort");
            // Never freeze somebody who is already in a duel.
            if (NearestEnemy(units, u.IsCt, u.Pos) > SaveEnemyDist) StartHold(st, HoldKind.Abort, 1.5f, SaveEnemyDist, walk: false);
        }
        TeamCall(listeners.Select(u => u.Ctrl), Pick(
            "2 down, fall back and reset!",
            "abort push, regroup and rotate",
            "stop pushing, fall back -> other site",
            "2 dead, cancel exec and rotate"), ChatPriority.High, cue: VoiceCue.Fallback);
    }

    // ---- post-plant and saving ----

    private HookResult OnBombPlanted(EventBombPlanted @event, GameEventInfo info)
    {
        if (!IsEnabled || _bombPlanted) return HookResult.Continue;
        _bombPlanted = true;
        _bombPlantedAt = Server.CurrentTime;
        _bombPos = PositionOf(@event.Userid);
        string sitePlace = @event.Userid != null ? PlaceNameOf(@event.Userid) : "";
        _econ.NotePlant();
        SupersedeOrdersByPlant(@event.Userid);

        var ts = new List<CCSPlayerController>();
        var cts = new List<CCSPlayerController>();
        foreach (var u in Snapshot())
        {
            if (!_round.TryGetValue(u.Slot, out var st)) continue;
            st.RotateUntil = st.AbortUntil = 0;
            if (st.Hold is HoldKind.Smoke or HoldKind.SmokeFade or HoldKind.Abort or HoldKind.FakePlant) ReleaseHold(st);

            // Everything is relative to the bot's own profile. Ego players keep playing their own game.
            if (!st.Pers.IgnoresTeamCalls)
            {
                st.Stubborn = false;
                bool coordinated = st.Rank.Skill >= 65f;
                bool passiveRetake = st.IsCt && _funCt == null && _curCtTactic == "Passive_Retake";
                if (st.IsCt)
                {
                    st.PlantAgg = coordinated ? (passiveRetake ? 12f : 8f) : 3f;
                    st.PlantTw = coordinated ? (passiveRetake ? 22f : 15f) : 5f;
                }
                else if (coordinated)
                {
                    st.PlantAgg = _tClutchActive ? -16f : -10f;
                    st.PlantTw = 6f; // play the clock & crossfires
                }
            }
            RefreshProfile(st, "bomb planted");
            if (u.Ctrl.IsBot) { if (st.IsCt) cts.Add(u.Ctrl); else ts.Add(u.Ctrl); }
        }

        if (ts.Count >= 2 && _rng.NextDouble() < 0.72)
            TeamCall(ts, Pick("bomb down, play time!", "don't peek solo, play crossfires", "bomb planted, hold post-plant", "play bomb, let them push"), ChatPriority.High, cue: VoiceCue.BombTicking);
        if (cts.Count >= 2 && _rng.NextDouble() < 0.75)
            TeamCall(cts, sitePlace.Length > 0
                ? Pick($"bomb {sitePlace}, retake together", $"group up for {sitePlace} retake", $"wait for util, retake {sitePlace}")
                : Pick("group up, retake together", "wait for teammates, full retake", "bomb down, retake on util"), ChatPriority.High, cue: VoiceCue.Regroup);
        PublishIglState("bomb_planted");
        return HookResult.Continue;
    }

    private void ConsiderSave(BotRoundState st, Unit u, float enemy, int deficit)
    {
        if (st.SaveRolled || deficit < 2 || _bombPos is not { } bomb) return;
        st.SaveRolled = true; // one decision per round
        if (ReadLoadout(u.Ctrl).Primary is not { } gun || !Rifles.Contains(gun)) return;
        if (_rng.NextDouble() >= st.Pers.SaveBias) return;
        int health = u.Ctrl.PlayerPawn.Value?.Health ?? 100;
        float minBombDist = health < 50 ? SaveMinBombDistHurt : SaveMinBombDist;
        if (Vector3.Distance(u.Pos, bomb) <= minBombDist || enemy < SaveEnemyDist) return;
        if (StartHold(st, HoldKind.Save, 60f, SaveEnemyDist, walk: false))
        {
            TeamChat(u.Ctrl, Pick($"saving {PrettyWeapon(gun)}", "unwinnable, saving gun", "keeping rifle for next"), ChatPriority.High, allowInClutch: true, cue: VoiceCue.Fallback);
            // Teammate occasionally roasts a K/D baiter for saving again.
            if (st.Pers.Id == "kd_baiter" && st.Tier != RankTier.Pro && _rng.NextDouble() < 0.45)
            {
                var deadMate = GetBots().FirstOrDefault(b => b.IsValid && b.Slot != u.Slot && b.Team == u.Ctrl.Team && !b.PawnIsAlive);
                if (deadMate != null)
                {
                    int gen = _roundGen;
                    string saverName = u.Ctrl.PlayerName;
                    AddTimer(1.3f, () =>
                    {
                        if (gen == _roundGen && deadMate.IsValid)
                            TeamChat(deadMate, Pick($"nice bait {saverName}", $"{saverName} playing for K/D again", "bro trade once pls"), ChatPriority.Normal);
                    }, TimerFlags.STOP_ON_MAPCHANGE);
                }
            }
        }
    }

    // ---- damage, death, clutch detection, burst pacing ----

    private HookResult OnPlayerHurt(EventPlayerHurt @event, GameEventInfo info)
    {
        if (_round.Count == 0) return HookResult.Continue;
        var victim = @event.Userid;
        if (victim == null || !victim.IsValid) return HookResult.Continue;
        var attacker = @event.Attacker;
        if (attacker != null && attacker.IsValid && attacker.Team != victim.Team && @event.DmgHealth > 0)
        {
            var key = (attacker.Slot, victim.Slot);
            _roundDamage[key] = _roundDamage.GetValueOrDefault(key) + @event.DmgHealth;
        }
        if (_round.TryGetValue(victim.Slot, out var st))
        {
            st.LastHurtAt = Server.CurrentTime;
            ReleaseHold(st);
            ReleaseKnife(st, rearm: @event.Health > 0);
            ReleaseReloadLock(st, rearm: @event.Health > 0);
            StopJiggle(st, Server.CurrentTime);
            StopView(st); // the bot's own aim takes over
            if (@event.Health > 0) CrouchOnHit(st, victim, @event);
        }
        RecordContact(victim, attacker);
        return HookResult.Continue;
    }

    private HookResult OnPlayerDeath(EventPlayerDeath @event, GameEventInfo info)
    {
        if (_round.Count == 0) return HookResult.Continue;
        var victim = @event.Userid;
        if (victim == null || !victim.IsValid) return HookResult.Continue;
        if (_round.TryGetValue(victim.Slot, out var st)) ReleaseAll(st);

        var attacker = @event.Attacker;
        float now = Server.CurrentTime;

        if (_identities.TryGetValue(victim.Slot, out var vicId)) vicId.MatchDeaths++;

        // One-and-done reposition rule + multi-kill / clean-shot / tilt & banter reactions!
        if (attacker != null && attacker.IsValid && attacker.Team != victim.Team && _round.TryGetValue(attacker.Slot, out var attSt))
        {
            attSt.KillsThisRound++;
            if (_identities.TryGetValue(attacker.Slot, out var attId))
            {
                attId.MatchKills++;
                if (attId.TiltLevel > 0 && attSt.KillsThisRound >= 2)
                {
                    attId.TiltLevel = 0;
                    if (_rng.NextDouble() < 0.45)
                        TeamChat(attacker, Pick("okay i'm awake now", "finally hitting shots", "we're so back"), ChatPriority.Low);
                }
            }
            // A grenade can still kill after its thrower died; a dead bot has no profile to change.
            if (attacker.PawnIsAlive && (_bombPlanted || attSt.ClutchActive || (attSt.Tier is RankTier.High or RankTier.Pro && _rng.NextDouble() < 0.45)))
            {
                if (attSt.Hold is HoldKind.FakePlant or HoldKind.FakeDefuse or HoldKind.Bait or HoldKind.TriggerDisc)
                    ReleaseHold(attSt);
                attSt.RepositionUntil = now + 2.0f;
                RefreshProfile(attSt, "one-and-done reposition");
            }

            // Realistic teammate praise on 3k+ or crisp headshot kill (respects clutch silence).
            if (attSt.KillsThisRound >= 3 || (@event.Headshot && _rng.NextDouble() < 0.14))
            {
                var mate = GetBots().FirstOrDefault(b => b.Slot != attacker.Slot && b.Team == attacker.Team && b.IsValid);
                if (mate != null)
                {
                    string praise = attSt.KillsThisRound >= 4 ? Pick("ace?!", "insane!!", "huge round!")
                                  : attSt.KillsThisRound == 3 ? Pick("3k nice!", "huge", "wp bro", "clean 3k")
                                  : Pick("ns", "nice shot", "clean");
                    TeamChat(mate, praise, ChatPriority.Low, cue: VoiceCue.NiceShot);
                }
            }

            // Getting knifed or killed by a pistol while holding a rifle tilts players faster & sparks all-chat banter!
            string wShort = ShortName(@event.Weapon);
            bool embarrassing = wShort.Contains("knife", StringComparison.OrdinalIgnoreCase)
                             || wShort.Equals("bayonet", StringComparison.OrdinalIgnoreCase)
                             || (Pistols.Contains(wShort) && ReadLoadout(victim).Primary is { } vp && Rifles.Contains(vp));
            if (embarrassing && vicId != null && TierOf(RankOf(vicId).Elo) != RankTier.Pro)
                vicId.TiltLevel = Math.Min(2, vicId.TiltLevel + 1);

            if (victim.IsBot && _roundNo - _lastAllChatRound >= 2)
            {
                if (embarrassing && _rng.NextDouble() < 0.45)
                    AllChatWithReply(victim, Pick("no way", "actually how", "running pistol nice game", "i'm uninstalling", "lucky af"));
                else if (@event.Headshot && _rng.NextDouble() < 0.12)
                {
                    bool salty = vicId != null && (vicId.TiltLevel >= 1 || vicId.Personality.IsEgo);
                    string line = salty
                        ? Pick("how", "check him pc", "okay bro", "running headshot nice game", "lucky")
                        : Pick("ns", "nice shot", "unlucky", "what a shot", "ns tbh");
                    AllChatWithReply(victim, line);
                }
            }
        }

        RecordContact(victim, attacker);
        if (victim.Team == CsTeam.Terrorist && PositionOf(victim) is { } pos) ConsiderPushAbort(victim.Slot, pos);

        HandleDeathCommsAndClutch(victim, attacker, @event.Weapon, @event.Headshot, now);
        if (attacker != null && attacker.IsValid && attacker.Team != victim.Team) IglFirstKill();
        return HookResult.Continue;
    }

    private void HandleDeathCommsAndClutch(CCSPlayerController victim, CCSPlayerController? attacker, string weapon, bool headshot, float now)
    {
        if (victim.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist)) return;
        bool victimIsCt = victim.Team == CsTeam.CounterTerrorist;

        var alive = Snapshot().Where(u => u.Slot != victim.Slot).ToList();
        var mates = alive.Where(u => u.IsCt == victimIsCt).ToList();
        var foes = alive.Where(u => u.IsCt != victimIsCt).ToList();

        // Detect 1vX clutch transition for victim's team!
        bool enteredClutch = false;
        if (mates.Count == 1 && foes.Count >= 1)
        {
            bool already = victimIsCt ? _ctClutchActive : _tClutchActive;
            if (!already)
            {
                enteredClutch = true;
                _clutches++;
                var solo = mates[0];
                if (victimIsCt) { _ctClutchActive = true; _ctClutchSlot = solo.Slot; _ctClutchVs = foes.Count; }
                else { _tClutchActive = true; _tClutchSlot = solo.Slot; _tClutchVs = foes.Count; }

                if (_round.TryGetValue(solo.Slot, out var cSt))
                {
                    cSt.ClutchActive = true;
                    // Isolate duels: composed clutch pacing (T post-plant plays time, pre-plant stays patient).
                    cSt.ClutchAgg = !victimIsCt && _bombPlanted && C4TimeLeft(now) > 12f ? -16f : -6f;
                    cSt.ClutchTw = -10f;
                    RefreshProfile(cSt, $"clutch 1v{foes.Count}");
                }
            }
        }

        // Realistic Pro-formula death info callout: [Location] + [HP/Tag] + [Weapon]
        if (victim.IsBot && attacker != null && attacker.IsValid && attacker.Team != victim.Team)
        {
            bool isAwpKill = ShortName(weapon).Equals("awp", StringComparison.OrdinalIgnoreCase);
            VoiceCue deathCue = isAwpKill ? VoiceCue.SniperWarning : VoiceCue.Contact;
            string infoCall = FormatDeathInfo(victim, attacker, weapon);
            if (enteredClutch)
            {
                string clutchTail = foes.Count == 1
                    ? Pick("1v1, you got this", "last one, quiet now", "1v1, play it slow")
                    : Pick($"1v{foes.Count}, quiet now", $"1v{foes.Count}, isolate fights", $"1v{foes.Count}, play time");
                string msg = infoCall.Length > 0 ? $"{infoCall} — {clutchTail}" : clutchTail;
                TeamChat(victim, msg, ChatPriority.ClutchHandoff, cue: VoiceCue.Clutch);
                // Enforce realistic CS2 clutch radio silence right after the final info call!
                if (victimIsCt) _ctClutchSilence = true; else _tClutchSilence = true;
            }
            else if (mates.Count >= 2 && infoCall.Length > 0)
            {
                double callProb = (victimIsCt ? _ctTier : _tTier) switch
                {
                    RankTier.Low => 0.25,
                    RankTier.Mid => 0.45,
                    RankTier.High => 0.65,
                    _ => 0.78
                };
                if (_rng.NextDouble() < callProb) TeamChat(victim, infoCall, ChatPriority.Normal, cue: deathCue);
            }
        }
        else if (enteredClutch)
        {
            if (victimIsCt) _ctClutchSilence = true; else _tClutchSilence = true;
        }

        // Occasional low/mid-rank solo-queue backseat slip a few seconds into a clutch (realistic humor!).
        if (enteredClutch)
        {
            RankTier tier = victimIsCt ? _ctTier : _tTier;
            bool used = victimIsCt ? _ctBackseatUsed : _tBackseatUsed;
            if (!used && tier is RankTier.Low or RankTier.Mid && _rng.NextDouble() < 0.16)
            {
                var teamFlag = victimIsCt ? CsTeam.CounterTerrorist : CsTeam.Terrorist;
                var egoDead = GetBots().FirstOrDefault(b => b.IsValid && b.Team == teamFlag && !b.PawnIsAlive
                    && _identities.TryGetValue(b.Slot, out var bid) && bid.Personality.IsEgo);
                if (egoDead != null)
                {
                    if (victimIsCt) _ctBackseatUsed = true; else _tBackseatUsed = true;
                    int gen = _roundGen;
                    int egoSlot = egoDead.Slot;
                    var egoUid = egoDead.UserId;
                    AddTimer(Between(4.0, 7.5), () =>
                    {
                        if (gen != _roundGen || !(victimIsCt ? _ctClutchActive : _tClutchActive)) return;
                        var b = Utilities.GetPlayerFromSlot(egoSlot);
                        if (b == null || !b.IsValid || !b.IsBot || b.UserId != egoUid || b.PawnIsAlive) return;
                        TeamChat(b, Pick("watch behind you!!", "bro peek him!", "he's right there!!"), ChatPriority.ClutchHandoff);
                    }, TimerFlags.STOP_ON_MAPCHANGE);
                }
            }
        }
    }

    private string FormatDeathInfo(CCSPlayerController victim, CCSPlayerController attacker, string weapon)
    {
        string place = PlaceNameOf(attacker);
        if (place.Length == 0) place = PlaceNameOf(victim);
        int attHp = attacker.PlayerPawn.Value?.Health ?? 100;
        int dmg = _roundDamage.GetValueOrDefault((victim.Slot, attacker.Slot));
        string wPretty = PrettyWeapon(ShortName(weapon));
        bool isAwp = ShortName(weapon).Equals("awp", StringComparison.OrdinalIgnoreCase);

        if (isAwp && place.Length > 0)
            return attHp <= 45 ? $"AWP {place}, {attHp} hp" : $"AWP {place}!";
        if (place.Length > 0 && attHp is > 0 and <= 25)
            return Pick($"1 {place}, 1 shot ({attHp} hp)", $"{place} dinked, {attHp} hp", $"1 {place}, lit {Math.Max(dmg, 100 - attHp)}");
        if (place.Length > 0 && dmg >= 40 && attHp > 0)
            return Pick($"1 {place}, lit {dmg}", $"1 {place}, {attHp} hp, {wPretty}", $"{place}, -{dmg}");
        if (place.Length > 0)
            return Pick($"1 {place}, {wPretty}", $"contact {place}", $"1 {place}");
        return attHp is > 0 and <= 30 ? $"lit him hard, {attHp} hp" : "";
    }

    private HookResult OnWeaponFire(EventWeaponFire @event, GameEventInfo info)
    {
        if (_api == null || _round.Count == 0) return HookResult.Continue;
        var shooter = @event.Userid;
        if (shooter == null || !shooter.IsValid || !_round.TryGetValue(shooter.Slot, out var st)) return HookResult.Continue;
        float now = Server.CurrentTime;
        StopJiggle(st, now);
        StopView(st);
        // Once the baited enemy swings and the bot starts shooting, release static hold so it can strafe/crouch freely.
        if (st.Hold is HoldKind.FakePlant or HoldKind.FakeDefuse or HoldKind.Bait or HoldKind.SmokeFade)
            ReleaseHold(st);
        if (!BurstWeapons.Contains(ShortName(@event.Weapon))) { st.Shots = 0; return HookResult.Continue; }

        st.Shots = now - st.LastShotAt < 0.35f ? st.Shots + 1 : 1;
        st.LastShotAt = now;
        if (st.Shots == 1)
        {
            st.BurstWeapon = BurstWeaponOf(shooter, ShortName(@event.Weapon));
            st.BurstCap = RollBurstCap(st);
            st.CrouchBullet = _rng.Next(2, Math.Clamp(st.BurstCap, 2, 4) + 1); // one crouch roll per burst
        }
        if (st.Shots == st.CrouchBullet && now >= st.NextCrouchAt && PositionOf(shooter) is { } firePos
            && NearestEnemy(_cachedUnits, st.IsCt, firePos) is > CrouchMinEnemyDist and < CrouchMaxEnemyDist)
            TryCrouch(st, shooter, now);
        if (st.Shots < st.BurstCap) return HookResult.Continue;

        st.Shots = 0;
        if (PositionOf(shooter) is not { } pos) return HookResult.Continue;
        // Point blank everybody holds the trigger. Uses 0.4s cached positions to avoid per-shot entity scans.
        if (_cachedUnits.Count > 0 && NearestEnemy(_cachedUnits, st.IsCt, pos) < BurstMinEnemyDist) return HookResult.Continue;
        float pause = RollBurstPause(st);
        if (!_arbiter.TryAcquire(st.Slot, BotResource.Fire, ArbPriority.Combat, OwnBurst, pause, now)) return HookResult.Continue;
        bool paused = false;
        try { paused = _api.SuppressUsercmd(st.Slot, InAttack, RealMs(pause)); }
        catch (Exception ex) { WarnApi("SuppressUsercmd", st.Slot, ex); }
        if (paused) TryStrafe(st, shooter, pause, now); // without the pause the bot would shoot while moving
        return HookResult.Continue;
    }

    // ---- combat movement: duel crouch, A-D strafe, shoulder jiggle ----

    private bool Roll(double chance, double scale) => _rng.NextDouble() < Math.Min(chance * scale, 0.95);

    // Standing on the ground, not on a ladder and not busy with the bomb.
    private static bool CanStep(CCSPlayerController bot)
    {
        var pawn = bot.PlayerPawn.Value;
        return pawn != null && pawn.IsValid
            && (pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) != 0
            && pawn.ActualMoveType != MoveType_t.MOVETYPE_LADDER
            && !pawn.IsDefusing;
    }

    private static string? ActiveWeapon(CCSPlayerController bot)
    {
        var weapon = bot.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
        return weapon != null && weapon.IsValid ? ShortName(weapon.DesignerName) : null;
    }

    private void CrouchOnHit(BotRoundState st, CCSPlayerController victim, EventPlayerHurt hit)
    {
        float now = Server.CurrentTime;
        if (now < st.NextCrouchAt) return;
        // Only enemy gunfire: nobody ducks inside a molotov or after fall damage.
        var attacker = hit.Attacker;
        if (attacker == null || !attacker.IsValid || attacker.Team == victim.Team) return;
        if (hit.Weapon is "inferno" or "molotov" or "incgrenade" or "hegrenade") return;
        if (ActiveWeapon(victim) is { } gun && BurstWeapons.Contains(gun)) TryCrouch(st, victim, now);
    }

    private void TryCrouch(BotRoundState st, CCSPlayerController bot, float now, ArbPriority priority = ArbPriority.Combat)
    {
        if (_api == null || st.Hold != HoldKind.None || now < st.NextCrouchAt) return;
        double chance = st.Tier switch { RankTier.Low => 0.08, RankTier.Mid => 0.24, RankTier.High => 0.38, _ => 0.46 };
        if (!Roll(chance, st.Pers.CrouchDuelScale) || !CanStep(bot)) return;

        if (!_arbiter.CanAcquire(st.Slot, BotResource.Movement, priority, now)) return;
        ReleaseSideStep(st);
        float hold = Between(0.35, 0.68);
        try
        {
            long id = _api.InjectUsercmd(st.Slot, InDuck, RealMs(hold)); // releases itself
            if (id <= 0) return;
            st.CrouchId = id;
        }
        catch (Exception ex) { WarnApi("InjectUsercmd", st.Slot, ex); return; }
        st.CrouchUntil = now + hold;
        _arbiter.TryAcquire(st.Slot, BotResource.Movement, priority, OwnCrouch, hold, now, () => ReleaseCrouch(st));
        st.NextCrouchAt = now + Between(2.2, 3.8);
        _crouchDips++;
    }

    private void ReleaseCrouch(BotRoundState st)
    {
        long id = st.CrouchId;
        bool active = Server.CurrentTime < st.CrouchUntil;
        st.CrouchId = 0;
        st.CrouchUntil = 0f;
        _arbiter.Release(st.Slot, BotResource.Movement, OwnCrouch);
        if (id == 0 || !active || _api == null) return;
        try { _api.CancelUsercmdInjection(st.Slot, id); }
        catch (Exception ex) { WarnApi("CancelUsercmdInjection", st.Slot, ex); }
    }

    // Side step inside the trigger pause; stands still again before the next burst.
    private void TryStrafe(BotRoundState st, CCSPlayerController bot, float pause, float now)
    {
        if (st.Hold != HoldKind.None || st.StrafeHandle != 0 || now < st.CrouchUntil || now < st.NextStrafeAt) return;
        double chance = st.Tier switch { RankTier.Low => 0.06, RankTier.Mid => 0.26, RankTier.High => 0.55, _ => 0.75 };
        if (CycleOf(st.BurstWeapon).Smg) chance = Math.Min(0.9, chance * 1.3); // SMGs are fired on the move
        if (!Roll(chance, st.Pers.StrafeDuelScale) || !CanStep(bot)) return;

        st.StrafeDir = -st.StrafeDir;
        st.NextStrafeAt = now + pause;
        float leg = Math.Min(pause * 0.65f, pause - StrafeBrake - 0.02f);
        if (leg < 0.045f) return; // too short to be visible
        if (StartSideStep(st, st.StrafeDir, leg, exitMove: 0f, StrafeBrake, jiggle: false)) _adStrafes++;
    }

    private void ConsiderJiggleOrWideSwing(BotRoundState st, Unit u, List<Unit> units, float enemy, float now)
    {
        if (st.Hold != HoldKind.None || st.KnifeLocked || st.StrafeHandle != 0 || now < st.CrouchUntil) return;
        if (!CanStep(u.Ctrl)) return;
        // Gun in hand only: movement injections would ruin a grenade throw or interrupt a plant.
        if (ActiveWeapon(u.Ctrl) is not { } gun || !IsKnownWeapon(gun)) return;

        // 1. Wide swing: aggressive entries/riflers break defender crosshair placement with a wider counter-strafed swing.
        if (enemy is >= 360f and <= 740f && now >= st.NextWideSwingAt && st.Tier != RankTier.Low
            && (st.Pers.Style == "aggressive" || st.Pers.Role == "entry" || st.BaseAgg >= 68f))
        {
            double swingChance = st.Tier switch { RankTier.Mid => 0.08, RankTier.High => 0.16, _ => 0.24 };
            if (Roll(swingChance, st.Pers.StrafeDuelScale))
            {
                float dir = _rng.Next(2) == 0 ? 1f : -1f;
                if (StartSideStep(st, dir, Between(0.26, 0.36), exitMove: 0f, StrafeBrake, jiggle: false))
                {
                    st.NextWideSwingAt = now + Between(6.5, 10.5);
                    _wideSwings++;
                    bool mateNear = units.Any(m => m.Slot != u.Slot && m.IsCt == u.IsCt && Vector3.Distance(m.Pos, u.Pos) < 620f);
                    if (mateNear && _rng.NextDouble() < 0.28)
                        TeamChat(u.Ctrl, Pick("wide swinging, trade me", "swinging now, refrag me", "peeking wide, follow"), ChatPriority.Low);
                    return;
                }
            }
        }

        // 2. Shoulder jiggle: quick A-D info/AWP-bait peek at choke range.
        if (enemy is < JiggleMinEnemyDist or > JiggleMaxEnemyDist || now < st.NextJiggleAt) return;
        double chance = st.Tier switch
        {
            RankTier.Low => 0.0,
            RankTier.Mid => st.Pers.AggressionDelta >= 15f && st.Pers.Role is "entry" or "rifler" ? 0.06 : 0.0,
            RankTier.High => 0.18,
            _ => 0.28
        };
        if (chance <= 0.0 || !Roll(chance, st.Pers.JiggleScale)) return;

        float jDir = _rng.Next(2) == 0 ? 1f : -1f;
        if (!StartSideStep(st, jDir, JiggleLeg, exitMove: -jDir, JiggleLeg, jiggle: true)) return;
        st.NextJiggleAt = now + Between(4.5, 7.5);
        _jiggles++;
    }

    // Contact made: drop a running jiggle and start no new one during the fight.
    private void StopJiggle(BotRoundState st, float now)
    {
        if (st.Jiggling) ReleaseSideStep(st);
        st.NextJiggleAt = Math.Max(st.NextJiggleAt, now + JiggleQuietTime);
    }

    // Moves sideways for "leg" seconds, then with exitMove for exitTime seconds, then returns control to the bot.
    private bool StartSideStep(BotRoundState st, float dir, float leg, float exitMove, float exitTime, bool jiggle, ArbPriority priority = ArbPriority.Combat)
    {
        if (_api == null || st.StrafeHandle != 0) return false;
        if (jiggle) priority = ArbPriority.Tactics;
        float now = Server.CurrentTime;
        if (!_arbiter.CanAcquire(st.Slot, BotResource.Movement, priority, now)) return false;
        long id;
        try { id = _api.StartUsercmdMovement(st.Slot, 0f, dir); }
        catch (Exception ex) { WarnApi("StartUsercmdMovement", st.Slot, ex); return false; }
        if (id <= 0) return false;

        st.StrafeHandle = id;
        st.Jiggling = jiggle;
        st.StrafeUntil = now + leg + exitTime;
        // Also ends a crouch or hold that a stronger side step replaces.
        _arbiter.TryAcquire(st.Slot, BotResource.Movement, priority, OwnStep, leg + exitTime + LeaseSlack, now, () => ReleaseSideStep(st));
        int gen = _roundGen;
        AddTimer(leg, () =>
        {
            if (gen != _roundGen || st.StrafeHandle != id) return;
            bool updated = false;
            try { updated = _api?.UpdateUsercmdMovement(st.Slot, id, 0f, exitMove) == true; }
            catch (Exception ex) { WarnApi("UpdateUsercmdMovement", st.Slot, ex); }
            if (!updated) { ReleaseSideStep(st); return; }
            AddTimer(exitTime, () =>
            {
                if (gen == _roundGen && st.StrafeHandle == id) ReleaseSideStep(st);
            }, TimerFlags.STOP_ON_MAPCHANGE);
        }, TimerFlags.STOP_ON_MAPCHANGE);
        return true;
    }

    private void ReleaseSideStep(BotRoundState st)
    {
        long id = st.StrafeHandle;
        st.StrafeHandle = 0;
        st.Jiggling = false;
        _arbiter.Release(st.Slot, BotResource.Movement, OwnStep);
        if (id == 0 || _api == null) return;
        try { _api.CancelUsercmdMovement(st.Slot, id); }
        catch (Exception ex) { WarnApi("CancelUsercmdMovement", st.Slot, ex); }
    }

    // ==================================================================
    // Realistic team comms & callouts
    // ==================================================================

    private string Pick(params string[] options) => options[_rng.Next(options.Length)];

    private static string PlaceNameOf(CCSPlayerController? p)
    {
        if (p == null || !p.IsValid) return "";
        try
        {
            var raw = p.PlayerPawn.Value?.LastPlaceName;
            return FormatPlace(raw);
        }
        catch { return ""; }
    }

    private static string PlaceNameNear(Vector3 pos, List<Unit> units)
    {
        Unit? closest = null;
        float best = 650f;
        foreach (var u in units)
        {
            float d = Vector3.Distance(u.Pos, pos);
            if (d < best) { best = d; closest = u; }
        }
        return closest is { } c ? PlaceNameOf(c.Ctrl) : "";
    }

    // Converts Valve's CamelCase/underscore NAV place tokens ("BombsiteA", "TopofMid") into natural callouts ("A site", "top mid").
    private static string FormatPlace(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Trim();
        if (s.Equals("None", StringComparison.OrdinalIgnoreCase) || s.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) return "";
        return s switch
        {
            "BombsiteA" => "A site",
            "BombsiteB" => "B site",
            "CTSpawn" => "CT spawn",
            "TSpawn" => "T spawn",
            "TopofMid" or "TopMid" => "top mid",
            "Middle" => "mid",
            "MidDoors" => "mid doors",
            "LongA" => "A long",
            "ShortA" => "A short",
            "Catwalk" => "cat",
            "Apartments" => "apps",
            "BDoors" => "B doors",
            "UpperTunnel" => "upper tuns",
            "LowerTunnel" => "lower tuns",
            "DoubleDoors" => "double doors",
            _ => CleanPlaceToken(s)
        };
    }

    private static string CleanPlaceToken(string s)
    {
        if (s.Contains(' ')) return s;
        s = s.Replace('_', ' ');
        var chars = new List<char>(s.Length + 4);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (i > 0 && char.IsUpper(c) && char.IsLower(s[i - 1])) chars.Add(' ');
            chars.Add(c);
        }
        return new string(chars.ToArray()).Trim();
    }

    private static string PrettyWeapon(string w) => w.ToLowerInvariant() switch
    {
        "ak47" => "AK",
        "m4a1_silencer" => "M4A1-S",
        "m4a1" => "M4",
        "awp" => "AWP",
        "ssg08" => "Scout",
        "deagle" => "Deagle",
        "galilar" => "Galil",
        "famas" => "FAMAS",
        "aug" => "AUG",
        "sg556" => "Krieg",
        "mp9" => "MP9",
        "mac10" => "MAC-10",
        "p90" => "P90",
        "usp_silencer" => "USP",
        "glock" => "Glock",
        "p250" => "P250",
        "tec9" => "Tec-9",
        "fiveseven" => "Five-SeveN",
        _ => w
    };

    private void SchedulePreRoundComms(List<CCSPlayerController> tBots, List<CCSPlayerController> ctBots, TeamBuy? tBuy, TeamBuy? ctBuy)
    {
        if (_chatLevel == 0 && !_voiceEnabled && !_allChatEnabled) return;
        int gen = _roundGen;
        AddTimer(0.75f, () =>
        {
            if (gen != _roundGen || !IsEnabled) return;
            if (_roundNo == 1 && _allChatEnabled)
            {
                var greeter = tBots.Concat(ctBots).FirstOrDefault(b => b.IsValid && b.PawnIsAlive);
                if (greeter != null && _rng.NextDouble() < 0.75) AllChat(greeter, Pick("glhf", "gl hf", "hf"));
            }
            AnnounceTeamPlan(tBots, isCt: false, _curTTactic, _funT, tBuy, _tTier);
            AnnounceTeamPlan(ctBots, isCt: true, _curCtTactic, _funCt, ctBuy, _ctTier);
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    private void AnnounceTeamPlan(List<CCSPlayerController> team, bool isCt, string tactic, string? fun, TeamBuy? buy, RankTier tier)
    {
        var alive = team.Where(b => b.IsValid && b.PawnIsAlive).ToList();
        if (alive.Count == 0) return;

        if (fun != null)
        {
            TeamCall(alive, FunCall(fun), ChatPriority.High, cue: VoiceCue.Go);
            return;
        }

        // Pre-round macro call probability scales with rank (Low queues are quieter/less structured; High/Pro call almost every round).
        double callProb = _chatLevel >= 2 ? 1.0 : tier switch
        {
            RankTier.Low => 0.45,
            RankTier.Mid => 0.72,
            RankTier.High => 0.88,
            _ => 0.95
        };

        if (_rng.NextDouble() < callProb)
        {
            string macroLine = MacroCall(isCt, tactic, buy, tier);
            VoiceCue planCue = tactic switch
            {
                "Aggro_Rush" or "Fast_Exec" or "Aggro_Info" or "Double_Aggro" => VoiceCue.Go,
                "Heavy_Anchor" or "Anti_Eco_Long" or "Slow_Contact" or "Passive_Retake" => VoiceCue.Hold,
                "Gamble_Stack" or "Split_Mid" => VoiceCue.Regroup,
                _ => VoiceCue.Go
            };
            TeamCall(alive, macroLine, ChatPriority.Normal, cue: planCue);
        }

        // Follow-up role/eco calls (staggered slightly so chat reads like real teammates answering the IGL).
        int gen = _roundGen;
        if (buy?.HeroSlot is { } heroSlot)
        {
            var hero = alive.FirstOrDefault(b => b.Slot == heroSlot);
            if (hero != null)
                AddTimer(1.5f, () => { if (gen == _roundGen && hero.IsValid) TeamChat(hero, Pick("buying hero AK, trade off me", "got hero AK, play off my contact"), ChatPriority.High, cue: VoiceCue.Go); }, TimerFlags.STOP_ON_MAPCHANGE);
        }
        else if (buy is { ShouldEco: true, EcoBreakers.Count: > 0 })
        {
            var breaker = alive.FirstOrDefault(b => b.Slot == buy.EcoBreakers[0]);
            if (breaker != null && _rng.NextDouble() < 0.80)
            {
                // Strat-ignored drama: IGL or disciplined teammate calls out the eco-breaker by name, and they fire back!
                var caller = alive
                    .Where(b => b.Slot != breaker.Slot && _identities.TryGetValue(b.Slot, out var cid) && !cid.Personality.IgnoresTeamCalls)
                    .OrderBy(b => _identities[b.Slot].Personality.Id == "igl_captain" ? 0 : 1)
                    .FirstOrDefault();
                if (caller != null && tier != RankTier.Pro)
                {
                    string bName = breaker.PlayerName;
                    AddTimer(1.3f, () =>
                    {
                        if (gen == _roundGen && caller.IsValid)
                        {
                            if (_identities.TryGetValue(caller.Slot, out var cid)) cid.TiltLevel = Math.Min(2, cid.TiltLevel + 1);
                            TeamChat(caller, Pick(
                                $"{bName} we said ECO",
                                $"why are you buying {bName}??",
                                $"bro listen to the call {bName}",
                                $"nice eco {bName}...",
                                $"stop forcing every round {bName}"), ChatPriority.Normal, cue: VoiceCue.Negative);
                        }
                    }, TimerFlags.STOP_ON_MAPCHANGE);
                    AddTimer(2.6f, () =>
                    {
                        if (gen == _roundGen && breaker.IsValid)
                            TeamChat(breaker, Pick("relax i got this", "trust the deagle", "my money my buy", "watch me get 2", "i'm feeling it"), ChatPriority.Normal);
                    }, TimerFlags.STOP_ON_MAPCHANGE);
                }
                else
                {
                    AddTimer(1.6f, () => { if (gen == _roundGen && breaker.IsValid) TeamChat(breaker, Pick("forcing this one, trust", "nah i'm buying deagle", "force buy, going in"), ChatPriority.Normal, cue: VoiceCue.Negative); }, TimerFlags.STOP_ON_MAPCHANGE);
                }
            }
        }
        else if (!isCt && tactic == "Lurk_Split")
        {
            var lurk = alive.FirstOrDefault(b => _round.TryGetValue(b.Slot, out var s) && s.IsLurkSplit);
            if (lurk != null && _rng.NextDouble() < 0.70)
                AddTimer(1.6f, () => { if (gen == _roundGen && lurk.IsValid) TeamChat(lurk, Pick("i'll lurk flank, you 4 hit", "cutting rotates, go when ready", "lurking off-site"), ChatPriority.Normal, cue: VoiceCue.Hold); }, TimerFlags.STOP_ON_MAPCHANGE);
        }
        else if (!isCt && tactic == "Fake_Hit")
        {
            var decoy = alive.FirstOrDefault(b => _round.TryGetValue(b.Slot, out var s) && s.IsDecoy);
            if (decoy != null && _rng.NextDouble() < 0.70)
                AddTimer(1.6f, () => { if (gen == _roundGen && decoy.IsValid) TeamChat(decoy, Pick("i'll make noise and sell the fake", "throwing fake util early, get ready to hit"), ChatPriority.Normal, cue: VoiceCue.Go); }, TimerFlags.STOP_ON_MAPCHANGE);
        }

        // Tilted teammate vents during freeze time (0-4 start, cold streak, or loss streak) + teammate reply!
        if (tier != RankTier.Pro && _rng.NextDouble() < 0.55)
        {
            var tiltedBot = alive
                .Where(b => _identities.TryGetValue(b.Slot, out var bid) && bid.TiltLevel >= 1 && _roundNo - bid.LastTiltChatRound >= 3)
                .OrderByDescending(b => _identities[b.Slot].TiltLevel)
                .FirstOrDefault();
            if (tiltedBot != null && _identities.TryGetValue(tiltedBot.Slot, out var tid))
            {
                tid.LastTiltChatRound = _roundNo;
                string vent = tid.MatchKills == 0 && tid.MatchDeaths >= 3
                    ? Pick($"i'm 0-{tid.MatchDeaths}, my bullets are ghosts", "can't buy a kill today", "actually cursed this game")
                    : tid.LossStreak >= 3
                    ? Pick("can we play together pls", "everyone dying dry every round", "nobody trading me")
                    : Pick("my shots aren't registering", "64 tick vibes", "so unlucky today");
                AddTimer(2.2f, () =>
                {
                    if (gen != _roundGen || !tiltedBot.IsValid) return;
                    if (!TeamChat(tiltedBot, vent, ChatPriority.Normal)) return;
                    // Another teammate either calms them down or playfully roasts them!
                    var responder = alive.FirstOrDefault(b => b.Slot != tiltedBot.Slot && b.IsValid);
                    if (responder != null && _identities.TryGetValue(responder.Slot, out var rid) && _rng.NextDouble() < 0.65)
                    {
                        string tName = tiltedBot.PlayerName;
                        string reply = rid.Personality.IsEgo
                            ? Pick($"wake up {tName}", $"turn your monitor on {tName}", $"{tName} u playing on a trackpad?")
                            : Pick("all good bro, play off me", "reset mental, totally winnable", "just throw util, we got this");
                        AddTimer(1.5f, () => { if (gen == _roundGen && responder.IsValid) TeamChat(responder, reply, ChatPriority.Normal); }, TimerFlags.STOP_ON_MAPCHANGE);
                    }
                }, TimerFlags.STOP_ON_MAPCHANGE);
            }
        }
    }

    private void AnnounceRoundEndReactions(List<CCSPlayerController> allBots, bool tWon, bool hadTClutch, bool hadCtClutch)
    {
        var winners = allBots.Where(b => b.IsValid && (b.Team == CsTeam.Terrorist) == tWon).ToList();
        var losers = allBots.Where(b => b.IsValid && (b.Team == CsTeam.Terrorist) != tWon).ToList();

        // Halftime "gh" in all-chat (standard MR12 halftime at round 12)
        if (_roundNo == 12 && _allChatEnabled && allBots.Count > 0)
        {
            var speaker = allBots[_rng.Next(allBots.Count)];
            if (speaker.IsValid) AllChat(speaker, Pick("gh", "good half"));
        }

        if (winners.Count > 0)
        {
            bool wonClutch = tWon ? hadTClutch : hadCtClutch;
            if (wonClutch || _rng.NextDouble() < 0.38)
            {
                var w = winners[_rng.Next(winners.Count)];
                string msg = wonClutch
                    ? Pick("CLUTCH!!", "wp!!", "huge clutch!", "lets gooo")
                    : Pick("nice", "wp", "clean round", "gj", "good round");
                TeamChat(w, msg, ChatPriority.Normal, cue: VoiceCue.RoundWin);
            }

            // Friendly all-chat banter after clutches or streaks (ego/aggressive bots, non-Pro tiers).
            RankTier winTier = tWon ? _tTier : _ctTier;
            if (winTier != RankTier.Pro && _roundNo - _lastAllChatRound >= 2)
            {
                var talker = winners.FirstOrDefault(b => _identities.TryGetValue(b.Slot, out var wid) && (wid.Personality.IsEgo || wid.Personality.Style == "aggressive"))
                          ?? winners[_rng.Next(winners.Count)];
                if (wonClutch && _rng.NextDouble() < 0.55)
                    AllChatWithReply(talker, Pick("gn", "too easy", "sweaty", "sit down", "?", "diff", "close one"));
                else if (_rng.NextDouble() < 0.14)
                    AllChatWithReply(talker, Pick("is this warmup?", "wake up guys", "free elo", "too clean"));
            }
        }

        if (losers.Count > 0)
        {
            bool lostClutch = tWon ? hadCtClutch : hadTClutch;
            if (lostClutch && _rng.NextDouble() < 0.75)
            {
                var l = losers[_rng.Next(losers.Count)];
                TeamChat(l, Pick("nt", "nt bro", "so close, nt", "unlucky, nt"), ChatPriority.Normal);
            }
            else if (_rng.NextDouble() < 0.28)
            {
                var l = losers[_rng.Next(losers.Count)];
                int streak = _identities.TryGetValue(l.Slot, out var id) ? id.LossStreak : 0;
                int tilt = id?.TiltLevel ?? 0;
                string msg = tilt >= 2
                    ? Pick("bro how do we lose that", "my mental is gone", "gg go next", "actually unwinnable")
                    : streak >= 3
                    ? Pick("reset mental, winnable", "unlucky, let's play together next", "eco and reset")
                    : Pick("unlucky", "all good, next round", "reset, we got this");
                TeamChat(l, msg, ChatPriority.Normal);
            }
        }
    }

    private void AnnounceMatchEnd()
    {
        if (!_allChatEnabled) return;
        var bots = GetBots().Where(b => b.IsValid).ToList();
        if (bots.Count == 0) return;
        var first = bots[_rng.Next(bots.Count)];
        AllChat(first, Pick("gg", "gg wp", "ggs", "gg close"), force: true);
    }

    private void AllChatWithReply(CCSPlayerController bot, string message)
    {
        if (!AllChat(bot, message)) return;
        if (_rng.NextDouble() >= 0.45) return;

        var enemyTeam = bot.Team == CsTeam.Terrorist ? CsTeam.CounterTerrorist : CsTeam.Terrorist;
        var rival = GetBots().FirstOrDefault(b => b.IsValid && b.Team == enemyTeam);
        if (rival == null) return;

        int roundAtSend = _roundNo;
        AddTimer(Between(1.2, 2.2), () =>
        {
            if (!IsEnabled || !rival.IsValid || Math.Abs(_roundNo - roundAtSend) > 1) return;
            AllChat(rival, Pick("scoreline check", "relax it's just premier", "copium", "talk when you win a round", "?", "sure bro"), force: true);
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    private bool AllChat(CCSPlayerController bot, string message, bool force = false, IReadOnlyDictionary<string, string>? tokens = null)
    {
        if (!_allChatEnabled || string.IsNullOrWhiteSpace(message) || !bot.IsValid) return false;
        if (!force && _roundNo - _lastAllChatRound < 2) return false;
        _lastAllChatRound = _roundNo;
        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || p.IsBot || p.IsHLTV) continue;
            p.PrintToChat($" {ChatColors.Default}{bot.PlayerName}: {Localize(p, message, tokens)}");
        }
        Log($"allchat [{bot.Team}] {bot.PlayerName}: {English(message, tokens)}");
        return true;
    }

    // Plays a verified native CS2 agent radio voiceline (sas.* / phoenix.* from pak01_dir.vpk) directly to human teammates.
    private void PlayTeamVoice(CCSPlayerController bot, VoiceCue cue, bool allowInClutch = false)
    {
        if (!_voiceEnabled || cue == VoiceCue.None || !bot.IsValid) return;
        if (bot.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist)) return;
        bool isCt = bot.Team == CsTeam.CounterTerrorist;

        bool silence = isCt ? _ctClutchSilence : _tClutchSilence;
        int clutchSlot = isCt ? _ctClutchSlot : _tClutchSlot;
        if (silence && cue != VoiceCue.Clutch && !(allowInClutch && bot.Slot == clutchSlot)) return;

        float now = Server.CurrentTime;
        float last = isCt ? _lastVoiceCt : _lastVoiceT;
        if (now - last < 2.2f) return;

        string? evt = PickVoiceEvent(isCt, cue);
        if (evt == null) return;

        if (isCt) _lastVoiceCt = now; else _lastVoiceT = now;
        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || p.IsBot || p.IsHLTV || p.Team != bot.Team) continue;
            try
            {
                var filter = new RecipientFilter();
                filter.Add(p);
                CBaseEntity target = p.PlayerPawn.Value is { IsValid: true } pawn ? pawn : p;
                target.EmitSound(evt, filter, 0.85f);
            }
            catch (Exception ex) { WarnApi("EmitSound", p.Slot, ex); }
        }
    }

    // Every soundevent name below is verified directly against CS2 pak01_dir.vpk (game_sounds_sas & game_sounds_phoenix).
    private string? PickVoiceEvent(bool isCt, VoiceCue cue) => isCt ? cue switch
    {
        VoiceCue.Go => Pick("sas.peptalk01", "sas.peptalk04", "sas.peptalk06", "sas.affirmative01", "sas.affirmative02"),
        VoiceCue.Hold => Pick("sas.radiobothold01", "sas.radiobothold02", "sas.waitinghere01", "sas.waitinghere02", "sas.inposition01"),
        VoiceCue.Fallback => Pick("sas.radiobotfallback01", "sas.radiobotfallback02", "sas.radiobotfallback03"),
        VoiceCue.Regroup => Pick("sas.radiobotregroup01", "sas.radiobotregroup02", "sas.radiobotregroup03"),
        VoiceCue.OnMyWay => Pick("sas.onmyway01", "sas.onmyway02", "sas.onmyway03", "sas.onmyway04"),
        VoiceCue.Defusing => Pick("sas.defusingbomb01", "sas.defusingbomb02", "sas.defusingbomb03", "sas.defusingbomb04"),
        VoiceCue.CoverMe => Pick("sas.coverme01", "sas.coverme02", "sas.coverme03"),
        VoiceCue.Blinded => Pick("sas.blinded01", "sas.blinded02", "sas.blinded03", "sas.blinded04"),
        VoiceCue.SniperWarning => Pick("sas.sniperwarning01", "sas.sniperwarning02", "sas.sniperwarning03", "sas.sniperwarning04"),
        VoiceCue.Contact => Pick("sas.help01", "sas.help02", "sas.heardnoise01", "sas.heardnoise02"),
        VoiceCue.Clutch => Pick("sas.lastmanstanding01", "sas.lastmanstanding02", "sas.lastmanstanding03"),
        VoiceCue.NiceShot => Pick("sas.niceshot01", "sas.niceshot02", "sas.niceshot03", "sas.niceshot04"),
        VoiceCue.Thanks => Pick("sas.thanks01", "sas.thanks02", "sas.thanks04"),
        VoiceCue.Negative => Pick("sas.negative01", "sas.negative02", "sas.disagree01"),
        VoiceCue.BombTicking => Pick("sas.bombtickingdown01", "sas.bombtickingdown02", "sas.radiobottime01"),
        VoiceCue.RoundWin => Pick("sas.radiobotendclean01", "sas.radiobotendsolid01", "sas.onarollbrag01", "sas.onarollbrag02"),
        _ => null
    } : cue switch
    {
        VoiceCue.Go => Pick("phoenix.radio_letsgo01", "phoenix.radio_letsgo02", "phoenix.radio_letsgo03", "phoenix.radio_locknload01", "phoenix.radio_followme01"),
        VoiceCue.Hold => Pick("phoenix.radiobothold01", "phoenix.radiobothold02", "phoenix.waitinghere01", "phoenix.inposition01"),
        VoiceCue.Fallback => Pick("phoenix.radiobotfallback01", "phoenix.radiobotfallback02", "phoenix.radiobotfallback03"),
        VoiceCue.Regroup => Pick("phoenix.radiobotregroup01", "phoenix.radiobotregroup02", "phoenix.radiobotregroup03"),
        VoiceCue.OnMyWay => Pick("phoenix.onmyway01", "phoenix.onmyway02", "phoenix.onmyway03", "phoenix.onmyway04"),
        VoiceCue.Planting => Pick("phoenix.plantingbomb01", "phoenix.plantingbomb02", "phoenix.plantingbomb03", "phoenix.goingtoplantbomb01"),
        VoiceCue.CoverMe => Pick("phoenix.coverme01", "phoenix.coverme02", "phoenix.coverme03"),
        VoiceCue.Blinded => Pick("phoenix.blinded01", "phoenix.blinded05", "phoenix.blinded06"),
        VoiceCue.SniperWarning => Pick("phoenix.sniperwarning01", "phoenix.sniperwarning02", "phoenix.sniperwarning03"),
        VoiceCue.Contact => Pick("phoenix.radio_enemyspotted01", "phoenix.radio_enemyspotted02", "phoenix.radio_needbackup01", "phoenix.radio_takingfire01"),
        VoiceCue.Clutch => Pick("phoenix.lastmanstanding01", "phoenix.lastmanstanding02", "phoenix.lastmanstanding03"),
        VoiceCue.NiceShot => Pick("phoenix.niceshot01", "phoenix.niceshot02", "phoenix.niceshot03", "phoenix.niceshot04"),
        VoiceCue.Thanks => Pick("phoenix.thanks01", "phoenix.thanks02", "phoenix.thanks04"),
        VoiceCue.Negative => Pick("phoenix.negative01", "phoenix.negative02", "phoenix.disagree01"),
        VoiceCue.BombTicking => Pick("phoenix.bombtickingdown01", "phoenix.bombtickingdown02", "phoenix.bombtickingdown03"),
        VoiceCue.RoundWin => Pick("phoenix.radiobotendclean01", "phoenix.radiobotendsolid01", "phoenix.onarollbrag01", "phoenix.onarollbrag02"),
        _ => null
    };

    private string MacroCall(bool isCt, string tactic, TeamBuy? buy, RankTier tier)
    {
        string ecoPrefix = "";
        if (buy != null)
        {
            if (buy.IsPistol) ecoPrefix = Pick("pistol round — ", "pistol, ");
            else if (buy.ShouldEco) ecoPrefix = buy.HeroSlot != null
                ? Pick("hero AK eco — ", "eco around hero rifle, ")
                : Pick("full eco, ", "save round — ", "eco, ");
        }

        string plan = isCt ? tactic switch
        {
            "Standard_Hold" => Pick("standard hold, play off contact", "default setup, don't over-rotate", "play standard, trade kills"),
            "Passive_Retake" => Pick("play passive, stay alive for retake", "give site if needed, full retake together", "don't die solo, play retake"),
            "Aggro_Info" => Pick("early info push, flash and spot", "fight for early map control", "push for info, fall back on contact"),
            "Heavy_Anchor" => Pick("anchor hard, no early rotates", "hold your sites, wait for bomb", "lock sites down, don't over-rotate"),
            "Gamble_Stack" => Pick("gamble stack one site, play close", "heavy stack, commit to the read", "stack up and trade everything"),
            "Anti_Eco_Long" => Pick("anti-eco, hold long angles, don't push", "they're eco, play range and use util", "respect pistols, long fights only"),
            "Double_Aggro" => Pick("two push early for info, rest anchor", "double aggro early, trade it", "pair up for early map control"),
            _ => "standard hold"
        } : tactic switch
        {
            "Default" => Pick("standard default, hold for CT pushes", "spread out default, play for picks", "default first, gather info"),
            "Fast_Exec" => Pick("fast exec, pop util and go", "group up, fast hit on flashes", "quick execute, trade each other"),
            "Slow_Contact" => Pick("slow contact, walk up till first duel", "no noise, play for contact", "walk in quiet, explode on contact"),
            "Split_Mid" => Pick("take mid first, then split site", "fight mid control into split", "mid control, pinch the site"),
            "Aggro_Rush" => Pick("fast rush, don't stop!", "full send, flash and run it down", "rush together, keep W pressed"),
            "Fake_Hit" => Pick("fake one side, pull rotates then hit open", "make noise early, sell the fake", "utility fake then wrap"),
            "Lurk_Split" => Pick("4 hit together, lurk cuts rotates", "main pack exec, one lurk deep", "4-1 split, lurk catches rotators"),
            "Late_Exec" => Pick("slow default, drain util, late exec", "burn time, hit late under 40s", "condition early, late crunch"),
            _ => "play default"
        };

        if (tier == RankTier.Low && ecoPrefix.Length == 0 && _rng.NextDouble() < 0.35)
            return isCt ? Pick("just hold sites", "watch mid guys", "don't die early") : Pick("go together guys", "rush or default?", "let's hit fast");
        return ecoPrefix + plan;
    }

    private bool TeamChat(CCSPlayerController bot, string message, ChatPriority priority = ChatPriority.Normal, bool allowInClutch = false, VoiceCue cue = VoiceCue.None, IReadOnlyDictionary<string, string>? tokens = null)
    {
        if (string.IsNullOrWhiteSpace(message) || !bot.IsValid || !_identities.TryGetValue(bot.Slot, out var id))
            return false;
        if (_chatLevel == 0)
        {
            if (cue != VoiceCue.None) PlayTeamVoice(bot, cue, allowInClutch);
            return false;
        }

        bool isCt = bot.Team == CsTeam.CounterTerrorist;
        if (bot.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist)) return false;

        // Enforce realistic CS2 clutch radio silence for teammates!
        bool silence = isCt ? _ctClutchSilence : _tClutchSilence;
        int clutchSlot = isCt ? _ctClutchSlot : _tClutchSlot;
        if (silence && priority != ChatPriority.ClutchHandoff)
        {
            if (!(allowInClutch && bot.Slot == clutchSlot)) return false;
        }

        float now = Server.CurrentTime;
        _round.TryGetValue(bot.Slot, out var st);

        if (_chatLevel == 1 && priority != ChatPriority.ClutchHandoff)
        {
            float teamGap = priority switch { ChatPriority.High => 1.2f, ChatPriority.Normal => 2.4f, _ => 5.0f };
            float lastTeam = isCt ? _lastTeamChatCt : _lastTeamChatT;
            int teamCount = isCt ? _teamChatCountCt : _teamChatCountT;
            int maxTeam = priority == ChatPriority.High ? 7 : 5;
            if (now - lastTeam < teamGap || teamCount >= maxTeam) return false;

            if (st != null)
            {
                float botGap = (priority == ChatPriority.High ? 4.0f : 8.5f) / (float)Math.Clamp(id.Personality.CommChattiness, 0.4, 2.0);
                int maxBot = priority == ChatPriority.High ? 3 : 2;
                if (now - st.LastChatAt < botGap || st.ChatLinesThisRound >= maxBot) return false;
            }
        }

        if (st != null) { st.LastChatAt = now; st.ChatLinesThisRound++; }
        id.LastChatRound = _roundNo;
        if (isCt) { _lastTeamChatCt = now; _teamChatCountCt++; }
        else { _lastTeamChatT = now; _teamChatCountT++; }

        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || p.IsBot || p.IsHLTV || p.Team != bot.Team) continue;
            p.PrintToChat($" {ChatColors.Grey}(team) {ChatColors.Default}{bot.PlayerName}: {Localize(p, message, tokens)}");
        }
        if (cue != VoiceCue.None) PlayTeamVoice(bot, cue, allowInClutch);
        Log($"chat [{bot.Team}] {bot.PlayerName}: {English(message, tokens)}");
        return true;
    }

    // A call for the whole team: the IGL speaks if possible, otherwise the most vocal teammate off cooldown.
    private void TeamCall(IEnumerable<CCSPlayerController> team, string message, ChatPriority priority = ChatPriority.Normal, VoiceCue cue = VoiceCue.None)
    {
        var speakers = team
            .Where(b => _identities.TryGetValue(b.Slot, out var id) && !id.Personality.IgnoresTeamCalls)
            .OrderBy(b => _identities[b.Slot].Personality.Id == "igl_captain" ? 0 : 1)
            .ThenByDescending(b => _identities[b.Slot].Personality.CommChattiness)
            .ToList();
        foreach (var bot in speakers)
            if (TeamChat(bot, message, priority, cue: cue)) return;
    }

    // ==================================================================
    // Bandit learning
    // ==================================================================

    private string PickTactic(string map, string rank, string side, string[] pool, double cExplore)
    {
        int totalPlays = 0;
        foreach (var t in pool)
            if (_arms.TryGetValue($"{map}|{rank}|{side}|{t}", out var arm)) totalPlays += arm.Plays;
        var unplayed = pool.Where(t => !_arms.TryGetValue($"{map}|{rank}|{side}|{t}", out var a) || a.Plays == 0).ToList();
        if (unplayed.Count > 0) return unplayed[_rng.Next(unplayed.Count)];

        string best = pool[0];
        double bestScore = double.NegativeInfinity;
        double logN = Math.Log(Math.Max(2, totalPlays));
        foreach (var t in pool)
        {
            var arm = _arms[$"{map}|{rank}|{side}|{t}"];
            double ucb = (double)arm.Wins / arm.Plays + cExplore * Math.Sqrt(logN / arm.Plays) + _rng.NextDouble() * 0.15;
            if (ucb > bestScore) { bestScore = ucb; best = t; }
        }
        return best;
    }

    private void RecordArm(string map, string rank, string side, string tactic, bool won)
    {
        string key = $"{map}|{rank}|{side}|{tactic}";
        if (!_arms.TryGetValue(key, out var arm)) _arms[key] = arm = new TacticArm();
        arm.Plays++;
        if (won) arm.Wins++;
    }

    // ==================================================================
    // Files
    // ==================================================================

    private void LoadPersonalities()
    {
        _personalities = new List<PersonalitySpec>();
        _byId = new Dictionary<string, PersonalitySpec>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var options = new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
            using var doc = JsonDocument.Parse(File.ReadAllText(PersonalitiesPath), options);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                throw new JsonException("top level must be an array of personalities");
            int index = 0;
            foreach (var element in doc.RootElement.EnumerateArray()) AddPersonality(element, index++);
        }
        catch (Exception ex) { Log($"ERROR personalities.json could not be loaded: {ex.Message}"); }

        if (_personalities.Count > 0) return;
        Log("ERROR no usable personality found, every bot plays the built-in allrounder");
        var fallback = new PersonalitySpec
        {
            Id = "rifler_neutral", Name = "Allrounder", Role = "rifler",
            CtWeaponPref = ["m4a1_silencer", "m4a1"], TWeaponPref = ["ak47", "galilar"]
        };
        _personalities.Add(fallback);
        _byId[fallback.Id] = fallback;
    }

    private void AddPersonality(JsonElement element, int index)
    {
        PersonalitySpec? p;
        try { p = element.Deserialize<PersonalitySpec>(); }
        catch (JsonException ex) { Log($"ERROR personalities.json entry #{index} skipped: {ex.Message}"); return; }

        if (p == null || string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Role))
        {
            Log($"ERROR personalities.json entry #{index} skipped: 'id' and 'role' must not be empty");
            return;
        }
        p.Id = p.Id.Trim();
        p.Role = p.Role.Trim().ToLowerInvariant();
        if (_byId.ContainsKey(p.Id)) { Log($"WARNING personalities.json entry #{index} skipped: duplicate id '{p.Id}'"); return; }
        if (!CoreRoles.Contains(p.Role)) Log($"WARNING personality '{p.Id}' has unknown role '{p.Role}' (expected {string.Join("/", CoreRoles)})");

        // Explicit nulls in the JSON overwrite the property defaults.
        p.Name = string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name;
        p.Style ??= "neutral";
        p.Description ??= "";
        p.Temperament = string.IsNullOrWhiteSpace(p.Temperament) ? "team" : p.Temperament.Trim().ToLowerInvariant();
        p.CtWeaponPref = CleanWeapons(p.CtWeaponPref);
        p.TWeaponPref = CleanWeapons(p.TWeaponPref);
        p.ForceWeaponPref = CleanWeapons(p.ForceWeaponPref);
        p.CtForceWeaponPref = CleanWeapons(p.CtForceWeaponPref);
        WarnUnknownWeapons(p.Id, "ctWeaponPref", p.CtWeaponPref);
        WarnUnknownWeapons(p.Id, "tWeaponPref", p.TWeaponPref);
        WarnUnknownWeapons(p.Id, "forceWeaponPref", p.ForceWeaponPref);
        WarnUnknownWeapons(p.Id, "ctForceWeaponPref", p.CtForceWeaponPref);
        if (p.ExtraFields is { Count: > 0 } extra)
            Log($"WARNING personality '{p.Id}' has unknown properties (typo? names are case-sensitive): {string.Join(", ", extra.Keys)}");
        if (p.FocusScale <= 0f) p.FocusScale = 1.0f;
        p.BurstScale = Math.Clamp(p.BurstScale, 0.3, 3.0);
        p.CrouchDuelScale = Math.Clamp(p.CrouchDuelScale, 0.0, 3.0);
        p.StrafeDuelScale = Math.Clamp(p.StrafeDuelScale, 0.0, 3.0);
        p.JiggleScale = Math.Clamp(p.JiggleScale, 0.0, 3.0);
        p.FakePlayScale = Math.Clamp(p.FakePlayScale, 0.0, 3.0);
        p.ClutchScale = Math.Clamp(p.ClutchScale, 0.0, 3.0);
        p.CommChattiness = Math.Clamp(p.CommChattiness, 0.0, 3.0);

        _personalities.Add(p);
        _byId[p.Id] = p;
    }

    private static string[] CleanWeapons(string[]? weapons) =>
        weapons?.Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => w.Trim().ToLowerInvariant()).ToArray() ?? [];

    private static void WarnUnknownWeapons(string id, string field, string[] weapons)
    {
        foreach (var w in weapons.Where(w => !IsKnownWeapon(w)))
            Log($"WARNING personality '{id}' has unknown weapon '{w}' in {field} (typo? expected names like ak47, m4a1_silencer, deagle)");
    }

    private void LoadState()
    {
        if (!File.Exists(StatePath)) return;
        try
        {
            var raw = JsonSerializer.Deserialize<Dictionary<string, TacticArm?>>(File.ReadAllText(StatePath)) ?? new();
            _arms = raw.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value!);
        }
        catch (Exception ex)
        {
            _arms = new();
            Log($"WARNING tactics_state.json unreadable, learning starts from zero: {ex.Message}");
            try
            {
                File.Copy(StatePath, StatePath + ".bak", overwrite: true);
                Log("The unreadable file was kept as tactics_state.json.bak");
            }
            catch (Exception copyEx) { Log($"WARNING tactics_state.json.bak not written: {copyEx.Message}"); }
        }
    }

    private void SaveState()
    {
        // Write and rename, so a crash mid-write never leaves a truncated state file.
        string tmp = StatePath + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(_arms, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, StatePath, overwrite: true);
        }
        catch (Exception ex) { Log($"WARNING tactics_state.json not saved: {ex.Message}"); }
    }
}
