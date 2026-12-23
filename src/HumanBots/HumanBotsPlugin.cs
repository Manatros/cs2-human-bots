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
    public int LastChatRound { get; set; } = -99;
}

public sealed class TacticArm
{
    public int Plays { get; set; }
    public int Wins { get; set; }
}

internal enum HoldKind { None, Smoke, Abort, Save }

// Micro-decision state of one bot, valid for a single round.
internal sealed class BotRoundState
{
    public required int Slot { get; init; }
    public required bool IsCt { get; init; }
    public required RankSpec Rank { get; init; }
    public required PersonalitySpec Pers { get; init; }
    public RankTier Tier => HumanBotsPlugin.TierOf(Rank.Elo);
    public double FunSmokePush { get; init; }

    // Profile layers (0..100 scale), combined in RefreshProfile
    public float BaseAgg { get; init; }
    public float BaseTw { get; init; }
    public float PlantAgg { get; set; }
    public float PlantTw { get; set; }
    public float AbortUntil { get; set; }
    public float RotateUntil { get; set; }
    public bool Stubborn { get; set; }

    public bool KnifeLocked { get; set; }
    public float KnifeUntil { get; set; }

    public HoldKind Hold { get; set; }
    public long MoveId { get; set; } = -1;
    public long WalkId { get; set; } = -1;
    public float HoldUntil { get; set; }
    public float HoldEnemyDist { get; set; }

    public HashSet<int> SmokesDecided { get; } = new();
    public bool SaveRolled { get; set; }

    public int Shots { get; set; }
    public int BurstCap { get; set; }
    public float LastShotAt { get; set; } = -10f;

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

internal sealed class TeamBuy
{
    public required bool IsCt { get; init; }
    public required bool IsPistol { get; init; }
    public required bool ShouldEco { get; init; }
    public string? Fun { get; init; }
    public bool AwpTaken { get; set; }
    public int Kits { get; set; }
    public HashSet<int> GotDrop { get; } = new();
}

public class HumanBotsPlugin : BasePlugin
{
    public override string ModuleName => "HumanBots";
    public override string ModuleVersion => "1.1.0";
    public override string ModuleAuthor => "Manatros";
    public override string ModuleDescription => "Human-calibrated ranked CS2 bots (Premier 5k-25k, Comp S2-GE, Pro) with 19 extensible JSON personalities, mixed-rank 5-stacks, human micro-decisions and per-round bandit learning.";

    private static readonly PluginCapability<IBotControllerApi> BotCtrlCap = new("botcontroller:api");
    private IBotControllerApi? _api;
    private bool _apiMissingLogged;
    private readonly Random _rng = new();

    private RankSpec? _defaultRank;
    private string[]? _teamTRanks;
    private string[]? _teamCtRanks;
    private bool _tStackDirty;
    private bool _ctStackDirty;
    private bool _chatEnabled = true;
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
    private int _roundNo;

    // ---- round-scoped state, always cleared through EndRoundControl ----
    private readonly Dictionary<int, BotRoundState> _round = new();
    private readonly List<ActiveSmoke> _smokes = new();
    private readonly List<(float At, Vector3 Pos)> _tDeaths = new();
    private CssTimer? _monitor;
    private int _roundGen; // invalidates timer callbacks that belong to an older round
    private bool _bombPlanted;
    private Vector3? _bombPos;
    private bool _abortRolled;
    private int _contactCount;
    private int _contactLastSlot = -1;
    private float _contactFirstAt;
    private float _contactLastAt;
    private Vector3 _contactPos;
    private bool _contactHandled;
    private float _timescale = 1f;
    private List<Unit> _cachedUnits = [];

    // ---- combat movement counters, per match ----
    private int _crouchDips;
    private int _adStrafes;
    private int _jiggles;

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
    private const int ChatCooldownRounds = 3;
    private const ulong InAttack = (ulong)PlayerButtons.Attack;
    private const ulong InSpeed = (ulong)PlayerButtons.Speed;
    private const ulong InDuck = (ulong)PlayerButtons.Duck;

