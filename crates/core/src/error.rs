//! 错误码数值表（design D15）。码值一经发布不改，新增只追加。
//! `params` 只放数据（字符串 / 数值），文案归宿主。

use serde_json::{Map, Value};

pub const OK: i32 = 0;
pub const BUSY: i32 = 1;
pub const STOPPED: i32 = 2;
pub const FAILED: i32 = 3;
pub const CLOSED: i32 = 4;
pub const INVALID_STATE: i32 = 5;
pub const INVALID_ARG: i32 = 6;
pub const INTERNAL: i32 = 7;
pub const PROXY_LAUNCH_TIMEOUT: i32 = 10;
pub const PROXY_DISCONNECT: i32 = 11;
pub const DIRECT_OPEN_FAILED: i32 = 12;
pub const NOT_FOUND: i32 = 13;
pub const UNSUPPORTED_FORMAT: i32 = 14;
pub const IO_ERROR: i32 = 15;
pub const PROXY_LAUNCH_FAILED: i32 = 16;
pub const REGEX_INVALID: i32 = 17;
pub const SUBSTR_INVALID: i32 = 18;
/// 后台线程 panic 的终态错误事件码。
pub const PANIC: i32 = 19;
/// 作废句柄上被拒操作的返回码。
pub const HANDLE_INVALID: i32 = 20;
/// DLT 首条记录解析失败且无法重同步（design D8）；params 携带失败记录偏移。
pub const DLT_DECODE_FAILED: i32 = 21;
/// 容器源 commit 未携带 entry 选择（压缩打开，design D3）；params 携带容器类别。
pub const ENTRY_NOT_SELECTED: i32 = 22;
/// 所选 entry 在容器中不存在（压缩打开）；params 携带 entry 名。
pub const ENTRY_NOT_FOUND: i32 = 23;
/// 所选 entry 采用不支持的成员形态（加密 / 不支持压缩方法 / 嵌套压缩）；
/// params 携带 entry 名与原因。
pub const ENTRY_UNSUPPORTED: i32 = 24;
/// 未连接代理：无自动拉起配置且管道上无监听（区别于拉起失败）；params 携带管道名。
pub const PROXY_NOT_CONNECTED: i32 = 25;
/// 协议不符：管道上有监听但握手不是预期代理（区别于运行中断线）；params 携带管道名与原因。
pub const PROXY_PROTOCOL_MISMATCH: i32 = 26;
/// 分卷压缩形态拒收（目录扫描）：多卷序列不支持合并解压；params 携带文件相对路径与分卷家族。
pub const SPLIT_ARCHIVE: i32 = 27;

#[derive(Debug, Clone)]
pub struct CoreError {
    pub code: i32,
    pub params: Map<String, Value>,
}

pub type CoreResult<T> = Result<T, CoreError>;

impl CoreError {
    pub fn new(code: i32) -> Self {
        Self {
            code,
            params: Map::new(),
        }
    }

    pub fn invalid_arg(field: &str) -> Self {
        Self::new(INVALID_ARG).with("field", Value::String(field.to_string()))
    }

    pub fn with(mut self, key: &str, value: Value) -> Self {
        self.params.insert(key.to_string(), value);
        self
    }

    pub fn to_json(&self) -> Value {
        serde_json::json!({ "code": self.code, "params": self.params })
    }
}

/// 码名（排障与测试断言用）。
pub fn code_name(code: i32) -> &'static str {
    match code {
        OK => "OK",
        BUSY => "BUSY",
        STOPPED => "STOPPED",
        FAILED => "FAILED",
        CLOSED => "CLOSED",
        INVALID_STATE => "INVALID_STATE",
        INVALID_ARG => "INVALID_ARG",
        INTERNAL => "INTERNAL",
        PROXY_LAUNCH_TIMEOUT => "PROXY_LAUNCH_TIMEOUT",
        PROXY_DISCONNECT => "PROXY_DISCONNECT",
        DIRECT_OPEN_FAILED => "DIRECT_OPEN_FAILED",
        NOT_FOUND => "NOT_FOUND",
        UNSUPPORTED_FORMAT => "UNSUPPORTED_FORMAT",
        IO_ERROR => "IO_ERROR",
        PROXY_LAUNCH_FAILED => "PROXY_LAUNCH_FAILED",
        REGEX_INVALID => "REGEX_INVALID",
        SUBSTR_INVALID => "SUBSTR_INVALID",
        PANIC => "PANIC",
        HANDLE_INVALID => "HANDLE_INVALID",
        DLT_DECODE_FAILED => "DLT_DECODE_FAILED",
        ENTRY_NOT_SELECTED => "ENTRY_NOT_SELECTED",
        ENTRY_NOT_FOUND => "ENTRY_NOT_FOUND",
        ENTRY_UNSUPPORTED => "ENTRY_UNSUPPORTED",
        PROXY_NOT_CONNECTED => "PROXY_NOT_CONNECTED",
        PROXY_PROTOCOL_MISMATCH => "PROXY_PROTOCOL_MISMATCH",
        SPLIT_ARCHIVE => "SPLIT_ARCHIVE",
        _ => "UNKNOWN",
    }
}

