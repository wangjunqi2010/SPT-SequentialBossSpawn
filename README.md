# SequentialBossSpawn

[中文](README.md) | [English](README_EN.md)

一个适用于《逃离塔科夫》单机版 **SPT 4.1.6**（客户端 `40743` / BepInEx 5 + HarmonyX）的客户端 BepInEx 插件（v1.2.0）。将地图 `base.json` 中配置在**同一个刷怪区**的多个 Boss，从“开局一股脑全刷”改为 **“打死一组，等 N 秒再刷下一组”**，还原 SPT 3.7.1 时代的顺序刷新体验。

## 功能特性

- **按序分批刷新**：接管 `chainZones` 中配置的同区 Boss 波次，按自定义 `order` 依次刷新；只有当前一组（Boss + 数量 > 0 的随从）全部阵亡后，等待设定延迟再刷下一组。
- **不干扰其他区域**：`BossZone` 不在 `chainZones` 里的 Boss（如海关烂尾楼 `ZoneScavBase` 的三狗）保持原版开局刷新，完全不受影响。
- **绕过原版 150 米刷点锁（v1.2.0）**：针对 `chainZones` 改用可配置的最小刷新距离 `minSpawnDistance`（默认 8 米），玩家无需杀完一波跑出宿舍楼才能触发下一波。
- **备用区兜底与引导**：若主刷怪区在 `timeoutSeconds` 内未能刷出单位，自动选择最近且支持 Boss 的备用区改刷，并可持续将 Boss 引导回主区（`nudgeBackToChainZone`）。
- **JSONC 热重载配置**：配置文件支持中文注释与尾随逗号，修改保存后**下一局自动生效，无需重启游戏**；同时保留 BepInEx F12 应急总开关。

---

## 使用前提与兼容性

- **使用前提**：本插件**不会凭空新增 Boss**，需要配合已将多个 Boss 配置在同一 `BossZone`（例如把多个 Boss 放在海关宿舍楼 `ZoneDormitory`）的地图 `base.json` 或相关刷怪 Mod 使用；不强绑定特定服务端 Mod。
- **已验证版本**：SPT `4.1.6`（客户端 `40743`，BepInEx 5）。其他 SPT 4.x 版本请自行测试。

---

## 玩家安装指南

本 Mod 为纯客户端插件（BepInEx Plugin）。

1. 从 **Releases** 页面下载 `SequentialBossSpawn.dll` 和 `SequentialBossSpawn.jsonc`（或按下方说明从源码构建）。
2. 将这两个文件放入 SPT 目录下的独立插件文件夹：
   ```text
   <SPT安装目录>\BepInEx\plugins\SequentialBossSpawn\SequentialBossSpawn.dll
   <SPT安装目录>\BepInEx\plugins\SequentialBossSpawn\SequentialBossSpawn.jsonc
   ```
   > **注意**：只需复制上述两个文件，切勿把任何 `System.*.dll` 放进插件目录。若未放置 `SequentialBossSpawn.jsonc`，首次运行会自动生成带中文注释的默认配置。
3. 启动游戏，进图后可在 `<SPT安装目录>\BepInEx\LogOutput.log` 中搜索 `[Chain]` 确认已接管刷怪链。

---

## 配置说明

配置文件位于 `<SPT安装目录>\BepInEx\plugins\SequentialBossSpawn\SequentialBossSpawn.jsonc`（修改后下一局直接生效）。另外可在游戏内按 **`F12`**（或编辑 `BepInEx\config\com.local.spt.sequentialbossspawn.cfg`）使用 `[1-总开关] Enable` 一键开关整个插件。

