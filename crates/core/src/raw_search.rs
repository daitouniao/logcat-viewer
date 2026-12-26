//! 通用行级正则搜索（ripgrep 内核，change rg-kernel-search）。
//!
//! spec 契约（logcore/raw-search）：以任意路径（单文件或目录）为输入，目录按
//! ripgrep 原始遍历口径递归（ignore 规则 / 隐藏项各带开关），命中为
//! 「相对路径 + 1 基物理行号 + 原始行文本」映射；结果三态（content / count / files）、
//! offset 分页、glob 过滤（rg `-g` 同源 Override）、大小写三模式、多行匹配、
//! 上限截断与上下文行、超时部分结果（change rgsearch-robustness）、
//! 非 BOM 非 UTF-8 文本的 GBK 探测转码。与已打开文档零耦合（无句柄、只读）。

use std::collections::HashMap;
use std::fs;
use std::io;
use std::io::Read;
use std::path::{Path, PathBuf};
use std::time::Instant;

use grep_regex::RegexMatcherBuilder;
use grep_searcher::{BinaryDetection, Searcher, SearcherBuilder, Sink, SinkContext, SinkContextKind, SinkMatch};
use ignore::overrides::OverrideBuilder;
use ignore::WalkBuilder;
use serde::{Deserialize, Serialize};
use serde_json::Value;

use crate::error::{self, CoreError, CoreResult};

/// 命中硬帽（跨文件累计，拒绝式，design D7/D11）。
pub const MAX_HITS_CAP: u64 = 1000;
/// 上下文行硬帽（before / after 各自拒绝式）。
pub const MAX_CONTEXT_CAP: usize = 10;
/// offset 宽松上限（防误传超大值引发长时间空扫描，design D7）。
pub const MAX_OFFSET_CAP: u64 = 1_000_000;
/// 编码探测读取的文件头部字节数（design D2：头部启发式，控制探测开销）。
const ENCODING_PROBE_BYTES: usize = 64 * 1024;

/// 结果形态三态（spec「结果形态三态」）。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Mode {
    /// 命中明细（缺省）。
    Content,
    /// 精确命中总数 + 命中文件数（全量扫描，上限不适用）。
    Count,
    /// 命中文件分布（路径 → 各文件命中数，按遍历产出顺序）。
    Files,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum CaseMode {
    /// 敏感（缺省，rg 原始口径）。
    Sensitive,
    /// 不敏感。
    Insensitive,
    /// 智能（模式全小写 → 不敏感，含大写 → 敏感；引擎内置口径）。
    Smart,
}

