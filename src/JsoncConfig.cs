using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;

namespace SequentialBossSpawn
{
    /// <summary>order 数组里的一项。</summary>
    internal sealed class JsoncOrderEntry
    {
        [JsonProperty("boss")] public string Boss;
        [JsonProperty("delay")] public float? Delay;
        [JsonProperty("enabled")] public bool? Enabled;
    }

    /// <summary>备用刷新点设置。</summary>
    internal sealed class JsoncFallback
    {
        [JsonProperty("enabled")] public bool Enabled = true;
        [JsonProperty("timeoutSeconds")] public float TimeoutSeconds = 60f;
        [JsonProperty("zones")] public List<string> Zones = new List<string>();
        [JsonProperty("nudgeBackToChainZone")] public bool NudgeBackToChainZone = true;
    }

    /// <summary>配置文件根对象。字段名 = JSON 里的 key。</summary>
    internal sealed class JsoncRoot
    {
        [JsonProperty("enabled")] public bool Enabled = true;
        [JsonProperty("chainZones")] public List<string> ChainZones = new List<string>();
        [JsonProperty("firstGroupDelay")] public float FirstGroupDelay = 5f;
        [JsonProperty("defaultDelay")] public float DefaultDelay = 10f;
        [JsonProperty("order")] public List<JsoncOrderEntry> Order = new List<JsoncOrderEntry>();
        [JsonProperty("unlistedBoss")] public string UnlistedBoss = "append";
        [JsonProperty("minSpawnDistance")] public float MinSpawnDistance = 8f;
        [JsonProperty("fallback")] public JsoncFallback Fallback = new JsoncFallback();
        [JsonProperty("verboseLog")] public bool VerboseLog = true;
    }

    /// <summary>
    /// JSONC 配置文件的读写。
    ///
    /// 配置文件就放在插件 dll 旁边：
    ///     BepInEx/plugins/SequentialBossSpawn/SequentialBossSpawn.dll
    ///     BepInEx/plugins/SequentialBossSpawn/SequentialBossSpawn.jsonc
    ///
    /// 用游戏自带的 Newtonsoft.Json 解析——Json.NET 的 JsonTextReader 原生会跳过
    /// // 和 /* */ 注释，所以 .jsonc 直接丢给 JsonConvert 就行，不需要额外处理。
    ///
    /// 加载时机：插件启动时一次；之后每局开始（CaptureScenario）再检查一次文件的
    /// 最后修改时间，变了才重读，所以在菜单里改完配置进下一局就生效。
    /// </summary>
    internal static class JsoncConfig
    {
        private const string DefaultTemplateResource = "SequentialBossSpawn.default.jsonc";
        private const string FileName = "SequentialBossSpawn.jsonc";

        private static JsoncRoot _current = new JsoncRoot();
        private static DateTime _lastWriteUtc = DateTime.MinValue;
        private static bool _loadedOnce;
        private static string _resolvedDirectory;

        /// <summary>当前生效的配置。永远不为 null。</summary>
        internal static JsoncRoot Current { get { return _current; } }

        internal static string FilePath
        {
            get { return Path.Combine(ResolveDirectory(), FileName); }
        }

        /// <summary>
        /// 找配置文件所在目录 = 插件 dll 所在目录。
        ///
        /// 注意：不要用 BepInEx.Paths.ConfigPath —— 这个版本的 BepInEx 里
        /// BepInEx.Paths 是 internal 的，外部程序集编译期根本访问不到。
        /// </summary>
        private static string ResolveDirectory()
        {
            if (!string.IsNullOrEmpty(_resolvedDirectory)) return _resolvedDirectory;

            string dir = null;

            // 1) 插件 dll 自己的位置（正常情况下就是 BepInEx/plugins/SequentialBossSpawn/）
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                if (asm != null && !string.IsNullOrEmpty(asm.Location))
                    dir = Path.GetDirectoryName(asm.Location);
            }
            catch { }

            // 2) 退路：BepInEx 记录的插件加载位置
            if (string.IsNullOrEmpty(dir))
            {
                try
                {
                    var inst = Plugin.Instance;
                    if (inst != null && inst.Info != null && !string.IsNullOrEmpty(inst.Info.Location))
                        dir = Path.GetDirectoryName(inst.Info.Location);
                }
                catch { }
            }

