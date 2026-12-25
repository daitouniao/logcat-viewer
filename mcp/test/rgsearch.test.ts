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

describe('rgsearch 描述与标题断言', () => {
  it('标题定位 ripgrep 引擎通用检索', () => {
    assert.match(rgsearchToolTitle, /ripgrep/i);
  });

  it('描述声明引擎正则语法口径', () => {
    assert.match(rgsearchToolDescription, /Rust regex syntax/);
  });

  it('描述声明 0 基物理行号与原始行文本、不经日志解析、不映射到文档行', () => {
    assert.match(rgsearchToolDescription, /RAW line content/);
    assert.match(rgsearchToolDescription, /0-based PHYSICAL line numbers/);
    assert.match(rgsearchToolDescription, /never re-mapped to parsed/);
    assert.match(rgsearchToolDescription, /no log parsing/);
    assert.match(rgsearchToolDescription, /same .*numbering the log tools use/);
  });

  it('描述声明独立于驻留文档', () => {
    assert.match(rgsearchToolDescription, /independent of any open document/);
    assert.match(rgsearchToolDescription, /no "doc" routing/);
  });

  it('描述声明 rg 遍历口径：ignore/hidden 缺省、二进制跳过、编码转码', () => {
    assert.match(rgsearchToolDescription, /ignore rules \(\.gitignore \/ \.ignore \/ \.rgignore\)/);
    assert.match(rgsearchToolDescription, /hidden files are skipped by default/);
    assert.match(rgsearchToolDescription, /binary files \(NUL bytes\) are silently skipped/);
    assert.match(rgsearchToolDescription, /UTF-16 files are transcoded via BOM detection/);
    assert.match(rgsearchToolDescription, /replacement characters/);
  });

  it('描述声明相对路径与分隔符口径', () => {
    assert.match(rgsearchToolDescription, /relative to the search root/);
    assert.match(rgsearchToolDescription, /"\/" separators/);
  });

  it('描述声明 case 三模式与缺省 sensitive', () => {
    assert.match(rgsearchToolDescription, /"sensitive" \(default, rg default\)/);
    assert.match(rgsearchToolDescription, /"smart"/);
  });

  it('描述声明 maxHits 缺省 100 与引擎硬帽取值域职责', () => {
    assert.match(rgsearchToolDescription, /defaults to 100/);
    assert.match(rgsearchToolDescription, /hard cap is 1000/);
    assert.match(rgsearchToolDescription, /rejected by the engine/);
    assert.match(rgsearchToolDescription, /validates argument shape only/);
  });

  it('描述声明三态语义与截断口径', () => {
    assert.match(rgsearchToolDescription, /"count" returns the exact total hit count/);
    assert.match(rgsearchToolDescription, /"files" returns a distribution/);
    assert.match(rgsearchToolDescription, /never truncated/);
    assert.match(rgsearchToolDescription, /hits returned equal the cap/);
  });

  it('描述声明大结果工作流：先 count 摸规模 → files 看分布 → glob 收窄 → offset 分页', () => {
    assert.match(rgsearchToolDescription, /LARGE RESULT WORKFLOW/);
    assert.match(rgsearchToolDescription, /mode "count" to learn the scale/);
    assert.match(rgsearchToolDescription, /mode "files" to see which files/);
    assert.match(rgsearchToolDescription, /narrow with "glob"/);
    assert.match(rgsearchToolDescription, /page the details with "offset"/);
  });

  it('描述声明 glob 的 rg 原生口径与单文件豁免', () => {
    assert.match(rgsearchToolDescription, /rg -g semantics/);
    assert.match(rgsearchToolDescription, /"!" exclusion taking precedence/);
    assert.match(rgsearchToolDescription, /default exclusions never apply to an explicit single-file path/);
  });

  it('描述声明白名单 glob 覆盖 ignore 逻辑与模式顺序靠后优先', () => {
    assert.match(rgsearchToolDescription, /overrides any other ignore logic/);
    assert.match(rgsearchToolDescription, /This always overrides any other ignore logic/);
    assert.match(rgsearchToolDescription, /even when they are hidden or excluded by \.gitignore\/\.ignore/);
    assert.match(rgsearchToolDescription, /"hidden"\/"noIgnore" switches do not apply to them/);
    assert.match(rgsearchToolDescription, /when several patterns match one file the LAST one wins/);
    assert.match(rgsearchToolDescription, /put the exclusion after the inclusion/);
    assert.match(rgsearchToolDescription, /\["\*\.txt", "!\.hidden\.txt"\]/);
  });

  it('参数描述声明白名单 glob 覆盖口径与顺序语义', () => {
    const globParam = rgsearchInputSchema.shape.glob;
    assert.ok(globParam);
    const described = globParam.description ?? '';
    assert.match(described, /overrides any other ignore logic/);
    assert.match(described, /the "hidden"\/"noIgnore" switches then have no effect on them/);
    assert.match(described, /the LAST one wins/);
    assert.match(described, /To narrow without widening, put the exclusion AFTER the inclusion/);
  });

  it('描述声明多行匹配与确定性遍历序', () => {
    assert.match(rgsearchToolDescription, /like rg --multiline/);
    assert.match(rgsearchToolDescription, /traversed in sorted order/);
    assert.match(rgsearchToolDescription, /"offset" paging is stable/);
  });

  it('描述声明错误通道：路径错误与引擎权威', () => {
    assert.match(rgsearchToolDescription, /TOOL_FILE_NOT_FOUND/);
    assert.match(rgsearchToolDescription, /TOOL_FILE_UNREADABLE/);
  });

  it('描述声明允许根策略：白名单约束、未配置禁用、越界反馈与热加载', () => {
    assert.match(rgsearchToolDescription, /ACCESS CONTROL/);
    assert.match(rgsearchToolDescription, /allow-roots/);
    assert.match(rgsearchToolDescription, /"allowRoots" in the search config file "search\.json" at the server deployment root/);
    assert.match(rgsearchToolDescription, /entirely disabled and every call fails with TOOL_PATH_FORBIDDEN/);
    assert.match(rgsearchToolDescription, /the error message explains how to configure it/);
    assert.match(rgsearchToolDescription, /denied call lists the current allow-roots/);
    assert.match(rgsearchToolDescription, /take effect on the next call \(no server restart needed\)/);
    assert.match(
      rgsearchToolDescription,
      /When that file is missing the server writes it with built-in defaults/,
      '描述点明缺失时自动生成配置（rgsearch-config-bootstrap）',
    );
  });

  it('描述声明超时部分结果：软上限、timedOut 与截断独立、部分计数不精确', () => {
    assert.match(rgsearchToolDescription, /TIME BOUND/);
    assert.match(rgsearchToolDescription, /default 20000 ms, soft cap at checkpoint granularity/);
    assert.match(rgsearchToolDescription, /"timedOut": true/);
    assert.match(rgsearchToolDescription, /independent of "truncated", which only reflects the maxHits cap/);
    assert.match(rgsearchToolDescription, /partial counts and distributions in that case are not exact/);
  });

  it('描述声明缺省排除注入：不可解除与单文件豁免、逃生口', () => {
    assert.match(rgsearchToolDescription, /merges its configured default exclusion globs/);
    assert.match(rgsearchToolDescription, /cannot be un-excluded by caller globs/);
    assert.match(rgsearchToolDescription, /pass the directory itself as "path"/);
    assert.match(rgsearchToolDescription, /default exclusions never apply to an explicit single-file path/);
  });

  it('描述声明 GBK 优先编码探测与命中编码标注', () => {
    assert.match(rgsearchToolDescription, /GBK-first heuristic/);
    assert.match(rgsearchToolDescription, /detected-encoding hits carry an "encoding" label/);
    assert.match(rgsearchToolDescription, /undetectable files keep the lossy fallback/);
  });

  it('path 入参描述声明允许根约束与禁用行为', () => {
    const pathDesc = rgsearchInputSchema.shape.path.description ?? '';
    assert.match(pathDesc, /allow-roots/);
    assert.match(pathDesc, /TOOL_PATH_FORBIDDEN/);
    assert.match(pathDesc, /lists the current allow-roots/);
  });
});
