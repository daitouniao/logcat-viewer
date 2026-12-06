/**
 * 部署副本冒烟（一次性脚本，不入库）：断言部署副本的两个新工具在位、
 * 描述文案在位，且能用部署副本的引擎产物真实取一次崩溃清单与分布。
 *
 * 用法：node mcp/dev/smoke-deploy.mjs <部署目录>
 */
import { spawn } from 'node:child_process';
import { mkdtempSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';

const deployDir = process.argv[2] ?? 'D:\\06.install\\LogcatUse\\logcat-mcp';
const entry = path.join(deployDir, 'dist', 'src', 'index.js');

const fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-smoke-'));
const fixturePath = path.join(fixtureDir, 'smoke.log');
writeFileSync(
  fixturePath,
  [
    '12-01 09:00:00.001  1201  1201 I Alpha: routine event',
    '12-01 09:00:01.000  1201  1201 E AndroidRuntime: FATAL EXCEPTION: main',
    '12-01 09:00:01.000  1201  1201 E AndroidRuntime: Process: com.example.app, PID: 1201',
    '12-01 09:00:02.000  1201  1201 I Beta: routine event',
  ].join('\n') + '\n',
  'utf8',
);

const child = spawn(process.execPath, [entry], {
  stdio: ['pipe', 'pipe', 'pipe'],
  env: { ...process.env, LOGCAT_MCP_CACHE_DIR: path.join(fixtureDir, 'cache') },
});
child.stdout.setEncoding('utf8');
const pending = new Map();
let buffer = '';
child.stdout.on('data', (chunk) => {
  buffer += chunk;
  let index;
  while ((index = buffer.indexOf('\n')) >= 0) {
    const line = buffer.slice(0, index).trim();
    buffer = buffer.slice(index + 1);
    if (line === '') continue;
    let message;
    try {
      message = JSON.parse(line);
    } catch {
      continue;
    }
    const waiter = pending.get(message.id);
    if (waiter !== undefined) {
      pending.delete(message.id);
      waiter(message);
    }
  }
});

let nextId = 1;
function send(method, params) {
  const id = nextId++;
  return new Promise((resolve) => {
    pending.set(id, resolve);
    child.stdin.write(`${JSON.stringify({ jsonrpc: '2.0', id, method, params })}\n`);
  });
}

const failures = [];
function check(label, condition, detail = '') {
  if (condition) {
    console.log(`  ✔ ${label}`);
  } else {
    failures.push(`${label} ${detail}`);
    console.log(`  ✖ ${label} ${detail}`);
  }
}

try {
  const handshake = await send('initialize', {
    protocolVersion: '2025-06-18',
    capabilities: {},
    clientInfo: { name: 'deploy-smoke', version: '0.0.0' },
  });
  check('握手成功', handshake.result !== undefined, JSON.stringify(handshake.error ?? {}));
  child.stdin.write(`${JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' })}\n`);

  const listed = await send('tools/list', {});
  const tools = (listed.result?.tools ?? []).map((tool) => tool.name);
  check('工具清单含 crashes 与 summarize', tools.includes('crashes') && tools.includes('summarize'), tools.join(','));
  check('工具总数为 9', tools.length === 9, `实际 ${tools.length}`);

  const crashesTool = (listed.result?.tools ?? []).find((tool) => tool.name === 'crashes');
  const summarizeTool = (listed.result?.tools ?? []).find((tool) => tool.name === 'summarize');
  check(
    'crashes 描述含类别命名枚举与代价说明',
    /java/.test(crashesTool?.description ?? '') && /tombstone/.test(crashesTool?.description ?? '') &&
      /engine/i.test(crashesTool?.description ?? '') && /document size/i.test(crashesTool?.description ?? ''),
  );
  check(
    'summarize 描述含四维度与缺失项说明',
    /"groupBy"/.test(summarizeTool?.description ?? '') && /"missing"/.test(summarizeTool?.description ?? ''),
  );
  check('两个工具的出参模式在位', crashesTool?.outputSchema?.type === 'object' && summarizeTool?.outputSchema?.type === 'object');

  const opened = await send('tools/call', { name: 'list', arguments: { path: fixturePath } });
  const openedContent = opened.result?.structuredContent;
  check('打开夹具文档成功', opened.result?.isError !== true, JSON.stringify(openedContent ?? {}));

  const crashes = await send('tools/call', { name: 'crashes', arguments: {} });
  const crashesContent = crashes.result?.structuredContent ?? {};
  check('crashes 调用成功', crashes.result?.isError !== true, JSON.stringify(crashesContent));
  check('crashes 命中 1 次崩溃', crashesContent.total === 1, JSON.stringify(crashesContent));

  const summarize = await send('tools/call', { name: 'summarize', arguments: { groupBy: 'level' } });
  const summarizeContent = summarize.result?.structuredContent ?? {};
  check('summarize 调用成功', summarize.result?.isError !== true, JSON.stringify(summarizeContent));
  const sum = (summarizeContent.items ?? []).reduce((total, item) => total + item.count, 0);
  check('summarize 计数之和等于命中总数', sum === summarizeContent.hitCount, `${sum} vs ${summarizeContent.hitCount}`);
} finally {
  child.kill();
  rmSync(fixtureDir, { recursive: true, force: true });
}

if (failures.length > 0) {
  console.error(`\n部署冒烟失败：${failures.length} 项`);
  process.exit(1);
}
console.log('\n部署冒烟全部通过');
