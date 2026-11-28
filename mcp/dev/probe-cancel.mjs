/**
 * 取消语义实测探针（tasks 1.4 → design D9 批注依据）。
 *
 * 验证项：① 装载中途取消，`cancelAndFree` 是否及时返回（loader join）；
 * ② 取消后无文档驻留、同路径重开正常；③ 装载期间进度事件可用。
 *
 * 运行：`npm run build && node dev/probe-cancel.mjs <日志路径>`；
 * dll 经 LOGCAT_LOGCORE_DLL 或开发树回退发现（同 src 运行时口径）。
 * 建议用大于 100 MB 的样本，装载时长以秒计才有取消窗口。
 */
import { LogcoreEngine } from '../dist/src/logcore/engine.js';
import { DocumentManager } from '../dist/src/docs/manager.js';
import { resolveDllPath } from '../dist/src/logcore/discovery.js';
import { mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const target = process.argv[2];
if (target === undefined || target === '') {
  console.error('usage: node dev/probe-cancel.mjs <log path>');
  process.exit(1);
}
const resolution = resolveDllPath();
if (resolution.path === null) {
  console.error('logcore.dll not found (env / vendor / dev tree)');
  process.exit(1);
}
console.log(`dll: ${resolution.path} (${resolution.source})`);
process.env.LOGCAT_LOGCORE_DLL = resolution.path;

const engine = new LogcoreEngine();
// 独立临时目录：强制冷建（绕开 sidecar 命中，否则重开近零成本、无取消窗口）。
const runDir = mkdtempSync(join(tmpdir(), 'logcat-mcp-cancel-probe-'));
const manager = new DocumentManager(engine, join(runDir, 'tmp'), join(runDir, 'cache'));

/** 对 `promise` 施加超时，超时即判死锁。 */
function guard(promise, ms, label) {
  return Promise.race([
    promise,
    new Promise((_, reject) => setTimeout(() => reject(new Error(`${label} exceeded ${ms}ms (deadlock?)`)), ms)),
  ]);
}

const controller = new AbortController();
// 装载确已开动（首个进度事件）即取消，窗口最大化。
const opened = manager.open(target, {
  signal: controller.signal,
  progress: (stage, value, total) => {
    console.log(`[progress] ${stage} ${value}/${total ?? '-'}`);
    controller.abort();
  },
});

try {
  console.time('open(cancelled)');
  await guard(opened, 15_000, 'open after cancel');
  console.timeEnd('open(cancelled)');
  console.log('UNEXPECTED: open resolved despite cancel (sample too fast for a cancel window)');
  process.exitCode = 1;
} catch (error) {
  console.log(`open rejected as expected: ${error.name} code=${error.code ?? '-'} ${error.message}`);
  if (error.code !== 'TOOL_CANCELLED') {
    console.log('FAIL: expected TOOL_CANCELLED');
    process.exitCode = 1;
  }

  // 无文档驻留。
  const resident = manager.current();
  console.log(`resident after cancel: ${resident === null ? 'none' : resident.docId}`);
  if (resident !== null) {
    console.log('FAIL: resident document survived cancel');
    process.exitCode = 1;
  }

  // 同路径重开正常（不带取消信号；冷建目录下本次装载走满全程）。
  console.time('reopen');
  const meta = await guard(manager.open(target, {}), 120_000, 'reopen');
  console.timeEnd('reopen');
  console.log(`reopen ok: ${meta.docId} rowCount=${meta.rowCount}`);
}

await manager.dispose();
console.log('dispose ok');
// 服务器同款收尾（index.ts 显式 process.exit）：跳过 Node 拆卸阶段。
// 已登记引擎缺陷：Opening 阶段（装载最早段）取消的会话，dll shutdown
// 后自然退出仍段错误（Indexing 阶段取消则干净退出）——见 design D9 批注。
process.exit(process.exitCode ?? 0);