/// 每个码的 `params` 键集（D15 表）。`INVALID_ARG` 的 `field` 为必带键。
pub fn param_keys(code: i32) -> &'static [&'static str] {
    match code {
        OK | BUSY | STOPPED | FAILED | CLOSED | INVALID_STATE | INTERNAL | PANIC
        | HANDLE_INVALID => &[],
        INVALID_ARG => &["field"],
        PROXY_LAUNCH_TIMEOUT => &["proxyPath", "timeoutMs"],
        PROXY_DISCONNECT => &["reason"],
        DIRECT_OPEN_FAILED => &["path", "osError"],
        NOT_FOUND => &["path"],
        UNSUPPORTED_FORMAT => &["format"],
        IO_ERROR => &["path", "osError"],
        PROXY_LAUNCH_FAILED => &["proxyPath", "osError"],
        REGEX_INVALID => &["reason"],
        SUBSTR_INVALID => &["reason"],
        DLT_DECODE_FAILED => &["offset"],
        ENTRY_NOT_SELECTED => &["kind"],
        ENTRY_NOT_FOUND => &["entry"],
        ENTRY_UNSUPPORTED => &["entry", "reason"],
        PROXY_NOT_CONNECTED => &["pipeName"],
        PROXY_PROTOCOL_MISMATCH => &["pipeName", "reason"],
        SPLIT_ARCHIVE => &["path", "family"],
        _ => &[],
    }
}

/// 附加在代理失败上的「直开也失败过」证据（D15 附注）。
pub const DIRECT_OPEN_ERROR_KEY: &str = "directOpenError";

/// 附加在正则拒绝上的「第几条 pattern 触发」索引（D17 附注）。
pub const REGEX_ERROR_INDEX_KEY: &str = "index";

/// 附加在子串规模拒绝上的「第几条取值触发」索引（与正则档同形）。
pub const SUBSTR_ERROR_INDEX_KEY: &str = "index";

/// 附加在正则语法拒绝上的诊断原文（带指示符的 caret 形态）。
///
/// 与下列位置附注键**成组出现**：仅 `reason="syntax"` 的拒绝携带；
/// 规模类拒绝（`too_long` / `too_many` / `too_size`）不携带。
pub const REGEX_DIAGNOSTIC_KEY: &str = "diagnostic";
/// 附加在正则语法拒绝上的「出错 pattern 原文」（诊断位置的基准文本）。
pub const REGEX_DIAGNOSTIC_PATTERN_KEY: &str = "diagnosticPattern";
/// 附加在正则语法拒绝上的「出错位置的字节偏移」（0 基，相对 pattern 原文）。
pub const REGEX_DIAGNOSTIC_OFFSET_KEY: &str = "diagnosticOffset";
/// 附加在正则语法拒绝上的「出错位置的行号」（1 基，相对 pattern 原文）。
pub const REGEX_DIAGNOSTIC_LINE_KEY: &str = "diagnosticLine";
/// 附加在正则语法拒绝上的「出错位置的列号」（1 基，相对 pattern 原文）。
pub const REGEX_DIAGNOSTIC_COLUMN_KEY: &str = "diagnosticColumn";

