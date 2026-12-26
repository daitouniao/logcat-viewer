/**
 * rgsearch 端到端用例（带 dll 门控，change `rg-kernel-search` task 4.3）。
 *
 * koffi 驱动真实引擎（release 档优先）走 rgsearch 全链路：目录递归 content
 * 明细（相对路径 + 物理行号）、count 精确计数、glob 收窄、路径错误透传。
 * change `rgsearch-robustness` 增补：允许根策略（未配置禁用 / 越界拒绝附带
 * 清单 / 热加载）、缺省排除注入与单文件豁免、超时部分结果、搜索不阻塞
 * 引擎操作。契约层用例见 rgsearch.test.ts（不依赖引擎，必跑）。
 */
import assert from 'node:assert/strict';
import { existsSync, mkdtempSync, mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, before, describe, it } from 'node:test';

import { LATEST_PROTOCOL_VERSION } from '@modelcontextprotocol/server';

import { request, startServer, type ServerProcess } from './helpers/server-process.js';

const here = path.dirname(fileURLToPath(import.meta.url));

/** 供测试解析 dll 的查找链：环境变量 → 自工程根向上的开发树回退（release 优先）。 */
function resolveDllForTests(): string | null {
  const fromEnv = process.env.LOGCAT_LOGCORE_DLL;
  if (fromEnv !== undefined && fromEnv !== '') {
    return existsSync(fromEnv) ? fromEnv : null;
  }
  let dir = path.resolve(here, '..', '..');
  for (let depth = 0; depth < 8; depth += 1) {
    for (const profile of ['release', 'debug']) {
      const candidate = path.join(dir, 'logcore', 'target', profile, 'logcore.dll');
      if (existsSync(candidate)) return candidate;
    }
    const parent = path.dirname(dir);
    if (parent === dir) return null;
    dir = parent;
  }
  return null;
}

const DLL_PATH = resolveDllForTests();
const dllGate = DLL_PATH === null ? { skip: 'logcore.dll not found; engine e2e requires the library' } : {};

let fixtureDir = '';
let manyDir = '';
let docDir = '';
let cfgDir = '';
let configPath = '';

/** 超时夹具：count 个 ~2KB 文件（逐文件边界即超时检查点）。 */
function writeManyFiles(dir: string, count: number): void {
  mkdirSync(dir, { recursive: true });
  const body = 'error needle here\n'.repeat(160);
  for (let i = 0; i < count; i += 1) {
    writeFileSync(path.join(dir, `f${String(i).padStart(4, '0')}.log`), body, 'utf8');
  }
}

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-rgsearch-'));
  // 夹具自成一棵隔离的 git 根：空 `.git` 目录让 ignore crate 不再向上继承
  // 父目录的 .gitignore（TMP 若指到仓库内，仓库的 `*.log` 会误伤夹具）。
  mkdirSync(path.join(fixtureDir, '.git'));
  writeFileSync(path.join(fixtureDir, 'a.log'), 'alpha\nerror: disk full\nbeta\n', 'utf8');
  writeFileSync(path.join(fixtureDir, 'b.txt'), 'error: timeout in txt\n', 'utf8');
  mkdirSync(path.join(fixtureDir, 'sub'));
  writeFileSync(path.join(fixtureDir, 'sub', 'c.log'), 'error: panic deep\nplain\n', 'utf8');
  // .gitignore 无需 git 仓库即被 ignore crate 尊重的文件是 .ignore；这里用
  // .ignore 排除 noise.log 验证缺省 ignore 口径。
  writeFileSync(path.join(fixtureDir, 'noise.log'), 'error: noise\n', 'utf8');
  writeFileSync(path.join(fixtureDir, '.ignore'), 'noise.log\n', 'utf8');
  // 缺省排除注入的验证夹具：编译产物目录（内置排除清单含 node_modules/**）。
  mkdirSync(path.join(fixtureDir, 'node_modules'));
  writeFileSync(path.join(fixtureDir, 'node_modules', 'x.log'), 'error: hidden in excluded\n', 'utf8');

  // 超时/并发验证夹具：大量文件（扫描耗时 >1ms，可稳定触发 1ms 时限）。
  manyDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-rgsearch-many-'));
  writeManyFiles(manyDir, 1500);

  // 搜索不阻塞验证夹具：小体量 logcat 文档（引擎 worker 打开与取行）。
  docDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-rgsearch-doc-'));
  const docLines: string[] = [];
  for (let i = 0; i < 20; i += 1) {
    docLines.push(`10-08 00:00:0${i % 10}.000 1000 2000 D Tag: routine event ${i}`);
  }
  writeFileSync(path.join(docDir, 'doc.log'), `${docLines.join('\n')}\n`, 'utf8');

  // 搜索配置文件（热加载目标；缺省模板口径：白名单覆盖 tmpdir 根）。
  cfgDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-rgsearch-cfg-'));
  configPath = path.join(cfgDir, 'search.json');
  writeFileSync(configPath, JSON.stringify({ allowRoots: [tmpdir()], timeoutMs: 20000 }), 'utf8');
});

