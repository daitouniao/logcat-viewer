//! 目录扫描（dir-timeline D1 / D5 / D10）单元测试：枚举、分类、时间探针、
//! 容器展开、渐进上报、取消与项级错误隔离。

use std::fs::{self, File};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::time::{Duration, Instant};

use serde_json::Value;

use super::*;
use crate::format::dlt::gen;
use crate::testutil::{temp_dir, text_file};

/// 轮询到终态为止；终态必须恰为最后一条（否则各用例的末条断言即失效）。
fn drain(job: &DirScanJob) -> Vec<Value> {
    let mut out: Vec<Value> = Vec::new();
    let deadline = Instant::now() + Duration::from_secs(20);
    loop {
        if let Value::Array(items) = job.poll_events() {
            out.extend(items);
        }
        let terminal = out
            .last()
            .and_then(|v| v["type"].as_str())
            .map(|t| matches!(t, "done" | "cancelled" | "error"))
            .unwrap_or(false);
        if terminal {
            return out;
        }
        if Instant::now() > deadline {
            panic!("扫描未在期限内终结：{out:?}");
        }
        std::thread::sleep(Duration::from_millis(2));
    }
}

fn find_file<'a>(events: &'a [Value], path: &str) -> Option<&'a Value> {
    events
        .iter()
        .find(|e| e["type"] == "file" && e["path"] == path)
}

fn find_range<'a>(events: &'a [Value], path: &str, entry: Option<&str>) -> Option<&'a Value> {
    events.iter().find(|e| {
        e["type"] == "range"
            && e["path"] == path
            && match entry {
                Some(name) => e["entry"] == name,
                None => e["entry"].is_null() && e["aggregate"] == false,
            }
    })
}

fn find_aggregate<'a>(events: &'a [Value], path: &str) -> Option<&'a Value> {
    events
        .iter()
        .find(|e| e["type"] == "range" && e["path"] == path && e["aggregate"] == true)
}

fn write_file(dir: &Path, name: &str, bytes: &[u8]) -> PathBuf {
    let path = dir.join(name);
    if let Some(parent) = path.parent() {
        fs::create_dir_all(parent).unwrap();
    }
    fs::write(&path, bytes).unwrap();
    path
}

fn read_dir_file(path: &Path) {
    assert!(path.exists());
}

fn expected_range(events: &[Value], path: &str, first: &str, last: &str) {
    let range = find_range(events, path, None).unwrap_or_else(|| panic!("缺 {path} 的范围事件"));
    assert_eq!(range["first"].as_str(), Some(first), "{path} 首条时间");
    assert_eq!(range["last"].as_str(), Some(last), "{path} 末条时间");
}

