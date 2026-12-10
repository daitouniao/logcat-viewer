/**
 * 部署副本冒烟（mcp-blackbox-alignment 专项）：断言部署副本的契约版本、
 *
 * 断言：契约版本 0.4.0、全部工具出参模式含错误信封分支（anyOf）、
 * 关键描述文案在位（msg/tags 首句、ecus vs apids、UTC 口径、summarize
 * 新维度、list 失败口径）、错误路径返回体为错误信封且可被声明模式覆盖、
 * summarize 新维度对非 DLT 文档归缺失项。
 *
 * 用法：node mcp/dev/smoke-blackbox-alignment.mjs <部署目录>
 */
import { spawn } from 'node:child_process';
import { mkdtempSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';

const deployDir = process.argv[2] ?? 'D:\\06.install\\LogcatUse\\logcat-mcp';
const entry = path.join(deployDir, 'dist', 'src', 'index.js');

const fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-smoke-bba-'));
const fixturePath = path.join(fixtureDir, 'smoke.log');
writeFileSync(
  fixturePath,
  [
    '12-01 09:00:00.001  1201  1201 I Alpha: routine event',
    '12-01 09:00:01.000  1201  1201 I Beta: routine event',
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

const ERROR_CODES = new Set([
  'TOOL_NOT_FOUND',
  'TOOL_FAILED',
  'TOOL_PATH_REQUIRED',
  'TOOL_FILE_NOT_FOUND',
  'TOOL_FILE_UNREADABLE',
  'TOOL_FORMAT_UNSUPPORTED',
  'TOOL_ENGINE_UNAVAILABLE',
  'TOOL_ENGINE_HANDLE_INVALID',
  'TOOL_CANCELLED',
  'TOOL_DOC_NOT_FOUND',
  'TOOL_PROXY_UNAVAILABLE',
]);

/** 出参模式（对象根）任一匹配分支下含错误信封分支。 */
function hasErrorBranch(schema) {
  const branches = schema?.anyOf;
  if (!Array.isArray(branches)) return false;
  return branches.some(
    (branch) => branch?.type === 'object' && branch?.properties && 'error' in branch.properties,
  );
}

/** 错误信封返回体形状核对（结构层面，等价于出参模式错误分支的接受域）。 */
function isErrorEnvelope(content) {
  if (content === null || typeof content !== 'object') return false;
  const keys = Object.keys(content);
  if (keys.length !== 1 || keys[0] !== 'error') return false;
  const code = content.error?.code;
  return typeof code === 'string' && ERROR_CODES.has(code) && typeof content.error?.message === 'string';
}

try {
  const handshake = await send('initialize', {
    protocolVersion: '2025-06-18',
    capabilities: {},
    clientInfo: { name: 'deploy-smoke-bba', version: '0.0.0' },
  });
  check('握手成功', handshake.result !== undefined, JSON.stringify(handshake.error ?? {}));
  child.stdin.write(`${JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' })}\n`);

  const info = await send('tools/call', { name: 'info', arguments: {} });
  check('契约版本为 0.4.0', info.result?.structuredContent?.contractVersion === '0.4.0', JSON.stringify(info.result?.structuredContent ?? {}));

  const listed = await send('tools/list', {});
  const tools = listed.result?.tools ?? [];
  const names = tools.map((tool) => tool.name);
  check('工具总数为 9', tools.length === 9, names.join(','));
  for (const tool of tools) {
    check(
      `${tool.name} 出参模式含错误信封分支`,
      tool.outputSchema?.type === 'object' && hasErrorBranch(tool.outputSchema),
    );
  }

  const byName = Object.fromEntries(tools.map((tool) => [tool.name, tool]));
  const search = byName.search?.description ?? '';
  check('search 首句前置 msg 只扫消息体', /^Query log rows matching a filter in the open document\. IMPORTANT: "msg" matches the /.test(search));
  check('search 披露 tags 条件与 0 命中后果', /yields 0 hits/.test(search) && /"tags"/.test(search));
  check('search 披露 ecus 为存储头 ECU 与 apids 语义', /storage-header ECU id/.test(search) && /"apids"/.test(search));
  check('search 披露 tag 列为 APID/CTID 复合', /composite "APID\/CTID"/.test(search));
  check('search 披露 timeRange 无时区换算', /no timezone conversion/.test(search) && /file name's local time/.test(search));

  const summarizeDesc = byName.summarize?.description ?? '';
  check('summarize 描述含 ecu/apid/type 三维度', /"ecu"/.test(summarizeDesc) && /"apid"/.test(summarizeDesc) && /"type"/.test(summarizeDesc));
  check('summarize 描述披露非 DLT 文档归缺失项', /non-DLT/.test(summarizeDesc));
  check('summarize 描述披露 timeRange 无时区换算', /no timezone conversion/.test(summarizeDesc));

  const listDesc = byName.list?.description ?? '';
  check('list 描述披露三类失败码', /TOOL_FILE_NOT_FOUND/.test(listDesc) && /TOOL_FORMAT_UNSUPPORTED/.test(listDesc) && /TOOL_DOC_NOT_FOUND/.test(listDesc));

  // ── 行为：错误路径返回错误信封 ──
  const missing = await send('tools/call', { name: 'list', arguments: { path: path.join(fixtureDir, 'missing.log') } });
  check('list 不存在路径返回 TOOL_FILE_NOT_FOUND', missing.result?.structuredContent?.error?.code === 'TOOL_FILE_NOT_FOUND', JSON.stringify(missing.result?.structuredContent ?? {}));
  check('list 错误返回体为错误信封形状', isErrorEnvelope(missing.result?.structuredContent));

  await send('tools/call', { name: 'list', arguments: { path: fixturePath } });

  const badQuery = await send('tools/call', { name: 'search', arguments: { query: { msg: { values: ['x'], mode: 'regex' } } } });
  // 非法 regex 由引擎拒绝：错误码 TOOL_FAILED。
  check('search 非法 regex 返回错误信封（非协议错误）', isErrorEnvelope(badResult(badQuery)), JSON.stringify(badQuery.result?.structuredContent ?? {}));
  function badResult(response) {
    return response.result?.structuredContent;
  }

  const emptyQuery = await send('tools/call', { name: 'search', arguments: { query: {} } });
  check('search 空 query 返回错误信封', isErrorEnvelope(emptyQuery.result?.structuredContent), JSON.stringify(emptyQuery.result?.structuredContent ?? {}));

  const badLevels = await send('tools/call', { name: 'search', arguments: { query: { levels: [9] } } });
  check('search levels 越界返回错误信封', isErrorEnvelope(badLevels.result?.structuredContent), JSON.stringify(badLevels.result?.structuredContent ?? {}));

  const badRows = await send('tools/call', { name: 'rows', arguments: { start: 0 } });
  check('rows start:0 返回错误信封', isErrorEnvelope(badRows.result?.structuredContent), JSON.stringify(badRows.result?.structuredContent ?? {}));

  const badDoc = await send('tools/call', { name: 'marks', arguments: { action: 'clear', doc: 'doc-999' } });
  check('marks 未知 doc 返回错误信封', isErrorEnvelope(badDoc.result?.structuredContent), JSON.stringify(badDoc.result?.structuredContent ?? {}));

  // ── 行为：summarize 新维度对非 DLT 文档归缺失项 ──
  for (const dimension of ['ecu', 'apid', 'type']) {
    const result = await send('tools/call', { name: 'summarize', arguments: { groupBy: dimension } });
    const items = result.result?.structuredContent?.items ?? [];
    check(
      `summarize ${dimension} 维度对非 DLT 文档归缺失项`,
      result.result?.isError !== true && items.length === 1 && items[0]?.missing === true,
      JSON.stringify(result.result?.structuredContent ?? {}),
    );
  }
} finally {
  child.kill();
  rmSync(fixtureDir, { recursive: true, force: true });
}

if (failures.length > 0) {
  console.error(`\n部署冒烟失败：${failures.length} 项`);
  process.exit(1);
}
console.log('\n部署冒烟全部通过');
