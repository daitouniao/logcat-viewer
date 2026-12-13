#!/usr/bin/env bash
# ci-check.sh — 本地一次跑齐 GitHub CI 的四个作业面（发版 / push 前预检）
#
# 用法:
#   bash scripts/ci-check.sh                 # 全量（默认：四面同时跑）
#   bash scripts/ci-check.sh --serial        # 面间串行（rust→cs→next→mcp），用于逐面看日志
#   bash scripts/ci-check.sh rust mcp        # 只跑指定面（可多个，空格分隔）
#   bash scripts/ci-check.sh --fail-fast     # 任一面失败即停（仅串行模式生效；默认跑完全部再汇总）
#   bash scripts/ci-check.sh mcp --fresh     # mcp 面强制 npm ci（默认缺 node_modules 才装）
#   CI_CHECK_TIMEOUT=900 bash scripts/ci-check.sh   # 单面超时秒数（默认 1800，0 = 不超时）
#   CI_CHECK_TEMP_ROOT=<目录> bash scripts/ci-check.sh   # C# 面临时根切到该目录（区外自建
#                                            # 子目录，AI 沙箱降噪用；rust/next 受链接器与
#                                            # TMP 根直写约束维持区内，普通终端无需设置）
#
# 结果产出（agent / 外部工具消费）:
#   .tmp-test/ci-check/latest-result.json — 固定路径结果 JSON（各面 status/duration/log、
#     总墙钟、退出码），agent 直接读它取结果，无需解析文本输出；另存带运行戳副本
#     ci-check-<运行戳>.result.json。提前退出（缺命令 / cargo build 失败）同样落 JSON
#     （未跑面 status=NOT_RUN）；锁被拒时不写（不覆盖并发运行的最新结果）。
#   .tmp-test/ci-check/latest.log — 主日志的固定路径副本。
#
# 与 CI（.github/workflows/ci.yml）的对应关系:
#   rust : cargo build + cargo test --workspace -- --test-threads=1（串行，2 条 #[ignore] 不跑，同 CI）
#   cs   : dotnet build/test tests/logcat.Tests（Release + en-US，LOGCAT_FORCE_UI_CULTURE 钉语言）
#   next : dotnet build/test logcat-next/Next.Tests（Release）
#   mcp  : npm run build + node --test（引擎 e2e 启用）与发现链回退验证（清空环境变量走
#          devtree：探针 + 定点一条真实读取，CI 同款步骤）
# 与 CI 的唯一差异：CI 的 mcp 用 Node 26/22 双版本矩阵，本地只跑当前 Node 版本。
#
# 并发模型（默认）:
#   步骤 0  cargo build，然后把原生库快照（logcore.dll + logcore-test-proxy.exe）复制到
#           .tmp-test/ci-native/<时间戳>/；mcp 的 npm ci / build 与发现链回退验证也在这一步
#           串行做完（回退验证要读 logcore/target/debug 的真实 dll，必须抢在 rust 面重链之前）。
#   随后四面同时跑：cs / next / mcp 经环境变量读快照（LOGCAT_LOGCORE_DLL / LOGCORE_DLL），
#   rust 面独占 logcore/target/debug 自由重链 —— 因此不再有 LNK1104 冲突（2026-12-12 实测
#   `cargo test` 会把 dev profile 的 dll 重链成 test profile 版本，两者不是同一份文件）。
#
# 稳定性约束:
#   - 防重入：.tmp-test/ci-check.lock（mkdir 原子锁 + PID 存活校验），并发起第二份会被拒绝；
#   - 单面超时：CI_CHECK_TIMEOUT（默认 1800s），超时判 TIMEOUT 并打印该面日志尾部；
#     注意超时只终止该面的直接进程，孙进程（testhost / node）可能残留，脚本会给出清理提示；
#   - 各面独立日志 + 失败尾部打印，末尾统一汇总。
#
# 环境处理（对本机终端无害，对沙箱是必要的绕过配方）:
#   - LOGCAT_FORCE_UI_CULTURE=en-US：测试进程内钉 en-US，抓「本地绿、CI 红」的语言类问题；
#   - TMP/TEMP 指向仓库内 .tmp-test-temp：规避安全软件盯防 AppData\Temp 与
#     沙箱拦子进程写真实 temp 的两类伪失败（普通终端下重定向同样无害）；
#     CI_CHECK_TEMP_ROOT 置位时改指该目录并透传 LOGCAT_TEST_TEMP_ROOT（C# TempRoot
#     跟随），用于绕开沙箱对「删除工作区内目录/文件」的拦截（见 docs/TESTING.md §3.5）；
#   - 引擎 dll 用 logcore/target/debug/logcore.dll（cargo build 产物）的快照副本，C# IT、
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
INTERNAL_FACE=""
while [ $# -gt 0 ]; do
  case "$1" in
    --fail-fast) FAIL_FAST=1 ;;
    --fresh)     FRESH=1 ;;
    --serial)    SERIAL=1 ;;
    --parallel)  SERIAL=0 ;;
    --_face)     INTERNAL_FACE="${2:-}"; shift ;;
    --help|-h)
      awk 'NR > 1 && /^#/ { sub(/^# ?/, ""); print; next } NR > 1 { exit }' "${BASH_SOURCE[0]}"; exit 0 ;;
    rust|cs|next|mcp) SUITES+=("$1") ;;
    *) echo "未知参数: $1（可用面: rust cs next mcp）"; exit 2 ;;
  esac
  shift
