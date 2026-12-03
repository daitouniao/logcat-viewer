//! 事件通道（design D22）与原子进度（design D16）。

use std::collections::VecDeque;
use std::sync::atomic::{AtomicI64, AtomicU64, AtomicU8, Ordering};
use std::sync::{Mutex, MutexGuard};

use serde_json::{json, Value};

use crate::error::CoreError;

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Stage {
    Opening = 0,
    Spooling = 1,
    Indexing = 2,
    Capturing = 3,
    Draining = 4,
    /// 本地解码（DLT）：解码 → 索引 → 完成，阶段序固定单调。
    Decoding = 5,
}

impl Stage {
    pub fn wire(self) -> &'static str {
        match self {
            Stage::Opening => "Opening",
            Stage::Spooling => "Spooling",
            Stage::Indexing => "Indexing",
            Stage::Capturing => "Capturing",
            Stage::Draining => "Draining",
            Stage::Decoding => "Decoding",
        }
    }

    pub fn from_u8(v: u8) -> Stage {
        match v {
            1 => Stage::Spooling,
            2 => Stage::Indexing,
            3 => Stage::Capturing,
            4 => Stage::Draining,
            5 => Stage::Decoding,
            _ => Stage::Opening,
        }
    }
}

/// 原子进度快照：`total = -1` 表示 null。
#[derive(Debug)]
pub struct Progress {
    stage: AtomicU8,
    value: AtomicU64,
    total: AtomicI64,
}

impl Default for Progress {
    fn default() -> Self {
        Self {
            stage: AtomicU8::new(Stage::Opening as u8),
            value: AtomicU64::new(0),
            total: AtomicI64::new(-1),
        }
    }
}

impl Progress {
    pub fn set_stage(&self, stage: Stage, total: Option<u64>) {
        self.stage.store(stage as u8, Ordering::SeqCst);
        self.value.store(0, Ordering::SeqCst);
        self.total
            .store(total.map(|t| t as i64).unwrap_or(-1), Ordering::SeqCst);
    }

    /// 同一阶段内单调推进。
    pub fn advance(&self, value: u64) {
        let mut current = self.value.load(Ordering::SeqCst);
        while value > current {
            match self.value.compare_exchange(
                current,
                value,
                Ordering::SeqCst,
                Ordering::SeqCst,
            ) {
                Ok(_) => break,
                Err(actual) => current = actual,
            }
        }
    }

    pub fn add(&self, delta: u64) {
        self.value.fetch_add(delta, Ordering::SeqCst);
    }

    pub fn stage(&self) -> Stage {
        Stage::from_u8(self.stage.load(Ordering::SeqCst))
    }

    pub fn value(&self) -> u64 {
        self.value.load(Ordering::SeqCst)
    }

    pub fn total(&self) -> Option<u64> {
        match self.total.load(Ordering::SeqCst) {
            -1 => None,
            v => Some(v as u64),
        }
    }

    pub fn to_json(&self) -> Value {
        json!({
            "stage": self.stage().wire(),
            "value": self.value(),
            "total": self.total().map(Value::from).unwrap_or(Value::Null),
        })
    }
}

#[derive(Clone, Debug)]
pub enum Event {
    Stage {
        stage: Stage,
        value: u64,
        total: Option<u64>,
    },
    Appended {
        rows: u64,
        total_rows: u64,
    },
    FilterAppended {
        matched_rows: u64,
        matched_total_rows: u64,
        doc_total_rows: u64,
    },
    Warning {
        kind: &'static str,
        params: Value,
    },
    Stopped,
    Done,
    Error(CoreError),
}