            // 3) 再退：进程工作目录
            if (string.IsNullOrEmpty(dir))
                dir = AppDomain.CurrentDomain.BaseDirectory;

            _resolvedDirectory = dir;
            return dir;
        }

        internal static void Load(bool force)
        {
            try
            {
                string path = FilePath;

                if (!File.Exists(path))
                {
                    WriteDefault(path);
                    if (!File.Exists(path)) return;   // 写失败就继续用现有配置
                }

                DateTime write = File.GetLastWriteTimeUtc(path);
                if (!force && _loadedOnce && write == _lastWriteUtc) return;

                string text = File.ReadAllText(path, Encoding.UTF8);
                var parsed = JsonConvert.DeserializeObject<JsoncRoot>(text);
                if (parsed == null) throw new Exception("解析结果为空");

                Normalize(parsed);

                _current = parsed;
                _lastWriteUtc = write;
                _loadedOnce = true;

                if (Plugin.Log != null)
                    Plugin.Log.LogInfo(string.Format("[Config] 已加载配置：{0}（顺序条目 {1} 个，默认间隔 {2} 秒）",
                        path, parsed.Order.Count, parsed.DefaultDelay));
            }
            catch (Exception e)
            {
                _loadedOnce = true;
                if (Plugin.Log != null)
                    Plugin.Log.LogError("[Config] 读取配置失败，本次沿用上一次的配置：" + e.Message);
            }
        }

        private static void Normalize(JsoncRoot c)
        {
            if (c.ChainZones == null) c.ChainZones = new List<string>();
            if (c.Order == null) c.Order = new List<JsoncOrderEntry>();
            if (c.Fallback == null) c.Fallback = new JsoncFallback();
            if (c.Fallback.Zones == null) c.Fallback.Zones = new List<string>();

            if (string.IsNullOrEmpty(c.UnlistedBoss)) c.UnlistedBoss = "append";
            c.UnlistedBoss = c.UnlistedBoss.Trim().ToLowerInvariant();

            if (c.ChainZones.Count == 0) c.ChainZones.Add("ZoneDormitory");
            if (c.FirstGroupDelay < 0f) c.FirstGroupDelay = 0f;
            if (c.DefaultDelay < 0f) c.DefaultDelay = 0f;
            if (c.MinSpawnDistance < 0f) c.MinSpawnDistance = 0f;
            if (c.Fallback.TimeoutSeconds < 5f) c.Fallback.TimeoutSeconds = 5f;
        }

        private static void WriteDefault(string path)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                File.WriteAllText(path, ReadDefaultTemplate(), new UTF8Encoding(false));

                if (Plugin.Log != null)
                    Plugin.Log.LogInfo("[Config] 首次运行，已生成默认配置文件：" + path);
            }
            catch (Exception e)
            {
                if (Plugin.Log != null)
                    Plugin.Log.LogError("[Config] 生成默认配置失败：" + e);
            }
        }

        /// <summary>从嵌入资源读默认模板；失败则退回一份压缩版 JSON。</summary>
        private static string ReadDefaultTemplate()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using (var stream = asm.GetManifestResourceStream(DefaultTemplateResource))
                {
                    if (stream == null) return FallbackTemplate;
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                        return reader.ReadToEnd();
                }
            }
            catch
            {
                return FallbackTemplate;
            }
        }

        private const string FallbackTemplate =
            "{\n" +
            "  \"enabled\": true,\n" +
            "  \"chainZones\": [\"ZoneDormitory\"],\n" +
            "  \"firstGroupDelay\": 5,\n" +
            "  \"defaultDelay\": 10,\n" +
            "  \"order\": [],\n" +
            "  \"unlistedBoss\": \"append\",\n" +
            "  \"minSpawnDistance\": 8,\n" +
            "  \"fallback\": { \"enabled\": true, \"timeoutSeconds\": 60, \"zones\": [], \"nudgeBackToChainZone\": true },\n" +
            "  \"verboseLog\": true\n" +
            "}\n";
    }
}
