//! 只读聚合与崩溃清单（capability `logcore/aggregation`）。
//!
//! 在已开启文件源查询的结果集上做四维分布计数与结果集内崩溃事件清单。
//! 采集态查询不进入本模块：由 `QueryHandle` 入口以参数错误拒绝。

use std::cmp::Ordering;
use std::collections::HashMap;

use serde_json::{json, Map, Value};

use crate::crash::{KIND_ANR, KIND_JAVA, KIND_NATIVE, KIND_TOMBSTONE};
use crate::error::{CoreError, CoreResult};
use crate::result::ResultSet;
use crate::sidecar::{CrashEntry, DltMeta, Payload};

/// 分布维度：固定七类（通用四类 + DLT 头部三类）。
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Dimension {
    Level,
    Tag,
    Pid,
    Minute,
    Ecu,
    Apid,
    Type,
}

impl Dimension {
    fn from_request(name: &str) -> Option<Self> {
        match name {
            "level" => Some(Self::Level),
            "tag" => Some(Self::Tag),
            "pid" => Some(Self::Pid),
            "minute" => Some(Self::Minute),
            "ecu" => Some(Self::Ecu),
            "apid" => Some(Self::Apid),
            "type" => Some(Self::Type),
            _ => None,
        }
    }
}

struct Distribution {
    /// 有效取值项（取值 + 计数），未排序。
    items: Vec<(Value, u64)>,
    /// 元数据缺失行数；无缺失行为 0。
    missing: u64,
}

fn request_object(request_json: &str) -> CoreResult<Map<String, Value>> {
    match serde_json::from_str::<Value>(request_json) {
        Ok(Value::Object(map)) => Ok(map),
        _ => Err(CoreError::invalid_arg("request")),
    }
}

/// 可选上限：缺省 / `null` / 0 表示不限；负值与非整数拒绝。
fn optional_limit(request: &Map<String, Value>, key: &str) -> CoreResult<Option<usize>> {
    let Some(value) = request.get(key) else {
        return Ok(None);
    };
    if value.is_null() {
        return Ok(None);
    }
    let number = value
        .as_i64()
        .ok_or_else(|| CoreError::invalid_arg(key))?;
    if number < 0 {
        return Err(CoreError::invalid_arg(key));
    }
    Ok((number > 0).then_some(number as usize))
}

fn request_dimension(request: &Map<String, Value>) -> CoreResult<Dimension> {
    let name = request
        .get("dimension")
        .and_then(Value::as_str)
        .ok_or_else(|| CoreError::invalid_arg("dimension"))?;
    Dimension::from_request(name).ok_or_else(|| CoreError::invalid_arg("dimension"))
}

/// 在结果集上按维度计数；未知元数据统一进缺失桶。
fn count(payload: &Payload, result: &ResultSet, dimension: Dimension) -> Distribution {
    let mut items: Vec<(Value, u64)> = Vec::new();
    let mut missing = 0u64;
    match dimension {
        Dimension::Level => {
            let mut counts = [0u64; 8];
            for ord in 0..result.len() {
                let level = payload.lvls[result.doc_row(ord) as usize] as usize;
                if (1..=7).contains(&level) {
                    counts[level] += 1;
                } else {
                    missing += 1;
                }
            }
            items.extend(
                (1..=7)
                    .filter(|&level| counts[level] > 0)
                    .map(|level| (json!(level), counts[level])),
            );
        }
        Dimension::Pid => {
            let mut counts: HashMap<i32, u64> = HashMap::new();
            for ord in 0..result.len() {
                let pid = payload.pids[result.doc_row(ord) as usize];
                if pid < 0 {
                    missing += 1;
                } else {
                    *counts.entry(pid).or_default() += 1;
                }
            }
            items.extend(counts.into_iter().map(|(pid, count)| (json!(pid), count)));
        }
        Dimension::Tag => {
            let mut counts: HashMap<usize, u64> = HashMap::new();
            for ord in 0..result.len() {
                let id = payload.tag_ids[result.doc_row(ord) as usize];
                if id < 0 || id as usize >= payload.tags.len() {
                    missing += 1;
                } else {
                    *counts.entry(id as usize).or_default() += 1;
                }
            }
            items.extend(
                counts
                    .into_iter()
                    .map(|(id, count)| (Value::String(payload.tags[id].clone()), count)),
            );
        }
        Dimension::Minute => {
            let mut counts = [0u64; 60];
            for ord in 0..result.len() {
                let minute = payload.minutes[result.doc_row(ord) as usize];
                if minute < 60 {
                    counts[minute as usize] += 1;
                } else {
                    missing += 1;
                }
            }
            items.extend(
                (0..60u8)
                    .filter(|&minute| counts[minute as usize] > 0)
                    .map(|minute| (json!(minute), counts[minute as usize])),
            );
        }
        // DLT 头部三维度（来源标识 / 应用标识 / 消息类型）：与 tag 同型的字典
        // 计数，缺失（无 DLT 元数据、id 缺失或越界）进独立缺失桶。
        Dimension::Ecu => {
            count_dlt_text(payload, result, |d| (&d.ecus, &d.ecu_ids), &mut items, &mut missing)
        }
        Dimension::Apid => {
            count_dlt_text(payload, result, |d| (&d.apids, &d.apid_ids), &mut items, &mut missing)
        }
        Dimension::Type => {
            count_dlt_text(payload, result, |d| (&d.types, &d.type_ids), &mut items, &mut missing)
        }
    }
    Distribution { items, missing }
}