    private static readonly string[] CoreRoles = ["entry", "awper", "rifler", "lurker", "support"];
    private static readonly string[] TTactics = ["Default", "Fast_Exec", "Slow_Contact", "Split_Mid", "Aggro_Rush"];
    private static readonly string[] CtTactics = ["Standard_Hold", "Passive_Retake", "Aggro_Info", "Heavy_Anchor"];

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
        LoadState();
        RegisterEventHandler<EventRoundStart>(OnRoundStart);
        RegisterEventHandler<EventRoundFreezeEnd>(OnRoundFreezeEnd);
        RegisterEventHandler<EventBombPlanted>(OnBombPlanted);
        RegisterEventHandler<EventRoundEnd>(OnRoundEnd);
        RegisterEventHandler<EventCsWinPanelMatch>(OnMatchEnd);
        RegisterEventHandler<EventPlayerHurt>(OnPlayerHurt);
        RegisterEventHandler<EventPlayerDeath>(OnPlayerDeath);
        RegisterEventHandler<EventWeaponFire>(OnWeaponFire);
        RegisterEventHandler<EventSmokegrenadeDetonate>(OnSmokeDetonate);
        RegisterEventHandler<EventPlayerDisconnect>(OnPlayerDisconnect);
        RegisterListener<Listeners.OnMapStart>(OnMapStart);
        Log($"Loaded v{ModuleVersion} ({_personalities.Count} personalities, {Ranks.Count} ranks)");
    }

    public override void OnAllPluginsLoaded(bool hotReload) => ResolveApi();

    public override void Unload(bool hotReload)
    {
        EndRoundControl();
        if (IsEnabled) RestoreEngineDefaults();
        SaveState();
    }

    private void OnMapStart(string mapName)
    {
        _monitor = null; // STOP_ON_MAPCHANGE already removed the native timer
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
        _crouchDips = _adStrafes = _jiggles = 0;
        _readbackT = _readbackCt = false;
        _curTRankKey = _curCtRankKey = null;
        _funT = _funCt = null;
    }

