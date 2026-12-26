/**
 * rgsearch 工具契约测试（change `rg-kernel-search`，不依赖引擎，必跑）。
 *
 * 覆盖：参数面形状（strict 拒绝未声明键、本地校验限于形状与类型）、
 * 输出模式三态形状、描述文案断言（spec mcp/file-search：正则口径、
 * 物理行号定位、rg 遍历口径、case 三模式缺省、maxHits 缺省与引擎硬帽、
 * 取值域校验职责、大结果工作流）。引擎链路用例见 rgsearch.e2e.test.ts。
 */
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import {
  rgsearchInputSchema,
  rgsearchOutputSchema,
  rgsearchToolDescription,
  rgsearchToolTitle,
} from '../src/tools/rgsearch.js';

describe('rgsearch 参数面', () => {
  it('最小入参（path + pattern）通过校验', () => {
    const parsed = rgsearchInputSchema.safeParse({ path: 'D:/logs', pattern: 'error' });
    assert.equal(parsed.success, true);
  });

  it('严格模式拒绝未声明键', () => {
    const parsed = rgsearchInputSchema.safeParse({
      path: 'D:/logs',
      pattern: 'error',
      doc: 'unrelated',
    });
    assert.equal(parsed.success, false, '未声明键必须拒绝');
  });

  it('本地校验限于形状与类型：空 path / 空 pattern / 负 offset / 非法枚举拒绝', () => {
    const cases: Array<Record<string, unknown>> = [
      { path: '', pattern: 'x' },
      { path: 'D:/logs', pattern: '' },
      { path: 'D:/logs', pattern: 'x', offset: -1 },
      { path: 'D:/logs', pattern: 'x', mode: 'everything' },
      { path: 'D:/logs', pattern: 'x', case: 'NoCase' },
      { path: 'D:/logs', pattern: 'x', maxHits: 0 },
      { path: 'D:/logs', pattern: 'x', before: -2 },
    ];
    for (const args of cases) {
      assert.equal(rgsearchInputSchema.safeParse(args).success, false, JSON.stringify(args));
    }
  });

  it('取值域越帽不在本地拒绝：maxHits 1001 / offset 10^6+1 形状合法', () => {
    // 校验职责划分（spec）：取值域硬帽由引擎权威判定并透传，服务端不预判。
    assert.equal(
      rgsearchInputSchema.safeParse({ path: 'D:/logs', pattern: 'x', maxHits: 1001 }).success,
      true,
    );
    assert.equal(
      rgsearchInputSchema.safeParse({ path: 'D:/logs', pattern: 'x', offset: 1_000_001 }).success,
      true,
    );
  });
});

describe('rgsearch 输出模式', () => {
  it('content 形态：hits（含上下文与可选编码标注）+ truncated + timedOut + elapsedMs', () => {
    const parsed = rgsearchOutputSchema.safeParse({
      hits: [
        {
          path: 'sub/a.log',
          line: 3,
          text: 'error: disk full',
          encoding: 'GBK',
          context: [{ line: 2, text: 'pre' }],
        },
      ],
      truncated: false,
      timedOut: false,
      elapsedMs: 12,
    });
    assert.equal(parsed.success, true);
    // 缺 encoding 的命中同样合法（未探测转码不带标注）。
    const bare = rgsearchOutputSchema.safeParse({
      hits: [{ path: 'a.log', line: 1, text: 'x' }],
      truncated: false,
      timedOut: false,
      elapsedMs: 1,
    });
    assert.equal(bare.success, true);
  });

  it('timedOut 为必填布尔：超时部分结果与截断标志并存', () => {
    const missing = rgsearchOutputSchema.safeParse({ truncated: false, elapsedMs: 1 });
    assert.equal(missing.success, false, 'timedOut 恒在（形状契约）');
    const timeout = rgsearchOutputSchema.safeParse({
      hits: [],
      truncated: false,
      timedOut: true,
      elapsedMs: 25,
    });
    assert.equal(timeout.success, true);
  });

  it('count 形态：count + filesMatched', () => {
    const parsed = rgsearchOutputSchema.safeParse({
      count: 5000,
      filesMatched: 40,
      truncated: false,
      timedOut: false,
      elapsedMs: 300,
    });
    assert.equal(parsed.success, true);
  });

  it('files 形态：files 分布列表', () => {
    const parsed = rgsearchOutputSchema.safeParse({
      files: [{ path: 'a.log', count: 5 }],
      truncated: false,
      timedOut: false,
      elapsedMs: 3,
    });
    assert.equal(parsed.success, true);
  });
});