/// DLT 文本维度计数：按字典 id 计数后取回字典文本；非 DLT 源整体进缺失桶。
fn count_dlt_text(
    payload: &Payload,
    result: &ResultSet,
    columns: impl Fn(&DltMeta) -> (&Vec<String>, &Vec<i32>),
    items: &mut Vec<(Value, u64)>,
    missing: &mut u64,
) {
    let Some(dlt) = &payload.dlt else {
        *missing += result.len() as u64;
        return;
    };
    let (dict, ids) = columns(dlt);
    let mut counts: HashMap<usize, u64> = HashMap::new();
    for ord in 0..result.len() {
        let id = ids[result.doc_row(ord) as usize];
        if id < 0 || id as usize >= dict.len() {
            *missing += 1;
        } else {
            *counts.entry(id as usize).or_default() += 1;
        }
    }
    items.extend(
        counts
            .into_iter()
            .map(|(id, count)| (Value::String(dict[id].clone()), count)),
    );
}

/// 计数降序；同计数按取值升序（文本按 UTF-8 字节序）。
fn order_items(items: &mut [(Value, u64)]) {
    items.sort_by(|a, b| b.1.cmp(&a.1).then_with(|| compare_values(&a.0, &b.0)));
}

fn compare_values(left: &Value, right: &Value) -> Ordering {
    match (left, right) {
        (Value::String(a), Value::String(b)) => a.as_bytes().cmp(b.as_bytes()),
        (Value::Number(a), Value::Number(b)) => a
            .as_i64()
            .unwrap_or_default()
            .cmp(&b.as_i64().unwrap_or_default()),
        _ => Ordering::Equal,
    }
}

/// 分布聚合：请求 `{"dimension":"level|tag|pid|minute","topN":N}`，
/// 响应 `{"items":[...],"totalDistinct":N,"truncated":bool}`。
/// 缺失项 `{"missing":true,"count":N}` 置于有效项之后、不受 `topN` 限制。
pub fn aggregate(payload: &Payload, result: &ResultSet, request_json: &str) -> CoreResult<Value> {
    let request = request_object(request_json)?;
    let dimension = request_dimension(&request)?;
    let limit = optional_limit(&request, "topN")?;
    let Distribution { mut items, missing } = count(payload, result, dimension);
    order_items(&mut items);
    let total_distinct = items.len();
    let truncated = limit.is_some_and(|limit| total_distinct > limit);
    if let Some(limit) = limit {
        items.truncate(limit);
    }
    let mut out: Vec<Value> = items
        .into_iter()
        .map(|(value, count)| json!({ "value": value, "count": count }))
        .collect();
    if missing > 0 {
        out.push(json!({ "missing": true, "count": missing }));
    }
    Ok(json!({
        "items": out,
        "totalDistinct": total_distinct,
        "truncated": truncated,
    }))
}