done
if [ ${#SUITES[@]} -eq 0 ]; then SUITES=("${ALL_SUITES[@]}"); fi

STAMP="$(date +%Y%m%d-%H%M%S)"
LOG_DIR="$REPO_DIR/.tmp-test/ci-check"
FACE_TIMEOUT="${CI_CHECK_TIMEOUT:-1800}"

# ── 环境 ──
apply_base_env() {
  export LOGCAT_FORCE_UI_CULTURE=en-US
  export LANG=en_US.UTF-8 LC_ALL=en_US.UTF-8 DOTNET_CLI_UI_LANGUAGE=en-US
  local tmp_local="$REPO_DIR/.tmp-test-temp"
  mkdir -p "$tmp_local"
  export TMP="$tmp_local" TEMP="$tmp_local"
  # 临时根开关：CI_CHECK_TEMP_ROOT 置位时为 C# 面透传 LOGCAT_TEST_TEMP_ROOT（指向该目录下
  # 的「本次运行级」子目录，路径故意不存在——C# TempRoot 会自行创建；沙箱对区外「预存目录」
  # 拦建文件、对「测试进程自建目录」放行，故必须由测试进程自建）。TMP/TEMP 维持工作区内不动
  # （rust 的 MSVC 链接器要在 TMP 根下直接写临时文件，区外会被拦；Next 有直接写 TMP 根的用例，
  # 换区是负收益），未置位时行为与历史口径完全一致。详见 docs/TESTING.md。
  if [ -n "${CI_CHECK_TEMP_ROOT:-}" ]; then
    export LOGCAT_TEST_TEMP_ROOT="$CI_CHECK_TEMP_ROOT/cs-$STAMP"
  else
    unset LOGCAT_TEST_TEMP_ROOT
  fi
}

apply_base_env

# ── 面实现 ──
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
  # 构建、npm ci 与发现链回退验证在步骤 0.5 串行做完了，这里只跑主 run。
  # 引擎 e2e 启用靠父进程已导出的 LOGCAT_LOGCORE_DLL（快照 dll）。
  # 文件级并发限到 MCP_TEST_CONCURRENCY（默认 8）：默认值会给近核数个 node 进程，
  # 与 rust 面的落盘用例抢 I/O，实测把 rust 面从 59s 拖到 82s；限并发换来整轮更短。
  node --test --test-concurrency="${MCP_TEST_CONCURRENCY:-8}" "dist/test/*.test.js"
}

# 内部入口：单面在独立进程里跑（外层用 timeout 包住它），不重复建锁、建日志、准备环境
if [ -n "$INTERNAL_FACE" ]; then
  if ! declare -f "suite_$INTERNAL_FACE" >/dev/null; then
    echo "未知面: $INTERNAL_FACE"; exit 2
  fi
  "suite_$INTERNAL_FACE"
  exit $?
fi

# ── 防重入锁 ──
LOCK_DIR="$REPO_DIR/.tmp-test/ci-check.lock"
release_lock() {
  [ -d "$LOCK_DIR" ] && rm -rf "$LOCK_DIR"
}
acquire_lock() {
  mkdir -p "$REPO_DIR/.tmp-test" || return 1
  if mkdir "$LOCK_DIR" 2>/dev/null; then
    echo "$$" >"$LOCK_DIR/pid"
    trap release_lock EXIT
    trap 'release_lock; exit 130' INT TERM
    return 0
  fi
  local pid=""
  [ -f "$LOCK_DIR/pid" ] && pid="$(cat "$LOCK_DIR/pid" 2>/dev/null)"
  if [ -n "$pid" ] && kill -0 "$pid" 2>/dev/null; then
    echo "已有 ci-check 在跑（PID $pid，锁: $LOCK_DIR）"
    echo "等它结束后重跑；确认是残留锁时可手工删除该目录（先确认没有 ci-check / dotnet / node / cargo 在跑）。"
    return 1
  fi
  echo "清理陈旧锁（PID ${pid:-未知} 已不在）"
  rm -rf "$LOCK_DIR"
  if mkdir "$LOCK_DIR" 2>/dev/null; then
    echo "$$" >"$LOCK_DIR/pid"
    trap release_lock EXIT
    trap 'release_lock; exit 130' INT TERM
    return 0
  fi
  echo "锁竞争失败：另一个 ci-check 刚抢到锁（$LOCK_DIR）"
  return 1
}

mkdir -p "$LOG_DIR"
if ! acquire_lock; then
  exit 2
fi

LOG_FILE="$LOG_DIR/ci-check-$STAMP.log"
exec > >(tee "$LOG_FILE") 2>&1

# ── 结果 JSON（固定路径，agent / 外部工具直接读取，无需解析文本输出）──
write_result_json() {
  local exit_code="$1"
  local items="" s st du face_log first=1
  for s in "${SUITES[@]}"; do
    st="${RESULT[$s]:-NOT_RUN}"
    du="${DURATION[$s]:-}"
    case "$du" in "" | "-") du="-1" ;; esac
    face_log=".tmp-test/ci-check/ci-check-$STAMP.log"
    if [ -f "$LOG_DIR/ci-check-$STAMP.$s.log" ]; then
      face_log=".tmp-test/ci-check/ci-check-$STAMP.$s.log"
    fi
    [ "$first" -eq 1 ] || items="$items,"
    first=0
    items="$items{\"name\":\"$s\",\"status\":\"$st\",\"duration_s\":$du,\"log\":\"$face_log\"}"
  done
  cat >"$LOG_DIR/ci-check-$STAMP.result.json" <<EOF
{
  "stamp": "$STAMP",
  "finished_at": "$(date '+%Y-%m-%d %H:%M:%S')",
  "wall_s": $((SECONDS - T0)),
  "exit_code": $exit_code,
  "main_log": ".tmp-test/ci-check/ci-check-$STAMP.log",
  "suites": [$items]
}
EOF
  cp -f "$LOG_DIR/ci-check-$STAMP.result.json" "$LOG_DIR/latest-result.json"
  cp -f "$LOG_FILE" "$LOG_DIR/latest.log"
}

