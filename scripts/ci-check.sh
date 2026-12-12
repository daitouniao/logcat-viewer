#!/usr/bin/env bash
# ci-check.sh — 本地一次跑齐 GitHub CI 的四个作业面（发版 / push 前预检）
#
# 用法:
#   bash scripts/ci-check.sh                 # 全量（rust 先独占跑，cs + next + mcp 并发；默认）
#   bash scripts/ci-check.sh --serial        # 面间串行（rust→cs→next→mcp），用于逐面看日志
#   bash scripts/ci-check.sh rust mcp        # 只跑指定面（可多个，空格分隔）
#   bash scripts/ci-check.sh --fail-fast     # 任一面失败即停（仅串行模式生效；默认跑完全部再汇总）
#   bash scripts/ci-check.sh mcp --fresh     # mcp 面强制 npm ci（默认缺 node_modules 才装）
#   bash scripts/ci-check.sh --parallel      # 兼容写法：显式声明并行（默认即并行）
#   CI_CHECK_TEMP_ROOT=<目录> bash scripts/ci-check.sh   # C# 面临时根切到该目录（区外自建
#                                            # 子目录，AI 沙箱降噪用；rust/next 受链接器与
#                                            # TMP 根直写约束维持区内，普通终端无需设置）
#
# 与 CI（.github/workflows/ci.yml）的对应关系:
#   rust : cargo build + cargo test --workspace -- --test-threads=1（串行，2 条 #[ignore] 不跑，同 CI）
#   cs   : dotnet build/test tests/logcat.Tests（Release + en-US，LOGCAT_FORCE_UI_CULTURE 钉语言）
#   next : dotnet build/test logcat-next/Next.Tests（Release）
#   mcp  : npm run build + node --test（LOGCAT_LOGCORE_DLL 指 debug dll，引擎 e2e 启用）
#          与发现链回退验证（清空环境变量走 devtree：探针 + 定点一条真实读取，CI 同款步骤）；
#          两者互不依赖，面内并发执行、各落一份子日志
# 与 CI 的唯一差异：CI 的 mcp 用 Node 26/22 双版本矩阵，本地只跑当前 Node 版本。
#
# 环境处理（对本机终端无害，对沙箱是必要的绕过配方）:
#   - LOGCAT_FORCE_UI_CULTURE=en-US：测试进程内钉 en-US，抓「本地绿、CI 红」的语言类问题；
#   - TMP/TEMP 指向仓库内 .tmp-test-temp：规避安全软件盯防 AppData\Temp 与
#     沙箱拦子进程写真实 temp 的两类伪失败（普通终端下重定向同样无害）；
#     CI_CHECK_TEMP_ROOT 置位时改指该目录并透传 LOGCAT_TEST_TEMP_ROOT（C# TempRoot
#     跟随），用于绕开沙箱对「删除工作区内目录/文件」的拦截（见 docs/TESTING.md §3.5）；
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
SERIAL=0
for arg in "$@"; do
  case "$arg" in
    --fail-fast) FAIL_FAST=1 ;;
    --fresh)     FRESH=1 ;;
    --serial)    SERIAL=1 ;;
    --parallel)  SERIAL=0 ;;
    --help|-h)
      awk 'NR > 1 && /^#/ { sub(/^# ?/, ""); print; next } NR > 1 { exit }' "${BASH_SOURCE[0]}"; exit 0 ;;
    rust|cs|next|mcp) SUITES+=("$arg") ;;
    *) echo "未知参数: $arg（可用面: rust cs next mcp）"; exit 2 ;;
  esac
