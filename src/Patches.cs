using System;
using System.Threading.Tasks;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace SequentialBossSpawn
{
    /// <summary>
    /// 所有 Harmony 补丁集中在这里。
    ///
    /// 打点依据（均来自 Assembly-CSharp.dll 的元数据，已逐个核对签名与可见性）：
    ///   BossSpawnScenario.Init(BossLocationSpawn[] bossWaves)      —— public
    ///   BossSpawnScenario.Run(List&lt;BotZone&gt; pmcZones, EBotsSpawnMode spawnMode) —— public
    ///   BotBossSpawn.Spawn(BossLocationSpawn wave, BotSpawnParams, BotCreationData) —— public, 返回 Task
    ///   EFT.BotSpawner.ActivateBotsByWave(BossLocationSpawn wave)  —— public
    /// </summary>
    internal static class Patches
    {
        internal static void Apply(Harmony harmony)
        {
            harmony.PatchAll(typeof(Patches).Assembly);
        }
    }

    /// <summary>
    /// 1) 在 BossSpawnScenario 初始化 / 运行时，把“同区 boss 波次”从原版调度数组里摘出去。
    ///    两个入口都挂，保证无论走哪条路径都能拿到那份有序数组。
    /// </summary>
    [HarmonyPatch(typeof(BossSpawnScenario), "Init", new Type[] { typeof(BossLocationSpawn[]) })]
    internal class Patch_Scenario_Init
    {
        [HarmonyPostfix]
        private static void Postfix(BossSpawnScenario __instance)
        {
            try { BossChainController.CaptureScenario(__instance); }
            catch (Exception e) { Plugin.Log.LogError("[Init] " + e); }
        }
    }

    [HarmonyPatch(typeof(BossSpawnScenario), "Run", new Type[] { typeof(System.Collections.Generic.List<BotZone>), typeof(EBotsSpawnMode) })]
    internal class Patch_Scenario_Run
    {
        [HarmonyPrefix]
        private static void Prefix(BossSpawnScenario __instance)
        {
            try { BossChainController.CaptureScenario(__instance); }
            catch (Exception e) { Plugin.Log.LogError("[Run] " + e); }
        }
    }

    /// <summary>
    /// 2) 硬保险：任何要刷“链上 boss”的调用，只要还没轮到，就拦下来。
    ///    这样即使上面那步的摘除因为版本差异失效，也不会开局全刷。
    /// </summary>
    [HarmonyPatch(typeof(BotBossSpawn), "Spawn",
        new Type[] { typeof(BossLocationSpawn), typeof(BotSpawnParams), typeof(BotCreationData) })]
    internal class Patch_BotBossSpawn_Spawn
    {
        [HarmonyPrefix]
        private static bool Prefix(BotBossSpawn __instance, BossLocationSpawn wave, ref Task __result)
        {
            try
            {
                BossChainController.CaptureSpawner(__instance != null ? __instance._spawner : null);

                if (BossChainController.ShouldBlock(wave))
                {
                    // 原方法返回 Task，必须给个已完成的任务，否则调用方 await 会空引用
                    __result = Task.CompletedTask;
                    return false;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[Spawn] " + e);
            }
            return true;
        }
    }

    /// <summary>
    /// 3) 顺带从原版入口拿一次 BotSpawner 引用（每局新的实例会触发一次重置）。
    /// </summary>
    [HarmonyPatch(typeof(BotSpawner), "ActivateBotsByWave", new Type[] { typeof(BossLocationSpawn) })]
    internal class Patch_BotSpawner_ActivateByWave
    {
        [HarmonyPrefix]
        private static void Prefix(BotSpawner __instance)
        {
            try { BossChainController.CaptureSpawner(__instance); }
            catch (Exception e) { Plugin.Log.LogError("[ActivateBotsByWave] " + e); }
        }
    }

    /// <summary>
    /// 4) 刷点锁（Spawn Point Lock）——解决“杀完一波必须跑开 150 米，下一波才肯刷在宿舍楼”。
    ///
    /// 原版逻辑（SpawnPoint.IsInPlayersIndividualLimits）：
    ///   一个刷点被用过之后会记住“最近玩家”（_lastNearestPlayerId），
    ///   在 lockSpawnCheckRadius（base.json 的 LockSpawnCheckRadius，默认 150 米）范围内，
    ///   同一个玩家在锁定期内不能再用这个点。所以人站在宿舍楼里，
    ///   楼里那 7 个点（全在 21 米内）全部被判为不可用，下一波只能刷去备用区。
    ///
    /// 本补丁的规则：
    ///   - 只对配置文件 chainZones 里的区生效，其它区保持原版行为；
    ///   - 玩家距离刷点 >= minSpawnDistance（默认 8 米）→ 判可用，无视 150 米锁；
    ///   - 距离 &lt; minSpawnDistance → 判不可用，避免 boss 刷在脸上。
    ///
    /// SpawnPoint 在 0.14 里是 sealed class，patch 具体类一定拦得到，
    /// 不存在“子类覆盖导致漏拦”的问题。
    /// </summary>
    [HarmonyPatch(typeof(EFT.Game.Spawning.SpawnPoint), "IsInPlayersIndividualLimits",
        new Type[] { typeof(BotCreationData) })]
    internal class Patch_SpawnPoint_IsInPlayersIndividualLimits
    {
        [HarmonyPrefix]
        private static bool Prefix(EFT.Game.Spawning.SpawnPoint __instance, ref bool __result)
        {
            try
            {
                if (__instance == null) return true;

                float minDist = JsoncConfig.Current != null ? JsoncConfig.Current.MinSpawnDistance : 0f;
                if (minDist <= 0f) return true;              // 没开保护，交给原逻辑

                // 取区名：优先走 BotZone 字段，BotZoneName 属性在 BotZone 为空时可能抛异常
                string zoneName = null;
                var zone = __instance.BotZone;
                if (zone != null)
                {
                    try { zoneName = zone.NameZone; } catch { }
                }
                if (string.IsNullOrEmpty(zoneName))
                {
                    try { zoneName = __instance.BotZoneName; } catch { }
                }

                if (!BossChainController.IsChainZoneName(zoneName)) return true;

                var player = BossChainController.GetLocalPlayer();
                if (player == null) return true;

                float d = Vector3.Distance(player.Position, __instance.Position);

                if (d < minDist)
                {
                    // 离玩家太近：这个点这一轮不可用（同区其它点仍然可用）
                    __result = false;
                    return false;
                }

                // 距离够：无视原版的 150 米刷点锁，允许连续刷在同一栋楼里
                __result = true;
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[Limit] " + e);
            }
            return true;
        }
    }
}