    private void RestoreEngineDefaults()
    {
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

    private static bool IsAuthorized(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (caller == null) return true; // dedicated server console, RCON, cfg exec
        if (AdminManager.PlayerHasPermissions(caller, "@css/root")) return true;
        // Offline / LAN listen-server host can run commands from the in-game console. Slot 0 alone is not
        // enough: on a dedicated LAN server it belongs to the first remote player, so the address must be local too.
        bool isLan = ConVar<bool>.Find("sv_lan")?.Value == true;
        if (isLan && !caller.IsBot && caller.Slot == 0 && IsLoopback(caller.IpAddress)) return true;
        cmd.ReplyToCommand("[HumanBots] server console, @css/root admin, or offline LAN host only");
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
        if (!IsAuthorized(caller, cmd)) return;
        if (cmd.ArgCount < 2)
        {
            cmd.ReplyToCommand($"[HumanBots] rank={_defaultRank?.Id ?? "off"} | available: {string.Join(", ", Ranks.Keys)}");
            return;
        }
        var arg = cmd.GetArg(1).Trim().ToLowerInvariant();
        bool off = arg is "off" or "none";
        RankSpec? spec = null;
        if (!off && !Ranks.TryGetValue(arg, out spec))
        {
            cmd.ReplyToCommand($"[HumanBots] unknown rank '{arg}'");
            return;
        }

        _defaultRank = spec;
        _teamTRanks = null;
        _teamCtRanks = null;
        _tStackDirty = _ctStackDirty = false;
        _identities.Clear();
        _readbackT = _readbackCt = false;

        if (spec == null)
        {
            EndRoundControl();
            RestoreEngineDefaults();
            _curTRankKey = _curCtRankKey = null;
            _roundNo = 0;
            SaveState();
            cmd.ReplyToCommand("[HumanBots] disabled, engine cvars restored");
            return;
        }
        cmd.ReplyToCommand($"[HumanBots] rank set to {spec.Id} ({spec.Label}), team stacks cleared, applies from next round");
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
            cmd.ReplyToCommand($"[HumanBots] {side} stack: {(cur == null ? "default" : string.Join(",", cur))}");
            return;
        }
        var parts = cmd.GetArg(1).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            cmd.ReplyToCommand($"[HumanBots] empty {side} stack, expected e.g. p5k,p10k,p15k,p20k,p25k");
            return;
        }
        foreach (var p in parts)
        {
            if (!Ranks.ContainsKey(p))
            {
                cmd.ReplyToCommand($"[HumanBots] unknown rank '{p}' in stack");
                return;
            }
        }
        parts = parts.Select(p => Ranks[p].Id).ToArray();
        if (isCt) { _teamCtRanks = parts; _ctStackDirty = true; }
        else { _teamTRanks = parts; _tStackDirty = true; }
        _defaultRank ??= Ranks["p15k"];
        cmd.ReplyToCommand($"[HumanBots] {side} mixed stack set: {string.Join(", ", parts)} (kept through halftime)");
    }

    [ConsoleCommand("humanbots_slot", "Configure one bot slot: humanbots_slot <slot> <rank> [personality_id]")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdSlot(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        if (cmd.ArgCount < 3 || !int.TryParse(cmd.GetArg(1), out int slot) || slot is < 0 or > 63)
        {
            cmd.ReplyToCommand("Usage: humanbots_slot <slot 0-63> <rank> [personality_id]");
            return;
        }
        var rk = cmd.GetArg(2).Trim();
        if (!Ranks.TryGetValue(rk, out var spec)) { cmd.ReplyToCommand($"[HumanBots] unknown rank '{rk}'"); return; }

        _identities.TryGetValue(slot, out var old);
        PersonalitySpec pers;
        if (cmd.ArgCount >= 4)
        {
            var wanted = cmd.GetArg(3).Trim();
            if (!_byId.TryGetValue(wanted, out var found))
            {
                cmd.ReplyToCommand($"[HumanBots] WARNING unknown personality '{wanted}', slot {slot} not changed. See humanbots_personalities.");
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
        cmd.ReplyToCommand($"[HumanBots] slot {slot} -> rank={spec.Id}, personality={pers.Id} ({pers.Name}), applies from next round");
    }

    [ConsoleCommand("humanbots_chat", "Short team-only bot chat lines: humanbots_chat 0|1")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdChat(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        if (cmd.ArgCount >= 2)
        {
            var arg = cmd.GetArg(1).Trim();
            if (arg is not ("0" or "1")) { cmd.ReplyToCommand("Usage: humanbots_chat 0|1"); return; }
            _chatEnabled = arg == "1";
        }
        cmd.ReplyToCommand($"[HumanBots] chat={(_chatEnabled ? 1 : 0)}");
    }

    [ConsoleCommand("humanbots_personalities", "List all loaded personalities from personalities.json")]
    public void CmdPersonalities(CCSPlayerController? caller, CommandInfo cmd)
    {
        foreach (var p in _personalities)
            cmd.ReplyToCommand($"  {p.Id,-18} | {p.Role,-7} | {p.Style,-10} | {p.Temperament,-6} | {p.Name} (skill{p.SkillDelta:+0;-0;0}, agg{p.AggressionDelta:+0;-0;0}, tw{p.TeamworkDelta:+0;-0;0})");
    }

    [ConsoleCommand("humanbots_roster", "Print active bot ranks, personalities and match form")]
    public void CmdRoster(CCSPlayerController? caller, CommandInfo cmd)
    {
        foreach (var b in GetBots().OrderBy(p => p.Team).ThenBy(p => p.Slot))
        {
            var id = _identities.GetValueOrDefault(b.Slot);
            cmd.ReplyToCommand($"  [{b.Team}] slot={b.Slot} {b.PlayerName,-16} | rank={id?.RankOverride ?? _defaultRank?.Id ?? "?"} | role={id?.Role ?? "?"} | {id?.Personality.Id ?? "?"} ({id?.Personality.Name ?? "?"}) | form={(id?.FormDelta ?? 0f):+0.0%;-0.0%;0%}");
        }
    }

    // ==================================================================
    // Round flow
    // ==================================================================

    private HookResult OnMatchEnd(EventCsWinPanelMatch @event, GameEventInfo info)
    {
        bool wasEnabled = IsEnabled;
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
        if (!IsEnabled) return HookResult.Continue;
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

        int ctRush = _funCt != null ? 0 : _curCtTactic switch
        {
            "Aggro_Info" => 35,
            "Heavy_Anchor" => 4,
            "Passive_Retake" => 0,
            _ => 10
        };
        Server.ExecuteCommand($"bot_defense_rush_chance {ctRush}");

        if (api != null)
        {
            try { api.ClearAllBuyPlans(); }
            catch (Exception ex) { WarnApi("ClearAllBuyPlans", -1, ex); }
            ApplyTeam(api, tBots, isCt: false, _curTTactic, _funT);
            ApplyTeam(api, ctBots, isCt: true, _curCtTactic, _funCt);
        }

        if (_funT != null) TeamCall(tBots, FunCall(_funT));
        if (_funCt != null) TeamCall(ctBots, FunCall(_funCt));
        return HookResult.Continue;
    }

    private HookResult OnRoundFreezeEnd(EventRoundFreezeEnd @event, GameEventInfo info)
    {
        if (!IsEnabled) return HookResult.Continue;
        Log($"R{_roundNo} map={Server.MapName} T={_funT ?? _curTTactic} CT={_funCt ?? _curCtTactic}");

        if (_api == null || _round.Count == 0) return HookResult.Continue;
        _monitor?.Kill();
        int gen = _roundGen;
        _monitor = AddTimer(MonitorInterval, () => OnMonitorTick(gen), TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
        StartKnifeSprints(_api);
        return HookResult.Continue;
    }

    private HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        EndRoundControl();
        if (!IsEnabled) return HookResult.Continue;
        if (_roundNo % 5 == 0) Log($"movement stats: crouches={_crouchDips} ad_strafes={_adStrafes} jiggles={_jiggles}");
        int w = @event.Winner;
        if (w != 2 && w != 3) return HookResult.Continue;
        bool tWon = w == 2;

        foreach (var bot in GetBots())
        {
            if (!_identities.TryGetValue(bot.Slot, out var id)) continue;
            bool won = (bot.Team == CsTeam.Terrorist) == tWon;
            id.LossStreak = won ? 0 : id.LossStreak + 1;
        }

        // A fun strat replaced the picked tactic, so its result says nothing about that arm.
        string map = Server.MapName;
        if (_curTRankKey != null && _funT == null) RecordArm(map, _curTRankKey, "T", _curTTactic, tWon);
        if (_curCtRankKey != null && _funCt == null) RecordArm(map, _curCtRankKey, "CT", _curCtTactic, !tWon);
        _curTRankKey = _curCtRankKey = null;
        if (_roundNo % 5 == 0) SaveState();
        return HookResult.Continue;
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
        _smokes.Clear();
        _tDeaths.Clear();
        _bombPlanted = false;
        _bombPos = null;
        _abortRolled = false;
        _contactCount = 0;
        _contactLastSlot = -1;
        _contactHandled = false;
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

    private void ApplyTeam(IBotControllerApi api, List<CCSPlayerController> team, bool isCt, string tactic, string? fun)
    {
        if (team.Count == 0) return;

        var loadouts = team.ToDictionary(b => b.Slot, ReadLoadout);
        double avgMoney = team.Average(Money);
        bool isPistol = avgMoney <= 900 && loadouts.Values.All(l => l.Primary == null);
        double ecoThresh = isCt ? 3550.0 : 3400.0;
        // A saved gun counts like the money it would cost, otherwise survivors drag the team into an eco.
        double avgWorth = team.Average(b => Money(b) + (loadouts[b.Slot].Primary is { } gun ? Math.Min(WeaponCost(gun), 2900) : 0));
        var buy = new TeamBuy
        {
            IsCt = isCt,
            IsPistol = isPistol,
            ShouldEco = !isPistol && avgWorth < ecoThresh,
            Fun = fun,
            AwpTaken = loadouts.Values.Any(l => l.Primary == "awp"),
            Kits = loadouts.Values.Count(l => l.Defuser)
        };
        if (!buy.IsPistol && !buy.ShouldEco && fun is not ("Fun_P90_Rush" or "Fun_Deagle_Mid"))
            ShareRifles(team, loadouts, buy);

        var funMods = FunMods(fun);
        float aggMod = fun != null ? funMods.Agg : tactic switch
        {
            "Aggro_Rush" or "Fast_Exec" => +14f,
            "Aggro_Info" => +16f,
            "Slow_Contact" or "Passive_Retake" or "Heavy_Anchor" => -10f,
            "Split_Mid" => +4f,
            _ => 0f
        };
        float twMod = fun != null ? funMods.Tw : tactic switch
        {
            "Fast_Exec" or "Split_Mid" or "Passive_Retake" or "Heavy_Anchor" => +12f,
            "Slow_Contact" => -6f,
            _ => 0f
        };

        foreach (var bot in team)
        {
            if (!_identities.TryGetValue(bot.Slot, out var id)) continue;
            var rk = RankOf(id);
            var pers = id.Personality;
            bool tilted = pers.TiltAfterLosses > 0 && id.LossStreak >= pers.TiltAfterLosses;

            // Small per-round variance around the bot's consistent match character + daily form
            float roundNoise = (float)((_rng.NextDouble() - 0.5) * 6.0);
            float formSkill = rk.Skill * id.FormDelta;
            float formReact = -rk.ReactionTime * id.FormDelta;

            // CTs hold pre-aimed angles slightly faster and less recklessly than Ts
            float sideBaseAgg = isCt ? Math.Clamp(rk.BaseAggression * 0.65f, 26f, 60f) : rk.BaseAggression;
            float ctHoldReactMul = isCt ? 0.85f : 1.0f;

            // Selfish / SoloQ Hero bots ignore team tactic calls and play their own game!
            float myAggMod = (pers.IgnoresTeamCalls ? 0f : aggMod) + (tilted ? 8f : 0f);
            float myTwMod = (pers.IgnoresTeamCalls ? 0f : twMod) - (tilted ? 10f : 0f);

            float agg = Math.Max(8f, SoftCap(sideBaseAgg + pers.AggressionDelta + myAggMod + roundNoise));
            float tw = Math.Clamp(rk.BaseTeamwork + pers.TeamworkDelta + myTwMod, 5f, 100f);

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
                AimFocusInitial = Math.Max(0.5f, rk.AimFocusInitial * pers.FocusScale * (1.0f - id.FormDelta)),
                AimFocusDecay = rk.AimFocusDecay,
                AimFocusOffsetScale = rk.AimFocusOffsetScale,
                AimFocusInterval = rk.AimFocusInterval,
                LookStiffNormal = rk.LookStiffNormal,
                LookDampNormal = rk.LookDampNormal,
                LookStiffAtk = rk.LookStiffAtk,
                LookDampAtk = rk.LookDampAtk,
                Aggression = agg,
                Teamwork = tw,
            };
            if (ApplyBotProfile(api, bot.Slot, in patch, "round start")) ConfirmProfileOnce(api, bot, in patch, isCt);

            _round[bot.Slot] = new BotRoundState
            {
                Slot = bot.Slot,
                IsCt = isCt,
                Rank = rk,
                Pers = pers,
                BaseAgg = agg,
                BaseTw = tw,
                FunSmokePush = pers.IgnoresTeamCalls ? 0.0 : funMods.SmokePush,
                StrafeDir = _rng.Next(2) == 0 ? 1f : -1f
            };

            ScheduleBuyPlan(api, bot, BuildBuyPlan(rk, pers, Money(bot), loadouts[bot.Slot], buy, buy.GotDrop.Contains(bot.Slot), tilted));
        }
    }

    // Values above 85 are compressed so rank + personality + tactic still differ instead of all hitting 100.
    private static float SoftCap(float v) => v <= 85f ? v : Math.Min(100f, 85f + (v - 85f) * 0.4f);

    private void ScheduleBuyPlan(IBotControllerApi api, CCSPlayerController bot, string? plan)
    {
        int slot = bot.Slot;
        int gen = _roundGen;
        var userId = bot.UserId;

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
            if (gen != _roundGen || !IsEnabled || _api == null) return;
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
            TeamChat(donor, $"{broke.PlayerName}, dropped you a {(buy.IsCt ? "M4" : "AK")}");
        }
    }

    private static void NotifyMoneyChanged(CCSPlayerController bot)
    {
        // Only refreshes the scoreboard/HUD; the account itself is already changed.
        try { Utilities.SetStateChanged(bot, "CCSPlayerController", "m_pInGameMoneyServices"); }
        catch (Exception ex) { Log($"WARNING money HUD update failed: {ex.Message}"); }
    }

    // Returns the buy aliases for this bot, or null when it should not buy anything.
    private string? BuildBuyPlan(RankSpec rk, PersonalitySpec pers, int money, Loadout have, TeamBuy team, bool gotDrop, bool tilted)
    {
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

        if (team.Fun is "Fun_P90_Rush" or "Fun_Deagle_Mid" && !pers.IgnoresTeamCalls && !keepsRifle)
        {
            string[] fun = team.Fun == "Fun_P90_Rush" ? ["p90", "mac10", "deagle"] : ["deagle"];
            BuyForced(items, ref budget, fun, have, isCt);
            return Plan();
        }

        double effEcoDisc = Math.Clamp(rk.EcoDiscipline + pers.EcoDisciplineDelta - (tilted ? 0.30 : 0.0), 0.15, 0.99);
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

        // Realistic CS2 armor economy: CTs buy Kevlar only (650$) against AK full-buys when budget < 4600$ (saves 350$ for M4/AUG!)
        bool wantHelmet = !(isCt && _roundNo >= 4 && budget < 4600 && rk.Skill >= 60f);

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
        float agg = st.BaseAgg + st.PlantAgg - (now < st.AbortUntil ? 25f : 0f);
        float tw = st.BaseTw + st.PlantTw;
        if (now < st.RotateUntil) { agg = 82f; tw = 95f; }
        if (st.Stubborn) tw = 8f;

        var patch = new BotProfilePatch
        {
            Fields = BotProfileFields.Teamwork | BotProfileFields.Aggression,
            Aggression = Math.Clamp(agg, 8f, 100f),
            Teamwork = Math.Clamp(tw, 5f, 100f)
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

    // BotController times button input in real milliseconds; accelerated bot runs need that corrected.
    private int RealMs(float gameSeconds) => Math.Max(15, (int)(gameSeconds * 1000f / _timescale));

    private bool StartHold(BotRoundState st, HoldKind kind, float seconds, float cancelEnemyDist, bool walk)
    {
        if (_api == null) return false;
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
        st.HoldUntil = Server.CurrentTime + seconds;
        st.HoldEnemyDist = cancelEnemyDist;
        return true;
    }

    private void ReleaseHold(BotRoundState st)
    {
        long move = st.MoveId, walk = st.WalkId;
        st.Hold = HoldKind.None;
        st.MoveId = st.WalkId = -1;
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
            _api.Unlock(st.Slot, LockKind.Weapon);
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
        ReleaseSideStep(st);
        ReleaseCrouch(st);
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
        ReactToFirstContact(units, now);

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
                ConsiderJiggle(st, u, enemy, now);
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
        if (changed) RefreshProfile(st, "reaction expired");
    }

    // ---- knife sprint ----

    private static float KnifeContactRange(RankTier tier) => tier switch
    {
        RankTier.Low => 550f,
        RankTier.Mid => 850f,
        _ => 1100f
    };

    private void StartKnifeSprints(IBotControllerApi api)
    {
        float now = Server.CurrentTime;
        var units = Snapshot();
        _cachedUnits = units;
        foreach (var u in units)
        {
            if (!_round.TryGetValue(u.Slot, out var st)) continue;
            if (_rng.NextDouble() >= st.Pers.KnifeSprintChance) continue;
            if (NearestEnemy(units, u.IsCt, u.Pos) <= KnifeContactRange(st.Tier)) continue;
            try { if (!api.Lock(u.Slot, LockTarget.Slot3)) continue; }
            catch (Exception ex) { WarnApi("Lock", u.Slot, ex); continue; }
            st.KnifeLocked = true;
            st.KnifeUntil = now + st.Tier switch
            {
                RankTier.Low => Between(6.0, 9.0), // sometimes far too long
                RankTier.Mid => Between(3.5, 5.5),
                _ => Between(4.5, 6.5)
            };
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
            if (dist > SmokeNearDist || st.SmokesDecided.Contains(smoke.Id)) continue;
            if (enemy < SmokeEnemyDist) return; // in a fight; decide later
            st.SmokesDecided.Add(smoke.Id);
            if (dist < SmokeInsideDist) continue;

            double tierMul = st.Tier switch { RankTier.Low => 1.4, RankTier.Mid => 1.1, RankTier.High => 0.85, _ => 0.75 };
            double push = Math.Clamp(st.Pers.SmokePushChance * tierMul + st.FunSmokePush, 0.02, 0.95);
            if (_rng.NextDouble() < push) continue;

            float wait = Math.Min(Between(3.5, 7.5), smoke.ExpiresAt - now);
            if (wait > 0.5f) StartHold(st, HoldKind.Smoke, wait, SmokeEnemyDist, walk: true);
            return;
        }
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
            if (_rng.NextDouble() >= Math.Clamp(st.Pers.OverRotateChance * tierMul, 0.0, 0.9)) continue;
            st.RotateUntil = now + (st.Tier is RankTier.Low or RankTier.Mid ? Between(12, 18) : Between(7, 11));
            RefreshProfile(st, "over-rotation");
            TeamChat(u.Ctrl, "rotating!");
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
        TeamCall(listeners.Select(u => u.Ctrl), "2 down, fall back -> rotate!");
    }

    // ---- post-plant and saving ----

    private HookResult OnBombPlanted(EventBombPlanted @event, GameEventInfo info)
    {
        if (!IsEnabled || _bombPlanted) return HookResult.Continue;
        _bombPlanted = true;
        _bombPos = PositionOf(@event.Userid);

        foreach (var u in Snapshot())
        {
            if (!_round.TryGetValue(u.Slot, out var st)) continue;
            st.RotateUntil = st.AbortUntil = 0;
            if (st.Hold is HoldKind.Smoke or HoldKind.Abort) ReleaseHold(st);

            // Everything is relative to the bot's own profile. Ego players keep playing their own game.
            if (!st.Pers.IgnoresTeamCalls)
            {
                st.Stubborn = false;
                bool coordinated = st.Rank.Skill >= 65f;
                if (st.IsCt) { st.PlantAgg = coordinated ? 8f : 3f; st.PlantTw = coordinated ? 15f : 5f; }
                else if (coordinated) { st.PlantAgg = -10f; st.PlantTw = 5f; } // play the clock
            }
            RefreshProfile(st, "bomb planted");
        }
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
        if (StartHold(st, HoldKind.Save, 60f, SaveEnemyDist, walk: false)) TeamChat(u.Ctrl, "saving gun");
    }

    // ---- damage, death, burst pacing ----

    private HookResult OnPlayerHurt(EventPlayerHurt @event, GameEventInfo info)
    {
        if (_round.Count == 0) return HookResult.Continue;
        var victim = @event.Userid;
        if (victim == null || !victim.IsValid) return HookResult.Continue;
        if (_round.TryGetValue(victim.Slot, out var st))
        {
            ReleaseHold(st);
            ReleaseKnife(st, rearm: @event.Health > 0);
            StopJiggle(st, Server.CurrentTime);
            if (@event.Health > 0) CrouchOnHit(st, victim, @event);
        }
        RecordContact(victim, @event.Attacker);
        return HookResult.Continue;
    }

    private HookResult OnPlayerDeath(EventPlayerDeath @event, GameEventInfo info)
    {
        if (_round.Count == 0) return HookResult.Continue;
        var victim = @event.Userid;
        if (victim == null || !victim.IsValid) return HookResult.Continue;
        if (_round.TryGetValue(victim.Slot, out var st)) ReleaseAll(st);
        RecordContact(victim, @event.Attacker);
        if (victim.Team == CsTeam.Terrorist && PositionOf(victim) is { } pos) ConsiderPushAbort(victim.Slot, pos);
        return HookResult.Continue;
    }

    private HookResult OnWeaponFire(EventWeaponFire @event, GameEventInfo info)
    {
        if (_api == null || _round.Count == 0) return HookResult.Continue;
        var shooter = @event.Userid;
        if (shooter == null || !shooter.IsValid || !_round.TryGetValue(shooter.Slot, out var st)) return HookResult.Continue;
        float now = Server.CurrentTime;
        StopJiggle(st, now);
        if (!BurstWeapons.Contains(ShortName(@event.Weapon))) { st.Shots = 0; return HookResult.Continue; }

        st.Shots = now - st.LastShotAt < 0.35f ? st.Shots + 1 : 1;
        st.LastShotAt = now;
        if (st.Shots == 1)
        {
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
        float pause = st.Tier switch
        {
            RankTier.Low => Between(0.11, 0.18),
            RankTier.Mid => Between(0.13, 0.22),
            _ => Between(0.16, 0.26)
        };
        bool paused = false;
        try { paused = _api.SuppressUsercmd(st.Slot, InAttack, RealMs(pause)); }
        catch (Exception ex) { WarnApi("SuppressUsercmd", st.Slot, ex); }
        if (paused) TryStrafe(st, shooter, pause, now); // without the pause the bot would shoot while moving
        return HookResult.Continue;
    }

    private int RollBurstCap(BotRoundState st)
    {
        var (lo, hi) = st.Rank.Elo switch
        {
            < 7500 => (9, 13),   // p5k, c_s2, c_se
            < 12500 => (6, 9),   // p10k, c_gn2
            < 17500 => (4, 7),   // p15k, c_mg1
            < 22000 => (3, 5),   // p20k, c_dmg
            _ => (2, 4)          // p25k, c_lem, c_ge, pro
        };
        return Math.Max(2, (int)Math.Round(_rng.Next(lo, hi + 1) * st.Pers.BurstScale));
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

    private void TryCrouch(BotRoundState st, CCSPlayerController bot, float now)
    {
        if (_api == null || st.Hold != HoldKind.None || now < st.NextCrouchAt) return;
        double chance = st.Tier switch { RankTier.Low => 0.08, RankTier.Mid => 0.24, RankTier.High => 0.38, _ => 0.46 };
        if (!Roll(chance, st.Pers.CrouchDuelScale) || !CanStep(bot)) return;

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
        st.NextCrouchAt = now + Between(2.2, 3.8);
        _crouchDips++;
    }

    private void ReleaseCrouch(BotRoundState st)
    {
        long id = st.CrouchId;
        bool active = Server.CurrentTime < st.CrouchUntil;
        st.CrouchId = 0;
        st.CrouchUntil = 0f;
        if (id == 0 || !active || _api == null) return;
        try { _api.CancelUsercmdInjection(st.Slot, id); }
        catch (Exception ex) { WarnApi("CancelUsercmdInjection", st.Slot, ex); }
    }

    // Side step inside the trigger pause; stands still again before the next burst.
    private void TryStrafe(BotRoundState st, CCSPlayerController bot, float pause, float now)
    {
        if (st.Hold != HoldKind.None || st.StrafeHandle != 0 || now < st.CrouchUntil || now < st.NextStrafeAt) return;
        double chance = st.Tier switch { RankTier.Low => 0.06, RankTier.Mid => 0.26, RankTier.High => 0.55, _ => 0.75 };
        if (!Roll(chance, st.Pers.StrafeDuelScale) || !CanStep(bot)) return;

        st.StrafeDir = -st.StrafeDir;
        st.NextStrafeAt = now + pause;
        float leg = Math.Min(pause * 0.65f, pause - StrafeBrake - 0.02f);
        if (StartSideStep(st, st.StrafeDir, leg, exitMove: 0f, StrafeBrake, jiggle: false)) _adStrafes++;
    }

    private void ConsiderJiggle(BotRoundState st, Unit u, float enemy, float now)
    {
        if (enemy is < JiggleMinEnemyDist or > JiggleMaxEnemyDist) return;
        if (st.Hold != HoldKind.None || st.KnifeLocked || st.StrafeHandle != 0 || now < st.NextJiggleAt || now < st.CrouchUntil) return;
        double chance = st.Tier switch
        {
            RankTier.Low => 0.0,
            RankTier.Mid => st.Pers.AggressionDelta >= 15f && st.Pers.Role is "entry" or "rifler" ? 0.06 : 0.0,
            RankTier.High => 0.18,
            _ => 0.28
        };
        if (chance <= 0.0 || !Roll(chance, st.Pers.JiggleScale) || !CanStep(u.Ctrl)) return;
        // Gun in hand only: a jiggle would ruin a grenade throw or interrupt a plant.
        if (ActiveWeapon(u.Ctrl) is not { } gun || !IsKnownWeapon(gun)) return;

        float dir = _rng.Next(2) == 0 ? 1f : -1f;
        if (!StartSideStep(st, dir, JiggleLeg, exitMove: -dir, JiggleLeg, jiggle: true)) return;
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
    private bool StartSideStep(BotRoundState st, float dir, float leg, float exitMove, float exitTime, bool jiggle)
    {
        if (_api == null || st.StrafeHandle != 0) return false;
        long id;
        try { id = _api.StartUsercmdMovement(st.Slot, 0f, dir); }
        catch (Exception ex) { WarnApi("StartUsercmdMovement", st.Slot, ex); return false; }
        if (id <= 0) return false;

        st.StrafeHandle = id;
        st.Jiggling = jiggle;
        st.StrafeUntil = Server.CurrentTime + leg + exitTime;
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
        if (id == 0 || _api == null) return;
        try { _api.CancelUsercmdMovement(st.Slot, id); }
        catch (Exception ex) { WarnApi("CancelUsercmdMovement", st.Slot, ex); }
    }

    // ==================================================================
    // Team chat
    // ==================================================================

    private bool TeamChat(CCSPlayerController bot, string message)
    {
        if (!_chatEnabled || !bot.IsValid || !_identities.TryGetValue(bot.Slot, out var id)) return false;
        if (_roundNo - id.LastChatRound < ChatCooldownRounds) return false;
        id.LastChatRound = _roundNo;
        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || p.IsBot || p.IsHLTV || p.Team != bot.Team) continue;
            p.PrintToChat($" {ChatColors.Grey}(team) {ChatColors.Default}{bot.PlayerName}: {message}");
        }
        Log($"chat [{bot.Team}] {bot.PlayerName}: {message}");
        return true;
    }

    // A call for the whole team: the IGL speaks if possible, otherwise the first bot off cooldown.
    private void TeamCall(IEnumerable<CCSPlayerController> team, string message)
    {
        var speakers = team
            .Where(b => _identities.TryGetValue(b.Slot, out var id) && !id.Personality.IgnoresTeamCalls)
            .OrderBy(b => _identities[b.Slot].Personality.Id == "igl_captain" ? 0 : 1)
            .ToList();
        foreach (var bot in speakers)
            if (TeamChat(bot, message)) return;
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