/// 引擎入参（cabi 以 JSON 下发，camelCase；design D3）。
#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RawSearchParams {
    /// 起始路径：文件或目录。
    pub path: String,
    /// Rust 正则语法（引擎正则语法口径）。
    pub pattern: String,
    /// 结果形态：content（缺省）/ count / files。
    pub mode: Option<String>,
    /// 分页跳过（全局命中序跨文件累计，仅明细形态生效）。
    pub offset: Option<u64>,
    /// glob 模式列表（rg `-g` 口径：相对路径匹配，`!` 排除优先）。
    pub glob: Option<Vec<String>>,
    /// 大小写模式：sensitive（缺省）/ insensitive / smart。
    pub case: Option<String>,
    /// 结果上限（缺省硬帽 1000；content 限命中条数、files 限文件数、count 不适用）。
    pub max_hits: Option<u64>,
    /// 前置上下文行数（缺省 0；count / files 形态忽略）。
    pub before: Option<usize>,
    /// 后置上下文行数（缺省 0；count / files 形态忽略）。
    pub after: Option<usize>,
    /// 多行匹配（缺省否）。
    #[serde(default)]
    pub multiline: bool,
    /// 搜索隐藏文件与隐藏目录（缺省跳过，rg 原始口径）。
    #[serde(default)]
    pub hidden: bool,
    /// 无视 ignore 规则（缺省尊重，rg 原始口径）。
    #[serde(default)]
    pub no_ignore: bool,
    /// 超时时限（毫秒，必须为正整数；缺省不限时，change rgsearch-robustness）。
    pub timeout_ms: Option<i64>,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RawContextLine {
    pub line: u64,
    pub text: String,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RawHit {
    pub path: String,
    pub line: u64,
    pub text: String,
    /// 命中来源编码（仅编码探测转码的文件携带，change rgsearch-robustness）。
    #[serde(skip_serializing_if = "Option::is_none")]
    pub encoding: Option<String>,
    #[serde(skip_serializing_if = "Vec::is_empty")]
    pub context: Vec<RawContextLine>,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RawFileCount {
    pub path: String,
    pub count: u64,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RawSearchOutput {
    /// content 形态：命中列表。
    #[serde(skip_serializing_if = "Option::is_none")]
    pub hits: Option<Vec<RawHit>>,
    /// count 形态：精确命中总数（全量扫描；超时置位时为部分值）。
    #[serde(skip_serializing_if = "Option::is_none")]
    pub count: Option<u64>,
    /// count 形态：命中文件数。
    #[serde(skip_serializing_if = "Option::is_none")]
    pub files_matched: Option<u64>,
    /// files 形态：命中文件分布（按遍历产出顺序；超时置位时为部分分布）。
    #[serde(skip_serializing_if = "Option::is_none")]
    pub files: Option<Vec<RawFileCount>>,
    pub truncated: bool,
    /// 超时标志：时限触发、结果为已收集的部分结果（与截断标志独立）。
    pub timed_out: bool,
    pub elapsed_ms: u64,
}

impl RawSearchOutput {
    fn new() -> Self {
        Self {
            hits: None,
            count: None,
            files_matched: None,
            files: None,
            truncated: false,
            timed_out: false,
            elapsed_ms: 0,
        }
    }
}

fn invalid_arg(field: &'static str, reason: &str) -> CoreError {
    CoreError::new(error::INVALID_ARG)
        .with("field", Value::from(field))
        .with("reason", Value::from(reason))
}

fn parse_mode(mode: Option<&str>) -> CoreResult<Mode> {
    match mode {
        None => Ok(Mode::Content),
        Some("content") => Ok(Mode::Content),
        Some("count") => Ok(Mode::Count),
        Some("files") => Ok(Mode::Files),
        Some(other) => Err(invalid_arg("mode", other)),
    }
}

fn parse_case(case: Option<&str>) -> CoreResult<CaseMode> {
    match case {
        None => Ok(CaseMode::Sensitive),
        Some("sensitive") => Ok(CaseMode::Sensitive),
        Some("insensitive") => Ok(CaseMode::Insensitive),
        Some("smart") => Ok(CaseMode::Smart),
        Some(other) => Err(invalid_arg("case", other)),
    }
}

/// 大小写三模式 → matcher 构造（design D4）：引擎内置 `case_smart` 承担智能口径。
fn build_matcher(pattern: &str, case: CaseMode, multiline: bool) -> CoreResult<grep_regex::RegexMatcher> {
    let mut builder = RegexMatcherBuilder::new();
    builder.multi_line(multiline);
    match case {
        CaseMode::Sensitive => {
            builder.case_insensitive(false);
        }
        CaseMode::Insensitive => {
            builder.case_insensitive(true);
        }
        CaseMode::Smart => {
            builder.case_smart(true);
        }
    }
    builder.build(pattern).map_err(|_| {
        // 判定权威仍是 grep-regex（接受集不变）；`reason` 恒为语义枚举，
        // 诊断由 regex-syntax 以提交原文为基准重算，作为附注键成组附带。
        let error = CoreError::new(error::REGEX_INVALID).with("reason", Value::from("syntax"));
        error::with_regex_diagnostic(error, pattern)
    })
}

/// searcher 构造（design D6）：行号 + 二进制 quit + 多行直通；上下文仅明细形态携带。
/// （grep-searcher 的转码选项仅支持 UTF-8/UTF-16 族；GBK 探测命中走
/// 「整读 + encoding_rs 解码 + search_slice」路径，见 probe_is_gbk 注释。）
fn build_searcher(mode: Mode, before: usize, after: usize, multiline: bool) -> Searcher {
    let mut builder = SearcherBuilder::new();
    builder.line_number(true).binary_detection(BinaryDetection::quit(0)).multi_line(multiline);
    if mode == Mode::Content {
        builder.before_context(before).after_context(after);
    }
    builder.build()
}

/// 非 BOM 非 UTF-8 文本的 GBK 探测（design D2：确定性启发式，零新增依赖）。
///
/// 读文件头部（至多 64KB）：命中 BOM（UTF-8 / UTF-16）、头部含 NUL（疑似二进制，
/// 交由 searcher 的二进制 quit 口径处理）、文件超过探测上限、或头部整体为合法
/// UTF-8 → 否；头部可被 GBK 严格解码（无错误）且含 CJK 字符 → 是。头部边界
/// 截断多字节序列按解码失败处理回落原始口径，不影响正确性。
///
/// 探测命中的文件由调用方整读后以 GBK 解码为 UTF-8 再行搜索（grep-searcher
/// 原生转码不支持 GBK），解码遇错（超出头部的非 GBK 序列）时回落原始字节
/// lossy 口径且不携带编码标注。
const ENCODING_PROBE_FILE_LIMIT: u64 = 256 * 1024 * 1024;
fn probe_is_gbk(path: &Path) -> bool {
    let Ok(meta) = fs::metadata(path) else {
        return false;
    };
    if meta.len() > ENCODING_PROBE_FILE_LIMIT {
        return false;
    }
    let Ok(mut file) = fs::File::open(path) else {
        return false;
    };
    let mut head = [0u8; ENCODING_PROBE_BYTES];
    let mut filled = 0usize;
    while filled < head.len() {
        match file.read(&mut head[filled..]) {
            Ok(0) => break,
            Ok(n) => filled += n,
            Err(_) => return false,
        }
    }
    let head = &head[..filled];
    if head.starts_with(&[0xEF, 0xBB, 0xBF])
        || head.starts_with(&[0xFF, 0xFE])
        || head.starts_with(&[0xFE, 0xFF])
        || head.contains(&0)
    {
        return false;
    }
    if std::str::from_utf8(head).is_ok() {
        return false;
    }
    let (text, _, had_errors) = encoding_rs::GBK.decode(head);
    if had_errors {
        return false;
    }
    text.chars().any(|c| {
        ('\u{4E00}'..='\u{9FFF}').contains(&c)      // CJK 统一表意
            || ('\u{3000}'..='\u{303F}').contains(&c) // CJK 标点
            || ('\u{FF00}'..='\u{FFEF}').contains(&c) // 全角形式
    })
}

/// GBK 探测命中文件的搜索输入：整读 + GBK 解码为 UTF-8（行结构不变，GBK 尾
/// 字节域不含 0x0A/0x0D，无虚假换行）。解码遇错回落 None（调用方按原始字节
/// lossy 口径搜索，不带编码标注）。
fn gbk_transcoded(path: &Path) -> Option<Vec<u8>> {
    let raw = fs::read(path).ok()?;
    let (text, _, had_errors) = encoding_rs::GBK.decode(&raw);
    if had_errors {
        return None;
    }
    Some(text.into_owned().into_bytes())
}

/// 相对路径呈现：相对起始路径 + 分隔符统一 `/`（spec「结果形状与文件行号映射」）。
fn rel_path(root: &Path, path: &Path) -> String {
    let rel = path.strip_prefix(root).unwrap_or(path);
    rel.to_string_lossy().replace('\\', "/")
}

/// 去尾部行终止符（单行 = 行原文；多行 = 完整匹配文本，中间换行原样保留）。
fn strip_line_terminator(bytes: &[u8]) -> String {
    let mut end = bytes.len();
    if end > 0 && bytes[end - 1] == b'\n' {
        end -= 1;
    }
    if end > 0 && bytes[end - 1] == b'\r' {
        end -= 1;
    }
    String::from_utf8_lossy(&bytes[..end]).into_owned()
}

/// 搜索状态与 Sink 合体（单线程确定性遍历，walk 循环持有）。
struct SearchSink {
    mode: Mode,
    offset: u64,
    /// 全局命中序计数（1 基；offset 跳过与 count 总数共用）。
    global_index: u64,
    max_hits: u64,
    hits: Vec<RawHit>,
    /// files 形态分布（push 序 = 遍历序）。
    file_counts: Vec<RawFileCount>,
    file_index: HashMap<String, usize>,
    files_matched: u64,
    truncated: bool,
    /// 跨文件停止标志（达上限或超时后由 walk 循环 break）。
    stop: bool,
    /// 当前文件的前置上下文暂存（grep-searcher 先回调 before 行再回调 matched）。
    pending_before: Vec<RawContextLine>,
    /// 当前文件的相对路径呈现（walk 循环逐文件赋值）。
    current_path: String,
    /// 当前文件的探测编码标注（探测转码文件命中时携带；逐文件重置）。
    current_encoding: Option<String>,
    /// 当前文件是否已计入 files_matched（逐文件重置）。
    file_matched_seen: bool,
    /// 上一命中是否被 offset 跳过（其 After 上下文残留的丢弃依据）。
    last_skipped: bool,
    /// 超时检查基准（搜索起始时刻）与时限（None = 不限时）。
    started_at: Instant,
    timeout_ms: Option<u64>,
    /// 超时标志（时限触发后置位并停止扫描）。
    timed_out: bool,
}

impl SearchSink {
    fn new(mode: Mode, offset: u64, max_hits: u64, started_at: Instant, timeout_ms: Option<u64>) -> Self {
        Self {
            mode,
            offset,
            global_index: 0,
            max_hits,
            hits: Vec::new(),
            file_counts: Vec::new(),
            file_index: HashMap::new(),
            files_matched: 0,
            truncated: false,
            stop: false,
            pending_before: Vec::new(),
            current_path: String::new(),
            current_encoding: None,
            file_matched_seen: false,
            last_skipped: false,
            started_at,
            timeout_ms,
            timed_out: false,
        }
    }

    /// 每文件开始时重置（单文件与遍历两条路径共用）。
    fn begin_file(&mut self, path: String, encoding: Option<String>) {
        self.current_path = path;
        self.current_encoding = encoding;
        self.file_matched_seen = false;
        self.pending_before.clear();
        self.last_skipped = false;
    }

    /// 超时检查点（回调入口与 walk 逐文件边界共用）：到点置停止与超时标志。
    fn check_timeout(&mut self) {
        if self.stop {
            return;
        }
        if let Some(limit) = self.timeout_ms {
            if self.started_at.elapsed().as_millis() as u64 >= limit {
                self.stop = true;
                self.timed_out = true;
            }
        }
    }

    /// 命中文件首次命中时登记（count 的 files_matched 与 files 分布共用）。
    fn record_file_hit(&mut self) {
        if !self.file_matched_seen {
            self.file_matched_seen = true;
            self.files_matched += 1;
            if self.mode == Mode::Files {
                match self.file_index.get(&self.current_path) {
                    Some(&idx) => {
                        self.file_counts[idx].count += 1;
                    }
                    None => {
                        if (self.file_counts.len() as u64) >= self.max_hits {
                            self.truncated = true;
                            self.stop = true;
                        } else {
                            self.file_index.insert(self.current_path.clone(), self.file_counts.len());
                            self.file_counts.push(RawFileCount {
                                path: self.current_path.clone(),
                                count: 1,
                            });
                        }
                    }
                }
            }
        } else if self.mode == Mode::Files {
            if let Some(&idx) = self.file_index.get(&self.current_path) {
                self.file_counts[idx].count += 1;
            }
        }
    }
}

impl Sink for SearchSink {
    type Error = io::Error;

    fn matched(&mut self, _searcher: &Searcher, mat: &SinkMatch<'_>) -> Result<bool, Self::Error> {
        if self.stop {
            return Ok(false);
        }
        self.check_timeout();
        if self.stop {
            return Ok(false);
        }
        self.global_index += 1;
        match self.mode {
            Mode::Count => {
                self.record_file_hit();
                Ok(true)
            }
            Mode::Files => {
                self.record_file_hit();
                Ok(!self.stop)
            }
            Mode::Content => {
                if self.global_index <= self.offset {
                    // 被跳过命中：其前置暂存作废；其 After 上下文残留由
                    // last_skipped 标志在 context 回调中丢弃（探针取证：
                    // 重叠窗口以 After 归属，见 change rgsearch-robustness）。
                    self.pending_before.clear();
                    self.last_skipped = true;
                    return Ok(true);
                }
                if (self.hits.len() as u64) >= self.max_hits {
                    self.truncated = true;
                    self.stop = true;
                    return Ok(false);
                }
                let line = mat.line_number().unwrap_or(0);
                let hit = RawHit {
                    path: self.current_path.clone(),
                    line,
                    text: strip_line_terminator(mat.bytes()),
                    encoding: self.current_encoding.clone(),
                    context: std::mem::take(&mut self.pending_before),
                };
                self.last_skipped = false;
                self.hits.push(hit);
                if (self.hits.len() as u64) >= self.max_hits {
                    self.truncated = true;
                    self.stop = true;
                    return Ok(false);
                }
                Ok(true)
            }
        }
    }

    fn context(&mut self, _searcher: &Searcher, ctx: &SinkContext<'_>) -> Result<bool, Self::Error> {
        if self.stop {
            return Ok(false);
        }
        self.check_timeout();
        if self.stop {
            return Ok(false);
        }
        let item = RawContextLine {
            line: ctx.line_number().unwrap_or(0),
            text: strip_line_terminator(ctx.bytes()),
        };
        match ctx.kind() {
            // 前置上下文先于 matched 回调：暂存，命中到来时挂给该命中
            // （若该命中被 offset 跳过，matched 中清空作废）。
            SinkContextKind::Before => self.pending_before.push(item),
            SinkContextKind::After => {
                if self.last_skipped {
                    // 被跳过命中的后窗残留：丢弃，不挂给任何已上报命中。
                } else if let Some(last) = self.hits.last_mut() {
                    last.context.push(item);
                }
            }
            _ => {}
        }
        Ok(!self.stop)
    }

    fn begin(&mut self, _searcher: &Searcher) -> Result<bool, Self::Error> {
        if self.stop {
            return Ok(false);
        }
        self.check_timeout();
        if self.stop {
            return Ok(false);
        }
        Ok(true)
    }
}

/// 参数校验 + 主流程（spec「结果上限与截断标志」拒绝式口径）。
pub fn raw_search(params: &RawSearchParams) -> CoreResult<RawSearchOutput> {
    let start = Instant::now();
    let mode = parse_mode(params.mode.as_deref())?;
    let case = parse_case(params.case.as_deref())?;
    let max_hits = params.max_hits.unwrap_or(MAX_HITS_CAP);
    if max_hits == 0 || max_hits > MAX_HITS_CAP {
        return Err(invalid_arg(
            "maxHits",
            &format!("must be in 1..={MAX_HITS_CAP}"),
        ));
    }
    let offset = params.offset.unwrap_or(0);
    if offset > MAX_OFFSET_CAP {
        return Err(invalid_arg(
            "offset",
            &format!("must not exceed {MAX_OFFSET_CAP}"),
        ));
    }
    // 上下文硬帽按侧别独立校验：拒绝归属到具体字段（`before` / `after`），
    // 调用方据此判断哪一侧越界（change invalid-arg-error-detail）。
    let before = params.before.unwrap_or(0);
    if before > MAX_CONTEXT_CAP {
        return Err(invalid_arg(
            "before",
            &format!("must not exceed {MAX_CONTEXT_CAP}"),
        ));
    }
    let after = params.after.unwrap_or(0);
    if after > MAX_CONTEXT_CAP {
        return Err(invalid_arg(
            "after",
            &format!("must not exceed {MAX_CONTEXT_CAP}"),
        ));
    }
    if let Some(t) = params.timeout_ms {
        if t <= 0 {
            return Err(invalid_arg("timeoutMs", "must be a positive integer"));
        }
    }
    let timeout_ms = params.timeout_ms.map(|t| t as u64);

    let root = PathBuf::from(&params.path);
    let meta = fs::metadata(&root).map_err(|e| {
        if e.kind() == io::ErrorKind::NotFound {
            CoreError::new(error::NOT_FOUND).with("path", Value::from(params.path.as_str()))
        } else {
            error::io_error(params.path.clone(), &e)
        }
    })?;

    let matcher = build_matcher(&params.pattern, case, params.multiline)?;
    let mut state = SearchSink::new(mode, offset, max_hits, start, timeout_ms);

    if meta.is_file() {
        // 单文件直搜：路径呈现为输入路径本身（spec「路径受理与递归遍历」）。
        let mut searcher = build_searcher(mode, before, after, params.multiline);
        let gbk_bytes = if probe_is_gbk(&root) { gbk_transcoded(&root) } else { None };
        match gbk_bytes {
            Some(bytes) => {
                state.begin_file(params.path.clone(), Some("GBK".to_string()));
                searcher
                    .search_slice(&matcher, &bytes, &mut state)
                    .map_err(|e| error::io_error(params.path.clone(), &e))?;
            }
            None => {
                state.begin_file(params.path.clone(), None);
                searcher
                    .search_path(&matcher, &root, &mut state)
                    .map_err(|e| error::io_error(params.path.clone(), &e))?;
            }
        }
    } else {
        let mut walk = WalkBuilder::new(&root);
        // rg 原始口径：缺省跳过隐藏；`hidden` 入参开启搜索隐藏项。
        walk.hidden(!params.hidden);
        if params.no_ignore {
            // `noIgnore` 入参 = rg --no-ignore 口径：ignore 规则全关。
            walk.ignore(false).git_ignore(false).git_global(false).git_exclude(false).parents(false);
        }
        // glob 过滤 = rg -g 同源 Override（相对路径匹配，`!` 排除优先）。
        //
        // rg 原生口径（勿当缺陷"修正"）：
        // - 白名单 glob 命中后，ignore 规则与隐藏项判定对该文件不再生效——被匹配
        //   的隐藏文件、被 .ignore/.gitignore 排除的文件都会参与搜索；
        // - 同一文件被多个模式命中时以靠后的模式为准（不是"排除永远优先"）；
        // - 仅提供 `!` 排除模式时不存在白名单，ignore 与隐藏项判定照常生效。
        // 取证见探索笔记 NOTE-GLOB-OVERRIDE（以真实 rg 实测比对）。
        if let Some(globs) = &params.glob {
            let mut overrides = OverrideBuilder::new(&root);
            for g in globs {
                overrides.add(g).map_err(|e| invalid_arg("glob", &e.to_string()))?;
            }
            let overrides = overrides.build().map_err(|e| invalid_arg("glob", &e.to_string()))?;
            walk.overrides(overrides);
        }
        // 确定性遍历：按路径排序产出（design D5）。
        walk.sort_by_file_path(|a, b| a.cmp(b));
        // 编码未探测命中文件的共用 searcher（惰性构造，避免逐文件重复构建）。
        let mut plain_searcher: Option<Searcher> = None;
        for entry in walk.build() {
            state.check_timeout();
            if state.stop {
                break;
            }
            // 单条目错误（权限等）：跳过该文件继续搜索，不整体失败。
            let entry = match entry {
                Ok(e) => e,
                Err(_) => continue,
            };
            if !entry.file_type().map_or(false, |t| t.is_file()) {
                continue;
            }
            let gbk_bytes = if probe_is_gbk(entry.path()) { gbk_transcoded(entry.path()) } else { None };
            match gbk_bytes {
                Some(bytes) => {
                    state.begin_file(rel_path(&root, entry.path()), Some("GBK".to_string()));
                    let mut searcher = build_searcher(mode, before, after, params.multiline);
                    // 单文件搜索失败：跳过继续，不整体报错。
                    let _ = searcher.search_slice(&matcher, &bytes, &mut state);
                }
                None => {
                    state.begin_file(rel_path(&root, entry.path()), None);
                    if plain_searcher.is_none() {
                        plain_searcher = Some(build_searcher(mode, before, after, params.multiline));
                    }
                    // 单文件搜索失败：跳过继续，不整体报错。
                    let _ = plain_searcher
                        .as_mut()
                        .unwrap()
                        .search_path(&matcher, entry.path(), &mut state);
                }
            }
        }
    }

    let mut out = RawSearchOutput::new();
    out.truncated = state.truncated;
    out.timed_out = state.timed_out;
    out.elapsed_ms = start.elapsed().as_millis() as u64;
    match mode {
        Mode::Content => out.hits = Some(state.hits),
        Mode::Count => {
            out.count = Some(state.global_index);
            out.files_matched = Some(state.files_matched);
        }
        Mode::Files => out.files = Some(state.file_counts),
    }
    Ok(out)
}

#[cfg(test)]
#[path = "raw_search_tests.rs"]
mod raw_search_tests;