/// `crashKinds`：缺省 / `null` / 空数组表示不筛选；集合外或非整数拒绝。
fn crash_kinds(request: &Map<String, Value>) -> CoreResult<Vec<u8>> {
    let Some(value) = request.get("crashKinds") else {
        return Ok(Vec::new());
    };
    if value.is_null() {
        return Ok(Vec::new());
    }
    let list = value
        .as_array()
        .ok_or_else(|| CoreError::invalid_arg("crashKinds"))?;
    let mut kinds = Vec::with_capacity(list.len());
    for item in list {
        let number = item
            .as_i64()
            .ok_or_else(|| CoreError::invalid_arg("crashKinds"))?;
        let kind = u8::try_from(number).map_err(|_| CoreError::invalid_arg("crashKinds"))?;
        if !valid_kind(kind) {
            return Err(CoreError::invalid_arg("crashKinds"));
        }
        if !kinds.contains(&kind) {
            kinds.push(kind);
        }
    }
    Ok(kinds)
}

/// 崩溃类别集合：与 `logcore/paging` 当前编码集合一致（0–3）。
fn valid_kind(kind: u8) -> bool {
    matches!(kind, KIND_JAVA | KIND_NATIVE | KIND_ANR | KIND_TOMBSTONE)
}

fn in_result_set(result: &ResultSet, row: i32) -> bool {
    if row < 0 {
        return false;
    }
    let row = row as u32;
    match result {
        ResultSet::Identity { rows } => row < *rows,
        ResultSet::Rows(rows) => rows.binary_search(&row).is_ok(),
    }
}

fn dict_value(dict: &[String], id: i32) -> Option<String> {
    if id < 0 {
        None
    } else {
        dict.get(id as usize).cloned()
    }
}