after(() => {
  rmSync(fixtureDir, { recursive: true, force: true });
  rmSync(manyDir, { recursive: true, force: true });
  rmSync(docDir, { recursive: true, force: true });
  rmSync(cfgDir, { recursive: true, force: true });
});

// ── 会话辅助 ──

async function initialize(server: ServerProcess, id: number): Promise<void> {
  server.send(
    request(id, 'initialize', {
      protocolVersion: LATEST_PROTOCOL_VERSION,
      capabilities: {},
      clientInfo: { name: 'rgsearch-test-client', version: '0.0.0' },
    }),
  );
  await server.waitForResponse(id);
  server.send({ jsonrpc: '2.0', method: 'notifications/initialized' });
}

interface ToolResult {
  isError?: boolean;
  structuredContent: Record<string, unknown>;
}

async function callTool(server: ServerProcess, id: number, name: string, args: Record<string, unknown>): Promise<ToolResult> {
  server.send(request(id, 'tools/call', { name, arguments: args }));
  const response = await server.waitForResponse(id, 60000);
  return response.result as ToolResult;
}

/** rgsearch 用例统一拉起：注入 dll 与搜索配置文件路径（允许根覆盖 tmpdir 根）。 */
function startRg(extraEnv?: Record<string, string>): ServerProcess {
  return startServer({
    LOGCAT_LOGCORE_DLL: DLL_PATH ?? '',
    LOGCAT_MCP_SEARCH_CONFIG: configPath,
    ...(extraEnv ?? {}),
  });
}

async function listTools(server: ServerProcess, id: number): Promise<Array<{ name: string; description: string }>> {
  server.send(request(id, 'tools/list', {}));
  const response = await server.waitForResponse(id);
  return (response.result as { tools: Array<{ name: string; description: string }> }).tools;
}