/// 正则语法诊断结果（位置以**调用方提交的原文**为基准）。
#[derive(Debug, Clone)]
pub struct RegexDiagnostic {
    /// 带指示符的诊断原文（caret 形态）。
    pub text: String,
    /// 出错位置的字节偏移（0 基）。
    pub offset: usize,
    /// 出错位置的行号（1 基）。
    pub line: usize,
    /// 出错位置的列号（1 基）。
    pub column: usize,
}

/// 重算正则语法诊断（不改变任何路径的接受集）。
///
/// 以提交原文为基准解析：解析通过则无诊断（`None`）；失败则给出诊断原文与位置。
/// `regex_syntax::Error` 的两个变体（AST 阶段 / HIR 阶段）都提供 `span()`，
/// 故两者都能定位；未知变体（`regex_syntax` 为 `#[non_exhaustive]`）不产出诊断。
pub fn regex_diagnostic(pattern: &str) -> Option<RegexDiagnostic> {
    let err = regex_syntax::parse(pattern).err()?;
    let span = match &err {
        regex_syntax::Error::Parse(e) => e.span(),
        regex_syntax::Error::Translate(e) => e.span(),
        _ => return None,
    };
    Some(RegexDiagnostic {
        text: err.to_string(),
        offset: span.start.offset,
        line: span.start.line,
        column: span.start.column,
    })
}

/// 给正则拒绝补上诊断附注键（成组出现）。
///
/// 诊断不可得时（如搜索路径的判定引擎与诊断引擎方言分歧）保持原错误不变，
/// 由宿主按「附注键缺失即降级」处理。
pub fn with_regex_diagnostic(error: CoreError, pattern: &str) -> CoreError {
    match regex_diagnostic(pattern) {
        Some(diag) => error
            .with(REGEX_DIAGNOSTIC_KEY, Value::from(diag.text))
            .with(REGEX_DIAGNOSTIC_PATTERN_KEY, Value::from(pattern))
            .with(REGEX_DIAGNOSTIC_OFFSET_KEY, Value::from(diag.offset as u64))
            .with(REGEX_DIAGNOSTIC_LINE_KEY, Value::from(diag.line as u64))
            .with(REGEX_DIAGNOSTIC_COLUMN_KEY, Value::from(diag.column as u64)),
        None => error,
    }
}

