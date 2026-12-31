using System;
using System.Collections;
using System.IO;
using System.Reflection;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Maps;
using Assets.Scripts.Flight.StartLocations;
using Assets.Scripts.Levels;
using Assets.Scripts.Settings;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace SP2AC5Tunnel
{
[BepInPlugin("local.sp2.ac5tunnel", "Null的服务器资源包-皇牌空战", "0.13.108")]
    public class Ac5TunnelPlugin : BaseUnityPlugin
    {
        public const string StartId = "AC5FortressApproach";
        public const string NorthStartId = "AC5FortressNorth";
        public const string StraightSouthStartId = "AC5FortressStraightSouth";
        public const string StraightNorthStartId = "AC5FortressStraightNorth";
        public const string HallStartIdPrefix = "AC5FortressHall";
        public const string StockMapId = "DefaultMap";

        // 0.13.41: one on-the-floor teleport (DefaultMap start) in each of the
        // five shared route-choice halls H1..H5. Arena-local { x, y, z }:
        // x = tunnel mid-plane (the two lane halves meet there, floor clear),
        // y = hall floor + 0.3 m (same clearance as the straight starts),
        // z = hall centre (hall spans: H1 -47104..-46080, H2 -39424..-38400,
        // H3 1536..2560, H4 12800..13824, H5 17920..18944).
        private static readonly float[][] HallStarts = new float[][]
        {
            new float[] { -8704.2f, 789.7f, -46592f },
            new float[] { -8704.2f, 611.3f, -38912f },
            new float[] { -8704.2f, 627.9f, 2048f },
            new float[] { -8704.2f, 824.1f, 13312f },
            new float[] { -8704.2f, 972.2f, 18432f },
        };
        public const string GravyMenuTab = "AC5 隧道竞技场";

        internal static Ac5TunnelPlugin Instance;
        internal static ManualLogSource Log;
        internal static TunnelPack Pack;
        // Arena placement is fixed in code so every client builds the SAME
        // island at the SAME world coordinates in multiplayer. The old
        // [Placement] config keys are intentionally no longer read: a player
        // whose local config differed ended up 10 km away from everybody else.
        // 0.13.26: these values now come from resources\params.cfg
        // ([Arena] Scale/Yaw/ApproachX/ApproachZ/BaseY); the fallbacks are
        // the 0.13.25 constants.
        public static float FixedScale { get { return Ac5Params.F("Arena", "Scale", 1f); } }
        public static float FixedYaw { get { return Ac5Params.F("Arena", "Yaw", 180f); } }
        // 2026-12-30 (0.13.25): the arena used to sit at (100000, -60000),
        // right next to stock SP2 world content. Flying the tunnel at
        // z ~= -39 km made the stock game stream its SPN island terrain
        // (12 x 8100 m MicroSplat chunks) plus 61 broken suspension-bridge
        // rigidbodies (SuspensionBridge*_Broken / BridgeSimpleDestroyed*):
        // one 555 ms hitch, +83 MB GC heap, 5 GCs. User chose plan A: move the
        // whole arena far away from the stock world. Keep every client
        // identical (placement is still hardcoded, not configurable).
        public static float FixedApproachX { get { return Ac5Params.F("Arena", "ApproachX", 500000f); } }
        public static float FixedApproachZ { get { return Ac5Params.F("Arena", "ApproachZ", -400000f); } }
        public static float FixedBaseY { get { return Ac5Params.F("Arena", "BaseY", -12f); } }
        // 0.13.26: the resource package lives next to the DLL in resources\.
        internal static string PluginDirectory
        {
            get { return Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location); }
        }
        internal static string ResourceDirectory
        {
            get { return Path.Combine(PluginDirectory, "resources"); }
        }
        internal static string ResourcePath(string fileName)
        {
            return Path.Combine(ResourceDirectory, fileName);
        }
        internal static ConfigEntry<float> StartSpeed;
        internal static ConfigEntry<bool> ClearSky;
        internal static ConfigEntry<bool> UnitsEnabled;
        internal static ConfigEntry<int> HazeStrength;
        internal static ConfigEntry<int> AtmosphereRange;
        internal static ConfigEntry<int> TunnelTint;
        internal static ConfigEntry<bool> HudViewEnabled;
        internal static ConfigEntry<bool> HudViewShowHeading;
        internal static ConfigEntry<bool> HudViewShowSpeedAlt;
        internal static ConfigEntry<bool> HudViewShowVelocityVector;
        internal static ConfigEntry<bool> HudViewShowPitchLadder;
        internal static ConfigEntry<bool> HudViewShowWeapons;
        internal static ConfigEntry<bool> HudViewShowWhiskey;
        internal static ConfigEntry<int> HudViewUnitSystem;
        internal static ConfigEntry<float> HudViewFov;
        internal static ConfigEntry<float> HudViewForwardClearance;
        internal static ConfigEntry<float> HudViewUpOffset;
        internal static ConfigEntry<float> HudViewWeaponSwitchSeconds;
        internal static ConfigEntry<bool> GhostRecordEnabled;
        internal static ConfigEntry<int> GhostSampleHz;
        internal static ConfigEntry<int> GhostMode;
        internal static ConfigEntry<float> GhostLeadMeters;
        internal static ConfigEntry<float> GhostFadeSeconds;
        internal static ConfigEntry<float> GhostOpacity;
        internal static ConfigEntry<bool> GhostVortexLines;
        internal static ConfigEntry<float> GhostVortexSeconds;
        internal static ConfigEntry<float> GhostVortexWidth;
        internal static ConfigEntry<bool> TunnelMusicEnabled;
        internal static ConfigEntry<float> TunnelMusicVolume;
        internal static ConfigEntry<int> BossHealth;
        internal static ConfigEntry<int> BossFallSeconds;
        internal static ConfigEntry<bool> BossShowHealthBar;
        internal static ConfigEntry<bool> CatchupEnabled;
        internal static ConfigEntry<float> CatchupTargetMeters;
        internal static ConfigEntry<float> CatchupMaxDragChangePercent;
        internal static ConfigEntry<float> CatchupLeaderDragIncreasePercent;
        internal static ConfigEntry<float> CatchupKp;
        internal static ConfigEntry<float> CatchupKi;
        internal static ConfigEntry<float> CatchupKd;
        internal static ConfigEntry<bool> KillTimeBonusEnabled;
        internal static ConfigEntry<float> KillTimeBonusSecondsPerMinute;
        internal static ConfigEntry<float> KillTimeBonusMaxPerRaceSeconds;

        private ConfigEntry<bool> _enabled;
        private ConfigEntry<float> _startSpeed;
        private ConfigEntry<bool> _clearSky;
        private ConfigEntry<bool> _unitsEnabled;
        private ConfigEntry<int> _hazeStrength;
        private ConfigEntry<int> _atmosphereRange;
        private ConfigEntry<int> _tunnelTint;
        private ConfigEntry<bool> _hudViewEnabled;
        private ConfigEntry<bool> _hudViewShowHeading;
        private ConfigEntry<bool> _hudViewShowSpeedAlt;
        private ConfigEntry<bool> _hudViewShowVelocityVector;
        private ConfigEntry<bool> _hudViewShowPitchLadder;
        private ConfigEntry<bool> _hudViewShowWeapons;
        private ConfigEntry<bool> _hudViewShowWhiskey;
        private ConfigEntry<int> _hudViewUnitSystem;
        private ConfigEntry<float> _hudViewFov;
        private ConfigEntry<float> _hudViewForward;
        private ConfigEntry<float> _hudViewUp;
        private ConfigEntry<float> _hudViewWeaponSwitchSeconds;
        private ConfigEntry<bool> _ghostRecordEnabled;
        private ConfigEntry<int> _ghostSampleHz;
        private ConfigEntry<int> _ghostMode;
        private ConfigEntry<float> _ghostLeadMeters;
        private ConfigEntry<float> _ghostFadeSeconds;
        private ConfigEntry<float> _ghostOpacity;
        private ConfigEntry<bool> _ghostVortexLines;
        private ConfigEntry<float> _ghostVortexSeconds;
        private ConfigEntry<float> _ghostVortexWidth;
        private ConfigEntry<bool> _tunnelMusicEnabled;
        private ConfigEntry<float> _tunnelMusicVolume;
        private ConfigEntry<bool> _teleportNow;
        private ConfigEntry<bool> _teleportNorthNow;
        private ConfigEntry<bool> _bossSpawnNow;
        private ConfigEntry<bool> _bossDespawnNow;
        private ConfigEntry<int> _bossHealth;
        private ConfigEntry<int> _bossFallSeconds;
        private ConfigEntry<bool> _bossShowHealthBar;
        private ConfigEntry<bool> _catchupEnabled;
        private ConfigEntry<float> _catchupTargetMeters;
        private ConfigEntry<float> _catchupMaxDragChangePercent;
        private ConfigEntry<float> _catchupLeaderDragIncreasePercent;
        private ConfigEntry<float> _catchupKp;
        private ConfigEntry<float> _catchupKi;
        private ConfigEntry<float> _catchupKd;
        private ConfigEntry<bool> _killTimeBonusEnabled;
        private ConfigEntry<float> _killTimeBonusSecondsPerMinute;
        private ConfigEntry<float> _killTimeBonusMaxPerRaceSeconds;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            Ac5Params.EnsureLoaded();
            try
            {
                Log.LogInfo("[AC5Tunnel] params: " +
                    (Ac5Params.FileExists ? Ac5Params.FilePath
                        : "(not found; built-in defaults) " + Ac5Params.LoadError));
            }
            catch { }
            try
            {
                Log.LogInfo("[AC5Tunnel] physics queriesHitTriggers=" + Physics.queriesHitTriggers);
            }
            catch { }
            _enabled = Config.Bind("General", "Enabled", true,
                "Add the AC5 M27 Sudentor fortress (terrain, city and tunnel) to the stock sandbox world beside Cochran Airport. Does not replace the default map.");
            _startSpeed = Config.Bind("Tunnel", "StartSpeed", 250f,
                new ConfigDescription("Initial speed in m/s used by the Gravy teleport. The two air start locations always use 250 m/s.", new AcceptableValueRange<float>(40f, 400f)));
            _clearSky = Config.Bind("Environment", "ClearSky", true,
                "Use the arena's local atmosphere instead of SP2's stock volumetric clouds/heavy fog. Visual-only override; it does not save changes to your global weather preferences.");
            _hazeStrength = Config.Bind("Environment", "HazeStrength", 35,
                new ConfigDescription("Strength (0-100) of the local pale-blue distance haze when ClearSky is enabled. 0 = no fog, 35 = subtle far-distance haze, 100 = thick fog. Visual-only, not saved to global weather.", new AcceptableValueRange<int>(0, 100)));
            _atmosphereRange = Config.Bind("Environment", "AtmosphereRange", 8000,
                new ConfigDescription("Only take over fog/clouds within this many metres of the arena footprint. Beyond it, stop modifying anything and let SP2's stock weather/fog run. 0 = always take over.", new AcceptableValueRange<int>(0, 50000)));
            _tunnelTint = Config.Bind("Environment", "TunnelTint", 75,
                new ConfigDescription("隧道内机身光照偏黄的强度（0-100，0 = 关闭；默认 75）。只调整太阳光和环境光的颜色，不做整屏滤镜；进隧道淡入、出隧道淡出并恢复原光照。", new AcceptableValueRange<int>(0, 100)));
            _hudViewEnabled = Config.Bind("HudView", "Enabled", true,
                "把 AC5 式 HUD 视角相机加入游戏的相机列表（第一人称机头视角，本机不挡视线；准星和导弹导引圈用游戏原生的）；用游戏原本的切换视角键在 Chase/Orbit/AC5 HUD View 等之间切换。Enabled=false 时该相机从列表停用。纯本地视觉，不影响飞行/物理/联机。");
            _hudViewShowHeading = Config.Bind("HudView", "ShowHeading", true,
                "在 AC5 HUD View 顶部显示航向带（N/NE/E/SE 方位、每 10° 小点、下方当前航向数字框；按竞技场北向 0°）。只在该视角里显示；其他相机不显示。");
            _hudViewShowSpeedAlt = Config.Bind("HudView", "ShowSpeedAlt", true,
                "在 AC5 HUD View 左右显示 SPEED / ALT 标尺（当前值、每 10 单位小刻度、当前值上下约 125 单位）；只在该视角里显示。");
            _hudViewShowVelocityVector = Config.Bind("HudView", "ShowVelocityVector", true,
                "在 AC5 HUD View 中显示速度矢量（圆环+两侧横翼+顶部竖线），按飞机实际速度方向投影；大攻角时会和机头准星分开。只在该视角里显示。");
            _hudViewShowPitchLadder = Config.Bind("HudView", "ShowPitchLadder", true,
                "在 AC5 HUD View 中显示 AC5 风格俯仰梯（每 5° 一档；正俯仰实线括号、负俯仰点线、0° 虚线，左右标数字）。只在该视角里显示。");
            _hudViewShowWeapons = Config.Bind("HudView", "ShowWeapons", true,
                "在 AC5 HUD View 右下角显示简化武器栏（GUN/MSSL/XAGM/DMG）。数量来自飞机当前武器；DMG 用机翼结构完好度。");
            _hudViewShowWhiskey = Config.Bind("HudView", "ShowWhiskey", true,
                "在 AC5 HUD View 屏幕中心显示 AC5 的 W（Whiskey）机头指向标；显示时关闭游戏原生机炮中心准星（导弹导引圈保留）。");
            _hudViewUnitSystem = Config.Bind("HudView", "UnitSystem", 0,
                new ConfigDescription("SPEED / ALT 标尺的单位制：0 = 跟随玩家在游戏里的当前单位设置；1 = 公制（km/h、m）；2 = 英制（mph、ft）；3 = 海里制（kt、ft）。",
                    new AcceptableValueRange<int>(0, 3)));
            _hudViewFov = Config.Bind("HudView", "Fov", 72f,
                new ConfigDescription("HUD 视角垂直视场角（度，默认 72，40~110）。", new AcceptableValueRange<float>(40f, 110f)));
            _hudViewForward = Config.Bind("HudView", "ForwardClearance", 0.8f,
                new ConfigDescription("HUD 相机放在本机机鼻最前端再往前多少米（默认 0.8，保证看不到本机模型）。", new AcceptableValueRange<float>(0.1f, 5f)));
            _hudViewUp = Config.Bind("HudView", "UpOffset", 1.0f,
                new ConfigDescription("HUD 相机相对飞机中心抬高多少米（默认 1.0）。", new AcceptableValueRange<float>(-5f, 5f)));
            _hudViewWeaponSwitchSeconds = Config.Bind("HudView", "WeaponSwitchSeconds", 1.8f,
                new ConfigDescription("切换武器时底部中央 WEAPON:<名字> 提示的停留秒数（最后 0.35 秒淡出；0 = 不显示）。", new AcceptableValueRange<float>(0f, 10f)));
            _ghostRecordEnabled = Config.Bind("Ghost", "Record", true,
                "自动记录本地飞机在 AC5 隧道竞技场内的飞行轨迹（位置/姿态，CSV，默认 20Hz），保存到插件目录 tracks\\，用于之后做幽灵机回放。只读本机，不改飞行/物理。");
            _ghostSampleHz = Config.Bind("Ghost", "SampleHz", 50,
                new ConfigDescription("幽灵机轨迹每秒采样数（5-60，默认 50；在 FixedUpdate/物理帧里取样，50 时每个物理帧一个样本）。只读本机，不影响飞行。", new AcceptableValueRange<int>(5, 60)));
            _ghostMode = Config.Bind("Ghost", "Mode", 2,
                new ConfigDescription("幽灵机模式：0 = 关闭；1 = 永远在玩家前方 100 米（沿最快记录路径）；2 = 按真实时间回放最快完成记录。每次进入隧道都会重新开始并淡入。", new AcceptableValueRange<int>(0, 2)));
            _ghostLeadMeters = Config.Bind("Ghost", "LeadMeters", 100f,
                new ConfigDescription("模式 1 幽灵机领先玩家的距离（米，默认 100）。", new AcceptableValueRange<float>(10f, 500f)));
            _ghostFadeSeconds = Config.Bind("Ghost", "FadeSeconds", 0.6f,
                new ConfigDescription("进入/离开隧道时幽灵机淡入淡出的时长（秒，默认 0.6）。", new AcceptableValueRange<float>(0.05f, 5f)));
            _ghostOpacity = Config.Bind("Ghost", "Opacity", 0.55f,
                new ConfigDescription("幽灵机整体不透明度（0.1-1，默认 0.55）。", new AcceptableValueRange<float>(0.1f, 1f)));
            _ghostVortexLines = Config.Bind("Ghost", "VortexLines", true,
                "幽灵机主翼翼尖显示两条淡出的涡流线（默认开启）。纯本地视觉，无碰撞。");
            _ghostVortexSeconds = Config.Bind("Ghost", "VortexSeconds", 0.7f,
                new ConfigDescription("翼尖涡流线保留时长（秒，默认 0.7）。", new AcceptableValueRange<float>(0.1f, 5f)));
            _ghostVortexWidth = Config.Bind("Ghost", "VortexWidth", 0.6f,
                new ConfigDescription("翼尖涡流线最宽处的宽度（米，默认 0.6）。", new AcceptableValueRange<float>(0.05f, 3f)));
            _tunnelMusicEnabled = Config.Bind("TunnelMusic", "Enabled", true,
                "进入隧道时随机播放插件目录 resources/music 里的音乐，出隧道淡出并恢复原版音乐。");
            _tunnelMusicVolume = Config.Bind("TunnelMusic", "Volume", 0.5f,
                new ConfigDescription("隧道音乐音量倍数（0-1），默认 0.5。", new AcceptableValueRange<float>(0f, 1f)));
            _teleportNow = Config.Bind("Teleport", "TeleportToFortress", false,
                new ConfigDescription("把你直接送到 AC5 隧道竞技场南口外，面向洞口（点一下自动取消）。只移动当前飞机，不改地图。",
                    null, "gravy:label=传送到南口", "gravy:section=传送"));
            _teleportNow.SettingChanged += delegate
            {
                if (!_teleportNow.Value)
                    return;
                _teleportNow.Value = false;
                TeleportToFortress(false);
            };
            _teleportNorthNow = Config.Bind("Teleport", "TeleportToNorth", false,
                new ConfigDescription("把你直接送到 AC5 隧道竞技场北口外的城市上空，面向北出口（点一下自动取消）。只移动当前飞机，不改地图。",
                    null, "gravy:label=传送到北口（城市）", "gravy:section=传送"));
            _teleportNorthNow.SettingChanged += delegate
            {
                if (!_teleportNorthNow.Value)
                    return;
                _teleportNorthNow.Value = false;
                TeleportToFortress(true);
            };
            _unitsEnabled = Config.Bind("Units", "Enabled", true,
                new ConfigDescription("隧道单位总开关（AA 炮 + F-22A 敌机）。关闭时立刻清除场上所有隧道单位及其导弹/炮弹，不再重生；重新勾选会重新生成。各客户端本地模拟，只影响本机。",
                    null, "gravy:label=启用隧道单位（AA炮/F-22A）", "gravy:section=隧道单位"));
            _unitsEnabled.SettingChanged += delegate
            {
                Ac5AAGunSystem.SetUnitsEnabledGlobal(_unitsEnabled.Value);
            };
            _bossHealth = Config.Bind("Boss", "Health", 3000,
                new ConfigDescription("白鸟 BOSS 血量；子弹/机炮/爆炸按原值扣血。",
                    new AcceptableValueRange<int>(100, 200000)));
            _bossFallSeconds = Config.Bind("Boss", "FallSeconds", 12,
                new ConfigDescription("白鸟被击落后俯冲坠地所用秒数；越大落得越慢。",
                    new AcceptableValueRange<int>(3, 60)));
            _bossShowHealthBar = Config.Bind("Boss", "ShowHealthBar", true,
                new ConfigDescription("白鸟 BOSS 存活时在屏幕上方显示简洁血条。",
                    null, "gravy:label=显示白鸟血条", "gravy:section=白鸟 BOSS"));
            _bossSpawnNow = Config.Bind("Boss", "SpawnNow", false,
                new ConfigDescription("仅主机可用：在你自己的飞机正上方生成白鸟 BOSS；点一下自动取消。",
                    null, "gravy:label=生成白鸟 BOSS（主机）", "gravy:section=白鸟 BOSS"));
            _bossSpawnNow.SettingChanged += delegate
            {
                if (!_bossSpawnNow.Value)
                    return;
                _bossSpawnNow.Value = false;
                Ac5ArkbirdBossSystem.SpawnFromHost();
            };
            _bossDespawnNow = Config.Bind("Boss", "DespawnNow", false,
                new ConfigDescription("仅主机可用：移除当前白鸟 BOSS，不播报击杀；点一下自动取消。",
                    null, "gravy:label=移除白鸟 BOSS", "gravy:section=白鸟 BOSS"));
            _bossDespawnNow.SettingChanged += delegate
            {
                if (!_bossDespawnNow.Value)
                    return;
                _bossDespawnNow.Value = false;
                Ac5ArkbirdBossSystem.DespawnFromHost();
            };
            _catchupEnabled = Config.Bind("Catchup", "Enabled", true,
                "后追补偿（只在 AC5 隧道竞速进行中、≥2 名真人玩家时生效）：用 PID 按与对手的距离误差调整阻力——落后者减阻、领跑者加阻，目标把差距保持在 TargetMeters 以内。每端只作用自己的飞机。");
            _catchupTargetMeters = Config.Bind("Catchup", "TargetMeters", 800f,
                new ConfigDescription("目标距离（米）：差距超过它时开始 PID 调节（落后者减阻、领跑者加阻）；差距回到它以内即停止补偿并清空积分。", new AcceptableValueRange<float>(0f, 20000f)));
            _catchupMaxDragChangePercent = Config.Bind("Catchup", "MaxDragChangePercent", 80f,
                new ConfigDescription("后车（落后方）最大降阻百分比（默认 80 = 阻力×0.2，最大 100）；领跑者加阻上限见 LeaderMaxDragIncreasePercent。", new AcceptableValueRange<float>(0f, 100f)));
            _catchupLeaderDragIncreasePercent = Config.Bind("Catchup", "LeaderMaxDragIncreasePercent", 150f,
                new ConfigDescription("领跑者最大加阻百分比（默认 150 = 阻力×2.5；0 = 领跑者不加阻；最大 300 = ×4.0）。", new AcceptableValueRange<float>(0f, 300f)));
            _catchupKp = Config.Bind("Catchup", "Kp", 0.003f,
                new ConfigDescription("PID 比例增益（误差单位为米，输出为阻力变化比例 0..1）。", new AcceptableValueRange<float>(0f, 0.01f)));
            _catchupKi = Config.Bind("Catchup", "Ki", 0.0002f,
                new ConfigDescription("PID 积分增益（抗饱和：输出打满时不再积分，差距回到目标内清零积分）。", new AcceptableValueRange<float>(0f, 0.01f)));
            _catchupKd = Config.Bind("Catchup", "Kd", 0.005f,
                new ConfigDescription("PID 微分增益（对距离变化率阻尼；变化率经 0.2 秒低通滤波）。", new AcceptableValueRange<float>(0f, 0.1f)));
            _killTimeBonusEnabled = Config.Bind("Race", "KillTimeBonusEnabled", true,
                "击杀减时：AC5 隧道竞速中真人击杀真人后，击杀者的完赛时间减少；击杀时比赛已进行得越久，减得越多。");
            _killTimeBonusSecondsPerMinute = Config.Bind("Race", "KillTimeBonusSecondsPerMinute", 5f,
                new ConfigDescription("每次击杀减少的秒数 = 击杀时比赛已进行的分钟数 × 此值（默认 5：1 分钟扣 5 秒、2 分钟扣 10 秒…；0 = 关闭）。", new AcceptableValueRange<float>(0f, 60f)));
            _killTimeBonusMaxPerRaceSeconds = Config.Bind("Race", "KillTimeBonusMaxPerRaceSeconds", 60f,
                new ConfigDescription("每名玩家每场比赛击杀减时的累计上限（秒，默认 60）。", new AcceptableValueRange<float>(0f, 600f)));
            StartSpeed = _startSpeed;
            ClearSky = _clearSky;
            UnitsEnabled = _unitsEnabled;
            HazeStrength = _hazeStrength;
            AtmosphereRange = _atmosphereRange;
            TunnelTint = _tunnelTint;
            HudViewEnabled = _hudViewEnabled;
            HudViewShowHeading = _hudViewShowHeading;
            HudViewShowSpeedAlt = _hudViewShowSpeedAlt;
            HudViewShowVelocityVector = _hudViewShowVelocityVector;
            HudViewShowPitchLadder = _hudViewShowPitchLadder;
            HudViewShowWeapons = _hudViewShowWeapons;
            HudViewShowWhiskey = _hudViewShowWhiskey;
            HudViewUnitSystem = _hudViewUnitSystem;
            HudViewFov = _hudViewFov;
            HudViewForwardClearance = _hudViewForward;
            HudViewUpOffset = _hudViewUp;
            HudViewWeaponSwitchSeconds = _hudViewWeaponSwitchSeconds;
            GhostRecordEnabled = _ghostRecordEnabled;
            GhostSampleHz = _ghostSampleHz;
            GhostMode = _ghostMode;
            GhostLeadMeters = _ghostLeadMeters;
            GhostFadeSeconds = _ghostFadeSeconds;
            GhostOpacity = _ghostOpacity;
            GhostVortexLines = _ghostVortexLines;
            GhostVortexSeconds = _ghostVortexSeconds;
            GhostVortexWidth = _ghostVortexWidth;
            TunnelMusicEnabled = _tunnelMusicEnabled;
            TunnelMusicVolume = _tunnelMusicVolume;
            BossHealth = _bossHealth;
            BossFallSeconds = _bossFallSeconds;
            BossShowHealthBar = _bossShowHealthBar;
            CatchupEnabled = _catchupEnabled;
            CatchupTargetMeters = _catchupTargetMeters;
            CatchupMaxDragChangePercent = _catchupMaxDragChangePercent;
            CatchupLeaderDragIncreasePercent = _catchupLeaderDragIncreasePercent;
            CatchupKp = _catchupKp;
            CatchupKi = _catchupKi;
            CatchupKd = _catchupKd;
            KillTimeBonusEnabled = _killTimeBonusEnabled;
            KillTimeBonusSecondsPerMinute = _killTimeBonusSecondsPerMinute;
            KillTimeBonusMaxPerRaceSeconds = _killTimeBonusMaxPerRaceSeconds;
            // 0.13.19: the user asked for much more aggressive PID gains. If a
            // config still carries the exact 0.13.18 defaults, move it to the
            // new aggressive defaults once (custom values are left alone).
            try
            {
                if (Math.Abs(_catchupKp.Value - 0.0005f) < 1e-9f &&
                    Math.Abs(_catchupKi.Value - 0.00002f) < 1e-12f &&
                    Math.Abs(_catchupKd.Value - 0.0015f) < 1e-9f)
                {
                    _catchupKp.Value = 0.003f;
                    _catchupKi.Value = 0.0002f;
                    _catchupKd.Value = 0.005f;
                    Config.Save();
                    Log.LogInfo("[AC5Tunnel] migrated Catchup PID gains to 0.003 / 0.0002 / 0.005");
                }
            }
            catch { }

            ApplyParamsOverrides();
            TrackLocalOverrides();

            try
            {
                // 0.13.26: the pack is the resource package, not embedded.
                string packPath = ResourcePath("assets.pack");
                using (FileStream stream = File.OpenRead(packPath))
                {
                    Pack = TunnelPack.Load(stream);
                }
                Log.LogInfo(
                    "[AC5Tunnel] loaded pack: objectChunks=" + Pack.Chunks.Length +
                    " objectVertices=" + Pack.TotalVertices +
                    " objectTriangles=" + Pack.TotalTriangles +
                    " objectTextures=" + Pack.Textures.Length +
                    " doors=" + Pack.Doors.Length +
                    " aaGuns=" + Pack.AAGuns.Length +
                    " terrainChunks=" + Pack.TerrainChunks.Length +
                    " landAtlases=" + Pack.LandTextures.Length);
            }
            catch (Exception e)
            {
                Log.LogError("[AC5Tunnel] failed to load pack (install the resource package: resources\\assets.pack): " + e);
                Pack = null;
            }

            try
            {
                Harmony harmony = new Harmony("local.sp2.ac5tunnel");
                MethodInfo awake = AccessTools.Method(typeof(FlightSceneScript), "Awake");
                MethodInfo prefix = typeof(Ac5TunnelPlugin).GetMethod(
                    "FlightSceneAwakePrefix", BindingFlags.Static | BindingFlags.NonPublic);
                if (awake != null && prefix != null)
                {
                    harmony.Patch(awake, prefix: new HarmonyMethod(prefix));
                    Log.LogInfo("[AC5Tunnel] patched FlightSceneScript.Awake");
                }
                else
                {
                    Log.LogWarning("[AC5Tunnel] FlightSceneScript.Awake or prefix not found");
                }

                MethodInfo loadMap = AccessTools.Method(typeof(DefaultMap), "LoadMap");
                MethodInfo postfix = typeof(Ac5TunnelPlugin).GetMethod(
                    "DefaultMapLoadPostfix", BindingFlags.Static | BindingFlags.NonPublic);
                if (loadMap != null && postfix != null)
                {
                    harmony.Patch(loadMap, postfix: new HarmonyMethod(postfix));
                    Log.LogInfo("[AC5Tunnel] patched DefaultMap.LoadMap");
                }
                else
                {
                    Log.LogWarning("[AC5Tunnel] DefaultMap.LoadMap or postfix not found");
                }

                Ac5KillFeed.InstallHarmony();
                Ac5TunnelRaceActivity.InstallHarmony(harmony);
            }
            catch (Exception e)
            {
                Log.LogError("[AC5Tunnel] patch failed: " + e);
            }
            UpdatePlacementLog();
        }

        private static void UpdatePlacementLog()
        {
            if (Instance == null || Pack == null)
                return;
            try
            {
                Vector3 offset;
                Quaternion rotation;
                float scale;
                Vector3 approach;
                GetPlacement(out offset, out rotation, out scale, out approach);
                Vector3 portal = offset + rotation * (new Vector3(Ac5TunnelMap.SouthX, 1120f, -51200f) * scale);
                Log.LogInfo(
                    "[AC5Tunnel] placement: approach=(" +
                    approach.x.ToString("F1") + "," + approach.y.ToString("F1") + "," + approach.z.ToString("F1") +
                    ") portal=(" +
                    portal.x.ToString("F1") + "," + portal.y.ToString("F1") + "," + portal.z.ToString("F1") +
                    ") scale=" + scale.ToString("F2") +
                    " yaw=" + FixedYaw.ToString("F1"));
            }
            catch (Exception e)
            {
                Log.LogWarning("[AC5Tunnel] placement log failed: " + e.Message);
            }
        }

        private void TeleportToFortress(bool north)
        {
            try
            {
                if (!_enabled.Value || Pack == null)
                    return;
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null || scene.LocalPlayer == null)
                {
                    Log.LogWarning("[AC5Tunnel] teleport skipped: no active flight scene");
                    return;
                }
                Assets.Scripts.Craft.AircraftScript ac = scene.LocalPlayer.Aircraft;
                if (ac == null)
                {
                    Log.LogWarning("[AC5Tunnel] teleport skipped: local player has no aircraft (on foot)");
                    return;
                }
                Vector3 offset;
                Quaternion rotation;
                float scale;
                Vector3 approach;
                GetPlacement(out offset, out rotation, out scale, out approach);
                Vector3 target;
                Quaternion facing;
                if (north)
                {
                    GetNorthPlacement(offset, rotation, scale, out target, out facing);
                }
                else
                {
                    target = approach;
                    facing = rotation;
                }
                Vector3 forward = (facing * Vector3.forward).normalized;
                float speed = StartSpeed.Value;
                ac.GlobalPosition = target;
                try { ac.Rotation = Quaternion.LookRotation(forward, Vector3.up).eulerAngles; } catch { }
                try { ac.transform.rotation = Quaternion.LookRotation(forward, Vector3.up); } catch { }
                try { ac.SetVelocity(forward * speed, true); } catch { }
                try
                {
                    ac.Controls.Pitch = 0f;
                    ac.Controls.Roll = 0f;
                    ac.Controls.Yaw = 0f;
                    ac.Controls.Throttle = 1f;
                    ac.Controls.LandingGearDown = false;
                }
                catch { }
                StartCoroutine(SettleTeleport(ac));
                Log.LogInfo("[AC5Tunnel] teleported local aircraft to arena " +
                    (north ? "north" : "south") + " approach (" +
                    target.x.ToString("F1") + "," + target.y.ToString("F1") + "," + target.z.ToString("F1") +
                    ") speed=" + speed.ToString("F1") + " yaw=" + facing.eulerAngles.y.ToString("F1"));
            }
            catch (Exception e)
            {
                Log.LogWarning("[AC5Tunnel] teleport failed: " + e);
            }
        }

        private IEnumerator SettleTeleport(Assets.Scripts.Craft.AircraftScript ac)
        {
            float until = Time.unscaledTime + 0.5f;
            while (Time.unscaledTime < until)
            {
                if (ac == null)
                    yield break;
                try
                {
                    Rigidbody[] bodies = ac.GetComponentsInChildren<Rigidbody>(true);
                    for (int i = 0; i < bodies.Length; i++)
                        bodies[i].angularVelocity = Vector3.zero;
                    ac.Controls.Pitch = 0f;
                    ac.Controls.Roll = 0f;
                    ac.Controls.Yaw = 0f;
                    ac.Controls.Throttle = 1f;
                }
                catch { }
                yield return new WaitForFixedUpdate();
            }
        }

        private static void GetPlacement(
            out Vector3 offset, out Quaternion rotation, out float scale, out Vector3 approach)
        {
            scale = FixedScale;
            rotation = Quaternion.Euler(0f, FixedYaw, 0f);
            Vector3 localApproach = new Vector3(Ac5TunnelMap.SouthX, Ac5TunnelMap.SouthY, Ac5TunnelMap.SouthZ);
            approach = new Vector3(
                FixedApproachX,
                localApproach.y * scale + FixedBaseY,
                FixedApproachZ);
            offset = approach - rotation * (localApproach * scale);
        }

        private static void GetNorthPlacement(
            Vector3 offset, Quaternion rotation, float scale, out Vector3 target, out Quaternion facing)
        {
            target = offset + rotation * (
                new Vector3(Ac5TunnelMap.SouthX, Ac5TunnelMap.NorthY, Ac5TunnelMap.NorthZ) * scale);
            facing = rotation * Quaternion.Euler(0f, 180f, 0f);
        }

        // The AC5 race XML needs the north start in absolute world coordinates
        // (it used to hardcode 100000,1308,-140500). Derive it from the current
        // placement so the race always starts where AC5FortressNorth is.
        internal static Vector3 NorthStartWorldPosition()
        {
            Vector3 offset;
            Quaternion rotation;
            float scale;
            Vector3 approach;
            GetPlacement(out offset, out rotation, out scale, out approach);
            Vector3 target;
            Quaternion facing;
            GetNorthPlacement(offset, rotation, scale, out target, out facing);
            return target;
        }

        private static void GetStraightPlacement(
            Vector3 offset, Quaternion rotation, float scale, bool southEnd,
            out Vector3 target, out Quaternion facing)
        {
            float z = southEnd ? Ac5TunnelMap.StraightSouthZ : Ac5TunnelMap.StraightNorthZ;
            target = offset + rotation * (
                new Vector3(Ac5TunnelMap.StraightX, Ac5TunnelMap.StraightY, z) * scale);
            facing = southEnd ? rotation : rotation * Quaternion.Euler(0f, 180f, 0f);
        }

        // Parked on the floor of shared hall H1..H5, facing south along the
        // tunnel (the same direction as the north straight start / race).
        private static void GetHallPlacement(
            Vector3 offset, Quaternion rotation, float scale, int hall,
            out Vector3 target, out Quaternion facing)
        {
            float[] h = HallStarts[hall];
            target = offset + rotation * (new Vector3(h[0], h[1], h[2]) * scale);
            facing = rotation * Quaternion.Euler(0f, 180f, 0f);
        }

        internal static float DistanceToArena(Vector3 worldPosition)
        {
            Vector3 local = ArenaLocalPoint(worldPosition);
            float minX = Ac5Params.F("ArenaFootprint", "MinX", -26000f);
            float maxX = Ac5Params.F("ArenaFootprint", "MaxX", 3000f);
            float minZ = Ac5Params.F("ArenaFootprint", "MinZ", -59000f);
            float maxZ = Ac5Params.F("ArenaFootprint", "MaxZ", 39000f);
            float dx = Mathf.Max(0f, Mathf.Max(minX - local.x, local.x - maxX));
            float dz = Mathf.Max(0f, Mathf.Max(minZ - local.z, local.z - maxZ));
            return Mathf.Sqrt(dx * dx + dz * dz) * FixedScale;
        }

        // Maps an absolute (GlobalPosition) point into the arena's source-local
        // coordinates (e.g. the tunnel centreline is x = -8785, z = -54500..24064).
        internal static Vector3 ArenaLocalPoint(Vector3 worldPosition)
        {
            Vector3 offset;
            Quaternion rotation;
            float scale;
            Vector3 approach;
            GetPlacement(out offset, out rotation, out scale, out approach);
            return Quaternion.Inverse(rotation) * (worldPosition - offset) / Mathf.Max(0.01f, scale);
        }

        // 0.13.86: convert a world rotation into the arena's source-local frame
        // (used by the ghost-track recorder). Scale does not affect rotation.
        internal static Quaternion ArenaLocalRotation(Quaternion worldRotation)
        {
            Vector3 offset;
            Quaternion rotation;
            float scale;
            Vector3 approach;
            GetPlacement(out offset, out rotation, out scale, out approach);
            return Quaternion.Inverse(rotation) * worldRotation;
        }

        // Runs before FlightSceneScript.Awake creates StartLocationManager. It
        // adds an optional start point for DefaultMap but never changes the
        // selected start location.
        private static void FlightSceneAwakePrefix()
        {
            try
            {
                if (Instance == null || Pack == null || !Instance._enabled.Value)
                    return;
                Assets.Scripts.Game game = Assets.Scripts.Game.Instance;
                if (game == null || game.CurrentLevel == null || !game.CurrentLevel.IsSandbox)
                    return;
                if (!(game.CurrentMap is DefaultMap))
                    return;
                Ac5TunnelRaceActivity.TryRegisterFromGame();

                LocationSettings locations = game.Settings.Cloud.Locations;
                MapStartingLocations mapLocations = locations.GetAvailableLocations(StockMapId);
                // Both air start locations use 250 m/s by request.
                float speed = Ac5Params.F("Starts", "InitialSpeed", 250f);
                Vector3 offset;
                Quaternion rotation;
                float scale;
                Vector3 approach;
                GetPlacement(out offset, out rotation, out scale, out approach);
                // Raise the offshore approach spawn a little above its old
                // 1178 m world height so the plane starts with more clearance
                // over the plateau and the portal hill ahead.
                Vector3 approachSpawn = approach + Vector3.up * Ac5Params.F("Starts", "ApproachSpawnUp", 150f);
                RegisterStartIfMissing(
                    locations, mapLocations, StartId,
                    "AC5 Tunnel Arena Approach (offshore)",
                    "South portal of the compact AC5 M27a tunnel arena island: the complete tunnel, a shrunken terrain and a northern city accent.",
                    approachSpawn, rotation, speed, false);

                Vector3 northPosition;
                Quaternion northFacing;
                GetNorthPlacement(offset, rotation, scale, out northPosition, out northFacing);
                RegisterStartIfMissing(
                    locations, mapLocations, NorthStartId,
                    "AC5 Tunnel Arena North (city)",
                    "North exit of the compact AC5 M27a tunnel arena, outside the city-side portal and looking back into the tunnel.",
                    northPosition, northFacing, speed, false);

                Vector3 straightSouth;
                Quaternion straightSouthFacing;
                GetStraightPlacement(offset, rotation, scale, true, out straightSouth, out straightSouthFacing);
                RegisterStartIfMissing(
                    locations, mapLocations, StraightSouthStartId,
                    "AC5 Tunnel Straight (South End)",
                    "Parked on the tunnel floor at the south end of the longest straight run, facing north along it.",
                    straightSouth, straightSouthFacing, 0f, true);

                Vector3 straightNorth;
                Quaternion straightNorthFacing;
                GetStraightPlacement(offset, rotation, scale, false, out straightNorth, out straightNorthFacing);
                RegisterStartIfMissing(
                    locations, mapLocations, StraightNorthStartId,
                    "AC5 Tunnel Straight (North End)",
                    "Parked on the tunnel floor at the north end of the longest straight run, facing south along it.",
                    straightNorth, straightNorthFacing, 0f, true);

                // 0.13.41: ground teleport points in all five shared route halls.
                for (int hall = 0; hall < HallStarts.Length; hall++)
                {
                    Vector3 hallPos;
                    Quaternion hallFacing;
                    GetHallPlacement(offset, rotation, scale, hall, out hallPos, out hallFacing);
                    string hallNo = (hall + 1).ToString();
                    RegisterStartIfMissing(
                        locations, mapLocations, HallStartIdPrefix + hallNo,
                        "AC5 Tunnel Hall H" + hallNo + " (ground)",
                        "Parked on the floor in the shared route-choice hall H" + hallNo +
                        ", facing south along the tunnel.",
                        hallPos, hallFacing, 0f, true);
                }
            }
            catch (Exception e)
            {
                Log.LogError("[AC5Tunnel] failed to register approach start: " + e);
            }
        }

        // 0.13.36: every user change made in the Gravy / BepInEx config is
        // written to resources\params.local.cfg. params.cfg stays the shipped
        // parameter package; the local file wins at the next startup.
        private void TrackOverride<T>(ConfigEntry<T> entry, string section, string key)
        {
            entry.SettingChanged += delegate
            {
                Ac5Params.SaveOverride(section, key, entry.Value);
            };
        }

        private void TrackLocalOverrides()
        {
            TrackOverride(_enabled, "General", "Enabled");
            TrackOverride(_startSpeed, "Tunnel", "StartSpeed");
            TrackOverride(_clearSky, "Environment", "ClearSky");
            TrackOverride(_hazeStrength, "Environment", "HazeStrength");
            TrackOverride(_atmosphereRange, "Environment", "AtmosphereRange");
            TrackOverride(_tunnelTint, "Environment", "TunnelTint");
            TrackOverride(_hudViewEnabled, "HudView", "Enabled");
            TrackOverride(_hudViewShowHeading, "HudView", "ShowHeading");
            TrackOverride(_hudViewShowSpeedAlt, "HudView", "ShowSpeedAlt");
            TrackOverride(_hudViewShowVelocityVector, "HudView", "ShowVelocityVector");
            TrackOverride(_hudViewShowPitchLadder, "HudView", "ShowPitchLadder");
            TrackOverride(_hudViewShowWeapons, "HudView", "ShowWeapons");
            TrackOverride(_hudViewShowWhiskey, "HudView", "ShowWhiskey");
            TrackOverride(_hudViewUnitSystem, "HudView", "UnitSystem");
            TrackOverride(_hudViewFov, "HudView", "Fov");
            TrackOverride(_hudViewForward, "HudView", "ForwardClearance");
            TrackOverride(_hudViewUp, "HudView", "UpOffset");
            TrackOverride(_tunnelMusicEnabled, "TunnelMusic", "Enabled");
            TrackOverride(_tunnelMusicVolume, "TunnelMusic", "Volume");
            TrackOverride(_unitsEnabled, "Units", "Enabled");
            TrackOverride(_bossHealth, "Boss", "Health");
            TrackOverride(_bossFallSeconds, "Boss", "FallSeconds");
            TrackOverride(_bossShowHealthBar, "Boss", "ShowHealthBar");
            TrackOverride(_catchupEnabled, "Catchup", "Enabled");
            TrackOverride(_catchupTargetMeters, "Catchup", "TargetMeters");
            TrackOverride(_catchupMaxDragChangePercent, "Catchup", "MaxDragChangePercent");
            TrackOverride(_catchupLeaderDragIncreasePercent, "Catchup", "LeaderMaxDragIncreasePercent");
            TrackOverride(_catchupKp, "Catchup", "Kp");
            TrackOverride(_catchupKi, "Catchup", "Ki");
            TrackOverride(_catchupKd, "Catchup", "Kd");
            TrackOverride(_killTimeBonusEnabled, "Race", "KillTimeBonusEnabled");
            TrackOverride(_killTimeBonusSecondsPerMinute, "Race", "KillTimeBonusSecondsPerMinute");
            TrackOverride(_killTimeBonusMaxPerRaceSeconds, "Race", "KillTimeBonusMaxPerRaceSeconds");
        }

        // 0.13.26: params.cfg is the parameter package and is authoritative;
        // the BepInEx cfg stays as the Gravy UI / temporary local tuning layer.
        private void ApplyParamsOverrides()
        {
            try
            {
                _enabled.Value = Ac5Params.B("General", "Enabled", _enabled.Value);
                _startSpeed.Value = Ac5Params.F("Tunnel", "StartSpeed", _startSpeed.Value);
                _clearSky.Value = Ac5Params.B("Environment", "ClearSky", _clearSky.Value);
                _hazeStrength.Value = Ac5Params.I("Environment", "HazeStrength", _hazeStrength.Value);
                _atmosphereRange.Value = Ac5Params.I("Environment", "AtmosphereRange", _atmosphereRange.Value);
                _tunnelTint.Value = Ac5Params.I("Environment", "TunnelTint", _tunnelTint.Value);
                _hudViewEnabled.Value = Ac5Params.B("HudView", "Enabled", _hudViewEnabled.Value);
                _hudViewShowHeading.Value = Ac5Params.B("HudView", "ShowHeading", _hudViewShowHeading.Value);
                _hudViewShowSpeedAlt.Value = Ac5Params.B("HudView", "ShowSpeedAlt", _hudViewShowSpeedAlt.Value);
                _hudViewShowVelocityVector.Value = Ac5Params.B("HudView", "ShowVelocityVector", _hudViewShowVelocityVector.Value);
                _hudViewShowPitchLadder.Value = Ac5Params.B("HudView", "ShowPitchLadder", _hudViewShowPitchLadder.Value);
                _hudViewShowWeapons.Value = Ac5Params.B("HudView", "ShowWeapons", _hudViewShowWeapons.Value);
                _hudViewShowWhiskey.Value = Ac5Params.B("HudView", "ShowWhiskey", _hudViewShowWhiskey.Value);
                _hudViewUnitSystem.Value = Ac5Params.I("HudView", "UnitSystem", _hudViewUnitSystem.Value);
                _hudViewFov.Value = Ac5Params.F("HudView", "Fov", _hudViewFov.Value);
                _hudViewForward.Value = Ac5Params.F("HudView", "ForwardClearance", _hudViewForward.Value);
                _hudViewUp.Value = Ac5Params.F("HudView", "UpOffset", _hudViewUp.Value);
                _tunnelMusicEnabled.Value = Ac5Params.B("TunnelMusic", "Enabled", _tunnelMusicEnabled.Value);
                _tunnelMusicVolume.Value = Ac5Params.F("TunnelMusic", "Volume", _tunnelMusicVolume.Value);
                _unitsEnabled.Value = Ac5Params.B("Units", "Enabled", _unitsEnabled.Value);
                _bossHealth.Value = Ac5Params.I("Boss", "Health", _bossHealth.Value);
                _bossFallSeconds.Value = Ac5Params.I("Boss", "FallSeconds", _bossFallSeconds.Value);
                _bossShowHealthBar.Value = Ac5Params.B("Boss", "ShowHealthBar", _bossShowHealthBar.Value);
                _catchupEnabled.Value = Ac5Params.B("Catchup", "Enabled", _catchupEnabled.Value);
                _catchupTargetMeters.Value = Ac5Params.F("Catchup", "TargetMeters", _catchupTargetMeters.Value);
                _catchupMaxDragChangePercent.Value = Ac5Params.F("Catchup", "MaxDragChangePercent", _catchupMaxDragChangePercent.Value);
                _catchupLeaderDragIncreasePercent.Value = Ac5Params.F("Catchup", "LeaderMaxDragIncreasePercent", _catchupLeaderDragIncreasePercent.Value);
                _catchupKp.Value = Ac5Params.F("Catchup", "Kp", _catchupKp.Value);
                _catchupKi.Value = Ac5Params.F("Catchup", "Ki", _catchupKi.Value);
                _catchupKd.Value = Ac5Params.F("Catchup", "Kd", _catchupKd.Value);
                _killTimeBonusEnabled.Value = Ac5Params.B("Race", "KillTimeBonusEnabled", _killTimeBonusEnabled.Value);
                _killTimeBonusSecondsPerMinute.Value = Ac5Params.F("Race", "KillTimeBonusSecondsPerMinute", _killTimeBonusSecondsPerMinute.Value);
                _killTimeBonusMaxPerRaceSeconds.Value = Ac5Params.F("Race", "KillTimeBonusMaxPerRaceSeconds", _killTimeBonusMaxPerRaceSeconds.Value);
            }
            catch (Exception e)
            {
                Log.LogWarning("[AC5Tunnel] apply params failed: " + e.Message);
            }
        }

        private static void RegisterStartIfMissing(
            LocationSettings locations, MapStartingLocations mapLocations, string id,
            string title, string description, Vector3 position, Quaternion facing, float speed, bool startOnGround)
        {
            if (mapLocations != null)
            {
                for (int i = 0; i < mapLocations.StartingLocations.Count; i++)
                {
                    StartLocationData existing = mapLocations.StartingLocations[i];
                    if (existing == null || existing.Id != id)
                        continue;
                    // 2026-12-30: the arena moved (0.13.25). A start with the
                    // same id already exists in every player's saved locations
                    // (old coordinates), so returning here would leave them
                    // spawning at the old place. Refresh the saved entry.
                    if (existing.Position != position
                        || existing.Rotation != facing.eulerAngles
                        || existing.InitialSpeed != speed
                        || existing.StartOnGround != (bool?)startOnGround)
                    {
                        existing.Position = position;
                        existing.Rotation = facing.eulerAngles;
                        existing.InitialSpeed = speed;
                        existing.InitialVelocity = facing * Vector3.forward * speed;
                        existing.InitialThrottle = startOnGround ? 0f : 1f;
                        existing.StartOnGround = startOnGround;
                        existing.DisplayName = title;
                        existing.Description = description;
                        Log.LogInfo(
                            "[AC5Tunnel] updated DefaultMap start '" + id +
                            "' at (" + position.x.ToString("F1") + "," +
                            position.y.ToString("F1") + "," +
                            position.z.ToString("F1") + ")");
                    }
                        return;
                }
            }
            StartLocationData data = new StartLocationData(
                id,
                title,
                "New Yoke Island",
                StartLocationType.Default,
                position,
                facing.eulerAngles,
                facing * Vector3.forward * speed,
                startOnGround);
            data.InitialSpeed = speed;
            data.InitialThrottle = startOnGround ? 0f : 1f;
            data.Description = description;
            locations.RegisterDefaultLocation(StockMapId, data);
            Log.LogInfo(
                "[AC5Tunnel] added DefaultMap start '" + id +
                "' at (" + position.x.ToString("F1") + "," + position.y.ToString("F1") + "," + position.z.ToString("F1") + ")");
        }

        // Postfix of the stock DefaultMap.LoadMap: keeps the entire SP2 world
        // and start locations intact, then parents the AC5 fortress geometry
        // under the default map level at the configured offset/rotation/scale.
        private static void DefaultMapLoadPostfix(LevelInfo level, MapLoadResult __result)
        {
            try
            {
                if (Instance == null || Pack == null || !Instance._enabled.Value)
                    return;
                if (level == null || !level.IsSandbox)
                    return;
                if (__result == null || __result.LevelScript == null)
                    return;
                Ac5TunnelRaceActivity.TryRegisterFromGame();

                int submeshTotal;
                int terrainTriangles;
                GameObject root = Ac5TunnelMap.BuildFortressRoot(out submeshTotal, out terrainTriangles);
                Vector3 offset;
                Quaternion rotation;
                float scale;
                Vector3 approach;
                GetPlacement(out offset, out rotation, out scale, out approach);

                root.transform.SetParent(__result.LevelScript.transform, false);
                root.transform.localPosition = offset;
                root.transform.localRotation = rotation;
                root.transform.localScale = new Vector3(scale, scale, scale);
                __result.RootObjects.Add(root);
                Log.LogInfo(
                    "[AC5Tunnel] added fortress to DefaultMap: scale=" + scale.ToString("F2") +
                    " yaw=" + FixedYaw.ToString("F1") +
                    " approach=(" + approach.x.ToString("F1") + "," + approach.y.ToString("F1") + "," + approach.z.ToString("F1") + ")" +
                    " rootOffset=(" + offset.x.ToString("F1") + "," + offset.y.ToString("F1") + "," + offset.z.ToString("F1") + ")");
            }
            catch (Exception e)
            {
                Log.LogError("[AC5Tunnel] failed to add fortress to DefaultMap: " + e);
            }
        }
    }
}