/// 崩溃事件清单：请求 `{"crashKinds":[...],"limit":N}`，
/// 响应 `{"items":[...],"total":N,"truncated":bool}`。
/// 项为 `{"row","kind","exceptionType","packageName","pid","tid"}`，缺失值 `null`。
pub fn crashes(payload: &Payload, result: &ResultSet, request_json: &str) -> CoreResult<Value> {
    let request = request_object(request_json)?;
    let kinds = crash_kinds(&request)?;
    let limit = optional_limit(&request, "limit")?;
    let mut matched: Vec<&CrashEntry> = payload
        .crashes
        .iter()
        .filter(|entry| in_result_set(result, entry.row))
        .filter(|entry| kinds.is_empty() || kinds.contains(&entry.kind))
        .collect();
    matched.sort_by_key(|entry| entry.row);
    let total = matched.len();
    let truncated = limit.is_some_and(|limit| total > limit);
    if let Some(limit) = limit {
        matched.truncate(limit);
    }
    let items: Vec<Value> = matched
        .into_iter()
        .map(|entry| {
            json!({
                "row": entry.row,
                "kind": entry.kind,
                "exceptionType": dict_value(&payload.exc_types, entry.exc_id),
                "packageName": dict_value(&payload.pkgs, entry.pkg_id),
                "pid": (entry.pid >= 0).then_some(entry.pid),
                "tid": (entry.tid >= 0).then_some(entry.tid),
            })
        })
        .collect();
    Ok(json!({ "items": items, "total": total, "truncated": truncated }))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::error::INVALID_ARG;

    #[derive(Clone, Copy)]
    struct Row {
        level: u8,
        pid: i32,
        tag: Option<&'static str>,
        minute: u8,
    }

    impl Default for Row {
        fn default() -> Self {
            Self {
                level: 3,
                pid: 100,
                tag: Some("Tag"),
                minute: 0,
            }
        }
    }

    fn payload_of(rows: &[Row]) -> Payload {
        let mut tags: Vec<String> = Vec::new();
        let mut tag_ids = Vec::with_capacity(rows.len());
        for row in rows {
            match row.tag {
                Some(tag) => {
                    let id = match tags.iter().position(|existing| existing == tag) {
                        Some(id) => id as i32,
                        None => {
                            tags.push(tag.to_string());
                            (tags.len() - 1) as i32
                        }
                    };
                    tag_ids.push(id);
                }
                None => tag_ids.push(-1),
            }
        }
        let n = rows.len();
        Payload {
            offs: vec![0; n],
            lens: vec![0; n],
            moff: vec![0; n],
            minutes: rows.iter().map(|row| row.minute).collect(),
            pids: rows.iter().map(|row| row.pid).collect(),
            tids: vec![1; n],
            lvls: rows.iter().map(|row| row.level).collect(),
            tag_ids,
            tags,
            exc_types: Vec::new(),
            pkgs: Vec::new(),
            crashes: Vec::new(),
            skipped: Vec::new(),
            dlt: None,
        }
    }

    fn identity(payload: &Payload) -> ResultSet {
        ResultSet::identity(payload.row_count() as u32)
    }

    fn items_of(value: &Value) -> &[Value] {
        value["items"].as_array().unwrap()
    }

    fn assert_invalid(err: CoreError, field: &str) {
        assert_eq!(err.code, INVALID_ARG);
        assert_eq!(
            err.params.get("field").and_then(Value::as_str),
            Some(field)
        );
    }

    fn crash(row: i32, kind: u8) -> CrashEntry {
        CrashEntry {
            row,
            exc_id: -1,
            pkg_id: -1,
            pid: -1,
            tid: -1,
            kind,
        }
    }

    fn crash_payload(rows: usize, crashes: Vec<CrashEntry>) -> Payload {
        let mut payload = payload_of(&vec![Row::default(); rows]);
        payload.crashes = crashes;
        payload
    }

    // ── 2.1 四维分布计数 ──

    #[test]
    fn aggregate_level_distribution() {
        let payload = payload_of(&[
            Row {
                level: 3,
                ..Default::default()
            },
            Row {
                level: 3,
                ..Default::default()
            },
            Row {
                level: 4,
                ..Default::default()
            },
        ]);
        let value = aggregate(&payload, &identity(&payload), r#"{"dimension":"level"}"#).unwrap();
        assert_eq!(items_of(&value).len(), 2);
        assert_eq!(items_of(&value)[0]["value"], 3);
        assert_eq!(items_of(&value)[0]["count"], 2);
        assert_eq!(items_of(&value)[1]["value"], 4);
        assert_eq!(items_of(&value)[1]["count"], 1);
        assert_eq!(value["totalDistinct"], 2);
        assert_eq!(value["truncated"], false);
    }

    #[test]
    fn aggregate_level_unknown_bucket() {
        let payload = payload_of(&[
            Row {
                level: 3,
                ..Default::default()
            },
            Row {
                level: 0,
                ..Default::default()
            },
            Row {
                level: 0,
                ..Default::default()
            },
        ]);
        let value = aggregate(&payload, &identity(&payload), r#"{"dimension":"level"}"#).unwrap();
        let items = items_of(&value);
        assert_eq!(items.len(), 2);
        assert_eq!(items[0]["value"], 3);
        assert_eq!(items[0]["count"], 1);
        assert_eq!(items[1]["missing"], true);
        assert_eq!(items[1]["count"], 2);
        assert_eq!(value["totalDistinct"], 1);
    }

    #[test]
    fn aggregate_pid_unknown_bucket() {
        let payload = payload_of(&[
            Row {
                pid: 7,
                ..Default::default()
            },
            Row {
                pid: -1,
                ..Default::default()
            },
            Row {
                pid: -1,
                ..Default::default()
            },
        ]);
        let value = aggregate(&payload, &identity(&payload), r#"{"dimension":"pid"}"#).unwrap();
        let items = items_of(&value);
        assert_eq!(items.len(), 2);
        assert_eq!(items[0]["value"], 7);
        assert_eq!(items[0]["count"], 1);
        assert_eq!(items[1]["missing"], true);
        assert_eq!(items[1]["count"], 2);
    }

    #[test]
    fn aggregate_tag_missing_bucket() {
        let mut payload = payload_of(&[
            Row {
                tag: Some("A"),
                ..Default::default()
            },
            Row {
                tag: None,
                ..Default::default()
            },
            Row {
                tag: Some("B"),
                ..Default::default()
            },
        ]);
        payload.tag_ids[2] = 99; // 字典越界同样计为缺失
        let value = aggregate(&payload, &identity(&payload), r#"{"dimension":"tag"}"#).unwrap();
        let items = items_of(&value);
        assert_eq!(items.len(), 2);
        assert_eq!(items[0]["value"], "A");
        assert_eq!(items[0]["count"], 1);
        assert_eq!(items[1]["missing"], true);
        assert_eq!(items[1]["count"], 2);
    }

    #[test]
    fn aggregate_minute_unknown_bucket() {
        let payload = payload_of(&[
            Row {
                minute: 5,
                ..Default::default()
            },
            Row {
                minute: 255,
                ..Default::default()
            },
            Row {
                minute: 255,
                ..Default::default()
            },
        ]);
        let value = aggregate(&payload, &identity(&payload), r#"{"dimension":"minute"}"#).unwrap();
        let items = items_of(&value);
        assert_eq!(items.len(), 2);
        assert_eq!(items[0]["value"], 5);
        assert_eq!(items[0]["count"], 1);
        assert_eq!(items[1]["missing"], true);
        assert_eq!(items[1]["count"], 2);
    }

    #[test]
    fn aggregate_minute_is_hour_minute() {
        let payload = payload_of(&[Row {
            minute: 34,
            ..Default::default()
        }]);
        let value = aggregate(&payload, &identity(&payload), r#"{"dimension":"minute"}"#).unwrap();
        let items = items_of(&value);
        assert_eq!(items.len(), 1);
        assert_eq!(items[0]["value"], 34, "取小时内分钟，不按当日累计分钟");
        assert_eq!(items[0]["count"], 1);
    }

    #[test]
    fn aggregate_invalid_dimension_rejected() {
        let payload = payload_of(&[Row::default()]);
        let result = identity(&payload);
        assert_invalid(
            aggregate(&payload, &result, r#"{"dimension":"hour"}"#).unwrap_err(),
            "dimension",
        );
        assert_invalid(aggregate(&payload, &result, "{}").unwrap_err(), "dimension");
        assert_invalid(
            aggregate(&payload, &result, "not json").unwrap_err(),
            "request",
        );
    }

    // ── DLT 头部三维度（ecu / apid / type） ──

    /// 三行 DLT 行：ecu 两行 MOBI + 一行缺失；apid 三行各有归属；type 两行 log + 一行缺失。
    fn dlt_payload() -> Payload {
        let mut payload = payload_of(&[Row::default(), Row::default(), Row::default()]);
        payload.dlt = Some(DltMeta {
            ecus: vec!["MOBI".into()],
            ecu_ids: vec![0, 0, -1],
            apids: vec!["SENS".into(), "AJP8".into()],
            apid_ids: vec![0, -1, 1],
            types: vec!["log".into()],
            type_ids: vec![0, 0, -1],
            ..Default::default()
        });
        payload
    }

    #[test]
    fn aggregate_ecu_distribution() {
        let payload = dlt_payload();
        let value = aggregate(&payload, &identity(&payload), r#"{"dimension":"ecu"}"#).unwrap();
        let items = items_of(&value);
        assert_eq!(items.len(), 2);
        assert_eq!(items[0]["value"], "MOBI");
        assert_eq!(items[0]["count"], 2);
        assert_eq!(items[1]["missing"], true);
        assert_eq!(items[1]["count"], 1);
        assert_eq!(value["totalDistinct"], 1);
    }

    #[test]
    fn aggregate_apid_distribution() {
        let payload = dlt_payload();
        let value = aggregate(&payload, &identity(&payload), r#"{"dimension":"apid"}"#).unwrap();
        let items = items_of(&value);
        assert_eq!(items.len(), 3);
        // 计数相同按取值升序（文本按 UTF-8 字节序）：AJP8 < SENS。
        assert_eq!(items[0]["value"], "AJP8");
        assert_eq!(items[0]["count"], 1);
        assert_eq!(items[1]["value"], "SENS");
        assert_eq!(items[1]["count"], 1);
        assert_eq!(items[2]["missing"], true);
        assert_eq!(items[2]["count"], 1);
    }

    #[test]
    fn aggregate_type_distribution() {
        let payload = dlt_payload();
        let value = aggregate(&payload, &identity(&payload), r#"{"dimension":"type"}"#).unwrap();
        let items = items_of(&value);
        assert_eq!(items.len(), 2);
        assert_eq!(items[0]["value"], "log");
        assert_eq!(items[0]["count"], 2);
        assert_eq!(items[1]["missing"], true);
        assert_eq!(items[1]["count"], 1);
    }

    #[test]
    fn aggregate_dlt_dims_all_missing_for_plain_payload() {
        // 非 DLT 源（payload 无 DLT 元数据）：三维度整体归缺失桶，不视为错误。
        let payload = payload_of(&[Row::default(), Row::default()]);
        for dimension in ["ecu", "apid", "type"] {
            let request = format!(r#"{{"dimension":"{dimension}"}}"#);
            let value = aggregate(&payload, &identity(&payload), &request).unwrap();
            let items = items_of(&value);
            assert_eq!(items.len(), 1, "dimension={dimension}");
            assert_eq!(items[0]["missing"], true, "dimension={dimension}");
            assert_eq!(items[0]["count"], 2, "dimension={dimension}");
        }
    }

    #[test]
    fn aggregate_dlt_dim_dict_out_of_range_is_missing() {
        let mut payload = dlt_payload();
        if let Some(dlt) = payload.dlt.as_mut() {
            dlt.ecu_ids[0] = 99; // 字典越界同样计为缺失
        }
        let value = aggregate(&payload, &identity(&payload), r#"{"dimension":"ecu"}"#).unwrap();
        let items = items_of(&value);
        assert_eq!(items.len(), 2);
        assert_eq!(items[0]["value"], "MOBI");
        assert_eq!(items[0]["count"], 1);
        assert_eq!(items[1]["missing"], true);
        assert_eq!(items[1]["count"], 2);
    }

    // ── 2.2 排序与截断 ──

    #[test]
    fn aggregate_topn_truncated() {
        let payload = payload_of(&[
            Row {
                level: 3,
                ..Default::default()
            },
            Row {
                level: 3,
                ..Default::default()
            },
            Row {
                level: 3,
                ..Default::default()
            },
            Row {
                level: 4,
                ..Default::default()
            },
            Row {
                level: 4,
                ..Default::default()
            },
            Row {
                level: 5,
                ..Default::default()
            },
        ]);
        let value = aggregate(
            &payload,
            &identity(&payload),
            r#"{"dimension":"level","topN":2}"#,
        )
        .unwrap();
        let items = items_of(&value);
        assert_eq!(items.len(), 2);
        assert_eq!(items[0]["value"], 3);
        assert_eq!(items[0]["count"], 3);
        assert_eq!(items[1]["value"], 4);
        assert_eq!(items[1]["count"], 2);
        assert_eq!(value["totalDistinct"], 3);
        assert_eq!(value["truncated"], true);
    }

    #[test]
    fn aggregate_tie_order_stable() {
        let payload = payload_of(&[
            Row {
                level: 4,
                ..Default::default()
            },
            Row {
                level: 3,
                ..Default::default()
            },
        ]);
        let value = aggregate(&payload, &identity(&payload), r#"{"dimension":"level"}"#).unwrap();
        let items = items_of(&value);
        assert_eq!(items[0]["value"], 3, "同计数时取值小者在前");
        assert_eq!(items[1]["value"], 4);
    }

    #[test]
    fn aggregate_missing_item_not_truncated() {
        let payload = payload_of(&[
            Row {
                level: 3,
                ..Default::default()
            },
            Row {
                level: 3,
                ..Default::default()
            },
            Row {
                level: 4,
                ..Default::default()
            },
            Row {
                level: 0,
                ..Default::default()
            },
        ]);
        let value = aggregate(
            &payload,
            &identity(&payload),
            r#"{"dimension":"level","topN":1}"#,
        )
        .unwrap();
        let items = items_of(&value);
        assert_eq!(items.len(), 2);
        assert_eq!(items[0]["value"], 3);
        assert_eq!(items[0]["count"], 2);
        assert_eq!(items[1]["missing"], true);
        assert_eq!(items[1]["count"], 1);
        assert_eq!(value["truncated"], true);
    }

    #[test]
    fn aggregate_missing_item_absent_when_none() {
        let payload = payload_of(&[Row::default(), Row::default()]);
        let value = aggregate(&payload, &identity(&payload), r#"{"dimension":"level"}"#).unwrap();
        assert!(items_of(&value).iter().all(|item| item.get("missing").is_none()));
        assert_eq!(items_of(&value).len(), 1);
    }

    #[test]
    fn aggregate_topn_negative_rejected() {
        let payload = payload_of(&[Row::default()]);
        assert_invalid(
            aggregate(
                &payload,
                &identity(&payload),
                r#"{"dimension":"level","topN":-1}"#,
            )
            .unwrap_err(),
            "topN",
        );
    }

    #[test]
    fn aggregate_tag_order_stable() {
        let payload = payload_of(&[
            Row {
                tag: Some("z"),
                ..Default::default()
            },
            Row {
                tag: Some("中"),
                ..Default::default()
            },
            Row {
                tag: Some("a"),
                ..Default::default()
            },
        ]);
        let value = aggregate(&payload, &identity(&payload), r#"{"dimension":"tag"}"#).unwrap();
        let values: Vec<&str> = items_of(&value)
            .iter()
            .map(|item| item["value"].as_str().unwrap())
            .collect();
        assert_eq!(values, vec!["a", "z", "中"], "按 UTF-8 字节序升序");
    }

    // ── 2.3 计数不变量 ──

    #[test]
    fn aggregate_counts_sum_to_result_rows() {
        let payload = payload_of(&[
            Row {
                level: 3,
                pid: 1,
                tag: Some("A"),
                minute: 1,
            },
            Row {
                level: 0,
                pid: -1,
                tag: None,
                minute: 255,
            },
            Row {
                level: 4,
                pid: 1,
                tag: Some("B"),
                minute: 2,
            },
            Row {
                level: 5,
                pid: 2,
                tag: Some("A"),
                minute: 255,
            },
            Row {
                level: 0,
                pid: 2,
                tag: None,
                minute: 3,
            },
            Row {
                level: 3,
                pid: -1,
                tag: Some("B"),
                minute: 4,
            },
        ]);
        let result = ResultSet::from_rows(vec![0, 2, 3, 5], 6);
        for dimension in ["level", "tag", "pid", "minute"] {
            let request = format!(r#"{{"dimension":"{dimension}"}}"#);
            let value = aggregate(&payload, &result, &request).unwrap();
            let sum: u64 = items_of(&value)
                .iter()
                .map(|item| item["count"].as_u64().unwrap())
                .sum();
            assert_eq!(sum, 4, "维度 {dimension} 各计数之和应等于结果集行数");
        }
    }

    #[test]
    fn aggregate_empty_result_set() {
        let payload = payload_of(&[Row::default(), Row::default()]);
        let value = aggregate(&payload, &ResultSet::identity(0), r#"{"dimension":"level"}"#)
            .unwrap();
        assert!(items_of(&value).is_empty());
        assert_eq!(value["totalDistinct"], 0);
        assert_eq!(value["truncated"], false);
    }

    // ── 3.1 结果集内崩溃清单 ──

    #[test]
    fn crashes_only_within_result_set() {
        let mut payload = crash_payload(5, vec![crash(1, 0), crash(3, 0)]);
        payload.exc_types = vec!["java.lang.RuntimeException".to_string()];
        payload.pkgs = vec!["com.example.app".to_string()];
        payload.crashes[0].exc_id = 0;
        payload.crashes[0].pkg_id = 0;
        payload.crashes[0].pid = 100;
        payload.crashes[0].tid = 200;
        let result = ResultSet::from_rows(vec![1], 5);
        let value = crashes(&payload, &result, "{}").unwrap();
        let items = items_of(&value);
        assert_eq!(items.len(), 1);
        assert_eq!(items[0]["row"], 1);
        assert_eq!(items[0]["kind"], 0);
        assert_eq!(items[0]["exceptionType"], "java.lang.RuntimeException");
        assert_eq!(items[0]["packageName"], "com.example.app");
        assert_eq!(items[0]["pid"], 100);
        assert_eq!(items[0]["tid"], 200);
        assert_eq!(value["total"], 1);

        let excluded = crashes(&payload, &ResultSet::from_rows(vec![0, 2], 5), "{}").unwrap();
        assert!(items_of(&excluded).is_empty(), "结果集外的崩溃不出现");
        assert_eq!(excluded["total"], 0);
    }

    #[test]
    fn crashes_empty_fields_allowed() {
        let payload = crash_payload(3, vec![crash(0, 2)]);
        let value = crashes(&payload, &identity(&payload), "{}").unwrap();
        let item = &items_of(&value)[0];
        for key in ["exceptionType", "packageName", "pid", "tid"] {
            assert!(
                item.get(key).is_some_and(Value::is_null),
                "缺失字段 {key} 应以 null 返回"
            );
        }
    }

    #[test]
    fn crashes_ordered_by_doc_row() {
        let payload = crash_payload(10, vec![crash(5, 0), crash(2, 0), crash(8, 0)]);
        let value = crashes(&payload, &identity(&payload), "{}").unwrap();
        let rows: Vec<i64> = items_of(&value)
            .iter()
            .map(|item| item["row"].as_i64().unwrap())
            .collect();
        assert_eq!(rows, vec![2, 5, 8]);
    }

    #[test]
    fn crashes_unknown_kind_passthrough() {
        let payload = crash_payload(3, vec![crash(1, 7)]);
        let value = crashes(&payload, &identity(&payload), "{}").unwrap();
        let item = &items_of(&value)[0];
        assert_eq!(item["kind"], 7, "集合外编码原样返回");
        assert_eq!(value["total"], 1);
    }

    // ── 3.2 类别筛选与条数上限 ──

    #[test]
    fn crashes_kind_filter() {
        let payload = crash_payload(5, vec![crash(0, 0), crash(1, 1), crash(2, 2)]);
        let value = crashes(
            &payload,
            &identity(&payload),
            r#"{"crashKinds":[1]}"#,
        )
        .unwrap();
        let items = items_of(&value);
        assert_eq!(items.len(), 1);
        assert_eq!(items[0]["kind"], 1);
        assert_eq!(value["total"], 1);

        let empty = crashes(
            &payload,
            &identity(&payload),
            r#"{"crashKinds":[]}"#,
        )
        .unwrap();
        assert_eq!(items_of(&empty).len(), 3, "空集合视为不筛选");
    }

    #[test]
    fn crashes_kind_out_of_range_rejected() {
        let payload = crash_payload(3, vec![crash(0, 0)]);
        for request in [r#"{"crashKinds":[4]}"#, r#"{"crashKinds":[-1]}"#] {
            assert_invalid(
                crashes(&payload, &identity(&payload), request).unwrap_err(),
                "crashKinds",
            );
        }
    }

    #[test]
    fn crashes_limit_truncated_total_kept() {
        let payload = crash_payload(5, vec![crash(0, 0), crash(1, 0), crash(2, 0)]);
        let value = crashes(&payload, &identity(&payload), r#"{"limit":1}"#).unwrap();
        assert_eq!(items_of(&value).len(), 1);
        assert_eq!(value["total"], 3, "总数为截断前数量");
        assert_eq!(value["truncated"], true);
    }

    #[test]
    fn crashes_limit_zero_all() {
        let payload = crash_payload(5, vec![crash(0, 0), crash(1, 0), crash(2, 0)]);
        let value = crashes(&payload, &identity(&payload), r#"{"limit":0}"#).unwrap();
        assert_eq!(items_of(&value).len(), 3);
        assert_eq!(value["total"], 3);
        assert_eq!(value["truncated"], false);
    }

    #[test]
    fn crashes_limit_negative_rejected() {
        let payload = crash_payload(3, vec![crash(0, 0)]);
        assert_invalid(
            crashes(&payload, &identity(&payload), r#"{"limit":-1}"#).unwrap_err(),
            "limit",
        );
    }

    #[test]
    fn crashes_total_after_kind_filter() {
        let payload = crash_payload(5, vec![crash(0, 0), crash(1, 0), crash(2, 1)]);
        let value = crashes(
            &payload,
            &identity(&payload),
            r#"{"crashKinds":[0],"limit":1}"#,
        )
        .unwrap();
        assert_eq!(value["total"], 2, "总数为类别筛选后、截断前数量");
        assert_eq!(items_of(&value).len(), 1);
        assert_eq!(value["truncated"], true);
    }
}
