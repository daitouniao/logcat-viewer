//! 源描述组装与线格式（design D14）：三轴正交、列声明、身份、租约与追加模式。

use serde_json::{json, Value};

use crate::encoding::Encoding;
use crate::identity::Identity;

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Route {
    LocalDirect,
    ProxySpool,
    DeviceStream,
    /// 本地解码（design D2）：core 本地执行解码，解码对象（直读文件或暂存副本）
    /// 由 core 内部记录，不出现在描述符。
    LocalDecode,
    /// 压缩打开（压缩 change D2/D3）：压缩源与容器源解压落产物后装载，
    /// 解码对象与 entry 选择由 core 内部记录，不出现在描述符。
    Compressed,
}

impl Route {
    pub fn wire(self) -> &'static str {
        match self {
            Route::LocalDirect => "LocalDirect",
            Route::ProxySpool => "ProxySpool",
            Route::DeviceStream => "DeviceStream",
            Route::LocalDecode => "LocalDecode",
            Route::Compressed => "Compressed",
        }
    }

    pub fn channel(self) -> &'static str {
        match self {
            Route::LocalDirect | Route::LocalDecode | Route::Compressed => "Local",
            Route::ProxySpool => "FileProxy",
            Route::DeviceStream => "AdbCapture",
        }
    }
}

/// 格式轴（design D14）：首版两值，DLT 随本 change 加入。
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Format {
    Logcat,
    Dlt,
}

