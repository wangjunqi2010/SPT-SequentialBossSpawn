using System;
using System.Collections.Generic;
using System.Linq;
using EFT;
using UnityEngine;

namespace SequentialBossSpawn
{
    /// <summary>顺序刷新链上的一组 boss。</summary>
    internal sealed class ChainEntry
    {
        /// <summary>原版波次对象（就是 base.json 里那条 BossLocationSpawn）。</summary>
        public BossLocationSpawn Wave;

        /// <summary>在 base.json 里的原始下标，用于日志核对顺序。</summary>
        public int SourceIndex = -1;

        /// <summary>这一组被全部清空后，隔多少秒刷下一组（来自配置）。</summary>
        public float Delay = 10f;

        /// <summary>这一组包含的所有角色（boss 本体 + 会实际刷出来的小弟类型）。</summary>
        public readonly List<WildSpawnType> Roles = new List<WildSpawnType>();

        public string Name { get { return Wave != null ? Wave.BossName : "?"; } }
    }

    /// <summary>组内一个被追踪的单位。Owner 可能为空（只靠轮询兜底发现的）。</summary>
    internal sealed class TrackedUnit
    {
        public BotOwner Owner;
        public Player Player;
        public WildSpawnType Role;

        public bool IsAlive()
        {
            try
            {
                if (Player != null)
                {
                    var hc = Player.HealthController;
                    if (hc != null) return hc.IsAlive;
                }
            }
            catch { }

            try
            {
                if (Owner != null) return !Owner.IsDead;
            }
            catch { }

            return false;
        }
    }

    internal enum ChainState
    {
        Idle,          // 等首组
        WaitingSpawn,  // 已发起刷新，等组内单位出现
        Fighting,      // 组已就位，等它被清空
        WaitingNext,   // 组已清空，倒计时刷下一组
        Done           // 全部刷完
    }

    /// <summary>
    /// 顺序刷新核心逻辑。
    ///
    /// 生命周期：CaptureScenario() 拿到本局的有序 boss 波次数组 → 按配置文件排序、把链上的摘出来 →
    /// Tick() 里按状态机推进：刷第 N 组 → 等组内单位出现 → 等全部阵亡 → 延迟 → 刷第 N+1 组。
    /// </summary>
    internal static class BossChainController
    {
        /// <summary>进入 Fighting 后至少这么多秒才接受“已清空”，避免刚刷出来就被误判。</summary>
        private const float MinFightSeconds = 3f;

        private static readonly JsoncRoot EmptyConfig = new JsoncRoot();

        private static readonly List<ChainEntry> Chain = new List<ChainEntry>();

        private static BossSpawnScenario _scenario;
        private static BotSpawner _spawner;
        private static bool _subscribed;

        private static ChainState _state = ChainState.Idle;
        private static float _stateSince;
        private static float _nextSpawnAt;
        private static int _index = -1;
        private static bool _fallbackUsed;
        private static bool _captured;

        private static BossLocationSpawn _approvedWave;
        private static readonly HashSet<WildSpawnType> ActiveRoles = new HashSet<WildSpawnType>();
        private static readonly Dictionary<string, TrackedUnit> Tracked = new Dictionary<string, TrackedUnit>();
        private static readonly List<TrackedUnit> NudgeTargets = new List<TrackedUnit>();
        private static float _lastNudgeAt;

        private static BotZone _chainZone;
        private static Vector3 _chainZoneCenter;

        private static JsoncRoot Cfg
        {
            get
            {
                var c = JsoncConfig.Current;
                return c ?? EmptyConfig;
            }
        }

        // ------------------------------------------------------------------
        // 对外入口（由 Harmony 补丁调用）
        // ------------------------------------------------------------------

        internal static void CaptureSpawner(BotSpawner spawner)
        {
            if (spawner == null) return;

            if (!ReferenceEquals(_spawner, spawner))
            {
                // 换了一个 BotSpawner 实例 —— 说明是新的一局。
                // 注意：这里【不能】清空 Chain。BossSpawnScenario 有可能比 BotSpawner 更早初始化，
                // 那样会把刚抓到的链冲掉。链的重置统一交给 CaptureScenario 负责。
                if (_spawner != null) Unsubscribe(_spawner);
                _spawner = spawner;
                Subscribe(spawner);
                Plugin.Verbose("[Chain] 捕获到新的 BotSpawner。");
            }
            else if (!_subscribed)
            {
                Subscribe(spawner);
            }
        }