/// 源文件读取失败：分页与过滤共用同一 `path` / `osError` 形状。
pub(crate) fn io_error(path: String, e: &std::io::Error) -> CoreError {
    CoreError::new(IO_ERROR)
        .with("path", Value::from(path))
        .with("osError", Value::from(e.raw_os_error().unwrap_or(0)))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn error_code_table_values_are_stable() {
        let table = [
            (OK, 0),
            (BUSY, 1),
            (STOPPED, 2),
            (FAILED, 3),
            (CLOSED, 4),
            (INVALID_STATE, 5),
            (INVALID_ARG, 6),
            (INTERNAL, 7),
            (PROXY_LAUNCH_TIMEOUT, 10),
            (PROXY_DISCONNECT, 11),
            (DIRECT_OPEN_FAILED, 12),
            (NOT_FOUND, 13),
            (UNSUPPORTED_FORMAT, 14),
            (IO_ERROR, 15),
            (PROXY_LAUNCH_FAILED, 16),
            (REGEX_INVALID, 17),
            (SUBSTR_INVALID, 18),
            (PANIC, 19),
            (HANDLE_INVALID, 20),
            (DLT_DECODE_FAILED, 21),
            (ENTRY_NOT_SELECTED, 22),
            (ENTRY_NOT_FOUND, 23),
            (ENTRY_UNSUPPORTED, 24),
            (PROXY_NOT_CONNECTED, 25),
            (PROXY_PROTOCOL_MISMATCH, 26),
            (SPLIT_ARCHIVE, 27),
        ];
        for (code, expected) in table {
            assert_eq!(code, expected, "码值漂移：{}", code_name(code));
            assert_ne!(code_name(code), "UNKNOWN");
        }
        // 状态类 0–7、失败类 10–20，段间留空便于追加
        assert_eq!(code_name(8), "UNKNOWN");
        assert_eq!(code_name(9), "UNKNOWN");
        assert_eq!(code_name(18), "SUBSTR_INVALID");
        assert_eq!(code_name(19), "PANIC");
        assert_eq!(code_name(20), "HANDLE_INVALID");
        assert_eq!(code_name(21), "DLT_DECODE_FAILED");
        assert_eq!(code_name(22), "ENTRY_NOT_SELECTED");
        assert_eq!(code_name(23), "ENTRY_NOT_FOUND");
        assert_eq!(code_name(24), "ENTRY_UNSUPPORTED");
        assert_eq!(code_name(25), "PROXY_NOT_CONNECTED");
        assert_eq!(code_name(26), "PROXY_PROTOCOL_MISMATCH");
        assert_eq!(code_name(27), "SPLIT_ARCHIVE");
    }

    #[test]
    fn error_params_schema_is_stable() {
        let expected: &[(i32, &[&str])] = &[
            (OK, &[]),
            (BUSY, &[]),
            (STOPPED, &[]),
            (FAILED, &[]),
            (CLOSED, &[]),
            (INVALID_STATE, &[]),
            (INVALID_ARG, &["field"]),
            (INTERNAL, &[]),
            (PROXY_LAUNCH_TIMEOUT, &["proxyPath", "timeoutMs"]),
            (PROXY_DISCONNECT, &["reason"]),
            (DIRECT_OPEN_FAILED, &["path", "osError"]),
            (NOT_FOUND, &["path"]),
            (UNSUPPORTED_FORMAT, &["format"]),
            (IO_ERROR, &["path", "osError"]),
            (PROXY_LAUNCH_FAILED, &["proxyPath", "osError"]),
            (REGEX_INVALID, &["reason"]),
            (SUBSTR_INVALID, &["reason"]),
            (PANIC, &[]),
            (HANDLE_INVALID, &[]),
            (DLT_DECODE_FAILED, &["offset"]),
            (ENTRY_NOT_SELECTED, &["kind"]),
            (ENTRY_NOT_FOUND, &["entry"]),
            (ENTRY_UNSUPPORTED, &["entry", "reason"]),
            (PROXY_NOT_CONNECTED, &["pipeName"]),
            (PROXY_PROTOCOL_MISMATCH, &["pipeName", "reason"]),
            (SPLIT_ARCHIVE, &["path", "family"]),
        ];
        for (code, keys) in expected {
            assert_eq!(param_keys(*code), *keys, "params 键集漂移：{}", code_name(*code));
        }
        assert_eq!(DIRECT_OPEN_ERROR_KEY, "directOpenError");
        assert_eq!(REGEX_ERROR_INDEX_KEY, "index");
        assert_eq!(SUBSTR_ERROR_INDEX_KEY, "index");
        assert_eq!(REGEX_DIAGNOSTIC_KEY, "diagnostic");
        assert_eq!(REGEX_DIAGNOSTIC_PATTERN_KEY, "diagnosticPattern");
        assert_eq!(REGEX_DIAGNOSTIC_OFFSET_KEY, "diagnosticOffset");
        assert_eq!(REGEX_DIAGNOSTIC_LINE_KEY, "diagnosticLine");
        assert_eq!(REGEX_DIAGNOSTIC_COLUMN_KEY, "diagnosticColumn");
        // 诊断附注键不进 `param_keys` 表（必选参数形状不变）。
        assert!(!param_keys(REGEX_INVALID).contains(&REGEX_DIAGNOSTIC_KEY));
        assert!(!param_keys(REGEX_INVALID).contains(&REGEX_DIAGNOSTIC_OFFSET_KEY));

        let e = CoreError::invalid_arg("options.tempDir");
        assert_eq!(e.code, INVALID_ARG);
        assert_eq!(e.params.get("field").and_then(|v| v.as_str()), Some("options.tempDir"));
    }

    #[test]
    fn regex_diagnostic_points_at_submitted_pattern() {
        // 诊断以提交原文为基准：位置与指示符都落在原文内。
        let diag = regex_diagnostic("(abc").expect("非法正则应有诊断");
        assert_eq!(diag.offset, 0);
        assert_eq!(diag.line, 1);
        assert_eq!(diag.column, 1);
        assert!(diag.text.contains('^'), "诊断原文应带指示符：{}", diag.text);
        assert!(diag.text.contains("(abc"), "诊断原文应含 pattern：{}", diag.text);
        // 合法正则无诊断。
        assert!(regex_diagnostic("abc").is_none());
    }
}