/**
 * 部署副本冒烟（一次性脚本，不入库）：断言部署副本的工具清单、关键描述文案
 * 与多文档会话语义在位，且能用部署副本的引擎产物真实取一次崩溃清单与分布。
 *
 * 用法：node mcp/dev/smoke-deploy.mjs <部署目录> [--toolset all|search]
 *
 * 工具集按 `--toolset` 断言：`all`（缺省）跑全量面，`search` 只断言检索工具
 * 与自述工具，并真实跑一次检索（change `mcp-toolset-split`）。
 */
import { spawn } from 'node:child_process';
import { mkdtempSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';

const deployDir = process.argv[2] ?? 'D:\\06.install\\LogcatUse\\logcat-mcp';
const toolsetFlag = process.argv.indexOf('--toolset');
const toolset = toolsetFlag > 0 ? (process.argv[toolsetFlag + 1] ?? 'all') : 'all';
if (toolset !== 'all' && toolset !== 'search') {
  console.error(`未知 --toolset 取值：${toolset}（支持 all / search）`);
  process.exit(2);
}
const entry = path.join(deployDir, 'dist', 'src', 'index.js');

/** 工具集 → 期望清单（与测试侧同一张表的口径）。 */
const TOOLSETS = {
  all: [
    'close',
    'context',
    'crashes',
    'dirscan',
    'export',
    'info',
    'list',
    'marks',
    'rgsearch',
    'rows',
    'search',
    'summarize',
  ],
  search: ['info', 'rgsearch'],
};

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
// 第二份夹具：多文档会话冒烟（两档并存、按标识取档、按标识关闭）。
const secondPath = path.join(fixtureDir, 'smoke-second.log');
writeFileSync(secondPath, '12-01 10:00:00.000  1301  1301 I Second: only in second\n', 'utf8');
// 检索冒烟的允许根（显式配置文件，避免依赖部署副本的 search.json）。
const searchConfigPath = path.join(fixtureDir, 'search.json');
writeFileSync(
  searchConfigPath,
  `${JSON.stringify({ allowRoots: [fixtureDir] }, null, 2)}\n`,
  'utf8',
);

const child = spawn(process.execPath, [entry], {
  stdio: ['pipe', 'pipe', 'pipe'],
  env: {
    ...process.env,
    LOGCAT_MCP_CACHE_DIR: path.join(fixtureDir, 'cache'),
    LOGCAT_MCP_SEARCH_CONFIG: searchConfigPath,
    LOGCAT_MCP_TOOLSET: toolset,
  },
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

/** 上下文硬帽披露 + 越界文案断言（两个实例面都要跑，change invalid-arg-error-detail D8）。 */
async function checkContextCapDisclosure(rgsearchTool) {
  check(
    'rgsearch 描述披露上下文硬帽 10 行（两侧独立、非行号区间）',
    /capped at 10 lines independently/.test(rgsearchTool?.description ?? '') &&
      /not a line-number range/.test(rgsearchTool?.description ?? ''),
  );
  for (const side of ['before', 'after']) {
    const rejected = await send('tools/call', {
      name: 'rgsearch',
      arguments: { path: fixturePath, pattern: 'FATAL', [side]: 11 },
    });
    const message = String(rejected.result?.structuredContent?.error?.message ?? '');
    check(
      `rgsearch 上下文越界错误指明 ${side} 与上限 10`,
      rejected.result?.isError === true &&
        message.includes(`Invalid argument: ${side}`) &&
        message.includes('10') &&
        !message.includes('before/after'),
      message,
    );
  }
}

/** 行内容排除的披露、实搜与错误归属断言（两个实例面都要跑，change rgsearch-exclude-pattern）。 */
async function checkExcludeCapability(rgsearchTool) {
  check(
    'rgsearch 描述披露 excludePattern 剔除语义',
    /excludePattern/.test(rgsearchTool?.description ?? '') &&
      /drops hits, so they count nowhere in any of the three shapes/.test(
        rgsearchTool?.description ?? '',
      ),
  );
  const excluded = await send('tools/call', {
    name: 'rgsearch',
    arguments: { path: fixturePath, pattern: 'routine', excludePattern: 'Beta' },
  });
  const hits = excluded.result?.structuredContent?.hits ?? [];
  check(
    '排除正则真实生效：被剔除的行不返回',
    excluded.result?.isError !== true &&
      hits.length === 1 &&
      /Alpha/.test(String(hits[0]?.text ?? '')),
    JSON.stringify(excluded.result?.structuredContent ?? {}),
  );
  const rejected = await send('tools/call', {
    name: 'rgsearch',
    arguments: { path: fixturePath, pattern: 'routine', excludePattern: '[unclosed' },
  });
  const message = String(rejected.result?.structuredContent?.error?.message ?? '');
  check(
    '非法排除正则的错误指明 excludePattern 字段',
    rejected.result?.isError === true && /Invalid regex \(excludePattern\)/.test(message),
    message,
  );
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
  const expectedTools = TOOLSETS[toolset];
  check(
    `工具清单齐全（${toolset}）`,
    expectedTools.every((name) => tools.includes(name)),
    `实际 ${tools.join(',')}`,
  );
  check('工具清单无多余项', tools.length === expectedTools.length, `实际 ${tools.length}`);

  if (toolset !== 'all') {
    const infoTool = (listed.result?.tools ?? []).find((tool) => tool.name === 'info');
    check(
      'info 描述披露不列举已注册工具',
      /does not enumerate the registered tools/.test(infoTool?.description ?? ''),
    );
    const rejected = await send('tools/call', { name: 'list', arguments: { path: fixturePath } });
    check(
      '仅检索实例调用日志数据工具返回 TOOL_NOT_FOUND',
      rejected.result?.structuredContent?.error?.code === 'TOOL_NOT_FOUND',
      JSON.stringify(rejected.result?.structuredContent ?? {}),
    );
    const searched = await send('tools/call', {
      name: 'rgsearch',
      arguments: { path: fixturePath, pattern: 'FATAL' },
    });
    const hits = searched.result?.structuredContent?.hits ?? [];
    check(
      '仅检索实例真实检索成功',
      searched.result?.isError !== true && hits.length === 1,
      JSON.stringify(searched.result?.structuredContent ?? {}),
    );
    const info = await send('tools/call', { name: 'info', arguments: {} });
    check(
      '仅检索实例自述缓存如实不可用',
      info.result?.isError !== true && info.result?.structuredContent?.cache?.available === false,
      JSON.stringify(info.result?.structuredContent?.cache ?? {}),
    );
    await checkContextCapDisclosure(
      (listed.result?.tools ?? []).find((tool) => tool.name === 'rgsearch'),
    );
    await checkExcludeCapability(
      (listed.result?.tools ?? []).find((tool) => tool.name === 'rgsearch'),
    );
  } else {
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

  // ── 过滤条件形状与 written 口径（change mcp-hygiene-b-batch）──
  const marksTool = (listed.result?.tools ?? []).find((tool) => tool.name === 'marks');
  const searchTool = (listed.result?.tools ?? []).find((tool) => tool.name === 'search');
  check(
    'marks 描述披露 written 为实际变更行数',
    /re-marking an already-marked row or unmarking an unmarked row succeeds but reports 0/.test(
      marksTool?.description ?? '',
    ),
  );
  check(
    'search 描述披露过滤列形状前置校验',
    /Filter columns are type-checked before the engine runs/.test(searchTool?.description ?? ''),
  );

  const shapeRejected = await send('tools/call', {
    name: 'rows',
    arguments: { filter: { pids: [1] }, count: 1 },
  });
  const shapeError = shapeRejected.result?.structuredContent?.error ?? {};
  check(
    '裸数组形状被拒并点明列名与期望形状',
    shapeError.code === 'TOOL_FAILED' &&
      /"pids"/.test(String(shapeError.message)) &&
      /\{"values":\[123\]\}/.test(String(shapeError.message)),
    JSON.stringify(shapeError),
  );

  const unknownRejected = await send('tools/call', {
    name: 'rows',
    arguments: { filter: { pid: [1] }, count: 1 },
  });
  const unknownError = unknownRejected.result?.structuredContent?.error ?? {};
  check(
    '未知列名被拒并列出可用列',
    unknownError.code === 'TOOL_FAILED' && /not a known filter column/.test(String(unknownError.message)),
    JSON.stringify(unknownError),
  );

  const markFirst = await send('tools/call', { name: 'marks', arguments: { action: 'mark', row: 1 } });
  const markFirstContent = markFirst.result?.structuredContent ?? {};
  const markAgain = await send('tools/call', { name: 'marks', arguments: { action: 'mark', row: 1 } });
  const markAgainContent = markAgain.result?.structuredContent ?? {};
  check('首次标记 written 为 1', markFirstContent.written === 1, JSON.stringify(markFirstContent));
  check(
    '重复标记 written 为 0 且标记总数不变',
    markAgainContent.written === 0 && markAgainContent.markedCount === markFirstContent.markedCount,
    JSON.stringify(markAgainContent),
  );

  // ── 多文档会话（change mcp-multi-doc-session）──
  const listTool = (listed.result?.tools ?? []).find((tool) => tool.name === 'list');
  const closeTool = (listed.result?.tools ?? []).find((tool) => tool.name === 'close');
  check(
    'list 描述披露多档驻留、活跃标记与淘汰口径',
    /most recently opened document comes first/.test(listTool?.description ?? '') &&
      /"active": true/.test(listTool?.description ?? '') &&
      /maxResidentDocs/.test(listTool?.description ?? '') &&
      /evicted/.test(listTool?.description ?? ''),
  );
  check(
    'list 描述的无路径口径与实现一致（无驻留文档返回空数组而非错误）',
    /empty "docs" array/.test(listTool?.description ?? '') &&
      !/omitting "path" with no open document fails/.test(listTool?.description ?? ''),
  );
  const rgsearchTool = (listed.result?.tools ?? []).find((tool) => tool.name === 'rgsearch');
  check(
    'rgsearch 描述披露 before/after 上下文行用法',
    /Context lines: "before" and "after"/.test(rgsearchTool?.description ?? '') &&
      /no "context" parameter/.test(rgsearchTool?.description ?? ''),
  );
  await checkContextCapDisclosure(rgsearchTool);
  await checkExcludeCapability(rgsearchTool);
  check(
    'close 描述披露按标识关闭与活跃文档口径',
    /optional "doc"/.test(closeTool?.description ?? '') &&
      /active document/.test(closeTool?.description ?? ''),
  );
  check(
    'close 入参声明可选 doc',
    closeTool?.inputSchema?.properties?.doc?.type === 'string' &&
      !(closeTool?.inputSchema?.required ?? []).includes('doc'),
  );
  check(
    'list 出参每条声明 active',
    (function () {
      const item = listTool?.outputSchema?.anyOf?.find((branch) => branch.properties && !('error' in branch.properties))
        ?.properties?.docs?.items;
      return item?.properties?.active?.type === 'boolean';
    })(),
  );

  const openedSecond = await send('tools/call', { name: 'list', arguments: { path: secondPath } });
  const secondDocs = openedSecond.result?.structuredContent?.docs ?? [];
  check('打开第二份文档后两档并存', secondDocs.length === 2, `实际 ${secondDocs.length}`);
  check(
    '最近打开在前且活跃标记唯一',
    secondDocs[0]?.path === secondPath &&
      secondDocs[0]?.active === true &&
      secondDocs[1]?.active === false,
    JSON.stringify(secondDocs.map((doc) => [doc.path, doc.active])),
  );
  const firstDocId = secondDocs[1]?.docId;
  const secondDocId = secondDocs[0]?.docId;

  const rowsFirst = await send('tools/call', { name: 'rows', arguments: { doc: firstDocId, count: 1 } });
  const firstText = rowsFirst.result?.structuredContent?.rows?.[0]?.text ?? '';
  check(
    '按第一档标识取到第一份内容',
    rowsFirst.result?.isError !== true && !/only in second/.test(String(firstText)),
    String(firstText),
  );
  const rowsSecond = await send('tools/call', { name: 'rows', arguments: { doc: secondDocId, count: 1 } });
  const secondText = rowsSecond.result?.structuredContent?.rows?.[0]?.text ?? '';
  check(
    '按第二档标识取到第二份内容',
    rowsSecond.result?.isError !== true && /only in second/.test(String(secondText)),
    String(secondText),
  );

  const closed = await send('tools/call', { name: 'close', arguments: { doc: firstDocId } });
  check('按标识关闭第一档成功', closed.result?.structuredContent?.closed === true, JSON.stringify(closed.result ?? {}));
  const rowsClosed = await send('tools/call', { name: 'rows', arguments: { doc: firstDocId, count: 1 } });
  check(
    '被关闭标识返回 TOOL_DOC_NOT_FOUND',
    rowsClosed.result?.structuredContent?.error?.code === 'TOOL_DOC_NOT_FOUND',
    JSON.stringify(rowsClosed.result?.structuredContent ?? {}),
  );
  const rowsRemaining = await send('tools/call', { name: 'rows', arguments: { count: 1 } });
  check(
    '另一档继续可用（缺省作用于活跃文档）',
    rowsRemaining.result?.isError !== true &&
      /only in second/.test(String(rowsRemaining.result?.structuredContent?.rows?.[0]?.text ?? '')),
    JSON.stringify(rowsRemaining.result?.structuredContent ?? {}),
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