#[test]
fn classify_prefers_magic_over_extension() {
    let dir = temp_dir("dirscan-magic");
    let mut enc = flate2::write::GzEncoder::new(Vec::new(), flate2::Compression::default());
    enc.write_all(b"11-14 12:00:01.000  1  2 I Tag: x\n").unwrap();
    let gz = enc.finish().unwrap();
    // 内容为 gzip、扩展名为 .log：按魔数判为流式压缩源
    write_file(&dir, "misnamed.log", &gz);

    let job = begin(dir.clone());
    let events = drain(&job);
    let item = find_file(&events, "misnamed.log").expect("应有文件项");
    assert_eq!(item["category"].as_str(), Some("gzip"));
    expected_range(&events, "misnamed.log", "11-14 12:00:01", "11-14 12:00:01");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn unsupported_file_does_not_abort() {
    let dir = temp_dir("dirscan-unsupported");
    write_file(&dir, "blob.bin", &[0u8; 64]);
    text_file(&dir, "ok.log", &["11-14 12:00:01.000  1  2 I Tag: x"]);

    let job = begin(dir.clone());
    let events = drain(&job);
    let blob = find_file(&events, "blob.bin").expect("不支持文件应上报文件项");
    assert_eq!(blob["category"].as_str(), Some("unsupported"));
    assert!(find_range(&events, "blob.bin", None).is_none(), "不支持文件不应有范围");
    assert!(find_file(&events, "ok.log").is_some(), "其余文件照常上报");
    assert_eq!(events.last().unwrap()["type"], "done");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn recursive_descends_subdirs() {
    let dir = temp_dir("dirscan-recursive");
    fs::create_dir_all(dir.join("sub/deep")).unwrap();
    text_file(&dir.join("sub"), "a.log", &["11-14 12:00:01.000  1  2 I Tag: a"]);
    text_file(&dir.join("sub/deep"), "b.log", &["11-14 13:00:00.000  1  2 I Tag: b"]);

    let job = begin(dir.clone());
    let events = drain(&job);
    assert!(find_file(&events, "sub/a.log").is_some(), "子目录文件应上报");
    assert!(find_file(&events, "sub/deep/b.log").is_some(), "深层子目录文件应上报");
    let _ = fs::remove_dir_all(&dir);
}

#[cfg(windows)]
#[test]
fn symlink_not_followed() {
    let outside = temp_dir("dirscan-link-target");
    text_file(&outside, "hidden.log", &["11-14 12:00:01.000  1  2 I Tag: hidden"]);
    let dir = temp_dir("dirscan-link");
    text_file(&dir, "visible.log", &["11-14 12:00:01.000  1  2 I Tag: visible"]);
    let link = dir.join("loop");
    let status = std::process::Command::new("cmd")
        .args(["/c", "mklink", "/J"])
        .arg(&link)
        .arg(&outside)
        .status()
        .expect("创建连接点");
    assert!(status.success(), "连接点创建失败");

    let job = begin(dir.clone());
    let events = drain(&job);
    assert!(find_file(&events, "visible.log").is_some());
    assert!(
        find_file(&events, "loop/hidden.log").is_none(),
        "连接点不应被跟随：{events:?}"
    );
    assert_eq!(events.last().unwrap()["type"], "done");
    let _ = fs::remove_dir_all(&dir);
    let _ = fs::remove_dir_all(&outside);
}

#[test]
fn split_archive_rejected_with_dedicated_code() {
    let dir = temp_dir("dirscan-split");
    write_file(&dir, "bundle.7z.001", &[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]);
    text_file(&dir, "ok.log", &["11-14 12:00:01.000  1  2 I Tag: x"]);

    let job = begin(dir.clone());
    let events = drain(&job);
    let reject = events
        .iter()
        .find(|e| e["type"] == "itemError" && e["path"] == "bundle.7z.001")
        .expect("分卷应上报项级错误");
    assert_eq!(reject["code"].as_i64(), Some(SPLIT_ARCHIVE as i64));
    assert_eq!(reject["params"]["family"].as_str(), Some("7z"));
    assert!(find_file(&events, "ok.log").is_some(), "其余文件照常扫描");
    assert_eq!(events.last().unwrap()["type"], "done");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn text_file_first_last() {
    let dir = temp_dir("dirscan-text");
    text_file(
        &dir,
        "a.log",
        &[
            "11-14 12:00:01.000  1  2 I Tag: first",
            "11-14 12:00:02.000  1  2 I Tag: mid",
            "11-14 12:00:03.000  1  2 I Tag: last",
        ],
    );

    let job = begin(dir.clone());
    let events = drain(&job);
    expected_range(&events, "a.log", "11-14 12:00:01", "11-14 12:00:03");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_storage_header_range() {
    let dir = temp_dir("dirscan-dlt");
    let mut bytes = gen::log_record(
        1_700_000_000,
        0,
        1,
        0,
        4,
        true,
        "APP",
        "CTX",
        &gen::str_param("first", false),
        1,
    );
    bytes.extend(gen::log_record(
        1_700_000_060,
        0,
        2,
        0,
        4,
        true,
        "APP",
        "CTX",
        &gen::str_param("last", false),
        1,
    ));
    write_file(&dir, "sample.dlt", &bytes);

    let job = begin(dir.clone());
    let events = drain(&job);
    let item = find_file(&events, "sample.dlt").expect("应有文件项");
    assert_eq!(item["category"].as_str(), Some("dlt"));
    // 存储头原值（UTC），不做时区换算
    expected_range(&events, "sample.dlt", "11-14 22:13:20", "11-14 22:14:20");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn gz_file_range() {
    let dir = temp_dir("dirscan-gz");
    let mut enc = flate2::write::GzEncoder::new(Vec::new(), flate2::Compression::default());
    enc.write_all(b"11-14 12:00:01.000  1  2 I Tag: a\n11-14 12:00:09.000  1  2 I Tag: b\n")
        .unwrap();
    write_file(&dir, "a.log.gz", &enc.finish().unwrap());

    let job = begin(dir.clone());
    let events = drain(&job);
    expected_range(&events, "a.log.gz", "11-14 12:00:01", "11-14 12:00:09");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn timeless_reports_unavailable() {
    let dir = temp_dir("dirscan-timeless");
    text_file(&dir, "notime.log", &["no timestamp here", "still nothing"]);

    let job = begin(dir.clone());
    let events = drain(&job);
    let range = find_range(&events, "notime.log", None).expect("应有范围事件");
    assert!(range["first"].is_null() && range["last"].is_null(), "无时间应报不可用");
    let _ = fs::remove_dir_all(&dir);
}

fn zip_write(dir: &Path, name: &str, entries: &[(&str, &[u8], zip::CompressionMethod)]) -> PathBuf {
    let path = dir.join(name);
    let _ = fs::remove_file(&path);
    let file = File::create(&path).unwrap();
    let mut zw = zip::ZipWriter::new(file);
    for (ename, data, method) in entries {
        let opts: zip::write::SimpleFileOptions = Default::default();
        zw.start_file(*ename, opts.compression_method(*method)).unwrap();
        zw.write_all(data).unwrap();
    }
    zw.finish().unwrap();
    path
}

fn targz_write(dir: &Path, name: &str, entries: &[(&str, &[u8])]) -> PathBuf {
    let path = dir.join(name);
    let _ = fs::remove_file(&path);
    let gzfile = File::create(&path).unwrap();
    let enc = flate2::write::GzEncoder::new(gzfile, flate2::Compression::default());
    {
        let mut builder = tar::Builder::new(enc);
        for (ename, data) in entries {
            let mut h = tar::Header::new_gnu();
            h.set_size(data.len() as u64);
            h.set_mode(0o644);
            h.set_cksum();
            builder.append_data(&mut h, *ename, *data).unwrap();
        }
        builder.into_inner().unwrap().finish().unwrap();
    }
    path
}

#[test]
fn zip_entry_ranges_and_aggregate() {
    let dir = temp_dir("dirscan-zip");
    zip_write(
        &dir,
        "bundle.zip",
        &[
            (
                "a.log",
                b"11-14 12:00:01.000  1  2 I Tag: a1\n11-14 12:00:02.000  1  2 I Tag: a2\n",
                zip::CompressionMethod::Deflated,
            ),
            (
                "b.log",
                b"11-14 13:00:00.000  1  2 I Tag: b1\n11-14 13:00:05.000  1  2 I Tag: b2\n",
                zip::CompressionMethod::Stored,
            ),
        ],
    );

    let job = begin(dir.clone());
    let events = drain(&job);
    let item = find_file(&events, "bundle.zip").expect("应有容器文件项");
    assert_eq!(item["category"].as_str(), Some("zip"));
    assert_eq!(item["listing"].as_str(), Some("directory"));
    assert_eq!(item["entries"].as_array().unwrap().len(), 2);

    let a = find_range(&events, "bundle.zip", Some("a.log")).expect("entry 范围 a");
    assert_eq!(a["first"].as_str(), Some("11-14 12:00:01"));
    assert_eq!(a["last"].as_str(), Some("11-14 12:00:02"));
    let b = find_range(&events, "bundle.zip", Some("b.log")).expect("entry 范围 b");
    assert_eq!(b["first"].as_str(), Some("11-14 13:00:00"));

    let agg = find_aggregate(&events, "bundle.zip").expect("应有聚合范围");
    assert_eq!(agg["first"].as_str(), Some("11-14 12:00:01"));
    assert_eq!(agg["last"].as_str(), Some("11-14 13:00:05"));
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn targz_progressive_entries() {
    let dir = temp_dir("dirscan-targz");
    targz_write(
        &dir,
        "bundle.tar.gz",
        &[
            ("a.log", b"11-14 09:00:00.000  1  2 I Tag: a\n"),
            ("b.log", b"11-14 10:30:00.000  1  2 I Tag: b\n"),
        ],
    );

    let job = begin(dir.clone());
    let events = drain(&job);
    let item = find_file(&events, "bundle.tar.gz").expect("应有容器文件项");
    assert_eq!(item["category"].as_str(), Some("tarGz"));
    assert_eq!(item["listing"].as_str(), Some("stream"));

    let a = find_range(&events, "bundle.tar.gz", Some("a.log")).expect("流式 entry a");
    assert_eq!(a["first"].as_str(), Some("11-14 09:00:00"));
    let agg = find_aggregate(&events, "bundle.tar.gz").expect("聚合范围");
    assert_eq!(agg["first"].as_str(), Some("11-14 09:00:00"));
    assert_eq!(agg["last"].as_str(), Some("11-14 10:30:00"));
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn encrypted_entry_unavailable() {
    // 目录扫描口径：加密与不支持压缩方法的 entry 一律「时间不可用」而不是拒收。
    // bzip2 条目在列举层即落入 supported = false 分支（与加密同一条判定）。
    let dir = temp_dir("dirscan-encrypted");
    zip_write(
        &dir,
        "mixed.zip",
        &[
            (
                "ok.log",
                b"11-14 12:00:01.000  1  2 I Tag: ok\n",
                zip::CompressionMethod::Deflated,
            ),
            (
                "packed.log",
                b"11-14 12:00:02.000  1  2 I Tag: packed\n",
                zip::CompressionMethod::Bzip2,
            ),
        ],
    );

    let job = begin(dir.clone());
    let events = drain(&job);
    let packed = find_range(&events, "mixed.zip", Some("packed.log")).expect("不支持 entry 也应上报范围");
    assert!(packed["first"].is_null() && packed["last"].is_null(), "应报时间不可用");
    let ok = find_range(&events, "mixed.zip", Some("ok.log")).expect("正常 entry");
    assert_eq!(ok["first"].as_str(), Some("11-14 12:00:01"));
    assert_eq!(events.last().unwrap()["type"], "done", "不支持 entry 不应中断扫描");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn corrupt_container_isolated_error() {
    let dir = temp_dir("dirscan-corrupt");
    // zip 魔数 + 垃圾：目录不可解析
    let mut broken = vec![0x50u8, 0x4B, 0x03, 0x04];
    broken.extend(std::iter::repeat(0x41).take(200));
    write_file(&dir, "broken.zip", &broken);
    text_file(&dir, "ok.log", &["11-14 12:00:01.000  1  2 I Tag: ok"]);

    let job = begin(dir.clone());
    let events = drain(&job);
    let error = events
        .iter()
        .find(|e| e["type"] == "itemError" && e["path"] == "broken.zip")
        .expect("损坏容器应上报错误项");
    assert!(error["code"].as_i64().is_some());
    expected_range(&events, "ok.log", "11-14 12:00:01", "11-14 12:00:01");
    assert_eq!(events.last().unwrap()["type"], "done");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn progressive_order_and_terminal_last() {
    let dir = temp_dir("dirscan-order");
    text_file(&dir, "small.log", &["11-14 12:00:01.000  1  2 I Tag: small"]);
    // 大文件后写但先创建：大小升序决定上报顺序，与创建顺序无关
    let big = dir.join("big.log");
    let mut w = std::io::BufWriter::new(File::create(&big).unwrap());
    for i in 0..20_000 {
        writeln!(w, "11-14 12:00:{:02}.000  1  2 I Tag: line {i}", i % 60).unwrap();
    }
    w.flush().unwrap();

    let job = begin(dir.clone());
    let events = drain(&job);
    let order: Vec<&str> = events
        .iter()
        .filter(|e| e["type"] == "file")
        .filter_map(|e| e["path"].as_str())
        .collect();
    assert_eq!(order, vec!["small.log", "big.log"], "应按大小升序上报");
    assert_eq!(events.last().unwrap()["type"], "done");
    assert_eq!(
        events.iter().filter(|e| e["type"] == "done").count(),
        1,
        "终态恰为一条"
    );
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn cancel_stops_reports() {
    let dir = temp_dir("dirscan-cancel");
    let big = dir.join("big.log");
    let mut w = std::io::BufWriter::new(File::create(&big).unwrap());
    for i in 0..200_000 {
        writeln!(w, "11-14 12:00:{:02}.000  1  2 I Tag: line {i}", i % 60).unwrap();
    }
    w.flush().unwrap();

    let job = begin(dir.clone());
    // 等到首个上报再取消，确保取消落在扫描中途
    let deadline = Instant::now() + Duration::from_secs(10);
    while Instant::now() < deadline {
        if let Value::Array(items) = job.poll_events() {
            if !items.is_empty() {
                break;
            }
        }
        std::thread::sleep(Duration::from_millis(2));
    }
    job.cancel();
    let mut after: Vec<Value> = Vec::new();
    let deadline = Instant::now() + Duration::from_secs(20);
    loop {
        if let Value::Array(items) = job.poll_events() {
            after.extend(items);
        }
        let terminal = after
            .last()
            .and_then(|v| v["type"].as_str())
            .map(|t| matches!(t, "done" | "cancelled" | "error"))
            .unwrap_or(false);
        if terminal {
            break;
        }
        assert!(Instant::now() < deadline, "取消后未终结：{after:?}");
        std::thread::sleep(Duration::from_millis(2));
    }
    assert_eq!(after.last().unwrap()["type"], "cancelled");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn scan_writes_nothing() {
    let dir = temp_dir("dirscan-nowrite");
    text_file(&dir, "a.log", &["11-14 12:00:01.000  1  2 I Tag: a"]);
    fs::create_dir_all(dir.join("sub")).unwrap();
    text_file(&dir.join("sub"), "b.log", &["11-14 12:00:02.000  1  2 I Tag: b"]);

    let before = snapshot(&dir);
    let job = begin(dir.clone());
    let _ = drain(&job);
    let after = snapshot(&dir);
    assert_eq!(before, after, "扫描不应写盘");
    let _ = fs::remove_dir_all(&dir);
}

fn snapshot(root: &Path) -> Vec<String> {
    let mut out = Vec::new();
    let mut stack = vec![root.to_path_buf()];
    while let Some(dir) = stack.pop() {
        for entry in fs::read_dir(&dir).unwrap() {
            let entry = entry.unwrap();
            let path = entry.path();
            let meta = fs::symlink_metadata(&path).unwrap();
            out.push(relative(root, &path));
            if meta.is_dir() {
                stack.push(path);
            }
        }
    }
    out.sort();
    out
}

#[cfg(windows)]
#[test]
fn unreadable_subdir_reports_error_item() {
    use std::os::windows::ffi::OsStrExt;
    use windows_sys::Win32::Foundation::{CloseHandle, INVALID_HANDLE_VALUE};
    use windows_sys::Win32::Storage::FileSystem::{
        CreateFileW, FILE_FLAG_BACKUP_SEMANTICS, OPEN_EXISTING,
    };

    let dir = temp_dir("dirscan-unreadable");
    fs::create_dir_all(dir.join("locked")).unwrap();
    text_file(&dir.join("locked"), "hidden.log", &["11-14 12:00:01.000  1  2 I Tag: h"]);
    text_file(&dir, "ok.log", &["11-14 12:00:02.000  1  2 I Tag: ok"]);

    // Windows 独占打开目录（share = 0）：后续 read_dir 报共享冲突，构造不可读子目录。
    let locked = dir.join("locked");
    let wide: Vec<u16> = locked.as_os_str().encode_wide().chain([0]).collect();
    let handle = unsafe {
        CreateFileW(
            wide.as_ptr(),
            0x8000_0000, // GENERIC_READ
            0,
            std::ptr::null(),
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS,
            std::ptr::null_mut(),
        )
    };
    assert_ne!(handle, INVALID_HANDLE_VALUE, "独占打开子目录失败");

    let job = begin(dir.clone());
    let events = drain(&job);
    unsafe { CloseHandle(handle) };

    let error = events
        .iter()
        .find(|e| e["type"] == "itemError" && e["path"] == "locked")
        .unwrap_or_else(|| panic!("不可读子目录应上报错误项：{events:?}"));
    assert_eq!(error["code"].as_i64(), Some(crate::error::IO_ERROR as i64));
    expected_range(&events, "ok.log", "11-14 12:00:02", "11-14 12:00:02");
    assert_eq!(events.last().unwrap()["type"], "done");
    let _ = read_dir_file(&dir);
    let _ = fs::remove_dir_all(&dir);
}