impl Event {
    pub fn to_json(&self) -> Value {
        match self {
            Event::Stage {
                stage,
                value,
                total,
            } => json!({
                "type": "stage",
                "stage": stage.wire(),
                "value": value,
                "total": total.map(Value::from).unwrap_or(Value::Null),
            }),
            Event::Appended { rows, total_rows } => json!({
                "type": "appended",
                "rows": rows,
                "totalRows": total_rows,
            }),
            Event::FilterAppended {
                matched_rows,
                matched_total_rows,
                doc_total_rows,
            } => json!({
                "type": "filter_appended",
                "matchedRows": matched_rows,
                "matchedTotalRows": matched_total_rows,
                "docTotalRows": doc_total_rows,
            }),
            Event::Warning { kind, params } => json!({
                "type": "warning",
                "kind": kind,
                "params": params,
            }),
            Event::Stopped => json!({ "type": "stopped" }),
            Event::Done => json!({ "type": "done" }),
            Event::Error(e) => json!({ "type": "error", "code": e.code, "params": e.params }),
        }
    }

    pub fn is_terminal(&self) -> bool {
        matches!(self, Event::Stopped | Event::Done | Event::Error(_))
    }

    pub fn kind(&self) -> &'static str {
        match self {
            Event::Stage { .. } => "stage",
            Event::Appended { .. } => "appended",
            Event::FilterAppended { .. } => "filter_appended",
            Event::Warning { .. } => "warning",
            Event::Stopped => "stopped",
            Event::Done => "done",
            Event::Error(_) => "error",
        }
    }
}

#[derive(Default, Debug)]
pub struct EventQueue {
    inner: Mutex<VecDeque<Event>>,
}

impl EventQueue {
    /// 中毒容忍取锁：panic 事件必须能在持锁线程已 panic 的情况下送达宿主。
    fn lock(&self) -> MutexGuard<'_, VecDeque<Event>> {
        self.inner.lock().unwrap_or_else(|e| e.into_inner())
    }

    pub fn push(&self, event: Event) {
        self.lock().push_back(event);
    }

    /// 一次取走全部待处理事件（不合并、不丢弃）。
    pub fn drain_all(&self) -> Vec<Event> {
        let mut guard = self.lock();
        guard.drain(..).collect()
    }

    pub fn clear(&self) {
        self.lock().clear();
    }

    pub fn len(&self) -> usize {
        self.lock().len()
    }
}