        /// <summary>拿到本局的有序 boss 波次，按配置排序，并把链上的从原版调度里摘除。幂等。</summary>
        internal static void CaptureScenario(BossSpawnScenario scenario)
        {
            if (scenario == null) return;
            if (ReferenceEquals(_scenario, scenario) && _captured) return;

            BossLocationSpawn[] waves = null;
            try { waves = scenario.BossSpawnWaves; }
            catch (Exception e) { Plugin.Log.LogError("[Chain] 读取 BossSpawnWaves 失败：" + e); }

            if (waves == null || waves.Length == 0)
            {
                // 数组还没准备好就再来一次，不锁定
                Plugin.Verbose("[Chain] 本局暂时没有 boss 波次，稍后重试。");
                return;
            }

            // 每局开始时检查一次配置文件是否被改过
            JsoncConfig.Load(false);

            _scenario = scenario;
            _captured = true;
            ResetChainState();

            var cfg = Cfg;
            var chainZones = cfg.ChainZones;

            var candidates = new List<BossLocationSpawn>();
            var sourceIndex = new Dictionary<BossLocationSpawn, int>();
            var keep = new List<BossLocationSpawn>(waves.Length);

            for (int i = 0; i < waves.Length; i++)
            {
                var w = waves[i];
                if (w == null) continue;

                if (IsInChainZone(w, chainZones))
                {
                    candidates.Add(w);
                    sourceIndex[w] = i;
                }
                else
                {
                    keep.Add(w);
                }
            }

            var ordered = BuildOrder(candidates, cfg, keep);

            if (ordered.Count == 0)
            {
                Plugin.Verbose("[Chain] 没有 boss 落在 ChainZones 里（或都被配置排除了），模组不介入。");
                return;
            }

            foreach (var w in ordered)
            {
                var entry = new ChainEntry
                {
                    Wave = w,
                    SourceIndex = sourceIndex.ContainsKey(w) ? sourceIndex[w] : -1,
                    Delay = DelayOf(cfg, w)
                };
                CollectRoles(w, entry.Roles);
                Chain.Add(entry);

                Plugin.Verbose(string.Format(
                    "[Chain] 第 {0} 组 <- 源下标 {1}: {2} @ {3}  清空后等 {4} 秒  成员类型=[{5}]",
                    Chain.Count, entry.SourceIndex, w.BossName, w.BossZone, entry.Delay,
                    string.Join(", ", entry.Roles.Select(r => r.ToString()).ToArray())));
            }

            // 关键一步：把链上的波次从原版调度数组里移除，原版就不会再自动刷它们了。
            try
            {
                scenario.BossSpawnWaves = keep.ToArray();
                Plugin.Log.LogInfo(string.Format(
                    "[Chain] 已接管 {0} 组 boss 的顺序刷新，原版保留 {1} 个波次（含其它刷怪区的 boss）。",
                    Chain.Count, keep.Count));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[Chain] 改写 BossSpawnWaves 失败（将只依赖 Spawn 拦截）：" + e);
            }
        }

        /// <summary>是否要拦下这次刷新。</summary>
        internal static bool ShouldBlock(BossLocationSpawn wave)
        {
            if (wave == null) return false;
            if (Chain.Count == 0) return false;

            var entry = Chain.FirstOrDefault(e => e.Wave != null && e.Wave.BossName == wave.BossName);
            if (entry == null) return false;              // 不在链上（例如三狗）→ 放行

            if (_approvedWave != null && _approvedWave.BossName == wave.BossName)
                return false;                             // 正好轮到它 → 放行

            Plugin.Verbose("[Chain] 拦下未轮到刷新的 boss：" + wave.BossName);
            return true;
        }

        // ------------------------------------------------------------------
        // 主循环
        // ------------------------------------------------------------------

