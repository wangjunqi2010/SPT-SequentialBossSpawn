using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace SequentialBossSpawn
{
    /// <summary>
    /// 插件入口。
    ///
    /// 解决的问题：
    ///   SPT 3.7.1 时代，把多个 boss 的 BossZone 都设成同一个区（如 ZoneDormitory），
    ///   因为客户端有“总量上限 + 刷新队列”，实际表现是“打死一组才刷下一组”。
    ///   到 EFT 0.14 / SPT 4.x，刷怪系统被重写（NonWaveGroupScenario 等），
    ///   加上 IgnoreMaxBots 直接绕过上限，于是开局所有 boss 一股脑全刷出来。
    ///
    /// 本模组的做法：
    ///   1) 在客户端把“同区 boss 波次”从原版调度里摘出来（原版不再刷它们）；
    ///   2) 自己按配置文件的顺序，一组一组地调用原版的刷怪入口；
    ///   3) 轮询该组所有成员是否全部阵亡，全清后等 N 秒再刷下一组；
    ///   4) 不同刷怪区的 boss（如海关烂尾楼的三狗）完全不参与，仍按原版开局刷新。
    ///
    /// 配置：BepInEx/plugins/SequentialBossSpawn/SequentialBossSpawn.jsonc（JSONC，带中文注释）
    /// </summary>
    [BepInPlugin(Guid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.local.spt.sequentialbossspawn";
        public const string PluginName = "SequentialBossSpawn";
        public const string PluginVersion = "1.2.0";

        internal static Plugin Instance { get; private set; }
        internal static ManualLogSource Log { get; private set; }

        /// <summary>
        /// 应急总开关。日常调整顺序 / 间隔请改 SequentialBossSpawn.jsonc。
        /// 这个留在这里是为了能在 BepInEx 的配置管理器里一键关掉整个模组。
        /// </summary>
        internal static ConfigEntry<bool> Enable;

        private Harmony _harmony;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            Enable = Config.Bind(
                "1-总开关", "Enable", true,
                "模组应急总开关。详细配置（刷新顺序 / 间隔 / 备用刷新点）在同目录的 " +
                "SequentialBossSpawn.jsonc 里，两个开关都为 true 才生效。");

            // 首次运行会生成带中文注释的默认 jsonc；之后每局开始时再检查是否被改动
            JsoncConfig.Load(true);

            _harmony = new Harmony(Guid);
            try
            {
                Patches.Apply(_harmony);
                Log.LogInfo(PluginName + " v" + PluginVersion + " 已加载，Harmony 补丁已应用。");
            }
            catch (System.Exception e)
            {
                Log.LogError("Harmony 补丁应用失败：" + e);
            }
        }

        private void Update()
        {
            try
            {
                BossChainController.Tick();
            }
            catch (System.Exception e)
            {
                Log.LogError("Tick 异常：" + e);
            }
        }

        private void OnDestroy()
        {
            try { BossChainController.Shutdown(); } catch { }
            if (_harmony != null)
            {
                try { _harmony.UnpatchSelf(); } catch { }
            }
        }

        /// <summary>cfg 总开关 与 jsonc 的 enabled 都为 true 时才生效。</summary>
        internal static bool IsEnabled
        {
            get
            {
                if (Enable != null && !Enable.Value) return false;
                var c = JsoncConfig.Current;
                return c == null || c.Enabled;
            }
        }

        internal static void Verbose(string msg)
        {
            var c = JsoncConfig.Current;
            if (c != null && c.VerboseLog && Log != null)
                Log.LogInfo(msg);
        }
    }
}