/**
 * 情报点清单断言（change rgsearch-description-compact）。
 *
 * 断言对象是「工具描述 + 全部参数描述」的拼接文本：同一条情报只需在任一处出现，
 * 与「双层去重」的归属约定一致。清单来源 = 该 change design.md 的情报点表。
 */
const INTELLIGENCE_POINTS: Array<[string, RegExp]> = [
  ['ripgrep 引擎与递归多文件搜索', /ripgrep engine \(grep-regex \/ grep-searcher\)/],
  ['独立于驻留文档、无 doc 路由', /independent of any open document[\s\S]*no "doc" routing/],
  ['可作为仅检索实例的唯一数据工具', /search-only server instance[\s\S]*log tools are then not registered/],
  ['两实例参数/结果/错误一致', /arguments, results and errors are identical/],
  ['原始行文本与 0 基物理行号', /RAW line content[\s\S]*0-based PHYSICAL line numbers/],
  ['不经日志解析、不映射文档行', /never re-mapped to parsed[\s\S]*no log parsing/],
  ['与日志工具同口径行号', /numbering the log tools use/],
  ['三态模式语义', /"count" exact total hits[\s\S]*ignores maxHits[\s\S]*per-file (counts|hit counts)/],
  ['case 三模式与缺省 sensitive', /"sensitive" \(default, rg default\)[\s\S]*"smart"/],
  ['maxHits 缺省与硬帽、取值域职责', /defaults to 100[\s\S]*hard cap (is )?1000[\s\S]*validates argument shape only/],
  ['上下文上限 10 与两侧独立', /capped at 10[\s\S]*independently/],
  ['上下文是行数非行号区间', /not a line-number range/],
  ['无 context 参数、从未命中回读', /no "context" parameter[\s\S]*read them back from each hit's "context" array/],
  ['上下文不计 maxHits、count/files 忽略', /never counts toward "maxHits"[\s\S]*ignored in "count"\/"files" modes/],
  ['上下文带自身行号与原文、边界收缩', /(own line number and raw text)[\s\S]*(file boundary|clamped)/],
  ['glob 为 rg -g 语义、! 排除', /rg -g semantics[\s\S]*"!"|prefix "!"/],
  ['白名单 glob 覆盖其他 ignore 逻辑', /overrides any other ignore logic[\s\S]*(hidden|noIgnore)/],
  ['多模式命中后者优先、排除放后面', /LAST one wins[\s\S]*exclusion AFTER the inclusion/],
  ['缺省排除不可解除与逃生口', /cannot be un-excluded by caller globs[\s\S]*pass the directory itself as "path"/],
  ['显式单文件不受 glob 影响', /Ignored when "path" is a single file/],
  ['ignore 规则与隐藏项缺省', /ignore rules \(\.gitignore \/ \.ignore \/ \.rgignore\)[\s\S]*hidden files are skipped by default/],
  ['隐藏/无视 ignore 开关', /"noIgnore" \/ "hidden"/],
  ['二进制静默跳过', /binary files \(NUL bytes\) are silently skipped/],
  ['UTF-16 BOM 转码与 GBK 优先探测', /UTF-16 files are transcoded via BOM detection[\s\S]*GBK-first heuristic/],
  ['编码标注与无损降级', /"encoding" label[\s\S]*lossy fallback[\s\S]*replacement characters/],
  ['GBK 探测体积上限披露', /256 MB size limit[\s\S]*without an encoding label/],
  ['结果路径相对搜索根、/ 分隔', /relative to the search root[\s\S]*"\/" separators/],
  ['超时默认值与软帽', /default 20000 ms, soft cap at checkpoint granularity/],
  ['timedOut 与 truncated 独立、部分结果不精确', /"timedOut": true[\s\S]*independent of "truncated"[\s\S]*(not exact|are not exact)/],
  ['截断标志与命中数等于帽、count 不截断', /"truncated": true[\s\S]*hits returned equal the cap[\s\S]*never truncated/],
  ['路径错误码分类', /TOOL_FILE_NOT_FOUND[\s\S]*TOOL_FILE_UNREADABLE/],
  ['允许根位置、禁用与拒绝回显', /allowRoots[\s\S]*search\.json[\s\S]*TOOL_PATH_FORBIDDEN[\s\S]*lists the current allow-roots/],
  ['缺配置写默认、配置下次调用生效', /built-in defaults[\s\S]*take effect on the next call/],
  ['确定性遍历序与分页稳定', /traversed in sorted order[\s\S]*paging is stable/],
  ['multiline 报起始行与完整块', /start line and the full matched block/],
  ['multiline 类比 rg --multiline', /like rg --multiline/],
  ['大结果工作流 count→files→glob→offset', /LARGE RESULT WORKFLOW[\s\S]*"count" for the scale[\s\S]*"files" for which files[\s\S]*"glob"[\s\S]*"offset" \+ "maxHits"/],
  ['正则语法错误专用形态', /Rust regex[\s\S]*byte offset[\s\S]*line\/column[\s\S]*caret/],
  ['offset 语义与仅 content 生效', /Skip the first N hits[\s\S]*"content" mode only/],
  ['glob 单条示例（排除在包含之后）', /\["\*\.txt", "!\.hidden\.txt"\]/],
  ['排除三态统一（剔除后口径）', /applies to all three modes[\s\S]*post-exclusion/],
  ['排除项不占 offset 与 maxHits', /takes no "offset" slot and no "maxHits" room/],
  ['排除共用 case、多行按整块判定', /Shares the "case" switch[\s\S]*whole matched block is tested/],
  ['非法排除正则归属字段', /invalid exclusion pattern[\s\S]*TOOL_FAILED[\s\S]*naming this field/],
];

/** 描述体积上限（change rgsearch-description-compact D5：实测 + 余量；excludePattern 披露后 4100 / 6900）。 */
const TOOL_DESC_LIMIT = 4100;
const PARAM_DESC_LIMIT = 800;
const TOTAL_DESC_LIMIT = 6900;

describe('rgsearch 描述与标题断言', () => {
  const paramDescriptions = Object.entries(rgsearchInputSchema.shape).map(
    ([name, schema]) => [name, (schema as { description?: string }).description ?? ''] as const,
  );
  const allDescriptions = [rgsearchToolDescription, ...paramDescriptions.map(([, text]) => text)].join('\n');

  it('标题定位 ripgrep 引擎通用检索', () => {
    assert.match(rgsearchToolTitle, /ripgrep/i);
  });

  it('情报点全部覆盖（工具描述 + 参数描述合并检查）', () => {
    const missing = INTELLIGENCE_POINTS.filter(([, pattern]) => !pattern.test(allDescriptions)).map(
      ([label]) => label,
    );
    assert.deepEqual(missing, [], `以下情报点未被任何描述覆盖：${missing.join('；')}`);
  });

  it('三条硬约束留在工具描述内（只读工具描述也不丢）', () => {
    assert.match(rgsearchToolDescription, /capped at 10 lines independently/);
    assert.match(rgsearchToolDescription, /not a line-number range/);
    assert.match(rgsearchToolDescription, /no "context" parameter/);
    assert.match(rgsearchToolDescription, /defaults to 100/);
    assert.match(rgsearchToolDescription, /hard cap 1000/);
  });

  it('path 入参描述声明允许根约束与禁用行为', () => {
    const pathDesc = rgsearchInputSchema.shape.path.description ?? '';
    assert.match(pathDesc, /allow-roots/);
    assert.match(pathDesc, /TOOL_PATH_FORBIDDEN/);
    assert.match(pathDesc, /lists the current allow-roots/);
  });

  it('描述体积在上限内（工具/单参数/合计）', () => {
    assert.ok(
      rgsearchToolDescription.length <= TOOL_DESC_LIMIT,
      `工具描述 ${rgsearchToolDescription.length} 字符，超过上限 ${TOOL_DESC_LIMIT}`,
    );
    for (const [name, text] of paramDescriptions) {
      assert.ok(text.length <= PARAM_DESC_LIMIT, `参数 ${name} 描述 ${text.length} 字符，超过上限 ${PARAM_DESC_LIMIT}`);
    }
    const total = rgsearchToolDescription.length + paramDescriptions.reduce((sum, [, t]) => sum + t.length, 0);
    assert.ok(total <= TOTAL_DESC_LIMIT, `描述合计 ${total} 字符，超过上限 ${TOTAL_DESC_LIMIT}`);
  });

  it('参数面不因描述压缩而变（参数名、类型、必填性）', () => {
    assert.deepEqual(Object.keys(rgsearchInputSchema.shape).sort(), [
      'after',
      'before',
      'case',
      'excludePattern',
      'glob',
      'hidden',
      'maxHits',
      'mode',
      'multiline',
      'noIgnore',
      'offset',
      'path',
      'pattern',
    ]);
    assert.deepEqual(
      rgsearchInputSchema.safeParse({ path: 'D:/logs', pattern: 'x' }).success,
      true,
      'path + pattern 仍是最小合法入参',
    );
  });
});
