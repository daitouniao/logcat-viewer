//! 会话内行标记集合（design D1 / D5）：源级共享，独立锁。
//!
//! 集合按文档行号升序保存；标记操作幂等，导航严格排他且锚点宽松。

use std::collections::{BTreeSet, HashSet};
use std::ops::Bound::{Excluded, Unbounded};
use std::sync::Mutex;

#[derive(Default)]
pub struct Marks {
    rows: Mutex<BTreeSet<u32>>,
}

impl Marks {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn mark(&self, row: u32) {
        self.rows.lock().unwrap().insert(row);
    }

    pub fn unmark(&self, row: u32) {
        self.rows.lock().unwrap().remove(&row);
    }

    pub fn clear(&self) {
        self.rows.lock().unwrap().clear();
    }

    pub fn count(&self) -> u64 {
        self.rows.lock().unwrap().len() as u64
    }

    /// 严格排他：大于锚点的最小标记行；负锚点取首个。
    pub fn next(&self, anchor: i64) -> Option<u32> {
        let rows = self.rows.lock().unwrap();
        if anchor < 0 {
            return rows.iter().next().copied();
        }
        if anchor >= u32::MAX as i64 {
            return None;
        }
        rows.range((Excluded(anchor as u32), Unbounded))
            .next()
            .copied()
    }

    /// 严格排他：小于锚点的最大标记行；超出末行取末个，负锚点无结果。
    pub fn prev(&self, anchor: i64) -> Option<u32> {
        let rows = self.rows.lock().unwrap();
        if anchor <= 0 {
            return None;
        }
        let upper = if anchor > u32::MAX as i64 {
            Unbounded
        } else {
            Excluded(anchor as u32)
        };
        rows.range((Unbounded, upper)).next_back().copied()
    }

    /// 一次锁内取逐行状态；调用方已完成范围裁剪。
    pub fn snapshot_rows(&self, rows: &[u32]) -> Vec<bool> {
        let set = self.rows.lock().unwrap();
        rows.iter().map(|row| set.contains(row)).collect()
    }

    /// 全集合快照：供 `markedOnly` 在扫描开始冻结成员。
    pub fn snapshot_all(&self) -> HashSet<u32> {
        self.rows.lock().unwrap().iter().copied().collect()
    }

    /// 批量状态读取：一字节一行（0/1），前提是调用方已把长度裁到文档剩余行数内。
    pub fn bits(&self, start: u32, out: &mut [u8]) -> usize {
        let set = self.rows.lock().unwrap();
        for (i, slot) in out.iter_mut().enumerate() {
            let row = start.saturating_add(i as u32);
            *slot = u8::from(set.contains(&row));
        }
        out.len()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn marks_mark_unmark_idempotent() {
        let marks = Marks::new();
        marks.mark(5);
        marks.mark(5);
        assert_eq!(marks.count(), 1);
        marks.unmark(5);
        marks.unmark(5);
        assert_eq!(marks.count(), 0);
        marks.unmark(9);
        assert_eq!(marks.count(), 0);
    }

    #[test]
    fn marks_clear() {
        let marks = Marks::new();
        marks.mark(1);
        marks.mark(7);
        marks.clear();
        assert_eq!(marks.count(), 0);
        marks.clear();
        assert_eq!(marks.count(), 0);
    }

    #[test]
    fn marks_count() {
        let marks = Marks::new();
        assert_eq!(marks.count(), 0);
        marks.mark(2);
        marks.mark(5);
        assert_eq!(marks.count(), 2);
        marks.unmark(2);
        assert_eq!(marks.count(), 1);
    }

    #[test]
    fn marks_next_prev_strict() {
        let marks = Marks::new();
        for row in [2, 5, 9] {
            marks.mark(row);
        }
        assert_eq!(marks.next(5), Some(9));
        assert_eq!(marks.prev(5), Some(2));
        assert_eq!(marks.next(9), None);
        assert_eq!(marks.prev(2), None);
    }

    #[test]
    fn marks_next_prev_lenient_anchor() {
        let marks = Marks::new();
        for row in [2, 5, 9] {
            marks.mark(row);
        }
        assert_eq!(marks.next(-1), Some(2), "负锚点取首");
        assert_eq!(marks.prev(-1), None, "负锚点无前一个");
        assert_eq!(marks.next(10), None, "超尾无下一个");
        assert_eq!(marks.prev(10), Some(9), "超尾取末");
        assert_eq!(marks.prev(0), None, "零锚点无前一个");
        assert_eq!(
            marks.prev(i64::MAX),
            Some(9),
            "i64 超尾按集合边界处理"
        );
    }

    #[test]
    fn marks_snapshot_rows() {
        let marks = Marks::new();
        marks.mark(100);
        marks.mark(102);
        assert_eq!(
            marks.snapshot_rows(&[100, 101, 102, 103]),
            vec![true, false, true, false]
        );
        assert_eq!(marks.snapshot_rows(&[]), Vec::<bool>::new());
        assert_eq!(
            marks.snapshot_all(),
            HashSet::from([100u32, 102u32])
        );
    }

    #[test]
    fn marks_bits_short_tail() {
        let marks = Marks::new();
        marks.mark(100);
        marks.mark(102);
        let mut out = [7u8; 4];
        assert_eq!(marks.bits(100, &mut out), 4);
        assert_eq!(out, [1, 0, 1, 0]);
        let mut short = [7u8; 2];
        assert_eq!(marks.bits(101, &mut short), 2, "缓冲区短于剩余行时只写缓冲长度");
        assert_eq!(short, [0, 1]);
    }
}
