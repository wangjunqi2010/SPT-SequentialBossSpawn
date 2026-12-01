#!/usr/bin/env bash
# SequentialBossSpawn 编译脚本（在 WSL 里跑）
#
#   cd /mnt/e/CODE/MOD/SequentialBossSpawn
#   ./build.sh
#
# 产物目录 bin/ 里应该只有两个文件：
#   bin/SequentialBossSpawn.dll
#   bin/SequentialBossSpawn.jsonc
#
# 如果还看到 System.*.dll，说明 csproj 里的 StripNetStandardFacadesFromOutput
# 目标没生效——那些是 .NET SDK 给 net471 注入的 .NET Standard 2.0 shim，
# 不需要（也不能）放进插件目录。

set -euo pipefail

DOTNET="${DOTNET:-$HOME/.dotnet/dotnet}"
if [ ! -x "$DOTNET" ]; then
    DOTNET="$(command -v dotnet || true)"
fi
if [ -z "${DOTNET:-}" ]; then
    echo "找不到 dotnet，请设置 DOTNET=/path/to/dotnet" >&2
    exit 1
fi

GAME_PATH="${GAME_PATH:-/mnt/e/GAME/EFT}"
PROJECT_DIR="$(cd "$(dirname "$0")" && pwd)"
DEST="$GAME_PATH/BepInEx/plugins/SequentialBossSpawn"

echo "==> dotnet : $DOTNET"
"$DOTNET" --version
echo "==> game   : $GAME_PATH"
echo

"$DOTNET" build -c Release -p:GamePath="$GAME_PATH" "$@"

echo
echo "==> bin/ 内容："
ls -l "$PROJECT_DIR/bin/"

EXTRA="$(find "$PROJECT_DIR/bin" -maxdepth 1 -name 'System.*.dll' | wc -l)"
if [ "$EXTRA" -gt 0 ]; then
    echo
    echo "!! 警告：bin/ 里还有 $EXTRA 个 System.*.dll（.NET Standard shim）。"
    echo "   这些不要拷进插件目录。请确认 csproj 末尾的 StripNetStandardFacadesFromOutput 目标还在，"
    echo "   然后 rm -rf bin obj 重新编译。"
fi

echo
echo "安装（只拷插件本体 + 配置文件，其它一律不要）："
echo "  rm -rf  '$DEST'"
echo "  mkdir -p '$DEST'"
echo "  cp '$PROJECT_DIR/bin/SequentialBossSpawn.dll'   '$DEST/'"
echo "  cp '$PROJECT_DIR/bin/SequentialBossSpawn.jsonc' '$DEST/'"
echo
echo "最终目录结构："
echo "  BepInEx/plugins/SequentialBossSpawn/SequentialBossSpawn.dll"
echo "  BepInEx/plugins/SequentialBossSpawn/SequentialBossSpawn.jsonc"
