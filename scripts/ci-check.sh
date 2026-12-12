#!/usr/bin/env bash
# ci-check.sh — 本地一次跑齐 GitHub CI 的四个作业面（发版 / push 前预检）
#
# 用法:
#   bash scripts/ci-check.sh                 # 全量（rust + cs + next + mcp）
#   bash scripts/ci-check.sh rust mcp        # 只跑指定面（可多个，空格分隔）
#   bash scripts/ci-check.sh --fail-fast     # 任一面失败即停（默认跑完全部再汇总）
#   bash scripts/ci-check.sh mcp --fresh     # mcp 面强制 npm ci（默认缺 node_modules 才装）
#
# 与 CI（.github/workflows/ci.yml）的对应关系:
#   rust : cargo build + cargo test --workspace -- --test-threads=1（串行，2 条 #[ignore] 不跑，同 CI）
#   cs   : dotnet build/test tests/logcat.Tests（Release + en-US，LOGCAT_FORCE_UI_CULTURE 钉语言）
#   next : dotnet build/test logcat-next/Next.Tests（Release）
#   mcp  : npm run build + node --test（LOGCAT_LOGCORE_DLL 指 debug dll，引擎 e2e 启用）
#          + 发现链回退验证（清空环境变量走 devtree，CI 同款步骤）
# 与 CI 的唯一差异：CI 的 mcp 用 Node 26/22 双版本矩阵，本地只跑当前 Node 版本。
#
# 环境处理（对本机终端无害，对沙箱是必要的绕过配方）:
#   - LOGCAT_FORCE_UI_CULTURE=en-US：测试进程内钉 en-US，抓「本地绿、CI 红」的语言类问题；
#   - TMP/TEMP 指向仓库内 .tmp-test-temp：规避安全软件盯防 AppData\Temp 与
#     沙箱拦子进程写真实 temp 的两类伪失败（普通终端下重定向同样无害）；
#   - 引擎 dll 用 logcore/target/debug/logcore.dll（cargo build 产物），C# IT、
#     Next 互操作与 MCP e2e 共用同一份，与 CI 相同。

set -u

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_DIR="$(dirname "$SCRIPT_DIR")"
cd "$REPO_DIR"

# ── 参数解析 ──
ALL_SUITES=(rust cs next mcp)
SUITES=()
FAIL_FAST=0
FRESH=0
for arg in "$@"; do
  case "$arg" in
    --fail-fast) FAIL_FAST=1 ;;
    --fresh)     FRESH=1 ;;
    --help|-h)
      sed -n '2,25p' "${BASH_SOURCE[0]}"; exit 0 ;;
    rust|cs|next|mcp) SUITES+=("$arg") ;;
    *) echo "未知参数: $arg（可用面: rust cs next mcp）"; exit 2 ;;
  esac
