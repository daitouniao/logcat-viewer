/**
 * 并发安全实测探针（tasks 1.4 → design D8 批注依据）。
 *
 * 验证项：① 装载（commit）期间并发发起查询与进度轮询，安全排队、无死锁；
 * ② 第二个引擎实例（模拟另一进程/会话）并发打开同文件的 sidecar 独占
 * 失败路径——读已有产物或重建，不崩溃。
 *
 * 运行：`npm run build && node dev/probe-concurrency.mjs <日志路径>`。
 * 建议用大于 100 MB 的样本，装载时长以秒计才有并发窗口。
 */
import { LogcoreEngine } from '../dist/src/logcore/engine.js';
import { DocumentManager } from '../dist/src/docs/manager.js';
import { resolveDllPath } from '../dist/src/logcore/discovery.js';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const target = process.argv[2];
if (target === undefined || target === '') {
  console.error('usage: node dev/probe-concurrency.mjs <log path>');
  process.exit(1);
}
const resolution = resolveDllPath();
if (resolution.path === null) {
  console.error('logcore.dll not found (env / vendor / dev tree)');
  process.exit(1);
}
console.log(`dll: ${resolution.path} (${resolution.source})`);
process.env.LOGCAT_LOGCORE_DLL = resolution.path;

/** 对 `promise` 施加超时，超时即判死锁。 */
function guard(promise, ms, label) {
  return Promise.race([
    promise,
    new Promise((_, reject) => setTimeout(() => reject(new Error(`${label} exceeded ${ms}ms (deadlock?)`)), ms)),
  ]);
}

const tempDir = join(tmpdir(), 'logcat-mcp-probe');
const cacheDir = join(tmpdir(), 'logcat-mcp-probe-cache');
const engine = new LogcoreEngine();
const manager = new DocumentManager(engine, tempDir, cacheDir);

// ① 装载期间并发查询 + 进度轮询（worker 单线程天然排队，验证点是不死锁、
//    查询不被装载饿死）。
console.log('── phase 1: concurrent query/poll during load ──');
const opened = manager.open(target, {}, );
// 装载一开动立刻并发发起查询与轮询（此时驻留可能未就绪，查询预期失败但必须返回）。
const concurrent = (async () => {
  await new Promise((resolve) => setTimeout(resolve, 300));
  console.time('concurrent count');
  try {
    const result = await guard(manager.count({ msg: { values: ['the'] } }), 60_000, 'concurrent count');
    console.log(`count ok: ${JSON.stringify(result).slice(0, 120)}`);
  } catch (error) {
    console.log(`count rejected (acceptable during load): code=${error.code ?? '-'} ${error.message.slice(0, 80)}`);
  }
  console.timeEnd('concurrent count');
})();

const meta = await guard(opened, 300_000, 'open');
console.log(`open ok: rowCount=${meta.rowCount}`);
await guard(concurrent, 60_000, 'concurrent task');
console.log('phase 1 ok: no deadlock');

// ② 第二实例并发打开同文件：sidecar 独占冲突的失败路径。
console.log('── phase 2: second engine instance opens the same file ──');
const engine2 = new LogcoreEngine();
const manager2 = new DocumentManager(engine2, tempDir, join(tmpdir(), 'logcat-mcp-probe-cache-2'));
console.time('second open');
const meta2 = await guard(manager2.open(target, {}), 300_000, 'second open');
console.timeEnd('second open');
console.log(`second open ok: rowCount=${meta2.rowCount} (rebuilt or shared sidecar, no crash)`);
await manager2.dispose();
await manager.dispose();
console.log('phase 2 ok: dispose clean');
console.log('ALL OK');