        internal static void Tick()
        {
            if (!Plugin.IsEnabled) return;
            if (Chain.Count == 0) return;
            if (_spawner == null) return;

            var cfg = Cfg;
            float now = Time.time;

            switch (_state)
            {
                case ChainState.Idle:
                    if (_stateSince <= 0f) _stateSince = now;
                    if (now - _stateSince >= cfg.FirstGroupDelay)
                    {
                        _index = 0;
                        SpawnCurrent("开局首组");
                    }
                    break;

                case ChainState.WaitingSpawn:
                    PollExistingBots();
                    if (AliveCount() > 0)
                    {
                        _state = ChainState.Fighting;
                        _stateSince = now;
                        Plugin.Log.LogInfo(string.Format("[Chain] 第 {0}/{1} 组 {2} 已就位。",
                            _index + 1, Chain.Count, Chain[_index].Name));
                    }
                    else if (cfg.Fallback.Enabled
                             && !_fallbackUsed
                             && now - _stateSince >= cfg.Fallback.TimeoutSeconds)
                    {
                        TryFallbackSpawn();
                    }
                    break;

                case ChainState.Fighting:
                    PollExistingBots();
                    if (now - _stateSince < MinFightSeconds) break;
                    if (AliveCount() == 0)
                    {
                        float delay = Chain[_index].Delay;
                        Plugin.Log.LogInfo(string.Format("[Chain] 第 {0}/{1} 组 {2} 已全部阵亡，{3} 秒后刷下一组。",
                            _index + 1, Chain.Count, Chain[_index].Name, delay));
                        _approvedWave = null;
                        _nextSpawnAt = now + delay;
                        _state = ChainState.WaitingNext;
                        _stateSince = now;
                    }
                    break;

                case ChainState.WaitingNext:
                    if (now >= _nextSpawnAt)
                    {
                        _index++;
                        if (_index >= Chain.Count)
                        {
                            _state = ChainState.Done;
                            Plugin.Log.LogInfo("[Chain] 所有 boss 组都已刷完。");
                        }
                        else
                        {
                            SpawnCurrent("上一组已清空");
                        }
                    }
                    break;
            }

            UpdateNudges(now);
        }

        internal static void Shutdown()
        {
            if (_spawner != null) Unsubscribe(_spawner);
            _spawner = null;
            _scenario = null;
            Chain.Clear();
        }

        // ------------------------------------------------------------------
        // 排序 / 配置
        // ------------------------------------------------------------------

        /// <summary>按配置里的 order 排出实际刷新顺序。keep 会被追加“不接管”的波次。</summary>
        private static List<BossLocationSpawn> BuildOrder(
            List<BossLocationSpawn> candidates, JsoncRoot cfg, List<BossLocationSpawn> keep)
        {
            var ordered = new List<BossLocationSpawn>();

            // order 为空 = 自动按 base.json 里从上到下的顺序
            if (cfg.Order == null || cfg.Order.Count == 0)
            {
                Plugin.Verbose("[Chain] order 为空，按 base.json 原始顺序刷新。");
                ordered.AddRange(candidates);
                return ordered;
            }

            var pool = new List<BossLocationSpawn>(candidates);

            foreach (var item in cfg.Order)
            {
                if (item == null) continue;

                if (string.IsNullOrEmpty(item.Boss))
                {
                    Plugin.Log.LogWarning("[Chain] 配置 order 里有一项没写 \"boss\" 名字，已忽略。");
                    continue;
                }

                var w = pool.FirstOrDefault(x =>
                    string.Equals(x.BossName, item.Boss, StringComparison.OrdinalIgnoreCase));

                if (w == null)
                {
                    Plugin.Log.LogWarning(string.Format(
                        "[Chain] 配置 order 里的 \"{0}\" 在本局刷怪区 [{1}] 里找不到对应的 boss，已忽略。",
                        item.Boss, string.Join(", ", cfg.ChainZones.ToArray())));
                    continue;
                }

                pool.Remove(w);

                if (item.Enabled.HasValue && !item.Enabled.Value)
                {
                    Plugin.Verbose("[Chain] 配置要求跳过（这一局不刷）：" + item.Boss);
                    continue;   // 既不进链，也不回原版调度
                }

                ordered.Add(w);
            }

            // 处理 order 里没提到的同区 boss
            foreach (var w in pool)
            {
                switch (cfg.UnlistedBoss)
                {
                    case "exclude":
                        Plugin.Verbose("[Chain] order 未提到，按配置排除：" + w.BossName);
                        break;

                    case "keep":
                        Plugin.Verbose("[Chain] order 未提到，交回原版调度：" + w.BossName);
                        keep.Add(w);
                        break;

                    default:
                        Plugin.Verbose("[Chain] order 未提到，追加到顺序末尾：" + w.BossName);
                        ordered.Add(w);
                        break;
                }
            }

            return ordered;
        }