done
if [ ${#SUITES[@]} -eq 0 ]; then SUITES=("${ALL_SUITES[@]}"); fi

# ── 环境 ──
export LOGCAT_FORCE_UI_CULTURE=en-US
export LANG=en_US.UTF-8 LC_ALL=en_US.UTF-8 DOTNET_CLI_UI_LANGUAGE=en-US
TMP_LOCAL="$REPO_DIR/.tmp-test-temp"
mkdir -p "$TMP_LOCAL"
export TMP="$TMP_LOCAL" TEMP="$TMP_LOCAL"

LOG_DIR="$REPO_DIR/.tmp-test/ci-check"
mkdir -p "$LOG_DIR"
LOG_FILE="$LOG_DIR/ci-check-$(date +%Y%m%d-%H%M%S).log"
exec > >(tee "$LOG_FILE") 2>&1

for tool in cargo dotnet node; do
  if ! command -v "$tool" >/dev/null 2>&1; then
    echo "缺少命令: $tool — 无法预检"; exit 2
  fi
done

echo "=== CI 本地预检 ==="
echo "面: ${SUITES[*]}"
echo "区域: en-US（进程内钉住）  TMP/TEMP: $TMP_LOCAL"
echo "日志: $LOG_FILE"
echo ""

# ── 步骤 0：引擎构建（debug，C# IT / Next / MCP e2e 共用）──
# rust 面的 cargo test 会自行构建；其余面也需要这份 debug dll。
echo "=== [build] cargo build（debug dll，供 IT / e2e）==="
if ! cargo build; then
  echo "cargo build 失败，后续所有依赖引擎 dll 的面都无法有效验证"
  echo "提示：报「failed to remove ... logcore-test-proxy.exe / 拒绝访问」时，"
  echo "通常是残留的 logcore-test-proxy.exe 进程锁住了 exe（上一轮测试未收尾），"
  echo "先 taskkill 掉这些进程再重跑：tasklist | findstr logcore-test-proxy"
  exit 1
fi

declare -A RESULT DURATION

run_suite() {
  local name="$1"
  echo ""
  echo "===== [$name] 开始（$(date '+%H:%M:%S')）====="
  local t0=$SECONDS
  if "suite_$name"; then
    RESULT[$name]=PASS
  else
    RESULT[$name]=FAIL
  fi
  DURATION[$name]=$((SECONDS - t0))
  echo "===== [$name] ${RESULT[$name]}（${DURATION[$name]}s）====="
}

suite_rust() {
  # 串行：代理实例注册表与 shutdown 是进程全局状态，并行互踩（同 CI rust 作业）
  cargo test --workspace -- --test-threads=1
}

suite_cs() {
  dotnet build tests/logcat.Tests/logcat.Tests.csproj -c Release -v minimal &&
    dotnet test tests/logcat.Tests/logcat.Tests.csproj -c Release --no-build -v normal
}

suite_next() {
  dotnet build logcat-next/Next.Tests/Next.Tests.csproj -c Release -v minimal &&
    dotnet test logcat-next/Next.Tests/Next.Tests.csproj -c Release --no-build -v normal
}

suite_mcp() {
  cd "$REPO_DIR/mcp" || return 1
  if [ "$FRESH" -eq 1 ] || [ ! -d node_modules ]; then
    npm ci || return 1
  fi
  # 构建与测试分开：编译失败与用例失败在日志里要能区分开（同 CI）
  npm run build || return 1
  # 引擎 e2e 启用：显式指 debug dll（CI 同款环境变量）
  export LOGCAT_LOGCORE_DLL="$REPO_DIR/logcore/target/debug/logcore.dll"
  node --test "dist/test/*.test.js" || return 1
  # 发现链回退验证（CI 同款步骤）：清空环境变量走 devtree，做一次真实数据访问
  LOGCAT_LOGCORE_DLL='' node dev/probe-dll-path.mjs devtree || return 1
  LOGCAT_LOGCORE_DLL='' node --test dist/test/log-access.test.js || return 1
}

for s in "${SUITES[@]}"; do
  run_suite "$s"
  if [ "${RESULT[$s]}" = "FAIL" ] && [ "$FAIL_FAST" -eq 1 ]; then
    echo "（--fail-fast）$s 失败，停止后续面"; break
  fi
done

# ── 汇总 ──
echo ""
echo "================ 汇总 ================"
FAILED=0
for s in "${SUITES[@]}"; do
  status="${RESULT[$s]:-SKIP}"
  printf '%-6s %s（%ss）\n' "$s" "$status" "${DURATION[$s]:--}"
  [ "$status" = "FAIL" ] && FAILED=1
done
echo "====================================="
echo "完整日志: $LOG_FILE"
if [ "$FAILED" -eq 1 ]; then
  echo "存在失败面 — 与 CI 同口径验证未全绿，不得 push / 发版（AGENTS.md §一.7）"
  exit 1
fi
echo "全绿 ✔ 本地已按 CI 口径验证通过（push 前置条件满足；发版仍需用户当轮指令）"
