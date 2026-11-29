//! 标记持久化文件 `.lcm`（design D2）：定长头 + 逐条 `(row, offs, len)`，小端。
//!
//! 结构校验任一失败按整份不可读；身份与逐条复验由装载侧负责。

use std::fs::{self, File};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU64, Ordering};

use crate::identity::Identity;
use crate::marks::Marks;
use crate::sidecar::Payload;

pub const MAGIC: [u8; 4] = *b"LCMM";
pub const VERSION: i32 = 1;
pub const HEADER_SIZE: usize = 32;
pub const ENTRY_SIZE: usize = 16;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Entry {
    pub row: u32,
    pub offs: i64,
    pub len: i32,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Header {
    pub size: u64,
    pub head_hash: u64,
    pub row_count: u32,
    pub entry_count: u32,
}

pub fn encode(size: u64, head_hash: u64, row_count: u32, entries: &[Entry]) -> Vec<u8> {
    let mut out = Vec::with_capacity(HEADER_SIZE + ENTRY_SIZE * entries.len());
    out.extend_from_slice(&MAGIC);
    out.extend_from_slice(&VERSION.to_le_bytes());
    out.extend_from_slice(&size.to_le_bytes());
    out.extend_from_slice(&head_hash.to_le_bytes());
    out.extend_from_slice(&row_count.to_le_bytes());
    out.extend_from_slice(&(entries.len() as u32).to_le_bytes());
    for e in entries {
        out.extend_from_slice(&e.row.to_le_bytes());
        out.extend_from_slice(&e.offs.to_le_bytes());
        out.extend_from_slice(&e.len.to_le_bytes());
    }
    out
}

/// 整份结构校验并解码；任一不合法返回 `None`。
pub fn decode(bytes: &[u8]) -> Option<(Header, Vec<Entry>)> {
    if bytes.len() < HEADER_SIZE || bytes[..4] != MAGIC {
        return None;
    }
    let version = i32::from_le_bytes(bytes[4..8].try_into().unwrap());
    if version != VERSION {
        return None;
    }
    let header = Header {
        size: u64::from_le_bytes(bytes[8..16].try_into().unwrap()),
        head_hash: u64::from_le_bytes(bytes[16..24].try_into().unwrap()),
        row_count: u32::from_le_bytes(bytes[24..28].try_into().unwrap()),
        entry_count: u32::from_le_bytes(bytes[28..32].try_into().unwrap()),
    };
    let expected = HEADER_SIZE as u64 + header.entry_count as u64 * ENTRY_SIZE as u64;
    if bytes.len() as u64 != expected {
        return None;
    }
    if header.entry_count > header.row_count {
        return None;
    }
    let mut entries = Vec::with_capacity(header.entry_count as usize);
    let mut prev: Option<u32> = None;
    for chunk in bytes[HEADER_SIZE..].chunks_exact(ENTRY_SIZE) {
        let entry = Entry {
            row: u32::from_le_bytes(chunk[0..4].try_into().unwrap()),
            offs: i64::from_le_bytes(chunk[4..12].try_into().unwrap()),
            len: i32::from_le_bytes(chunk[12..16].try_into().unwrap()),
        };
        if entry.row >= header.row_count || entry.offs < 0 || entry.len < 0 {
            return None;
        }
        if prev.is_some_and(|p| entry.row <= p) {
            return None;
        }
        prev = Some(entry.row);
        entries.push(entry);
    }
    Some((header, entries))
}

pub fn load(path: &Path) -> Option<(Header, Vec<Entry>)> {
    decode(&fs::read(path).ok()?)
}

/// 存活规则乙：头指纹相同且当前文件未变短才恢复；逐条按当前索引复验，不符只丢该条。
/// 恢复只读：不重写、不删除文件；失效一律按空集合继续。
pub fn load_into(path: &Path, identity: &Identity, payload: &Payload, marks: &Marks) {
    let Some((header, entries)) = load(path) else {
        return;
    };
    if header.head_hash != identity.head_hash || identity.size < header.size {
        return;
    }
    let rows: Vec<u32> = entries
        .iter()
        .filter(|e| {
            let row = e.row as usize;
            row < payload.row_count()
                && payload.offs[row] == e.offs
                && payload.lens[row] == e.len
        })
        .map(|e| e.row)
        .collect();
    marks.replace_all(&rows);
}

/// 临时文件 + `sync_all` + 改名原子替换；失败清理临时文件。
pub fn save(
    path: &Path,
    size: u64,
    head_hash: u64,
    row_count: u32,
    entries: &[Entry],
) -> std::io::Result<()> {
    if let Some(dir) = path.parent() {
        fs::create_dir_all(dir)?;
    }
    let tmp = temp_path_for(path);
    let result = (|| {
        let mut f = File::create(&tmp)?;
        f.write_all(&encode(size, head_hash, row_count, entries))?;
        f.sync_all()?;
        drop(f);
        fs::rename(&tmp, path)
    })();
    if result.is_err() {
        let _ = fs::remove_file(&tmp);
    }
    #[cfg(test)]
    WRITE_LOG.lock().unwrap().push(path.to_path_buf());
    result
}

fn temp_path_for(path: &Path) -> PathBuf {
    static SEQ: AtomicU64 = AtomicU64::new(0);
    path.with_file_name(format!(
        "{}.tmp-{}",
        path.file_name().unwrap().to_string_lossy(),
        SEQ.fetch_add(1, Ordering::Relaxed)
    ))
}

#[cfg(test)]
static WRITE_LOG: std::sync::Mutex<Vec<PathBuf>> = std::sync::Mutex::new(Vec::new());

#[cfg(test)]
pub fn writes_to(path: &Path) -> usize {
    WRITE_LOG
        .lock()
        .unwrap()
        .iter()
        .filter(|p| p.as_path() == path)
        .count()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn sample_entries() -> Vec<Entry> {
        vec![
            Entry { row: 1, offs: 5, len: 7 },
            Entry { row: 9, offs: 100, len: 42 },
        ]
    }

    fn sample_bytes() -> Vec<u8> {
        encode(0x0102_0304_0506_0708, 0x1122_3344_5566_7788, 10, &sample_entries())
    }

    fn corrupt(index: usize, value: u8) -> Vec<u8> {
        let mut bytes = sample_bytes();
        bytes[index] = value;
        bytes
    }

    #[test]
    fn marks_persist_roundtrip() {
        let (header, entries) = decode(&sample_bytes()).unwrap();
        assert_eq!(header.size, 0x0102_0304_0506_0708);
        assert_eq!(header.head_hash, 0x1122_3344_5566_7788);
        assert_eq!(header.row_count, 10);
        assert_eq!(header.entry_count, 2);
        assert_eq!(entries, sample_entries());
        let empty = encode(11, 22, 0, &[]);
        let (h, e) = decode(&empty).unwrap();
        assert_eq!((h.entry_count, h.row_count), (0, 0));
        assert!(e.is_empty());
    }

    #[test]
    fn marks_persist_bytes_match_golden_dump() {
        let expected: Vec<u8> = vec![
            b'L', b'C', b'M', b'M', 1, 0, 0, 0, 8, 7, 6, 5, 4, 3, 2, 1, 0x88, 0x77, 0x66, 0x55,
            0x44, 0x33, 0x22, 0x11, 10, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0, 5, 0, 0, 0, 0, 0, 0, 0,
            7, 0, 0, 0, 9, 0, 0, 0, 100, 0, 0, 0, 0, 0, 0, 0, 42, 0, 0, 0,
        ];
        assert_eq!(sample_bytes(), expected);
    }

    #[test]
    fn marks_persist_rejects_bad_magic() {
        assert!(decode(&corrupt(0, b'X')).is_none());
        assert!(decode(&[]).is_none());
        assert!(decode(&sample_bytes()[..31]).is_none());
    }

    #[test]
    fn marks_persist_rejects_version() {
        let mut bytes = sample_bytes();
        bytes[4..8].copy_from_slice(&2i32.to_le_bytes());
        assert!(decode(&bytes).is_none());
    }

    #[test]
    fn marks_persist_rejects_length() {
        let mut short = sample_bytes();
        short.pop();
        assert!(decode(&short).is_none());
        let mut long = sample_bytes();
        long.push(0);
        assert!(decode(&long).is_none());
    }

    #[test]
    fn marks_persist_rejects_unsorted() {
        let mut bytes = sample_bytes();
        bytes[32..36].copy_from_slice(&9u32.to_le_bytes());
        bytes[48..52].copy_from_slice(&1u32.to_le_bytes());
        assert!(decode(&bytes).is_none());
        let mut equal = sample_bytes();
        equal[48..52].copy_from_slice(&1u32.to_le_bytes());
        assert!(decode(&equal).is_none(), "同号不严格升序");
    }

    #[test]
    fn marks_persist_rejects_oob_row() {
        let mut bytes = sample_bytes();
        bytes[48..52].copy_from_slice(&10u32.to_le_bytes());
        assert!(decode(&bytes).is_none(), "row 必须小于写入时行数");
    }

    #[test]
    fn marks_persist_rejects_entry_count_gt_rows() {
        let mut bytes = sample_bytes();
        bytes[24..28].copy_from_slice(&1u32.to_le_bytes());
        assert!(decode(&bytes).is_none());
    }

    #[test]
    fn marks_persist_rejects_negative_offs() {
        let mut bytes = sample_bytes();
        bytes[36..44].copy_from_slice(&(-1i64).to_le_bytes());
        assert!(decode(&bytes).is_none());
    }

    #[test]
    fn marks_persist_rejects_negative_len() {
        let mut bytes = sample_bytes();
        bytes[44..48].copy_from_slice(&(-1i32).to_le_bytes());
        assert!(decode(&bytes).is_none());
    }

    fn temp_dir(name: &str) -> PathBuf {
        let dir = std::env::temp_dir().join(format!(
            "logcore-marks-persist-{}-{}",
            std::process::id(),
            name
        ));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(&dir).unwrap();
        dir
    }

    fn identity(size: u64, head_hash: u64) -> Identity {
        Identity {
            size,
            mtime_ticks: 0,
            head_hash,
            tail_hash: 0,
        }
    }

    fn payload(offs: &[i64], lens: &[i32]) -> Payload {
        Payload {
            offs: offs.to_vec(),
            lens: lens.to_vec(),
            ..Payload::default()
        }
    }

    const HEAD: u64 = 0x00ff_00ff_00ff_00ff;

    fn write_fixture(dir: &Path, size: u64, rows: u32, entries: &[Entry]) -> PathBuf {
        let path = dir.join("a.lcm");
        save(&path, size, HEAD, rows, entries).unwrap();
        path
    }

    #[test]
    fn marks_persist_restore_valid() {
        let dir = temp_dir("restore-valid");
        let path = write_fixture(
            &dir,
            1000,
            3,
            &[
                Entry { row: 0, offs: 0, len: 10 },
                Entry { row: 2, offs: 25, len: 5 },
            ],
        );
        let marks = Marks::new();
        load_into(&path, &identity(1000, HEAD), &payload(&[0, 12, 25], &[10, 13, 5]), &marks);
        assert_eq!(marks.snapshot_all(), std::collections::HashSet::from([0u32, 2]));
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn marks_persist_head_changed_miss() {
        let dir = temp_dir("head-changed");
        let path = write_fixture(&dir, 1000, 1, &[Entry { row: 0, offs: 0, len: 10 }]);
        let marks = Marks::new();
        load_into(&path, &identity(1000, HEAD ^ 1), &payload(&[0], &[10]), &marks);
        assert_eq!(marks.count(), 0);
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn marks_persist_shorter_miss() {
        let dir = temp_dir("shorter");
        let path = write_fixture(&dir, 1000, 1, &[Entry { row: 0, offs: 0, len: 10 }]);
        let marks = Marks::new();
        load_into(&path, &identity(999, HEAD), &payload(&[0], &[10]), &marks);
        assert_eq!(marks.count(), 0);
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn marks_persist_grown_restore() {
        let dir = temp_dir("grown");
        let path = write_fixture(
            &dir,
            1000,
            2,
            &[
                Entry { row: 0, offs: 0, len: 10 },
                Entry { row: 1, offs: 10, len: 12 },
            ],
        );
        let marks = Marks::new();
        load_into(
            &path,
            &identity(1200, HEAD),
            &payload(&[0, 10, 22, 40], &[10, 12, 18, 9]),
            &marks,
        );
        assert_eq!(marks.snapshot_all(), std::collections::HashSet::from([0u32, 1]));
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn marks_persist_entry_mismatch_dropped() {
        let dir = temp_dir("entry-mismatch");
        let path = write_fixture(
            &dir,
            1000,
            2,
            &[
                Entry { row: 0, offs: 0, len: 10 },
                Entry { row: 1, offs: 10, len: 12 },
            ],
        );
        let marks = Marks::new();
        load_into(
            &path,
            &identity(1000, HEAD),
            &payload(&[0, 11], &[10, 12]),
            &marks,
        );
        assert_eq!(marks.snapshot_all(), std::collections::HashSet::from([0u32]));
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn marks_persist_row_oob_dropped() {
        let dir = temp_dir("row-oob");
        let path = write_fixture(
            &dir,
            1000,
            3,
            &[
                Entry { row: 0, offs: 0, len: 10 },
                Entry { row: 2, offs: 25, len: 5 },
            ],
        );
        let marks = Marks::new();
        load_into(&path, &identity(1000, HEAD), &payload(&[0, 12], &[10, 13]), &marks);
        assert_eq!(marks.snapshot_all(), std::collections::HashSet::from([0u32]));
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn marks_persist_corrupt_empty() {
        let dir = temp_dir("corrupt");
        let path = dir.join("a.lcm");
        fs::write(&path, b"LCMM broken").unwrap();
        let marks = Marks::new();
        load_into(&path, &identity(1000, HEAD), &payload(&[0], &[10]), &marks);
        assert_eq!(marks.count(), 0);
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn marks_persist_missing_empty() {
        let dir = temp_dir("missing");
        let marks = Marks::new();
        load_into(&dir.join("absent.lcm"), &identity(1000, HEAD), &payload(&[0], &[10]), &marks);
        assert_eq!(marks.count(), 0);
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn marks_persist_high_version_empty() {
        let dir = temp_dir("high-version");
        let path = write_fixture(&dir, 1000, 1, &[Entry { row: 0, offs: 0, len: 10 }]);
        let mut bytes = fs::read(&path).unwrap();
        bytes[4..8].copy_from_slice(&2i32.to_le_bytes());
        fs::write(&path, &bytes).unwrap();
        let marks = Marks::new();
        load_into(&path, &identity(1000, HEAD), &payload(&[0], &[10]), &marks);
        assert_eq!(marks.count(), 0);
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn marks_persist_restore_does_not_rewrite() {
        let dir = temp_dir("read-only");
        let path = write_fixture(&dir, 1000, 1, &[Entry { row: 0, offs: 0, len: 10 }]);
        let before = fs::read(&path).unwrap();
        let writes = writes_to(&path);
        let marks = Marks::new();
        load_into(&path, &identity(1000, HEAD), &payload(&[0], &[10]), &marks);
        assert_eq!(marks.count(), 1);
        assert_eq!(writes_to(&path), writes, "恢复不得触发任何写入");
        assert_eq!(fs::read(&path).unwrap(), before);
        let _ = fs::remove_dir_all(&dir);
    }
}
