//! 过滤条件模型、编译与扫描。
//!
//! 条件按类别相交；结构化列先筛，正文仅在必要时按块回读。
//! 结果以升序文档行号表返回；无有效条件时返回恒等视图。

use std::collections::HashSet;
use std::fs::File;

use aho_corasick::{AhoCorasick, AhoCorasickBuilder, MatchKind};
use regex::{RegexBuilder, RegexSet, RegexSetBuilder};
use regex_syntax::hir::{Hir, HirKind};
use serde::Deserialize;
use serde_json::Value;

use crate::encoding::Encoding;
use crate::error::{
    io_error, with_regex_diagnostic, CoreError, CoreResult, PANIC, REGEX_ERROR_INDEX_KEY,
    REGEX_INVALID, SUBSTR_ERROR_INDEX_KEY, SUBSTR_INVALID,
};
use crate::identity::read_exact_at;
use crate::marks::Marks;
use crate::parse;
use crate::result::ResultSet;
use crate::sidecar::Payload;

pub const DEFAULT_CHUNK_BYTES: usize = 256 * 1024;
/// 行首时间戳判定的回读上限：覆盖所有已识别形态（含年份与 9 位小数秒）。
const TIME_HEADER_MAX: usize = 64;

/// 单次查询内部的并行上限；与旧 C# 对拍口径一致。
const MAX_SCAN_THREADS: usize = 16;
/// 低于该行数时不做并行调度，避免小文档为线程开销买单。
const PARALLEL_MIN_ROWS: usize = 4096;