declare -A RESULT DURATION
T0=$SECONDS

for tool in cargo dotnet node; do
  if ! command -v "$tool" >/dev/null 2>&1; then
    echo "缺少命令: $tool — 无法预检"
    write_result_json 2
    exit 2
  fi
done

if [ "$FACE_TIMEOUT" -gt 0 ] && ! command -v timeout >/dev/null 2>&1; then
  echo "（本机没有 timeout 命令，单面超时关闭）"
  FACE_TIMEOUT=0
fi

echo "=== CI 本地预检 ==="
echo "面: ${SUITES[*]}"
echo "区域: en-US（进程内钉住）  TMP/TEMP: $REPO_DIR/.tmp-test-temp"
echo "超时: ${FACE_TIMEOUT}s/面（CI_CHECK_TIMEOUT 可覆盖，0 = 不超时）"
echo "日志: $LOG_FILE"
echo ""

# ── 步骤 0：引擎构建 + 原生库快照 ──
echo "=== [build] cargo build（debug dll，供 IT / e2e）==="
if ! cargo build; then
  echo "cargo build 失败，后续所有依赖引擎 dll 的面都无法有效验证"
  echo "提示：报「failed to remove ... logcore-test-proxy.exe / 拒绝访问」时，"
  echo "通常是残留的 logcore-test-proxy.exe 进程锁住了 exe（上一轮测试未收尾），"
  echo "先 taskkill 掉这些进程再重跑：tasklist | findstr logcore-test-proxy"
  write_result_json 1
  exit 1