impl Format {
    pub fn wire(self) -> &'static str {
        match self {
            Format::Logcat => "Logcat",
            Format::Dlt => "Dlt",
        }
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum LoadMode {
    OneShot,
    Progressive,
}

impl LoadMode {
    pub fn wire(self) -> &'static str {
        match self {
            LoadMode::OneShot => "OneShot",
            LoadMode::Progressive => "Progressive",
        }
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum AppendMode {
    Appendable,
    ReloadOnly,
}

impl AppendMode {
    pub fn wire(self) -> &'static str {
        match self {
            AppendMode::Appendable => "Appendable",
            AppendMode::ReloadOnly => "ReloadOnly",
        }
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum LeaseKind {
    None,
    Ephemeral,
}

impl LeaseKind {
    pub fn wire(self) -> &'static str {
        match self {
            LeaseKind::None => "None",
            LeaseKind::Ephemeral => "Ephemeral",
        }
    }
}

#[derive(Clone, Debug)]
pub struct ColumnDef {
    pub id: &'static str,
    pub label_key: &'static str,
    pub width: u32,
    /// 缺省可见标记（design D1）：宿主无显隐记录时据此决定呈现与否。
    pub default_visible: bool,
}

const fn col(id: &'static str, label_key: &'static str, width: u32) -> ColumnDef {
    col_visible(id, label_key, width, true)
}

const fn col_visible(
    id: &'static str,
    label_key: &'static str,
    width: u32,
    default_visible: bool,
) -> ColumnDef {
    ColumnDef {
        id,
        label_key,
        width,
        default_visible,
    }
}

/// 列标识跨版本稳定（宿主按 id 取值，不按位置）。
pub const COLUMNS: [ColumnDef; 6] = [
    col("time", "column.time", 150),
    col("level", "column.level", 90),
    col("pid", "column.pid", 70),
    col("tid", "column.tid", 70),
    col("tag", "column.tag", 160),
    col("message", "column.message", 600),
];

/// DLT 列池（design D1）：12 数据列，缺省可见 8 列（时间、时间戳、ECU、类型、
/// 子类型、APID、CTID、Payload）；会话、消息计数、Noar、级别缺省隐藏。
/// 无 pid/tid 与复合 Tag，行号不作为数据列下发。
pub const DLT_COLUMNS: [ColumnDef; 12] = [
    col("time", "column.time", 150),
    col("timestamp", "column.timestamp", 140),
    col("ecu", "column.ecu", 70),
    col_visible("session", "column.session", 70, false),
    col_visible("mcnt", "column.mcnt", 60, false),
    col_visible("noar", "column.noar", 60, false),
    col("type", "column.type", 80),
    col("subtype", "column.subtype", 90),
    col("apid", "column.apid", 70),
    col("ctid", "column.ctid", 70),
    col_visible("level", "column.level", 90, false),
    col("message", "column.payload", 600),
];

/// 列集按格式组装（design D6）：宿主只按声明渲染。
pub fn columns_for(format: Format) -> &'static [ColumnDef] {
    match format {
        Format::Logcat => &COLUMNS,
        Format::Dlt => &DLT_COLUMNS,
    }
}

/// 警告计数元素（design D7）：`{ code, count }`。
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct WarningEntry {
    pub code: &'static str,
    pub count: u64,
}

/// 已知警告码集（新增只追加，宿主按 code 映射文案）：
/// 聚合口径两码 + DLT 解码失败诊断细分码族 `DLT_SKIP_*`（dlt-decode-diagnostics design D3）。
pub const WARNING_CODES: [&str; 13] = [
    "DLT_RECORD_SKIPPED",
    "DLT_TRUNCATED",
    "DLT_SKIP_MAGIC",
    "DLT_SKIP_LEN_MIN",
    "DLT_SKIP_LEN_MAX",
    "DLT_SKIP_EOF_RESIDUE",
    "DLT_SKIP_LAYER",
    "DLT_SKIP_CONTROL_LEN",
    "DLT_SKIP_NONVERBOSE_LEN",
    "DLT_SKIP_PARAM_TYPE",
    "DLT_SKIP_PARAM_TYLE",
    "DLT_SKIP_PARAM_SHORT",
    "DLT_SKIP_PARAM_NOAR",
];

/// 警告码合法性校验：未知码拒绝（描述符出口不携带未声明码）。
pub fn validate_warnings(warnings: &[WarningEntry]) -> Result<(), String> {
    let mut seen = std::collections::HashSet::new();
    for w in warnings {
        if !WARNING_CODES.contains(&w.code) {
            return Err(format!("未知警告码：{}", w.code));
        }
        if !seen.insert(w.code) {
            return Err(format!("警告码重复：{}", w.code));
        }
        if w.count == 0 {
            return Err(format!("警告码计数为零：{}", w.code));
        }
    }
    Ok(())
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Descriptor {
    pub route: Route,
    /// 格式轴（design D14）：受理骨架期即定值，装载期不变。
    pub format: Format,
    pub identity: Option<Identity>,
    pub load_mode: LoadMode,
    pub encoding: Encoding,
    pub row_count: u64,
    pub doc_size: u64,
    pub lease_id: Option<String>,
    pub display_path: Option<String>,
    pub source_path: String,
    /// 警告计数（design D7）：装载推进中累加并随快照更新，非 DLT 源恒空。
    pub warnings: Vec<WarningEntry>,
    /// 对外行号口径（physical-line-number design §2.1）：文本源按物理行计号并携带
    /// 未成记录的物理行区间；无物理行源（解码型 / 采集流）回退文档行号。
    pub line_numbering: LineNumbering,
}

/// 对外行号口径：`physical` 时下发未成记录的物理行区间，供宿主换算文档行号。
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct LineNumbering {
    /// 是否按物理行计号（false = 回退文档行号，描述只给出模式、不带区间）。
    pub physical: bool,
    /// 未成记录的物理行区间（0 基闭区间，升序、互不重叠且不相邻）。
    pub skipped: Vec<(u32, u32)>,
}

impl LineNumbering {
    /// 回退文档行号（二进制 DLT、压缩包内二进制 DLT、实时采集流）。
    pub fn document() -> Self {
        Self::default()
    }

    /// 文本源：按物理行计号，区间随装载结果补齐。
    pub fn physical() -> Self {
        Self {
            physical: true,
            skipped: Vec::new(),
        }
    }
}

impl Descriptor {
    pub fn skeleton(
        route: Route,
        identity: Option<Identity>,
        load_mode: LoadMode,
        display_path: Option<String>,
        source_path: String,
        lease_id: Option<String>,
    ) -> Self {
        Self {
            route,
            format: Format::Logcat,
            identity,
            load_mode,
            encoding: Encoding::Utf8,
            row_count: 0,
            doc_size: 0,
            lease_id,
            display_path,
            source_path,
            warnings: Vec::new(),
            line_numbering: if route == Route::DeviceStream {
                // 采集流无物理行：回退文档行号（design §2.1）
                LineNumbering::document()
            } else {
                LineNumbering::physical()
            },
        }
    }

    /// DLT 解码源骨架（design D6 / D9 / D3）：装载模式恒分块渐进、编码恒 `Utf8`。
    pub fn skeleton_dlt(
        identity: Option<Identity>,
        display_path: String,
        source_path: String,
        lease_id: Option<String>,
    ) -> Self {
        Self {
            route: Route::LocalDecode,
            format: Format::Dlt,
            identity,
            load_mode: LoadMode::Progressive,
            encoding: Encoding::Utf8,
            row_count: 0,
            doc_size: 0,
            lease_id,
            display_path: Some(display_path),
            source_path,
            warnings: Vec::new(),
            // 解码型格式的规范文本为宿主不可寻址的中间产物：回退文档行号
            line_numbering: LineNumbering::document(),
        }
    }

    pub fn append_mode(&self) -> AppendMode {
        match self.route {
            Route::DeviceStream => AppendMode::Appendable,
            _ => AppendMode::ReloadOnly,
        }
    }

    pub fn lease_kind(&self) -> LeaseKind {
        match self.route {
            Route::LocalDirect => LeaseKind::None,
            // 暂存目录、采集文件、解码产物与解压产物均为关闭即删的临时产物（D13 / D4 / 压缩 D2）
            Route::ProxySpool | Route::DeviceStream | Route::LocalDecode | Route::Compressed => {
                LeaseKind::Ephemeral
            }
        }
    }

    fn identity_json(&self) -> Value {
        match &self.identity {
            None => Value::Null,
            Some(id) => json!({
                "size": id.size,
                "mtimeMs": id.mtime_ms(),
                "headHash": id.head_hex(),
                "tailHash": id.tail_hex(),
            }),
        }
    }

    /// 对外行号口径的线格式（design §2.1）：physical 时携带跳过行区间，
    /// document 时只给模式（调用方回退文档行号）。
    fn line_numbering_json(&self) -> Value {
        if !self.line_numbering.physical {
            return json!({ "mode": "document" });
        }
        json!({
            "mode": "physical",
            "skippedRanges": self.line_numbering.skipped.iter()
                .map(|(start, end)| json!([start, end]))
                .collect::<Vec<_>>(),
        })
    }

    pub fn to_json(&self) -> Value {
        json!({
            "channel": self.route.channel(),
            "format": self.format.wire(),
            "encoding": self.encoding.wire(),
            "columns": columns_for(self.format).iter().map(|c| json!({
                "id": c.id,
                "labelKey": c.label_key,
                "width": c.width,
                "defaultVisible": c.default_visible
            })).collect::<Vec<_>>(),
            "identity": self.identity_json(),
            "loadMode": self.load_mode.wire(),
            "rowCount": self.row_count,
            "docSize": self.doc_size,
            "appendMode": self.append_mode().wire(),
            "leaseKind": self.lease_kind().wire(),
            "leaseId": self.lease_id,
            "timeSemantics": "Original",
            "warnings": self.warnings.iter().map(|w| json!({
                "code": w.code,
                "count": w.count,
            })).collect::<Vec<_>>(),
            "displayPath": self.display_path,
            "sourcePath": self.source_path,
            "lineNumbering": self.line_numbering_json(),
        })
    }

    /// 包内校验：列声明顺序与稳定 id 一致（按格式选表）；警告码合法。
    pub fn validate_columns(&self) -> Result<(), String> {
        let columns = columns_for(self.format);
        let ids: Vec<&str> = columns.iter().map(|c| c.id).collect();
        let expected: &[&str] = match self.format {
            Format::Logcat => &["time", "level", "pid", "tid", "tag", "message"],
            Format::Dlt => &[
                "time", "timestamp", "ecu", "session", "mcnt", "noar", "type", "subtype", "apid",
                "ctid", "level", "message",
            ],
        };
        if ids != expected {
            return Err("列 id 顺序漂移".to_string());
        }
        let mut seen = std::collections::HashSet::new();
        for c in columns {
            if !seen.insert(c.id) {
                return Err(format!("列 id 重复：{}", c.id));
            }
            if !c.label_key.starts_with("column.") {
                return Err(format!("列 labelKey 非法：{}", c.label_key));
            }
        }
        validate_warnings(&self.warnings)?;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::identity::{fnv1a, Identity};

    fn ident() -> Identity {
        Identity {
            size: 42,
            mtime_ticks: crate::identity::FILETIME_UNIX_EPOCH_TICKS + 1_700_000_000_000 * 10_000,
            head_hash: fnv1a(b"head"),
            tail_hash: fnv1a(b"tail"),
        }
    }

    fn d(route: Route) -> Descriptor {
        match route {
            Route::LocalDirect => Descriptor::skeleton(
                route,
                Some(ident()),
                LoadMode::Progressive,
                Some("C:\\logs\\a.log".into()),
                "C:\\logs\\a.log".into(),
                None,
            ),
            Route::ProxySpool => Descriptor::skeleton(
                route,
                None,
                LoadMode::Progressive,
                Some("C:\\logs\\a.log".into()),
                "C:\\temp\\logcat_spool_3\\a.log".into(),
                Some("logcat_spool_3".into()),
            ),
            Route::DeviceStream => Descriptor::skeleton(
                route,
                None,
                LoadMode::Progressive,
                None,
                "C:\\temp\\logcat_live_20261114_120000_4.log".into(),
                Some("logcat_live_20261114_120000_4".into()),
            ),
            Route::LocalDecode => Descriptor::skeleton_dlt(
                Some(ident()),
                "C:\\logs\\a.dlt".into(),
                "C:\\temp\\logcat_dlt_1.txt".into(),
                Some("logcat_dlt_1".into()),
            ),
            Route::Compressed => Descriptor::skeleton(
                route,
                Some(ident()),
                LoadMode::Progressive,
                Some("C:\\logs\\a.log.gz".into()),
                "C:\\temp\\logcat_zsrc_1".into(),
                Some("logcat_zsrc_1".into()),
            ),
        }
    }

    #[test]
    fn descriptor_axes_orthogonal() {
        for route in [Route::LocalDirect, Route::ProxySpool, Route::DeviceStream] {
            let desc = d(route);
            let json = desc.to_json();
            assert_eq!(json["channel"], route.channel());
            // 三轴各自独立取值：渠道变化不牵动格式与编码
            assert_eq!(json["format"], "Logcat");
            assert_eq!(json["encoding"], "Utf8");
        }
        // 同一 route 下改身份/装载模式不改变渠道
        let mut a = d(Route::LocalDirect);
        a.load_mode = LoadMode::OneShot;
        assert_eq!(a.to_json()["channel"], "Local");
        assert_eq!(a.to_json()["loadMode"], "OneShot");
    }

    #[test]
    fn descriptor_columns_stable_ids() {
        let desc = d(Route::LocalDirect);
        let json = desc.to_json();
        let ids: Vec<&str> = json["columns"]
            .as_array()
            .unwrap()
            .iter()
            .map(|c| c["id"].as_str().unwrap())
            .collect();
        assert_eq!(ids, ["time", "level", "pid", "tid", "tag", "message"]);
        desc.validate_columns().unwrap();
        for c in json["columns"].as_array().unwrap() {
            assert!(c["labelKey"].as_str().unwrap().starts_with("column."));
            assert!(c["width"].as_u64().is_some());
        }
    }

    #[test]
    fn descriptor_display_and_source_path_split() {
        let desc = d(Route::ProxySpool);
        let json = desc.to_json();
        assert_eq!(json["displayPath"], "C:\\logs\\a.log");
        assert_eq!(json["sourcePath"], "C:\\temp\\logcat_spool_3\\a.log");
        assert_ne!(json["displayPath"], json["sourcePath"]);

        let local = d(Route::LocalDirect).to_json();
        assert_eq!(local["displayPath"], local["sourcePath"]);
    }

    #[test]
    fn descriptor_display_path_null_for_device() {
        let json = d(Route::DeviceStream).to_json();
        assert!(json["displayPath"].is_null());
        assert!(json["sourcePath"].as_str().unwrap().contains("logcat_live_"));
    }

    #[test]
    fn descriptor_json_matches_schema() {
        let json = d(Route::LocalDirect).to_json();
        let obj = json.as_object().unwrap();
        let expected = [
            "channel",
            "format",
            "encoding",
            "columns",
            "identity",
            "loadMode",
            "rowCount",
            "docSize",
            "appendMode",
            "leaseKind",
            "leaseId",
            "timeSemantics",
            "warnings",
            "displayPath",
            "sourcePath",
            "lineNumbering",
        ];
        for key in expected {
            assert!(obj.contains_key(key), "缺字段 {key}");
        }
        assert_eq!(obj.len(), expected.len(), "不应多出未声明字段");
        assert_eq!(json["identity"]["size"], 42);
        assert_eq!(json["identity"]["headHash"].as_str().unwrap().len(), 16);
        assert_eq!(json["identity"]["mtimeMs"], 1_700_000_000_000u64);
        assert_eq!(json["rowCount"], 0);
        assert_eq!(json["docSize"], 0);
    }

    #[test]
    fn descriptor_lease_and_append_by_route() {
        let local = d(Route::LocalDirect).to_json();
        assert_eq!(local["appendMode"], "ReloadOnly");
        assert_eq!(local["leaseKind"], "None");
        assert!(local["leaseId"].is_null());

        let proxy = d(Route::ProxySpool).to_json();
        assert_eq!(proxy["appendMode"], "ReloadOnly");
        assert_eq!(proxy["leaseKind"], "Ephemeral");

        let device = d(Route::DeviceStream).to_json();
        assert_eq!(device["appendMode"], "Appendable");
        assert_eq!(device["leaseKind"], "Ephemeral", "采集文件关闭即删");
    }

    #[test]
    fn descriptor_lease_id_forms_by_route() {
        let proxy = d(Route::ProxySpool).to_json();
        assert!(proxy["leaseId"].as_str().unwrap().starts_with("logcat_spool_"));
        let device = d(Route::DeviceStream).to_json();
        assert!(device["leaseId"].as_str().unwrap().starts_with("logcat_live_"));
        // 采集文件名主干不含扩展名
        assert!(!device["leaseId"].as_str().unwrap().ends_with(".log"));
        let local = d(Route::LocalDirect).to_json();
        assert!(local["leaseId"].is_null());
    }

    #[test]
    fn descriptor_time_semantics_original() {
        for route in [Route::LocalDirect, Route::ProxySpool, Route::DeviceStream] {
            assert_eq!(d(route).to_json()["timeSemantics"], "Original");
        }
    }

    #[test]
    fn descriptor_identity_readable_at_accept() {
        // 受理骨架即给出完整身份（不因装载未完成而空缺）
        let desc = d(Route::LocalDirect);
        let json = desc.to_json();
        assert!(json["identity"].is_object());
        assert_eq!(json["rowCount"], 0);
        assert_eq!(json["loadMode"], "Progressive");
    }

    #[test]
    fn descriptor_identity_null_for_proxy() {
        for route in [Route::ProxySpool, Route::DeviceStream] {
            let json = d(route).to_json();
            assert!(json["identity"].is_null(), "{route:?} 身份应为整体 null");
        }
    }

    fn dlt_desc() -> Descriptor {
        Descriptor::skeleton_dlt(
            Some(ident()),
            "C:\\logs\\a.dlt".into(),
            "C:\\temp\\logcat_dlt_1.txt".into(),
            Some("logcat_dlt_1".into()),
        )
    }

    #[test]
    fn columns_for_format_matches_contract() {
        // logcat：现有 6 列 id 与顺序不变（跨版本稳定承诺）
        let logcat_ids: Vec<&str> = columns_for(Format::Logcat).iter().map(|c| c.id).collect();
        assert_eq!(logcat_ids, ["time", "level", "pid", "tid", "tag", "message"]);
        // DLT：12 列池，无 pid/tid 与复合 Tag，行号不作为数据列
        let dlt_ids: Vec<&str> = columns_for(Format::Dlt).iter().map(|c| c.id).collect();
        assert_eq!(
            dlt_ids,
            ["time", "timestamp", "ecu", "session", "mcnt", "noar", "type", "subtype", "apid", "ctid", "level", "message"]
        );
        // 两列集 id 均稳定、labelKey 复用、validate 均通过
        for fmt in [Format::Logcat, Format::Dlt] {
            let mut desc = d(Route::LocalDirect);
            desc.format = fmt;
            desc.validate_columns().unwrap();
        }
    }

    #[test]
    fn warnings_serialization_shape() {
        // 空集合输出 []
        let json = d(Route::LocalDirect).to_json();
        assert_eq!(json["warnings"].as_array().unwrap().len(), 0);
        // 带码元素 { code, count } 字段齐全
        let mut desc = dlt_desc();
        desc.warnings = vec![
            WarningEntry { code: "DLT_RECORD_SKIPPED", count: 3 },
            WarningEntry { code: "DLT_TRUNCATED", count: 1 },
        ];
        let arr = desc.to_json()["warnings"].as_array().unwrap().clone();
        assert_eq!(arr.len(), 2);
        assert_eq!(arr[0]["code"], "DLT_RECORD_SKIPPED");
        assert_eq!(arr[0]["count"], 3);
        assert_eq!(arr[1]["code"], "DLT_TRUNCATED");
        assert_eq!(arr[1]["count"], 1);
        desc.validate_columns().unwrap();
        // 非法码拒绝、重复码拒绝、零计数拒绝
        let bad = vec![WarningEntry { code: "NOT_A_CODE", count: 1 }];
        assert!(validate_warnings(&bad).is_err());
        let dup = vec![
            WarningEntry { code: "DLT_RECORD_SKIPPED", count: 1 },
            WarningEntry { code: "DLT_RECORD_SKIPPED", count: 2 },
        ];
        assert!(validate_warnings(&dup).is_err());
        let zero = vec![WarningEntry { code: "DLT_RECORD_SKIPPED", count: 0 }];
        assert!(validate_warnings(&zero).is_err());
    }

    #[test]
    fn dlt_descriptor_axes() {
        let desc = dlt_desc();
        let json = desc.to_json();
        assert_eq!(json["channel"], "Local");
        assert_eq!(json["format"], "Dlt");
        assert_eq!(json["encoding"], "Utf8");
        assert_eq!(json["loadMode"], "Progressive");
        assert_eq!(json["appendMode"], "ReloadOnly", "DLT 禁用自动重载");
        assert_eq!(json["leaseKind"], "Ephemeral");
        assert_eq!(json["leaseId"], "logcat_dlt_1");
        assert_eq!(json["timeSemantics"], "Original");
        // 显示路径取源文件，源路径为内部解码产物
        assert_eq!(json["displayPath"], "C:\\logs\\a.dlt");
        assert_eq!(json["sourcePath"], "C:\\temp\\logcat_dlt_1.txt");
        assert_ne!(json["displayPath"], json["sourcePath"]);
        // 列集为 DLT 12 列
        let ids: Vec<&str> = json["columns"]
            .as_array()
            .unwrap()
            .iter()
            .map(|c| c["id"].as_str().unwrap())
            .collect();
        assert_eq!(
            ids,
            ["time", "timestamp", "ecu", "session", "mcnt", "noar", "type", "subtype", "apid", "ctid", "level", "message"]
        );
        desc.validate_columns().unwrap();
        // 身份随骨架可读（受理即给全）
        assert!(json["identity"].is_object());
    }

    #[test]
    fn dlt_columns_full_set() {
        let columns = columns_for(Format::Dlt);
        let ids: Vec<&str> = columns.iter().map(|c| c.id).collect();
        assert_eq!(
            ids,
            ["time", "timestamp", "ecu", "session", "mcnt", "noar", "type", "subtype", "apid", "ctid", "level", "message"]
        );
        for c in columns {
            assert!(c.label_key.starts_with("column."), "列名文案键：{}", c.id);
            assert!(c.width > 0, "默认宽必须为正：{}", c.id);
        }
        let keys: Vec<&str> = columns.iter().map(|c| c.label_key).collect();
        for key in ["column.timestamp", "column.ecu", "column.session", "column.mcnt", "column.noar", "column.type", "column.subtype", "column.apid", "column.ctid"] {
            assert!(keys.contains(&key), "缺列名文案键：{key}");
        }
        assert!(!ids.contains(&"tag"), "DLT 不再呈现复合 Tag 列");
        assert!(!ids.contains(&"pid") && !ids.contains(&"tid"));
    }

    #[test]
    fn dlt_column_pool_and_default_visibility() {
        let columns = columns_for(Format::Dlt);
        assert_eq!(columns.len(), 12, "列池十二列");
        let visible: Vec<&str> = columns
            .iter()
            .filter(|c| c.default_visible)
            .map(|c| c.id)
            .collect();
        assert_eq!(
            visible,
            ["time", "timestamp", "ecu", "type", "subtype", "apid", "ctid", "message"],
            "缺省可见八列"
        );
        let hidden: Vec<&str> = columns
            .iter()
            .filter(|c| !c.default_visible)
            .map(|c| c.id)
            .collect();
        assert_eq!(hidden, ["session", "mcnt", "noar", "level"]);
        // logcat 各列缺省可见（行为不变）
        for c in columns_for(Format::Logcat) {
            assert!(c.default_visible, "logcat 列缺省可见：{}", c.id);
        }
    }

    #[test]
    fn dlt_payload_column_label_key() {
        let columns = columns_for(Format::Dlt);
        let message = columns.iter().find(|c| c.id == "message").unwrap();
        assert_eq!(message.label_key, "column.payload", "DLT 正文列取独立文案键");
        let logcat_message = columns_for(Format::Logcat)
            .iter()
            .find(|c| c.id == "message")
            .unwrap();
        assert_eq!(logcat_message.label_key, "column.message", "logcat 正文列文案键不变");
    }

    #[test]
    fn dlt_columns_wire_shape() {
        let json = dlt_desc().to_json();
        let columns = json["columns"].as_array().unwrap();
        assert_eq!(columns.len(), 12);
        for column in columns {
            assert!(column["id"].is_string());
            assert!(column["labelKey"].as_str().unwrap().starts_with("column."));
            assert!(column["width"].as_u64().unwrap() > 0);
            assert!(column["defaultVisible"].is_boolean(), "每条列声明带缺省可见标记");
        }
        // 线格式字段集合固定，不夹带额外键
        let mut keys: Vec<&str> = columns[0]
            .as_object()
            .unwrap()
            .keys()
            .map(|k| k.as_str())
            .collect();
        keys.sort_unstable();
        assert_eq!(keys, ["defaultVisible", "id", "labelKey", "width"]);
    }

    #[test]
    fn column_ids_stable() {
        // logcat 列集与既有承诺一致；DLT 列标识简短稳定、无位置耦合
        let logcat: Vec<&str> = columns_for(Format::Logcat).iter().map(|c| c.id).collect();
        assert_eq!(logcat, ["time", "level", "pid", "tid", "tag", "message"]);
        let mut desc = dlt_desc();
        desc.validate_columns().unwrap();
        let json = desc.to_json();
        let widths: Vec<u64> = json["columns"]
            .as_array()
            .unwrap()
            .iter()
            .map(|c| c["width"].as_u64().unwrap())
            .collect();
        assert_eq!(widths.len(), 12);
        // 数值列取较窄默认宽（时间、时间戳之后为 ecu / session / mcnt / noar）
        assert_eq!(widths[4], 60, "mcnt 窄列");
        assert_eq!(widths[5], 60, "noar 窄列");
    }

    #[test]
    fn dlt_lease_id_forms() {
        let json = dlt_desc().to_json();
        assert!(json["leaseId"].as_str().unwrap().starts_with("logcat_dlt_"));
    }

    #[test]
    fn localdecode_route_wire_and_channel() {
        assert_eq!(Route::LocalDecode.wire(), "LocalDecode");
        assert_eq!(Route::LocalDecode.channel(), "Local");
    }

    #[test]
    fn descriptor_line_numbering_physical() {
        // 文本源恒下发物理口径与跳过行区间（0 基闭区间，保持输入顺序）
        let mut desc = d(Route::LocalDirect);
        desc.line_numbering.skipped = vec![(0, 0), (15, 16)];
        let json = desc.to_json();
        assert_eq!(json["lineNumbering"]["mode"], "physical");
        assert_eq!(
            json["lineNumbering"]["skippedRanges"],
            json!([[0, 0], [15, 16]])
        );
        // 无跳过行时区间为空数组而非缺键
        assert_eq!(
            d(Route::ProxySpool).to_json()["lineNumbering"]["skippedRanges"],
            json!([])
        );
    }

    #[test]
    fn descriptor_line_numbering_document_fallback() {
        // 采集流与解码型格式回退文档行号：只给 mode，不带区间
        for desc in [d(Route::DeviceStream), dlt_desc()] {
            let json = desc.to_json();
            assert_eq!(json["lineNumbering"]["mode"], "document");
            assert!(
                json["lineNumbering"].get("skippedRanges").is_none(),
                "回退口径不得携带跳过行区间"
            );
        }
    }

    #[test]
    fn descriptor_line_numbering_stable_on_reopen() {
        // 同一描述重复序列化与重开：口径与区间不漂移（spec「映射与索引一致」）
        let mut desc = d(Route::LocalDirect);
        desc.line_numbering.skipped = vec![(2, 3), (9, 9)];
        let first = desc.to_json()["lineNumbering"].clone();
        assert_eq!(first, desc.to_json()["lineNumbering"].clone());
        let reopened = d(Route::LocalDirect);
        assert_eq!(
            reopened.to_json()["lineNumbering"]["mode"],
            first["mode"],
            "同源码重开口径不变"
        );
    }

    #[test]
    fn descriptor_line_numbering_dlt_document_mode() {
        // 二进制 DLT（含压缩包内解码产物）与外部导出文本 DLT 的区别由装载侧决定：
        // 骨架给 document，文本导出源在装载时显式改回 physical
        let json = dlt_desc().to_json();
        assert_eq!(json["format"], "Dlt");
        assert_eq!(json["lineNumbering"]["mode"], "document");
        let mut text_dlt = d(Route::LocalDirect);
        text_dlt.format = Format::Dlt;
        assert_eq!(
            text_dlt.to_json()["lineNumbering"]["mode"],
            "physical",
            "文本源 DLT 按物理行计号"
        );
    }
}