pub fn events_json(events: &[Event]) -> Value {
    Value::Array(events.iter().map(Event::to_json).collect())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::error::{CoreError, DIRECT_OPEN_FAILED, IO_ERROR};

    #[test]
    fn events_payload_matches_schema() {
        let stage = Event::Stage {
            stage: Stage::Indexing,
            value: 10,
            total: Some(100),
        };
        let appended = Event::Appended {
            rows: 5,
            total_rows: 15,
        };
        let filter_appended = Event::FilterAppended {
            matched_rows: 3,
            matched_total_rows: 13,
            doc_total_rows: 15,
        };
        let error = Event::Error(
            CoreError::new(DIRECT_OPEN_FAILED)
                .with("path", Value::from("C:\\a.log"))
                .with("osError", Value::from(2)),
        );
        let json = events_json(&[
            stage,
            appended,
            filter_appended,
            Event::Stopped,
            Event::Done,
            error,
        ]);
        let arr = json.as_array().unwrap();
        assert_eq!(arr.len(), 6);
        assert_eq!(arr[0]["type"], "stage");
        assert_eq!(arr[0]["stage"], "Indexing");
        assert_eq!(arr[0]["value"], 10);
        assert_eq!(arr[0]["total"], 100);
        assert_eq!(arr[1]["type"], "appended");
        assert_eq!(arr[1]["rows"], 5);
        assert_eq!(arr[1]["totalRows"], 15);
        assert_eq!(arr[2]["type"], "filter_appended");
        assert_eq!(arr[2]["matchedRows"], 3);
        assert_eq!(arr[2]["matchedTotalRows"], 13);
        assert_eq!(arr[2]["docTotalRows"], 15);
        assert_eq!(arr[3], json!({"type":"stopped"}));
        assert_eq!(arr[4], json!({"type":"done"}));
        assert_eq!(arr[5]["type"], "error");
        assert_eq!(arr[5]["code"], DIRECT_OPEN_FAILED);
        assert_eq!(arr[5]["params"]["path"], "C:\\a.log");
    }

    #[test]
    fn poll_events_returns_all_pending() {
        let q = EventQueue::default();
        assert_eq!(events_json(&q.drain_all()), json!([]));
        q.push(Event::Done);
        q.push(Event::Appended { rows: 1, total_rows: 1 });
        let all = q.drain_all();
        assert_eq!(all.len(), 2);
        assert_eq!(q.len(), 0);
    }

    #[test]
    fn event_queue_accepts_after_mutex_poisoned() {
        let q = EventQueue::default();
        std::thread::scope(|s| {
            let h = s.spawn(|| {
                let _g = q.inner.lock().unwrap();
                panic!("poison the queue");
            });
            assert!(h.join().is_err(), "线程应以 panic 结束");
        });
        assert!(q.inner.is_poisoned(), "互斥量应已中毒");
        q.push(Event::Done);
        let all = q.drain_all();
        assert_eq!(all.len(), 1);
        assert_eq!(all[0].kind(), "done");
        assert_eq!(q.len(), 0);
        q.clear();
    }

    #[test]
    fn events_stage_progress_monotonic() {
        let p = Progress::default();
        assert_eq!(p.to_json()["stage"], "Opening");
        assert!(p.to_json()["total"].is_null());
        p.set_stage(Stage::Indexing, Some(100));
        p.advance(10);
        p.advance(5); // 不倒退
        assert_eq!(p.value(), 10);
        p.advance(50);
        assert_eq!(p.value(), 50);
        assert_eq!(p.total(), Some(100));
        p.set_stage(Stage::Spooling, None);
        assert_eq!(p.value(), 0, "切换阶段归零");
        assert_eq!(p.total(), None);
    }

    #[test]
    fn progress_total_null_when_unknown() {
        let p = Progress::default();
        p.set_stage(Stage::Capturing, None);
        let json = p.to_json();
        assert_eq!(json["stage"], "Capturing");
        assert_eq!(json["total"], Value::Null);
        assert_eq!(json["value"], 0);
    }

    #[test]
    fn events_error_params_match_schema() {
        let e = CoreError::new(IO_ERROR)
            .with("path", Value::from("C:\\t\\a.log"))
            .with("osError", Value::from(5));
        let json = Event::Error(e).to_json();
        assert_eq!(json["type"], "error");
        assert_eq!(json["params"]["osError"], 5);
        assert!(Event::Error(CoreError::new(IO_ERROR)).is_terminal());
        assert!(!Event::Appended { rows: 0, total_rows: 0 }.is_terminal());
    }

    #[test]
    fn event_types_are_seven() {
        let kinds = [
            Event::Stage { stage: Stage::Opening, value: 0, total: None }.kind(),
            Event::Appended { rows: 1, total_rows: 1 }.kind(),
            Event::FilterAppended {
                matched_rows: 1,
                matched_total_rows: 1,
                doc_total_rows: 1,
            }
            .kind(),
            Event::Warning { kind: "marksPersistFailed", params: json!({}) }.kind(),
            Event::Stopped.kind(),
            Event::Done.kind(),
            Event::Error(CoreError::new(IO_ERROR)).kind(),
        ];
        assert_eq!(
            kinds,
            [
                "stage",
                "appended",
                "filter_appended",
                "warning",
                "stopped",
                "done",
                "error"
            ]
        );
    }

    #[test]
    fn warning_event_json_shape() {
        let e = Event::Warning {
            kind: "marksPersistFailed",
            params: json!({"path": "C:\\c\\a.lcm", "osError": 5}),
        };
        assert_eq!(
            e.to_json(),
            json!({
                "type": "warning",
                "kind": "marksPersistFailed",
                "params": {"path": "C:\\c\\a.lcm", "osError": 5},
            })
        );
        assert!(!e.is_terminal());
    }

    #[test]
    fn stage_wire_values_are_five() {
        let all = [
            Stage::Opening,
            Stage::Spooling,
            Stage::Indexing,
            Stage::Capturing,
            Stage::Draining,
        ];
        for (i, s) in all.iter().enumerate() {
            assert_eq!(Stage::from_u8(i as u8), *s);
            assert_eq!(Stage::from_u8(*s as u8), *s);
        }
        assert_eq!(Stage::from_u8(9), Stage::Opening);
    }
}