fi

NATIVE_DIR="$REPO_DIR/.tmp-test/ci-native/$STAMP"
echo ""
echo "=== [build] 原生库快照 → .tmp-test/ci-native/$STAMP/ ==="
mkdir -p "$NATIVE_DIR" || { echo "建快照目录失败: $NATIVE_DIR"; exit 1; }
for f in logcore.dll logcore-test-proxy.exe; do
  if ! cp -f "$REPO_DIR/logcore/target/debug/$f" "$NATIVE_DIR/$f"; then
    echo "复制原生库快照失败: logcore/target/debug/$f → $NATIVE_DIR"
    exit 1
  fi
done
SNAPSHOT_DLL="$NATIVE_DIR/logcore.dll"
if command -v cygpath >/dev/null 2>&1; then
  SNAPSHOT_DLL="$(cygpath -m "$SNAPSHOT_DLL")"
fi
export LOGCAT_LOGCORE_DLL="$SNAPSHOT_DLL"
export LOGCORE_DLL="$SNAPSHOT_DLL"
echo "cs / next / mcp 读快照 dll: $SNAPSHOT_DLL"

# ── 步骤 0.5：mcp 准备（npm ci / build + 发现链回退验证）──
MCP_READY=0
has_suite() {
  local needle="$1" s
  for s in "${SUITES[@]}"; do [ "$s" = "$needle" ] && return 0; done
  return 1
}
if has_suite mcp; then
  echo ""
  echo "=== [mcp] 准备：npm ci（按需）+ build + 发现链回退验证 ==="
  if (
    cd "$REPO_DIR/mcp" || exit 1
    if [ "$FRESH" -eq 1 ] || [ ! -d node_modules ]; then
      npm ci || exit 1
    fi
    # 构建与测试分开：编译失败与用例失败在日志里要能区分开（同 CI）
    npm run build || exit 1
    # 回退验证必须在并行阶段之前：它要经开发树解析到 logcore/target/debug 的真实 dll
    # 并读一次，而 rust 面随后会重链同一个文件。
    echo "--- 发现链回退验证（清空 LOGCAT_LOGCORE_DLL，走 devtree）---"
    export LOGCAT_LOGCORE_DLL=''
    node dev/probe-dll-path.mjs devtree &&
      node --test --test-name-pattern "打开夹具并返回元信息" dist/test/log-access.test.js
  ); then
    MCP_READY=1
  else
    echo "[mcp] 准备阶段失败（npm ci / build / 发现链回退验证），该面记为 FAIL"
    RESULT[mcp]=FAIL
    DURATION[mcp]="-"
  fi
fi