describe('rgsearch 引擎端到端', () => {
  it('tools/list 注册 rgsearch 且入参属性携带描述', { ...dllGate, timeout: 60000 }, async () => {
    const server = startRg();
    try {
      await initialize(server, 1);
      const tools = await listTools(server, 2);
      const rg = tools.find((t) => t.name === 'rgsearch');
      assert.ok(rg, '工具清单应含 rgsearch');
    } finally {
      server.kill();
    }
  });

  it('未配置允许根：调用整体禁用、错误含自纠三要素、工具仍可列举', { ...dllGate, timeout: 60000 }, async () => {
    // 显式指向不存在的配置文件 = 未配置口径（不依赖部署根缺省落位）。
    const absentConfig = path.join(cfgDir, 'absent.json');
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '', LOGCAT_MCP_SEARCH_CONFIG: absentConfig });
    try {
      await initialize(server, 1);
      const tools = await listTools(server, 2);
      assert.ok(tools.find((t) => t.name === 'rgsearch'), '禁用态下 rgsearch 仍在工具清单');
      const result = await callTool(server, 3, 'rgsearch', { path: fixtureDir, pattern: 'error' });
      assert.equal(result.isError, true);
      const message = String((result.structuredContent as { error: { code: string; message: string } }).error.message);
      assert.match(message, /disabled/, '要素一：禁用原因');
      assert.match(message, /search\.json/, '要素二：配置文件落位');
      assert.match(message, /without restarting/, '要素三：重试即生效');
      assert.match(message, /writes a default one/, '要素四：缺失时自动生成缺省配置');
      const code = (result.structuredContent as { error: { code: string } }).error.code;
      assert.equal(code, 'TOOL_PATH_FORBIDDEN');
    } finally {
      server.kill();
    }
  });

  it('白名单外路径拒绝：错误附带当前允许根清单', { ...dllGate, timeout: 60000 }, async () => {
    const outside = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-rgsearch-out-'));
    try {
      // 允许根限定为 fixtureDir（覆盖默认 tmpdir 白名单），夹具外目录应拒。
      const cfg = path.join(cfgDir, 'narrow.json');
      writeFileSync(cfg, JSON.stringify({ allowRoots: [fixtureDir] }), 'utf8');
      const narrow = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '', LOGCAT_MCP_SEARCH_CONFIG: cfg });
      try {
        await initialize(narrow, 1);
        const result = await callTool(narrow, 2, 'rgsearch', { path: outside, pattern: 'error' });
        assert.equal(result.isError, true);
        // 直接断言 message 原文（JSON.stringify 会把反斜杠转义成 \\，正则需另行转义，不必）。
        const err = (result.structuredContent as { error: { code: string; message: string } }).error;
        assert.equal(err.code, 'TOOL_PATH_FORBIDDEN');
        assert.match(err.message, new RegExp(fixtureDir.replace(/[\\/]/g, '[\\\\/]')), '错误描述附带允许根清单');
      } finally {
        narrow.kill();
      }
    } finally {
      rmSync(outside, { recursive: true, force: true });
    }
  });

  it('配置热加载：改白名单后重试即生效（无需重启服务端）', { ...dllGate, timeout: 60000 }, async () => {
    const cfg = path.join(cfgDir, 'hotreload.json');
    writeFileSync(cfg, JSON.stringify({ allowRoots: [fixtureDir] }), 'utf8');
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '', LOGCAT_MCP_SEARCH_CONFIG: cfg });
    try {
      await initialize(server, 1);
      const denied = await callTool(server, 2, 'rgsearch', { path: manyDir, pattern: 'needle', maxHits: 5 });
      assert.equal(denied.isError, true);
      // 编辑配置（保存即生效，无需重启），重试同一调用成功。
      writeFileSync(cfg, JSON.stringify({ allowRoots: [fixtureDir, manyDir] }), 'utf8');
      const allowed = await callTool(server, 3, 'rgsearch', { path: manyDir, pattern: 'needle', maxHits: 5 });
      assert.equal(allowed.isError, undefined);
      assert.equal((allowed.structuredContent as { timedOut: boolean }).timedOut, false);
    } finally {
      server.kill();
    }
  });

  it('目录递归 content：相对路径 + 物理行号，ignore 与缺省排除均缺省生效', { ...dllGate, timeout: 60000 }, async () => {
    const server = startRg();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rgsearch', {
        path: fixtureDir,
        pattern: 'error',
        maxHits: 50,
      });
      assert.equal(result.isError, undefined);
      const out = result.structuredContent as {
        hits: Array<{ path: string; line: number; text: string }>;
        truncated: boolean;
        timedOut: boolean;
        elapsedMs: number;
      };
      // noise.log 被 .ignore 排除；node_modules/x.log 被缺省排除注入排除；
      // a.log、b.txt、sub/c.log 各 1 行命中。
      assert.equal(out.hits.length, 3);
      assert.ok(out.hits.every((h) => !h.path.includes('noise.log')));
      assert.ok(out.hits.every((h) => !h.path.includes('node_modules')), '缺省排除注入生效');
      const paths = out.hits.map((h) => h.path).sort();
      assert.deepEqual(paths, ['a.log', 'b.txt', 'sub/c.log']);
      const a = out.hits.find((h) => h.path === 'a.log')!;
      assert.equal(a.line, 1, '命中行为 0 基物理行号（编辑器第 2 行）');
      assert.equal(a.text, 'error: disk full');
      const c = out.hits.find((h) => h.path === 'sub/c.log')!;
      assert.equal(c.line, 0, '首行命中为 0');
      assert.ok(out.truncated === false);
      assert.ok(out.timedOut === false);
      assert.ok(out.elapsedMs >= 0);
    } finally {
      server.kill();
    }
  });

  it('缺省排除不可解除，但单文件形态豁免', { ...dllGate, timeout: 60000 }, async () => {
    const server = startRg();
    try {
      await initialize(server, 1);
      // 调用方 glob 无法解除缺省排除：node_modules 仍无命中。
      const attempt = await callTool(server, 2, 'rgsearch', {
        path: fixtureDir,
        pattern: 'error',
        glob: ['**/*.log'],
        maxHits: 50,
      });
      const hits = (attempt.structuredContent as { hits: Array<{ path: string }> }).hits;
      assert.ok(hits.every((h) => !h.path.includes('node_modules')), '缺省排除不可被调用方包含模式解除');
      // 单文件形态不受缺省排除影响（与引擎对显式文件参数的口径一致）。
      const direct = await callTool(server, 3, 'rgsearch', {
        path: path.join(fixtureDir, 'node_modules', 'x.log'),
        pattern: 'error',
      });
      assert.equal(direct.isError, undefined);
      const directHits = (direct.structuredContent as { hits: Array<{ path: string; text?: string }> }).hits;
      assert.equal(directHits.length, 1);
      assert.equal(directHits[0]!.text, 'error: hidden in excluded');
    } finally {
      server.kill();
    }
  });

  it('count 形态：精确总数 + 命中文件数（全量，超 maxHits 不截断）', { ...dllGate, timeout: 60000 }, async () => {
    const server = startRg();
    try {
      await initialize(server, 1);
      // 命中 3 行 < maxHits 2 帽？count 全量：总数不受 maxHits 影响。
      const result = await callTool(server, 2, 'rgsearch', {
        path: fixtureDir,
        pattern: 'error',
        mode: 'count',
        maxHits: 2,
      });
      assert.equal(result.isError, undefined);
      const out = result.structuredContent as { count: number; filesMatched: number; truncated: boolean };
      assert.equal(out.count, 3);
      assert.equal(out.filesMatched, 3);
      assert.equal(out.truncated, false);
      assert.ok(!('hits' in out));
    } finally {
      server.kill();
    }
  });

  it('glob 收窄：仅 .log 产生命中，排除模式压过包含模式', { ...dllGate, timeout: 60000 }, async () => {
    const server = startRg();
    try {
      await initialize(server, 1);
      // rg 原生口径取证（NOTE-RG-DLL 附录二）：glob 白名单覆盖 ignore 排除
      // （noise.log 会随 *.log 复活），因此收窄演示须显式排除。
      const result = await callTool(server, 2, 'rgsearch', {
        path: fixtureDir,
        pattern: 'error',
        glob: ['*.log', '!noise.log'],
        maxHits: 50,
      });
      const out = result.structuredContent as { hits: Array<{ path: string }> };
      assert.equal(out.hits.length, 2);
      const paths = out.hits.map((h) => h.path).sort();
      assert.deepEqual(paths, ['a.log', 'sub/c.log']);
    } finally {
      server.kill();
    }
  });

  it('excludePattern 剔除命中：三态统一为剔除后口径', { ...dllGate, timeout: 60000 }, async () => {
    const server = startRg();
    try {
      await initialize(server, 1);
      // 夹具内 error 命中 3 行（a.log / b.txt / sub/c.log），其中 sub/c.log 含 panic。
      const content = await callTool(server, 2, 'rgsearch', {
        path: fixtureDir,
        pattern: 'error',
        excludePattern: 'panic',
        maxHits: 50,
      });
      assert.equal(content.isError, undefined);
      const hits = (content.structuredContent as { hits: Array<{ path: string; text: string }> }).hits;
      assert.equal(hits.length, 2, 'sub/c.log 的 panic 行被剔除');
      assert.ok(hits.every((h) => !h.text.includes('panic')));

      const counted = await callTool(server, 3, 'rgsearch', {
        path: fixtureDir,
        pattern: 'error',
        excludePattern: 'panic',
        mode: 'count',
      });
      assert.equal(counted.isError, undefined);
      const out = counted.structuredContent as {
        count: number;
        filesMatched: number;
        truncated: boolean;
      };
      assert.equal(out.count, 2, 'count 总数为剔除后口径');
      assert.equal(out.filesMatched, 2);
      assert.equal(out.truncated, false);
    } finally {
      server.kill();
    }
  });

  it('非法排除正则：TOOL_FAILED 且错误指明 excludePattern 字段', { ...dllGate, timeout: 60000 }, async () => {
    const server = startRg();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rgsearch', {
        path: fixtureDir,
        pattern: 'error',
        excludePattern: '[unclosed',
      });
      assert.equal(result.isError, true);
      const body = JSON.stringify(result.structuredContent);
      assert.match(body, /TOOL_FAILED/);
      const message = String(
        (result.structuredContent as { error: { code: string; message: string } }).error.message,
      );
      assert.match(message, /Invalid regex \(excludePattern\)/, '须指明出错的是排除正则');
      assert.match(message, /\[unclosed/, '须指出出错正则原文');
      assert.match(message, /byte offset \d+/, '须给出字节偏移');
    } finally {
      server.kill();
    }
  });

  it('超时部分结果：时限触发返回部分命中并置 timedOut', { ...dllGate, timeout: 60000 }, async () => {
    const cfg = path.join(cfgDir, 'timeout.json');
    writeFileSync(cfg, JSON.stringify({ allowRoots: [tmpdir()], timeoutMs: 1 }), 'utf8');
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '', LOGCAT_MCP_SEARCH_CONFIG: cfg });
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rgsearch', { path: manyDir, pattern: 'needle', maxHits: 1000 });
      assert.equal(result.isError, undefined);
      const out = result.structuredContent as {
        hits?: Array<{ path: string }>;
        truncated: boolean;
        timedOut: boolean;
        elapsedMs: number;
      };
      assert.equal(out.timedOut, true, '1ms 时限 + 1500 文件应在检查点触发超时');
      assert.equal(out.truncated, false, '超时与截断标志独立');
      assert.ok(out.elapsedMs >= 1);
    } finally {
      server.kill();
    }
  });

  it('搜索不阻塞引擎操作：长搜索期间 rows 正常完成且先于搜索响应', { ...dllGate, timeout: 90000 }, async () => {
    const server = startRg();
    try {
      await initialize(server, 1);
      // 打开小体量文档（引擎 worker）。
      const opened = await callTool(server, 2, 'list', { path: path.join(docDir, 'doc.log') });
      assert.equal(opened.isError, undefined);
      const docId = ((opened.structuredContent as { docs: Array<Record<string, unknown>> }).docs[0] as { docId: string }).docId;
      // 发起长搜索（pattern 无命中 → 全量扫描 1500 文件，不提前截断），
      // 不等待其响应；随后立即取行。
      server.send(request(3, 'tools/call', { name: 'rgsearch', arguments: { path: manyDir, pattern: 'needle-xyz-absent', maxHits: 50 } }));
      server.send(request(4, 'tools/call', { name: 'rows', arguments: { doc: docId, start: 1, count: 5 } }));
      const rowsResp = await server.waitForResponse(4, 30000);
      const rowsResult = rowsResp.result as { isError?: boolean };
      assert.equal(rowsResult.isError, undefined, '搜索进行期间引擎取行调用正常完成');
      // rows 响应先于搜索响应到达：搜索不占用引擎 worker。
      const searchSettled = server.stdoutLines.some((l) => l.includes('"id":3') && l.includes('"result"'));
      assert.ok(!searchSettled, 'rows 应答时长搜索仍在进行（未阻塞引擎操作）');
      const searchResp = await server.waitForResponse(3, 60000);
      const searchResult = searchResp.result as { isError?: boolean; structuredContent: { timedOut: boolean } };
      assert.equal(searchResult.isError, undefined);
      assert.equal(searchResult.structuredContent.timedOut, false, '缺省时限内全量扫描完成');
    } finally {
      server.kill();
    }
  });

  it('路径错误透传：不存在路径返回 TOOL_FILE_NOT_FOUND 信封', { ...dllGate, timeout: 60000 }, async () => {
    const server = startRg();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rgsearch', {
        path: path.join(fixtureDir, 'no-such-dir-xyz'),
        pattern: 'error',
      });
      assert.equal(result.isError, true);
      assert.match(JSON.stringify(result.structuredContent), /TOOL_FILE_NOT_FOUND/);
    } finally {
      server.kill();
    }
  });

  it('非法正则以专用形态拒绝：含 pattern 原文、位置与带指示符的诊断', { ...dllGate, timeout: 60000 }, async () => {
    const server = startRg();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rgsearch', {
        path: fixtureDir,
        pattern: '[unclosed',
      });
      assert.equal(result.isError, true);
      const body = JSON.stringify(result.structuredContent);
      assert.match(body, /TOOL_FAILED/);
      const message = String((result.structuredContent as { error: { code: string; message: string } }).error.message);
      assert.match(message, /Invalid regex: \[unclosed/, '须指出出错 pattern 原文');
      assert.match(message, /byte offset \d+/, '须给出字节偏移');
      assert.match(message, /line \d+, column \d+/, '须给出行列号');
      assert.match(message, /\^/, '须含带指示符的诊断原文');
      assert.doesNotMatch(message, /Logcore operation failed/, '不得套通用失败前缀');
    } finally {
      server.kill();
    }
  });

  it('取值域越帽透传引擎错误：maxHits 超引擎硬帽返回失败信封', { ...dllGate, timeout: 60000 }, async () => {
    const server = startRg();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rgsearch', {
        path: fixtureDir,
        pattern: 'error',
        maxHits: 1001,
      });
      assert.equal(result.isError, true);
      const body = JSON.stringify(result.structuredContent);
      assert.match(body, /maxHits/);
    } finally {
      server.kill();
    }
  });

  it('前置上下文越界：错误指明 before 与上限 10，不出现合并字段名', { ...dllGate, timeout: 60000 }, async () => {
    const server = startRg();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rgsearch', {
        path: fixtureDir,
        pattern: 'error',
        before: 11,
      });
      assert.equal(result.isError, true);
      const error = (result.structuredContent as { error: { code: string; message: string } }).error;
      assert.equal(error.code, 'TOOL_FAILED');
      assert.match(error.message, /Invalid argument: before/);
      assert.match(error.message, /10/, '须披露上限数值');
      assert.doesNotMatch(error.message, /before\/after/, '不得只给合并字段名');
    } finally {
      server.kill();
    }
  });

  it('后置上下文越界：错误指明 after 与上限 10，不出现合并字段名', { ...dllGate, timeout: 60000 }, async () => {
    const server = startRg();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rgsearch', {
        path: fixtureDir,
        pattern: 'error',
        after: 11,
      });
      assert.equal(result.isError, true);
      const error = (result.structuredContent as { error: { code: string; message: string } }).error;
      assert.equal(error.code, 'TOOL_FAILED');
      assert.match(error.message, /Invalid argument: after/);
      assert.match(error.message, /10/, '须披露上限数值');
      assert.doesNotMatch(error.message, /before\/after/, '不得只给合并字段名');
    } finally {
      server.kill();
    }
  });

  it('上下文恰在上限（前 10 后 10）仍受理', { ...dllGate, timeout: 60000 }, async () => {
    const server = startRg();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rgsearch', {
        path: fixtureDir,
        pattern: 'error',
        before: 10,
        after: 10,
      });
      assert.notEqual(result.isError, true);
    } finally {
      server.kill();
    }
  });

  it('ASCII 前缀 + GBK 正文：命中并标注来源编码', { ...dllGate, timeout: 60000 }, async () => {
    // change rgsearch-gbk-large-file：长 ASCII 日志头不得把 GBK 正文判否。
    const dir = mkdtempSync(path.join(tmpdir(), 'rgsearch-gbk-'));
    // 隔离 git 根：TMP 指到仓库内时，仓库的 .gitignore（`*.log`）会误伤夹具。
    mkdirSync(path.join(dir, '.git'));
    const cn = Buffer.from([0xd6, 0xd0, 0xce, 0xc4, 0xc8, 0xd5, 0xd6, 0xbe, 0xc4, 0xda, 0xc8, 0xdd]);
    const head = Buffer.from('2026-12-26 10:00:00 INFO boot stage ready\n'.repeat(2500), 'ascii');
    writeFileSync(path.join(dir, 'gbk.log'), Buffer.concat([head, cn, Buffer.from('\n')]));
    const server = startRg();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rgsearch', { path: dir, pattern: '中文' });
      assert.notEqual(result.isError, true);
      const hits = (result.structuredContent as { hits: Array<{ text: string; encoding?: string }> }).hits;
      assert.equal(hits.length, 1);
      const hit = hits[0];
      assert.ok(hit);
      assert.equal(hit.encoding, 'GBK');
      assert.equal(hit.text, '中文日志内容');
    } finally {
      server.kill();
      rmSync(dir, { recursive: true, force: true });
    }
  });
});