const REGEX_MAX_VALUES: usize = 16;
const REGEX_MAX_CHARS: usize = 2000;
const SUBSTR_MAX_VALUES: usize = 16;
const SUBSTR_MAX_CHARS: usize = 2000;
const REGEX_SIZE_LIMIT_SINGLE: usize = 1024 * 1024;
const REGEX_SIZE_LIMIT_GROUP: usize = 4 * 1024 * 1024;

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct FilterExpr {
    #[serde(default)]
    pub levels: Option<Vec<i32>>,
    #[serde(default)]
    pub pids: Option<ValueFilter>,
    #[serde(default)]
    pub tids: Option<ValueFilter>,
    #[serde(default)]
    pub minutes: Option<Vec<i32>>,
    #[serde(default)]
    pub tags: Option<TagFilter>,
    #[serde(default)]
    pub ecus: Option<TagFilter>,
    #[serde(default)]
    pub types: Option<TagFilter>,
    #[serde(default)]
    pub subtypes: Option<TagFilter>,
    #[serde(default)]
    pub apids: Option<TagFilter>,
    #[serde(default)]
    pub ctids: Option<TagFilter>,
    #[serde(default)]
    pub sessions: Option<NumFilter>,
    #[serde(default)]
    pub message_counters: Option<NumFilter>,
    #[serde(default)]
    pub noars: Option<NumFilter>,
    #[serde(default)]
    pub msg: Option<MsgFilter>,
    #[serde(default)]
    pub marked_only: Option<bool>,
    #[serde(default)]
    pub crash_kinds: Option<Vec<i32>>,
    #[serde(default)]
    pub time_range: Option<TimeRangeExpr>,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct TimeRangeExpr {
    #[serde(default)]
    pub from: Option<String>,
    #[serde(default)]
    pub to: Option<String>,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct ValueFilter {
    #[serde(default)]
    pub values: Vec<i32>,
    #[serde(default)]
    pub exclude: bool,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct TagFilter {
    #[serde(default)]
    pub values: Vec<String>,
    #[serde(rename = "match", default)]
    pub match_mode: Option<String>,
    #[serde(default)]
    pub op: Option<String>,
    #[serde(default)]
    pub case: bool,
    #[serde(default)]
    pub exclude: bool,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct NumFilter {
    #[serde(default)]
    pub values: Vec<i64>,
    #[serde(default)]
    pub exclude: bool,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct MsgFilter {
    #[serde(default)]
    pub values: Vec<String>,
    #[serde(default)]
    pub mode: Option<String>,
    #[serde(default)]
    pub op: Option<String>,
    #[serde(default)]
    pub case: bool,
    #[serde(default)]
    pub exclude: bool,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum MatchMode {
    Exact,
    Substring,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum BoolOp {
    And,
    Or,
}

#[derive(Clone, Debug)]
pub struct CompiledFilter {
    levels: Option<[bool; 8]>,
    minutes: Option<[bool; 60]>,
    pids: Option<(HashSet<i32>, bool)>,
    tids: Option<(HashSet<i32>, bool)>,
    tags: Option<CompiledTag>,
    ecus: Option<CompiledTag>,
    types: Option<CompiledTag>,
    subtypes: Option<CompiledTag>,
    apids: Option<CompiledTag>,
    ctids: Option<CompiledTag>,
    sessions: Option<(HashSet<i64>, bool)>,
    message_counters: Option<(HashSet<i64>, bool)>,
    noars: Option<(HashSet<i64>, bool)>,
    msg: Option<CompiledMsg>,
    marked_only: bool,
    crash_kinds: Option<[bool; 4]>,
    time_range: Option<CompiledTimeRange>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
struct CompiledTimeRange {
    from: Option<u32>,
    to: Option<u32>,
}

/// 月、日、时、分、秒按字段权重打包为可比较整数；小数秒与年份不参与。
fn time_key((month, day, hour, minute, second): (u8, u8, u8, u8, u8)) -> u32 {
    ((month as u32) << 22)
        | ((day as u32) << 17)
        | ((hour as u32) << 12)
        | ((minute as u32) << 6)
        | second as u32
}

#[derive(Clone, Debug)]
struct CompiledTag {
    values: Vec<String>,
    match_mode: MatchMode,
    op: BoolOp,
    case: bool,
    exclude: bool,
}

#[derive(Clone, Debug)]
struct CompiledMsg {
    needles: Vec<Vec<u8>>,
    op: BoolOp,
    case: bool,
    exclude: bool,
    always_true: bool,
    set: Option<RegexSet>,
    routes: Vec<Route>,
    matcher: MsgMatcher,
}

/// 正文子串匹配实现：自动机（正常路径）或旧滑窗（构建失败回退 / 测试强制）。
#[derive(Clone, Debug)]
enum MsgMatcher {
    Automaton(Automaton),
    Legacy,
}

#[derive(Clone, Debug)]
struct Automaton {
    ac: AhoCorasick,
    /// 自动机 pattern id → 该模式覆盖的 needle 下标位图（重复词共享一个模式）。
    pattern_masks: Vec<u32>,
    /// 参与 `And` 判定的全部非空 needle 位图。
    all_mask: u32,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Route {
    Literal(usize),
    Set(usize),
}

impl FilterExpr {
    pub fn from_json(json: &str) -> CoreResult<Self> {
        let expr: Self =
            serde_json::from_str(json).map_err(|_| CoreError::invalid_arg("filter"))?;
        expr.validate()?;
        Ok(expr)
    }

    /// 端点解析与比较：两端皆缺、格式非法或起点晚于终点均按参数错误拒绝。
    fn compiled_time_range(&self) -> CoreResult<Option<CompiledTimeRange>> {
        let Some(range) = &self.time_range else {
            return Ok(None);
        };
        if range.from.is_none() && range.to.is_none() {
            return Err(CoreError::invalid_arg("timeRange"));
        }
        let from = match range.from.as_deref() {
            None => None,
            Some(text) => Some(time_key(
                parse::parse_time_endpoint(text.as_bytes())
                    .ok_or_else(|| CoreError::invalid_arg("timeRange.from"))?,
            )),
        };
        let to = match range.to.as_deref() {
            None => None,
            Some(text) => Some(time_key(
                parse::parse_time_endpoint(text.as_bytes())
                    .ok_or_else(|| CoreError::invalid_arg("timeRange.to"))?,
            )),
        };
        if let (Some(from), Some(to)) = (from, to) {
            if from > to {
                return Err(CoreError::invalid_arg("timeRange"));
            }
        }
        Ok(Some(CompiledTimeRange { from, to }))
    }

    fn validate(&self) -> CoreResult<()> {
        self.compiled_time_range()?;
        if let Some(levels) = &self.levels {
            if levels.iter().any(|&level| !(1..=7).contains(&level)) {
                return Err(CoreError::invalid_arg("levels"));
            }
        }
        if let Some(minutes) = &self.minutes {
            if minutes.iter().any(|&minute| !(0..=59).contains(&minute)) {
                return Err(CoreError::invalid_arg("minutes"));
            }
        }
        if let Some(crash_kinds) = &self.crash_kinds {
            if crash_kinds.iter().any(|&kind| !(0..=3).contains(&kind)) {
                return Err(CoreError::invalid_arg("crashKinds"));
            }
        }
        if let Some(pids) = &self.pids {
            if pids.values.iter().any(|&pid| pid < 0) {
                return Err(CoreError::invalid_arg("pids.values"));
            }
        }
        if let Some(tids) = &self.tids {
            if tids.values.iter().any(|&tid| tid < 0) {
                return Err(CoreError::invalid_arg("tids.values"));
            }
        }
        if let Some(tags) = &self.tags {
            if let Some(mode) = tags.match_mode.as_deref() {
                if mode != "substring" && mode != "exact" {
                    return Err(CoreError::invalid_arg("tags.match"));
                }
            }
            if let Some(op) = tags.op.as_deref() {
                if op != "and" && op != "or" {
                    return Err(CoreError::invalid_arg("tags.op"));
                }
            }
            if tags.values.iter().any(String::is_empty) {
                return Err(CoreError::invalid_arg("tags.values"));
            }
        }
        for (name, dim) in [
            ("ecus", &self.ecus),
            ("types", &self.types),
            ("subtypes", &self.subtypes),
            ("apids", &self.apids),
            ("ctids", &self.ctids),
        ] {
            if let Some(filter) = dim {
                validate_string_dim(name, filter)?;
            }
        }
        for (name, dim) in [
            ("sessions", &self.sessions),
            ("messageCounters", &self.message_counters),
            ("noars", &self.noars),
        ] {
            if let Some(filter) = dim {
                let upper: i64 = if name == "sessions" { u32::MAX as i64 } else { 255 };
                if filter.values.iter().any(|&v| v < 0 || v > upper) {
                    return Err(CoreError::invalid_arg(&format!("{name}.values")));
                }
            }
        }
        if let Some(msg) = &self.msg {
            if let Some(mode) = msg.mode.as_deref() {
                if mode != "substring" && mode != "regex" {
                    return Err(CoreError::invalid_arg("msg.mode"));
                }
            }
            if let Some(op) = msg.op.as_deref() {
                if op != "and" && op != "or" {
                    return Err(CoreError::invalid_arg("msg.op"));
                }
            }
        }
        Ok(())
    }

    pub fn normalized_is_empty(&self) -> bool {
        let levels_disabled = match &self.levels {
            None => true,
            Some(levels) => {
                if levels.is_empty() {
                    true
                } else {
                    let mut table = [false; 8];
                    for &level in levels {
                        if (1..=7).contains(&level) {
                            table[level as usize] = true;
                        }
                    }
                    (1..=7).all(|level| table[level])
                }
            }
        };
        levels_disabled
            && self.minutes.as_ref().map_or(true, Vec::is_empty)
            && self.pids.as_ref().map_or(true, |pids| pids.values.is_empty())
            && self.tids.as_ref().map_or(true, |tids| tids.values.is_empty())
            && self.tags.as_ref().map_or(true, |tags| tags.values.is_empty())
            && self.ecus.as_ref().map_or(true, |f| f.values.is_empty())
            && self.types.as_ref().map_or(true, |f| f.values.is_empty())
            && self.subtypes.as_ref().map_or(true, |f| f.values.is_empty())
            && self.apids.as_ref().map_or(true, |f| f.values.is_empty())
            && self.ctids.as_ref().map_or(true, |f| f.values.is_empty())
            && self.sessions.as_ref().map_or(true, |f| f.values.is_empty())
            && self.message_counters.as_ref().map_or(true, |f| f.values.is_empty())
            && self.noars.as_ref().map_or(true, |f| f.values.is_empty())
            && self.msg.as_ref().map_or(true, |msg| msg.values.is_empty())
            && self.marked_only != Some(true)
            && self.crash_kinds.as_ref().map_or(true, Vec::is_empty)
            && self.time_range.is_none()
    }

    pub fn compile(&self) -> CoreResult<CompiledFilter> {
        self.validate()?;
        let levels = self.levels.as_ref().and_then(|levels| {
            if levels.is_empty() {
                return None;
            }
            let mut table = [false; 8];
            for &level in levels {
                table[level as usize] = true;
            }
            if (1..=7).all(|level| table[level]) {
                None
            } else {
                Some(table)
            }
        });
        let minutes = self.minutes.as_ref().and_then(|minutes| {
            if minutes.is_empty() {
                return None;
            }
            let mut table = [false; 60];
            for &minute in minutes {
                table[minute as usize] = true;
            }
            Some(table)
        });
        let pids = self.pids.as_ref().and_then(|pids| {
            if pids.values.is_empty() {
                None
            } else {
                Some((
                    pids.values.iter().copied().collect::<HashSet<_>>(),
                    pids.exclude,
                ))
            }
        });
        let tids = self.tids.as_ref().and_then(|tids| {
            if tids.values.is_empty() {
                None
            } else {
                Some((
                    tids.values.iter().copied().collect::<HashSet<_>>(),
                    tids.exclude,
                ))
            }
        });
        let tags = compile_string_dim(self.tags.as_ref());
        let ecus = compile_string_dim(self.ecus.as_ref());
        let types = compile_string_dim(self.types.as_ref());
        let subtypes = compile_string_dim(self.subtypes.as_ref());
        let apids = compile_string_dim(self.apids.as_ref());
        let ctids = compile_string_dim(self.ctids.as_ref());
        let sessions = compile_num_dim(self.sessions.as_ref());
        let message_counters = compile_num_dim(self.message_counters.as_ref());
        let noars = compile_num_dim(self.noars.as_ref());
        let msg = match &self.msg {
            Some(msg) if !msg.values.is_empty() => Some(compile_msg(msg)?),
            _ => None,
        };
        let crash_kinds = self.crash_kinds.as_ref().and_then(|kinds| {
            if kinds.is_empty() {
                return None;
            }
            let mut table = [false; 4];
            for &kind in kinds {
                table[kind as usize] = true;
            }
            Some(table)
        });
        let time_range = self.compiled_time_range()?;
        Ok(CompiledFilter {
            levels,
            minutes,
            pids,
            tids,
            tags,
            ecus,
            types,
            subtypes,
            apids,
            ctids,
            sessions,
            message_counters,
            noars,
            msg,
            marked_only: self.marked_only == Some(true),
            crash_kinds,
            time_range,
        })
    }
}

impl CompiledFilter {
    /// 是否携带非空崩溃类别集合（采集查询据此启用尾部延迟判定）。
    pub(crate) fn has_crash_kinds(&self) -> bool {
        self.crash_kinds.is_some()
    }

    pub fn is_identity(&self) -> bool {
        self.levels.is_none()
            && self.minutes.is_none()
            && self.pids.is_none()
            && self.tids.is_none()
            && self.tags.is_none()
            && self.ecus.is_none()
            && self.types.is_none()
            && self.subtypes.is_none()
            && self.apids.is_none()
            && self.ctids.is_none()
            && self.sessions.is_none()
            && self.message_counters.is_none()
            && self.noars.is_none()
            && self.msg.is_none()
            && !self.marked_only
            && self.crash_kinds.is_none()
            && self.time_range.is_none()
    }
}

impl CompiledTag {
    fn hit_ids<S: AsRef<str>>(&self, dict: &[S]) -> HashSet<i32> {
        let mut hits = HashSet::new();
        for (id, item) in dict.iter().enumerate() {
            let item = item.as_ref();
            let item = if self.case {
                item.to_string()
            } else {
                item.to_lowercase()
            };
            let matched = match self.op {
                BoolOp::And => self
                    .values
                    .iter()
                    .all(|value| self.value_matches(&item, value)),
                BoolOp::Or => self
                    .values
                    .iter()
                    .any(|value| self.value_matches(&item, value)),
            };
            if matched {
                hits.insert(id as i32);
            }
        }
        hits
    }

    fn value_matches(&self, item: &str, value: &str) -> bool {
        match self.match_mode {
            MatchMode::Exact => item == value,
            MatchMode::Substring => item.contains(value),
        }
    }
}

impl CompiledMsg {
    fn new_substring(values: &[String], op: BoolOp, case: bool, exclude: bool) -> CoreResult<Self> {
        if values.len() > SUBSTR_MAX_VALUES {
            return Err(substr_invalid("too_many", None));
        }
        for (index, value) in values.iter().enumerate() {
            if value.chars().count() > SUBSTR_MAX_CHARS {
                return Err(substr_invalid("too_long", Some(index)));
            }
        }
        let needles: Vec<Vec<u8>> = values
            .iter()
            .map(|value| {
                if case {
                    value.as_bytes().to_vec()
                } else {
                    value.to_lowercase().into_bytes()
                }
            })
            .collect();
        let has_empty = needles.iter().any(Vec::is_empty);
        let all_empty = needles.iter().all(Vec::is_empty);
        let always_true = match op {
            BoolOp::Or => has_empty,
            BoolOp::And => all_empty,
        };
        let matcher = build_automaton(&needles, case)
            .map(MsgMatcher::Automaton)
            .unwrap_or(MsgMatcher::Legacy);
        Ok(Self {
            needles,
            op,
            case,
            exclude,
            always_true,
            set: None,
            routes: Vec::new(),
            matcher,
        })
    }

    fn new_regex(values: &[String], op: BoolOp, case: bool, exclude: bool) -> CoreResult<Self> {
        if values.len() > REGEX_MAX_VALUES {
            return Err(regex_invalid("too_many", None));
        }
        let mut routes: Vec<Route> = Vec::with_capacity(values.len());
        let mut needles: Vec<Vec<u8>> = Vec::new();
        let mut patterns: Vec<&str> = Vec::new();
        for (index, value) in values.iter().enumerate() {
            if value.chars().count() > REGEX_MAX_CHARS {
                return Err(regex_invalid("too_long", Some(index)));
            }
            let hir = regex_syntax::parse(value)
                .map_err(|_| with_regex_diagnostic(regex_invalid("syntax", Some(index)), value))?;
            // 折叠口径只有一套：短路档用原始字节包含，必须与「区分大小写按码点求值」同义
            if case {
                if let Some(literal) = pure_literal(&hir) {
                    needles.push(literal);
                    routes.push(Route::Literal(needles.len() - 1));
                    continue;
                }
            }
            RegexBuilder::new(value)
                .size_limit(REGEX_SIZE_LIMIT_SINGLE)
                .build()
                .map_err(|_| regex_invalid("too_size", Some(index)))?;
            routes.push(Route::Set(patterns.len()));
            patterns.push(value.as_str());
        }
        let set = if patterns.is_empty() {
            None
        } else {
            Some(
                RegexSetBuilder::new(&patterns)
                    .case_insensitive(!case)
                    .size_limit(REGEX_SIZE_LIMIT_GROUP)
                    .build()
                    .map_err(|_| regex_invalid("too_size", None))?,
            )
        };
        let all_literal = routes.iter().all(|route| matches!(route, Route::Literal(_)));
        let always_true = match op {
            BoolOp::Or => routes.iter().any(|route| is_empty_literal(route, &needles)),
            BoolOp::And => all_literal && needles.iter().all(Vec::is_empty),
        };
        Ok(Self {
            needles,
            op,
            case,
            exclude,
            always_true,
            set,
            routes,
            matcher: MsgMatcher::Legacy,
        })
    }

    #[cfg(test)]
    fn matches(&self, body: &[u8]) -> bool {
        let mut scratch = MatchScratch::new();
        self.matches_with(body, &mut scratch)
    }

    fn matches_with(&self, body: &[u8], scratch: &mut MatchScratch) -> bool {
        if self.always_true {
            return true;
        }
        if !self.routes.is_empty() {
            return self.matches_regex(body);
        }
        let automaton = match &self.matcher {
            MsgMatcher::Automaton(automaton) => automaton,
            MsgMatcher::Legacy => return self.matches_legacy(body),
        };
        let hay = if self.case || body.is_ascii() {
            body
        } else {
            scratch.fold(body)
        };
        match self.op {
            BoolOp::Or => automaton.ac.is_match(hay),
            BoolOp::And => automaton.matches_all(hay),
        }
    }

    fn matches_legacy(&self, body: &[u8]) -> bool {
        match self.op {
            BoolOp::And => self
                .needles
                .iter()
                .filter(|needle| !needle.is_empty())
                .all(|needle| needle_matches(needle, body, self.case)),
            BoolOp::Or => self
                .needles
                .iter()
                .filter(|needle| !needle.is_empty())
                .any(|needle| needle_matches(needle, body, self.case)),
        }
    }

    fn matches_regex(&self, body: &[u8]) -> bool {
        let text = String::from_utf8_lossy(body);
        let matched = self.set.as_ref().map(|set| set.matches(&text));
        let hit = |route: &Route| match route {
            Route::Literal(index) => needle_matches(&self.needles[*index], text.as_bytes(), true),
            Route::Set(index) => matched.as_ref().is_some_and(|hits| hits.matched(*index)),
        };
        match self.op {
            BoolOp::And => self.routes.iter().all(hit),
            BoolOp::Or => self.routes.iter().any(hit),
        }
    }
}

impl Automaton {
    /// `And` 判定：重叠迭代收集命中的 needle 位图，全部命中即停。
    fn matches_all(&self, hay: &[u8]) -> bool {
        if self.all_mask.count_ones() <= 1 {
            return self.ac.is_match(hay);
        }
        let mut seen = 0u32;
        for found in self.ac.find_overlapping_iter(hay) {
            seen |= self.pattern_masks[found.pattern().as_usize()];
            if seen == self.all_mask {
                return true;
            }
        }
        false
    }
}

/// 正文匹配的可复用缓冲：非 ASCII 行按既有口径（lossy + Unicode 小写）只折叠一次。
struct MatchScratch {
    folded: String,
}

impl MatchScratch {
    fn new() -> Self {
        Self {
            folded: String::new(),
        }
    }

    fn fold(&mut self, body: &[u8]) -> &[u8] {
        self.folded.clear();
        self.folded
            .push_str(&String::from_utf8_lossy(body).to_lowercase());
        self.folded.as_bytes()
    }
}

/// 构建子串自动机：空词不进入；重复或折叠后等价的关键词共享模式并按位图计数。
fn build_automaton(needles: &[Vec<u8>], case: bool) -> Option<Automaton> {
    let mut patterns: Vec<&[u8]> = Vec::new();
    let mut pattern_masks: Vec<u32> = Vec::new();
    let mut all_mask = 0u32;
    for (index, needle) in needles.iter().enumerate() {
        if needle.is_empty() {
            continue;
        }
        let bit = 1u32 << index;
        all_mask |= bit;
        match patterns
            .iter()
            .position(|pattern| *pattern == needle.as_slice())
        {
            Some(slot) => pattern_masks[slot] |= bit,
            None => {
                patterns.push(needle.as_slice());
                pattern_masks.push(bit);
            }
        }
    }
    if patterns.is_empty() {
        return None;
    }
    let ac = AhoCorasickBuilder::new()
        .match_kind(MatchKind::Standard)
        .ascii_case_insensitive(!case)
        .build(patterns)
        .ok()?;
    Some(Automaton {
        ac,
        pattern_masks,
        all_mask,
    })
}

fn is_empty_literal(route: &Route, needles: &[Vec<u8>]) -> bool {
    matches!(route, Route::Literal(index) if needles[*index].is_empty())
}

fn pure_literal(hir: &Hir) -> Option<Vec<u8>> {
    match hir.kind() {
        HirKind::Empty => Some(Vec::new()),
        HirKind::Literal(literal) => Some(literal.0.to_vec()),
        HirKind::Concat(parts) => {
            let mut out = Vec::new();
            for part in parts {
                out.extend(pure_literal(part)?);
            }
            Some(out)
        }
        _ => None,
    }
}

fn regex_invalid(reason: &str, index: Option<usize>) -> CoreError {
    let error = CoreError::new(REGEX_INVALID).with("reason", Value::from(reason));
    match index {
        Some(index) => error.with(REGEX_ERROR_INDEX_KEY, Value::from(index as u64)),
        None => error,
    }
}

fn substr_invalid(reason: &str, index: Option<usize>) -> CoreError {
    let error = CoreError::new(SUBSTR_INVALID).with("reason", Value::from(reason));
    match index {
        Some(index) => error.with(SUBSTR_ERROR_INDEX_KEY, Value::from(index as u64)),
        None => error,
    }
}

/// 字符串维度校验（与 tags 同口径：match 仅 exact/substring，op 仅 and/or，值非空）。
fn validate_string_dim(name: &str, filter: &TagFilter) -> CoreResult<()> {
    if let Some(mode) = filter.match_mode.as_deref() {
        if mode != "substring" && mode != "exact" {
            return Err(CoreError::invalid_arg(&format!("{name}.match")));
        }
    }
    if let Some(op) = filter.op.as_deref() {
        if op != "and" && op != "or" {
            return Err(CoreError::invalid_arg(&format!("{name}.op")));
        }
    }
    if filter.values.iter().any(String::is_empty) {
        return Err(CoreError::invalid_arg(&format!("{name}.values")));
    }
    Ok(())
}

fn compile_string_dim(filter: Option<&TagFilter>) -> Option<CompiledTag> {
    let filter = filter?;
    if filter.values.is_empty() {
        return None;
    }
    let values = if filter.case {
        filter.values.clone()
    } else {
        filter.values.iter().map(|value| value.to_lowercase()).collect()
    };
    Some(CompiledTag {
        values,
        match_mode: parse_match_mode(filter.match_mode.as_deref()),
        op: parse_bool_op(filter.op.as_deref(), BoolOp::Or),
        case: filter.case,
        exclude: filter.exclude,
    })
}

fn compile_num_dim(filter: Option<&NumFilter>) -> Option<(HashSet<i64>, bool)> {
    let filter = filter?;
    if filter.values.is_empty() {
        return None;
    }
    Some((filter.values.iter().copied().collect(), filter.exclude))
}

fn parse_match_mode(value: Option<&str>) -> MatchMode {
    match value {
        Some("exact") => MatchMode::Exact,
        _ => MatchMode::Substring,
    }
}

fn compile_msg(msg: &MsgFilter) -> CoreResult<CompiledMsg> {
    let op = parse_bool_op(msg.op.as_deref(), BoolOp::And);
    if msg.mode.as_deref() == Some("regex") {
        CompiledMsg::new_regex(&msg.values, op, msg.case, msg.exclude)
    } else {
        CompiledMsg::new_substring(
            &msg.values,
            op,
            msg.case,
            msg.exclude,
        )
    }
}

fn parse_bool_op(value: Option<&str>, default: BoolOp) -> BoolOp {
    match value {
        Some("and") => BoolOp::And,
        Some("or") => BoolOp::Or,
        _ => default,
    }
}

fn needle_matches(needle: &[u8], body: &[u8], case_sensitive: bool) -> bool {
    if needle.is_empty() {
        return true;
    }
    if case_sensitive {
        return contains_bytes(body, needle);
    }
    if needle.is_ascii() {
        if body.is_ascii() {
            contains_ascii_ci(body, needle)
        } else {
            contains_folded(body, needle)
        }
    } else if body.is_ascii() {
        false
    } else {
        contains_folded(body, needle)
    }
}

fn contains_bytes(hay: &[u8], needle: &[u8]) -> bool {
    needle.len() <= hay.len() && hay.windows(needle.len()).any(|window| window == needle)
}

fn contains_ascii_ci(hay: &[u8], needle: &[u8]) -> bool {
    needle.len() <= hay.len()
        && hay
            .windows(needle.len())
            .any(|window| window.eq_ignore_ascii_case(needle))
}

fn contains_folded(body: &[u8], needle: &[u8]) -> bool {
    let folded = String::from_utf8_lossy(body).to_lowercase();
    contains_bytes(folded.as_bytes(), needle)
}

/// 结构化条件预筛：类别、排除、tag、标记、DLT 头部字段；正文条件由调用方按各自路径回读。
fn precheck(
    filter: &CompiledFilter,
    doc_row: u32,
    level: u8,
    minute: u8,
    pid: i32,
    tid: i32,
    tag_id: i32,
    prescreen: &Prescreen,
    dlt: Option<(&crate::sidecar::DltMeta, usize)>,
) -> bool {
    if let Some(levels) = &filter.levels {
        if !levels.get(level as usize).copied().unwrap_or(false) {
            return false;
        }
    }
    if let Some(marked) = prescreen.marked {
        if !marked.contains(&doc_row) {
            return false;
        }
    }
    if let Some(hits) = prescreen.crash {
        if !hits.contains(&doc_row) {
            return false;
        }
    }
    if let Some((values, exclude)) = &filter.pids {
        if values.contains(&pid) == *exclude {
            return false;
        }
    }
    if let Some((values, exclude)) = &filter.tids {
        if values.contains(&tid) == *exclude {
            return false;
        }
    }
    if let Some(minutes) = &filter.minutes {
        if minute >= 60 || !minutes[minute as usize] {
            return false;
        }
    }
    if let (Some(tag), Some(hits)) = (&filter.tags, prescreen.tag_hits) {
        let hit = tag_id >= 0 && hits.contains(&tag_id);
        if hit == tag.exclude {
            return false;
        }
    }
    // DLT 字符串维度：非 DLT 行视为无值（exclude 时通过）
    if let Some(dim) = &filter.ecus {
        let hit = dlt_row_id(dlt, |m, i| m.ecu_ids.get(i).copied())
            .zip(prescreen.ecus)
            .is_some_and(|(id, hits)| id >= 0 && hits.contains(&id));
        if hit == dim.exclude {
            return false;
        }
    }
    if let Some(dim) = &filter.types {
        let hit = dlt_row_id(dlt, |m, i| m.type_ids.get(i).copied())
            .zip(prescreen.types)
            .is_some_and(|(id, hits)| id >= 0 && hits.contains(&id));
        if hit == dim.exclude {
            return false;
        }
    }
    if let Some(dim) = &filter.subtypes {
        let hit = dlt_row_id(dlt, |m, i| m.subtype_ids.get(i).copied())
            .zip(prescreen.subtypes)
            .is_some_and(|(id, hits)| id >= 0 && hits.contains(&id));
        if hit == dim.exclude {
            return false;
        }
    }
    if let Some(dim) = &filter.apids {
        let hit = dlt_row_id(dlt, |m, i| m.apid_ids.get(i).copied())
            .zip(prescreen.apids)
            .is_some_and(|(id, hits)| id >= 0 && hits.contains(&id));
        if hit == dim.exclude {
            return false;
        }
    }
    if let Some(dim) = &filter.ctids {
        let hit = dlt_row_id(dlt, |m, i| m.ctid_ids.get(i).copied())
            .zip(prescreen.ctids)
            .is_some_and(|(id, hits)| id >= 0 && hits.contains(&id));
        if hit == dim.exclude {
            return false;
        }
    }
    // 数值维度：会话缺失按无值处理；消息计数 / Noar 零是有效值
    if let Some((values, exclude)) = &filter.sessions {
        let hit = dlt.is_some_and(|(m, i)| {
            m.has_session.get(i).copied().unwrap_or(false)
                && values.contains(&(m.sessions.get(i).copied().unwrap_or(0) as i64))
        });
        if hit == *exclude {
            return false;
        }
    }
    if let Some((values, exclude)) = &filter.message_counters {
        let hit = dlt.is_some_and(|(m, i)| {
            values.contains(&(m.mcnts.get(i).copied().unwrap_or(0) as i64))
        });
        if hit == *exclude {
            return false;
        }
    }
    if let Some((values, exclude)) = &filter.noars {
        let hit =
            dlt.is_some_and(|(m, i)| values.contains(&(m.noars.get(i).copied().unwrap_or(0) as i64)));
        if hit == *exclude {
            return false;
        }
    }
    true
}

fn dlt_row_id(
    dlt: Option<(&crate::sidecar::DltMeta, usize)>,
    get: impl Fn(&crate::sidecar::DltMeta, usize) -> Option<i32>,
) -> Option<i32> {
    dlt.and_then(|(meta, row)| get(meta, row))
}

struct LiveScanContext<'a> {
    snapshot: &'a crate::segment::LiveSnapshot,
    file: &'a File,
    display: &'a str,
    encoding: Encoding,
    doc_end: u64,
}

/// 采集快照判定：逐段按列值预筛，正文按段内偏移从采集文件回读。
pub fn scan_live(
    snapshot: &crate::segment::LiveSnapshot,
    file: &File,
    display: &str,
    filter: &CompiledFilter,
    encoding: Encoding,
) -> CoreResult<Vec<u32>> {
    scan_live_between(snapshot, 0, u64::MAX, file, display, filter, encoding)
}

/// 只判定文档行号不小于 `from_row` 的行（增量追加用）。
pub fn scan_live_from(
    snapshot: &crate::segment::LiveSnapshot,
    from_row: u64,
    file: &File,
    display: &str,
    filter: &CompiledFilter,
    encoding: Encoding,
) -> CoreResult<Vec<u32>> {
    scan_live_between(snapshot, from_row, u64::MAX, file, display, filter, encoding)
}

/// 判定 `[from_row, end_row)` 区间（`end_row` 取 `u64::MAX` 表示到快照末尾）。
/// 崩溃条件按快照崩溃表构建类别命中行集合，与文件源同口径。
pub fn scan_live_between(
    snapshot: &crate::segment::LiveSnapshot,
    from_row: u64,
    end_row: u64,
    file: &File,
    display: &str,
    filter: &CompiledFilter,
    encoding: Encoding,
) -> CoreResult<Vec<u32>> {
    scan_live_from_with_threads(
        snapshot, from_row, end_row, file, display, filter, encoding, None,
    )
}

fn scan_live_from_with_threads(
    snapshot: &crate::segment::LiveSnapshot,
    from_row: u64,
    end_row: u64,
    file: &File,
    display: &str,
    filter: &CompiledFilter,
    encoding: Encoding,
    threads: Option<usize>,
) -> CoreResult<Vec<u32>> {
    let tag_hits = filter
        .tags
        .as_ref()
        .map(|tag| tag.hit_ids(&snapshot.meta.tags));
    let crash_hits: Option<HashSet<u32>> = filter.crash_kinds.as_ref().map(|kinds| {
        snapshot
            .meta
            .crashes
            .iter()
            .filter(|entry| {
                entry.row >= 0 && kinds.get(entry.kind as usize).copied().unwrap_or(false)
            })
            .map(|entry| entry.row as u32)
            .collect()
    });
    let doc_end = snapshot
        .segments
        .iter()
        .flat_map(|seg| (0..seg.row_count()).map(move |i| {
            let offset = seg.offs[i].max(0) as u64;
            let len = seg.lens[i].max(0) as u64;
            offset.saturating_add(len)
        }))
        .max()
        .unwrap_or(0);
    let total_rows = snapshot
        .segments
        .iter()
        .map(|seg| seg.start_row as u64 + seg.row_count() as u64)
        .max()
        .unwrap_or(0);
    let start = from_row.min(total_rows);
    let end = end_row.min(total_rows).max(start);
    let context = LiveScanContext {
        snapshot,
        file,
        display,
        encoding,
        doc_end,
    };
    let prescreen = Prescreen {
        tag_hits: tag_hits.as_ref(),
        marked: None,
        crash: crash_hits.as_ref(),
        ecus: None,
        types: None,
        subtypes: None,
        apids: None,
        ctids: None,
    };
    let thread_count = desired_threads(filter, (end - start) as usize, threads);
    if thread_count <= 1 {
        let mut stats = ReadStats::default();
        scan_live_range(
            &context,
            &prescreen,
            filter,
            DEFAULT_CHUNK_BYTES,
            start,
            end,
            &mut stats,
        )
    } else {
        scan_live_parallel(
            &context,
            prescreen,
            filter,
            DEFAULT_CHUNK_BYTES,
            start,
            end,
            thread_count,
        )
    }
}

fn scan_live_range(
    context: &LiveScanContext,
    prescreen: &Prescreen,
    filter: &CompiledFilter,
    chunk: usize,
    start: u64,
    end: u64,
    stats: &mut ReadStats,
) -> CoreResult<Vec<u32>> {
    let mut reader = ChunkReader::new(context.file, chunk.max(1), stats);
    let mut scratch = MatchScratch::new();
    let mut rows = Vec::new();
    for seg in &context.snapshot.segments {
        let seg_start = seg.start_row as u64;
        let seg_end = seg_start + seg.row_count() as u64;
        let lo = start.max(seg_start);
        let hi = end.min(seg_end);
        if lo >= hi {
            continue;
        }
        for i in (lo - seg_start) as usize..(hi - seg_start) as usize {
            let row = (seg_start + i as u64) as u32;
            let level = seg.lvls.get(i).copied().unwrap_or(0);
            let minute = seg.minutes.get(i).copied().unwrap_or(255);
            let pid = seg.pids.get(i).copied().unwrap_or(-1);
            let tid = seg.tids.get(i).copied().unwrap_or(-1);
            let tag_id = seg.tag_ids.get(i).copied().unwrap_or(-1);
            if !precheck(
                filter,
                row,
                level,
                minute,
                pid,
                tid,
                tag_id,
                prescreen,
                None,
            ) {
                continue;
            }
            let offset = seg.offs.get(i).copied().unwrap_or(0).max(0) as u64;
            let len = seg.lens.get(i).copied().unwrap_or(0).max(0) as usize;
            if let Some(range) = &filter.time_range {
                if !time_range_hit(range, &mut reader, context.display, context.doc_end, offset, len)? {
                    continue;
                }
            }
            if let Some(msg) = &filter.msg {
                let moff = seg.moff.get(i).copied().unwrap_or(0).max(0) as usize;
                let hit = msg_hit(
                    msg,
                    &mut reader,
                    &mut scratch,
                    context.display,
                    context.encoding,
                    context.doc_end,
                    offset,
                    len,
                    moff,
                )?;
                if hit == msg.exclude {
                    continue;
                }
            }
            rows.push(row);
        }
    }
    Ok(rows)
}

fn scan_live_parallel(
    context: &LiveScanContext,
    prescreen: Prescreen,
    filter: &CompiledFilter,
    chunk: usize,
    start: u64,
    end: u64,
    threads: usize,
) -> CoreResult<Vec<u32>> {
    let ranges = block_ranges(start, end, threads);
    let parts = std::thread::scope(|scope| {
        let mut handles = Vec::with_capacity(ranges.len());
        for &(block_start, block_end) in &ranges {
            handles.push(scope.spawn(move || {
                let mut stats = ReadStats::default();
                scan_live_range(
                    context,
                    &prescreen,
                    filter,
                    chunk,
                    block_start,
                    block_end,
                    &mut stats,
                )
            }));
        }
        handles
            .into_iter()
            .map(|handle| handle.join().unwrap_or_else(|_| Err(CoreError::new(PANIC))))
            .collect::<Vec<_>>()
    });
    merge_parts(parts)
}

pub fn scan(
    payload: &Payload,
    file: &File,
    display: &str,
    filter: &CompiledFilter,
    marks: Option<&Marks>,
    encoding: Encoding,
) -> CoreResult<ResultSet> {
    let mut stats = ReadStats::default();
    scan_inner(
        payload,
        file,
        display,
        filter,
        marks,
        encoding,
        DEFAULT_CHUNK_BYTES,
        &mut stats,
    )
}

fn scan_inner(
    payload: &Payload,
    file: &File,
    display: &str,
    filter: &CompiledFilter,
    marks: Option<&Marks>,
    encoding: Encoding,
    chunk: usize,
    stats: &mut ReadStats,
) -> CoreResult<ResultSet> {
    scan_inner_with_threads(
        payload, file, display, filter, marks, encoding, chunk, stats, None,
    )
}

fn scan_inner_with_threads(
    payload: &Payload,
    file: &File,
    display: &str,
    filter: &CompiledFilter,
    marks: Option<&Marks>,
    encoding: Encoding,
    chunk: usize,
    stats: &mut ReadStats,
    threads: Option<usize>,
) -> CoreResult<ResultSet> {
    let row_count = payload.row_count();
    debug_assert!(row_count <= u32::MAX as usize, "文档行数超出 u32");
    let doc_count = row_count as u32;
    if filter.is_identity() {
        return Ok(ResultSet::identity(doc_count));
    }

    // `markedOnly` 成员在扫描开始时一次性冻结，扫描期间标记变化不影响本次结果。
    let marked_snapshot: Option<HashSet<u32>> = if filter.marked_only {
        Some(marks.map(Marks::snapshot_all).unwrap_or_default())
    } else {
        None
    };
    // 崩溃条件同样在扫描开始时冻结：由稀疏崩溃表一次性构建命中行集合。
    let crash_hits: Option<HashSet<u32>> = filter.crash_kinds.as_ref().map(|kinds| {
        payload
            .crashes
            .iter()
            .filter(|entry| {
                entry.row >= 0 && kinds.get(entry.kind as usize).copied().unwrap_or(false)
            })
            .map(|entry| entry.row as u32)
            .collect()
    });
    let tag_hits = filter
        .tags
        .as_ref()
        .map(|tag| tag.hit_ids(&payload.tags));
    // DLT 字符串维度命中集合；无 DLT 元数据时保持 None（条件视为无值）
    let dlt_meta = payload.dlt.as_ref();
    let ecu_hits = dlt_meta.and_then(|m| filter.ecus.as_ref().map(|f| f.hit_ids(&m.ecus)));
    let type_hits = dlt_meta.and_then(|m| filter.types.as_ref().map(|f| f.hit_ids(&m.types)));
    let subtype_hits = dlt_meta.and_then(|m| filter.subtypes.as_ref().map(|f| f.hit_ids(&m.subtypes)));
    let apid_hits = dlt_meta.and_then(|m| filter.apids.as_ref().map(|f| f.hit_ids(&m.apids)));
    let ctid_hits = dlt_meta.and_then(|m| filter.ctids.as_ref().map(|f| f.hit_ids(&m.ctids)));
    let context = FileScanContext {
        payload,
        file,
        display,
        encoding,
        doc_end: doc_end(payload),
    };
    let prescreen = Prescreen {
        tag_hits: tag_hits.as_ref(),
        marked: marked_snapshot.as_ref(),
        crash: crash_hits.as_ref(),
        ecus: ecu_hits.as_ref(),
        types: type_hits.as_ref(),
        subtypes: subtype_hits.as_ref(),
        apids: apid_hits.as_ref(),
        ctids: ctid_hits.as_ref(),
    };
    let thread_count = desired_threads(filter, row_count, threads);
    let rows = if thread_count <= 1 {
        scan_file_range(&context, &prescreen, filter, chunk, 0, row_count, stats)?
    } else {
        scan_file_parallel(&context, prescreen, filter, chunk, row_count, thread_count)?
    };
    Ok(ResultSet::from_rows(rows, doc_count))
}

struct FileScanContext<'a> {
    payload: &'a Payload,
    file: &'a File,
    display: &'a str,
    encoding: Encoding,
    doc_end: u64,
}

#[derive(Clone, Copy)]
struct Prescreen<'a> {
    tag_hits: Option<&'a HashSet<i32>>,
    marked: Option<&'a HashSet<u32>>,
    crash: Option<&'a HashSet<u32>>,
    ecus: Option<&'a HashSet<i32>>,
    types: Option<&'a HashSet<i32>>,
    subtypes: Option<&'a HashSet<i32>>,
    apids: Option<&'a HashSet<i32>>,
    ctids: Option<&'a HashSet<i32>>,
}

/// 并行门控：正文条件存在且非恒真，或启用了时间区间（需回读行首）时并行；
/// 测试可通过 `threads` 绕过阈值。
fn desired_threads(filter: &CompiledFilter, rows: usize, threads: Option<usize>) -> usize {
    let has_text = filter
        .msg
        .as_ref()
        .is_some_and(|msg| !msg.always_true)
        || filter.time_range.is_some();
    if !has_text || rows == 0 {
        return 1;
    }
    if let Some(threads) = threads {
        return threads.max(1).min(rows);
    }
    if rows < PARALLEL_MIN_ROWS {
        return 1;
    }
    std::thread::available_parallelism()
        .map(|count| count.get())
        .unwrap_or(1)
        .min(MAX_SCAN_THREADS)
        .min(rows)
        .max(1)
}

/// 把 `[start, end)` 按行均分成最多 `threads` 段。
fn block_ranges(start: u64, end: u64, threads: usize) -> Vec<(u64, u64)> {
    let total = end.saturating_sub(start);
    if total == 0 {
        return Vec::new();
    }
    let threads = threads.max(1).min(total as usize);
    let base = total / threads as u64;
    let remainder = (total % threads as u64) as usize;
    let mut ranges = Vec::with_capacity(threads);
    let mut cursor = start;
    for index in 0..threads {
        let len = base + if index < remainder { 1 } else { 0 };
        ranges.push((cursor, cursor + len));
        cursor += len;
    }
    ranges
}

/// 按块索引顺序拼接；遇第一个错误整体返回，不暴露部分结果。
fn merge_parts(parts: Vec<CoreResult<Vec<u32>>>) -> CoreResult<Vec<u32>> {
    let mut rows = Vec::new();
    for part in parts {
        rows.extend(part?);
    }
    Ok(rows)
}

fn scan_file_range(
    context: &FileScanContext,
    prescreen: &Prescreen,
    filter: &CompiledFilter,
    chunk: usize,
    start: usize,
    end: usize,
    stats: &mut ReadStats,
) -> CoreResult<Vec<u32>> {
    let payload = context.payload;
    let mut reader = ChunkReader::new(context.file, chunk.max(1), stats);
    let mut scratch = MatchScratch::new();
    let mut rows = Vec::new();
    for row in start..end {
        let level = payload.lvls.get(row).copied().unwrap_or(0);
        let minute = payload.minutes.get(row).copied().unwrap_or(255);
        let pid = payload.pids.get(row).copied().unwrap_or(-1);
        let tid = payload.tids.get(row).copied().unwrap_or(-1);
        let tag_id = payload.tag_ids.get(row).copied().unwrap_or(-1);
        if !precheck(
            filter,
            row as u32,
            level,
            minute,
            pid,
            tid,
            tag_id,
            prescreen,
            payload.dlt.as_ref().map(|m| (m, row)),
        ) {
            continue;
        }
        let offset = payload.offs.get(row).copied().unwrap_or(0).max(0) as u64;
        let len = payload.lens.get(row).copied().unwrap_or(0).max(0) as usize;
        if let Some(range) = &filter.time_range {
            if !time_range_hit(range, &mut reader, context.display, context.doc_end, offset, len)? {
                continue;
            }
        }
        if let Some(msg) = &filter.msg {
            let moff = payload.moff.get(row).copied().unwrap_or(0).max(0) as usize;
            let hit = msg_hit(
                msg,
                &mut reader,
                &mut scratch,
                context.display,
                context.encoding,
                context.doc_end,
                offset,
                len,
                moff,
            )?;
            if hit == msg.exclude {
                continue;
            }
        }
        rows.push(row as u32);
    }
    Ok(rows)
}

fn scan_file_parallel(
    context: &FileScanContext,
    prescreen: Prescreen,
    filter: &CompiledFilter,
    chunk: usize,
    row_count: usize,
    threads: usize,
) -> CoreResult<Vec<u32>> {
    let ranges = block_ranges(0, row_count as u64, threads);
    let parts = std::thread::scope(|scope| {
        let mut handles = Vec::with_capacity(ranges.len());
        for &(start, end) in &ranges {
            handles.push(scope.spawn(move || {
                let mut stats = ReadStats::default();
                scan_file_range(
                    context,
                    &prescreen,
                    filter,
                    chunk,
                    start as usize,
                    end as usize,
                    &mut stats,
                )
            }));
        }
        handles
            .into_iter()
            .map(|handle| handle.join().unwrap_or_else(|_| Err(CoreError::new(PANIC))))
            .collect::<Vec<_>>()
    });
    merge_parts(parts)
}

/// 时间区间判定：回读行首、取月日时分秒比较；无时间戳不命中，回读失败按读取错误。
fn time_range_hit(
    range: &CompiledTimeRange,
    reader: &mut ChunkReader<'_>,
    display: &str,
    doc_end: u64,
    offset: u64,
    len: usize,
) -> CoreResult<bool> {
    if len == 0 {
        return Ok(false);
    }
    let header_len = len.min(TIME_HEADER_MAX);
    let header = reader
        .read(offset, header_len, doc_end)
        .map_err(|e| io_error(display.to_string(), &e))?;
    let Some(fields) = parse::time_fields(header) else {
        return Ok(false);
    };
    let value = time_key(fields);
    Ok(range.from.map_or(true, |from| value >= from)
        && range.to.map_or(true, |to| value <= to))
}

/// 正文命中判定：两条扫描路径共用同一回读与匹配口径。
#[allow(clippy::too_many_arguments)]
fn msg_hit(
    msg: &CompiledMsg,
    reader: &mut ChunkReader<'_>,
    scratch: &mut MatchScratch,
    display: &str,
    encoding: Encoding,
    doc_end: u64,
    offset: u64,
    len: usize,
    moff: usize,
) -> CoreResult<bool> {
    if msg.always_true {
        return Ok(true);
    }
    if len == 0 {
        return Ok(msg.matches_with(&[], scratch));
    }
    if encoding == Encoding::Utf8 {
        // `Utf8` 保持既有「从正文起点只读切片」路径与 lossy 口径。
        let moff = moff.min(len);
        let body = reader
            .read(offset.saturating_add(moff as u64), len - moff, doc_end)
            .map_err(|e| io_error(display.to_string(), &e))?;
        Ok(msg.matches_with(body, scratch))
    } else {
        // `Gbk` 的 moff 在归一文本坐标系：整行解码后再裁正文。
        let raw = reader
            .read(offset, len, doc_end)
            .map_err(|e| io_error(display.to_string(), &e))?;
        let text = encoding.normalize(raw);
        let moff = moff.min(text.len());
        Ok(msg.matches_with(&text[moff..], scratch))
    }
}

fn doc_end(payload: &Payload) -> u64 {
    let mut end = 0u64;
    for row in 0..payload.row_count() {
        let offset = payload.offs.get(row).copied().unwrap_or(0).max(0) as u64;
        let len = payload.lens.get(row).copied().unwrap_or(0).max(0) as u64;
        end = end.max(offset.saturating_add(len));
    }
    end
}

#[derive(Default)]
#[allow(dead_code)]
struct ReadStats {
    reads: usize,
    bytes: usize,
    last_start: u64,
}

struct ChunkReader<'a> {
    file: &'a File,
    chunk: usize,
    buf: Vec<u8>,
    start: u64,
    end: u64,
    stats: &'a mut ReadStats,
}

impl<'a> ChunkReader<'a> {
    fn new(file: &'a File, chunk: usize, stats: &'a mut ReadStats) -> Self {
        Self {
            file,
            chunk,
            buf: Vec::new(),
            start: 0,
            end: 0,
            stats,
        }
    }

    fn read(&mut self, start: u64, len: usize, doc_end: u64) -> std::io::Result<&[u8]> {
        let end = start.saturating_add(len as u64);
        if start < self.start || end > self.end {
            let want = (len as u64).max(self.chunk as u64);
            let read_len = want.min(doc_end.saturating_sub(start)) as usize;
            self.buf.resize(read_len, 0);
            read_exact_at(self.file, &mut self.buf, start)?;
            self.start = start;
            self.end = start.saturating_add(read_len as u64);
            self.stats.reads += 1;
            self.stats.bytes += read_len;
            self.stats.last_start = start;
        }
        let offset = (start - self.start) as usize;
        let slice_end = offset.saturating_add(len);
        if slice_end > self.buf.len() {
            return Err(std::io::Error::new(
                std::io::ErrorKind::UnexpectedEof,
                "filter chunk",
            ));
        }
        Ok(&self.buf[offset..slice_end])
    }
}

#[cfg(test)]
fn scan_with_chunk(
    payload: &Payload,
    file: &File,
    display: &str,
    filter: &CompiledFilter,
    chunk: usize,
) -> CoreResult<ResultSet> {
    let mut stats = ReadStats::default();
    scan_inner(
        payload,
        file,
        display,
        filter,
        None,
        Encoding::Utf8,
        chunk,
        &mut stats,
    )
}

#[cfg(test)]
fn scan_with_chunk_stats(
    payload: &Payload,
    file: &File,
    display: &str,
    filter: &CompiledFilter,
    chunk: usize,
) -> (CoreResult<ResultSet>, ReadStats) {
    let mut stats = ReadStats::default();
    let result = scan_inner(
        payload,
        file,
        display,
        filter,
        None,
        Encoding::Utf8,
        chunk,
        &mut stats,
    );
    (result, stats)
}

#[cfg(test)]
fn scan_with_threads(
    payload: &Payload,
    file: &File,
    display: &str,
    filter: &CompiledFilter,
    threads: usize,
    chunk: usize,
) -> CoreResult<ResultSet> {
    let mut stats = ReadStats::default();
    scan_inner_with_threads(
        payload,
        file,
        display,
        filter,
        None,
        Encoding::Utf8,
        chunk,
        &mut stats,
        Some(threads),
    )
}

#[cfg(test)]
fn scan_live_with_threads(
    snapshot: &crate::segment::LiveSnapshot,
    file: &File,
    display: &str,
    filter: &CompiledFilter,
    encoding: Encoding,
    threads: Option<usize>,
) -> CoreResult<Vec<u32>> {
    scan_live_from_with_threads(snapshot, 0, u64::MAX, file, display, filter, encoding, threads)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::error::{INVALID_ARG, IO_ERROR};
    use crate::page::{encode_page, page_rows_for, PageRow};
    use crate::parse::parse_bytes;
    use std::path::{Path, PathBuf};
    use std::sync::atomic::{AtomicUsize, Ordering};

    static SEQ: AtomicUsize = AtomicUsize::new(0);

    fn temp_dir(name: &str) -> PathBuf {
        let seq = SEQ.fetch_add(1, Ordering::Relaxed);
        let dir = std::env::temp_dir().join(format!(
            "logcore-filter-{}-{}-{}",
            std::process::id(),
            name,
            seq
        ));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        dir
    }

    struct TestFile {
        dir: PathBuf,
        path: PathBuf,
        file: Option<std::fs::File>,
    }

    impl TestFile {
        fn new(name: &str, data: &[u8]) -> Self {
            let dir = temp_dir(name);
            let path = dir.join("a.log");
            std::fs::write(&path, data).unwrap();
            let file = std::fs::File::open(&path).unwrap();
            Self {
                dir,
                path,
                file: Some(file),
            }
        }

        fn file(&self) -> &std::fs::File {
            self.file.as_ref().unwrap()
        }

        fn path(&self) -> &Path {
            &self.path
        }

        fn dir(&self) -> &Path {
            &self.dir
        }
    }

    impl Drop for TestFile {
        fn drop(&mut self) {
            self.file.take();
            let _ = std::fs::remove_dir_all(&self.dir);
        }
    }

    fn expr(json: &str) -> FilterExpr {
        FilterExpr::from_json(json).unwrap()
    }

    fn compile(json: &str) -> CompiledFilter {
        FilterExpr::from_json(json).unwrap().compile().unwrap()
    }

    /// 与标记无关的单测统一走「无标记」薄封装；标记类用例显式调用 `super::scan`。
    fn scan(
        payload: &Payload,
        file: &std::fs::File,
        display: &str,
        filter: &CompiledFilter,
    ) -> CoreResult<ResultSet> {
        super::scan(payload, file, display, filter, None, Encoding::Utf8)
    }

    fn assert_invalid(json: &str, field: &str) {
        let err = FilterExpr::from_json(json).unwrap_err();
        assert_eq!(err.code, INVALID_ARG, "{json}");
        assert_eq!(
            err.params.get("field").and_then(|value| value.as_str()),
            Some(field),
            "{json}"
        );
    }

    fn rows(set: &ResultSet) -> Vec<u32> {
        (0..set.len()).map(|ord| set.doc_row(ord)).collect()
    }

    fn hits(values: &HashSet<i32>) -> Vec<i32> {
        let mut out: Vec<i32> = values.iter().copied().collect();
        out.sort_unstable();
        out
    }

    fn cols(
        lvls: &[u8],
        pids: &[i32],
        tids: &[i32],
        minutes: &[u8],
        tag_ids: &[i32],
        tags: &[&str],
    ) -> Payload {
        let n = lvls.len();
        Payload {
            offs: vec![0; n],
            lens: vec![0; n],
            moff: vec![0; n],
            minutes: minutes.to_vec(),
            pids: pids.to_vec(),
            tids: tids.to_vec(),
            lvls: lvls.to_vec(),
            tag_ids: tag_ids.to_vec(),
            tags: tags.iter().map(|tag| tag.to_string()).collect(),
            ..Default::default()
        }
    }

    fn tag_payload(tags: &[&str], tag_ids: &[i32]) -> Payload {
        let n = tag_ids.len();
        cols(
            &vec![3u8; n],
            &vec![1i32; n],
            &vec![1i32; n],
            &vec![0u8; n],
            tag_ids,
            tags,
        )
    }

    fn crash_entry(row: usize, kind: u8) -> crate::sidecar::CrashEntry {
        crate::sidecar::CrashEntry {
            row: row as i32,
            exc_id: -1,
            pkg_id: -1,
            pid: 1,
            tid: 1,
            kind,
        }
    }

    fn crash_cols(n: usize, crashes: &[(usize, u8)], pids: &[i32]) -> Payload {
        let mut payload = cols(
            &vec![3u8; n],
            pids,
            &vec![1i32; n],
            &vec![0u8; n],
            &vec![-1i32; n],
            &[],
        );
        payload.crashes = crashes
            .iter()
            .map(|&(row, kind)| crash_entry(row, kind))
            .collect();
        payload
    }

    fn scan_cols(payload: &Payload, filter: &CompiledFilter) -> ResultSet {
        let tf = TestFile::new("scan-cols", b"");
        scan(payload, tf.file(), "dummy", filter).unwrap()
    }

    fn lines_data(lines: &[&str]) -> Vec<u8> {
        let mut data = Vec::new();
        for line in lines {
            data.extend_from_slice(line.as_bytes());
            data.push(b'\n');
        }
        data
    }

    fn fixture(name: &str, data: &[u8]) -> (TestFile, Payload) {
        let tf = TestFile::new(name, data);
        let payload = parse_bytes(data);
        (tf, payload)
    }

    fn body_start(payload: &Payload, row: usize) -> u64 {
        payload.offs[row].max(0) as u64 + payload.moff[row].max(0) as u64
    }

    fn forward_ord(set: &ResultSet, start: u32) -> Option<usize> {
        match set {
            ResultSet::Identity { rows } => {
                if start < *rows {
                    Some(start as usize)
                } else {
                    None
                }
            }
            ResultSet::Rows(rows) => {
                let at = rows.partition_point(|&row| row < start);
                if at == rows.len() {
                    None
                } else {
                    Some(at)
                }
            }
        }
    }

    fn forward_page(
        set: &ResultSet,
        payload: &Payload,
        start: u32,
        count: usize,
    ) -> Vec<PageRow> {
        match forward_ord(set, start) {
            Some(ord) => page_rows_for(set, payload, None, ord, count),
            None => Vec::new(),
        }
    }

    fn page_bytes(
        set: &ResultSet,
        payload: &Payload,
        file: &std::fs::File,
        ord: usize,
        count: usize,
    ) -> Vec<u8> {
        let rows = page_rows_for(set, payload, None, ord, count);
        let mut entries = Vec::new();
        for row in rows {
            let index = row.doc_row as usize;
            let offset = payload.offs[index].max(0) as u64;
            let len = payload.lens[index].max(0) as usize;
            let mut text = vec![0u8; len];
            crate::identity::read_exact_at(file, &mut text, offset).unwrap();
            entries.push(row.with_text(text));
        }
        encode_page(&entries, ord as u32)
    }

    fn ten_rows(name: &str) -> (TestFile, Vec<u8>, Payload) {
        let lines: Vec<String> = (0..10)
            .map(|i| format!("11-14 12:00:{:02}.123  100  200 I T: line {i}", i))
            .collect();
        let refs: Vec<&str> = lines.iter().map(String::as_str).collect();
        let data = lines_data(&refs);
        let (tf, payload) = fixture(name, &data);
        (tf, data, payload)
    }

    #[test]
    fn filter_expr_defaults_are_empty() {
        let parsed = expr("{}");
        assert!(parsed.normalized_is_empty());
        assert!(parsed.compile().unwrap().is_identity());
        let default = FilterExpr::default();
        assert!(default.normalized_is_empty());
        assert!(default.compile().unwrap().is_identity());
    }

    #[test]
    fn filter_expr_parses_full_expression() {
        let parsed = expr(
            r#"{
                "levels":[3,4],
                "pids":{"values":[100],"exclude":true},
                "tids":{"values":[200]},
                "minutes":[0,30],
                "tags":{"values":["Activity"],"match":"substring","op":"or","case":false,"exclude":false},
                "msg":{"values":["started"],"mode":"substring","op":"and","case":false,"exclude":false}
            }"#,
        );
        assert_eq!(parsed.levels, Some(vec![3, 4]));
        assert_eq!(parsed.minutes, Some(vec![0, 30]));
        assert_eq!(parsed.pids.as_ref().unwrap().values, vec![100]);
        assert!(parsed.pids.as_ref().unwrap().exclude);
        assert_eq!(parsed.tids.as_ref().unwrap().values, vec![200]);
        let tags = parsed.tags.as_ref().unwrap();
        assert_eq!(tags.values[0].as_str(), "Activity");
        assert_eq!(tags.match_mode.as_deref(), Some("substring"));
        assert_eq!(tags.op.as_deref(), Some("or"));
        assert!(!tags.case);
        assert!(!tags.exclude);
        let msg = parsed.msg.as_ref().unwrap();
        assert_eq!(msg.values[0].as_str(), "started");
        assert_eq!(msg.mode.as_deref(), Some("substring"));
        assert_eq!(msg.op.as_deref(), Some("and"));
        assert!(!msg.case);
        assert!(!msg.exclude);
    }

    #[test]
    fn filter_expr_parses_tag_exact_match() {
        let parsed = expr(r#"{"tags":{"values":["Alpha"],"match":"exact"}}"#);
        assert_eq!(
            parsed.tags.as_ref().unwrap().match_mode.as_deref(),
            Some("exact")
        );
    }

    #[test]
    fn filter_expr_default_match_op_mode() {
        let parsed = expr(r#"{"tags":{"values":["A"]},"msg":{"values":["x"]}}"#);
        let tags = parsed.tags.as_ref().unwrap();
        assert!(tags.match_mode.is_none());
        assert!(tags.op.is_none());
        assert!(!tags.case);
        assert!(!tags.exclude);
        let msg = parsed.msg.as_ref().unwrap();
        assert!(msg.mode.is_none());
        assert!(msg.op.is_none());
        assert!(!msg.case);
        assert!(!msg.exclude);

        let compiled = parsed.compile().unwrap();
        let tags = compiled.tags.as_ref().unwrap();
        assert_eq!(tags.match_mode, MatchMode::Substring);
        assert_eq!(tags.op, BoolOp::Or);
        let msg = compiled.msg.as_ref().unwrap();
        assert_eq!(msg.op, BoolOp::And);
        assert!(!msg.always_true);
    }

    #[test]
    fn filter_expr_rejects_unknown_field() {
        assert_invalid(r#"{"foo":1}"#, "filter");
    }

    #[test]
    fn filter_expr_rejects_type_mismatch() {
        assert_invalid(r#"{"levels":"3"}"#, "filter");
    }

    #[test]
    fn filter_expr_rejects_unsupported_category() {
        assert_invalid(r#"{"marked":[1]}"#, "filter");
    }

    #[test]
    fn filter_expr_rejects_unknown_op() {
        assert_invalid(r#"{"tags":{"values":["A"],"op":"xor"}}"#, "tags.op");
        assert_invalid(r#"{"msg":{"values":["x"],"op":"xor"}}"#, "msg.op");
    }

    #[test]
    fn filter_expr_rejects_unknown_tag_match() {
        assert_invalid(r#"{"tags":{"values":["A"],"match":"prefix"}}"#, "tags.match");
    }

    #[test]
    fn filter_expr_rejects_unknown_mode() {
        assert_invalid(r#"{"msg":{"values":["x"],"mode":"word"}}"#, "msg.mode");
    }

    #[test]
    fn filter_expr_rejects_minute_out_of_range() {
        assert_invalid(r#"{"minutes":[60]}"#, "minutes");
        assert_invalid(r#"{"minutes":[300]}"#, "minutes");
    }

    #[test]
    fn filter_expr_rejects_level_out_of_range() {
        assert_invalid(r#"{"levels":[0]}"#, "levels");
        assert_invalid(r#"{"levels":[8]}"#, "levels");
        assert_invalid(r#"{"levels":[300]}"#, "levels");
    }

    #[test]
    fn filter_expr_parses_crash_condition() {
        let parsed = expr(r#"{"crashKinds":[0,2]}"#);
        assert_eq!(parsed.crash_kinds, Some(vec![0, 2]));
        let compiled = parsed.compile().unwrap();
        assert_eq!(compiled.crash_kinds, Some([true, false, true, false]));
    }

    #[test]
    fn filter_expr_crash_out_of_range_rejected() {
        assert_invalid(r#"{"crashKinds":[4]}"#, "crashKinds");
        assert_invalid(r#"{"crashKinds":[-1]}"#, "crashKinds");
    }

    #[test]
    fn filter_expr_empty_crash_disabled() {
        let parsed = expr(r#"{"crashKinds":[]}"#);
        assert!(parsed.normalized_is_empty());
        assert!(parsed.compile().unwrap().is_identity());
    }

    #[test]
    fn filter_expr_all_crash_kinds_not_identity() {
        let parsed = expr(r#"{"crashKinds":[0,1,2,3]}"#);
        assert!(!parsed.normalized_is_empty());
        let compiled = parsed.compile().unwrap();
        assert!(!compiled.is_identity());
        assert_eq!(compiled.crash_kinds, Some([true, true, true, true]));
    }

    #[test]
    fn filter_expr_rejects_negative_pid_tid() {
        assert_invalid(r#"{"pids":{"values":[-1]}}"#, "pids.values");
        assert_invalid(r#"{"tids":{"values":[-2]}}"#, "tids.values");
    }

    #[test]
    fn filter_expr_rejects_empty_tag_value() {
        assert_invalid(r#"{"tags":{"values":[""]}}"#, "tags.values");
    }

    #[test]
    fn compile_levels_all_equivalent_to_disabled() {
        let compiled = compile(r#"{"levels":[1,2,3,4,5,6,7]}"#);
        assert!(compiled.is_identity());
        assert!(compiled.levels.is_none());
    }

    #[test]
    fn compile_empty_pid_tid_disabled() {
        let compiled = compile(r#"{"pids":{"values":[]},"tids":{"values":[],"exclude":true}}"#);
        assert!(compiled.is_identity());
        assert!(compiled.pids.is_none());
        assert!(compiled.tids.is_none());
    }

    #[test]
    fn compile_tag_exact_and_distinct_values_empty() {
        let compiled =
            compile(r#"{"tags":{"values":["Alpha","Beta"],"match":"exact","op":"and"}}"#);
        let dict = vec!["Alpha".to_string()];
        let hit_ids = compiled.tags.as_ref().unwrap().hit_ids(&dict);
        assert!(hit_ids.is_empty());
    }

    #[test]
    fn compile_tag_exact_and_case_fold_equivalent_hits() {
        let compiled =
            compile(r#"{"tags":{"values":["Alpha","alpha"],"match":"exact","op":"and"}}"#);
        let dict = vec!["Alpha".to_string()];
        let hit_ids = compiled.tags.as_ref().unwrap().hit_ids(&dict);
        assert_eq!(hits(&hit_ids), vec![0]);
    }

    #[test]
    fn compile_tag_substring_case_fold() {
        let compiled =
            compile(r#"{"tags":{"values":["manager"],"match":"substring","op":"or"}}"#);
        let dict = vec!["ActivityManager".to_string()];
        let hit_ids = compiled.tags.as_ref().unwrap().hit_ids(&dict);
        assert_eq!(hits(&hit_ids), vec![0]);
    }

    #[test]
    fn compile_tag_exact_case_fold() {
        let compiled = compile(r#"{"tags":{"values":["alpha"],"match":"exact","op":"or"}}"#);
        let dict = vec!["Alpha".to_string()];
        let hit_ids = compiled.tags.as_ref().unwrap().hit_ids(&dict);
        assert_eq!(hits(&hit_ids), vec![0]);
    }

    #[test]
    fn filter_empty_returns_identity() {
        let payload = cols(&[1, 2], &[1, 2], &[1, 2], &[0, 1], &[-1, -1], &[]);
        let set = scan_cols(&payload, &compile("{}"));
        assert_eq!(set, ResultSet::identity(2));
        assert_eq!(rows(&set), vec![0, 1]);
    }

    #[test]
    fn filter_level_all_levels_keeps_unknown_level_row() {
        let payload = cols(
            &[1, 2, 3, 4, 5, 6, 7, 0],
            &[1; 8],
            &[1; 8],
            &[0; 8],
            &[-1; 8],
            &[],
        );
        let set = scan_cols(&payload, &compile(r#"{"levels":[1,2,3,4,5,6,7]}"#));
        assert_eq!(set, ResultSet::identity(8));
        assert_eq!(rows(&set), (0u32..8).collect::<Vec<_>>());
    }

    #[test]
    fn filter_level_set_any() {
        let payload = cols(&[2, 3, 5], &[1; 3], &[1; 3], &[0; 3], &[-1; 3], &[]);
        let set = scan_cols(&payload, &compile(r#"{"levels":[2,5]}"#));
        assert_eq!(rows(&set), vec![0, 2]);
    }

    #[test]
    fn crash_filter_only_selected_kind() {
        let payload = crash_cols(3, &[(0, 0), (1, 2)], &[1; 3]);
        let set = scan_cols(&payload, &compile(r#"{"crashKinds":[0]}"#));
        assert_eq!(rows(&set), vec![0]);
    }

    #[test]
    fn crash_filter_multiple_kinds() {
        let payload = crash_cols(3, &[(0, 0), (1, 1), (2, 2)], &[1; 3]);
        let set = scan_cols(&payload, &compile(r#"{"crashKinds":[0,2]}"#));
        assert_eq!(rows(&set), vec![0, 2]);
    }

    #[test]
    fn crash_filter_all_kinds_only_crash_rows() {
        let payload = crash_cols(4, &[(0, 0), (2, 3)], &[1; 4]);
        let set = scan_cols(&payload, &compile(r#"{"crashKinds":[0,1,2,3]}"#));
        assert_eq!(rows(&set), vec![0, 2]);
        assert_ne!(set, ResultSet::identity(4));
    }

    #[test]
    fn crash_filter_and_with_pid() {
        let payload = crash_cols(2, &[(0, 0), (1, 0)], &[100, 200]);
        let set = scan_cols(
            &payload,
            &compile(r#"{"crashKinds":[0],"pids":{"values":[100]}}"#),
        );
        assert_eq!(rows(&set), vec![0]);
    }

    #[test]
    fn crash_filter_empty_set_identity() {
        let payload = crash_cols(2, &[(0, 0)], &[1; 2]);
        let set = scan_cols(&payload, &compile(r#"{"crashKinds":[]}"#));
        assert_eq!(set, ResultSet::identity(2));
    }

    #[test]
    fn crash_filter_no_crash_rows_empty() {
        let payload = crash_cols(3, &[], &[1; 3]);
        let set = scan_cols(&payload, &compile(r#"{"crashKinds":[0]}"#));
        assert_eq!(set.len(), 0);
    }

    #[test]
    fn crash_filter_matches_across_chunks() {
        let payload = crash_cols(4, &[(0, 0), (3, 2)], &[1; 4]);
        let filter = compile(r#"{"crashKinds":[0,2]}"#);
        let tf = TestFile::new("crash-chunk", b"");
        let chunked = scan_with_chunk(&payload, tf.file(), "dummy", &filter, 1).unwrap();
        let whole = scan_cols(&payload, &filter);
        assert_eq!(chunked, whole);
        assert_eq!(rows(&chunked), vec![0, 3]);
    }

    #[test]
    fn crash_filter_gbk_normalized_rows() {
        let payload = crash_cols(2, &[(1, 0)], &[1; 2]);
        let filter = compile(r#"{"crashKinds":[0]}"#);
        let tf = TestFile::new("crash-gbk", b"");
        let set = super::scan(
            &payload,
            tf.file(),
            "dummy",
            &filter,
            None,
            Encoding::Gbk,
        )
        .unwrap();
        assert_eq!(rows(&set), vec![1]);
    }

    #[test]
    fn filter_pid_exclude_keeps_unknown_pid() {
        let payload = cols(&[3; 3], &[100, 200, -1], &[1; 3], &[0; 3], &[-1; 3], &[]);
        let set = scan_cols(
            &payload,
            &compile(r#"{"pids":{"values":[100],"exclude":true}}"#),
        );
        assert_eq!(rows(&set), vec![1, 2]);
    }

    #[test]
    fn filter_tid_exclude_keeps_unknown_tid() {
        let payload = cols(&[3; 3], &[1; 3], &[100, 200, -1], &[0; 3], &[-1; 3], &[]);
        let set = scan_cols(
            &payload,
            &compile(r#"{"tids":{"values":[100],"exclude":true}}"#),
        );
        assert_eq!(rows(&set), vec![1, 2]);
    }

    #[test]
    fn filter_minute_skips_missing_timestamp() {
        let payload = cols(&[3; 3], &[1; 3], &[1; 3], &[30, 255, 30], &[-1; 3], &[]);
        let set = scan_cols(&payload, &compile(r#"{"minutes":[30]}"#));
        assert_eq!(rows(&set), vec![0, 2]);
    }

    #[test]
    fn filter_conditions_are_anded() {
        let payload = cols(
            &[5, 5, 3],
            &[100, 200, 100],
            &[1, 1, 1],
            &[0, 0, 0],
            &[-1, -1, -1],
            &[],
        );
        let set = scan_cols(
            &payload,
            &compile(r#"{"levels":[5],"pids":{"values":[100]}}"#),
        );
        assert_eq!(rows(&set), vec![0]);
    }

    #[test]
    fn filter_tag_substring_or() {
        let payload = tag_payload(&["ActivityManager", "WindowManager", "Other"], &[0, 1, 2]);
        let set = scan_cols(
            &payload,
            &compile(r#"{"tags":{"values":["Manager"],"match":"substring","op":"or"}}"#),
        );
        assert_eq!(rows(&set), vec![0, 1]);
    }

    #[test]
    fn filter_tag_substring_and() {
        let payload = tag_payload(&["ActivityManager"], &[0]);
        let set = scan_cols(
            &payload,
            &compile(r#"{"tags":{"values":["Activity","Manager"],"match":"substring","op":"and"}}"#),
        );
        assert_eq!(rows(&set), vec![0]);
    }

    #[test]
    fn filter_tag_exact_or() {
        let payload = tag_payload(&["ActivityManager", "WindowManager"], &[0, 1]);
        let set = scan_cols(
            &payload,
            &compile(
                r#"{"tags":{"values":["ActivityManager","WindowManager"],"match":"exact","op":"or"}}"#,
            ),
        );
        assert_eq!(rows(&set), vec![0, 1]);
    }

    #[test]
    fn filter_tag_exact_all_values_empty() {
        let payload = tag_payload(&["Alpha"], &[0]);
        let set = scan_cols(
            &payload,
            &compile(r#"{"tags":{"values":["Alpha","Beta"],"match":"exact","op":"and"}}"#),
        );
        assert!(rows(&set).is_empty());
    }

    #[test]
    fn filter_tag_exact_and_case_fold_equivalent_hits() {
        let payload = tag_payload(&["Alpha"], &[0]);
        let set = scan_cols(
            &payload,
            &compile(r#"{"tags":{"values":["Alpha","alpha"],"match":"exact","op":"and"}}"#),
        );
        assert_eq!(rows(&set), vec![0]);
    }

    #[test]
    fn filter_tag_exclude_keeps_missing_tag() {
        let payload = tag_payload(&["ActivityManager"], &[0, -1]);
        let include = scan_cols(
            &payload,
            &compile(r#"{"tags":{"values":["ActivityManager"]}}"#),
        );
        assert_eq!(rows(&include), vec![0], "启用时无 tag 记录不命中");
        let exclude = scan_cols(
            &payload,
            &compile(r#"{"tags":{"values":["ActivityManager"],"exclude":true}}"#),
        );
        assert_eq!(rows(&exclude), vec![1]);
    }

    #[test]
    fn filter_tag_exclude_removes_hit() {
        let payload = tag_payload(&["ActivityManager", "WindowManager"], &[0, 1]);
        let set = scan_cols(
            &payload,
            &compile(r#"{"tags":{"values":["ActivityManager"],"exclude":true}}"#),
        );
        assert_eq!(rows(&set), vec![1]);
    }

    #[test]
    fn filter_tag_case_insensitive() {
        let payload = tag_payload(&["ActivityManager"], &[0]);
        let set = scan_cols(
            &payload,
            &compile(r#"{"tags":{"values":["manager"],"match":"substring"}}"#),
        );
        assert_eq!(rows(&set), vec![0]);
    }

    #[test]
    fn filter_tag_exact_case_fold() {
        let payload = tag_payload(&["Alpha"], &[0]);
        let set = scan_cols(
            &payload,
            &compile(r#"{"tags":{"values":["alpha"],"match":"exact"}}"#),
        );
        assert_eq!(rows(&set), vec![0]);
    }

    #[test]
    fn filter_result_rows_ascending_unique() {
        let payload = cols(&[3; 5], &[100; 5], &[1; 5], &[0; 5], &[-1; 5], &[]);
        let set = scan_cols(&payload, &compile(r#"{"pids":{"values":[100]}}"#));
        let result_rows = rows(&set);
        assert_eq!(result_rows, vec![0, 1, 2, 3, 4]);
        assert!(result_rows.windows(2).all(|pair| pair[0] < pair[1]));
    }

    #[test]
    fn filter_result_contains_only_records() {
        let data = lines_data(&[
            "--------- beginning of main",
            "11-14 12:00:01.123  100  200 I T: a",
            "",
            "11-14 12:00:02.123  100  200 I T: b",
        ]);
        let (tf, payload) = fixture("records", &data);
        assert_eq!(payload.row_count(), 2, "横幅与空行不成记录");
        let set = scan(
            &payload,
            tf.file(),
            "records",
            &compile(r#"{"pids":{"values":[100]}}"#),
        )
        .unwrap();
        assert_eq!(rows(&set), vec![0, 1]);
    }

    #[test]
    fn filter_no_hit_returns_empty_rows() {
        let payload = cols(&[3; 2], &[100, 200], &[1; 2], &[0; 2], &[-1; 2], &[]);
        let set = scan_cols(&payload, &compile(r#"{"pids":{"values":[999]}}"#));
        assert!(rows(&set).is_empty());
    }

    #[test]
    fn marked_only_absent_and_false_equivalent() {
        let payload = cols(&[3; 3], &[1; 3], &[1; 3], &[0; 3], &[-1; 3], &[]);
        let tf = TestFile::new("marked-absent", b"");
        let marks = Marks::new();
        marks.mark(1);
        let absent = super::scan(&payload, tf.file(), "marked", &compile("{}"), Some(&marks), Encoding::Utf8).unwrap();
        let disabled = super::scan(
            &payload,
            tf.file(),
            "marked",
            &compile(r#"{"markedOnly":false}"#),
            Some(&marks),
            Encoding::Utf8,
        )
        .unwrap();
        assert_eq!(absent, ResultSet::identity(3));
        assert_eq!(disabled, ResultSet::identity(3), "Some(false) 归一为未启用");
        assert!(expr(r#"{"markedOnly":false}"#).normalized_is_empty());
        assert!(!expr(r#"{"markedOnly":true}"#).normalized_is_empty());
    }

    #[test]
    fn marked_only_true_filters() {
        let payload = cols(&[3; 4], &[1; 4], &[1; 4], &[0; 4], &[-1; 4], &[]);
        let tf = TestFile::new("marked-true", b"");
        let marks = Marks::new();
        marks.mark(0);
        marks.mark(2);
        let filter = compile(r#"{"markedOnly":true}"#);
        assert!(!filter.is_identity());
        let set = super::scan(&payload, tf.file(), "marked", &filter, Some(&marks), Encoding::Utf8).unwrap();
        assert_eq!(rows(&set), vec![0, 2]);
    }

    #[test]
    fn marked_only_combines_with_other_conditions() {
        let payload = cols(&[3; 4], &[100, 200, 100, 200], &[1; 4], &[0; 4], &[-1; 4], &[]);
        let tf = TestFile::new("marked-and", b"");
        let marks = Marks::new();
        marks.mark(0);
        marks.mark(1);
        marks.mark(2);
        let filter = compile(r#"{"markedOnly":true,"pids":{"values":[100]}}"#);
        let set = super::scan(&payload, tf.file(), "marked", &filter, Some(&marks), Encoding::Utf8).unwrap();
        assert_eq!(rows(&set), vec![0, 2], "标记与结构化条件取交集");
    }

    #[test]
    fn marked_only_membership_frozen() {
        let payload = cols(&[3; 4], &[1; 4], &[1; 4], &[0; 4], &[-1; 4], &[]);
        let tf = TestFile::new("marked-frozen", b"");
        let marks = Marks::new();
        marks.mark(1);
        let filter = compile(r#"{"markedOnly":true}"#);
        let first = super::scan(&payload, tf.file(), "marked", &filter, Some(&marks), Encoding::Utf8).unwrap();
        assert_eq!(rows(&first), vec![1]);
        marks.mark(3);
        marks.unmark(1);
        assert_eq!(rows(&first), vec![1], "结果集不随标记变化");
        let second = super::scan(&payload, tf.file(), "marked", &filter, Some(&marks), Encoding::Utf8).unwrap();
        assert_eq!(rows(&second), vec![3], "重新扫描取新快照");
    }

    #[test]
    fn marked_only_empty_set() {
        let payload = cols(&[3; 3], &[1; 3], &[1; 3], &[0; 3], &[-1; 3], &[]);
        let tf = TestFile::new("marked-empty", b"");
        let filter = compile(r#"{"markedOnly":true}"#);
        let none = super::scan(&payload, tf.file(), "marked", &filter, None, Encoding::Utf8).unwrap();
        assert!(rows(&none).is_empty(), "无标记来源时按空集合");
        let empty = super::scan(
            &payload,
            tf.file(),
            "marked",
            &filter,
            Some(&Marks::new()),
            Encoding::Utf8,
        )
        .unwrap();
        assert!(rows(&empty).is_empty());
    }

    #[test]
    fn marked_only_non_bool_rejected() {
        assert_invalid(r#"{"markedOnly":"yes"}"#, "filter");
        assert_invalid(r#"{"markedOnly":1}"#, "filter");
    }

    #[test]
    fn filter_text_spans_chunk_boundary() {
        let data = lines_data(&[
            "11-14 12:00:01.123  1  2 I T: ab",
            "11-14 12:00:02.123  1  2 I T: abcdefghijklmnop",
        ]);
        let (tf, payload) = fixture("chunk-boundary", &data);
        let first = body_start(&payload, 0);
        let second = body_start(&payload, 1);
        assert!(
            second < first + 40 && second + 16 > first + 40,
            "样本应跨 40 字节块边界"
        );
        let filter = compile(r#"{"msg":{"values":["abcdefghijklmnop"]}}"#);
        let (result, stats) =
            scan_with_chunk_stats(&payload, tf.file(), "chunk-boundary", &filter, 40);
        assert_eq!(rows(&result.unwrap()), vec![1]);
        assert_eq!(stats.reads, 2, "第一块跨到第二行正文，需二次读取");
    }

    #[test]
    fn filter_text_sparse_candidates_skip_gaps() {
        let data = lines_data(&[
            "11-14 12:00:00.000  1  2 E T: needle",
            "11-14 12:00:01.000  1  2 I T: x",
            "11-14 12:00:02.000  1  2 I T: x",
            "11-14 12:00:03.000  1  2 I T: x",
            "11-14 12:00:04.000  1  2 I T: x",
            "11-14 12:00:05.000  1  2 I T: x",
            "11-14 12:00:06.000  1  2 E T: needle",
        ]);
        let (tf, payload) = fixture("sparse", &data);
        let filter = compile(r#"{"levels":[5],"msg":{"values":["needle"]}}"#);
        let (result, stats) = scan_with_chunk_stats(&payload, tf.file(), "sparse", &filter, 8);
        assert_eq!(rows(&result.unwrap()), vec![0, 6]);
        assert_eq!(stats.reads, 2, "只读命中候选，跳过中间间隔");
    }

    #[test]
    fn filter_text_row_larger_than_chunk() {
        let data = lines_data(&["11-14 12:00:00.000  1  2 I T: abcdefghijklmnopqrstuvwxyz"]);
        let (tf, payload) = fixture("large-row", &data);
        let filter = compile(r#"{"msg":{"values":["mnop"]}}"#);
        let (result, stats) = scan_with_chunk_stats(&payload, tf.file(), "large-row", &filter, 8);
        assert_eq!(rows(&result.unwrap()), vec![0]);
        assert_eq!(stats.reads, 1);
        assert!(stats.bytes >= 26, "行大于块时按行长度读取");
    }

    #[test]
    fn filter_text_last_row_with_default_chunk() {
        let data = lines_data(&["11-14 12:00:00.000  1  2 I T: tail"]);
        let (tf, payload) = fixture("last-row", &data);
        let filter = compile(r#"{"msg":{"values":["tail"]}}"#);
        let (result, stats) =
            scan_with_chunk_stats(&payload, tf.file(), "last-row", &filter, DEFAULT_CHUNK_BYTES);
        assert_eq!(rows(&result.unwrap()), vec![0]);
        assert_eq!(stats.reads, 1);
        assert_eq!(stats.bytes, 4, "末行按 doc_end 截断，不越界读");
    }

    #[test]
    fn filter_text_reads_message_slice_only() {
        let data = lines_data(&["11-14 12:00:00.000  1  2 I Tag: body"]);
        let (tf, payload) = fixture("slice", &data);
        let filter = compile(r#"{"msg":{"values":["body"]}}"#);
        let expected_start = body_start(&payload, 0);
        let (result, stats) = scan_with_chunk_stats(&payload, tf.file(), "slice", &filter, 1);
        assert_eq!(rows(&result.unwrap()), vec![0]);
        assert_eq!(stats.last_start, expected_start, "从正文起点读，不读头部");
        assert_eq!(stats.bytes, 4);
    }

    #[test]
    fn filter_chunk_size_does_not_change_result() {
        let data = lines_data(&[
            "11-14 12:00:00.000  1  2 I T: hit",
            "11-14 12:00:01.000  1  2 I T: miss",
            "11-14 12:00:02.000  1  2 I T: hit again",
        ]);
        let (tf, payload) = fixture("chunk-size", &data);
        let filter = compile(r#"{"msg":{"values":["hit"]}}"#);
        let default = scan(&payload, tf.file(), "chunk-size", &filter).unwrap();
        let tiny = scan_with_chunk(&payload, tf.file(), "chunk-size", &filter, 1).unwrap();
        assert_eq!(default, tiny);
        assert_eq!(rows(&default), vec![0, 2]);
    }

    #[test]
    fn filter_parallel_matches_serial() {
        let lines: Vec<String> = (0..50)
            .map(|i| {
                let body = if i % 4 == 0 {
                    format!("error {i}")
                } else {
                    format!("ok {i}")
                };
                format!("11-14 12:00:{:02}.000  100  200 I Tag: {body}", i % 60)
            })
            .collect();
        let refs: Vec<&str> = lines.iter().map(String::as_str).collect();
        let data = lines_data(&refs);
        let (tf, payload) = fixture("parallel", &data);
        for json in [
            r#"{"msg":{"values":["error"]}}"#,
            r#"{"msg":{"values":["error","ok"],"op":"and"}}"#,
            r#"{"msg":{"values":["error","0"],"op":"and"}}"#,
            r#"{"msg":{"values":["ERROR"],"case":false}}"#,
        ] {
            let filter = compile(json);
            let serial = rows(&scan(&payload, tf.file(), "parallel", &filter).unwrap());
            for threads in [1usize, 2, 3, 16] {
                for chunk in [1usize, DEFAULT_CHUNK_BYTES] {
                    let set = scan_with_threads(
                        &payload,
                        tf.file(),
                        "parallel",
                        &filter,
                        threads,
                        chunk,
                    )
                    .unwrap();
                    assert_eq!(
                        rows(&set),
                        serial,
                        "{json} threads={threads} chunk={chunk}"
                    );
                }
            }
        }
    }

    #[test]
    fn filter_parallel_error_is_deterministic() {
        let lines: Vec<String> = (0..8)
            .map(|i| format!("11-14 12:00:00.000  100  200 I Tag: needle {i}"))
            .collect();
        let refs: Vec<&str> = lines.iter().map(String::as_str).collect();
        let data = lines_data(&refs);
        let (tf, payload) = fixture("parallel-error", &data);
        let cut = body_start(&payload, 7) + 1;
        {
            let file = std::fs::OpenOptions::new()
                .write(true)
                .open(tf.path())
                .unwrap();
            file.set_len(cut).unwrap();
        }
        let filter = compile(r#"{"msg":{"values":["needle"]}}"#);
        let mut baseline = None;
        for _ in 0..5 {
            let err = scan_with_threads(
                &payload,
                tf.file(),
                "parallel-error.log",
                &filter,
                4,
                1,
            )
            .err()
            .expect("expected IO error");
            assert_eq!(err.code, IO_ERROR);
            match &baseline {
                None => baseline = Some(err.params.clone()),
                Some(first) => assert_eq!(first, &err.params),
            }
        }
    }

    #[test]
    fn filter_structured_only_skips_text_read() {
        let payload = cols(&[3; 3], &[100, 200, 100], &[1; 3], &[0; 3], &[-1; 3], &[]);
        let filter = compile(r#"{"pids":{"values":[100]}}"#);
        let tf = TestFile::new("structured", b"");
        let (result, stats) =
            scan_with_chunk_stats(&payload, tf.file(), "structured", &filter, DEFAULT_CHUNK_BYTES);
        assert_eq!(rows(&result.unwrap()), vec![0, 2]);
        assert_eq!(stats.reads, 0);
    }

    #[test]
    fn filter_msg_scope_ignores_header() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I ActivityManager: hello"]);
        let (tf, payload) = fixture("scope", &data);
        let header_only = compile(r#"{"msg":{"values":["ActivityManager"]}}"#);
        assert!(rows(&scan(&payload, tf.file(), "scope", &header_only).unwrap()).is_empty());
        let body = compile(r#"{"msg":{"values":["hello"]}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "scope", &body).unwrap()),
            vec![0]
        );
    }

    #[test]
    fn filter_msg_empty_body_with_empty_needle() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I Tag: "]);
        let (tf, payload) = fixture("empty-body-empty-needle", &data);
        let filter = compile(r#"{"msg":{"values":[""]}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "empty", &filter).unwrap()),
            vec![0]
        );
    }

    #[test]
    fn filter_msg_empty_body_with_nonempty_needle() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I Tag: "]);
        let (tf, payload) = fixture("empty-body-nonempty-needle", &data);
        let filter = compile(r#"{"msg":{"values":["started"]}}"#);
        assert!(rows(&scan(&payload, tf.file(), "empty", &filter).unwrap()).is_empty());
    }

    #[test]
    fn filter_msg_empty_needle_and_mode_skips() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I Tag: hello needle"]);
        let (tf, payload) = fixture("empty-and", &data);
        let filter = compile(r#"{"msg":{"values":["","needle"],"op":"and"}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "empty-and", &filter).unwrap()),
            vec![0]
        );
    }

    #[test]
    fn filter_msg_continuation_matches_itself() {
        let data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: parent",
            "    Foo.bar",
        ]);
        let (tf, payload) = fixture("continuation", &data);
        let filter = compile(r#"{"msg":{"values":["Foo.bar"]}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "continuation", &filter).unwrap()),
            vec![1]
        );
    }

    #[test]
    fn filter_msg_case_sensitive() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I Tag: PLAIN"]);
        let (tf, payload) = fixture("case-sensitive", &data);
        let lower = compile(r#"{"msg":{"values":["plain"],"case":true}}"#);
        assert!(rows(&scan(&payload, tf.file(), "case", &lower).unwrap()).is_empty());
        let exact = compile(r#"{"msg":{"values":["PLAIN"],"case":true}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "case", &exact).unwrap()),
            vec![0]
        );
    }

    #[test]
    fn filter_msg_case_insensitive_ascii() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I Tag: Plain ASCII"]);
        let (tf, payload) = fixture("case-insensitive", &data);
        for needle in ["plain", "PLAIN", "PlAiN"] {
            let filter = compile(&format!(r#"{{"msg":{{"values":["{needle}"]}}}}"#));
            assert_eq!(
                rows(&scan(&payload, tf.file(), "case", &filter).unwrap()),
                vec![0],
                "{needle}"
            );
        }
    }

    #[test]
    fn filter_msg_eszett_equivalent() {
        let data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: Straße",
            "11-14 12:00:01.000  100  200 I Tag: ẞ",
        ]);
        let (tf, payload) = fixture("eszett", &data);
        let filter = compile(r#"{"msg":{"values":["ß"]}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "eszett", &filter).unwrap()),
            vec![0, 1]
        );
    }

    #[test]
    fn filter_msg_kelvin_sign_folds_to_ascii() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I Tag: k"]);
        let (tf, payload) = fixture("kelvin", &data);
        let filter = compile(r#"{"msg":{"values":["\u212A"]}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "kelvin", &filter).unwrap()),
            vec![0]
        );
    }

    #[test]
    fn filter_msg_turkish_dotless_i_not_equal() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I Tag: ı"]);
        let (tf, payload) = fixture("dotless-i", &data);
        let filter = compile(r#"{"msg":{"values":["i"]}}"#);
        assert!(rows(&scan(&payload, tf.file(), "dotless", &filter).unwrap()).is_empty());
    }

    #[test]
    fn filter_msg_accent_not_equal() {
        let data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: CAFÉ",
            "11-14 12:00:01.000  100  200 I Tag: cafe",
        ]);
        let (tf, payload) = fixture("accent", &data);
        let filter = compile(r#"{"msg":{"values":["café"]}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "accent", &filter).unwrap()),
            vec![0]
        );
    }

    #[test]
    fn filter_msg_non_ascii_fold() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I Tag: ÄÖÜ"]);
        let (tf, payload) = fixture("non-ascii-fold", &data);
        let filter = compile(r#"{"msg":{"values":["äöü"]}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "non-ascii", &filter).unwrap()),
            vec![0]
        );
    }

    #[test]
    fn filter_msg_lossy_invalid_utf8() {
        let mut data = b"11-14 12:00:00.000  100  200 I Tag: ".to_vec();
        data.push(0xFF);
        data.push(b'\n');
        data.extend_from_slice(b"11-14 12:00:01.000  100  200 I Tag: good\n");
        let (tf, payload) = fixture("invalid-utf8", &data);
        let filter = compile(r#"{"msg":{"values":["\uFFFD"]}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "invalid-utf8", &filter).unwrap()),
            vec![0]
        );
    }

    #[test]
    fn filter_utf8_invalid_bytes_unchanged() {
        // 既有 lossy 口径：非法字节折叠为替换字符，不因编码通道改动
        let mut data = b"11-14 12:00:00.000  100  200 I Tag: ".to_vec();
        data.push(0xFF);
        data.push(b'\n');
        let (tf, payload) = fixture("utf8-invalid", &data);
        let filter = compile(r#"{"msg":{"values":["\uFFFD"]}}"#);
        let set = super::scan(
            &payload,
            tf.file(),
            "utf8-invalid",
            &filter,
            None,
            Encoding::Utf8,
        )
        .unwrap();
        assert_eq!(rows(&set), vec![0]);
    }

    #[test]
    fn filter_msg_automaton_fallback_matches() {
        let data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: Alpha",
            "11-14 12:00:01.000  100  200 I Tag: beta",
            "11-14 12:00:02.000  100  200 I Tag: ÄÖÜ",
            "11-14 12:00:03.000  100  200 I Tag: alpha",
        ]);
        let (tf, payload) = fixture("automaton-fallback", &data);
        for json in [
            r#"{"msg":{"values":["alpha"]}}"#,
            r#"{"msg":{"values":["alpha"],"case":true}}"#,
            r#"{"msg":{"values":["alpha","beta"],"op":"or"}}"#,
            r#"{"msg":{"values":["alpha","beta"],"op":"and"}}"#,
            r#"{"msg":{"values":["äöü"]}}"#,
        ] {
            let filter = compile(json);
            let automaton = rows(&scan(&payload, tf.file(), "automaton", &filter).unwrap());
            let mut legacy = filter.clone();
            legacy.msg.as_mut().unwrap().matcher = MsgMatcher::Legacy;
            let fallback = rows(&scan(&payload, tf.file(), "legacy", &legacy).unwrap());
            assert_eq!(automaton, fallback, "{json}");
        }
    }

    // GBK 字面量行：「标签」= B1 EA C7 A9，「日志」= C8 D5 D6 BE，「中文」= D6 D0 CE C4。
    fn gbk_fixture(name: &str) -> (TestFile, Payload) {
        let lines: [&[u8]; 3] = [
            b"11-14 12:00:00.000  100  200 I \xb1\xea\xc7\xa9: \xc8\xd5\xd6\xbe",
            b"11-14 12:00:01.000  100  200 I \xb1\xea\xc7\xa9: \xd6\xd0\xce\xc4",
            b"11-14 12:00:02.000  100  200 I \xb1\xea\xc7\xa9: plain",
        ];
        let mut data = Vec::new();
        let mut store = crate::segment::Store::with_encoding(Encoding::Gbk);
        let mut off = 0u64;
        for line in lines {
            data.extend_from_slice(line);
            data.push(b'\n');
            assert!(store.push_line(line, off));
            off += line.len() as u64 + 1;
        }
        (TestFile::new(name, &data), store.into_payload())
    }

    #[test]
    fn filter_substring_chinese_hits_gbk() {
        let (tf, payload) = gbk_fixture("gbk-substr");
        let filter = compile(r#"{"msg":{"values":["中文"]}}"#);
        let set = super::scan(&payload, tf.file(), "gbk", &filter, None, Encoding::Gbk).unwrap();
        assert_eq!(rows(&set), vec![1]);
    }

    #[test]
    fn filter_regex_chinese_hits_gbk() {
        let (tf, payload) = gbk_fixture("gbk-regex");
        let filter = compile(r#"{"msg":{"mode":"regex","values":["中文"]}}"#);
        let set = super::scan(&payload, tf.file(), "gbk", &filter, None, Encoding::Gbk).unwrap();
        assert_eq!(rows(&set), vec![1]);
    }

    #[test]
    fn filter_msg_or() {
        let data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: start",
            "11-14 12:00:01.000  100  200 I Tag: timeout",
            "11-14 12:00:02.000  100  200 I Tag: none",
        ]);
        let (tf, payload) = fixture("msg-or", &data);
        let filter = compile(r#"{"msg":{"values":["start","timeout"],"op":"or"}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "or", &filter).unwrap()),
            vec![0, 1]
        );
    }

    #[test]
    fn filter_msg_and() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I Tag: start failed"]);
        let (tf, payload) = fixture("msg-and", &data);
        let filter = compile(r#"{"msg":{"values":["start","failed"],"op":"and"}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "and", &filter).unwrap()),
            vec![0]
        );
    }

    #[test]
    fn filter_msg_and_overlapping_needles() {
        let data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: aaa",
            "11-14 12:00:01.000  100  200 I Tag: bbb",
        ]);
        let (tf, payload) = fixture("and-overlap", &data);
        let filter = compile(r#"{"msg":{"values":["aa","a"],"op":"and"}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "and-overlap", &filter).unwrap()),
            vec![0]
        );
        // 长模式吞掉短模式的重叠位置时仍须两词都算命中。
        let nested = compile(r#"{"msg":{"values":["abc","bcd"],"op":"and"}}"#);
        let nested_data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: abcd",
            "11-14 12:00:01.000  100  200 I Tag: abc",
        ]);
        let (nested_tf, nested_payload) = fixture("and-nested", &nested_data);
        assert_eq!(
            rows(&scan(&nested_payload, nested_tf.file(), "and-nested", &nested).unwrap()),
            vec![0]
        );
    }

    #[test]
    fn filter_msg_and_duplicate_needles() {
        let data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: A",
            "11-14 12:00:01.000  100  200 I Tag: b",
        ]);
        let (tf, payload) = fixture("and-duplicate", &data);
        let insensitive = compile(r#"{"msg":{"values":["A","a"],"op":"and"}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "and-duplicate", &insensitive).unwrap()),
            vec![0]
        );
        let sensitive = compile(r#"{"msg":{"values":["A","A"],"op":"and","case":true}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "and-duplicate", &sensitive).unwrap()),
            vec![0]
        );
    }

    #[test]
    fn filter_msg_empty_needle_or_hits_all() {
        let data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: a",
            "11-14 12:00:01.000  100  200 I Tag: b",
            "11-14 12:00:02.000  100  200 I Tag: c",
        ]);
        let (tf, payload) = fixture("empty-or", &data);
        let filter = compile(r#"{"msg":{"values":["","absent"],"op":"or"}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "empty-or", &filter).unwrap()),
            vec![0, 1, 2]
        );
    }

    #[test]
    fn filter_msg_and_all_empty_hits_all() {
        let data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: a",
            "11-14 12:00:01.000  100  200 I Tag: b",
            "11-14 12:00:02.000  100  200 I Tag: c",
        ]);
        let (tf, payload) = fixture("all-empty-and", &data);
        let filter = compile(r#"{"msg":{"values":["",""],"op":"and"}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "all-empty", &filter).unwrap()),
            vec![0, 1, 2]
        );
    }

    #[test]
    fn filter_msg_empty_needle_or_exclude_returns_empty() {
        let data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: a",
            "11-14 12:00:01.000  100  200 I Tag: b",
        ]);
        let (tf, payload) = fixture("empty-or-exclude", &data);
        let filter = compile(r#"{"msg":{"values":["","absent"],"op":"or","exclude":true}}"#);
        assert!(rows(&scan(&payload, tf.file(), "exclude", &filter).unwrap()).is_empty());
    }

    #[test]
    fn filter_msg_all_empty_and_exclude_returns_empty() {
        let data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: a",
            "11-14 12:00:01.000  100  200 I Tag: b",
        ]);
        let (tf, payload) = fixture("all-empty-and-exclude", &data);
        let filter = compile(r#"{"msg":{"values":["",""],"op":"and","exclude":true}}"#);
        assert!(rows(&scan(&payload, tf.file(), "exclude", &filter).unwrap()).is_empty());
    }

    #[test]
    fn filter_msg_exclude_keeps_nonmatch() {
        let data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: start",
            "11-14 12:00:01.000  100  200 I Tag: other",
            "11-14 12:00:02.000  100  200 I Tag: ",
        ]);
        let (tf, payload) = fixture("msg-exclude", &data);
        let filter = compile(r#"{"msg":{"values":["start"],"exclude":true}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "exclude", &filter).unwrap()),
            vec![1, 2]
        );
    }

    #[test]
    fn filter_msg_exclude_keeps_empty_body() {
        let data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: start",
            "11-14 12:00:01.000  100  200 I Tag: ",
        ]);
        let (tf, payload) = fixture("exclude-empty-body", &data);
        let filter = compile(r#"{"msg":{"values":["start"],"exclude":true}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "exclude", &filter).unwrap()),
            vec![1]
        );
    }

    #[test]
    fn filter_text_truncated_returns_io_error() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I Tag: needle"]);
        let (tf, payload) = fixture("truncated", &data);
        let cut = body_start(&payload, 0) + 1;
        {
            let file = std::fs::OpenOptions::new()
                .write(true)
                .open(tf.path())
                .unwrap();
            file.set_len(cut).unwrap();
        }
        let filter = compile(r#"{"msg":{"values":["needle"]}}"#);
        let err = scan(&payload, tf.file(), "truncated.log", &filter)
            .err()
            .expect("expected IO error");
        assert_eq!(err.code, IO_ERROR);
    }

    #[test]
    fn filter_text_error_carries_path_and_os_error() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I Tag: needle"]);
        let (tf, payload) = fixture("error-shape", &data);
        let cut = body_start(&payload, 0) + 1;
        {
            let file = std::fs::OpenOptions::new()
                .write(true)
                .open(tf.path())
                .unwrap();
            file.set_len(cut).unwrap();
        }
        let filter = compile(r#"{"msg":{"values":["needle"]}}"#);
        let err = scan(&payload, tf.file(), "shape.log", &filter)
            .err()
            .expect("expected IO error");
        assert_eq!(err.code, IO_ERROR);
        assert_eq!(
            err.params.get("path").and_then(|value| value.as_str()),
            Some("shape.log")
        );
        assert!(err.params.get("osError").is_some());
    }

    #[test]
    fn filter_after_rename_reads_loaded_content() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I Tag: old"]);
        let (tf, payload) = fixture("rename", &data);
        let old = compile(r#"{"msg":{"values":["old"]}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "rename", &old).unwrap()),
            vec![0]
        );
        let renamed = tf.dir().join("b.log");
        std::fs::rename(tf.path(), &renamed).unwrap();
        std::fs::write(
            tf.path(),
            lines_data(&["11-14 12:00:00.000  100  200 I Tag: new"]),
        )
        .unwrap();
        assert_eq!(
            rows(&scan(&payload, tf.file(), "rename", &old).unwrap()),
            vec![0]
        );
        let new = compile(r#"{"msg":{"values":["new"]}}"#);
        assert!(rows(&scan(&payload, tf.file(), "rename", &new).unwrap()).is_empty());
    }

    #[test]
    fn filter_after_replacement_reads_loaded_content() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I Tag: old"]);
        let (tf, payload) = fixture("replacement", &data);
        let old = compile(r#"{"msg":{"values":["old"]}}"#);
        let replacement = tf.dir().join("replacement.tmp");
        std::fs::write(
            &replacement,
            lines_data(&["11-14 12:00:00.000  100  200 I Tag: new"]),
        )
        .unwrap();
        std::fs::rename(&replacement, tf.path()).unwrap();
        assert_eq!(
            rows(&scan(&payload, tf.file(), "replacement", &old).unwrap()),
            vec![0]
        );
        let new = compile(r#"{"msg":{"values":["new"]}}"#);
        assert!(rows(&scan(&payload, tf.file(), "replacement", &new).unwrap()).is_empty());
    }

    #[test]
    fn filter_after_deletion_reads_loaded_content() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I Tag: old"]);
        let (tf, payload) = fixture("deletion", &data);
        std::fs::remove_file(tf.path()).unwrap();
        let filter = compile(r#"{"msg":{"values":["old"]}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "deletion", &filter).unwrap()),
            vec![0]
        );
    }

    #[test]
    fn filter_result_page_anchor_exact_hit() {
        let (_tf, _data, payload) = ten_rows("anchor-exact");
        let set = ResultSet::from_rows(vec![2, 5, 9], 10);
        let ord = set.resolve(5).expect("anchor hit") as usize;
        let page = page_rows_for(&set, &payload, None, ord, 2);
        assert_eq!(page.len(), 2);
        assert_eq!(page[0].doc_row, 5);
    }

    #[test]
    fn filter_result_page_anchor_nearest() {
        let (_tf, _data, payload) = ten_rows("anchor-nearest");
        let set = ResultSet::from_rows(vec![2, 5, 9], 10);
        let ord = set.resolve(7).expect("nearest") as usize;
        let page = page_rows_for(&set, &payload, None, ord, 2);
        assert_eq!(page[0].doc_row, 5);
    }

    #[test]
    fn filter_result_page_anchor_past_end_takes_last() {
        let (_tf, _data, payload) = ten_rows("anchor-past-end");
        let set = ResultSet::from_rows(vec![2, 5, 9], 10);
        let ord = set.resolve(10).expect("last") as usize;
        let page = page_rows_for(&set, &payload, None, ord, 2);
        assert_eq!(page.len(), 1);
        assert_eq!(page[0].doc_row, 9);
    }

    #[test]
    fn filter_result_page_empty_result_empty() {
        let (_tf, _data, payload) = ten_rows("anchor-empty");
        let set = ResultSet::from_rows(Vec::new(), 10);
        assert!(set.resolve(3).is_none());
        assert!(page_rows_for(&set, &payload, None, 0, 2).is_empty());
    }

    #[test]
    fn filter_result_page_forward_no_repeat() {
        let (_tf, _data, payload) = ten_rows("forward-no-repeat");
        let set = ResultSet::from_rows(vec![2, 5, 9], 10);
        let page = forward_page(&set, &payload, 6, 2);
        assert_eq!(page[0].doc_row, 9, "从锚点之后开始，不回退到 5");
    }

    #[test]
    fn filter_result_page_forward_past_end_empty() {
        let (_tf, _data, payload) = ten_rows("forward-past-end");
        let set = ResultSet::from_rows(vec![2, 5, 9], 10);
        assert!(forward_page(&set, &payload, 10, 2).is_empty());
    }

    #[test]
    fn filter_result_page_tail_short() {
        let (_tf, _data, payload) = ten_rows("tail-short");
        let set = ResultSet::from_rows(vec![2, 5, 9], 10);
        let page = page_rows_for(&set, &payload, None, 1, 16);
        assert_eq!(
            page.iter().map(|row| row.doc_row).collect::<Vec<_>>(),
            vec![5, 9]
        );
    }

    #[test]
    fn filter_result_page_text_matches_source() {
        let (tf, data, payload) = ten_rows("page-text");
        let set = ResultSet::from_rows(vec![2, 5, 9], 10);
        let page = page_rows_for(&set, &payload, None, 0, 3);
        for row in page {
            let index = row.doc_row as usize;
            let offset = payload.offs[index].max(0) as u64;
            let len = payload.lens[index].max(0) as usize;
            let mut text = vec![0u8; len];
            crate::identity::read_exact_at(tf.file(), &mut text, offset).unwrap();
            assert_eq!(text, data[offset as usize..offset as usize + len]);
            assert!(text.ends_with(format!("line {index}").as_bytes()));
        }
    }

    #[test]
    fn filter_result_resolve_exact_hit() {
        let set = ResultSet::from_rows(vec![3, 7, 8], 10);
        assert_eq!(set.resolve(7), Some(1));
    }

    #[test]
    fn filter_result_resolve_nearest_tie_previous() {
        let set = ResultSet::from_rows(vec![0, 2, 5], 10);
        assert_eq!(set.resolve(1), Some(0));
    }

    #[test]
    fn filter_result_resolve_clamps_ends() {
        let set = ResultSet::from_rows(vec![2, 5], 10);
        assert_eq!(set.resolve(0), Some(0));
        assert_eq!(set.resolve(9), Some(1));
    }

    #[test]
    fn filter_result_resolve_empty_none() {
        let set = ResultSet::from_rows(Vec::new(), 10);
        assert_eq!(set.resolve(3), None);
    }

    #[test]
    fn filter_repeat_returns_same_rows() {
        let data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: hit",
            "11-14 12:00:01.000  100  200 I Tag: miss",
        ]);
        let (tf, payload) = fixture("repeat", &data);
        let filter = compile(r#"{"msg":{"values":["hit"]}}"#);
        let first = scan(&payload, tf.file(), "repeat", &filter).unwrap();
        let second = scan(&payload, tf.file(), "repeat", &filter).unwrap();
        assert_eq!(first, second);
    }

    #[test]
    fn filter_does_not_mutate_payload() {
        let data = lines_data(&[
            "11-14 12:00:00.000  100  200 I Tag: hit",
            "11-14 12:00:01.000  100  200 I Tag: miss",
        ]);
        let (tf, payload) = fixture("payload", &data);
        let before = payload.clone();
        let filter = compile(r#"{"msg":{"values":["hit"]}}"#);
        let _ = scan(&payload, tf.file(), "payload", &filter).unwrap();
        assert_eq!(payload, before);
    }

    #[test]
    fn filter_page_bytes_unchanged_after_filter() {
        let (tf, _data, payload) = ten_rows("page-bytes");
        let set = ResultSet::identity(10);
        let before = page_bytes(&set, &payload, tf.file(), 0, 4);
        let filter = compile(r#"{"msg":{"values":["line 2"]}}"#);
        let _ = scan(&payload, tf.file(), "page-bytes", &filter).unwrap();
        let after = page_bytes(&set, &payload, tf.file(), 0, 4);
        assert_eq!(before, after);
    }

    fn live_snapshot(data: &[u8]) -> crate::segment::LiveSnapshot {
        let mut indexer = crate::parse::Indexer::new();
        let mut pos = 0usize;
        while pos < data.len() {
            let nl = data[pos..]
                .iter()
                .position(|b| *b == b'\n')
                .map(|i| pos + i);
            let line_end = nl.unwrap_or(data.len());
            let mut raw = &data[pos..line_end];
            if raw.last() == Some(&b'\r') {
                raw = &raw[..raw.len() - 1];
            }
            indexer.add_line(raw, pos as u64);
            pos = match nl {
                Some(n) => n + 1,
                None => data.len(),
            };
        }
        indexer.finish_pending();
        indexer.freeze();
        crate::segment::LiveSnapshot {
            segments: indexer.frozen().to_vec(),
            meta: indexer.live_meta(),
            finalized: false,
        }
    }

    fn assert_live_matches_file(name: &str, lines: &[&str], filter_json: &str) {
        let data = lines_data(lines);
        let (tf, payload) = fixture(name, &data);
        let filter = compile(filter_json);
        let file_hits = rows(&scan(&payload, tf.file(), name, &filter).unwrap());
        let snapshot = live_snapshot(&data);
        let live_hits =
            super::scan_live(&snapshot, tf.file(), name, &filter, Encoding::Utf8).unwrap();
        assert_eq!(live_hits, file_hits, "{filter_json}");
    }

    const LIVE_LINES: [&str; 5] = [
        "11-14 12:00:01.123  100  200 I Alpha: error token1",
        "11-14 12:00:02.123  100  300 D Alpha: Error token2",
        "11-14 12:00:03.123  200  200 W Beta: warn token3",
        "11-14 12:00:04.123  200  300 E Beta: crash token4",
        "11-14 13:05:05.123  100  200 I Gamma: error token5",
    ];

    #[test]
    fn live_filter_matches_file_scan_categories() {
        assert_live_matches_file(
            "live-categories",
            &LIVE_LINES,
            r#"{"levels":[3],"pids":{"values":[100]},"tids":{"values":[200]},"minutes":[0]}"#,
        );
        assert_live_matches_file(
            "live-categories-exclude",
            &LIVE_LINES,
            r#"{"pids":{"values":[100],"exclude":true},"tids":{"values":[300],"exclude":true}}"#,
        );
    }

    #[test]
    fn live_filter_matches_file_scan_case_exclude() {
        assert_live_matches_file(
            "live-case-tag",
            &LIVE_LINES,
            r#"{"tags":{"values":["alpha"],"match":"exact"},"msg":{"values":["error"],"exclude":true}}"#,
        );
        assert_live_matches_file(
            "live-case-msg",
            &LIVE_LINES,
            r#"{"tags":{"values":["a"],"case":true},"msg":{"values":["Error"],"case":true,"op":"or"}}"#,
        );
    }

    #[test]
    fn live_filter_matches_file_scan_msg_regex() {
        assert_live_matches_file(
            "live-regex",
            &LIVE_LINES,
            r#"{"msg":{"mode":"regex","values":["tok\\d+","crash"],"op":"or","case":true}}"#,
        );
        assert_live_matches_file(
            "live-regex-ci",
            &LIVE_LINES,
            r#"{"msg":{"mode":"regex","values":["ERR.R"],"case":false}}"#,
        );
    }

    #[test]
    fn live_filter_parallel_matches_serial() {
        let lines: Vec<String> = (0..40)
            .map(|i| {
                let body = if i % 5 == 0 {
                    format!("error {i}")
                } else {
                    format!("ok {i}")
                };
                format!("11-14 12:00:{:02}.000  100  200 I Alpha: {body}", i % 60)
            })
            .collect();
        let refs: Vec<&str> = lines.iter().map(String::as_str).collect();
        let data = lines_data(&refs);
        let (tf, payload) = fixture("live-parallel", &data);
        let snapshot = live_snapshot(&data);
        for json in [
            r#"{"msg":{"values":["error"]}}"#,
            r#"{"msg":{"values":["error","Alpha"],"op":"and"}}"#,
        ] {
            let filter = compile(json);
            let serial =
                super::scan_live(&snapshot, tf.file(), "live", &filter, Encoding::Utf8).unwrap();
            for threads in [1usize, 2, 3, 16] {
                let hits = super::scan_live_with_threads(
                    &snapshot,
                    tf.file(),
                    "live",
                    &filter,
                    Encoding::Utf8,
                    Some(threads),
                )
                .unwrap();
                assert_eq!(hits, serial, "{json} threads={threads}");
            }
            assert_eq!(
                rows(&scan(&payload, tf.file(), "live", &filter).unwrap()),
                serial,
                "{json}"
            );
        }
    }

    fn time_scan(name: &str) -> (TestFile, Payload) {
        let data = lines_data(&[
            "11-14 11:59:59.000  100  200 I Tag: before",
            "11-14 12:10:00.000  100  200 I Tag: lower",
            "11-14 12:30:00.000  200  200 I Tag: middle",
            "11-14 12:40:00.000  100  200 I Tag: upper",
            "11-14 12:40:01.000  100  200 I Tag: after",
            "    continuation",
        ]);
        fixture(name, &data)
    }

    #[test]
    fn time_range_filter_parse_bounds() {
        let filter = compile(r#"{"timeRange":{"from":"10-12 12:10:00","to":"10-12 12:40:00"}}"#);
        let range = filter.time_range.expect("timeRange");
        assert_eq!(range.from, Some(super::time_key((10, 12, 12, 10, 0))));
        assert_eq!(range.to, Some(super::time_key((10, 12, 12, 40, 0))));
        let single = compile(r#"{"timeRange":{"from":"10-12 12:10:00"}}"#);
        assert_eq!(single.time_range.unwrap().to, None);
        assert!(compile(r#"{"timeRange":null}"#).is_identity());
    }

    #[test]
    fn time_range_filter_unknown_field_rejected() {
        assert_invalid(
            r#"{"timeRange":{"from":"10-12 12:10:00","bogus":1}}"#,
            "filter",
        );
    }

    #[test]
    fn time_range_filter_exclude_rejected() {
        assert_invalid(
            r#"{"timeRange":{"from":"10-12 12:10:00","exclude":true}}"#,
            "filter",
        );
    }

    #[test]
    fn time_range_filter_malformed_rejected() {
        for bad in [
            "1-12 12:10:00",
            "2025-10-12 12:10:00",
            "10-12 12:10:00.5",
            " 10-12 12:10:00",
            "10-12 12:10:00 ",
            "13-12 12:10:00",
            "10-32 12:10:00",
            "10-12 24:10:00",
            "10-12 12:60:00",
            "10-12 12:10:61",
            "",
        ] {
            let json = format!(r#"{{"timeRange":{{"from":"{bad}"}}}}"#);
            assert_invalid(&json, "timeRange.from");
        }
    }

    #[test]
    fn time_range_filter_from_after_to_rejected() {
        assert_invalid(
            r#"{"timeRange":{"from":"10-12 15:00:00","to":"10-12 14:00:00"}}"#,
            "timeRange",
        );
    }

    #[test]
    fn time_range_filter_cross_year_rejected() {
        assert_invalid(
            r#"{"timeRange":{"from":"12-31 23:00:00","to":"01-01 01:00:00"}}"#,
            "timeRange",
        );
    }

    #[test]
    fn time_range_filter_no_bounds_rejected() {
        assert_invalid(r#"{"timeRange":{}}"#, "timeRange");
        assert_invalid(r#"{"timeRange":{"from":null,"to":null}}"#, "timeRange");
    }

    #[test]
    fn time_range_filter_inclusive_bounds() {
        let (tf, payload) = time_scan("time-inclusive");
        let filter = compile(r#"{"timeRange":{"from":"11-14 12:10:00","to":"11-14 12:40:00"}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "time-inclusive", &filter).unwrap()),
            vec![1, 2, 3]
        );
    }

    #[test]
    fn time_range_filter_lower_only() {
        let (tf, payload) = time_scan("time-lower");
        let filter = compile(r#"{"timeRange":{"from":"11-14 12:30:00"}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "time-lower", &filter).unwrap()),
            vec![2, 3, 4]
        );
    }

    #[test]
    fn time_range_filter_upper_only() {
        let (tf, payload) = time_scan("time-upper");
        let filter = compile(r#"{"timeRange":{"to":"11-14 12:10:00"}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "time-upper", &filter).unwrap()),
            vec![0, 1]
        );
    }

    #[test]
    fn time_range_filter_same_second_bound() {
        let (tf, payload) = time_scan("time-same");
        let filter = compile(r#"{"timeRange":{"from":"11-14 12:30:00","to":"11-14 12:30:00"}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "time-same", &filter).unwrap()),
            vec![2]
        );
    }

    #[test]
    fn time_range_filter_subsecond_ignored() {
        let data = lines_data(&[
            "11-14 12:30:00.999  100  200 I Tag: subsecond",
            "11-14 12:30:01.000  100  200 I Tag: next",
        ]);
        let (tf, payload) = fixture("time-subsecond", &data);
        let filter = compile(r#"{"timeRange":{"from":"11-14 12:30:00","to":"11-14 12:30:00"}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "time-subsecond", &filter).unwrap()),
            vec![0]
        );
    }

    #[test]
    fn time_range_filter_missing_timestamp_skipped() {
        let (tf, payload) = time_scan("time-missing");
        let filter = compile(r#"{"timeRange":{"from":"01-01 00:00:00","to":"12-31 23:59:59"}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "time-missing", &filter).unwrap()),
            vec![0, 1, 2, 3, 4]
        );
    }

    #[test]
    fn time_range_filter_dlt_year_ignored() {
        let data = lines_data(&[
            "2025/10/12 15:03:04.567  1  2 I Tag: dlt",
            "2024/10/12 15:03:04.567  1  2 I Tag: dlt-other-year",
        ]);
        let (tf, payload) = fixture("time-dlt", &data);
        let filter = compile(r#"{"timeRange":{"from":"10-12 15:00:00","to":"10-12 16:00:00"}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "time-dlt", &filter).unwrap()),
            vec![0, 1]
        );
    }

    #[test]
    fn time_range_filter_year_ignored() {
        let data = lines_data(&[
            "2025-10-12 15:00:00.000  1  2 I Tag: one",
            "2026-10-12 15:00:00.000  1  2 I Tag: two",
        ]);
        let (tf, payload) = fixture("time-year", &data);
        let filter = compile(r#"{"timeRange":{"from":"10-12 15:00:00","to":"10-12 15:00:00"}}"#);
        assert_eq!(
            rows(&scan(&payload, tf.file(), "time-year", &filter).unwrap()),
            vec![0, 1]
        );
    }

    #[test]
    fn time_range_filter_and_metadata_condition() {
        let (tf, payload) = time_scan("time-metadata");
        let filter = compile(
            r#"{"pids":{"values":[100]},"timeRange":{"from":"11-14 12:00:00","to":"11-14 13:00:00"}}"#,
        );
        assert_eq!(
            rows(&scan(&payload, tf.file(), "time-metadata", &filter).unwrap()),
            vec![1, 3, 4]
        );
    }

    #[test]
    fn time_range_filter_truncated_source_error() {
        let data = lines_data(&["11-14 12:00:00.000  100  200 I Tag: needle"]);
        let (tf, payload) = fixture("time-truncated", &data);
        {
            let file = std::fs::OpenOptions::new()
                .write(true)
                .open(tf.path())
                .unwrap();
            file.set_len(1).unwrap();
        }
        let filter = compile(r#"{"timeRange":{"from":"11-14 12:00:00"}}"#);
        let err = scan(&payload, tf.file(), "time-truncated.log", &filter)
            .err()
            .expect("expected IO error");
        assert_eq!(err.code, IO_ERROR);
    }

    #[test]
    fn time_range_filter_parallel_scan() {
        let (tf, payload) = time_scan("time-parallel");
        let filter = compile(r#"{"timeRange":{"from":"11-14 12:00:00","to":"11-14 13:00:00"}}"#);
        let serial = rows(&scan(&payload, tf.file(), "time-parallel", &filter).unwrap());
        assert_eq!(serial, vec![1, 2, 3, 4]);
        for threads in [1usize, 2, 3, 4] {
            let hits = super::scan_with_threads(&payload, tf.file(), "time-parallel", &filter, threads, 32)
                .unwrap();
            assert_eq!(rows(&hits), serial, "threads={threads}");
        }
    }

    fn dlt_payload() -> Payload {
        let data = lines_data(&[
            "2026-10-13 08:00:00.000000 [MGUL] [7] [77] [1] [MON] [CPUS] [log] [error] body1",
            "2026-10-13 08:00:01.000000 [MGUL] [8] [78] [0] [-] [-] [-] [-] body2",
            "2026-10-13 08:00:02.000000 [QNX] [-] [79] [2] [APP] [CTX] [log] [info] body3",
        ]);
        parse_bytes(&data)
    }

    #[test]
    fn dlt_filter_expr_parsing() {
        let parsed = expr(
            r#"{
                "ecus":{"values":["MGUL"],"match":"exact","op":"and","case":true,"exclude":false},
                "types":{"values":["log"]},
                "subtypes":{"values":["error"]},
                "apids":{"values":["MON"]},
                "ctids":{"values":["CPUS"]},
                "sessions":{"values":[7],"exclude":true},
                "messageCounters":{"values":[77]},
                "noars":{"values":[1]}
            }"#,
        );
        assert_eq!(parsed.ecus.as_ref().unwrap().values, vec!["MGUL"]);
        assert_eq!(parsed.ecus.as_ref().unwrap().match_mode.as_deref(), Some("exact"));
        assert_eq!(parsed.types.as_ref().unwrap().values, vec!["log"]);
        assert_eq!(parsed.subtypes.as_ref().unwrap().values, vec!["error"]);
        assert_eq!(parsed.apids.as_ref().unwrap().values, vec!["MON"]);
        assert_eq!(parsed.ctids.as_ref().unwrap().values, vec!["CPUS"]);
        assert_eq!(parsed.sessions.as_ref().unwrap().values, vec![7]);
        assert!(parsed.sessions.as_ref().unwrap().exclude);
        assert_eq!(parsed.message_counters.as_ref().unwrap().values, vec![77]);
        assert_eq!(parsed.noars.as_ref().unwrap().values, vec![1]);
    }

    #[test]
    fn filter_negative_dlt_numeric_rejected() {
        assert_invalid(r#"{"ecus":{"values":["A"],"match":"prefix"}}"#, "ecus.match");
        assert_invalid(r#"{"types":{"values":["log"],"op":"xor"}}"#, "types.op");
        assert_invalid(r#"{"apids":{"values":[""]}}"#, "apids.values");
        assert_invalid(r#"{"sessions":{"values":[-1]}}"#, "sessions.values");
        assert_invalid(r#"{"messageCounters":{"values":[256]}}"#, "messageCounters.values");
        assert_invalid(r#"{"noars":{"values":[-2]}}"#, "noars.values");
    }

    #[test]
    fn filter_ecu_substring() {
        let payload = dlt_payload();
        assert_eq!(rows(&scan_cols(&payload, &compile(r#"{"ecus":{"values":["MGUL"]}}"#))), vec![0, 1]);
        assert_eq!(rows(&scan_cols(&payload, &compile(r#"{"types":{"values":["log"]}}"#))), vec![0, 2]);
        assert_eq!(rows(&scan_cols(&payload, &compile(r#"{"subtypes":{"values":["error"]}}"#))), vec![0]);
        assert_eq!(rows(&scan_cols(&payload, &compile(r#"{"apids":{"values":["MON"]}}"#))), vec![0]);
        assert_eq!(rows(&scan_cols(&payload, &compile(r#"{"ctids":{"values":["CTX"]}}"#))), vec![2]);
        // 子串与大小写折叠沿用 tags 口径
        assert_eq!(
            rows(&scan_cols(&payload, &compile(r#"{"ecus":{"values":["gul"],"match":"substring"}}"#))),
            vec![0, 1]
        );
    }

    #[test]
    fn filter_apid_exact() {
        let payload = dlt_payload();
        assert_eq!(rows(&scan_cols(&payload, &compile(r#"{"apids":{"values":["MON"],"match":"exact"}}"#))), vec![0]);
        assert_eq!(rows(&scan_cols(&payload, &compile(r#"{"apids":{"values":["AP"],"match":"exact"}}"#))), Vec::<u32>::new());
        assert_eq!(
            rows(&scan_cols(&payload, &compile(r#"{"apids":{"values":["MON"],"match":"exact","exclude":true}}"#))),
            vec![1, 2]
        );
    }

    #[test]
    fn filter_session_set() {
        let payload = dlt_payload();
        assert_eq!(rows(&scan_cols(&payload, &compile(r#"{"sessions":{"values":[7]}}"#))), vec![0]);
        assert_eq!(
            rows(&scan_cols(&payload, &compile(r#"{"messageCounters":{"values":[77,79]}}"#))),
            vec![0, 2]
        );
        assert_eq!(rows(&scan_cols(&payload, &compile(r#"{"noars":{"values":[0]}}"#))), vec![1]);
    }

    #[test]
    fn dlt_filter_zero_values_valid() {
        let payload = dlt_payload();
        // 零是有效值：noar=0 命中无扩展头的行
        assert_eq!(rows(&scan_cols(&payload, &compile(r#"{"noars":{"values":[0]}}"#))), vec![1]);
        // 会话缺失与零值区分：sessions [0] 不命中
        assert!(rows(&scan_cols(&payload, &compile(r#"{"sessions":{"values":[0]}}"#))).is_empty());
        assert!(rows(&scan_cols(&payload, &compile(r#"{"messageCounters":{"values":[0]}}"#))).is_empty());
    }

    #[test]
    fn filter_missing_dlt_field() {
        let payload = dlt_payload();
        assert_eq!(
            rows(&scan_cols(&payload, &compile(r#"{"apids":{"values":["MON"],"exclude":true}}"#))),
            vec![1, 2]
        );
        assert_eq!(
            rows(&scan_cols(&payload, &compile(r#"{"sessions":{"values":[7],"exclude":true}}"#))),
            vec![1, 2]
        );
        assert_eq!(
            rows(&scan_cols(&payload, &compile(r#"{"noars":{"values":[1],"exclude":true}}"#))),
            vec![1, 2]
        );
    }

    #[test]
    fn logcat_payload_dlt_conditions_no_match() {
        let payload = tag_payload(&["Tag"], &[0, 0]);
        // 非 DLT 行：字符串维度无值，exclude 时通过
        assert!(rows(&scan_cols(&payload, &compile(r#"{"ecus":{"values":["MGUL"]}}"#))).is_empty());
        assert_eq!(
            rows(&scan_cols(&payload, &compile(r#"{"ecus":{"values":["MGUL"],"exclude":true}}"#))),
            vec![0, 1]
        );
        // 数值维度：零不算命中（无 DLT 列）
        assert!(rows(&scan_cols(&payload, &compile(r#"{"noars":{"values":[0]}}"#))).is_empty());
        assert_eq!(
            rows(&scan_cols(&payload, &compile(r#"{"noars":{"values":[0],"exclude":true}}"#))),
            vec![0, 1]
        );
    }

    #[path = "../../filter_regex_tests.rs"]
    mod regex_tests;

    #[path = "../../filter_substr_tests.rs"]
    mod substr_tests;
}