        /// <summary>取某个波次配置的“清空后间隔”。</summary>
        private static float DelayOf(JsoncRoot cfg, BossLocationSpawn wave)
        {
            if (cfg.Order != null)
            {
                foreach (var item in cfg.Order)
                {
                    if (item == null || string.IsNullOrEmpty(item.Boss)) continue;
                    if (!string.Equals(item.Boss, wave.BossName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (item.Delay.HasValue) return Math.Max(0f, item.Delay.Value);
                    break;
                }
            }
            return cfg.DefaultDelay;
        }

        // ------------------------------------------------------------------
        // 内部实现
        // ------------------------------------------------------------------

        /// <summary>只重置“这一局”的运行状态，不动 _spawner / 订阅。</summary>
        private static void ResetChainState()
        {
            Chain.Clear();
            _index = -1;
            _state = ChainState.Idle;
            _stateSince = 0f;
            _nextSpawnAt = 0f;
            _fallbackUsed = false;
            _approvedWave = null;
            _chainZone = null;
            ActiveRoles.Clear();
            Tracked.Clear();
            NudgeTargets.Clear();
        }

        private static void Subscribe(BotSpawner spawner)
        {
            try
            {
                spawner.OnBotCreated += OnBotCreated;
                _subscribed = true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[Chain] 订阅 OnBotCreated 失败：" + e);
            }
        }

        private static void Unsubscribe(BotSpawner spawner)
        {
            if (!_subscribed) return;
            try { spawner.OnBotCreated -= OnBotCreated; } catch { }
            _subscribed = false;
        }

        private static void SpawnCurrent(string reason)
        {
            var entry = Chain[_index];
            Tracked.Clear();
            NudgeTargets.Clear();
            ActiveRoles.Clear();
            foreach (var r in entry.Roles) ActiveRoles.Add(r);
            _fallbackUsed = false;
            _state = ChainState.WaitingSpawn;
            _stateSince = Time.time;

            Plugin.Log.LogInfo(string.Format("[Chain] 刷第 {0}/{1} 组（{2}）：{3} @ {4}",
                _index + 1, Chain.Count, reason, entry.Name, entry.Wave.BossZone));
            Activate(entry.Wave);
        }

        private static void Activate(BossLocationSpawn wave)
        {
            if (wave == null || _spawner == null) return;
            _approvedWave = wave;
            try { wave.ShallSpawn = true; } catch { }
            try
            {
                _spawner.ActivateBotsByWave(wave);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[Chain] 调用 ActivateBotsByWave 失败：" + e);
            }
        }

        private static void TryFallbackSpawn()
        {
            _fallbackUsed = true;

            var entry = Chain[_index];
            ResolveChainZone(entry);

            BotZone best = null;
            float bestDistance = float.MaxValue;
            string bestName = null;

            foreach (var raw in Cfg.Fallback.Zones)
            {
                if (string.IsNullOrEmpty(raw)) continue;

                BotZone zone = null;
                try { zone = _spawner.GetZoneByName(raw.Trim()); } catch { }
                if (zone == null) continue;
                if (_chainZone != null && ReferenceEquals(zone, _chainZone)) continue;

                bool canBoss = false, hasSpace = false;
                try
                {
                    canBoss = zone.CanSpawnBoss;
                    hasSpace = zone.HaveFreeSpace(1);
                }
                catch { }
                if (!canBoss || !hasSpace) continue;

                float d;
                try { d = Vector3.Distance(zone.CenterOfSpawnPoints, _chainZoneCenter); }
                catch { d = float.MaxValue; }
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = zone;
                    bestName = raw.Trim();
                }
            }

            if (best == null)
            {
                Plugin.Log.LogWarning("[Chain] 主刷怪区迟迟刷不出来，但候选备用区都不可用，继续等待。");
                _stateSince = Time.time;
                return;
            }

            Plugin.Log.LogInfo(string.Format(
                "[Chain] 第 {0} 组在主刷怪区刷不出来，改用最近的备用区 {1}（约 {2:F0} 米）。",
                _index + 1, bestName, bestDistance));

            try
            {
                entry.Wave.BossZone = bestName;
                entry.Wave.BornZone = bestName;
                entry.Wave.ShallSpawn = true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[Chain] 改写备用刷怪区失败：" + e);
            }

            _state = ChainState.WaitingSpawn;
            _stateSince = Time.time;
            Activate(entry.Wave);
        }

        private static void ResolveChainZone(ChainEntry entry)
        {
            if (_chainZone != null) return;

            foreach (var name in Cfg.ChainZones)
            {
                BotZone z = null;
                try { z = _spawner.GetZoneByName(name); } catch { }
                if (z == null) continue;
                _chainZone = z;
                try { _chainZoneCenter = z.CenterOfSpawnPoints; } catch { }
                return;
            }

            // 退一步：用这一组原来的 BossZone 找
            try
            {
                var fallbackName = (entry.Wave.BossZone ?? "").Split(',').FirstOrDefault();
                if (!string.IsNullOrEmpty(fallbackName))
                {
                    var z = _spawner.GetZoneByName(fallbackName.Trim());
                    if (z != null)
                    {
                        _chainZone = z;
                        _chainZoneCenter = z.CenterOfSpawnPoints;
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// 这个 zone 名是否属于配置里的“链区”（chainZones）。
        ///
        /// 刷点锁补丁用它来划边界：只有链区才无视游戏那套 150 米玩家锁，
        /// 其它区保持原版行为，避免把整张图的刷怪节奏都改掉。
        /// </summary>
        internal static bool IsChainZoneName(string zoneName)
        {
            if (string.IsNullOrEmpty(zoneName)) return false;

            var zones = Cfg.ChainZones;
            if (zones == null || zones.Count == 0) return false;

            for (int i = 0; i < zones.Count; i++)
            {
                var z = zones[i];
                if (string.IsNullOrEmpty(z)) continue;
                if (string.Equals(z.Trim(), zoneName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 取本地玩家。单人战局就是 _allPlayers 里 IsYourPlayer 的那个。
        /// 取不到时退回列表第一个，再取不到返回 null。
        /// </summary>
        internal static Player GetLocalPlayer()
        {
            if (_spawner == null) return null;

            try
            {
                var list = _spawner._allPlayers;
                if (list == null) return null;

                for (int i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    if (p == null) continue;
                    try { if (p.IsYourPlayer) return p; } catch { }
                }

                return list.Count > 0 ? list[0] : null;
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------
        // 组内单位追踪
        // ------------------------------------------------------------------

        private static void OnBotCreated(BotOwner botOwner)
        {
            try
            {
                if (botOwner == null || ActiveRoles.Count == 0) return;

                Player player = null;
                try { player = botOwner.GetPlayer; } catch { }

                var role = GetRole(player, botOwner);
                if (role == null || !ActiveRoles.Contains(role.Value)) return;

                var unit = new TrackedUnit { Owner = botOwner, Player = player, Role = role.Value };
                Register(unit, SafeProfileId(player, botOwner));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[Chain] OnBotCreated 异常：" + e);
            }
        }

        /// <summary>兜底：万一 OnBotCreated 没覆盖到，主动扫一遍场上已知的 boss 玩家。</summary>
        private static void PollExistingBots()
        {
            if (_spawner == null || ActiveRoles.Count == 0) return;

            List<Player> bosses;
            try { bosses = _spawner.GetAllBossPLayers(); }
            catch { return; }
            if (bosses == null) return;

            foreach (var p in bosses)
            {
                if (p == null) continue;
                var role = GetRole(p, null);
                if (role == null || !ActiveRoles.Contains(role.Value)) continue;
                Register(new TrackedUnit { Owner = null, Player = p, Role = role.Value }, SafeProfileId(p, null));
            }
        }

        private static void Register(TrackedUnit unit, string id)
        {
            if (unit == null) return;
            if (string.IsNullOrEmpty(id))
            {
                try { id = "inst_" + unit.Owner.GetInstanceID(); } catch { }
            }
            if (string.IsNullOrEmpty(id))
            {
                try { id = "inst_" + unit.Player.GetInstanceID(); } catch { }
            }
            if (string.IsNullOrEmpty(id)) id = Guid.NewGuid().ToString();

            if (Tracked.ContainsKey(id)) return;
            Tracked[id] = unit;

            if (_fallbackUsed && unit.Owner != null && Cfg.Fallback.NudgeBackToChainZone)
                NudgeTargets.Add(unit);

            Plugin.Verbose(string.Format("[Chain]   组内单位已记录：{0}", unit.Role));
        }

        private static int AliveCount()
        {
            int alive = 0;
            List<string> gone = null;

            foreach (var kv in Tracked)
            {
                if (kv.Value == null || !kv.Value.IsAlive())
                {
                    if (gone == null) gone = new List<string>();
                    gone.Add(kv.Key);
                    continue;
                }
                alive++;
            }

            if (gone != null)
                foreach (var k in gone) Tracked.Remove(k);

            return alive;
        }

        private static void UpdateNudges(float now)
        {
            if (NudgeTargets.Count == 0) return;
            if (_chainZone == null) return;
            if (now - _lastNudgeAt < 3f) return;
            _lastNudgeAt = now;

            for (int i = NudgeTargets.Count - 1; i >= 0; i--)
            {
                var unit = NudgeTargets[i];
                if (unit == null || unit.Owner == null || !unit.IsAlive())
                {
                    NudgeTargets.RemoveAt(i);
                    continue;
                }

                try
                {
                    unit.Owner.SpawnBotZone = _chainZone;
                    unit.Owner.GoToPoint(_chainZoneCenter, false, 2f, false, false, false, false, true);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError("[Chain] 引导备用点 boss 回主区失败：" + e);
                    NudgeTargets.RemoveAt(i);
                }
            }
        }

        private static WildSpawnType? GetRole(Player player, BotOwner owner)
        {
            try
            {
                if (player != null)
                {
                    var profile = player.Profile;
                    if (profile != null && profile.Info != null && profile.Info.Settings != null)
                        return profile.Info.Settings.Role;
                }
            }
            catch { }

            try
            {
                if (owner != null)
                {
                    var profile = owner.Profile;
                    if (profile != null && profile.Info != null && profile.Info.Settings != null)
                        return profile.Info.Settings.Role;
                }
            }
            catch { }

            return null;
        }

        private static string SafeProfileId(Player player, BotOwner owner)
        {
            try { if (player != null) return player.ProfileId; } catch { }
            try { if (owner != null) return owner.ProfileId; } catch { }
            return null;
        }

        // ------------------------------------------------------------------
        // 波次解析
        // ------------------------------------------------------------------

        /// <summary>收集这一组会实际刷出来的所有角色类型。</summary>
        private static void CollectRoles(BossLocationSpawn wave, List<WildSpawnType> into)
        {
            // boss 本体
            AddBossRole(into, wave.BossName, wave.BossType);

            // 主小弟（数量为 0 的不算，例如 Killa 的 pmcBot:0）
            if (ParseAmount(wave.BossEscortAmount) > 0)
                AddBossRole(into, wave.BossEscortType, wave.EscortType);

            // Supports 里的额外小弟
            if (wave.Supports != null)
            {
                foreach (var support in wave.Supports)
                {
                    if (support == null) continue;
                    if (support.BossEscortAmount > 0)
                        AddBossRole(into, support.BossEscortType.ToString(), support.BossEscortType);
                }
            }
        }

        /// <summary>
        /// 角色名（base.json 里的字符串）优先，它和 WildSpawnType 的枚举名是一致的。
        /// 万一 wave 还没被 Init() 解析过，枚举属性会是默认值，这时靠字符串解析兜底。
        /// </summary>
        private static void AddBossRole(List<WildSpawnType> into, string name, WildSpawnType parsed)
        {
            WildSpawnType value;
            if (!string.IsNullOrEmpty(name) && Enum.TryParse(name, out value))
            {
                AddRole(into, value);
                return;
            }

            // parsed 是默认值 0（marksman）时不可信，直接丢弃，避免把普通狙击 scav 算进组里
            if (parsed != WildSpawnType.marksman)
                AddRole(into, parsed);
        }

        private static void AddRole(List<WildSpawnType> into, WildSpawnType role)
        {
            if (!into.Contains(role)) into.Add(role);
        }

        private static int ParseAmount(string s)
        {
            int v;
            if (!string.IsNullOrEmpty(s) && int.TryParse(s.Trim(), out v)) return v;
            return 0;
        }

        private static bool IsInChainZone(BossLocationSpawn wave, List<string> chainZones)
        {
            if (chainZones == null || chainZones.Count == 0) return false;
            var zone = wave.BossZone;
            if (string.IsNullOrEmpty(zone)) return false;

            foreach (var part in zone.Split(','))
            {
                var p = part.Trim();
                if (p.Length == 0) continue;
                foreach (var target in chainZones)
                {
                    if (string.Equals(p, target, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }
    }
}