done
if [ ${#SUITES[@]} -eq 0 ]; then SUITES=("${ALL_SUITES[@]}"); fi

# ── 环境 ──
STAMP="$(date +%Y%m%d-%H%M%S)"
export LOGCAT_FORCE_UI_CULTURE=en-US
export LANG=en_US.UTF-8 LC_ALL=en_US.UTF-8 DOTNET_CLI_UI_LANGUAGE=en-US
# 临时根开关：CI_CHECK_TEMP_ROOT 置位时为 C# 面透传 LOGCAT_TEST_TEMP_ROOT（指向该目录下
# 的「本次运行级」子目录，路径故意不存在——C# TempRoot 会自行创建；沙箱对区外「预存目录」
# 拦建文件、对「测试进程自建目录」放行，故必须由测试进程自建）。TMP/TEMP 维持工作区内不动
# （rust 的 MSVC 链接器要在 TMP 根下直接写临时文件，区外会被拦；Next 有直接写 TMP 根的用例，
# 换区是负收益），未置位时行为与历史口径完全一致。详见 docs/TESTING.md。
if [ -n "$CI_CHECK_TEMP_ROOT" ]; then
  export LOGCAT_TEST_TEMP_ROOT="$CI_CHECK_TEMP_ROOT/cs-$STAMP"
else
  unset LOGCAT_TEST_TEMP_ROOT
fi
TMP_LOCAL="$REPO_DIR/.tmp-test-temp"
mkdir -p "$TMP_LOCAL"
export TMP="$TMP_LOCAL" TEMP="$TMP_LOCAL"

LOG_DIR="$REPO_DIR/.tmp-test/ci-check"
mkdir -p "$LOG_DIR"
LOG_FILE="$LOG_DIR/ci-check-$STAMP.log"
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

  # 主 run 与发现链回退 run 互不依赖：前者用环境变量指 dll，后者置空走 devtree；
  # 夹具目录各自 mkdtemp、缓存目录默认隔离。串行排队只是纯等待，故面内并发、
  # 各落一份子日志，失败时分别打印尾部，便于区分是哪一路挂的。
  local main_log="$LOG_DIR/ci-check-$STAMP.mcp-main.log"
  local fallback_log="$LOG_DIR/ci-check-$STAMP.mcp-fallback.log"
  (
    # 引擎 e2e 启用：显式指 debug dll（CI 同款环境变量）
    LOGCAT_LOGCORE_DLL="$REPO_DIR/logcore/target/debug/logcore.dll" \
      node --test "dist/test/*.test.js"
  ) >"$main_log" 2>&1 &
  local main_pid=$!
  (
    # 发现链回退验证（CI 同款步骤）：清空环境变量走 devtree。
    # 主 run 已用环境变量路径覆盖 log-access 的业务断言，这里只需「探针命中
    # devtree + 一条真实数据访问」，故用 --test-name-pattern 定点（同 ci.yml）。
    export LOGCAT_LOGCORE_DLL=''
    node dev/probe-dll-path.mjs devtree &&
      node --test --test-name-pattern "打开夹具并返回元信息" dist/test/log-access.test.js
  ) >"$fallback_log" 2>&1 &
  local fallback_pid=$!

  local rc=0
  wait "$main_pid" || {
    echo "mcp 主 run 失败，日志末尾 40 行（$main_log）"
    tail -n 40 "$main_log"
    rc=1
  }
  wait "$fallback_pid" || {
    echo "mcp 发现链回退验证失败，日志末尾 40 行（$fallback_log）"
    tail -n 40 "$fallback_log"
    rc=1
  }
  return "$rc"
}

run_all_parallel() {
  # --fail-fast 在并行模式下无意义（各面已是独立进程），忽略
  if [ "$FAIL_FAST" -eq 1 ]; then
    echo "（并行模式下 --fail-fast 不生效，忽略；需要逐面停跑请加 --serial）"
  fi

  # rust 面必须先独占跑完：cargo test 会重链 logcore/target/debug 下的 dll，
  # 此时若有别的面正加载同一 dll，链接器报 LNK1104（2026-12-12 实测）。
  # rust 面收尾后其余面只读装载 dll，可安全并发。
  local parallel_suites=()
  local s
  for s in "${SUITES[@]}"; do
    if [ "$s" = "rust" ]; then
      run_suite rust
    else
      parallel_suites+=("$s")
    fi
  done
  if [ ${#parallel_suites[@]} -eq 0 ]; then
    return 0
  fi

  local status_file="$LOG_DIR/ci-check-$STAMP.status"
  : > "$status_file"
  echo ""
  echo "===== 并行模式：${#parallel_suites[@]} 个面同时启动 ====="
  local pids=()
  local p
  for s in "${parallel_suites[@]}"; do
    echo "[$s] 启动 → ci-check-$STAMP.$s.log"
    (
      SECONDS=0
      if "suite_$s" >"$LOG_DIR/ci-check-$STAMP.$s.log" 2>&1; then
        echo "$s PASS $SECONDS" >>"$status_file"
      else
        echo "$s FAIL $SECONDS" >>"$status_file"
      fi
    ) &
    pids+=("$!")
  done
  # 心跳：每 20s 报一次完成进度（读 status 文件，不碰子进程）
  (
    while [ "$(wc -l <"$status_file" 2>/dev/null || echo 0)" -lt "${#parallel_suites[@]}" ]; do
      sleep 20
      echo "[心跳 $(date '+%H:%M:%S')] 已完成 $(wc -l <"$status_file" 2>/dev/null || echo 0)/${#parallel_suites[@]} 面"
    done
  ) &
  local hb=$!
  for p in "${pids[@]}"; do wait "$p"; done
  kill "$hb" 2>/dev/null
  while read -r s st du; do
    RESULT[$s]="$st"
    DURATION[$s]="$du"
  done <"$status_file"
  for s in "${parallel_suites[@]}"; do
    if [ "${RESULT[$s]:-FAIL}" = "FAIL" ]; then
      echo ""
      echo "──── [$s] 失败，日志末尾 40 行（完整日志：ci-check-$STAMP.$s.log）────"
      tail -n 40 "$LOG_DIR/ci-check-$STAMP.$s.log"
    fi
  done
}

if [ "$SERIAL" -eq 1 ]; then
  for s in "${SUITES[@]}"; do
    run_suite "$s"
    if [ "${RESULT[$s]}" = "FAIL" ] && [ "$FAIL_FAST" -eq 1 ]; then
      echo "（--fail-fast）$s 失败，停止后续面"; break
    fi
  done
else
  run_all_parallel
fi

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