# ── 单面执行（统一套超时）──
run_suite() {
  local name="$1"
  echo ""
  echo "===== [$name] 开始（$(date '+%H:%M:%S')）====="
  local t0=$SECONDS
  local rc=0
  if [ "$FACE_TIMEOUT" -gt 0 ]; then
    timeout "$FACE_TIMEOUT" "${BASH:-bash}" "$SCRIPT_DIR/ci-check.sh" --_face "$name" || rc=$?
    if [ "$rc" -eq 124 ]; then
      echo "[$name] 超时（>${FACE_TIMEOUT}s），已终止该面直接进程"
      echo "  孙进程（testhost / node / logcore-test-proxy）可能残留，必要时按面清理："
      echo "  tasklist | findstr \"logcore-test-proxy testhost\""
      RESULT[$name]=TIMEOUT
      DURATION[$name]=$((SECONDS - t0))
      return 1
    fi
  else
    "${BASH:-bash}" "$SCRIPT_DIR/ci-check.sh" --_face "$name" || rc=$?
  fi
  if [ "$rc" -eq 0 ]; then
    RESULT[$name]=PASS
  else
    RESULT[$name]=FAIL
  fi
  DURATION[$name]=$((SECONDS - t0))
  echo "===== [$name] ${RESULT[$name]}（${DURATION[$name]}s）====="
  [ "$rc" -eq 0 ]
}

run_all_parallel() {
  # --fail-fast 在并行模式下无意义（各面已是独立进程），忽略
  if [ "$FAIL_FAST" -eq 1 ]; then
    echo "（并行模式下 --fail-fast 不生效，忽略；需要逐面停跑请加 --serial）"
  fi

  local parallel_suites=() s
  for s in "${SUITES[@]}"; do
    if [ "$s" = "mcp" ] && [ "$MCP_READY" -ne 1 ]; then
      continue
    fi
    parallel_suites+=("$s")
  done
  if [ ${#parallel_suites[@]} -eq 0 ]; then
    return 0
  fi

  local status_file="$LOG_DIR/ci-check-$STAMP.status"
  : > "$status_file"
  echo ""
  echo "===== 并行模式：${#parallel_suites[@]} 个面同时启动 ====="
  local pids=() p
  for s in "${parallel_suites[@]}"; do
    echo "[$s] 启动 → ci-check-$STAMP.$s.log"
    (
      SECONDS=0
      local t0=$SECONDS
      local rc=0
      if [ "$FACE_TIMEOUT" -gt 0 ]; then
        timeout "$FACE_TIMEOUT" "${BASH:-bash}" "$SCRIPT_DIR/ci-check.sh" --_face "$s" || rc=$?
      else
        "${BASH:-bash}" "$SCRIPT_DIR/ci-check.sh" --_face "$s" || rc=$?
      fi
      if [ "$rc" -eq 0 ]; then
        echo "$s PASS $((SECONDS - t0))" >>"$status_file"
      elif [ "$rc" -eq 124 ]; then
        echo "$s TIMEOUT $((SECONDS - t0))" >>"$status_file"
      else
        echo "$s FAIL $((SECONDS - t0))" >>"$status_file"
      fi
    ) >"$LOG_DIR/ci-check-$STAMP.$s.log" 2>&1 &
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
    if [ "${RESULT[$s]:-FAIL}" != "PASS" ]; then
      echo ""
      echo "──── [$s] ${RESULT[$s]:-FAIL}，日志末尾 40 行（完整日志：ci-check-$STAMP.$s.log）────"
      tail -n 40 "$LOG_DIR/ci-check-$STAMP.$s.log"
    fi
  done
}

if [ "$SERIAL" -eq 1 ]; then
  for s in "${SUITES[@]}"; do
    if [ "$s" = "mcp" ] && [ "$MCP_READY" -ne 1 ]; then
      continue
    fi
    run_suite "$s"
    if [ "${RESULT[$s]}" != "PASS" ] && [ "$FAIL_FAST" -eq 1 ]; then
      echo "（--fail-fast）$s 未通过，停止后续面"; break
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
  [ "$status" != "PASS" ] && [ "$status" != "SKIP" ] && FAILED=1
done
echo "总墙钟: $((SECONDS - T0))s"
echo "====================================="
echo "完整日志: $LOG_FILE"
echo "结果 JSON: $LOG_DIR/latest-result.json"
if [ "$FAILED" -eq 1 ]; then
  echo "存在失败面 — 与 CI 同口径验证未全绿，不得 push / 发版（AGENTS.md §一.7）"
  write_result_json 1
  exit 1
fi
echo "全绿 ✔ 本地已按 CI 口径验证通过（push 前置条件满足；发版仍需用户当轮指令）"
write_result_json 0