| 配置项 | 默认值 | 说明 |
| :--- | :--- | :--- |
| `enabled` | `true` | 是否启用本配置文件（需与 BepInEx 应急总开关同时为 `true`） |
| `chainZones` | `["ZoneDormitory"]` | 参与顺序刷新的刷怪区列表，其他区 Boss 保持原版行为 |
| `firstGroupDelay` | `5` | 开局后隔多少秒刷第一组 |
| `defaultDelay` | `10` | 某组全清后，默认等待多少秒刷下一组 |
| `order` | 海关 7 组 Boss | Boss 刷新顺序数组（支持每项单独设 `"delay"` 或 `"enabled": false`）；填 `[]` 则按 `base.json` 原始顺序 |
| `unlistedBoss` | `"append"` | `order` 未列出的同区 Boss 处理方式：`"append"` 追加末尾 / `"exclude"` 本局不刷 / `"keep"` 交回原版开局刷 |
| `minSpawnDistance` | `8` | 链区内允许刷新的最小玩家距离（米），既避免贴脸又绕过 150 米刷点锁 |
| `fallback.enabled` | `true` | 是否启用主区刷新超时后的备用区兜底 |
| `fallback.timeoutSeconds` | `60` | 主区等待多少秒仍未出现单位时切换备用区 |
| `fallback.zones` | 海关备用区列表 | 候选备用区（按到主区的距离自动挑最近的可用 Boss 区） |
| `fallback.nudgeBackToChainZone` | `true` | 备用区刷出的 Boss 是否持续向主区引导 |
| `verboseLog` | `true` | 是否在 `LogOutput.log` 输出详细 `[Chain]` 日志 |

---

## 从源码构建

### 前置要求
- [.NET SDK](https://dotnet.microsoft.com/download)（支持构建 `net471`，项目已引用 `Microsoft.NETFramework.ReferenceAssemblies`）。
- 本地已安装 SPT 4.1.6（编译时引用游戏 `Managed/` 与 `BepInEx/core/` 程序集）。

### 构建命令

**Windows (PowerShell / CMD):**
```powershell
dotnet build -c Release -p:GamePath="C:\Games\SPT"
```

**Linux / WSL（或使用内置脚本 `build.sh`）:**
```bash
dotnet build -c Release -p:GamePath="/mnt/e/GAME/EFT"
# 或：
GAME_PATH=/mnt/e/GAME/EFT bash build.sh
```

> 若在无法访问 NuGet 的离线环境编译，可附加 `-p:FrameworkPathOverride="<SPT目录>/EscapeFromTarkov_Data/Managed"`。

### 构建产物位置
编译完成后，产物位于 `bin/` 目录（项目已内置 `StripNetStandardFacadesFromOutput` 自动剔除多余的 `System.*.dll`）：
```text
bin/SequentialBossSpawn.dll
bin/SequentialBossSpawn.jsonc
```
将这两个文件复制到 `<SPT安装目录>\BepInEx\plugins\SequentialBossSpawn\` 即可。

---

## 常见问题排查

- **下一波仍刷去备用区**：检查 `minSpawnDistance` 是否设得过大（宿舍楼建议 `8`~`12`）；如需彻底关闭原版锁，也可将地图 `base.json` 的 `LockSpawnCheckRadius` / `LockSpawnCheckRadiusPvE` 改为 `0` 并重启服务端。
- **某组一直等不到单位出现**：通常是地图 Bot 上限（`maxBotCap`）被杂兵占满，可给对应 Boss 配置 `"IgnoreMaxBots": true` 或调大地图 `maxBotCap`。
- **配置写错 JSON 语法**：插件不会崩溃，会自动沿用上一份有效配置并在日志中提示具体错误位置。

---

## 项目结构

```text
SequentialBossSpawn/
├── SequentialBossSpawn.csproj   # .NET Framework 4.7.1 插件项目文件
├── build.sh                     # WSL/Linux 编译辅助脚本
├── res/
│   └── default.jsonc            # 默认配置模板（嵌入 DLL 并复制到 bin/）
├── src/
│   ├── Plugin.cs                # BepInEx 插件入口与应急总开关
│   ├── Patches.cs               # Harmony 补丁（场景捕获、刷怪拦截、刷点锁）
│   ├── BossChainController.cs   # 顺序刷新状态机与备用区兜底逻辑
│   └── JsoncConfig.cs           # JSONC 配置解析与热重载
├── tools/
│   └── mdparse.py               # 只读 .NET 元数据解析脚本（开发排查用，不参与编译）
├── .gitignore
├── LICENSE                      # MIT 开源协议
├── README.md                    # 中文说明文档
└── README_EN.md                 # English README
```

---

## 开源协议

本项目基于 [MIT License](LICENSE) 开源。
