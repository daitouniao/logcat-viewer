//! 源获取行为测试：状态矩阵、plan/commit、代理 spool、采集推入、收尾与事件。

use std::fs::{self, File, OpenOptions};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::sync::atomic::Ordering;
use std::sync::Arc;
use std::time::{Duration, Instant};

use serde_json::json;

use super::{
    create_capture, planned_capture_path, poison_if_active, reserve_spool, set_seq_for_test,
    SourceHandle, MAX_FEED_LINES,
};
use crate::identity::Identity;
use crate::marks_persist;
use crate::error::{
    BUSY, CLOSED, DIRECT_OPEN_FAILED, DLT_DECODE_FAILED, ENTRY_NOT_FOUND, ENTRY_NOT_SELECTED,
    ENTRY_UNSUPPORTED, FAILED, HANDLE_INVALID, INVALID_ARG, INVALID_STATE, IO_ERROR, PANIC,
    PROXY_DISCONNECT, REGEX_INVALID, STOPPED, SUBSTR_INVALID, UNSUPPORTED_FORMAT,
};
use crate::encoding::Encoding;
use crate::events::{Event, Stage};
use crate::format::dlt::gen;
use crate::locks;
use crate::page::{HEADER_BYTES, ROW_RECORD_BYTES};
use crate::proxy;
use crate::proxy_support::{test_proxy_exe, TestProxyServer};
use crate::request;
use crate::state::State;
use crate::testutil::{device_request, file_request, temp_dir, text_file, unique_pipe, wait_until};

fn local_plan(dir: &Path, lines: &[&str]) -> (Box<SourceHandle>, PathBuf) {
    let file = text_file(dir, "a.log", lines);
    let req = file_request(
        &file,
        dir,
        &dir.join("cache"),
        &unique_pipe("local"),
        "",
        &[],
        500,
        "Auto",
    );
    (SourceHandle::plan(&req).unwrap(), file)
}

/// GBK 字面量行（不经编码器生成）：标签「中文」= D6 D0 CE C4，消息「日志」= C8 D5 D6 BE。
const GBK_LINE: &[u8] = b"11-14 12:00:01.123  1  2 I \xd6\xd0\xce\xc4: \xc8\xd5\xd6\xbe\n";

fn gbk_file(dir: &Path, name: &str) -> PathBuf {
    let path = dir.join(name);
    fs::write(&path, GBK_LINE).unwrap();
    path
}

/// UTF-16LE 字面量文件：BOM + 每行 UTF-16LE 编码 + `0A 00`。
fn utf16le_bytes(lines: &[&str]) -> Vec<u8> {
    let mut data = vec![0xFF, 0xFE];
    for line in lines {
        for unit in line.encode_utf16() {
            data.extend_from_slice(&unit.to_le_bytes());
        }
        data.extend_from_slice(&[0x0A, 0x00]);
    }
    data
}

fn utf16_file(dir: &Path, name: &str, lines: &[&str]) -> PathBuf {
    let path = dir.join(name);
    fs::write(&path, utf16le_bytes(lines)).unwrap();
    path
}

fn open_with(dir: &Path, file: &Path, encoding: Option<&str>, tag: &str) -> Box<SourceHandle> {
    let req = file_request(
        file,
        dir,
        &dir.join("cache"),
        &unique_pipe(tag),
        "",
        &[],
        500,
        "Auto",
    );
    let req = match encoding {
        Some(enc) => with_encoding(&req, enc),
        None => req,
    };
    SourceHandle::plan(&req).unwrap()
}

fn gbk_lines(n: usize) -> Vec<u8> {
    let mut data = Vec::new();
    for i in 0..n {
        data.extend_from_slice(format!("11-14 12:00:0{i}.123  1  2 I ").as_bytes());
        data.extend_from_slice(b"\xb1\xea\xc7\xa9: \xd6\xd0\xce\xc4\n");
    }
    data
}

fn device_plan(dir: &Path) -> Box<SourceHandle> {
    SourceHandle::plan(&device_request(dir)).unwrap()
}

fn proxy_plan(dir: &Path, file: &Path) -> (Box<SourceHandle>, String) {
    let pipe = unique_pipe("proxy");
    let args = vec![
        "--serve".to_string(),
        dir.to_string_lossy().to_string(),
    ];
    let req = file_request(
        file,
        dir,
        &dir.join("cache"),
        &pipe,
        &test_proxy_exe(),
        &args,
        5000,
        "On",
    );
    (SourceHandle::plan(&req).unwrap(), pipe)
}

fn wait_state(h: &SourceHandle, state: State) {
    assert!(
        wait_until(|| h.state() == state),
        "状态未到 {:?}，当前 {:?}",
        state,
        h.state()
    );
}

fn wait_rows(h: &SourceHandle, n: u64) {
    assert!(
        wait_until(|| h.shared.rows.load(Ordering::SeqCst) == n),
        "行数未到 {n}，当前 {}",
        h.shared.rows.load(Ordering::SeqCst)
    );
}

/// 后台落盘完成后 `.lcs` 才出现；依赖缓存命中的用例须先等它。
fn wait_lcs(cache: &Path) {
    let deadline = Instant::now() + Duration::from_secs(10);
    loop {
        let written = fs::read_dir(cache).ok().is_some_and(|rd| {
            rd.flatten()
                .any(|e| e.path().extension().and_then(|s| s.to_str()) == Some("lcs"))
        });
        if written {
            return;
        }
        assert!(Instant::now() < deadline, "sidecar 后台落盘未完成");
        std::thread::sleep(Duration::from_millis(5));
    }
}

fn stages(events: &[Event]) -> Vec<&'static str> {
    events
        .iter()
        .filter_map(|e| match e {
            Event::Stage { stage, .. } => Some(stage.wire()),
            _ => None,
        })
        .collect()
}

fn appended(events: &[Event]) -> Vec<(u64, u64)> {
    events
        .iter()
        .filter_map(|e| match e {
            Event::Appended { rows, total_rows } => Some((*rows, *total_rows)),
            _ => None,
        })
        .collect()
}

fn lines_of(path: &Path) -> Vec<String> {
    fs::read_to_string(path)
        .unwrap()
        .split("\r\n")
        .filter(|s| !s.is_empty())
        .map(str::to_string)
        .collect()
}

fn batch(prefix: &str, count: usize) -> Vec<Vec<u8>> {
    (0..count)
        .map(|i| format!("11-14 12:00:01.123  1  2 I Tag: {prefix}{i}").into_bytes())
        .collect()
}

/// 指定时间戳（`MM-DD HH:MM:SS`）与正文的一行采集内容，用于时间区间类用例。
fn stamped(ts: &str, message: &str) -> Vec<u8> {
    format!("{ts}.000  1  2 I Tag: {message}").into_bytes()
}

fn exclusive_hold(path: &Path) -> File {
    use std::os::windows::fs::OpenOptionsExt;
    OpenOptions::new()
        .read(true)
        .write(true)
        .share_mode(0)
        .open(path)
        .unwrap()
}

/// 拒绝删除共享的占用：与核心写句柄共存，但让删除失败（模拟外部占用）。
fn hold_deny_delete(path: &Path) -> File {
    use std::os::windows::fs::OpenOptionsExt;
    const FILE_SHARE_READ: u32 = 0x1;
    const FILE_SHARE_WRITE: u32 = 0x2;
    OpenOptions::new()
        .read(true)
        .share_mode(FILE_SHARE_READ | FILE_SHARE_WRITE)
        .open(path)
        .unwrap()
}

fn exclusive_blocked(path: &Path) -> bool {
    use std::os::windows::fs::OpenOptionsExt;
    OpenOptions::new()
        .read(true)
        .write(true)
        .share_mode(0)
        .open(path)
        .is_err()
}

/// 消化闸门守卫：断言 panic 时也放行消费者，避免用例挂死。
struct ConsumeHold<'a>(&'a SourceHandle);

impl<'a> ConsumeHold<'a> {
    fn new(h: &'a SourceHandle) -> Self {
        h.hold_consume();
        Self(h)
    }
}

impl Drop for ConsumeHold<'_> {
    fn drop(&mut self) {
        self.0.release_consume();
    }
}

fn stop_in_background(h: &SourceHandle) -> std::thread::JoinHandle<i32> {
    let ptr = h as *const SourceHandle as usize;
    std::thread::spawn(move || {
        let handle = unsafe { &*(ptr as *const SourceHandle) };
        match handle.stop() {
            Ok(()) => 0,
            Err(e) => e.code,
        }
    })
}

// ── 1.5 状态机 ──

#[test]
fn state_cancel_during_commit_closes_handle() {
    let dir = temp_dir("st-cancel-commit");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.hold_loader();
    h.commit().unwrap();
    assert_eq!(h.state(), State::Committing);
    h.cancel().unwrap();
    assert_eq!(h.state(), State::Closed);
    assert_eq!(h.poll_events().unwrap_err().code, CLOSED);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn state_cancel_after_load_invalid() {
    let dir = temp_dir("st-cancel-loaded");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.cancel().unwrap_err().code, INVALID_STATE);
    assert_eq!(h.state(), State::Loaded);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn state_poll_before_commit_is_empty() {
    let dir = temp_dir("st-poll-plan");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    assert!(h.poll_events().unwrap().is_empty());
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn state_progress_before_commit_is_initial() {
    let dir = temp_dir("st-progress-plan");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    let progress = h.progress_json().unwrap();
    assert_eq!(progress["stage"], "Opening");
    assert_eq!(progress["value"], 0);
    assert!(progress["total"].is_null());
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn state_descriptor_before_commit_invalid() {
    let dir = temp_dir("st-desc-plan");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    assert_eq!(h.descriptor_json().unwrap_err().code, INVALID_STATE);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn state_descriptor_readable_while_committing() {
    let dir = temp_dir("st-desc-committing");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.hold_loader();
    h.commit().unwrap();
    assert_eq!(h.state(), State::Committing);
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["channel"], "Local");
    assert_eq!(desc["rowCount"], 0);
    h.release_loader();
    wait_state(&h, State::Loaded);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn state_close_aborts_commit() {
    let dir = temp_dir("st-close-commit");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.hold_loader();
    h.commit().unwrap();
    h.close().unwrap();
    assert_eq!(h.state(), State::Closed);
    assert_eq!(h.progress_json().unwrap_err().code, CLOSED);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn state_close_from_plan_ready_equals_cancel() {
    let dir = temp_dir("st-close-plan");
    let (a, _fa) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    let (b, _fb) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    a.close().unwrap();
    b.cancel().unwrap();
    assert_eq!(a.state(), State::Closed);
    assert_eq!(b.state(), State::Closed);
    assert_eq!(a.poll_events().unwrap_err().code, CLOSED);
    assert_eq!(b.poll_events().unwrap_err().code, CLOSED);
    drop(a);
    drop(b);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn state_feed_during_stopping_returns_stopped() {
    let dir = temp_dir("st-feed-stopping");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.set_slow_consume(true);
    for i in 0..40 {
        h.feed(batch(&format!("b{i}-"), 10)).unwrap();
    }
    let stop = stop_in_background(&h);
    assert!(wait_until(|| h.shared.progress.stage() == Stage::Draining));
    assert_eq!(h.feed(batch("late", 1)).unwrap_err().code, STOPPED);
    assert_eq!(stop.join().unwrap(), 0);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn state_stop_during_stopping_idempotent() {
    let dir = temp_dir("st-stop-idem");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.set_slow_consume(true);
    for i in 0..30 {
        h.feed(batch(&format!("s{i}-"), 10)).unwrap();
    }
    let a = stop_in_background(&h);
    let b = stop_in_background(&h);
    assert_eq!(a.join().unwrap(), 0);
    assert_eq!(b.join().unwrap(), 0);
    let stopped = h
        .poll_events()
        .unwrap()
        .iter()
        .filter(|e| e.kind() == "stopped")
        .count();
    assert_eq!(stopped, 1, "重复 stop 只发一次 stopped");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn state_close_during_stopping_aborts_drain() {
    let dir = temp_dir("st-close-stopping");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.set_slow_consume(true);
    for i in 0..40 {
        h.feed(batch(&format!("c{i}-"), 10)).unwrap();
    }
    let stop = stop_in_background(&h);
    assert!(wait_until(|| h.shared.progress.stage() == Stage::Draining));
    h.close().unwrap();
    assert_eq!(stop.join().unwrap(), CLOSED);
    assert_eq!(h.state(), State::Closed);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn state_commit_precheck_failure_keeps_plan_ready() {
    proxy::shutdown();
    let dir = temp_dir("st-precheck");
    let file = text_file(&dir, "p.log", &["11-14 12:00:01.123  1  2 I T: a"]);
    let (h, pipe) = proxy_plan(&dir, &file);
    let derived = format!("{pipe}-{}", std::process::id());
    assert_eq!(proxy::registry_user_count(&derived), Some(1));
    proxy::shutdown();
    let err = h.commit().unwrap_err();
    assert_eq!(err.code, PROXY_DISCONNECT);
    assert_eq!(
        err.params.get("reason").and_then(|v| v.as_str()),
        Some("planConnectionLost")
    );
    assert_eq!(h.state(), State::PlanReady, "受理前失败不改状态");
    assert_eq!(h.descriptor_json().unwrap_err().code, INVALID_STATE);
    assert_eq!(h.commit().unwrap_err().code, INVALID_STATE);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 2.3 plan 语义 ──

#[test]
fn plan_has_no_side_effects() {
    let dir = temp_dir("plan-no-side");
    let (h, file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    assert!(!dir.join("cache").exists(), "plan 不得创建缓存目录");
    let entries: Vec<_> = fs::read_dir(&dir).unwrap().flatten().collect();
    assert_eq!(entries.len(), 1, "plan 不得产生临时产物");
    assert_eq!(entries[0].path(), file);
    assert_eq!(h.state(), State::PlanReady);
    assert!(h.poll_events().unwrap().is_empty());
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_estimated_size_sources() {
    let dir = temp_dir("plan-size");
    let (local, file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    assert_eq!(
        local.plan_json()["estimatedSize"].as_u64(),
        Some(fs::metadata(&file).unwrap().len())
    );
    local.close().unwrap();

    let proxy_file = text_file(&dir, "p.log", &["11-14 12:00:01.123  1  2 I T: p"]);
    let (spool, _pipe) = proxy_plan(&dir, &proxy_file);
    assert_eq!(
        spool.plan_json()["estimatedSize"].as_u64(),
        Some(fs::metadata(&proxy_file).unwrap().len())
    );
    spool.close().unwrap();

    let device = device_plan(&dir);
    assert!(device.plan_json()["estimatedSize"].is_null());
    device.close().unwrap();

    drop(local);
    drop(spool);
    drop(device);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn path_display_verbatim() {
    let dir = temp_dir("plan-verbatim");
    let file = text_file(&dir, "v.log", &["11-14 12:00:01.123  1  2 I T: v"]);
    let slashed = file.to_string_lossy().replace('\\', "/");
    let req = file_request(
        Path::new(&slashed),
        &dir,
        &dir.join("cache"),
        &unique_pipe("verbatim"),
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["displayPath"], slashed.as_str());
    assert_eq!(desc["sourcePath"], slashed.as_str());
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 2.4 identity ──

#[test]
fn descriptor_available_while_committing() {
    let dir = temp_dir("desc-committing");
    let (h, file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    let size = fs::metadata(&file).unwrap().len();
    h.hold_loader();
    h.commit().unwrap();
    assert_eq!(h.state(), State::Committing);
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["rowCount"], 0, "装载未完成时行数为当前值");
    assert_eq!(desc["channel"], "Local");
    assert_eq!(desc["displayPath"], file.to_string_lossy().as_ref());
    assert_eq!(desc["sourcePath"], file.to_string_lossy().as_ref());
    h.release_loader();
    wait_state(&h, State::Loaded);
    assert_eq!(h.descriptor_json().unwrap()["docSize"].as_u64(), Some(size));
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn identity_computed_at_plan() {
    let dir = temp_dir("identity-plan");
    let (h, file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    let size = fs::metadata(&file).unwrap().len();
    h.hold_loader();
    h.commit().unwrap();
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["identity"]["size"].as_u64(), Some(size));
    assert!(desc["identity"]["mtimeMs"].as_u64().unwrap() > 0);
    assert_eq!(desc["identity"]["headHash"].as_str().unwrap().len(), 16);
    assert_eq!(desc["identity"]["tailHash"].as_str().unwrap().len(), 16);
    h.release_loader();
    wait_state(&h, State::Loaded);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn identity_change_after_plan_degrades() {
    let dir = temp_dir("identity-recheck");
    let file = text_file(&dir, "r.log", &["11-14 12:00:01.123  1  2 I T: first"]);
    let cache = dir.join("cache");
    let req = file_request(
        &file,
        &dir,
        &cache,
        &unique_pipe("recheck"),
        "",
        &[],
        500,
        "Auto",
    );

    let warm = SourceHandle::plan(&req).unwrap();
    warm.commit().unwrap();
    wait_state(&warm, State::Loaded);
    wait_lcs(&cache);
    warm.close().unwrap();
    drop(warm);

    let h = SourceHandle::plan(&req).unwrap();
    h.hold_loader();
    h.commit().unwrap();
    assert_eq!(
        h.descriptor_json().unwrap()["loadMode"],
        "OneShot",
        "plan 阶段命中缓存"
    );
    fs::OpenOptions::new()
        .append(true)
        .open(&file)
        .unwrap()
        .write_all(b"11-14 12:00:02.000  1  2 I T: second\n")
        .unwrap();
    let new_size = fs::metadata(&file).unwrap().len();
    h.release_loader();
    wait_state(&h, State::Loaded);
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["identity"]["size"].as_u64(), Some(new_size));
    assert_eq!(desc["loadMode"], "Progressive", "复核不一致转完整解析");
    assert_eq!(desc["rowCount"], 2);
    let events = h.poll_events().unwrap();
    assert!(stages(&events).contains(&"Indexing"), "不得沿用旧缓存");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn identity_null_for_proxy_spool() {
    let dir = temp_dir("identity-proxy");
    let file = text_file(&dir, "x.log", &["11-14 12:00:01.123  1  2 I T: x"]);
    let (h, _pipe) = proxy_plan(&dir, &file);
    h.commit().unwrap();
    assert!(h.descriptor_json().unwrap()["identity"].is_null());
    wait_state(&h, State::Loaded);
    assert!(h.descriptor_json().unwrap()["identity"].is_null());
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 2.2 编码接入获取链 ──

#[test]
fn descriptor_encoding_utf8_for_utf8_file() {
    let dir = temp_dir("enc-utf8");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I 标签: 中文日志"]);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.descriptor_json().unwrap()["encoding"], "Utf8");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn descriptor_encoding_gbk_for_gbk_file() {
    let dir = temp_dir("enc-gbk");
    let file = gbk_file(&dir, "g.log");
    let req = file_request(
        &file,
        &dir,
        &dir.join("cache"),
        &unique_pipe("enc-gbk"),
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["encoding"], "Gbk");
    assert_eq!(desc["rowCount"], 1);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn descriptor_encoding_utf16le_for_bom_file() {
    let dir = temp_dir("enc-utf16");
    let file = utf16_file(&dir, "u.log", &["11-14 12:00:01.123  1  2 I T: 中文"]);
    let h = open_with(&dir, &file, None, "enc-utf16");
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.descriptor_json().unwrap()["encoding"], "Utf16Le");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn descriptor_encoding_updates_once_when_file_changed() {
    let dir = temp_dir("enc-changed");
    let file = text_file(&dir, "c.log", &["11-14 12:00:01.123  1  2 I 标签: 中文"]);
    let req = file_request(
        &file,
        &dir,
        &dir.join("cache"),
        &unique_pipe("enc-changed"),
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    h.hold_loader();
    h.commit().unwrap();
    fs::write(&file, GBK_LINE).unwrap();
    h.release_loader();
    wait_state(&h, State::Loaded);
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["encoding"], "Gbk", "文件已变，编码随身份更新");
    assert_eq!(desc["loadMode"], "Progressive");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn encoding_recheck_when_plan_window_unreadable() {
    let dir = temp_dir("enc-recheck");
    let file = gbk_file(&dir, "u.log");
    let req = file_request(
        &file,
        &dir,
        &dir.join("cache"),
        &unique_pipe("enc-recheck"),
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    // plan 窗口不可读 → 无判定；装载开始按固定窗口补定一次
    h.inner.lock().unwrap().plan_encoding = None;
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.descriptor_json().unwrap()["encoding"], "Gbk");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn spool_gbk_detected_after_spool() {
    let dir = temp_dir("enc-spool");
    let file = gbk_file(&dir, "s.log");
    let (h, _pipe) = proxy_plan(&dir, &file);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.descriptor_json().unwrap()["encoding"], "Gbk");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

/// 在 plan 请求的 `options.encoding` 注入显式编码。
fn with_encoding(req: &str, enc: &str) -> String {
    let mut v: serde_json::Value = serde_json::from_str(req).unwrap();
    v["options"]["encoding"] = json!(enc);
    v.to_string()
}

#[test]
fn plan_encoding_override_skips_detection() {
    let dir = temp_dir("enc-override-skip");
    // 纯 ASCII 自动判定会是 Utf8；显式指定 Gbk 应直接采用、跳过自动判定。
    let file = text_file(&dir, "o.log", &["11-14 12:00:01.123  1  2 I T: ascii only"]);
    let req = with_encoding(
        &file_request(
            &file,
            &dir,
            &dir.join("cache"),
            &unique_pipe("enc-override-skip"),
            "",
            &[],
            500,
            "Auto",
        ),
        "Gbk",
    );
    let h = SourceHandle::plan(&req).unwrap();
    assert_eq!(
        h.inner.lock().unwrap().plan_encoding,
        Some(Encoding::Gbk),
        "显式指定应跳过自动判定"
    );
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.descriptor_json().unwrap()["encoding"], "Gbk");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn load_keeps_override_after_identity_change() {
    let dir = temp_dir("enc-override-changed");
    let file = text_file(&dir, "c.log", &["11-14 12:00:01.123  1  2 I T: ascii only"]);
    let req = with_encoding(
        &file_request(
            &file,
            &dir,
            &dir.join("cache"),
            &unique_pipe("enc-override-changed"),
            "",
            &[],
            500,
            "Auto",
        ),
        "Gbk",
    );
    let h = SourceHandle::plan(&req).unwrap();
    h.hold_loader();
    h.commit().unwrap();
    // 受理前外部改写为合法 UTF-8 文本：身份变化，但显式指定不得被重判推翻。
    fs::write(&file, "11-14 12:00:01.123  1  2 I 标签: 中文\n").unwrap();
    h.release_loader();
    wait_state(&h, State::Loaded);
    assert_eq!(
        h.descriptor_json().unwrap()["encoding"],
        "Gbk",
        "身份变化后保持显式指定编码"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn device_source_ignores_encoding_override() {
    let dir = temp_dir("enc-override-device");
    let req = with_encoding(&device_request(&dir), "Gbk");
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    assert_eq!(h.descriptor_json().unwrap()["encoding"], "Utf8", "采集源恒为 Utf8");
    h.feed(vec![b"11-14 12:00:01.123  1  2 I T: x".to_vec()])
        .unwrap();
    h.stop().unwrap();
    assert_eq!(h.descriptor_json().unwrap()["encoding"], "Utf8");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_source_encoding_stays_utf8() {
    let dir = temp_dir("enc-override-dlt");
    let file = dlt_write(&dir, "o.dlt", &dlt_one_record());
    let req = with_encoding(
        &file_request(
            &file,
            &dir,
            &dir.join("cache"),
            &unique_pipe("enc-override-dlt"),
            "",
            &[],
            500,
            "Auto",
        ),
        "Gbk",
    );
    let h = SourceHandle::plan(&req).unwrap();
    assert_eq!(h.plan_json()["route"], "LocalDecode");
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(
        h.descriptor_json().unwrap()["encoding"],
        "Utf8",
        "本地解码源不执行编码判定、恒为 Utf8"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_encoding_is_always_utf8() {
    let dir = temp_dir("enc-capture");
    let h = device_plan(&dir);
    h.commit().unwrap();
    assert_eq!(h.descriptor_json().unwrap()["encoding"], "Utf8");
    h.feed(vec![b"11-14 12:00:01.123  1  2 I T: x".to_vec()])
        .unwrap();
    h.stop().unwrap();
    assert_eq!(h.descriptor_json().unwrap()["encoding"], "Utf8");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn gbk_file_row_count_and_columns() {
    let dir = temp_dir("enc-it");
    let file = dir.join("i.log");
    fs::write(&file, gbk_lines(3)).unwrap();
    let req = file_request(
        &file,
        &dir,
        &dir.join("cache"),
        &unique_pipe("enc-it"),
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 3);
    let (payload, _file, _display, _marks, _encoding) = h.query_snapshot().unwrap();
    assert_eq!(payload.tags, vec!["标签".to_string()], "tag 字典归一为 UTF-8");
    assert!(payload.tag_ids.iter().all(|id| *id == 0), "三行同 tag");
    assert!(payload.lvls.iter().all(|lvl| *lvl == 3), "I 级 = 3");
    let raw_len = GBK_LINE.len() as i32 - 1; // 不含行尾 \n
    assert!(payload.lens.iter().all(|len| *len == raw_len), "lens 记文件字节长度");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 3.1 代理 ──

#[test]
fn plan_rejects_non_text_when_auto() {
    let dir = temp_dir("plan-reject-auto");
    let file = dir.join("binary.log");
    fs::write(&file, vec![0x01u8; 256]).unwrap();
    let req = file_request(
        &file,
        &dir,
        &dir.join("cache"),
        &unique_pipe("reject-auto"),
        "",
        &[],
        500,
        "Auto",
    );
    let err = match SourceHandle::plan(&req) {
        Ok(_) => panic!("非文本应被拒绝"),
        Err(e) => e,
    };
    assert_eq!(err.code, UNSUPPORTED_FORMAT);
    assert_eq!(
        err.params.get("format").and_then(|v| v.as_str()),
        Some("Binary")
    );
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_rejects_non_text_in_off_mode() {
    let dir = temp_dir("plan-reject-off");
    let file = dir.join("binary.log");
    fs::write(&file, vec![0x01u8; 256]).unwrap();
    let req = file_request(
        &file,
        &dir,
        &dir.join("cache"),
        &unique_pipe("reject-off"),
        "",
        &[],
        500,
        "Off",
    );
    let err = match SourceHandle::plan(&req) {
        Ok(_) => panic!("非文本应被拒绝"),
        Err(e) => e,
    };
    assert_eq!(err.code, UNSUPPORTED_FORMAT);
    assert_eq!(
        err.params.get("format").and_then(|v| v.as_str()),
        Some("Binary")
    );
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_dlt_magic_routes_local_decode() {
    let dir = temp_dir("plan-dlt-decode");
    let file = dir.join("sample.dlt");
    // 魔数命中但内容尚不完整：plan 只判定不装载
    let mut bytes = vec![0x44u8, 0x4C, 0x54, 0x01];
    bytes.extend(vec![0x01u8; 252]);
    fs::write(&file, bytes).unwrap();
    let req = file_request(
        &file,
        &dir,
        &dir.join("cache"),
        &unique_pipe("dlt-decode"),
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    // 魔数先于嗅探与代理决策：不拒收、不拉代理，本地解码路由随计划返回
    assert_eq!(h.plan_json()["route"], "LocalDecode");
    assert_eq!(h.plan_json()["format"], "Dlt");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_rejection_creates_no_cache_entry() {
    let dir = temp_dir("plan-reject-cache");
    let cache = dir.join("cache");
    let file = dir.join("binary.log");
    fs::write(&file, vec![0x01u8; 256]).unwrap();
    let req = file_request(
        &file,
        &dir,
        &cache,
        &unique_pipe("reject-cache"),
        "",
        &[],
        500,
        "Auto",
    );
    assert!(SourceHandle::plan(&req).is_err());
    assert!(!cache.exists(), "拒绝不得创建缓存目录");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_empty_file_stays_local_direct() {
    let dir = temp_dir("plan-empty");
    let file = dir.join("empty.log");
    fs::write(&file, b"").unwrap();
    let req = file_request(
        &file,
        &dir,
        &dir.join("cache"),
        &unique_pipe("empty"),
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    assert_eq!(h.plan_json()["route"], "LocalDirect");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_auto_falls_back_to_proxy_on_open_error() {
    let dir = temp_dir("plan-fallback-open");
    let serve = temp_dir("plan-fallback-serve");
    let file = text_file(&dir, "held.log", &["11-14 12:00:01.123  1  2 I T: a"]);
    // 代理按 basename 回退到 serve 目录的副本，避免与本机独占占用冲突
    text_file(&serve, "held.log", &["11-14 12:00:01.123  1  2 I T: b"]);
    let hold = exclusive_hold(&file);
    let pipe = unique_pipe("fallback-open");
    let _server = TestProxyServer::start_with_dir(&pipe, &serve);
    let req = file_request(
        &file,
        &dir,
        &dir.join("cache"),
        &pipe,
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    assert_eq!(h.plan_json()["route"], "ProxySpool", "直开失败回退代理");
    h.close().unwrap();
    drop(h);
    drop(hold);
    let _ = fs::remove_dir_all(&dir);
    let _ = fs::remove_dir_all(&serve);
}

// ── 4.1 暂存副本判定 ──

#[test]
fn commit_rejects_non_text_spool() {
    proxy::shutdown();
    let dir = temp_dir("commit-reject-spool");
    let cache = dir.join("cache");
    let file = dir.join("binary.log");
    fs::write(&file, vec![0x01u8; 4096]).unwrap();
    let pipe = unique_pipe("commit-reject");
    let _server = TestProxyServer::start_with_dir(&pipe, &dir);
    let req = file_request(&file, &dir, &cache, &pipe, "", &[], 5000, "On");
    let h = SourceHandle::plan(&req).unwrap();
    assert_eq!(h.plan_json()["route"], "ProxySpool");
    h.commit().unwrap();
    wait_state(&h, State::Failed);
    let events = h.poll_events().unwrap();
    assert_eq!(stages(&events), ["Opening", "Spooling"], "拒绝先于索引阶段");
    let err = events
        .iter()
        .find_map(|e| match e {
            Event::Error(e) => Some(e),
            _ => None,
        })
        .expect("非文本拒绝经错误事件上报");
    assert_eq!(err.code, UNSUPPORTED_FORMAT);
    assert_eq!(
        err.params.get("format").and_then(|v| v.as_str()),
        Some("Binary")
    );
    assert_eq!(h.descriptor_json().unwrap()["rowCount"], 0);
    assert!(!cache.exists(), "拒绝不写缓存");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn commit_text_spool_still_loads() {
    let dir = temp_dir("commit-text-spool");
    let file = text_file(&dir, "p.log", &["11-14 12:00:01.123  1  2 I T: p"]);
    let (h, _pipe) = proxy_plan(&dir, &file);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.descriptor_json().unwrap()["rowCount"], 1);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_cancel_releases_proxy() {
    proxy::shutdown();
    let dir = temp_dir("proxy-cancel");
    let file = text_file(&dir, "c.log", &["11-14 12:00:01.123  1  2 I T: c"]);
    let (h, pipe) = proxy_plan(&dir, &file);
    let derived = format!("{pipe}-{}", std::process::id());
    assert_eq!(proxy::registry_user_count(&derived), Some(1));
    h.cancel().unwrap();
    assert_eq!(h.state(), State::Closed);
    assert_eq!(proxy::registry_user_count(&derived), None);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_close_releases_proxy() {
    proxy::shutdown();
    let dir = temp_dir("proxy-close");
    let file = text_file(&dir, "c.log", &["11-14 12:00:01.123  1  2 I T: c"]);
    let (h, pipe) = proxy_plan(&dir, &file);
    let derived = format!("{pipe}-{}", std::process::id());
    assert_eq!(proxy::registry_user_count(&derived), Some(1));
    h.close().unwrap();
    assert_eq!(proxy::registry_user_count(&derived), None);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn commit_precheck_lost_connection_releases_proxy() {
    proxy::shutdown();
    let dir = temp_dir("proxy-lost");
    let file = text_file(&dir, "l.log", &["11-14 12:00:01.123  1  2 I T: l"]);
    let (h, pipe) = proxy_plan(&dir, &file);
    let derived = format!("{pipe}-{}", std::process::id());
    assert_eq!(proxy::registry_user_count(&derived), Some(1));
    proxy::shutdown();
    assert_eq!(h.commit().unwrap_err().code, PROXY_DISCONNECT);
    assert_eq!(proxy::registry_user_count(&derived), None, "计划连接计数已归零");
    assert_eq!(h.state(), State::PlanReady);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn spool_dir_unique_on_collision() {
    let temp = temp_dir("spool-collision");
    set_seq_for_test(1000);
    let occupied = temp.join("logcat_spool_1001");
    let held = locks::claim(&occupied).unwrap();
    let (dir, marker, dest) = reserve_spool(&temp, "a.log").unwrap();
    assert_ne!(dir, occupied, "命名冲突应递增序号重试");
    assert!(dir.exists());
    assert_eq!(dest.file_name().unwrap(), "a.log");
    drop(marker);
    drop(held);
    fs::remove_dir_all(&dir).unwrap();
    let _ = fs::remove_file(locks::marker_path(&occupied));
    let _ = fs::remove_dir_all(&temp);
}

#[test]
fn spool_lock_marker_held_while_open() {
    proxy::shutdown();
    let dir = temp_dir("spool-marker");
    let file = text_file(&dir, "m.log", &["11-14 12:00:01.123  1  2 I T: m"]);
    let (h, _pipe) = proxy_plan(&dir, &file);
    h.hold_loader();
    h.commit().unwrap();
    let dest = PathBuf::from(h.descriptor_json().unwrap()["sourcePath"].as_str().unwrap());
    let spool_dir = dest.parent().unwrap().to_path_buf();
    let marker = locks::marker_path(&spool_dir);
    assert!(spool_dir.exists());
    assert!(marker.exists());
    assert!(exclusive_blocked(&marker), "打开期间标记必须被占用");
    h.release_loader();
    wait_state(&h, State::Loaded);
    assert!(exclusive_blocked(&marker), "读完后标记仍被持有");
    h.close().unwrap();
    assert!(!marker.exists());
    assert!(!spool_dir.exists());
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn spool_close_best_effort_when_locked() {
    let dir = temp_dir("spool-locked");
    let file = text_file(&dir, "k.log", &["11-14 12:00:01.123  1  2 I T: k"]);
    let (h, _pipe) = proxy_plan(&dir, &file);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let dest = PathBuf::from(h.descriptor_json().unwrap()["sourcePath"].as_str().unwrap());
    let spool_dir = dest.parent().unwrap().to_path_buf();
    // 句柄常驻占用 spool 文件本身；改由同目录的其他文件触发删除失败。
    let blocker = spool_dir.join("held.bin");
    fs::write(&blocker, b"x").unwrap();
    let held = exclusive_hold(&blocker);
    h.close().unwrap();
    assert!(!locks::marker_path(&spool_dir).exists(), "标记已释放");
    assert!(spool_dir.exists(), "被占用删不掉时残留交维护");
    drop(held);
    let _ = fs::remove_dir_all(&spool_dir);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn proxy_survives_until_last_user_close() {
    proxy::shutdown();
    let dir = temp_dir("proxy-share");
    let file = text_file(&dir, "s.log", &["11-14 12:00:01.123  1  2 I T: s"]);
    let pipe = unique_pipe("share");
    let args = vec![
        "--serve".to_string(),
        dir.to_string_lossy().to_string(),
    ];
    let exe = test_proxy_exe();
    let make = || {
        file_request(
            &file,
            &dir,
            &dir.join("cache"),
            &pipe,
            &exe,
            &args,
            5000,
            "On",
        )
    };
    let a = SourceHandle::plan(&make()).unwrap();
    let b = SourceHandle::plan(&make()).unwrap();
    let derived = format!("{pipe}-{}", std::process::id());
    assert_eq!(proxy::registry_user_count(&derived), Some(2));
    a.close().unwrap();
    assert_eq!(
        proxy::registry_user_count(&derived),
        Some(1),
        "关一个源不结束代理"
    );
    b.close().unwrap();
    assert_eq!(proxy::registry_user_count(&derived), None);
    drop(a);
    drop(b);
    let _ = fs::remove_dir_all(&dir);
}

// ── 3.2 commit 装载 ──

#[test]
fn commit_local_direct_parses_known_content() {
    let dir = temp_dir("commit-local");
    let (h, file) = local_plan(
        &dir,
        &[
            "11-14 12:00:01.123  1  2 I T: one",
            "11-14 12:00:02.123  1  2 I T: two",
            "11-14 12:00:03.123  1  2 I T: three",
        ],
    );
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["rowCount"], 3);
    assert_eq!(
        desc["docSize"].as_u64(),
        Some(fs::metadata(&file).unwrap().len())
    );
    let events = h.poll_events().unwrap();
    assert_eq!(stages(&events), ["Opening", "Indexing"]);
    assert_eq!(events.last().unwrap().kind(), "done");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn commit_cancellation_releases_resources() {
    let dir = temp_dir("commit-cancel");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.hold_loader();
    h.commit().unwrap();
    h.cancel().unwrap();
    assert_eq!(h.state(), State::Closed);
    let leftovers: Vec<_> = fs::read_dir(&dir)
        .unwrap()
        .flatten()
        .filter(|e| e.file_name().to_string_lossy().starts_with("logcat_"))
        .collect();
    assert!(leftovers.is_empty(), "取消不得残留临时产物");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn commit_runtime_failure_emitted_as_event() {
    let dir = temp_dir("commit-runtime-fail");
    let (h, file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    fs::remove_file(&file).unwrap();
    h.commit().expect("受理时不打开源文件");
    wait_state(&h, State::Failed);
    let events = h.poll_events().unwrap();
    let err = events
        .iter()
        .find_map(|e| match e {
            Event::Error(e) => Some(e),
            _ => None,
        })
        .expect("运行期失败经错误事件");
    assert_eq!(err.code, DIRECT_OPEN_FAILED);
    assert_eq!(
        err.params.get("path").and_then(|v| v.as_str()),
        Some(file.to_string_lossy().as_ref())
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn commit_failure_keeps_descriptor_snapshot() {
    let dir = temp_dir("commit-desc-fail");
    let (h, file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    let size = fs::metadata(&file).unwrap().len();
    fs::remove_file(&file).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Failed);
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["channel"], "Local");
    assert_eq!(desc["format"], "Logcat");
    assert_eq!(desc["encoding"], "Utf8");
    assert_eq!(desc["displayPath"], file.to_string_lossy().as_ref());
    assert_eq!(desc["identity"]["size"].as_u64(), Some(size));
    assert_eq!(desc["rowCount"], 0);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn commit_direct_open_failure_no_fallback() {
    let dir = temp_dir("commit-no-fallback");
    let (h, file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    fs::remove_file(&file).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Failed);
    let events = h.poll_events().unwrap();
    assert!(
        !stages(&events).contains(&"Spooling"),
        "受理后直开失败不回退代理"
    );
    assert_eq!(h.descriptor_json().unwrap()["channel"], "Local");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn format_encoding_fixed_after_load_start() {
    let dir = temp_dir("format-fixed");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.hold_loader();
    h.commit().unwrap();
    let before = h.descriptor_json().unwrap();
    assert_eq!(before["format"], "Logcat");
    assert_eq!(before["encoding"], "Utf8");
    h.release_loader();
    wait_state(&h, State::Loaded);
    let after = h.descriptor_json().unwrap();
    assert_eq!(after["format"], before["format"]);
    assert_eq!(after["encoding"], before["encoding"]);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn long_path_open_succeeds() {
    let root = temp_dir("long-path");
    let mut deep = root.clone();
    let mut i = 0;
    while deep.to_string_lossy().chars().count() < 280 {
        deep.push(format!("seg{i:02}_{}", "x".repeat(20)));
        fs::create_dir(request::long_path_for(&deep.to_string_lossy())).unwrap();
        i += 1;
    }
    let file = deep.join("long.log");
    let display = file.to_string_lossy().to_string();
    assert!(display.chars().count() >= 260);
    fs::write(
        request::long_path_for(&display),
        b"11-14 12:00:01.123  1  2 I T: long\n",
    )
    .unwrap();

    let req = file_request(
        Path::new(&display),
        &root,
        &root.join("cache"),
        &unique_pipe("long"),
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["displayPath"], display.as_str());
    assert_eq!(desc["rowCount"], 1);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&root);
}

// ── 3.3 多源 ──

#[test]
fn multiple_sources_coexist() {
    let da = temp_dir("multi-a");
    let db = temp_dir("multi-b");
    let df = temp_dir("multi-file");
    let a = device_plan(&da);
    let b = device_plan(&db);
    let (f, _file) = local_plan(&df, &["11-14 12:00:01.123  1  2 I T: f"]);
    a.commit().unwrap();
    b.commit().unwrap();
    f.commit().unwrap();
    a.feed(batch("a", 2)).unwrap();
    b.feed(batch("b", 3)).unwrap();
    wait_rows(&a, 2);
    wait_rows(&b, 3);
    wait_state(&f, State::Loaded);
    a.stop().unwrap();
    b.stop().unwrap();
    assert_eq!(a.descriptor_json().unwrap()["rowCount"], 2);
    assert_eq!(b.descriptor_json().unwrap()["rowCount"], 3);
    a.close().unwrap();
    b.close().unwrap();
    f.close().unwrap();
    drop(a);
    drop(b);
    drop(f);
    for d in [&da, &db, &df] {
        let _ = fs::remove_dir_all(d);
    }
}

#[test]
fn close_one_source_does_not_affect_others() {
    let dir = temp_dir("close-other");
    let (a, _fa) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    let (b, _fb) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: b"]);
    a.commit().unwrap();
    b.commit().unwrap();
    wait_state(&a, State::Loaded);
    wait_state(&b, State::Loaded);
    a.close().unwrap();
    assert_eq!(b.state(), State::Loaded);
    assert_eq!(b.descriptor_json().unwrap()["rowCount"], 1);
    b.close().unwrap();
    drop(a);
    drop(b);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn core_does_not_auto_close_idle_sources() {
    let dir = temp_dir("idle");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    std::thread::sleep(Duration::from_millis(200));
    assert_eq!(h.state(), State::Loaded, "core 不自行回收闲置源");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn close_order_fixed_sequence() {
    let dir = temp_dir("close-order");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let path = PathBuf::from(h.descriptor_json().unwrap()["sourcePath"].as_str().unwrap());
    h.feed(batch("o", 10)).unwrap();
    wait_rows(&h, 10);
    h.close().unwrap();
    assert_eq!(h.state(), State::Closed);
    assert!(!path.exists(), "采集文件已删除");
    assert!(!locks::marker_path(&path).exists(), "锁标记已删除");
    assert_eq!(h.events_len(), 0, "未取走事件随关闭作废");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 3.4 sidecar ──

#[test]
fn sidecar_hit_skips_parse() {
    let dir = temp_dir("sidecar-hit");
    let cache = dir.join("cache");
    let file = text_file(
        &dir,
        "h.log",
        &[
            "11-14 12:00:01.123  1  2 I T: one",
            "11-14 12:00:02.123  1  2 I T: two",
        ],
    );
    let req = file_request(
        &file,
        &dir,
        &cache,
        &unique_pipe("hit"),
        "",
        &[],
        500,
        "Auto",
    );
    let first = SourceHandle::plan(&req).unwrap();
    first.commit().unwrap();
    wait_state(&first, State::Loaded);
    wait_lcs(&cache);
    first.close().unwrap();
    drop(first);

    let second = SourceHandle::plan(&req).unwrap();
    second.hold_loader();
    second.commit().unwrap();
    assert_eq!(
        second.descriptor_json().unwrap()["loadMode"],
        "OneShot",
        "命中转为一次性装载"
    );
    second.release_loader();
    wait_state(&second, State::Loaded);
    let events = second.poll_events().unwrap();
    assert!(!stages(&events).contains(&"Indexing"), "命中跳过解析");
    assert_eq!(second.descriptor_json().unwrap()["rowCount"], 2);
    second.close().unwrap();
    drop(second);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn done_before_sidecar_flush() {
    let dir = temp_dir("done-flush");
    let cache = dir.join("cache");
    let file = text_file(&dir, "d.log", &["11-14 12:00:01.123  1  2 I T: d"]);
    let req = file_request(
        &file,
        &dir,
        &cache,
        &unique_pipe("done-flush"),
        "",
        &[],
        500,
        "Auto",
    );
    super::set_flush_delay_ms(800);
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let entry = cache.join(crate::sidecar::derive_name(&file.to_string_lossy(), Encoding::Utf8));
    let absent = !entry.exists();
    let events = h.poll_events().unwrap();
    super::set_flush_delay_ms(0);
    assert_eq!(events.last().unwrap().kind(), "done", "完成事件先发");
    assert!(absent, "进入 Loaded 时落盘尚未开始");

    let deadline = Instant::now() + Duration::from_secs(10);
    while !entry.exists() {
        assert!(Instant::now() < deadline, "后台落盘未完成");
        std::thread::sleep(Duration::from_millis(5));
    }
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn cancel_at_load_completion_skips_sidecar_flush() {
    let dir = temp_dir("cancel-finalize");
    let cache = dir.join("cache");
    let file = text_file(&dir, "c.log", &["11-14 12:00:01.123  1  2 I T: c"]);
    let req = file_request(
        &file,
        &dir,
        &cache,
        &unique_pipe("cancel-finalize"),
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    h.hold_finalize();
    h.commit().unwrap();
    assert!(
        wait_until(|| h.finalize_waiting()),
        "装载线程未到达收尾闸门"
    );
    h.cancel().unwrap();
    assert_eq!(h.state(), State::Closed, "取消应落在已关闭态");
    let entry = cache.join(crate::sidecar::derive_name(&file.to_string_lossy(), Encoding::Utf8));
    assert!(!entry.exists(), "装载成功后被取消，不得落盘侧车");
    std::thread::sleep(Duration::from_millis(100));
    assert!(!entry.exists(), "取消后不得迟到写入侧车");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn sidecar_write_failure_silent() {
    let dir = temp_dir("flush-fail");
    let cache = dir.join("cache");
    fs::write(&cache, b"occupied").unwrap();
    let file = text_file(&dir, "f.log", &["11-14 12:00:01.123  1  2 I T: f"]);
    let req = file_request(
        &file,
        &dir,
        &cache,
        &unique_pipe("flush-fail"),
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    std::thread::sleep(Duration::from_millis(200));
    assert_eq!(h.state(), State::Loaded, "写失败不影响装载");
    let events = h.poll_events().unwrap();
    assert_eq!(events.last().unwrap().kind(), "done");
    assert!(
        !events.iter().any(|e| e.kind() == "error"),
        "写失败不得产生错误事件"
    );
    assert!(cache.is_file(), "缓存路径保持原状");
    h.close().unwrap();
    drop(h);
    fs::remove_file(&cache).unwrap();
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_header_hit_skips_decode() {
    let dir = temp_dir("plan-header");
    let cache = dir.join("cache");
    let file = text_file(&dir, "p.log", &["11-14 12:00:01.123  1  2 I T: p"]);
    let req = file_request(
        &file,
        &dir,
        &cache,
        &unique_pipe("plan-header"),
        "",
        &[],
        500,
        "Auto",
    );
    let warm = SourceHandle::plan(&req).unwrap();
    warm.commit().unwrap();
    wait_state(&warm, State::Loaded);
    wait_lcs(&cache);
    warm.close().unwrap();
    drop(warm);

    let entry = cache.join(crate::sidecar::derive_name(&file.to_string_lossy(), Encoding::Utf8));
    let mut bytes = fs::read(&entry).unwrap();
    for b in bytes[crate::sidecar::HEADER_SIZE..].iter_mut() {
        *b = 0xff;
    }
    fs::write(&entry, &bytes).unwrap();

    let h = SourceHandle::plan(&req).unwrap();
    h.hold_loader();
    h.commit().unwrap();
    assert_eq!(
        h.descriptor_json().unwrap()["loadMode"],
        "OneShot",
        "头部完好即判命中（不读列数据）"
    );
    h.release_loader();
    wait_state(&h, State::Loaded);
    assert_eq!(h.descriptor_json().unwrap()["rowCount"], 1, "列数据损坏降级重解析");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn gbk_cached_open_hits_second_time() {
    let dir = temp_dir("gbk-cache-hit");
    let cache = dir.join("cache");
    let file = dir.join("g.log");
    fs::write(&file, gbk_lines(2)).unwrap();
    let req = file_request(
        &file,
        &dir,
        &cache,
        &unique_pipe("gbk-hit"),
        "",
        &[],
        500,
        "Auto",
    );
    let first = SourceHandle::plan(&req).unwrap();
    first.commit().unwrap();
    wait_state(&first, State::Loaded);
    wait_lcs(&cache);
    assert_eq!(first.descriptor_json().unwrap()["encoding"], "Gbk");
    first.close().unwrap();
    drop(first);

    let second = SourceHandle::plan(&req).unwrap();
    second.hold_loader();
    second.commit().unwrap();
    assert_eq!(
        second.descriptor_json().unwrap()["loadMode"],
        "OneShot",
        "GBK 源按新键命中"
    );
    second.release_loader();
    wait_state(&second, State::Loaded);
    let events = second.poll_events().unwrap();
    assert!(!stages(&events).contains(&"Indexing"), "命中跳过解析");
    let desc = second.descriptor_json().unwrap();
    assert_eq!(desc["rowCount"], 2);
    assert_eq!(desc["encoding"], "Gbk");
    second.close().unwrap();
    drop(second);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn gbk_does_not_hit_utf8_cache_key() {
    let dir = temp_dir("gbk-no-utf8-key");
    let cache = dir.join("cache");
    let file = dir.join("g.log");
    fs::write(&file, gbk_lines(2)).unwrap();
    let req = file_request(
        &file,
        &dir,
        &cache,
        &unique_pipe("gbk-no-utf8"),
        "",
        &[],
        500,
        "Auto",
    );
    let warm = SourceHandle::plan(&req).unwrap();
    warm.commit().unwrap();
    wait_state(&warm, State::Loaded);
    wait_lcs(&cache);
    warm.close().unwrap();
    drop(warm);

    // 把有效条目挪到 Utf8 旧键下：GBK 源不得凭旧键命中
    let display = file.to_string_lossy().to_string();
    let gbk_entry = cache.join(crate::sidecar::derive_name(&display, Encoding::Gbk));
    let utf8_entry = cache.join(crate::sidecar::derive_name(&display, Encoding::Utf8));
    fs::rename(&gbk_entry, &utf8_entry).unwrap();

    let h = SourceHandle::plan(&req).unwrap();
    h.hold_loader();
    h.commit().unwrap();
    assert_eq!(
        h.descriptor_json().unwrap()["loadMode"],
        "Progressive",
        "旧 Utf8 键不得被 GBK 源命中"
    );
    h.release_loader();
    wait_state(&h, State::Loaded);
    let events = h.poll_events().unwrap();
    assert!(stages(&events).contains(&"Indexing"), "未命中走完整解析");
    assert_eq!(h.descriptor_json().unwrap()["rowCount"], 2);
    assert_eq!(h.descriptor_json().unwrap()["encoding"], "Gbk");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn utf8_legacy_cache_entry_still_hits() {
    let dir = temp_dir("utf8-legacy-hit");
    let cache = dir.join("cache");
    let file = text_file(&dir, "u.log", &["11-14 12:00:01.123  1  2 I T: legacy"]);
    let req = file_request(
        &file,
        &dir,
        &cache,
        &unique_pipe("utf8-legacy"),
        "",
        &[],
        500,
        "Auto",
    );
    let first = SourceHandle::plan(&req).unwrap();
    first.commit().unwrap();
    wait_state(&first, State::Loaded);
    wait_lcs(&cache);
    first.close().unwrap();
    drop(first);

    let display = file.to_string_lossy().to_string();
    let utf8_entry = cache.join(crate::sidecar::derive_name(&display, Encoding::Utf8));
    let gbk_entry = cache.join(crate::sidecar::derive_name(&display, Encoding::Gbk));
    assert!(utf8_entry.exists(), "Utf8 条目写在变更前的同名键下");
    assert!(!gbk_entry.exists(), "Utf8 源不写 Gbk 键");

    let second = SourceHandle::plan(&req).unwrap();
    second.hold_loader();
    second.commit().unwrap();
    assert_eq!(
        second.descriptor_json().unwrap()["loadMode"],
        "OneShot",
        "升级前写入的 Utf8 条目仍命中"
    );
    second.release_loader();
    wait_state(&second, State::Loaded);
    assert_eq!(second.descriptor_json().unwrap()["rowCount"], 1);
    second.close().unwrap();
    drop(second);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn corrupt_payload_degrades_to_full_parse() {
    let dir = temp_dir("corrupt-degrade");
    let cache = dir.join("cache");
    let file = text_file(
        &dir,
        "c.log",
        &[
            "11-14 12:00:01.123  1  2 I T: one",
            "11-14 12:00:02.123  1  2 I T: two",
        ],
    );
    let req = file_request(
        &file,
        &dir,
        &cache,
        &unique_pipe("corrupt-degrade"),
        "",
        &[],
        500,
        "Auto",
    );
    let warm = SourceHandle::plan(&req).unwrap();
    warm.commit().unwrap();
    wait_state(&warm, State::Loaded);
    wait_lcs(&cache);
    warm.close().unwrap();
    drop(warm);

    let entry = cache.join(crate::sidecar::derive_name(&file.to_string_lossy(), Encoding::Utf8));
    let mut bytes = fs::read(&entry).unwrap();
    for b in bytes[crate::sidecar::HEADER_SIZE..].iter_mut() {
        *b = 0xff;
    }
    fs::write(&entry, &bytes).unwrap();

    let h = SourceHandle::plan(&req).unwrap();
    h.hold_loader();
    h.commit().unwrap();
    assert_eq!(h.descriptor_json().unwrap()["loadMode"], "OneShot");
    h.release_loader();
    wait_state(&h, State::Loaded);
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["loadMode"], "Progressive", "解码失败更新为分块渐进（一次）");
    assert_eq!(desc["rowCount"], 2, "结果完整");
    let events = h.poll_events().unwrap();
    assert!(stages(&events).contains(&"Indexing"), "降级走完整解析");
    assert!(
        !events.iter().any(|e| e.kind() == "error"),
        "降级不得产生错误事件"
    );
    assert_eq!(events.last().unwrap().kind(), "done");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn long_format_sample_columns() {
    let dir = temp_dir("long-sample");
    let cache = dir.join("cache");
    let sample = Path::new(env!("CARGO_MANIFEST_DIR"))
        .join("testdata")
        .join("long_sample.txt");
    let data = fs::read(&sample).unwrap();
    let file = dir.join("long.log");
    fs::write(&file, &data).unwrap();

    let req = file_request(
        &file,
        &dir,
        &cache,
        &unique_pipe("long"),
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.descriptor_json().unwrap()["rowCount"], 3, "行数不变");
    h.close().unwrap();
    drop(h);

    let deadline = Instant::now() + Duration::from_secs(10);
    let entry = loop {
        let found = fs::read_dir(&cache).ok().and_then(|rd| {
            rd.flatten()
                .map(|e| e.path())
                .find(|p| p.extension().and_then(|s| s.to_str()) == Some("lcs"))
        });
        if let Some(path) = found {
            break path;
        }
        assert!(Instant::now() < deadline, "缓存条目未落盘");
        std::thread::sleep(Duration::from_millis(5));
    };

    let payload = crate::sidecar::decode(&fs::read(&entry).unwrap(), None).unwrap();
    assert_eq!(payload.row_count(), 3);
    assert_eq!(payload.minutes, vec![0, 0, 0]);
    assert_eq!(payload.pids, vec![101, 303, 505]);
    assert_eq!(payload.tids, vec![202, 404, -1]);
    assert_eq!(payload.lvls, vec![3, 4, 5]);
    assert_eq!(payload.tags, vec!["Alpha", "Beta", "Gamma"]);
    assert_eq!(payload.tag_ids, vec![0, 1, 2]);
    let texts: Vec<&str> = (0..3)
        .map(|i| {
            let start = payload.offs[i] as usize + payload.moff[i] as usize;
            let end = payload.offs[i] as usize + payload.lens[i] as usize;
            std::str::from_utf8(&data[start..end]).unwrap()
        })
        .collect();
    assert_eq!(texts, vec!["first line", "second, line", "no-space"]);

    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn crash_sample_rows_and_dictionaries() {
    let dir = temp_dir("crash-sample");
    let cache = dir.join("cache");
    let sample = Path::new(env!("CARGO_MANIFEST_DIR"))
        .join("testdata")
        .join("crash_sample.txt");
    let data = fs::read(&sample).unwrap();
    let file = dir.join("crash.log");
    fs::write(&file, &data).unwrap();

    let req = file_request(
        &file,
        &dir,
        &cache,
        &unique_pipe("crash"),
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.descriptor_json().unwrap()["rowCount"], 9, "空行不进索引");
    h.close().unwrap();
    drop(h);

    let deadline = Instant::now() + Duration::from_secs(10);
    let entry = loop {
        let found = fs::read_dir(&cache).ok().and_then(|rd| {
            rd.flatten()
                .map(|e| e.path())
                .find(|p| p.extension().and_then(|s| s.to_str()) == Some("lcs"))
        });
        if let Some(path) = found {
            break path;
        }
        assert!(Instant::now() < deadline, "缓存条目未落盘");
        std::thread::sleep(Duration::from_millis(5));
    };

    let payload = crate::sidecar::decode(&fs::read(&entry).unwrap(), None).unwrap();
    assert_eq!(payload.row_count(), 9);

    // 崩溃事件按行序：Java / Native / ANR / Tombstone（块内 signal 行不再单独成条）
    let rows: Vec<i32> = payload.crashes.iter().map(|c| c.row).collect();
    assert_eq!(rows, vec![1, 4, 5, 6]);
    let kinds: Vec<u8> = payload.crashes.iter().map(|c| c.kind).collect();
    assert_eq!(kinds, vec![0, 1, 2, 3]);
    let meta: Vec<(i32, i32, i32, i32)> = payload
        .crashes
        .iter()
        .map(|c| (c.exc_id, c.pkg_id, c.pid, c.tid))
        .collect();
    assert_eq!(
        meta,
        vec![
            (0, 0, 100, 200),
            (1, -1, 300, 400),
            (-1, 1, 500, 600),
            (2, -1, -1, -1),
        ]
    );
    assert_eq!(
        payload.exc_types,
        vec!["java.lang.RuntimeException", "SIGSEGV", "SIGABRT"]
    );
    assert_eq!(payload.pkgs, vec!["com.example.app", "com.example.anr"]);

    let _ = fs::remove_dir_all(&dir);
}

fn load_sample_payload(
    file: &Path,
    dir: &Path,
    cache: &Path,
    tag: &str,
    chunks: Option<(usize, usize)>,
) -> (crate::sidecar::Payload, usize) {
    let req = file_request(file, dir, cache, &unique_pipe(tag), "", &[], 500, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    if let Some((first, steady)) = chunks {
        h.set_chunk_sizes(first, steady);
    }
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let segment_count = h.segment_count();
    h.close().unwrap();
    drop(h);

    let deadline = Instant::now() + Duration::from_secs(10);
    let entry = loop {
        let found = fs::read_dir(cache).ok().and_then(|rd| {
            rd.flatten()
                .map(|e| e.path())
                .find(|p| p.extension().and_then(|s| s.to_str()) == Some("lcs"))
        });
        if let Some(path) = found {
            break path;
        }
        assert!(Instant::now() < deadline, "缓存条目未落盘");
        std::thread::sleep(Duration::from_millis(5));
    };
    let payload = crate::sidecar::decode(&fs::read(&entry).unwrap(), None).unwrap();
    (payload, segment_count)
}

#[test]
fn chunked_equals_whole() {
    let dir = temp_dir("chunked-eq");
    let sample = Path::new(env!("CARGO_MANIFEST_DIR"))
        .join("testdata")
        .join("crash_sample.txt");
    let file = dir.join("c.log");
    fs::write(&file, fs::read(&sample).unwrap()).unwrap();

    let whole = load_sample_payload(
        &file,
        &dir,
        &dir.join("cache-whole"),
        "chunk-whole",
        None,
    );
    let chunked = load_sample_payload(
        &file,
        &dir,
        &dir.join("cache-chunked"),
        "chunk-tiny",
        Some((16, 16)),
    );

    assert!(chunked.1 > 1, "小分块应产生多段（实际 {}）", chunked.1);
    assert_eq!(chunked.0, whole.0, "8 列 / 字典顺序 / 崩溃行号全等");

    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn generated_sample_chunk_boundaries() {
    let dir = temp_dir("sample-gen");
    let gen = crate::sample_gen::write_all(&dir).unwrap();

    let big = fs::read(&gen.big).unwrap();
    assert!(
        big.len() >= crate::sample_gen::BIG_BYTES,
        "大样本不足 40 MiB（{}）",
        big.len()
    );
    let whole = crate::parse::parse_bytes(&big);
    let (chunked, segments) = crate::segment::parse_chunked(&big, 4096, 4096);
    assert_eq!(chunked, whole, "40 MiB 样本：分块 ≡ 整份");
    assert_eq!(
        chunked.crashes.len(),
        gen.big_expected_crashes,
        "崩溃事件数与生成器预期不符"
    );
    let starts: Vec<usize> = segments.iter().skip(1).map(|s| s.start_row).collect();
    let crossing = chunked.crashes.iter().any(|c| {
        let r = c.row.max(0) as usize;
        starts.iter().any(|&b| b > r && b <= r + 3)
    });
    assert!(crossing, "样本未覆盖块边界崩溃");
    assert!(segments.len() > 1, "大样本应切成多段");

    for (path, tag) in [
        (&gen.threadtime, "threadtime"),
        (&gen.long, "long"),
        (&gen.brief, "brief"),
    ] {
        let data = fs::read(path).unwrap();
        assert!(
            data.len() >= crate::sample_gen::FORMAT_BYTES,
            "{tag} 样本尺寸不足"
        );
        let (chunked, segments) = crate::segment::parse_chunked(&data, 8192, 8192);
        assert!(chunked.row_count() > 0, "{tag} 无有效行");
        assert!(segments.len() > 1, "{tag} 应切成多段");
    }

    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn sidecar_only_local_direct() {
    let dir = temp_dir("sidecar-local-only");
    let cache = dir.join("cache");
    let file = text_file(&dir, "p.log", &["11-14 12:00:01.123  1  2 I T: p"]);
    let pipe = unique_pipe("local-only");
    let args = vec![
        "--serve".to_string(),
        dir.to_string_lossy().to_string(),
    ];
    let req = file_request(
        &file,
        &dir,
        &cache,
        &pipe,
        &test_proxy_exe(),
        &args,
        5000,
        "On",
    );
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    h.close().unwrap();
    assert!(!cache.exists(), "代理源不得写 sidecar 缓存");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 4.1 采集 commit ──

#[test]
fn device_commit_skips_probe_and_proxy() {
    let dir = temp_dir("device-commit");
    let h = device_plan(&dir);
    assert_eq!(h.plan_json()["route"], "DeviceStream");
    assert!(h.plan_json()["estimatedSize"].is_null());
    h.commit().unwrap();
    assert_eq!(h.state(), State::Running);
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["channel"], "AdbCapture");
    assert!(desc["displayPath"].is_null());
    assert_eq!(desc["appendMode"], "Appendable");
    assert_eq!(desc["leaseKind"], "Ephemeral");
    let spools: Vec<_> = fs::read_dir(&dir)
        .unwrap()
        .flatten()
        .filter(|e| e.file_name().to_string_lossy().starts_with("logcat_spool_"))
        .collect();
    assert!(spools.is_empty(), "采集不建立代理暂存目录");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn device_capture_file_created_by_core() {
    let dir = temp_dir("device-capture");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let desc = h.descriptor_json().unwrap();
    let path = PathBuf::from(desc["sourcePath"].as_str().unwrap());
    assert!(path.exists(), "core 创建采集文件");
    assert_eq!(fs::metadata(&path).unwrap().len(), 0);
    assert!(desc["leaseId"].as_str().unwrap().starts_with("logcat_live_"));
    assert!(desc["identity"].is_null());

    h.feed(vec![b"aa".to_vec(), b"bb".to_vec()]).unwrap();
    h.stop().unwrap();
    let bytes = fs::read(&path).unwrap();
    assert_eq!(bytes, b"aa\r\nbb\r\n");
    assert!(!bytes.starts_with(&[0xEF, 0xBB, 0xBF]), "UTF-8 无 BOM");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_file_unique_on_collision() {
    let temp = temp_dir("capture-collision");
    set_seq_for_test(2000);
    let occupied = planned_capture_path(&temp);
    let held = locks::claim(&occupied).unwrap();
    File::create(&occupied).unwrap();
    set_seq_for_test(2000);
    let (path, marker, file) = create_capture(&temp).unwrap();
    drop(file);
    assert_ne!(path, occupied);
    assert!(path.exists());
    drop(marker);
    drop(held);
    let _ = fs::remove_file(&path);
    let _ = fs::remove_file(locks::marker_path(&path));
    let _ = fs::remove_file(&occupied);
    let _ = fs::remove_file(locks::marker_path(&occupied));
    let _ = fs::remove_dir_all(&temp);
}

#[test]
fn capture_lock_marker_held_while_open() {
    let dir = temp_dir("capture-marker");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let path = PathBuf::from(h.descriptor_json().unwrap()["sourcePath"].as_str().unwrap());
    let marker = locks::marker_path(&path);
    assert!(marker.exists());
    assert!(exclusive_blocked(&marker));
    h.feed(batch("m", 2)).unwrap();
    h.stop().unwrap();
    assert!(path.exists(), "stop 保留采集文件");
    assert!(marker.exists());
    assert!(exclusive_blocked(&marker), "stop 后标记继续被占用");
    h.close().unwrap();
    assert!(!path.exists());
    assert!(!marker.exists());
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_commit_failure_keeps_descriptor_snapshot() {
    let dir = temp_dir("capture-fail");
    let temp_as_file = dir.join("temp-is-file");
    fs::write(&temp_as_file, b"x").unwrap();
    let req = json!({
        "kind": "Device",
        "options": { "tempDir": temp_as_file.to_string_lossy() }
    })
    .to_string();
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().expect("受理失败经事件");
    assert_eq!(h.state(), State::Failed);
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["channel"], "AdbCapture");
    assert!(desc["displayPath"].is_null());
    assert!(desc["sourcePath"].as_str().unwrap().contains("logcat_live_"));
    assert_eq!(desc["rowCount"], 0);
    let events = h.poll_events().unwrap();
    let err = events
        .iter()
        .find_map(|e| match e {
            Event::Error(e) => Some(e),
            _ => None,
        })
        .expect("错误事件");
    assert_eq!(err.code, IO_ERROR);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 4.2 feed ──

#[test]
fn feed_enqueues_without_blocking() {
    let dir = temp_dir("feed-nonblock");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.set_slow_consume(true);
    let started = Instant::now();
    for i in 0..50 {
        h.feed(batch(&format!("f{i}-"), 20)).unwrap();
    }
    assert!(
        started.elapsed() < Duration::from_secs(1),
        "入队不得等消化"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn feed_empty_batch_legal() {
    let dir = temp_dir("feed-empty");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(Vec::new()).unwrap();
    std::thread::sleep(Duration::from_millis(30));
    assert_eq!(h.shared.rows.load(Ordering::SeqCst), 0);
    #[cfg(test)]
    {
        // 受理期间不产生事件；空批也不产生。
        assert_eq!(h.events_len(), 0);
    }
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn feed_over_limit_rejected_with_field() {
    let dir = temp_dir("feed-limit");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let too_many = vec![Vec::new(); MAX_FEED_LINES + 1];
    let err = h.feed(too_many).unwrap_err();
    assert_eq!(err.code, INVALID_ARG);
    assert_eq!(
        err.params.get("field").and_then(|v| v.as_str()),
        Some("lines")
    );
    h.close().unwrap();
    // 参数形状错误与句柄状态无关（D15）：已关闭仍报 INVALID_ARG。
    let again = vec![Vec::new(); MAX_FEED_LINES + 1];
    assert_eq!(h.feed(again).unwrap_err().code, INVALID_ARG);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn feed_over_limit_enqueues_nothing() {
    let dir = temp_dir("feed-limit-none");
    let h = device_plan(&dir);
    h.commit().unwrap();
    assert_eq!(
        h.feed(vec![Vec::new(); MAX_FEED_LINES + 1]).unwrap_err().code,
        INVALID_ARG
    );
    h.feed(batch("ok", 2)).unwrap();
    wait_rows(&h, 2);
    h.stop().unwrap();
    let events = h.poll_events().unwrap();
    assert_eq!(appended(&events), vec![(2, 2)]);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 4.3 消化线程 ──

#[test]
fn consume_thread_processes_in_order() {
    let dir = temp_dir("consume-order");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let path = PathBuf::from(h.descriptor_json().unwrap()["sourcePath"].as_str().unwrap());
    h.feed(vec![b"a".to_vec()]).unwrap();
    h.feed(vec![b"b".to_vec(), b"c".to_vec()]).unwrap();
    h.feed(vec![b"d".to_vec()]).unwrap();
    h.stop().unwrap();
    assert_eq!(lines_of(&path), ["a", "b", "c", "d"]);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn consumer_publishes_segments_per_batch() {
    let dir = temp_dir("consume-publish");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("p", 5)).unwrap();
    wait_rows(&h, 5);
    let segments_after_first = h.shared.live.segment_count();
    h.feed(batch("q", 3)).unwrap();
    wait_rows(&h, 8);
    let snapshot = h.shared.live.snapshot();
    assert!(
        snapshot.segments.len() > segments_after_first,
        "段数应随批增长：{segments_after_first} -> {}",
        snapshot.segments.len()
    );
    let mut start_row = 0usize;
    for segment in &snapshot.segments {
        assert_eq!(segment.start_row, start_row, "段起始行连续");
        start_row += segment.row_count();
    }
    assert_eq!(start_row, 8, "段覆盖全部行");
    assert_eq!(h.shared.live.rows(), 8);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn consume_publishes_meta_per_batch() {
    let dir = temp_dir("consume-meta");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("m", 1)).unwrap();
    wait_rows(&h, 1);
    let meta = h.shared.live.snapshot().meta.clone();
    assert!(
        meta.tags.iter().any(|t| &**t == "Tag"),
        "每批发布 tag 字典：{:?}",
        meta.tags
    );
    assert!(meta.crashes.is_empty());
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn consume_finalizes_trailing_crash_on_stream_end() {
    let dir = temp_dir("consume-finalize");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(vec![
        b"11-14 12:00:00.000  100  200 E R: FATAL EXCEPTION: main".to_vec(),
        b"11-14 12:00:00.001  100  200 E R: Process: com.example.app, PID: 100".to_vec(),
        b"11-14 12:00:00.002  100  200 E R: java.lang.RuntimeException: boom".to_vec(),
    ])
    .unwrap();
    wait_rows(&h, 3);
    assert!(
        h.shared.live.snapshot().meta.crashes.is_empty(),
        "前瞻未齐不定稿"
    );
    h.stop().unwrap();
    let snap = h.shared.live.snapshot();
    assert_eq!(snap.meta.crashes.len(), 1, "排空结束定稿末尾崩溃头");
    assert_eq!(snap.meta.exc_types.len(), 1);
    assert_eq!(h.shared.rows.load(Ordering::SeqCst), 3);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn consume_write_failure_keeps_failure_snapshot() {
    let dir = temp_dir("consume-fail-snap");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(vec![
        b"11-14 12:00:00.000  100  200 I Keep: one".to_vec(),
        b"11-14 12:00:00.001  100  200 I Keep: two".to_vec(),
    ])
    .unwrap();
    wait_rows(&h, 2);
    let before = h.shared.live.snapshot();
    h.set_fail_writes(true);
    h.feed(batch("bad", 5)).unwrap();
    assert!(wait_until(|| h.state() == State::Failed));
    let after = h.shared.live.snapshot();
    assert!(Arc::ptr_eq(&before.meta, &after.meta), "写失败不重发快照");
    assert_eq!(after.segments.len(), before.segments.len());
    assert_eq!(h.shared.rows.load(Ordering::SeqCst), 2);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn appended_matches_committed_batches() {
    let dir = temp_dir("appended-batches");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("x", 3)).unwrap();
    wait_rows(&h, 3);
    h.feed(batch("y", 2)).unwrap();
    wait_rows(&h, 5);
    h.stop().unwrap();
    let events = h.poll_events().unwrap();
    assert_eq!(appended(&events), vec![(3, 3), (2, 5)]);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn appended_not_emitted_on_zero_growth() {
    let dir = temp_dir("appended-zero");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(vec![
        Vec::new(),
        b"---------- beginning of main".to_vec(),
    ])
    .unwrap();
    assert!(wait_until(|| h.shared.queued_rows.load(Ordering::SeqCst) == 0));
    h.stop().unwrap();
    let events = h.poll_events().unwrap();
    assert!(appended(&events).is_empty(), "零增长不发 appended");
    assert_eq!(h.descriptor_json().unwrap()["rowCount"], 0);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 4.4 stop / close ──

#[test]
fn stop_drains_then_emits_stopped() {
    let dir = temp_dir("stop-drain");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let path = PathBuf::from(h.descriptor_json().unwrap()["sourcePath"].as_str().unwrap());
    h.feed(batch("z", 100)).unwrap();
    h.stop().unwrap();
    assert_eq!(h.state(), State::Stopped);
    assert_eq!(lines_of(&path).len(), 100);
    let events = h.poll_events().unwrap();
    assert_eq!(stages(&events).last(), Some(&"Draining"));
    assert_eq!(events.last().unwrap().kind(), "stopped");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn stop_drain_progress_pollable() {
    let dir = temp_dir("stop-progress");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.set_slow_consume(true);
    for i in 0..40 {
        h.feed(batch(&format!("d{i}-"), 10)).unwrap();
    }
    let stop = stop_in_background(&h);
    assert!(wait_until(|| h.shared.progress.stage() == Stage::Draining));
    let mut total = None;
    while let Ok(value) = h.progress_json() {
        if value["stage"] == "Draining" {
            total = value["total"].as_u64();
            assert!(value["value"].as_u64().unwrap() <= total.unwrap_or(u64::MAX));
        }
        if h.state() == State::Stopped {
            break;
        }
        std::thread::sleep(Duration::from_millis(2));
    }
    assert_eq!(stop.join().unwrap(), 0);
    let progress = h.progress_json().unwrap();
    let total = total.expect("排空期间可读进度");
    assert_eq!(progress["stage"], "Draining");
    assert_eq!(progress["total"].as_u64(), Some(total));
    assert_eq!(progress["value"].as_u64(), Some(total), "结束时 value == total");
    assert!(total > 0, "快照应包含未消化队列");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn stop_keeps_capture_file_and_marker() {
    let dir = temp_dir("stop-keep");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let path = PathBuf::from(h.descriptor_json().unwrap()["sourcePath"].as_str().unwrap());
    h.feed(batch("k", 2)).unwrap();
    h.stop().unwrap();
    assert!(path.exists());
    let marker = locks::marker_path(&path);
    assert!(marker.exists());
    assert!(exclusive_blocked(&marker));
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn stop_during_stopping_is_idempotent() {
    let dir = temp_dir("stop-idem2");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.set_slow_consume(true);
    for i in 0..20 {
        h.feed(batch(&format!("i{i}-"), 10)).unwrap();
    }
    let a = stop_in_background(&h);
    let b = stop_in_background(&h);
    assert_eq!(a.join().unwrap(), 0);
    assert_eq!(b.join().unwrap(), 0);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn feed_during_stopping_returns_stopped() {
    let dir = temp_dir("feed-stopping");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.set_slow_consume(true);
    for i in 0..30 {
        h.feed(batch(&format!("g{i}-"), 10)).unwrap();
    }
    let stop = stop_in_background(&h);
    assert!(wait_until(|| h.shared.progress.stage() == Stage::Draining));
    assert_eq!(h.feed(batch("late", 1)).unwrap_err().code, STOPPED);
    assert_eq!(stop.join().unwrap(), 0);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn feed_after_stop_returns_stopped() {
    let dir = temp_dir("feed-after-stop");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 2)).unwrap();
    h.stop().unwrap();
    assert_eq!(h.feed(batch("b", 1)).unwrap_err().code, STOPPED);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn close_during_stopping_aborts_drain() {
    let dir = temp_dir("close-abort");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.set_slow_consume(true);
    for i in 0..30 {
        h.feed(batch(&format!("a{i}-"), 10)).unwrap();
    }
    let stop = stop_in_background(&h);
    assert!(wait_until(|| h.shared.progress.stage() == Stage::Draining));
    h.close().unwrap();
    assert_eq!(stop.join().unwrap(), CLOSED, "被阻塞的 stop 返回 CLOSED");
    assert_eq!(h.state(), State::Closed);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn close_during_stopping_emits_no_stopped() {
    let dir = temp_dir("close-no-stopped");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.set_slow_consume(true);
    for i in 0..30 {
        h.feed(batch(&format!("n{i}-"), 10)).unwrap();
    }
    let stop = stop_in_background(&h);
    assert!(wait_until(|| h.shared.progress.stage() == Stage::Draining));
    h.close().unwrap();
    assert_eq!(stop.join().unwrap(), CLOSED);
    assert_eq!(h.events_len(), 0, "中止排空不发 stopped");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn close_discards_queue_without_draining() {
    let dir = temp_dir("close-discard");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let path = PathBuf::from(h.descriptor_json().unwrap()["sourcePath"].as_str().unwrap());
    h.set_slow_consume(true);
    for i in 0..300 {
        h.feed(batch(&format!("q{i}-"), 10)).unwrap();
    }
    let started = Instant::now();
    h.close().unwrap();
    assert!(
        started.elapsed() < Duration::from_secs(1),
        "close 不等积压消化"
    );
    assert!(!path.exists());
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn close_does_not_enter_draining() {
    let dir = temp_dir("close-no-draining");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("c", 5)).unwrap();
    let stage_before = h.shared.progress.stage();
    h.close().unwrap();
    assert_eq!(stage_before, Stage::Capturing);
    assert_ne!(
        h.shared.progress.stage(),
        Stage::Draining,
        "close 不进入排空"
    );
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn close_deletes_capture_file_and_marker() {
    let dir = temp_dir("close-delete");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let path = PathBuf::from(h.descriptor_json().unwrap()["sourcePath"].as_str().unwrap());
    h.feed(batch("x", 2)).unwrap();
    h.close().unwrap();
    assert!(!path.exists());
    assert!(!locks::marker_path(&path).exists());
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn close_best_effort_when_capture_file_held() {
    let dir = temp_dir("close-held");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let path = PathBuf::from(h.descriptor_json().unwrap()["sourcePath"].as_str().unwrap());
    h.feed(batch("h", 2)).unwrap();
    h.stop().unwrap();
    let held = hold_deny_delete(&path);
    h.close().expect("外部占用时 close 仍成功");
    assert!(!locks::marker_path(&path).exists(), "标记已释放");
    assert!(path.exists(), "残留交启动维护");
    drop(held);
    let _ = fs::remove_file(&path);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn close_emits_no_terminal_event() {
    let dir = temp_dir("close-no-terminal");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("t", 3)).unwrap();
    wait_rows(&h, 3);
    h.close().unwrap();
    assert_eq!(h.events_len(), 0);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn close_discards_unpolled_events() {
    let dir = temp_dir("close-unpolled");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("u", 3)).unwrap();
    wait_rows(&h, 3);
    assert!(h.events_len() > 0, "已产生未取走事件");
    h.close().unwrap();
    assert_eq!(h.events_len(), 0, "关闭作废未取走事件");
    assert_eq!(h.poll_events().unwrap_err().code, CLOSED);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn stop_and_close_are_idempotent() {
    let dir = temp_dir("stop-close-idem");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("v", 2)).unwrap();
    h.stop().unwrap();
    h.stop().unwrap();
    h.close().unwrap();
    h.close().unwrap();
    assert_eq!(h.state(), State::Closed);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn stop_on_file_source_invalid_state() {
    let dir = temp_dir("stop-file");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    assert_eq!(h.stop().unwrap_err().code, INVALID_STATE);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.stop().unwrap_err().code, INVALID_STATE);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn disk_failure_clears_queue_and_keeps_committed_rows() {
    let dir = temp_dir("disk-fail");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let path = PathBuf::from(h.descriptor_json().unwrap()["sourcePath"].as_str().unwrap());
    h.feed(vec![b"keep-1".to_vec(), b"keep-2".to_vec()]).unwrap();
    wait_rows(&h, 2);
    h.set_fail_writes(true);
    h.feed(batch("fail", 5)).unwrap();
    assert!(wait_until(|| h.state() == State::Failed));
    assert_eq!(h.shared.queued_rows.load(Ordering::SeqCst), 0);
    let events = h.poll_events().unwrap();
    assert!(events
        .iter()
        .any(|e| e.kind() == "error"));
    assert_eq!(lines_of(&path), ["keep-1", "keep-2"]);
    assert_eq!(h.feed(batch("later", 1)).unwrap_err().code, FAILED);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn disk_failure_during_drain_is_terminal_error() {
    let dir = temp_dir("disk-fail-drain");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let path = PathBuf::from(h.descriptor_json().unwrap()["sourcePath"].as_str().unwrap());
    h.feed(vec![b"committed".to_vec()]).unwrap();
    wait_rows(&h, 1);
    h.set_fail_writes(true);
    h.feed(batch("bad", 3)).unwrap();
    let stop = h.stop();
    assert_eq!(stop.unwrap_err().code, FAILED);
    assert_eq!(h.state(), State::Failed);
    let events = h.poll_events().unwrap();
    assert!(events.iter().any(|e| e.kind() == "error"));
    assert!(!events.iter().any(|e| e.kind() == "stopped"), "失败不发 stopped");
    assert_eq!(lines_of(&path), ["committed"]);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn disk_failure_event_precedes_terminal_state() {
    let dir = temp_dir("disk-fail-order");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(vec![b"keep".to_vec()]).unwrap();
    wait_rows(&h, 1);
    h.set_fail_writes(true);
    h.hold_terminal_store();
    h.feed(batch("fail", 3)).unwrap();
    // 汇口被闸门拦在「事件发布后、状态存储前」：事件已可轮询，状态尚未到终态。
    assert!(wait_until(|| h.terminal_store_waiting()));
    let events = h.poll_events().unwrap();
    assert_eq!(
        events.iter().filter(|e| e.is_terminal()).count(),
        1,
        "终态事件先于终态状态可轮询"
    );
    assert!(events.iter().any(|e| e.kind() == "error"));
    assert_eq!(h.state(), State::Running, "状态尚未存储为失败态");
    h.release_terminal_store();
    assert!(wait_until(|| h.state() == State::Failed));
    assert!(h.poll_events().unwrap().is_empty(), "终态事件不重发");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 5.1 事件与进度 ──

#[test]
fn appended_carries_delta_and_total() {
    let dir = temp_dir("events-appended");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 3)).unwrap();
    wait_rows(&h, 3);
    h.feed(batch("b", 2)).unwrap();
    wait_rows(&h, 5);
    h.stop().unwrap();
    let events = h.poll_events().unwrap();
    let appended: Vec<_> = appended(&events);
    assert_eq!(appended, vec![(3, 3), (2, 5)]);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn events_no_appended_for_file_load() {
    let dir = temp_dir("events-file");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let events = h.poll_events().unwrap();
    assert!(!events.iter().any(|e| e.kind() == "appended"));
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn stage_transitions_follow_path() {
    let dir = temp_dir("events-stages");
    let (file_src, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    file_src.commit().unwrap();
    wait_state(&file_src, State::Loaded);
    assert_eq!(
        stages(&file_src.poll_events().unwrap()),
        ["Opening", "Indexing"]
    );
    file_src.close().unwrap();

    let proxy_file = text_file(&dir, "p.log", &["11-14 12:00:01.123  1  2 I T: p"]);
    let (proxy_src, _pipe) = proxy_plan(&dir, &proxy_file);
    proxy_src.commit().unwrap();
    wait_state(&proxy_src, State::Loaded);
    assert_eq!(
        stages(&proxy_src.poll_events().unwrap()),
        ["Opening", "Spooling", "Indexing"]
    );
    proxy_src.close().unwrap();

    let device = device_plan(&dir);
    device.commit().unwrap();
    assert!(device.poll_events().unwrap().is_empty(), "受理不发事件");
    device.feed(batch("s", 1)).unwrap();
    device.stop().unwrap();
    assert_eq!(stages(&device.poll_events().unwrap()), ["Draining"]);
    device.close().unwrap();

    drop(file_src);
    drop(proxy_src);
    drop(device);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn stage_hit_path_skips_indexing() {
    let dir = temp_dir("events-hit-path");
    let cache = dir.join("cache");
    let file = text_file(&dir, "h.log", &["11-14 12:00:01.123  1  2 I T: a"]);
    let req = file_request(
        &file,
        &dir,
        &cache,
        &unique_pipe("hitpath"),
        "",
        &[],
        500,
        "Auto",
    );
    let first = SourceHandle::plan(&req).unwrap();
    first.commit().unwrap();
    wait_state(&first, State::Loaded);
    wait_lcs(&cache);
    first.close().unwrap();
    drop(first);
    let second = SourceHandle::plan(&req).unwrap();
    second.commit().unwrap();
    wait_state(&second, State::Loaded);
    assert_eq!(stages(&second.poll_events().unwrap()), ["Opening"]);
    second.close().unwrap();
    drop(second);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn events_no_channel_change_after_accept() {
    let dir = temp_dir("events-channel");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.hold_loader();
    h.commit().unwrap();
    let channel = h.descriptor_json().unwrap()["channel"].clone();
    h.release_loader();
    wait_state(&h, State::Loaded);
    assert_eq!(h.descriptor_json().unwrap()["channel"], channel);
    for event in h.poll_events().unwrap() {
        assert!(
            event.to_json().get("channel").is_none(),
            "事件线格式不含渠道变化字段"
        );
    }
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn events_terminal_per_source_kind() {
    let dir = temp_dir("events-terminal");
    let (file_src, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    file_src.commit().unwrap();
    wait_state(&file_src, State::Loaded);
    let file_events = file_src.poll_events().unwrap();
    let file_terminals: Vec<_> = file_events
        .iter()
        .filter(|e| e.is_terminal())
        .map(|e| e.kind())
        .collect();
    assert_eq!(file_terminals, ["done"]);
    file_src.close().unwrap();

    let device = device_plan(&dir);
    device.commit().unwrap();
    device.feed(batch("t", 2)).unwrap();
    device.stop().unwrap();
    let device_events = device.poll_events().unwrap();
    let device_terminals: Vec<_> = device_events
        .iter()
        .filter(|e| e.is_terminal())
        .map(|e| e.kind())
        .collect();
    assert_eq!(device_terminals, ["stopped"]);
    device.close().unwrap();

    drop(file_src);
    drop(device);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn events_survive_delayed_poll() {
    let dir = temp_dir("events-delay");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    std::thread::sleep(Duration::from_millis(50));
    let events = h.poll_events().unwrap();
    assert!(events.iter().any(|e| e.kind() == "done"), "迟轮询不丢事件");
    assert!(h.poll_events().unwrap().is_empty());
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn events_no_event_on_commit_accept() {
    let dir = temp_dir("events-accept");
    let (file_src, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    file_src.hold_loader();
    file_src.commit().unwrap();
    assert_eq!(file_src.events_len(), 0, "文件源受理不发事件");
    file_src.release_loader();
    wait_state(&file_src, State::Loaded);
    file_src.close().unwrap();

    let device = device_plan(&dir);
    device.commit().unwrap();
    assert_eq!(device.events_len(), 0, "采集源受理不发事件");
    device.close().unwrap();

    drop(file_src);
    drop(device);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn events_done_marks_completion() {
    let dir = temp_dir("events-done");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let events = h.poll_events().unwrap();
    assert_eq!(events.last().unwrap().kind(), "done");
    assert!(h.poll_events().unwrap().is_empty());
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn events_not_published_for_plan_failure() {
    let dir = temp_dir("events-plan-fail");
    let missing = dir.join("missing.log");
    let req = file_request(
        &missing,
        &dir,
        &dir.join("cache"),
        &unique_pipe("fail"),
        "",
        &[],
        500,
        "Auto",
    );
    let err = SourceHandle::plan(&req).err().unwrap();
    assert_eq!(err.code, crate::error::NOT_FOUND);
    assert_eq!(
        err.params.get("path").and_then(|v| v.as_str()),
        Some(missing.to_string_lossy().as_ref())
    );
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn events_no_stopped_when_close_aborts_drain() {
    let dir = temp_dir("events-no-stopped");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.set_slow_consume(true);
    for i in 0..30 {
        h.feed(batch(&format!("x{i}-"), 10)).unwrap();
    }
    let stop = stop_in_background(&h);
    assert!(wait_until(|| h.shared.progress.stage() == Stage::Draining));
    h.close().unwrap();
    assert_eq!(stop.join().unwrap(), CLOSED);
    assert_eq!(h.events_len(), 0);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}
// ── 4.3 源句柄与装载同源 ──

#[test]
fn source_handle_present_after_loaded() {
    let dir = temp_dir("handle-loaded");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    assert!(!h.has_source_handle(), "装载前无源句柄");
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert!(h.has_source_handle(), "Loaded 后保留源句柄");
    h.close().unwrap();
    assert!(!h.has_source_handle(), "关闭后释放源句柄");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn load_uses_single_source_handle() {
    let dir = temp_dir("handle-single");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    let before = super::open_count();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(
        super::open_count() - before,
        1,
        "身份采集、整份读取与页读取共用一次打开"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn load_source_replaced_during_load_still_consistent() {
    let dir = temp_dir("handle-replaced");
    let (h, file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.hold_loader();
    h.commit().unwrap();
    fs::write(
        &file,
        "11-14 12:00:02.001  1  2 I T: b\n\
11-14 12:00:02.002  1  2 I T: c\n\
11-14 12:00:02.003  1  2 I T: d\n",
    )
    .unwrap();
    h.release_loader();
    wait_state(&h, State::Loaded);
    assert_eq!(
        h.descriptor_json().unwrap()["rowCount"], 3,
        "装载与保留句柄对应同一份被替换后的内容"
    );
    assert!(h.has_source_handle());
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn load_source_open_failure_fails() {
    let dir = temp_dir("handle-open-fail");
    let (h, file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.hold_loader();
    h.commit().unwrap();
    fs::remove_file(&file).unwrap();
    h.release_loader();
    wait_state(&h, State::Failed);
    let events = h.poll_events().unwrap();
    assert!(
        events.iter().any(|e| matches!(e, Event::Error(err) if err.code == DIRECT_OPEN_FAILED)),
        "打开失败按装载失败上报"
    );
    assert!(!h.has_source_handle());
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn source_handle_released_before_temp_cleanup() {
    let dir = temp_dir("handle-cleanup");
    let spool = dir.join("spool");
    fs::create_dir_all(&spool).unwrap();
    let path = spool.join("x.log");
    fs::write(&path, b"x").unwrap();
    let marker = locks::claim(&spool).unwrap();

    let req = request::parse(&file_request(
        &path,
        &dir,
        &dir.join("cache"),
        &unique_pipe("cleanup"),
        "",
        &[],
        500,
        "Auto",
    ))
    .unwrap();
    let mut inner = super::new_inner(req);
    inner.spool_dir = Some(spool.clone());
    inner.spool_marker = Some(marker);
    let handle = std::sync::Arc::new(File::open(&path).unwrap());
    let weak = std::sync::Arc::downgrade(&handle);
    inner.source_file = Some(handle);

    super::cleanup_resources(&mut inner);
    assert!(weak.upgrade().is_none(), "先释放源句柄");
    assert!(!spool.exists(), "再删由句柄占用的临时产物");
    let _ = fs::remove_dir_all(&dir);
}

// ── 4.4 文本按偏移读取 ──

fn page_texts(buf: &[u8]) -> Vec<String> {
    assert_eq!(&buf[..4], b"LPAG");
    let rows = u32::from_le_bytes(buf[8..12].try_into().unwrap()) as usize;
    let text_bytes = u64::from_le_bytes(buf[28..36].try_into().unwrap()) as usize;
    let blob = &buf[buf.len() - text_bytes..];
    (0..rows)
        .map(|i| {
            let rec = HEADER_BYTES + i * ROW_RECORD_BYTES;
            let off = u64::from_le_bytes(buf[rec + 28..rec + 36].try_into().unwrap()) as usize;
            let len = u32::from_le_bytes(buf[rec + 36..rec + 40].try_into().unwrap()) as usize;
            String::from_utf8(blob[off..off + len].to_vec()).unwrap()
        })
        .collect()
}

/// 页行崩溃位：返回每行的崩溃类型（`None` 表示非崩溃行）。
fn page_crash_kinds(buf: &[u8]) -> Vec<Option<u8>> {
    assert_eq!(&buf[..4], b"LPAG");
    let rows = u32::from_le_bytes(buf[8..12].try_into().unwrap()) as usize;
    (0..rows)
        .map(|i| {
            let rec = HEADER_BYTES + i * ROW_RECORD_BYTES;
            let crash = buf[rec + 5] & 0x1 != 0;
            crash.then(|| buf[rec + 6])
        })
        .collect()
}

const PAGE_LINES: [&str; 3] = [
    "11-14 12:00:01.123  1  2 I T: a",
    "11-14 12:00:02.123  3  4 D U: b",
    "11-14 12:00:03.123  5  6 E V: c",
];

#[test]
fn page_text_matches_source_bytes() {
    let dir = temp_dir("page-text");
    let (h, _file) = local_plan(&dir, &PAGE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(page_texts(&h.read_page(0, 100).unwrap()), PAGE_LINES);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

const UTF16_PAGE_LINES: [&str; 2] = [
    "11-14 12:00:01.123  1  2 I 中文: 第一行",
    "11-14 12:00:01.124  1  2 I 中文: 第二行",
];

#[test]
fn utf16_source_lines_readable_in_page() {
    let dir = temp_dir("utf16-page");
    let file = utf16_file(&dir, "u.log", &UTF16_PAGE_LINES);
    let h = open_with(&dir, &file, None, "utf16-page");
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(page_texts(&h.page(0, 10).unwrap()), UTF16_PAGE_LINES);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn utf16_adjacent_lines_do_not_bleed() {
    let dir = temp_dir("utf16-lines");
    let file = utf16_file(&dir, "u.log", &UTF16_PAGE_LINES);
    let h = open_with(&dir, &file, None, "utf16-lines");
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let texts = page_texts(&h.page(0, 10).unwrap());
    assert_eq!(texts, UTF16_PAGE_LINES);
    for text in &texts {
        assert!(!text.contains('\u{FFFD}'), "UTF-16 行首/行尾不得出现替换字符：{text:?}");
        assert!(!text.ends_with('\r'), "行尾不得残留回车：{text:?}");
    }
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn utf16_bom_removed_at_first_line() {
    let dir = temp_dir("utf16-bom-page");
    let file = utf16_file(&dir, "u.log", &UTF16_PAGE_LINES);
    let h = open_with(&dir, &file, None, "utf16-bom-page");
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let first = page_texts(&h.page(0, 1).unwrap()).remove(0);
    assert_eq!(first, UTF16_PAGE_LINES[0]);
    assert!(!first.starts_with('\u{FEFF}'), "BOM 不得进入首行原文");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn utf16_page_text_has_no_trailing_cr() {
    let dir = temp_dir("utf16-crlf-page");
    let line = "11-14 12:00:01.123  1  2 I T: 第一行";
    let mut data = vec![0xFF, 0xFE];
    for unit in line.encode_utf16() {
        data.extend_from_slice(&unit.to_le_bytes());
    }
    data.extend_from_slice(&[0x0D, 0x00, 0x0A, 0x00]);
    let file = dir.join("u.log");
    fs::write(&file, data).unwrap();
    let h = open_with(&dir, &file, None, "utf16-crlf-page");
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let texts = page_texts(&h.page(0, 10).unwrap());
    assert_eq!(texts, vec![line]);
    assert!(texts.iter().all(|t| !t.ends_with('\r')), "CRLF 的回车不得残留");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn utf16_source_chinese_substr_matches() {
    let dir = temp_dir("utf16-substr");
    let file = utf16_file(&dir, "u.log", &UTF16_PAGE_LINES);
    let h = open_with(&dir, &file, None, "utf16-substr");
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let q = crate::query::open(&h, r#"{"msg":{"values":["第一行"]}}"#).unwrap();
    assert_eq!(q.row_count().unwrap(), 1);
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn page_text_truncated_source_errors() {
    let dir = temp_dir("page-truncated");
    let (h, file) = local_plan(&dir, &PAGE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    OpenOptions::new()
        .write(true)
        .open(&file)
        .unwrap()
        .set_len(0)
        .unwrap();
    let err = h.read_page(0, 100).unwrap_err();
    assert_eq!(err.code, IO_ERROR);
    assert_eq!(
        err.params.get("path").and_then(|v| v.as_str()),
        Some(file.to_string_lossy().as_ref())
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn page_partial_read_fails_whole_page() {
    let dir = temp_dir("page-partial");
    let (h, file) = local_plan(&dir, &PAGE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let total = fs::metadata(&file).unwrap().len();
    // 截掉最后一行尾部若干字节：前两行可读，末行不足 → 整页失败
    OpenOptions::new()
        .write(true)
        .open(&file)
        .unwrap()
        .set_len(total - 4)
        .unwrap();
    let err = h.read_page(0, 100).unwrap_err();
    assert_eq!(err.code, IO_ERROR, "不返回部分页");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn page_after_rename_reads_loaded_content() {
    let dir = temp_dir("page-rename");
    let (h, file) = local_plan(&dir, &PAGE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    fs::rename(&file, dir.join("a.rotated")).unwrap();
    fs::write(&file, b"11-14 12:00:09.999  9  9 W N: new file\n").unwrap();
    assert_eq!(page_texts(&h.read_page(0, 100).unwrap()), PAGE_LINES);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn page_after_longer_replacement_reads_loaded_content() {
    let dir = temp_dir("page-replaced");
    let (h, file) = local_plan(&dir, &PAGE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let longer = dir.join("longer.log");
    fs::write(
        &longer,
        "11-14 12:00:09.999  9  9 W N: replacement line one\n\
11-14 12:00:10.000  9  9 W N: replacement line two\n\
11-14 12:00:11.000  9  9 W N: replacement line three\n\
11-14 12:00:12.000  9  9 W N: replacement line four\n",
    )
    .unwrap();
    fs::remove_file(&file).unwrap();
    fs::rename(&longer, &file).unwrap();
    assert_eq!(page_texts(&h.read_page(0, 100).unwrap()), PAGE_LINES);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn page_after_cache_hit_matches_parse() {
    let dir = temp_dir("page-cache-hit");
    let cache = dir.join("cache");
    let file = text_file(&dir, "a.log", &PAGE_LINES);
    let req = file_request(
        &file,
        &dir,
        &cache,
        &unique_pipe("page-hit"),
        "",
        &[],
        500,
        "Auto",
    );
    let first = SourceHandle::plan(&req).unwrap();
    first.commit().unwrap();
    wait_state(&first, State::Loaded);
    let parsed = first.read_page(0, 100).unwrap();
    wait_lcs(&cache);
    first.close().unwrap();
    drop(first);

    let second = SourceHandle::plan(&req).unwrap();
    second.commit().unwrap();
    wait_state(&second, State::Loaded);
    assert_eq!(
        second.descriptor_json().unwrap()["loadMode"],
        "OneShot",
        "命中缓存"
    );
    assert_eq!(second.read_page(0, 100).unwrap(), parsed);
    second.close().unwrap();
    drop(second);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn page_after_progressive_load_matches() {
    let dir = temp_dir("page-progressive");
    let lines: Vec<String> = (0..30)
        .map(|i| format!("11-14 12:00:{:02}.123  1  2 I T: line {i}", i))
        .collect();
    let refs: Vec<&str> = lines.iter().map(String::as_str).collect();
    let file = text_file(&dir, "a.log", &refs);
    let cache_a = dir.join("cache-a");
    let cache_b = dir.join("cache-b");
    let req_a = file_request(
        &file,
        &dir,
        &cache_a,
        &unique_pipe("page-chunk"),
        "",
        &[],
        500,
        "Auto",
    );
    let chunked = SourceHandle::plan(&req_a).unwrap();
    chunked.set_chunk_sizes(7, 5);
    chunked.commit().unwrap();
    wait_state(&chunked, State::Loaded);
    assert!(chunked.segment_count() > 1, "确实分块");
    let chunked_page = chunked.read_page(0, 100).unwrap();

    let req_b = file_request(
        &file,
        &dir,
        &cache_b,
        &unique_pipe("page-whole"),
        "",
        &[],
        500,
        "Auto",
    );
    let whole = SourceHandle::plan(&req_b).unwrap();
    whole.commit().unwrap();
    wait_state(&whole, State::Loaded);
    assert_eq!(chunked_page, whole.read_page(0, 100).unwrap());

    chunked.close().unwrap();
    whole.close().unwrap();
    drop(chunked);
    drop(whole);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn page_spans_chunk_boundary() {
    let dir = temp_dir("page-boundary");
    let lines: Vec<String> = (0..30)
        .map(|i| format!("11-14 12:00:{:02}.123  1  2 I T: line {i}", i))
        .collect();
    let refs: Vec<&str> = lines.iter().map(String::as_str).collect();
    let (h, _file) = local_plan(&dir, &refs);
    h.set_chunk_sizes(7, 5);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert!(h.segment_count() > 1);
    let texts = page_texts(&h.read_page(0, 100).unwrap());
    assert_eq!(texts.len(), 30);
    assert_eq!(texts, refs);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 4.5 状态门禁与参数校验 ──

#[test]
fn row_count_rejected_before_loaded() {
    let dir = temp_dir("page-rowcount-gate");
    let (h, _file) = local_plan(&dir, &PAGE_LINES);
    h.hold_loader();
    h.commit().unwrap();
    assert_eq!(h.row_count().unwrap_err().code, INVALID_STATE);
    h.release_loader();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), PAGE_LINES.len() as u64);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn page_rejected_before_loaded() {
    let dir = temp_dir("page-gate");
    let (h, _file) = local_plan(&dir, &PAGE_LINES);
    h.hold_loader();
    h.commit().unwrap();
    assert_eq!(h.page(0, 1).unwrap_err().code, INVALID_STATE);
    h.release_loader();
    wait_state(&h, State::Loaded);
    assert_eq!(page_texts(&h.page(0, 1).unwrap()), vec![PAGE_LINES[0]]);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn page_closed_after_close() {
    let dir = temp_dir("page-closed");
    let (h, _file) = local_plan(&dir, &PAGE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    h.close().unwrap();
    assert_eq!(h.page(0, 1).unwrap_err().code, CLOSED);
    assert_eq!(h.row_count().unwrap_err().code, CLOSED);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn context_window_not_loaded_rejected() {
    let dir = temp_dir("ctx-gate");
    let (h, _file) = local_plan(&dir, &PAGE_LINES);
    h.hold_loader();
    h.commit().unwrap();
    assert_eq!(h.context_window(0, 1, 1).unwrap_err().code, INVALID_STATE);
    h.release_loader();
    wait_state(&h, State::Loaded);
    assert_eq!(
        page_texts(&h.context_window(0, 0, 0).unwrap()),
        vec![PAGE_LINES[0]]
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn context_window_capture_states_rejected() {
    let dir = temp_dir("ctx-capture");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 2)).unwrap();
    wait_rows(&h, 2);
    assert_eq!(
        h.context_window(0, 1, 1).unwrap_err().code,
        INVALID_STATE,
        "运行中采集源拒绝上下文窗口"
    );
    h.stop().unwrap();
    wait_state(&h, State::Stopped);
    assert_eq!(
        h.context_window(0, 1, 1).unwrap_err().code,
        INVALID_STATE,
        "已停止采集源拒绝上下文窗口"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn context_window_read_failure_no_partial() {
    let dir = temp_dir("ctx-partial");
    let (h, file) = local_plan(&dir, &PAGE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let total = fs::metadata(&file).unwrap().len();
    // 截掉末行尾部：前两行可读、末行不足 → 整次窗口失败，不返回部分行。
    OpenOptions::new()
        .write(true)
        .open(&file)
        .unwrap()
        .set_len(total - 4)
        .unwrap();
    let err = h.context_window(2, 2, 0).unwrap_err();
    assert_eq!(err.code, IO_ERROR);
    assert_eq!(h.state(), State::Loaded, "读失败不改状态");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_running_row_count_and_page() {
    let dir = temp_dir("capture-read");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let lines = batch("a", 5);
    h.feed(lines.clone()).unwrap();
    wait_rows(&h, 5);
    assert_eq!(h.row_count().unwrap(), 5);
    let texts = page_texts(&h.page(0, 5).unwrap());
    let expected: Vec<String> = lines
        .iter()
        .map(|l| String::from_utf8(l.clone()).unwrap())
        .collect();
    assert_eq!(texts, expected);
    assert_eq!(page_texts(&h.page(4, 2).unwrap()), expected[4..].to_vec());
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_row_count_matches_descriptor() {
    let dir = temp_dir("capture-desc");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("d", 3)).unwrap();
    wait_rows(&h, 3);
    assert_eq!(
        h.descriptor_json().unwrap()["rowCount"].as_u64(),
        Some(h.row_count().unwrap())
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_page_beyond_published_rows_is_empty() {
    let dir = temp_dir("capture-page-end");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("e", 3)).unwrap();
    wait_rows(&h, 3);
    assert!(page_texts(&h.page(3, 2).unwrap()).is_empty());
    assert!(page_texts(&h.page(99, 5).unwrap()).is_empty());
    assert_eq!(page_texts(&h.page(2, 5).unwrap()).len(), 1, "越界截短");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_history_rows_stable_after_more_batches() {
    let dir = temp_dir("capture-history");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("f", 4)).unwrap();
    wait_rows(&h, 4);
    let before = page_texts(&h.page(0, 4).unwrap());
    h.feed(batch("g", 3)).unwrap();
    wait_rows(&h, 7);
    assert_eq!(page_texts(&h.page(0, 4).unwrap()), before, "历史行不变");
    assert_eq!(page_texts(&h.page(0, 7).unwrap()).len(), 7);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_page_truncated_returns_io_error() {
    let dir = temp_dir("capture-truncated");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("t", 2)).unwrap();
    wait_rows(&h, 2);
    let path = PathBuf::from(h.descriptor_json().unwrap()["sourcePath"].as_str().unwrap());
    fs::OpenOptions::new()
        .write(true)
        .open(&path)
        .unwrap()
        .set_len(0)
        .unwrap();
    let err = h.page(0, 2).unwrap_err();
    assert_eq!(err.code, IO_ERROR);
    assert_eq!(
        err.params.get("path").and_then(|v| v.as_str()),
        Some(path.to_string_lossy().as_ref()),
        "读取错误携带采集文件路径"
    );
    assert_eq!(h.state(), State::Running, "读失败不改状态");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_page_after_rename_reads_bound_content() {
    let dir = temp_dir("capture-rename");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let lines = batch("r", 2);
    h.feed(lines.clone()).unwrap();
    wait_rows(&h, 2);
    let path = PathBuf::from(h.descriptor_json().unwrap()["sourcePath"].as_str().unwrap());
    let renamed = path.with_file_name("renamed.log");
    fs::rename(&path, &renamed).unwrap();
    let texts = page_texts(&h.page(0, 2).unwrap());
    let expected: Vec<String> = lines
        .iter()
        .map(|l| String::from_utf8(l.clone()).unwrap())
        .collect();
    assert_eq!(texts, expected, "改名后仍读绑定内容");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

fn crash_feed_lines() -> Vec<Vec<u8>> {
    vec![
        b"11-14 12:00:00.000  100  200 E R: FATAL EXCEPTION: main".to_vec(),
        b"11-14 12:00:00.001  100  200 E R: Process: com.example.app, PID: 100".to_vec(),
        b"11-14 12:00:00.002  100  200 E R: java.lang.RuntimeException: boom".to_vec(),
    ]
}

#[test]
fn capture_crash_summary_pending_then_ready() {
    let dir = temp_dir("capture-crash-pending");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let mut lines = crash_feed_lines();
    lines.truncate(2);
    h.feed(lines).unwrap();
    wait_rows(&h, 2);
    assert!(
        page_crash_kinds(&h.page(0, 2).unwrap()).iter().all(Option::is_none),
        "前瞻未齐无摘要"
    );
    h.feed(crash_feed_lines()[2..].to_vec()).unwrap();
    h.feed(vec![b"11-14 12:00:00.003  100  200 I R: after".to_vec()])
        .unwrap();
    wait_rows(&h, 4);
    let kinds = page_crash_kinds(&h.page(0, 4).unwrap());
    assert!(kinds[0].is_some(), "补足前瞻后带上摘要");
    assert!(kinds[1..].iter().all(Option::is_none));
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_crash_summary_finalized_on_stop() {
    let dir = temp_dir("capture-crash-stop");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(crash_feed_lines()).unwrap();
    wait_rows(&h, 3);
    assert!(
        page_crash_kinds(&h.page(0, 3).unwrap()).iter().all(Option::is_none),
        "停止前窗口未定稿"
    );
    h.stop().unwrap();
    let kinds = page_crash_kinds(&h.page(0, 3).unwrap());
    assert!(kinds[0].is_some(), "排空结束定稿末尾崩溃摘要");
    assert!(kinds[1..].iter().all(Option::is_none));
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_tombstone_block_single_summary() {
    let dir = temp_dir("capture-tombstone");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(vec![
        b"11-14 12:00:01.000  100  200 F DEBUG: *** *** *** *** *** *** *** *** *** *** *** *** *** *** *** ***".to_vec(),
        b"11-14 12:00:01.001  100  200 F DEBUG: Build fingerprint: 'x'".to_vec(),
        b"11-14 12:00:01.002  100  200 F DEBUG: signal 6 (SIGABRT), code -6".to_vec(),
        b"11-14 12:00:01.003  100  200 F DEBUG: tail".to_vec(),
    ])
    .unwrap();
    wait_rows(&h, 4);
    h.stop().unwrap();
    let kinds = page_crash_kinds(&h.page(0, 4).unwrap());
    assert_eq!(kinds[0], Some(crate::crash::KIND_TOMBSTONE));
    assert!(
        kinds[1..].iter().all(Option::is_none),
        "块内 signal 行不得携带摘要"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_stop_returns_final_rows_and_summary() {
    let dir = temp_dir("capture-stop-final");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(crash_feed_lines()).unwrap();
    wait_rows(&h, 3);
    h.stop().unwrap();
    assert_eq!(h.row_count().unwrap(), 3);
    assert_eq!(h.descriptor_json().unwrap()["rowCount"], 3);
    assert!(page_crash_kinds(&h.page(0, 3).unwrap())[0].is_some());
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_non_crash_rows_have_no_summary() {
    let dir = temp_dir("capture-nocrash");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("n", 3)).unwrap();
    wait_rows(&h, 3);
    assert!(page_crash_kinds(&h.page(0, 3).unwrap())
        .iter()
        .all(Option::is_none));
    h.stop().unwrap();
    assert!(page_crash_kinds(&h.page(0, 3).unwrap())
        .iter()
        .all(Option::is_none));
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_page_during_feed_returns_snapshot() {
    let dir = temp_dir("capture-during-feed");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.set_slow_consume(true);
    let lines = batch("s", 5);
    h.feed(lines.clone()).unwrap();
    wait_rows(&h, 5);
    let first = page_texts(&h.page(0, 5).unwrap());
    let expected: Vec<String> = lines
        .iter()
        .map(|l| String::from_utf8(l.clone()).unwrap())
        .collect();
    assert_eq!(first, expected);

    let ptr = &*h as *const SourceHandle as usize;
    let feeder = std::thread::spawn(move || {
        let handle = unsafe { &*(ptr as *const SourceHandle) };
        handle.feed(batch("u", 5)).unwrap();
    });
    for _ in 0..50 {
        assert_eq!(page_texts(&h.page(0, 5).unwrap()), expected, "历史页稳定");
    }
    feeder.join().unwrap();
    wait_rows(&h, 10);
    assert_eq!(page_texts(&h.page(0, 10).unwrap()).len(), 10);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_page_does_not_advance_progress() {
    let dir = temp_dir("capture-page-progress");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("p", 3)).unwrap();
    wait_rows(&h, 3);
    let before = h.progress_json().unwrap();
    let _ = h.page(0, 3).unwrap();
    let _ = h.page(1, 2).unwrap();
    let after = h.progress_json().unwrap();
    assert_eq!(before, after, "取页不推进进度");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_page_during_drain_visible() {
    let dir = temp_dir("capture-drain-page");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.set_slow_consume(true);
    for i in 0..20 {
        h.feed(batch(&format!("w{i}"), 5)).unwrap();
    }
    wait_rows(&h, 5);
    let stop = stop_in_background(&h);
    let mut seen_draining = false;
    while h.state() != State::Stopped {
        if h.state() == State::Stopping {
            seen_draining = true;
            let rows = h.row_count().unwrap();
            assert_eq!(
                page_texts(&h.page(0, rows as i64).unwrap()).len(),
                rows as usize
            );
        }
    }
    assert_eq!(stop.join().unwrap(), 0);
    assert!(seen_draining, "排空期间取页可见");
    assert_eq!(h.row_count().unwrap(), 100);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_page_poisoned_returns_20() {
    let dir = temp_dir("capture-page-poison");
    let h = device_plan(&dir);
    h.set_panic_in_consume(true);
    h.commit().unwrap();
    wait_state(&h, State::Poisoned);
    let err = h.page(0, 1).err().expect("取页被拒");
    assert_eq!(err.code, HANDLE_INVALID);
    assert_eq!(
        h.row_count().err().expect("行数被拒").code,
        HANDLE_INVALID
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_page_closed_returns_closed() {
    let dir = temp_dir("capture-page-closed");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("c", 2)).unwrap();
    wait_rows(&h, 2);
    h.close().unwrap();
    assert_eq!(h.page(0, 1).unwrap_err().code, CLOSED);
    assert_eq!(h.row_count().unwrap_err().code, CLOSED);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_query_rejected_marks_allowed() {
    let dir = temp_dir("capture-gates");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("g", 2)).unwrap();
    wait_rows(&h, 2);
    h.mark(0).unwrap();
    h.unmark(0).unwrap();
    let q = h.query_snapshot().err().expect("采集态不取整份装载快照");
    assert_eq!(q.code, INVALID_STATE);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_marks_empty_on_start() {
    let dir = temp_dir("capture-marks-start");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 3)).unwrap();
    wait_rows(&h, 3);
    assert_eq!(h.mark_count().unwrap(), 0, "采集启动集合为空");
    assert_eq!(h.next_mark(0).unwrap(), None);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_mark_bounds_use_published_rows() {
    let dir = temp_dir("capture-marks-bounds");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 3)).unwrap();
    wait_rows(&h, 3);
    h.mark(2).unwrap();
    assert_eq!(h.mark_count().unwrap(), 1);
    let err = h.mark(3).unwrap_err();
    assert_eq!(err.code, INVALID_ARG);
    assert_eq!(err.params["field"], "row");
    assert_eq!(h.mark_count().unwrap(), 1, "越界不改集合");
    h.unmark(2).unwrap();
    assert_eq!(h.mark_count().unwrap(), 0);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_mark_unpublished_row_rejected() {
    let dir = temp_dir("capture-marks-unpublished");
    let h = device_plan(&dir);
    h.commit().unwrap();
    assert_eq!(
        h.mark(0).unwrap_err().code,
        INVALID_ARG,
        "已发布行数为 0 时标记被拒"
    );
    h.feed(batch("a", 1)).unwrap();
    wait_rows(&h, 1);
    h.mark(0).unwrap();
    assert_eq!(h.mark_count().unwrap(), 1);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_mark_rows_stable_on_append() {
    let dir = temp_dir("capture-marks-stable");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 3)).unwrap();
    wait_rows(&h, 3);
    h.mark(1).unwrap();
    h.feed(batch("b", 3)).unwrap();
    wait_rows(&h, 6);
    assert_eq!(h.mark_count().unwrap(), 1, "追加不改已标记行号");
    let mut bits = [0u8; 2];
    assert_eq!(h.mark_bits(0, 2, &mut bits).unwrap(), 2);
    assert_eq!(bits, [0, 1]);
    assert_eq!(h.next_mark(0).unwrap(), Some(1));
    assert_eq!(h.prev_mark(6).unwrap(), Some(1));
    h.mark(5).unwrap();
    assert_eq!(h.mark_count().unwrap(), 2, "新发布行可标记");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_mark_bits_reflect_live() {
    let dir = temp_dir("capture-marks-live-bits");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 3)).unwrap();
    wait_rows(&h, 3);
    h.mark(1).unwrap();
    let mut bits = [0u8; 3];
    assert_eq!(h.mark_bits(0, 3, &mut bits).unwrap(), 3);
    assert_eq!(bits, [0, 1, 0], "批量读取反映实时标记位");
    let mut tail = [0u8; 2];
    assert_eq!(h.mark_bits(2, 2, &mut tail).unwrap(), 1, "按已发布行数截断");
    assert_eq!(tail[..1], [0]);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_page_marks_per_live_filter() {
    let dir = temp_dir("capture-marks-page");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 3)).unwrap();
    wait_rows(&h, 3);
    h.mark(1).unwrap();
    let page = h.page(0, 3).unwrap();
    for flags in page_flags(&page) {
        assert_eq!(flags & 0b10, 0, "采集查询页标记恒未标记");
    }
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_marks_dropped_on_reopen() {
    let dir = temp_dir("capture-marks-reopen");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 2)).unwrap();
    wait_rows(&h, 2);
    h.mark(0).unwrap();
    h.close().unwrap();
    drop(h);
    let h2 = device_plan(&dir);
    h2.commit().unwrap();
    h2.feed(batch("b", 2)).unwrap();
    wait_rows(&h2, 2);
    assert_eq!(h2.mark_count().unwrap(), 0, "重开不继承旧标记");
    h2.close().unwrap();
    drop(h2);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_marks_dropped_on_failure() {
    let dir = temp_dir("capture-marks-failed");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 2)).unwrap();
    wait_rows(&h, 2);
    h.mark(0).unwrap();
    h.set_fail_writes(true);
    h.feed(batch("b", 2)).unwrap();
    wait_state(&h, State::Failed);
    assert_eq!(
        h.mark_count().unwrap_err().code,
        INVALID_STATE,
        "失败后标记读面不可用"
    );
    h.close().unwrap();
    drop(h);
    let dir2 = temp_dir("capture-marks-after-failed");
    let h2 = device_plan(&dir2);
    h2.commit().unwrap();
    h2.feed(batch("c", 2)).unwrap();
    wait_rows(&h2, 2);
    assert_eq!(h2.mark_count().unwrap(), 0, "失败后新源集合为空");
    h2.close().unwrap();
    drop(h2);
    let _ = fs::remove_dir_all(&dir);
    let _ = fs::remove_dir_all(&dir2);
}

#[test]
fn capture_marks_retained_after_promote() {
    let dir = temp_dir("capture-marks-promote");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 3)).unwrap();
    wait_rows(&h, 3);
    h.mark(0).unwrap();
    h.mark(2).unwrap();
    h.stop().unwrap();
    h.promote().unwrap();
    assert_eq!(h.state(), State::Loaded);
    assert_eq!(h.mark_count().unwrap(), 2, "提升保留集合");
    assert!(!h.marks_writer_installed());
    let mut bits = [0u8; 3];
    assert_eq!(h.mark_bits(0, 3, &mut bits).unwrap(), 3);
    assert_eq!(bits, [1, 0, 1]);
    h.mark(1).unwrap();
    assert_eq!(h.mark_count().unwrap(), 3, "提升后新标记可用");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_second_open_busy() {
    let dir = temp_dir("live-busy");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("b", 2)).unwrap();
    wait_rows(&h, 2);
    let first = crate::query::open(&h, "{}").unwrap();
    let err = crate::query::open(&h, "{}")
        .err()
        .expect("已有活动采集查询应返回 BUSY");
    assert_eq!(err.code, BUSY);
    drop(first);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_reopen_after_free() {
    let dir = temp_dir("live-reopen");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("r", 2)).unwrap();
    wait_rows(&h, 2);
    let first = crate::query::open(&h, "{}").unwrap();
    drop(first);
    let second = crate::query::open(&h, "{}").expect("释放后应可重新开启");
    drop(second);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_filter_rejects_marked_only() {
    let dir = temp_dir("live-marked-only");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("m", 2)).unwrap();
    wait_rows(&h, 2);
    let err = crate::query::open(&h, r#"{"markedOnly":true}"#)
        .err()
        .expect("markedOnly:true 应被拒");
    assert_eq!(err.code, INVALID_ARG);
    assert_eq!(
        err.params.get("field").and_then(|value| value.as_str()),
        Some("markedOnly")
    );
    let ok = crate::query::open(&h, "{}").expect("拒绝不占用登记位");
    drop(ok);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_filter_marked_only_false_absent() {
    let dir = temp_dir("live-marked-only-false");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("f", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, r#"{"markedOnly":false}"#)
        .expect("markedOnly:false 视同未携带");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_kinds_accepted() {
    let dir = temp_dir("live-crash-kind");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("c", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, r#"{"crashKinds":[0]}"#)
        .expect("采集查询接受非空崩溃条件");
    assert_eq!(q.row_count().unwrap(), 0, "无崩溃行的内容不命中");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_kinds_empty_identity() {
    let dir = temp_dir("live-crash-kind-empty");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("e", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, r#"{"crashKinds":[]}"#)
        .expect("空集合视同未携带");
    assert_eq!(q.row_count().unwrap(), 2, "空集合为恒等视图");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_kinds_out_of_range_rejected() {
    let dir = temp_dir("live-crash-kind-range");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("r", 2)).unwrap();
    wait_rows(&h, 2);
    let err = crate::query::open(&h, r#"{"crashKinds":[4]}"#)
        .err()
        .expect("集合外取值应被拒");
    assert_eq!(err.code, INVALID_ARG);
    assert_eq!(
        err.params.get("field").and_then(|value| value.as_str()),
        Some("crashKinds")
    );
    let ok = crate::query::open(&h, "{}").expect("拒绝不占用登记位");
    drop(ok);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn time_range_filter_live_query_supported() {
    let dir = temp_dir("live-time-range");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(vec![
        stamped("11-14 12:00:01", "in"),
        stamped("11-14 12:00:02", "in"),
        stamped("11-14 12:00:05", "out"),
    ])
    .unwrap();
    wait_rows(&h, 3);
    let q = crate::query::open(
        &h,
        r#"{"timeRange":{"from":"11-14 12:00:01","to":"11-14 12:00:02"}}"#,
    )
    .expect("采集查询应支持时间区间条件");
    assert_eq!(q.row_count().unwrap(), 2, "回填只含闭区间内的行");
    assert_eq!(q.live_rows_for_test(), vec![0, 1]);
    drop(q);
    let ok = crate::query::open(&h, "{}").expect("释放后可重新开启");
    drop(ok);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_filter_time_range_applies_to_new_batches() {
    let dir = temp_dir("live-time-range-batches");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(vec![
        stamped("11-14 12:00:01", "first"),
        stamped("11-14 12:00:03", "second"),
    ])
    .unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(
        &h,
        r#"{"timeRange":{"from":"11-14 12:00:01","to":"11-14 12:00:02"}}"#,
    )
    .unwrap();
    assert_eq!(q.row_count().unwrap(), 1);
    h.feed(vec![
        stamped("11-14 12:00:01", "third"),
        stamped("11-14 12:00:09", "fourth"),
    ])
    .unwrap();
    wait_rows(&h, 4);
    assert_eq!(q.row_count().unwrap(), 2, "新批次按同一区间判定");
    assert_eq!(q.live_rows_for_test(), vec![0, 2]);
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_filter_time_range_with_message_combination() {
    let dir = temp_dir("live-time-range-msg");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(vec![
        stamped("11-14 12:00:01", "hit one"),
        stamped("11-14 12:00:05", "miss"),
        stamped("11-14 12:00:06", "hit two"),
        stamped("11-14 12:00:20", "hit three"),
    ])
    .unwrap();
    wait_rows(&h, 4);
    let q = crate::query::open(
        &h,
        r#"{"timeRange":{"from":"11-14 12:00:01","to":"11-14 12:00:09"},"msg":{"values":["hit"]}}"#,
    )
    .expect("时间区间与正文条件应可组合");
    assert_eq!(q.live_rows_for_test(), vec![0, 2], "两者必须同时满足");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_filter_time_range_invalid_rejected() {
    let dir = temp_dir("live-time-range-invalid");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("t", 2)).unwrap();
    wait_rows(&h, 2);
    let err = crate::query::open(&h, r#"{"timeRange":{"from":"13-14 12:00:00"}}"#)
        .err()
        .expect("月份越界应被拒");
    assert_eq!(err.code, INVALID_ARG);
    assert_eq!(
        err.params.get("field").and_then(|value| value.as_str()),
        Some("timeRange.from")
    );
    let err = crate::query::open(
        &h,
        r#"{"timeRange":{"from":"11-14 15:00:00","to":"11-14 14:00:00"}}"#,
    )
    .err()
    .expect("起止颠倒应被拒");
    assert_eq!(err.code, INVALID_ARG);
    assert_eq!(
        err.params.get("field").and_then(|value| value.as_str()),
        Some("timeRange")
    );
    let ok = crate::query::open(&h, "{}").expect("拒绝不占用登记位");
    drop(ok);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_filter_empty_crash_absent() {
    let dir = temp_dir("live-crash-kind-empty");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("e", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, r#"{"crashKinds":[]}"#)
        .expect("空集合视同未携带");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_filter_substr_limit_applies() {
    let dir = temp_dir("live-substr-limit");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("s", 2)).unwrap();
    wait_rows(&h, 2);
    let values: Vec<String> = (0..17).map(|i| format!("\"p{i}\"")).collect();
    let json = format!(r#"{{"msg":{{"values":[{}]}}}}"#, values.join(","));
    let err = crate::query::open(&h, &json)
        .err()
        .expect("超限子串应被拒");
    assert_eq!(err.code, SUBSTR_INVALID);
    assert_eq!(
        err.params.get("reason").and_then(|value| value.as_str()),
        Some("too_many")
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_filter_regex_invalid_applies() {
    let dir = temp_dir("live-regex-invalid");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("x", 2)).unwrap();
    wait_rows(&h, 2);
    let err = crate::query::open(&h, r#"{"msg":{"mode":"regex","values":["(abc"]}}"#)
        .err()
        .expect("非法正则应被拒");
    assert_eq!(err.code, REGEX_INVALID);
    assert_eq!(
        err.params.get("reason").and_then(|value| value.as_str()),
        Some("syntax")
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 采集查询开启回填 ──

#[test]
fn live_query_backfill_published_rows() {
    let dir = temp_dir("live-backfill-rows");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("b", 10)).unwrap();
    wait_rows(&h, 10);
    let q = crate::query::open(&h, r#"{"msg":{"values":["b1","b3","b7"],"op":"or"}}"#)
        .unwrap();
    assert_eq!(q.row_count().unwrap(), 3, "回填只含命中的已发布行");
    assert_eq!(q.live_rows_for_test(), vec![1, 3, 7], "回填结果按文档行号升序");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_backfill_identity() {
    let dir = temp_dir("live-backfill-identity");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("i", 10)).unwrap();
    wait_rows(&h, 10);
    let q = crate::query::open(&h, "{}").unwrap();
    assert_eq!(q.row_count().unwrap(), 10);
    assert_eq!(
        q.live_rows_for_test(),
        (0..10).collect::<Vec<u32>>(),
        "空条件回填全部记录行且顺序与文档一致"
    );
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_ignores_unpublished_rows() {
    let dir = temp_dir("live-unpublished");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 2)).unwrap();
    wait_rows(&h, 2);
    let consume = ConsumeHold::new(&h);
    h.feed(batch("z", 2)).unwrap();
    let q = crate::query::open(&h, "{}").unwrap();
    assert_eq!(q.row_count().unwrap(), 2, "未发布批次不参与回填");
    assert_eq!(q.live_rows_for_test(), vec![0, 1]);
    consume.0.release_consume();
    drop(consume);
    assert!(
        wait_until(|| q.row_count().unwrap() == 4),
        "发布后结果应追加到 4 行"
    );
    assert_eq!(
        q.live_rows_for_test(),
        vec![0, 1, 2, 3],
        "回填后新发布批次按文档顺序追加，不丢不重"
    );
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_invalid_filter_no_query() {
    let dir = temp_dir("live-invalid-filter");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("f", 2)).unwrap();
    wait_rows(&h, 2);
    let err = crate::query::open(&h, "not json")
        .err()
        .expect("非法条件应被拒");
    assert_eq!(err.code, INVALID_ARG);
    assert_eq!(
        err.params.get("field").and_then(|value| value.as_str()),
        Some("filter")
    );
    assert!(!h.live_query_registered(), "拒绝不占用登记位");
    let q = crate::query::open(&h, "{}").expect("拒绝后仍可正常开启");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_regex_invalid_no_query() {
    let dir = temp_dir("live-invalid-regex");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("x", 2)).unwrap();
    wait_rows(&h, 2);
    let err = crate::query::open(&h, r#"{"msg":{"mode":"regex","values":["(abc"]}}"#)
        .err()
        .expect("非法正则应被拒");
    assert_eq!(err.code, REGEX_INVALID);
    assert!(!h.live_query_registered(), "拒绝不占用登记位");
    assert_eq!(h.state(), State::Running, "源状态不变");
    let q = crate::query::open(&h, "{}").expect("拒绝后仍可正常开启");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_substr_invalid_no_query() {
    let dir = temp_dir("live-invalid-substr");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("s", 2)).unwrap();
    wait_rows(&h, 2);
    let values: Vec<String> = (0..17).map(|i| format!("\"p{i}\"")).collect();
    let json = format!(r#"{{"msg":{{"values":[{}]}}}}"#, values.join(","));
    let err = crate::query::open(&h, &json)
        .err()
        .expect("超限子串应被拒");
    assert_eq!(err.code, SUBSTR_INVALID);
    assert!(!h.live_query_registered(), "拒绝不占用登记位");
    assert_eq!(h.state(), State::Running, "源状态不变");
    let q = crate::query::open(&h, "{}").expect("拒绝后仍可正常开启");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_concurrent_open_single_winner() {
    let dir = temp_dir("live-concurrent-open");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("w", 2)).unwrap();
    wait_rows(&h, 2);
    h.hold_backfill();
    std::thread::scope(|s| {
        let first = s.spawn(|| crate::query::open(&h, "{}"));
        assert!(
            wait_until(|| h.backfill_started_count() > 0),
            "首个开启应进入初始化"
        );
        let second = s.spawn(|| crate::query::open(&h, r#"{"pids":{"values":[1]}}"#));
        std::thread::sleep(Duration::from_millis(20));
        h.release_backfill();
        let a = first.join().unwrap();
        let b = second.join().unwrap();
        let codes = [
            a.as_ref().map_or_else(|err| err.code, |_| 0),
            b.as_ref().map_or_else(|err| err.code, |_| 0),
        ];
        assert_eq!(codes.iter().filter(|&&code| code == 0).count(), 1, "并发开启只允许一个成功");
        assert_eq!(codes.iter().filter(|&&code| code == BUSY).count(), 1);
        drop(a);
        drop(b);
    });
    assert!(!h.live_query_registered(), "释放后登记位清空");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_backfill_blocks_consumer_without_loss() {
    let dir = temp_dir("live-backfill-block");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 2)).unwrap();
    wait_rows(&h, 2);
    h.hold_backfill();
    std::thread::scope(|s| {
        let opener = s.spawn(|| crate::query::open(&h, "{}"));
        assert!(
            wait_until(|| h.backfill_started_count() > 0),
            "开启应进入初始化"
        );
        h.feed(batch("m", 3)).unwrap();
        std::thread::sleep(Duration::from_millis(50));
        assert_eq!(
            h.shared.rows.load(Ordering::SeqCst),
            2,
            "回填期间消费者阻塞，不发布新批"
        );
        h.release_backfill();
        let q = opener.join().unwrap().unwrap();
        assert!(
            wait_until(|| q.row_count().unwrap() == 5),
            "回填完成后新批按序追加"
        );
        assert_eq!(
            q.live_rows_for_test(),
            vec![0, 1, 2, 3, 4],
            "回填期间推入的批次不丢失、不重复"
        );
        drop(q);
    });
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_open_close_race_returns_closed() {
    let dir = temp_dir("live-open-close-race");
    let h = device_plan(&dir);
    h.commit().unwrap();
    wait_state(&h, State::Running);
    h.hold_backfill();
    std::thread::scope(|s| {
        let opener = s.spawn(|| crate::query::open(&h, "{}"));
        assert!(
            wait_until(|| h.backfill_started_count() > 0),
            "开启应进入初始化"
        );
        h.close().unwrap();
        h.release_backfill();
        let err = opener.join().unwrap().err().expect("回填中关闭应失败");
        assert_eq!(err.code, CLOSED);
    });
    assert!(!h.live_query_registered(), "失败开启不留下登记");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 增量追加与过滤视图变更事件 ──

fn filter_events(events: &[Event]) -> Vec<(u64, u64, u64)> {
    events
        .iter()
        .filter_map(|event| match event {
            Event::FilterAppended {
                matched_rows,
                matched_total_rows,
                doc_total_rows,
            } => Some((*matched_rows, *matched_total_rows, *doc_total_rows)),
            _ => None,
        })
        .collect()
}

#[test]
fn live_query_appends_batch_hits() {
    let dir = temp_dir("live-append-hits");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, "{}").unwrap();
    assert_eq!(q.live_rows_for_test(), vec![0, 1]);
    h.feed(batch("b", 2)).unwrap();
    assert!(
        wait_until(|| q.row_count().unwrap() == 4),
        "新批命中应追加到结果集"
    );
    assert_eq!(
        q.live_rows_for_test(),
        vec![0, 1, 2, 3],
        "追加保持文档行号升序，已有结果不变"
    );
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_no_match_keeps_result() {
    let dir = temp_dir("live-no-match");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, r#"{"msg":{"values":["a0"]}}"#).unwrap();
    assert_eq!(q.live_rows_for_test(), vec![0]);
    let base = h.events_len();
    h.feed(batch("zz", 3)).unwrap();
    assert!(
        wait_until(|| h.events_len() >= base + 1),
        "新批应完成任务并发布增量事件"
    );
    assert_eq!(q.row_count().unwrap(), 1, "无命中批次不改变结果行数");
    assert_eq!(q.live_rows_for_test(), vec![0]);
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_stop_final_rows() {
    let dir = temp_dir("live-stop-final");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, "{}").unwrap();
    h.feed(batch("b", 3)).unwrap();
    h.stop().unwrap();
    wait_state(&h, State::Stopped);
    assert!(wait_until(|| q.row_count().unwrap() == 5), "排空完成后结果为终值");
    assert_eq!(q.live_rows_for_test(), vec![0, 1, 2, 3, 4]);
    std::thread::sleep(Duration::from_millis(20));
    assert_eq!(q.row_count().unwrap(), 5, "终值此后不再变化");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_write_failure_stops_appending() {
    let dir = temp_dir("live-write-failure");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, "{}").unwrap();
    h.set_fail_writes(true);
    h.feed(batch("z", 2)).unwrap();
    wait_state(&h, State::Failed);
    assert_eq!(q.live_rows_for_test(), vec![0, 1], "写失败批不追加");
    assert_eq!(q.row_count().unwrap_err().code, FAILED, "失败态读取返回失败");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_filter_event_fields() {
    let dir = temp_dir("live-filter-event-fields");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, r#"{"msg":{"values":["hit"]}}"#).unwrap();
    let _ = h.poll_events().unwrap();
    let base = h.events_len();
    h.feed(batch("hit", 3)).unwrap();
    assert!(
        wait_until(|| h.events_len() >= base + 2),
        "有命中批次应同时发布增量与过滤视图事件"
    );
    let events = h.poll_events().unwrap();
    assert_eq!(filter_events(&events), vec![(3, 3, 5)]);
    assert_eq!(appended(&events), vec![(3, 5)]);
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_filter_event_absent_without_matches() {
    let dir = temp_dir("live-filter-event-absent");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, r#"{"msg":{"values":["hit"]}}"#).unwrap();
    let _ = h.poll_events().unwrap();
    let base = h.events_len();
    h.feed(batch("zz", 2)).unwrap();
    assert!(wait_until(|| h.events_len() >= base + 1));
    let events = h.poll_events().unwrap();
    assert!(filter_events(&events).is_empty(), "无新增命中不发布事件");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_filter_event_no_content() {
    let dir = temp_dir("live-filter-event-content");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, r#"{"msg":{"values":["hit"]}}"#).unwrap();
    let _ = h.poll_events().unwrap();
    let base = h.events_len();
    h.feed(batch("hit", 2)).unwrap();
    assert!(wait_until(|| h.events_len() >= base + 2));
    let event = h
        .poll_events()
        .unwrap()
        .into_iter()
        .find(|event| matches!(event, Event::FilterAppended { .. }))
        .expect("应有过滤视图变更事件");
    let json = event.to_json();
    let object = json.as_object().unwrap();
    assert_eq!(object.len(), 4, "事件只含类型与三个计数");
    assert_eq!(json["type"], "filter_appended");
    assert_eq!(json["matchedRows"], 2);
    assert_eq!(json["matchedTotalRows"], 2);
    assert_eq!(json["docTotalRows"], 4);
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_filter_event_after_appended() {
    let dir = temp_dir("live-filter-event-order");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, r#"{"msg":{"values":["hit"]}}"#).unwrap();
    let _ = h.poll_events().unwrap();
    let base = h.events_len();
    h.feed(batch("hit", 2)).unwrap();
    assert!(wait_until(|| h.events_len() >= base + 2));
    let events = h.poll_events().unwrap();
    let appended_at = events
        .iter()
        .position(|event| matches!(event, Event::Appended { .. }))
        .expect("应有增量事件");
    let filter_at = events
        .iter()
        .position(|event| matches!(event, Event::FilterAppended { .. }))
        .expect("应有过滤视图变更事件");
    assert!(appended_at < filter_at, "增量事件先于过滤视图变更事件");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_filter_event_absent_on_backfill() {
    let dir = temp_dir("live-filter-event-backfill");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("hit", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, r#"{"msg":{"values":["hit"]}}"#).unwrap();
    assert_eq!(q.live_rows_for_test(), vec![0, 1]);
    let events = h.poll_events().unwrap();
    assert!(filter_events(&events).is_empty(), "开启回填不发布事件");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 采集查询读取面与生命周期 ──

fn page_doc_rows(buf: &[u8]) -> Vec<u32> {
    assert_eq!(&buf[..4], b"LPAG");
    let rows = u32::from_le_bytes(buf[8..12].try_into().unwrap()) as usize;
    (0..rows)
        .map(|i| {
            let at = HEADER_BYTES + i * ROW_RECORD_BYTES;
            u32::from_le_bytes(buf[at..at + 4].try_into().unwrap())
        })
        .collect()
}

fn page_flags(buf: &[u8]) -> Vec<u8> {
    let rows = u32::from_le_bytes(buf[8..12].try_into().unwrap()) as usize;
    (0..rows).map(|i| buf[HEADER_BYTES + i * ROW_RECORD_BYTES + 5]).collect()
}

#[test]
fn live_query_row_count_grows() {
    let dir = temp_dir("live-row-count-grows");
    let h = device_plan(&dir);
    h.commit().unwrap();
    wait_state(&h, State::Running);
    let q = crate::query::open(&h, "{}").unwrap();
    assert_eq!(q.row_count().unwrap(), 0, "开启时无已发布行");
    h.feed(batch("a", 3)).unwrap();
    assert!(wait_until(|| q.row_count().unwrap() == 3), "行数随发布增长");
    h.feed(batch("b", 2)).unwrap();
    assert!(wait_until(|| q.row_count().unwrap() == 5));
    assert_eq!(q.live_rows_for_test(), vec![0, 1, 2, 3, 4]);
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_page_forward() {
    let dir = temp_dir("live-page-forward");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("b", 10)).unwrap();
    wait_rows(&h, 10);
    let q = crate::query::open(&h, r#"{"msg":{"values":["b2","b5","b9"],"op":"or"}}"#)
        .unwrap();
    assert_eq!(page_doc_rows(&q.page(5, 2).unwrap()), vec![5, 9]);
    assert_eq!(page_doc_rows(&q.page(6, 1).unwrap()), vec![9]);
    assert_eq!(
        page_texts(&q.page(5, 1).unwrap()),
        vec!["11-14 12:00:01.123  1  2 I Tag: b5".to_string()]
    );
    assert!(page_doc_rows(&q.page(10, 2).unwrap()).is_empty());
    assert_eq!(
        page_doc_rows(&q.page(3, 1).unwrap()),
        vec![5],
        "落在两条结果之间取后一条"
    );
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_page_backward() {
    let dir = temp_dir("live-page-backward");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("b", 10)).unwrap();
    wait_rows(&h, 10);
    let q = crate::query::open(&h, r#"{"msg":{"values":["b2","b5","b9"],"op":"or"}}"#)
        .unwrap();
    assert_eq!(page_doc_rows(&q.page_backward(9, 2).unwrap()), vec![2, 5]);
    assert_eq!(page_doc_rows(&q.page_backward(5, 2).unwrap()), vec![2]);
    assert_eq!(page_doc_rows(&q.page_backward(3, 2).unwrap()), vec![2]);
    assert!(page_doc_rows(&q.page_backward(2, 2).unwrap()).is_empty());
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_resolve() {
    let dir = temp_dir("live-resolve");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("b", 10)).unwrap();
    wait_rows(&h, 10);
    let q = crate::query::open(&h, r#"{"msg":{"values":["b2","b5","b9"],"op":"or"}}"#)
        .unwrap();
    assert_eq!(q.resolve(5), Some(5), "命中返回自身");
    assert_eq!(q.resolve(3), Some(2), "取最近前一条");
    assert_eq!(q.resolve(4), Some(5), "取最近后一条");
    assert_eq!(q.resolve(6), Some(5), "取距离更近的前一条");
    assert_eq!(q.resolve(7), Some(5), "距离相等取前");
    assert_eq!(q.resolve(0), Some(2), "小于首条取首条");
    assert_eq!(q.resolve(99), Some(9), "大于末条取末条");
    assert_eq!(q.resolve(-1), Some(2), "负锚点取首条");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_page_marked_false() {
    let dir = temp_dir("live-page-marked");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("m", 3)).unwrap();
    wait_rows(&h, 3);
    let q = crate::query::open(&h, "{}").unwrap();
    let flags = page_flags(&q.page(0, 3).unwrap());
    assert_eq!(flags.len(), 3);
    assert!(flags.iter().all(|flags| flags & 0b10 == 0), "页内标记恒未标记");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_closed_returns_closed() {
    let dir = temp_dir("live-read-closed");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("c", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, "{}").unwrap();
    h.close().unwrap();
    assert_eq!(q.row_count().unwrap_err().code, CLOSED);
    assert_eq!(q.page(0, 1).unwrap_err().code, CLOSED);
    assert_eq!(q.page_backward(2, 1).unwrap_err().code, CLOSED);
    drop(q);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_failed_returns_failed() {
    let dir = temp_dir("live-read-failed");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("f", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, "{}").unwrap();
    h.set_fail_writes(true);
    h.feed(batch("z", 1)).unwrap();
    wait_state(&h, State::Failed);
    assert_eq!(q.row_count().unwrap_err().code, FAILED);
    assert_eq!(q.page(0, 1).unwrap_err().code, FAILED);
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_poisoned_returns_20() {
    let dir = temp_dir("live-read-poison");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("p", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, "{}").unwrap();
    h.set_state(State::Poisoned);
    assert_eq!(q.row_count().unwrap_err().code, HANDLE_INVALID);
    assert_eq!(q.page(0, 1).unwrap_err().code, HANDLE_INVALID);
    h.set_state(State::Running);
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_read_close_race_returns_closed() {
    let dir = temp_dir("live-read-close-race");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("r", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, "{}").unwrap();
    h.hold_read();
    std::thread::scope(|s| {
        let reader = s.spawn(|| q.page(0, 1));
        assert!(
            wait_until(|| h.read_started_count() > 0),
            "读取应进入竞态复查点"
        );
        h.close().unwrap();
        h.release_read();
        let err = reader.join().unwrap().err().expect("关闭后读取应失败");
        assert_eq!(err.code, CLOSED, "不返回部分页");
    });
    drop(q);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_survives_promote() {
    let dir = temp_dir("live-promote");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("q", 4)).unwrap();
    wait_rows(&h, 4);
    let q = crate::query::open(&h, "{}").unwrap();
    let before = page_texts(&q.page(0, 4).unwrap());
    h.stop().unwrap();
    wait_state(&h, State::Stopped);
    h.promote().unwrap();
    assert_eq!(h.state(), State::Loaded);
    assert_eq!(q.row_count().unwrap(), 4, "提升后结果保持终值");
    assert_eq!(page_texts(&q.page(0, 4).unwrap()), before, "页内容仍可读取");
    std::thread::sleep(Duration::from_millis(20));
    assert_eq!(q.row_count().unwrap(), 4, "不再增长");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn query_crash_condition_hits() {
    let dir = temp_dir("query-crash-file");
    let (h, _file) = local_plan(
        &dir,
        &[
            "11-14 12:00:00.000  100  200 E R: FATAL EXCEPTION: main",
            "11-14 12:00:00.001  100  200 E R: Process: com.example.app, PID: 100",
            "11-14 12:00:00.002  100  200 E R: java.lang.RuntimeException: boom",
            "11-14 12:00:00.003  100  200 I R: after",
        ],
    );
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let q = crate::query::open(&h, r#"{"crashKinds":[0]}"#).unwrap();
    assert_eq!(q.row_count().unwrap(), 1);
    assert_eq!(page_crash_kinds(&q.page(0, 1).unwrap()), vec![Some(0)]);
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn query_crash_condition_after_promote() {
    let dir = temp_dir("query-crash-promote");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let mut lines = crash_feed_lines();
    lines.push(b"11-14 12:00:00.003  100  200 I R: after".to_vec());
    h.feed(lines).unwrap();
    wait_rows(&h, 4);
    h.stop().unwrap();
    wait_state(&h, State::Stopped);
    h.promote().unwrap();
    assert_eq!(h.state(), State::Loaded);
    let q = crate::query::open(&h, r#"{"crashKinds":[0]}"#).unwrap();
    assert_eq!(q.row_count().unwrap(), 1);
    assert_eq!(page_crash_kinds(&q.page(0, 1).unwrap()), vec![Some(0)]);
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_free_unregisters() {
    let dir = temp_dir("live-free-unregister");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("u", 2)).unwrap();
    wait_rows(&h, 2);
    let q = crate::query::open(&h, "{}").unwrap();
    assert!(h.live_query_registered());
    drop(q);
    assert!(!h.live_query_registered(), "释放查询注销登记");
    let again = crate::query::open(&h, "{}").expect("释放后可重新开启");
    drop(again);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_summary_finalized_after_stop() {
    let dir = temp_dir("live-crash-final");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(crash_feed_lines()).unwrap();
    wait_rows(&h, 3);
    let q = crate::query::open(&h, "{}").unwrap();
    assert!(
        page_crash_kinds(&q.page(0, 3).unwrap()).iter().all(Option::is_none),
        "停止前窗口未定稿"
    );
    h.stop().unwrap();
    wait_state(&h, State::Stopped);
    let query_kinds = page_crash_kinds(&q.page(0, 3).unwrap());
    let source_kinds = page_crash_kinds(&h.page(0, 3).unwrap());
    assert!(query_kinds[0].is_some(), "查询页同步定稿摘要");
    assert_eq!(query_kinds, source_kinds, "查询页与采集页崩溃摘要一致");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 采集期崩溃条件（延迟判定 + 定稿回补） ──

/// 一条崩溃头 + 2 行前瞻：窗口（头 + 3 行）未满足，处于待定。
fn crash_tail_batch() -> Vec<Vec<u8>> {
    crash_feed_lines()
}

/// 一条崩溃头 + 3 行前瞻：窗口满足，崩溃头已定稿。
fn crash_settled_batch() -> Vec<Vec<u8>> {
    let mut lines = crash_feed_lines();
    lines.push(b"11-14 12:00:00.003  100  200 I R: after".to_vec());
    lines
}

fn crash_json() -> &'static str {
    r#"{"crashKinds":[0]}"#
}

#[test]
fn scan_live_crash_prescreen_hits() {
    let dir = temp_dir("scan-live-crash-hits");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(crash_settled_batch()).unwrap();
    wait_rows(&h, 4);
    let q = crate::query::open(&h, crash_json()).unwrap();
    assert_eq!(q.live_rows_for_test(), vec![0], "崩溃表命中行进入结果集");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn scan_live_crash_prescreen_all_kinds_not_identity() {
    let dir = temp_dir("scan-live-crash-all-kinds");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let mut lines = crash_settled_batch();
    lines.extend(batch("plain", 2));
    h.feed(lines).unwrap();
    wait_rows(&h, 6);
    let q = crate::query::open(&h, r#"{"crashKinds":[0,1,2,3]}"#).unwrap();
    assert_eq!(
        q.live_rows_for_test(),
        vec![0],
        "全类别集合仍要求带崩溃摘要，不是恒等视图"
    );
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn scan_live_crash_prescreen_combines_with_level_and_msg() {
    let dir = temp_dir("scan-live-crash-combine");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(crash_settled_batch()).unwrap();
    wait_rows(&h, 4);
    let q = crate::query::open(
        &h,
        r#"{"crashKinds":[0],"levels":[5],"msg":{"values":["FATAL"]}}"#,
    )
    .unwrap();
    assert_eq!(q.live_rows_for_test(), vec![0], "崩溃条件与级别/正文同时满足");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_tail_deferred() {
    let dir = temp_dir("live-crash-tail-defer");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(crash_tail_batch()).unwrap();
    wait_rows(&h, 3);
    let q = crate::query::open(&h, crash_json()).unwrap();
    assert_eq!(q.row_count().unwrap(), 0, "尾部未定稿窗口不判定");
    assert!(q.live_rows_for_test().is_empty());
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_tail_advances_after_window() {
    let dir = temp_dir("live-crash-tail-advance");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let q = crate::query::open(&h, crash_json()).unwrap();
    h.feed(crash_tail_batch()).unwrap();
    wait_rows(&h, 3);
    assert!(q.live_rows_for_test().is_empty(), "窗口未满足不判定");
    h.feed(vec![b"11-14 12:00:00.003  100  200 I R: after".to_vec()])
        .unwrap();
    wait_rows(&h, 4);
    assert_eq!(q.live_rows_for_test(), vec![0], "窗口满足后补判追加");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_without_crash_kinds_has_no_delay() {
    let dir = temp_dir("live-no-crash-no-delay");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let q = crate::query::open(&h, "{}").unwrap();
    h.feed(crash_tail_batch()).unwrap();
    wait_rows(&h, 3);
    assert_eq!(q.live_rows_for_test(), vec![0, 1, 2], "无条件查询全量判定");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_backfill_truncates_tail() {
    let dir = temp_dir("live-crash-backfill-truncate");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(crash_tail_batch()).unwrap();
    wait_rows(&h, 3);
    let q = crate::query::open(&h, crash_json()).unwrap();
    assert_eq!(q.row_count().unwrap(), 0, "回填只判定已定稿前缀");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_backfill_finds_settled_crashes() {
    let dir = temp_dir("live-crash-backfill-settled");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(crash_settled_batch()).unwrap();
    wait_rows(&h, 4);
    let q = crate::query::open(&h, crash_json()).unwrap();
    assert_eq!(q.live_rows_for_test(), vec![0], "已定稿崩溃头参与回填");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_open_after_stop_full_backfill() {
    let dir = temp_dir("live-crash-open-after-stop");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(crash_tail_batch()).unwrap();
    wait_rows(&h, 3);
    h.stop().unwrap();
    wait_state(&h, State::Stopped);
    let q = crate::query::open(&h, crash_json()).unwrap();
    assert_eq!(q.live_rows_for_test(), vec![0], "已定稿源回填全量判定");
    assert_eq!(q.row_count().unwrap(), 1);
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_open_after_finalize_race_full() {
    let dir = temp_dir("live-crash-finalize-race");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(crash_tail_batch()).unwrap();
    wait_rows(&h, 3);
    h.stop().unwrap();
    wait_state(&h, State::Stopped);
    assert!(
        h.shared.live.snapshot().finalized,
        "定稿标记随定稿快照原子发布"
    );
    let q = crate::query::open(&h, crash_json()).unwrap();
    assert_eq!(q.live_rows_for_test(), vec![0], "按快照定稿标记回填全量");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_tail_finalized_on_stop() {
    let dir = temp_dir("live-crash-final-on-stop");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let q = crate::query::open(&h, crash_json()).unwrap();
    h.feed(crash_tail_batch()).unwrap();
    wait_rows(&h, 3);
    assert!(q.live_rows_for_test().is_empty());
    h.stop().unwrap();
    wait_state(&h, State::Stopped);
    assert_eq!(q.live_rows_for_test(), vec![0], "停止定稿补判尾部");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_final_rows_terminal() {
    let dir = temp_dir("live-crash-final-terminal");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let q = crate::query::open(&h, crash_json()).unwrap();
    h.feed(crash_tail_batch()).unwrap();
    wait_rows(&h, 3);
    h.stop().unwrap();
    wait_state(&h, State::Stopped);
    let first = q.row_count().unwrap();
    let second = q.row_count().unwrap();
    assert_eq!(first, 1, "停止后结果为终值");
    assert_eq!(first, second, "终值不再变化");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_finalize_no_duplicates() {
    let dir = temp_dir("live-crash-final-no-dup");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(crash_settled_batch()).unwrap();
    wait_rows(&h, 4);
    let q = crate::query::open(&h, crash_json()).unwrap();
    assert_eq!(q.live_rows_for_test(), vec![0], "批量判定命中");
    h.stop().unwrap();
    wait_state(&h, State::Stopped);
    assert_eq!(q.live_rows_for_test(), vec![0], "定稿补判不重复");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_write_failure_no_finalize() {
    let dir = temp_dir("live-crash-write-failure");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let q = crate::query::open(&h, crash_json()).unwrap();
    h.feed(crash_tail_batch()).unwrap();
    wait_rows(&h, 3);
    h.set_fail_writes(true);
    h.feed(batch("z", 1)).unwrap();
    wait_state(&h, State::Failed);
    assert!(q.live_rows_for_test().is_empty(), "写失败路径不定稿、不补判");
    assert_eq!(q.row_count().unwrap_err().code, FAILED);
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_closed_no_finalize() {
    let dir = temp_dir("live-crash-closed");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let q = crate::query::open(&h, crash_json()).unwrap();
    h.feed(crash_tail_batch()).unwrap();
    wait_rows(&h, 3);
    h.close().unwrap();
    assert!(q.live_rows_for_test().is_empty(), "关闭路径不定稿、不补判");
    assert_eq!(q.row_count().unwrap_err().code, CLOSED);
    drop(q);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_results_ascending_only_append() {
    let dir = temp_dir("live-crash-ascending");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let q = crate::query::open(&h, crash_json()).unwrap();
    h.feed(crash_settled_batch()).unwrap();
    wait_rows(&h, 4);
    assert_eq!(q.live_rows_for_test(), vec![0]);
    h.feed(crash_settled_batch()).unwrap();
    wait_rows(&h, 8);
    let rows = q.live_rows_for_test();
    assert_eq!(rows, vec![0, 4], "只追加、按文档行号升序");
    assert!(rows.windows(2).all(|w| w[0] < w[1]));
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_non_crash_tail_not_included() {
    let dir = temp_dir("live-crash-non-crash-tail");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let q = crate::query::open(&h, crash_json()).unwrap();
    h.feed(batch("n", 3)).unwrap();
    wait_rows(&h, 3);
    h.stop().unwrap();
    wait_state(&h, State::Stopped);
    assert!(q.live_rows_for_test().is_empty(), "非崩溃尾部行不因延迟被纳入");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_appended_event_counts_backfill() {
    let dir = temp_dir("live-crash-event-backfill");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let q = crate::query::open(&h, crash_json()).unwrap();
    let _ = h.poll_events().unwrap();
    let base = h.events_len();
    h.feed(crash_settled_batch()).unwrap();
    assert!(wait_until(|| h.events_len() >= base + 2), "补判命中应产生过滤事件");
    let events = h.poll_events().unwrap();
    assert_eq!(filter_events(&events), vec![(1, 1, 4)], "补判计入所在批次");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_no_event_when_tail_misses() {
    let dir = temp_dir("live-crash-event-tail-miss");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let q = crate::query::open(&h, r#"{"crashKinds":[1]}"#).unwrap();
    h.feed(crash_tail_batch()).unwrap();
    wait_rows(&h, 3);
    let _ = h.poll_events().unwrap();
    h.feed(vec![b"11-14 12:00:00.003  100  200 I R: after".to_vec()])
        .unwrap();
    wait_rows(&h, 4);
    let events = h.poll_events().unwrap();
    assert!(filter_events(&events).is_empty(), "补判未命中不产生事件");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_finalize_emits_event() {
    let dir = temp_dir("live-crash-event-finalize");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let q = crate::query::open(&h, crash_json()).unwrap();
    h.feed(crash_tail_batch()).unwrap();
    wait_rows(&h, 3);
    let _ = h.poll_events().unwrap();
    h.stop().unwrap();
    wait_state(&h, State::Stopped);
    let events = h.poll_events().unwrap();
    assert_eq!(
        filter_events(&events),
        vec![(1, 1, 3)],
        "停止定稿补判命中产生一条事件"
    );
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_no_event_when_finalize_misses() {
    let dir = temp_dir("live-crash-event-finalize-miss");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let q = crate::query::open(&h, crash_json()).unwrap();
    h.feed(batch("m", 3)).unwrap();
    wait_rows(&h, 3);
    let _ = h.poll_events().unwrap();
    h.stop().unwrap();
    wait_state(&h, State::Stopped);
    let events = h.poll_events().unwrap();
    assert!(filter_events(&events).is_empty(), "定稿补判未命中不产生事件");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_finalize_event_before_stopped() {
    let dir = temp_dir("live-crash-event-order");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let q = crate::query::open(&h, crash_json()).unwrap();
    h.feed(crash_tail_batch()).unwrap();
    wait_rows(&h, 3);
    let _ = h.poll_events().unwrap();
    h.stop().unwrap();
    wait_state(&h, State::Stopped);
    let events = h.poll_events().unwrap();
    let filter_at = events
        .iter()
        .position(|event| matches!(event, Event::FilterAppended { .. }))
        .expect("应有定稿补判事件");
    let stopped_at = events
        .iter()
        .position(|event| matches!(event, Event::Stopped))
        .expect("应有停止事件");
    assert!(filter_at < stopped_at, "定稿补判事件先于 stopped 事件");
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

const CRASH_FILE_LINES: [&str; 4] = [
    "11-14 12:00:00.000  100  200 E R: FATAL EXCEPTION: main",
    "11-14 12:00:00.001  100  200 E R: Process: com.example.app, PID: 100",
    "11-14 12:00:00.002  100  200 E R: java.lang.RuntimeException: boom",
    "11-14 12:00:00.003  100  200 I R: after",
];

fn crash_file_live(dir: &Path) -> Vec<u32> {
    let live_dir = dir.join("live");
    fs::create_dir_all(&live_dir).unwrap();
    let h = device_plan(&live_dir);
    h.commit().unwrap();
    let lines: Vec<Vec<u8>> = CRASH_FILE_LINES
        .iter()
        .map(|line| line.as_bytes().to_vec())
        .collect();
    h.feed(lines).unwrap();
    wait_rows(&h, 4);
    let q = crate::query::open(&h, crash_json()).unwrap();
    let rows = page_doc_rows(&q.page(0, 10).unwrap());
    drop(q);
    h.close().unwrap();
    drop(h);
    rows
}

fn crash_file_source(dir: &Path) -> Vec<u32> {
    let file_dir = dir.join("file");
    fs::create_dir_all(&file_dir).unwrap();
    let (h, _) = local_plan(&file_dir, &CRASH_FILE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let q = crate::query::open(&h, crash_json()).unwrap();
    let rows = page_doc_rows(&q.page(0, 10).unwrap());
    drop(q);
    h.close().unwrap();
    drop(h);
    rows
}

#[test]
fn live_query_crash_matches_file_query_same_rows() {
    let dir = temp_dir("live-crash-parity");
    let live_rows = crash_file_live(&dir);
    let file_rows = crash_file_source(&dir);
    assert_eq!(live_rows, file_rows, "采集与文件源崩溃命中一致");
    assert_eq!(live_rows, vec![0]);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_crash_matches_file_query_with_other_conditions() {
    let dir = temp_dir("live-crash-parity-combine");
    let json = r#"{"crashKinds":[0],"levels":[5],"msg":{"values":["FATAL"]}}"#;

    let live_dir = dir.join("live");
    fs::create_dir_all(&live_dir).unwrap();
    let lh = device_plan(&live_dir);
    lh.commit().unwrap();
    let lines: Vec<Vec<u8>> = CRASH_FILE_LINES
        .iter()
        .map(|line| line.as_bytes().to_vec())
        .collect();
    lh.feed(lines).unwrap();
    wait_rows(&lh, 4);
    let lq = crate::query::open(&lh, json).unwrap();
    let live_rows = page_doc_rows(&lq.page(0, 10).unwrap());
    drop(lq);
    lh.close().unwrap();
    drop(lh);

    let file_dir = dir.join("file");
    fs::create_dir_all(&file_dir).unwrap();
    let (fh, _) = local_plan(&file_dir, &CRASH_FILE_LINES);
    fh.commit().unwrap();
    wait_state(&fh, State::Loaded);
    let fq = crate::query::open(&fh, json).unwrap();
    let file_rows = page_doc_rows(&fq.page(0, 10).unwrap());
    drop(fq);
    fh.close().unwrap();
    drop(fh);

    assert_eq!(live_rows, file_rows, "组合条件下采集与文件源同口径");
    assert_eq!(live_rows, vec![0]);
    let _ = fs::remove_dir_all(&dir);
}

// ── 并发与探针 ──

#[test]
fn live_query_page_during_feed() {
    let dir = temp_dir("live-page-during-feed");
    let h = device_plan(&dir);
    h.commit().unwrap();
    wait_state(&h, State::Running);
    let q = crate::query::open(&h, "{}").unwrap();
    h.set_slow_consume(true);
    let mut last: i64 = -1;
    let mut seen = 0usize;
    std::thread::scope(|s| {
        let feeder = s.spawn(|| {
            for i in 0..4 {
                h.feed(batch(&format!("f{i}"), 50)).unwrap();
            }
        });
        loop {
            let buf = q.page(last + 1, 8).unwrap();
            let rows = page_doc_rows(&buf);
            let published = q.row_count().unwrap();
            if rows.is_empty() {
                if seen == 200 {
                    break;
                }
                continue;
            }
            assert!(rows.windows(2).all(|w| w[0] < w[1]), "页内升序");
            assert!(
                rows.iter().all(|&row| (row as u64) < published),
                "不含未发布行"
            );
            assert_eq!(rows[0] as i64, last + 1, "页起点接续上页末行 +1，无空洞");
            last = *rows.last().unwrap() as i64;
            seen += rows.len();
        }
        feeder.join().unwrap();
    });
    assert_eq!(seen, 200);
    assert_eq!(last, 199);
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn live_query_feed_not_blocked_by_reads() {
    let dir = temp_dir("live-feed-not-blocked");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("a", 1)).unwrap();
    wait_rows(&h, 1);
    let q = crate::query::open(&h, "{}").unwrap();
    h.hold_read();
    std::thread::scope(|s| {
        let reader = s.spawn(|| q.page(0, 1));
        assert!(
            wait_until(|| h.read_started_count() > 0),
            "读取应进入页装配"
        );
        h.feed(batch("b", 3)).unwrap();
        assert!(
            wait_until(|| h.shared.rows.load(Ordering::SeqCst) == 4),
            "读取期间推入不被阻塞"
        );
        h.release_read();
        let buf = reader.join().unwrap().expect("放行后读取成功");
        assert_eq!(page_doc_rows(&buf), vec![0]);
    });
    drop(q);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 采集提升为文件源 ──
#[test]
fn capture_promote_turns_into_file_source() {
    let dir = temp_dir("capture-promote");
    let h = device_plan(&dir);
    h.commit().unwrap();
    let lines = batch("p", 4);
    h.feed(lines.clone()).unwrap();
    wait_rows(&h, 4);
    h.stop().unwrap();
    let before_texts = page_texts(&h.page(0, 4).unwrap());
    let before_desc = h.descriptor_json().unwrap();
    assert!(h.query_snapshot().is_err(), "提升前查询仍拒");

    h.promote().unwrap();
    assert_eq!(h.state(), State::Loaded);
    assert_eq!(h.row_count().unwrap(), 4);
    assert_eq!(
        page_texts(&h.page(0, 4).unwrap()),
        before_texts,
        "提升不改变行内容"
    );
    let after_desc = h.descriptor_json().unwrap();
    assert_eq!(after_desc["route"], before_desc["route"], "路由字段不变");
    assert_eq!(
        after_desc["loadMode"], before_desc["loadMode"],
        "装载模式字段不变"
    );
    assert_eq!(after_desc["rowCount"].as_u64(), Some(4));
    assert!(h.query_snapshot().is_ok(), "提升后查询可用");
    assert_eq!(h.mark_count().unwrap(), 0, "标记集合初始为空");
    h.mark(1).unwrap();
    assert_eq!(h.mark_count().unwrap(), 1);
    h.unmark(1).unwrap();
    assert_eq!(h.mark_count().unwrap(), 0);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_promote_preserves_finalized_crash_summary() {
    let dir = temp_dir("capture-promote-crash");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(crash_feed_lines()).unwrap();
    wait_rows(&h, 3);
    h.stop().unwrap();
    let before = page_crash_kinds(&h.page(0, 3).unwrap());
    assert!(before[0].is_some(), "停止后末尾崩溃头已定稿");
    h.promote().unwrap();
    assert_eq!(
        page_crash_kinds(&h.page(0, 3).unwrap()),
        before,
        "提升复用已定稿崩溃摘要"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_promote_rejected_in_non_stopped_states() {
    let dir = temp_dir("capture-promote-reject");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("r", 2)).unwrap();
    wait_rows(&h, 2);
    assert_eq!(
        h.promote().unwrap_err().code,
        INVALID_STATE,
        "采集运行中拒"
    );
    h.stop().unwrap();
    h.promote().unwrap();
    assert_eq!(
        h.promote().unwrap_err().code,
        INVALID_STATE,
        "重复提升拒"
    );
    h.close().unwrap();
    assert_eq!(h.promote().unwrap_err().code, CLOSED, "关闭后拒");
    drop(h);

    let file = text_file(&dir, "f.log", &["11-14 12:00:01.123  1  2 I Tag: x"]);
    let req = file_request(&file, &dir, &dir, "logcore-promote-file", "", &[], 500, "Auto");
    let h2 = SourceHandle::plan(&req).unwrap();
    h2.commit().unwrap();
    wait_state(&h2, State::Loaded);
    assert_eq!(
        h2.promote().unwrap_err().code,
        INVALID_STATE,
        "文件源提升拒"
    );
    h2.close().unwrap();
    drop(h2);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_promote_after_write_failure_returns_failed() {
    let dir = temp_dir("capture-promote-failed");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.set_fail_writes(true);
    h.feed(batch("x", 2)).unwrap();
    wait_state(&h, State::Failed);
    assert_eq!(h.promote().unwrap_err().code, FAILED);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_promote_close_deletes_capture_file() {
    let dir = temp_dir("capture-promote-close");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("c", 2)).unwrap();
    wait_rows(&h, 2);
    h.stop().unwrap();
    let path = PathBuf::from(h.descriptor_json().unwrap()["sourcePath"].as_str().unwrap());
    h.promote().unwrap();
    assert!(path.exists(), "提升不删文件");
    h.close().unwrap();
    assert!(!path.exists(), "close 删除采集临时文件");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_promote_race_with_close_returns_closed() {
    let dir = temp_dir("capture-promote-race");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.set_slow_consume(true);
    h.feed(batch("z", 64)).unwrap();
    std::thread::scope(|s| {
        let closer = s.spawn(|| h.close().unwrap());
        let deadline = Instant::now() + Duration::from_secs(10);
        let mut closed_seen = false;
        while Instant::now() < deadline {
            match h.promote() {
                Err(e) if e.code == CLOSED => {
                    closed_seen = true;
                    break;
                }
                Err(e) if e.code == INVALID_STATE => std::thread::yield_now(),
                Ok(()) => panic!("关闭期间提升不得成功"),
                Err(e) => panic!("意外错误码 {}", e.code),
            }
        }
        closer.join().unwrap();
        assert!(
            closed_seen || h.state() == State::Closed,
            "关闭抢先时提升返回已关闭"
        );
    });
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 4.6 会话内标记 ──

#[test]
fn mark_requires_loaded() {
    let dir = temp_dir("mark-gate");
    let (h, _file) = local_plan(&dir, &PAGE_LINES);
    h.hold_loader();
    h.commit().unwrap();
    assert_eq!(h.mark(0).unwrap_err().code, INVALID_STATE);
    assert_eq!(h.mark_count().unwrap_err().code, INVALID_STATE);
    h.release_loader();
    wait_state(&h, State::Loaded);
    h.mark(0).unwrap();
    assert_eq!(h.mark_count().unwrap(), 1);
    h.unmark(0).unwrap();
    assert_eq!(h.mark_count().unwrap(), 0);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn mark_state_beats_arg_error() {
    let dir = temp_dir("mark-precedence");
    let (h, _file) = local_plan(&dir, &PAGE_LINES);
    h.hold_loader();
    h.commit().unwrap();
    let out_of_range = h.mark(u32::MAX).unwrap_err();
    assert_eq!(out_of_range.code, INVALID_STATE, "状态门禁先于行号校验");
    let bad_args = h.mark_bits(-1, -1, &mut []).unwrap_err();
    assert_eq!(bad_args.code, INVALID_STATE, "状态门禁先于参数校验");
    h.release_loader();
    wait_state(&h, State::Loaded);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn mark_ops_closed() {
    let dir = temp_dir("mark-closed");
    let (h, _file) = local_plan(&dir, &PAGE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    h.mark(0).unwrap();
    h.close().unwrap();
    assert_eq!(h.mark(0).unwrap_err().code, CLOSED);
    assert_eq!(h.unmark(0).unwrap_err().code, CLOSED);
    assert_eq!(h.clear_marks().unwrap_err().code, CLOSED);
    assert_eq!(h.mark_count().unwrap_err().code, CLOSED);
    assert_eq!(h.next_mark(-1).unwrap_err().code, CLOSED);
    assert_eq!(h.prev_mark(-1).unwrap_err().code, CLOSED);
    assert_eq!(h.mark_bits(0, 1, &mut [0u8; 1]).unwrap_err().code, CLOSED);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn mark_row_out_of_range() {
    let dir = temp_dir("mark-range");
    let (h, _file) = local_plan(&dir, &PAGE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let rows = PAGE_LINES.len() as u32;
    for row in [rows, rows + 10] {
        let mark = h.mark(row).unwrap_err();
        assert_eq!(mark.code, INVALID_ARG);
        assert_eq!(mark.params["field"], "row");
        let unmark = h.unmark(row).unwrap_err();
        assert_eq!(unmark.code, INVALID_ARG);
        assert_eq!(unmark.params["field"], "row");
    }
    assert_eq!(h.mark_count().unwrap(), 0, "越界行不改集合");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_isolated_per_source() {
    let dir_one = temp_dir("mark-iso-one");
    let dir_two = temp_dir("mark-iso-two");
    let (one, _file) = local_plan(&dir_one, &PAGE_LINES);
    let (two, _file_two) = local_plan(&dir_two, &PAGE_LINES);
    one.commit().unwrap();
    two.commit().unwrap();
    wait_state(&one, State::Loaded);
    wait_state(&two, State::Loaded);
    one.mark(1).unwrap();
    assert_eq!(one.mark_count().unwrap(), 1);
    assert_eq!(two.mark_count().unwrap(), 0, "不同源集合互不共享");
    assert_eq!(two.next_mark(-1).unwrap(), None);
    one.close().unwrap();
    two.close().unwrap();
    drop(one);
    drop(two);
    let _ = fs::remove_dir_all(&dir_one);
    let _ = fs::remove_dir_all(&dir_two);
}

#[test]
fn mark_bits_argument_errors() {
    let dir = temp_dir("mark-bits-args");
    let (h, _file) = local_plan(&dir, &PAGE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    h.mark(1).unwrap();
    h.mark(2).unwrap();

    let neg_start = h.mark_bits(-1, 1, &mut [0u8; 1]).unwrap_err();
    assert_eq!(neg_start.code, INVALID_ARG);
    assert_eq!(neg_start.params["field"], "start");

    let neg_count = h.mark_bits(0, -1, &mut [0u8; 1]).unwrap_err();
    assert_eq!(neg_count.code, INVALID_ARG);
    assert_eq!(neg_count.params["field"], "count");

    let over = crate::page::MAX_PAGE_ROWS as i64 + 1;
    let too_many = h.mark_bits(0, over, &mut [0u8; 1]).unwrap_err();
    assert_eq!(too_many.code, INVALID_ARG);
    assert_eq!(too_many.params["field"], "count");

    let short_cap = h.mark_bits(0, 3, &mut [0u8; 2]).unwrap_err();
    assert_eq!(short_cap.code, INVALID_ARG);
    assert_eq!(short_cap.params["field"], "cap");

    assert_eq!(h.mark_bits(0, 0, &mut []).unwrap(), 0, "count == 0 不读集合");
    assert_eq!(h.mark_bits(3, 2, &mut []).unwrap(), 0, "起点越界得 0");
    assert_eq!(h.mark_bits(i64::MAX, 1, &mut []).unwrap(), 0, "超 usize 起点得 0");

    let mut out = [7u8; 2];
    assert_eq!(h.mark_bits(1, 10, &mut out).unwrap(), 2, "尾段按剩余行截断");
    assert_eq!(out, [1, 1]);

    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

fn save_marks_fixture(h: &SourceHandle, file: &Path) {
    let cache = h.inner.lock().unwrap().cache.clone().expect("缓存目录");
    let display = file.to_string_lossy().to_string();
    let identity = Identity::capture(file).unwrap();
    let payload = h.inner.lock().unwrap().payload.clone().unwrap();
    let entry = marks_persist::Entry {
        row: 1,
        offs: payload.offs[1],
        len: payload.lens[1],
    };
    marks_persist::save(
        &cache.marks_path(&display),
        identity.size,
        identity.head_hash,
        payload.row_count() as u32,
        &[entry],
    )
    .unwrap();
}

fn reopen(dir: &Path, file: &Path) -> Box<SourceHandle> {
    let req = file_request(
        file,
        dir,
        &dir.join("cache"),
        &unique_pipe("restore"),
        "",
        &[],
        500,
        "Auto",
    );
    SourceHandle::plan(&req).unwrap()
}

const RESTORE_LINES: [&str; 4] = [
    "11-14 12:00:01.123  1  2 I T: a",
    "11-14 12:00:01.124  1  2 I T: b",
    "11-14 12:00:01.125  1  2 I T: c",
    "11-14 12:00:01.126  1  2 I T: d",
];

#[test]
fn marks_restored_by_done() {
    let dir = temp_dir("marks-restored-done");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    save_marks_fixture(&h, &file);
    h.close().unwrap();

    let h2 = reopen(&dir, &file);
    h2.commit().unwrap();
    wait_state(&h2, State::Loaded);
    assert_eq!(h2.mark_count().unwrap(), 1, "Loaded 可见时恢复必须已完成");
    assert_eq!(h2.next_mark(-1).unwrap(), Some(1));
    h2.close().unwrap();
    drop(h2);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_restored_on_cache_hit() {
    let dir = temp_dir("marks-restored-cache-hit");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    wait_lcs(&dir.join("cache"));
    save_marks_fixture(&h, &file);
    h.close().unwrap();

    let h2 = reopen(&dir, &file);
    h2.commit().unwrap();
    wait_state(&h2, State::Loaded);
    assert_eq!(h2.inner.lock().unwrap().descriptor.as_ref().unwrap().load_mode, crate::descriptor::LoadMode::OneShot);
    assert_eq!(h2.mark_count().unwrap(), 1);
    h2.close().unwrap();
    drop(h2);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_restored_after_full_parse() {
    let dir = temp_dir("marks-restored-full-parse");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    wait_lcs(&dir.join("cache"));
    save_marks_fixture(&h, &file);
    h.close().unwrap();
    for entry in fs::read_dir(dir.join("cache")).unwrap().flatten() {
        if entry.path().extension().and_then(|s| s.to_str()) == Some("lcs") {
            fs::remove_file(entry.path()).unwrap();
        }
    }

    let h2 = reopen(&dir, &file);
    h2.commit().unwrap();
    wait_state(&h2, State::Loaded);
    assert_eq!(h2.mark_count().unwrap(), 1);
    h2.close().unwrap();
    drop(h2);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_restore_after_encoding_axis_change_same_bytes() {
    let dir = temp_dir("marks-axis-change");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    save_marks_fixture(&h, &file);
    h.close().unwrap();
    drop(h);

    // 同一份原始字节、仅编码轴变化：行切分布局不变，标记按原字节坐标恢复。
    let h2 = open_with(&dir, &file, Some("Gbk"), "marks-axis-change");
    h2.commit().unwrap();
    wait_state(&h2, State::Loaded);
    assert_eq!(h2.descriptor_json().unwrap()["encoding"], "Gbk");
    assert_eq!(h2.mark_count().unwrap(), 1, "编码轴变化不得整体忽略标记");
    h2.close().unwrap();
    drop(h2);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_utf16_write_and_restore() {
    let dir = temp_dir("marks-utf16");
    let file = utf16_file(&dir, "u.log", &RESTORE_LINES);
    let h = open_with(&dir, &file, None, "marks-utf16");
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.descriptor_json().unwrap()["encoding"], "Utf16Le");
    save_marks_fixture(&h, &file);
    h.close().unwrap();
    drop(h);

    let h2 = open_with(&dir, &file, None, "marks-utf16-restore");
    h2.commit().unwrap();
    wait_state(&h2, State::Loaded);
    assert_eq!(h2.mark_count().unwrap(), 1, "UTF-16 标记按字节坐标写入并恢复");
    h2.close().unwrap();
    drop(h2);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_not_restored_after_reencode() {
    let dir = temp_dir("marks-utf16-reencode");
    let file = utf16_file(&dir, "u.log", &RESTORE_LINES);
    let h = open_with(&dir, &file, None, "marks-utf16-reencode");
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    save_marks_fixture(&h, &file);
    h.close().unwrap();
    drop(h);

    // 重新编码保存：字节与身份已变，旧标记不得恢复，也不报错。
    fs::write(&file, "11-14 12:00:09.000  1  2 I T: reencoded\n").unwrap();
    let h2 = open_with(&dir, &file, None, "marks-utf16-reencoded");
    h2.commit().unwrap();
    wait_state(&h2, State::Loaded);
    assert_eq!(h2.mark_count().unwrap(), 0);
    h2.close().unwrap();
    drop(h2);
    let _ = fs::remove_dir_all(&dir);
}

fn marks_path_of(h: &SourceHandle, file: &Path) -> PathBuf {
    let cache = h.inner.lock().unwrap().cache.clone().expect("缓存目录");
    cache.marks_path(&file.to_string_lossy())
}

fn marks_rows(path: &Path) -> Option<Vec<u32>> {
    marks_persist::load(path).map(|(_, entries)| entries.into_iter().map(|e| e.row).collect())
}

fn wait_marks_rows(path: &Path, rows: &[u32]) {
    assert!(
        wait_until(|| marks_rows(path).as_deref() == Some(rows)),
        "标记文件未出现期望行：{:?}",
        marks_rows(path)
    );
}

fn warning_count(events: &[Event]) -> usize {
    events
        .iter()
        .filter(|e| matches!(e, Event::Warning { .. }))
        .count()
}

fn close_in_background(h: &SourceHandle) -> std::thread::JoinHandle<bool> {
    let ptr = h as *const SourceHandle as usize;
    std::thread::spawn(move || unsafe { (&*(ptr as *const SourceHandle)).close().is_ok() })
}

#[test]
fn marks_persist_debounce_coalesces() {
    crate::source::set_marks_debounce_ms(120);
    let dir = temp_dir("marks-debounce");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let path = marks_path_of(&h, &file);
    h.mark(0).unwrap();
    h.mark(1).unwrap();
    h.mark(2).unwrap();
    wait_marks_rows(&path, &[0, 1, 2]);
    assert_eq!(marks_persist::writes_to(&path), 1, "窗口内合并为一次写");
    h.close().unwrap();
    drop(h);
    crate::source::set_marks_debounce_ms(500);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_persist_mark_triggers_write() {
    let dir = temp_dir("marks-trigger");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let path = marks_path_of(&h, &file);
    h.mark(2).unwrap();
    wait_marks_rows(&path, &[2]);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_persist_close_flushes() {
    let dir = temp_dir("marks-close-flush");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let path = marks_path_of(&h, &file);
    h.mark(1).unwrap();
    h.close().unwrap();
    assert_eq!(marks_rows(&path), Some(vec![1]), "关闭前同步补写");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_persist_clear_writes_empty() {
    let dir = temp_dir("marks-clear-empty");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let path = marks_path_of(&h, &file);
    h.mark(0).unwrap();
    wait_marks_rows(&path, &[0]);
    h.clear_marks().unwrap();
    wait_marks_rows(&path, &[]);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_persist_atomic_no_temp_left() {
    let dir = temp_dir("marks-atomic");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let path = marks_path_of(&h, &file);
    h.mark(3).unwrap();
    wait_marks_rows(&path, &[3]);
    h.close().unwrap();
    let leftovers: Vec<String> = fs::read_dir(path.parent().unwrap())
        .unwrap()
        .flatten()
        .map(|e| e.file_name().to_string_lossy().to_string())
        .filter(|n| n.contains(".tmp-"))
        .collect();
    assert!(leftovers.is_empty(), "残留临时文件：{leftovers:?}");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_persist_creates_cache_dir() {
    crate::source::set_flush_delay_ms(3000);
    let dir = temp_dir("marks-create-dir");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let cache = dir.join("cache");
    let path = marks_path_of(&h, &file);
    let _ = fs::remove_dir_all(&cache);
    assert!(!cache.exists());
    h.mark(0).unwrap();
    wait_marks_rows(&path, &[0]);
    assert!(cache.exists(), "写入前创建缓存目录");
    h.close().unwrap();
    drop(h);
    crate::source::set_flush_delay_ms(0);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_persist_unknown_version_overwritten() {
    let dir = temp_dir("marks-version-overwrite");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let path = marks_path_of(&h, &file);
    let mut bytes = marks_persist::encode(1, 2, 0, &[]);
    bytes[4..8].copy_from_slice(&2i32.to_le_bytes());
    fs::write(&path, &bytes).unwrap();
    h.mark(0).unwrap();
    wait_marks_rows(&path, &[0]);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_persist_failure_warns_once() {
    let dir = temp_dir("marks-warn-once");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let path = marks_path_of(&h, &file);
    fs::create_dir_all(&path).unwrap();
    h.mark(0).unwrap();
    let seen = std::sync::atomic::AtomicUsize::new(0);
    assert!(wait_until(|| {
        seen.fetch_add(warning_count(&h.poll_events().unwrap()), Ordering::SeqCst);
        seen.load(Ordering::SeqCst) >= 1
    }));
    h.mark(1).unwrap();
    assert!(wait_until(|| marks_persist::writes_to(&path) >= 2));
    std::thread::sleep(Duration::from_millis(200));
    assert_eq!(warning_count(&h.poll_events().unwrap()), 0, "同源只告警一次");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_persist_state_stays_loaded_after_failure() {
    let dir = temp_dir("marks-failure-state");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let path = marks_path_of(&h, &file);
    fs::create_dir_all(&path).unwrap();
    h.mark(0).unwrap();
    let seen = std::sync::atomic::AtomicUsize::new(0);
    assert!(wait_until(|| {
        seen.fetch_add(warning_count(&h.poll_events().unwrap()), Ordering::SeqCst);
        seen.load(Ordering::SeqCst) >= 1
    }));
    assert_eq!(h.state(), State::Loaded);
    assert_eq!(h.mark_count().unwrap(), 1);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_persist_close_keeps_file() {
    let dir = temp_dir("marks-close-keeps");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let path = marks_path_of(&h, &file);
    h.mark(0).unwrap();
    h.close().unwrap();
    assert!(path.is_file());
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_persist_close_failure_still_ok() {
    let dir = temp_dir("marks-close-fail");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let path = marks_path_of(&h, &file);
    fs::create_dir_all(&path).unwrap();
    h.mark(0).unwrap();
    assert!(h.close().is_ok(), "写入失败不影响关闭返回");
    assert!(path.is_dir(), "关闭不删除标记路径");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_persist_close_failure_no_warning() {
    let dir = temp_dir("marks-close-fail-warn");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let path = marks_path_of(&h, &file);
    let writer = h.inner.lock().unwrap().marks_writer.clone().unwrap();
    fs::create_dir_all(&path).unwrap();
    h.mark(0).unwrap();
    h.close().unwrap();
    assert!(!writer.warned.load(Ordering::SeqCst), "关闭时最后写入失败不告警");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

fn cancel_in_background(h: &SourceHandle) -> std::thread::JoinHandle<bool> {
    let ptr = h as *const SourceHandle as usize;
    std::thread::spawn(move || unsafe { (&*(ptr as *const SourceHandle)).cancel().is_ok() })
}

#[test]
fn marks_persist_cancel_stops_writer() {
    let dir = temp_dir("marks-cancel");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    let path = marks_path_of(&h, &file);
    h.hold_loader();
    h.commit().unwrap();
    let canceller = cancel_in_background(&h);
    h.release_loader();
    assert!(canceller.join().unwrap());
    assert!(!h.marks_writer_installed(), "取消后不得遗留写线程");
    assert!(!path.exists(), "取消不做最后一次写");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_persist_drop_stops_writer() {
    let dir = temp_dir("marks-drop");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let path = marks_path_of(&h, &file);
    h.mark(0).unwrap();
    drop(h);
    std::thread::sleep(Duration::from_millis(700));
    assert!(!path.exists(), "未关闭释放不做最后一次写");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_persist_close_during_load_stops_writer() {
    let dir = temp_dir("marks-close-load");
    let (h, _file) = local_plan(&dir, &RESTORE_LINES);
    h.hold_loader();
    h.commit().unwrap();
    let closer = close_in_background(&h);
    h.release_loader();
    assert!(closer.join().unwrap());
    assert!(!h.marks_writer_installed(), "关闭后不得遗留写线程");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_persist_last_writer_wins() {
    let dir = temp_dir("marks-last-wins");
    let (h1, file) = local_plan(&dir, &RESTORE_LINES);
    h1.commit().unwrap();
    wait_state(&h1, State::Loaded);
    let path = marks_path_of(&h1, &file);
    let h2 = reopen(&dir, &file);
    h2.commit().unwrap();
    wait_state(&h2, State::Loaded);
    h1.mark(0).unwrap();
    h2.mark(1).unwrap();
    h2.close().unwrap();
    h1.close().unwrap();
    assert_eq!(marks_rows(&path), Some(vec![0]), "后完成者整体覆盖，不合并");
    drop(h2);
    drop(h1);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_persist_no_cache_dir_no_file() {
    let dir = temp_dir("marks-no-cache");
    let (h, file) = local_plan(&dir, &RESTORE_LINES);
    {
        let mut g = h.inner.lock().unwrap();
        g.cache = None;
        g.cache_hit = None;
    }
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert!(!h.marks_writer_installed());
    h.mark(0).unwrap();
    h.close().unwrap();
    let files: Vec<String> = walk(&dir)
        .into_iter()
        .map(|p| p.to_string_lossy().to_string())
        .filter(|p| p.contains(".lcm"))
        .collect();
    assert!(files.is_empty(), "无缓存目录不写标记：{files:?}");

    let h2 = reopen(&dir, &file);
    h2.commit().unwrap();
    wait_state(&h2, State::Loaded);
    assert_eq!(h2.mark_count().unwrap(), 0);
    h2.close().unwrap();
    drop(h2);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

fn walk(dir: &Path) -> Vec<PathBuf> {
    let mut out = Vec::new();
    if let Ok(rd) = fs::read_dir(dir) {
        for entry in rd.flatten() {
            let path = entry.path();
            if path.is_dir() {
                out.extend(walk(&path));
            } else {
                out.push(path);
            }
        }
    }
    out
}

#[test]
fn proxy_source_no_marks_file() {
    let dir = temp_dir("marks-proxy");
    let file = text_file(&dir, "a.log", &RESTORE_LINES);
    let (h, _pipe) = proxy_plan(&dir, &file);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert!(!h.marks_writer_installed());
    h.mark(0).unwrap();
    h.close().unwrap();
    let files: Vec<String> = walk(&dir)
        .into_iter()
        .map(|p| p.to_string_lossy().to_string())
        .filter(|p| p.contains(".lcm"))
        .collect();
    assert!(files.is_empty(), "代理暂存不写标记：{files:?}");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn capture_marks_no_sidecar_written() {
    let dir = temp_dir("marks-capture");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("c", 2)).unwrap();
    wait_rows(&h, 2);
    h.mark(0).unwrap();
    assert!(!h.marks_writer_installed());
    h.close().unwrap();
    let files: Vec<String> = walk(&dir)
        .into_iter()
        .map(|p| p.to_string_lossy().to_string())
        .filter(|p| p.contains(".lcm"))
        .collect();
    assert!(files.is_empty(), "采集源不写标记：{files:?}");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn page_rejects_count_over_max() {
    let dir = temp_dir("page-count-max");
    let (h, _file) = local_plan(&dir, &PAGE_LINES);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let max = crate::page::MAX_PAGE_ROWS;
    let over = h.page(0, max as i64 + 1).unwrap_err();
    assert_eq!(over.code, INVALID_ARG);
    assert_eq!(over.params["field"], "count");
    let neg_start = h.page(-1, 1).unwrap_err();
    assert_eq!(neg_start.code, INVALID_ARG);
    assert_eq!(neg_start.params["field"], "start");
    let neg_count = h.page(0, -1).unwrap_err();
    assert_eq!(neg_count.code, INVALID_ARG);
    assert_eq!(neg_count.params["field"], "count");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 流式读取内核 ──

fn stream_sample(rows: usize) -> Vec<u8> {
    let mut data = Vec::new();
    for i in 0..rows {
        data.extend_from_slice(
            format!(
                "11-14 12:00:{:02}.123 {:>5} {:>5} I T{}: stream line {i}\n",
                i % 60,
                i % 7 + 1,
                i % 5 + 1,
                i % 3
            )
            .as_bytes(),
        );
    }
    data
}

fn stream_load_file(
    dir: &Path,
    data: &[u8],
    limit: u64,
    chunks: (usize, usize),
    progress: &crate::events::Progress,
) -> crate::error::CoreResult<(crate::sidecar::Payload, Vec<std::sync::Arc<crate::segment::Segment>>)>
{
    let path = dir.join("stream.log");
    fs::write(&path, data).unwrap();
    let file = File::open(&path).unwrap();
    super::stream_load(
        &file,
        &path.to_string_lossy(),
        limit,
        crate::encoding::Encoding::Utf8,
        chunks,
        progress,
        &|| false,
        &|| {},
        &|_| {},
    )
}

#[test]
fn stream_load_matches_whole_across_chunk_sizes() {
    let dir = temp_dir("stream-load-match");
    let data = stream_sample(300);
    let whole = crate::parse::parse_bytes(&data);
    for chunks in [
        (7usize, 5usize),
        (4096usize, 4096usize),
        (
            crate::segment::FIRST_CHUNK_BYTES,
            crate::segment::STEADY_CHUNK_BYTES,
        ),
    ] {
        let (payload, segments) = stream_load_file(
            &dir,
            &data,
            data.len() as u64,
            chunks,
            &crate::events::Progress::default(),
        )
        .unwrap();
        assert_eq!(payload, whole, "流式 ≡ 整份（chunks={chunks:?}）");
        assert_eq!(payload.row_count(), 300);
        let mut expect_start = 0usize;
        for s in &segments {
            assert_eq!(s.start_row, expect_start, "段起始行连续");
            expect_start += s.row_count();
        }
        assert_eq!(expect_start, whole.row_count());
    }
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn stream_load_stops_at_expected_size() {
    let dir = temp_dir("stream-load-limit");
    let data = stream_sample(200);
    let limit = (data.len() / 2) as u64;
    let (payload, _) = stream_load_file(
        &dir,
        &data,
        limit,
        (16, 16),
        &crate::events::Progress::default(),
    )
    .unwrap();
    let expected = crate::parse::parse_bytes(&data[..limit as usize]);
    assert_eq!(payload, expected, "只读到上限内");
    assert!(payload.row_count() > 0 && payload.row_count() < 200);
    let full = crate::parse::parse_bytes(&data);
    assert!(payload.row_count() < full.row_count());
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn stream_load_short_at_eof_is_error() {
    let dir = temp_dir("stream-load-short");
    let data = stream_sample(20);
    let err = match stream_load_file(
        &dir,
        &data,
        data.len() as u64 + 64,
        (16, 16),
        &crate::events::Progress::default(),
    ) {
        Ok(_) => panic!("文件短于上限应报读取错误"),
        Err(e) => e,
    };
    assert_eq!(err.code, IO_ERROR, "文件短于上限按读取错误上报");
    assert!(err.params.get("path").is_some(), "错误带路径");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn stream_load_empty_file_loads_zero_rows() {
    let dir = temp_dir("stream-load-empty");
    let (payload, segments) = stream_load_file(
        &dir,
        b"",
        0,
        (7, 5),
        &crate::events::Progress::default(),
    )
    .unwrap();
    assert_eq!(payload.row_count(), 0);
    assert!(segments.is_empty());
    let _ = fs::remove_dir_all(&dir);
}

// ── 3.3 代理装载等价 ──

#[test]
fn proxy_load_matches_direct_read() {
    let dir = temp_dir("proxy-match-direct");
    let lines: Vec<String> = (0..40)
        .map(|i| format!("11-14 12:00:{:02}.123  1  2 I T: proxy line {i}", i % 60))
        .collect();
    let refs: Vec<&str> = lines.iter().map(String::as_str).collect();
    let file = text_file(&dir, "pm.log", &refs);

    let (direct, _f) = local_plan(&dir, &refs);
    direct.commit().unwrap();
    wait_state(&direct, State::Loaded);

    let (proxied, _pipe) = proxy_plan(&dir, &file);
    proxied.commit().unwrap();
    wait_state(&proxied, State::Loaded);

    assert_eq!(proxied.row_count().unwrap(), direct.row_count().unwrap());
    assert_eq!(
        proxied.read_page(0, 100).unwrap(),
        direct.read_page(0, 100).unwrap(),
        "代理装载与直读结果一致"
    );
    assert_eq!(page_texts(&proxied.read_page(0, 100).unwrap()), refs);

    direct.close().unwrap();
    proxied.close().unwrap();
    drop(direct);
    drop(proxied);
    let _ = fs::remove_dir_all(&dir);
}

// ── 4 进度、取消与读错误 ──

fn write_stream_log(dir: &Path, name: &str, target: usize) -> (PathBuf, u64) {
    let mut data = String::with_capacity(target + 128);
    let mut i = 0usize;
    while data.len() < target {
        data.push_str(&format!(
            "11-14 12:00:{:02}.123  1  2 I T: big stream line {i} padding-padding-padding-padding\n",
            i % 60
        ));
        i += 1;
    }
    let path = dir.join(name);
    fs::write(&path, data.as_bytes()).unwrap();
    let size = data.len() as u64;
    (path, size)
}

#[test]
fn progress_advances_while_reading() {
    let dir = temp_dir("progress-stream");
    let (file, size) = write_stream_log(&dir, "p.log", 12 << 20);
    let req = file_request(
        &file,
        &dir,
        &dir.join("cache"),
        &unique_pipe("progress-stream"),
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    h.set_slow_parse(true);
    h.set_chunk_sizes(1 << 20, 1 << 20);
    h.commit().unwrap();

    let mut samples: Vec<u64> = Vec::new();
    let deadline = Instant::now() + Duration::from_secs(30);
    while h.state() == State::Committing {
        assert!(Instant::now() < deadline, "装载超时");
        let p = h.shared.progress.to_json();
        if p["stage"] == "Indexing" {
            assert_eq!(p["total"].as_u64(), Some(size), "总量恒为装载开始时的大小");
            samples.push(p["value"].as_u64().unwrap());
        }
        std::thread::sleep(Duration::from_millis(1));
    }
    assert_eq!(h.state(), State::Loaded);
    assert_eq!(h.shared.progress.value(), size, "结束时进度到总量");
    for w in samples.windows(2) {
        assert!(w[0] <= w[1], "进度不得倒退: {samples:?}");
    }
    assert!(
        samples.iter().any(|&v| v > 0 && v < size),
        "应观察到装入过程中的中间进度: {samples:?}"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn cancel_during_stream_read_closes_without_terminal_event() {
    let dir = temp_dir("cancel-stream");
    let (file, _size) = write_stream_log(&dir, "c.log", 16 << 20);
    let req = file_request(
        &file,
        &dir,
        &dir.join("cache"),
        &unique_pipe("cancel-stream"),
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    h.set_slow_parse(true);
    h.set_chunk_sizes(1 << 20, 1 << 20);
    h.commit().unwrap();
    assert!(wait_until(|| h.shared.progress.value() > 0), "装载应已开始推进");
    h.cancel().unwrap();
    assert_eq!(h.state(), State::Closed);
    assert!(wait_until(|| h.events_len() == 0), "取消不留下终态事件");
    assert_eq!(h.poll_events().unwrap_err().code, CLOSED);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn load_fails_when_source_shrinks_during_stream() {
    let dir = temp_dir("shrink-stream");
    let (file, _size) = write_stream_log(&dir, "s.log", 16 << 20);
    let req = file_request(
        &file,
        &dir,
        &dir.join("cache"),
        &unique_pipe("shrink-stream"),
        "",
        &[],
        500,
        "Auto",
    );
    let h = SourceHandle::plan(&req).unwrap();
    h.set_slow_parse(true);
    h.set_chunk_sizes(1 << 20, 1 << 20);
    h.commit().unwrap();
    assert!(wait_until(|| h.shared.progress.value() > 0), "装载应已开始推进");
    OpenOptions::new()
        .write(true)
        .open(&file)
        .unwrap()
        .set_len(0)
        .unwrap();

    wait_state(&h, State::Failed);
    let events = h.poll_events().unwrap();
    assert!(!events.iter().any(|e| e.kind() == "done"), "不得发完成事件");
    let err = events
        .iter()
        .find_map(|e| match e {
            Event::Error(e) => Some(e),
            _ => None,
        })
        .expect("应发读取错误事件");
    assert_eq!(err.code, IO_ERROR);
    assert_eq!(err.params["osError"], 0, "截断按 EOF 上报");
    assert_eq!(
        err.params["path"].as_str(),
        Some(file.to_string_lossy().as_ref()),
        "错误带显示路径"
    );
    let mut keys: Vec<&str> = err.params.keys().map(String::as_str).collect();
    keys.sort_unstable();
    assert_eq!(keys, ["osError", "path"], "错误参数与整份口径一致（不含偏移）");
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 4.5 后台线程 panic 隔离（C4）──

fn error_codes(events: &[Event]) -> Vec<i32> {
    events
        .iter()
        .filter_map(|e| match e {
            Event::Error(e) => Some(e.code),
            _ => None,
        })
        .collect()
}

fn poisoned_local(dir: &Path) -> Box<SourceHandle> {
    let (h, _file) = local_plan(dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.set_panic_in_loader(true);
    h.commit().unwrap();
    wait_state(&h, State::Poisoned);
    h
}

#[test]
fn panic_in_loader_poisons_and_reports_panic() {
    let dir = temp_dir("panic-loader");
    let h = poisoned_local(&dir);
    let events = h.poll_events().unwrap();
    assert_eq!(error_codes(&events), vec![PANIC], "作废只发一条 panic 终态");
    assert!(
        !events.iter().any(|e| e.kind() == "done"),
        "装载 panic 不得发完成事件"
    );
    assert_eq!(
        h.stop().err().expect("作废后停止被拒").code,
        HANDLE_INVALID
    );
    assert_eq!(h.state(), State::Poisoned, "被拒操作不改状态");
    h.close().unwrap();
    assert_eq!(h.state(), State::Closed);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn panic_in_consumer_poisons_and_stop_returns_handle_invalid() {
    let dir = temp_dir("panic-consume");
    let h = device_plan(&dir);
    h.set_panic_in_consume(true);
    h.commit().unwrap();
    wait_state(&h, State::Poisoned);
    assert_eq!(
        h.feed(vec![b"aa".to_vec()]).err().expect("推入被拒").code,
        HANDLE_INVALID
    );
    let err = h.stop().err().expect("停止返回作废码");
    assert_eq!(err.code, HANDLE_INVALID);
    let events = h.poll_events().unwrap();
    assert_eq!(error_codes(&events), vec![PANIC], "作废只发一条 panic 终态");
    assert!(
        !events.iter().any(|e| e.kind() == "stopped"),
        "作废后停止不得发 stopped"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn poisoned_handle_rejects_read_and_mutation_ops() {
    let dir = temp_dir("poison-reject");
    let h = poisoned_local(&dir);

    let mut bits = [0u8; 1];
    let rejected: [(&str, i32); 15] = [
        ("row_count", h.row_count().err().expect("行数被拒").code),
        ("page", h.page(0, 1).err().expect("取页被拒").code),
        ("open_query", h.query_snapshot().err().expect("查询被拒").code),
        (
            "descriptor",
            h.descriptor_json().err().expect("描述被拒").code,
        ),
        ("progress", h.progress_json().err().expect("进度被拒").code),
        ("mark", h.mark(0).err().expect("标记被拒").code),
        ("unmark", h.unmark(0).err().expect("取消标记被拒").code),
        (
            "clear_marks",
            h.clear_marks().err().expect("清空标记被拒").code,
        ),
        ("next_mark", h.next_mark(0).err().expect("下一标记被拒").code),
        ("prev_mark", h.prev_mark(0).err().expect("上一标记被拒").code),
        (
            "mark_count",
            h.mark_count().err().expect("标记数被拒").code,
        ),
        (
            "mark_bits",
            h.mark_bits(0, 1, &mut bits).err().expect("标记位图被拒").code,
        ),
        ("feed", h.feed(Vec::new()).err().expect("推入被拒").code),
        ("stop", h.stop().err().expect("停止被拒").code),
        ("cancel", h.cancel().err().expect("取消失败").code),
    ];
    for (op, code) in rejected {
        assert_eq!(code, HANDLE_INVALID, "{} 应返回作废码", op);
    }
    assert_eq!(
        h.commit().err().expect("重复 commit 被拒").code,
        HANDLE_INVALID
    );
    assert_eq!(h.state(), State::Poisoned, "被拒操作不改状态");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn poisoned_handle_allows_poll_and_close() {
    let dir = temp_dir("poison-poll-close");
    let h = poisoned_local(&dir);
    let events = h.poll_events().expect("作废句柄仍可轮询事件");
    assert_eq!(error_codes(&events), vec![PANIC]);
    h.close().expect("作废句柄仍可关闭");
    assert_eq!(h.state(), State::Closed);
    assert_eq!(
        h.poll_events().err().expect("关闭后轮询被拒").code,
        CLOSED
    );
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn close_on_poisoned_does_not_hang() {
    let dir = temp_dir("poison-close-hang");
    let h = device_plan(&dir);
    h.set_panic_in_consume(true);
    h.commit().unwrap();
    wait_state(&h, State::Poisoned);
    let started = Instant::now();
    h.close().unwrap();
    assert!(
        started.elapsed() < Duration::from_secs(5),
        "作废句柄关闭不得阻塞等待者"
    );
    assert_eq!(h.state(), State::Closed);
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn poison_emits_single_terminal_event() {
    let dir = temp_dir("poison-single-event");
    let h = device_plan(&dir);
    // 不启动线程：直接构造运行态，让两个线程同时竞争作废
    h.set_state(State::Running);
    let shared = Arc::clone(&h.shared);
    let winners: Vec<bool> = std::thread::scope(|s| {
        let a = s.spawn(|| poison_if_active(&shared));
        let b = s.spawn(|| poison_if_active(&shared));
        vec![a.join().unwrap(), b.join().unwrap()]
    });
    assert_eq!(
        winners.iter().filter(|&&won| won).count(),
        1,
        "作废发布权必须唯一"
    );
    assert_eq!(h.state(), State::Poisoned);
    let events = h.poll_events().unwrap();
    assert_eq!(error_codes(&events), vec![PANIC], "并发 panic 只发一条终态");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn sidecar_write_panic_keeps_handle_loaded() {
    let dir = temp_dir("panic-save");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.set_panic_in_pending_save(true);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    std::thread::sleep(Duration::from_millis(100));
    assert_eq!(h.state(), State::Loaded, "非关键写线程 panic 不作废句柄");
    assert_eq!(h.row_count().unwrap(), 1);
    assert!(h.page(0, 1).is_ok(), "读取面不受影响");
    h.mark(0).unwrap();
    assert_eq!(h.mark_count().unwrap(), 1);
    let events = h.poll_events().unwrap();
    assert!(
        !events.iter().any(|e| e.kind() == "error"),
        "非关键写线程 panic 不得发错误事件"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn marks_writer_panic_keeps_handle_loaded() {
    let dir = temp_dir("panic-marks-writer");
    let (h, _file) = local_plan(&dir, &["11-14 12:00:01.123  1  2 I T: a"]);
    h.set_panic_in_marks_writer(true);
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    std::thread::sleep(Duration::from_millis(50));
    assert_eq!(h.state(), State::Loaded, "标记写线程 panic 不作废句柄");
    h.mark(0).unwrap();
    assert_eq!(h.mark_count().unwrap(), 1);
    assert!(h.page(0, 1).is_ok());
    let events = h.poll_events().unwrap();
    assert!(
        !events.iter().any(|e| e.kind() == "error"),
        "标记写线程 panic 不得发错误事件"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── DLT 装载（dlt-log-format change：tasks 5.1–5.9 / 7.1 / 2.4）──

fn dlt_write(dir: &Path, name: &str, bytes: &[u8]) -> PathBuf {
    let path = dir.join(name);
    fs::write(&path, bytes).unwrap();
    path
}

fn dlt_request(file: &Path, dir: &Path, mode: &str) -> String {
    file_request(
        file,
        dir,
        &dir.join("cache"),
        &unique_pipe("dlt"),
        "",
        &[],
        500,
        mode,
    )
}

/// 三条记录：verbose STRG、verbose UINT、non-verbose。
fn dlt_one_record() -> Vec<u8> {
    gen::log_record(
        1_700_000_000,
        0,
        1,
        0,
        4,
        true,
        "TAPP",
        "TCTX",
        &gen::str_param("first", false),
        1,
    )
}

fn dlt_three_records() -> Vec<u8> {
    let mut b = Vec::new();
    b.extend(gen::log_record(
        1_700_000_000,
        0,
        1,
        0,
        4,
        true,
        "TAPP",
        "TCTX",
        &gen::str_param("first", false),
        1,
    ));
    b.extend(gen::log_record(
        1_700_000_000,
        500_000,
        2,
        0,
        5,
        true,
        "TAPP",
        "TCTX",
        &gen::uint_param(42, 32, false),
        1,
    ));
    b.extend(gen::nonverbose_record(1_700_000_001, 3, 4660, &[0xe8, 0x03]));
    b
}

fn assert_no_dlt_artifact(dir: &Path) {
    let left: Vec<String> = fs::read_dir(dir)
        .unwrap()
        .flatten()
        .map(|e| e.file_name().to_string_lossy().to_string())
        .filter(|n| n.starts_with("logcat_dlt_"))
        .collect();
    assert!(left.is_empty(), "解码产物与锁标记应删净：{left:?}");
}

#[test]
fn dlt_plan_commit_decode_full_flow() {
    let dir = temp_dir("dlt-full-flow");
    let bytes = dlt_three_records();
    let file = dlt_write(&dir, "sample.dlt", &bytes);
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    assert_eq!(h.plan_json()["route"], "LocalDecode");
    assert_eq!(h.plan_json()["format"], "Dlt");
    // plan 不写盘（规范「两段式获取流程」）
    assert!(
        !fs::read_dir(&dir).unwrap().flatten().any(|e| {
            e.file_name().to_string_lossy().starts_with("logcat_dlt_")
        }),
        "plan 阶段不得产生解码产物"
    );
    h.commit().unwrap();
    wait_state(&h, State::Loaded);

    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["channel"], "Local");
    assert_eq!(desc["format"], "Dlt");
    assert_eq!(desc["encoding"], "Utf8", "DLT 编码恒 Utf8");
    assert_eq!(desc["loadMode"], "Progressive", "恒分块渐进（不入缓存）");
    assert_eq!(desc["appendMode"], "ReloadOnly", "禁用自动重载");
    assert_eq!(desc["leaseKind"], "Ephemeral");
    assert_eq!(desc["timeSemantics"], "Original");
    assert!(desc["leaseId"].as_str().unwrap().starts_with("logcat_dlt_"));
    assert_eq!(desc["displayPath"], file.to_string_lossy().as_ref());
    let source_path = desc["sourcePath"].as_str().unwrap();
    assert!(
        source_path.contains("logcat_dlt_") && !source_path.contains("sample.dlt"),
        "源路径指向解码产物、不含源文件路径"
    );
    // 身份取源 .dlt 文件（受理骨架即给全）
    assert_eq!(desc["identity"]["size"].as_u64(), Some(bytes.len() as u64));
    assert_eq!(desc["warnings"].as_array().unwrap().len(), 0, "无损坏为空集合");
    // 列池为 DLT 12 列
    let cols: Vec<&str> = desc["columns"]
        .as_array()
        .unwrap()
        .iter()
        .map(|c| c["id"].as_str().unwrap())
        .collect();
    assert_eq!(
        cols,
        ["time", "timestamp", "ecu", "session", "mcnt", "noar", "type", "subtype", "apid", "ctid", "level", "message"]
    );

    assert_eq!(h.row_count().unwrap(), 3);
    let texts = page_texts(&h.page(0, 3).unwrap());
    assert_eq!(texts[0], "2023-11-14 22:13:20.000000 [ECU1] [-] [1] [1] [TAPP] [TCTX] [log] [info] first");
    assert_eq!(texts[1], "2023-11-14 22:13:20.500000 [ECU1] [-] [2] [1] [TAPP] [TCTX] [log] [debug] 42");
    assert_eq!(texts[2], "2023-11-14 22:13:21.000000 [ECU1] [-] [3] [0] [TAPP] [TCTX] [log] [info] [4660] e8 03");
    // 状态矩阵臂与文件源一致（2.4）：查询 / 标记可用
    h.mark(0).unwrap();
    assert_eq!(h.mark_count().unwrap(), 1);
    assert!(h.query_snapshot().is_ok(), "LocalDecode 源放行 OpenQuery");

    h.close().unwrap();
    drop(h);
    assert_no_dlt_artifact(&dir);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_first_record_failure_does_not_open() {
    let dir = temp_dir("dlt-first-fail");
    // 魔数命中但内容全为损坏记录（len=0）
    let mut bytes = vec![0x44u8, 0x4C, 0x54, 0x01];
    bytes.extend_from_slice(&[0x00u8; 32]);
    let file = dlt_write(&dir, "bad.dlt", &bytes);
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Failed);
    let events = h.poll_events().unwrap();
    let err = events
        .iter()
        .find_map(|e| match e {
            Event::Error(err) => Some(err),
            _ => None,
        })
        .expect("应有终态错误事件");
    assert_eq!(err.code, DLT_DECODE_FAILED);
    assert_eq!(err.params.get("offset").and_then(|v| v.as_u64()), Some(0));
    assert_eq!(h.row_count().unwrap_err().code, INVALID_STATE);
    h.close().unwrap();
    drop(h);
    assert_no_dlt_artifact(&dir);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_middle_corruption_counts_warnings() {
    let dir = temp_dir("dlt-corrupt-warn");
    // 完整记录边界之间插入一条损坏记录（len=0 → resync 到下一魔数）
    let corrupt = gen::corrupt_record(b"garbage");
    let mut full = dlt_one_record();
    full.extend_from_slice(&corrupt);
    full.extend_from_slice(&dlt_one_record());
    full.extend_from_slice(&dlt_one_record());
    let bytes = &full[..];
    let file = dlt_write(&dir, "corrupt.dlt", &full);
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 3, "损坏记录被跳过，其余正常产出");
    let desc = h.descriptor_json().unwrap();
    let warnings = desc["warnings"].as_array().unwrap();
    assert_eq!(warnings.len(), 2, "聚合损坏 + 细分码（dlt-decode-diagnostics）");
    assert_eq!(warnings[0]["code"], "DLT_RECORD_SKIPPED");
    assert_eq!(warnings[0]["count"], 1);
    assert_eq!(warnings[1]["code"], "DLT_SKIP_LEN_MIN");
    assert_eq!(warnings[1]["count"], 1);
    h.close().unwrap();
    drop(h);
    assert_no_dlt_artifact(&dir);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_empty_file_opens_empty_doc() {
    let dir = temp_dir("dlt-empty");
    let file = dlt_write(&dir, "empty.dlt", &[]);
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 0, "空文件打开为空文档");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_decode_not_cached() {
    let dir = temp_dir("dlt-no-cache");
    let file = dlt_write(&dir, "sample.dlt", &dlt_three_records());
    let req = dlt_request(&file, &dir, "Auto");
    for round in 1..=2 {
        let h = SourceHandle::plan(&req).unwrap();
        h.commit().unwrap();
        wait_state(&h, State::Loaded);
        let desc = h.descriptor_json().unwrap();
        assert_eq!(
            desc["loadMode"], "Progressive",
            "第 {round} 次打开：DLT 恒完整重解码"
        );
        assert_eq!(h.row_count().unwrap(), 3);
        h.close().unwrap();
        drop(h);
    }
    // 缓存目录无该源条目（本地解码源不产生缓存查找与条目）
    let cache = dir.join("cache");
    if cache.exists() {
        let entries: Vec<String> = fs::read_dir(&cache)
            .unwrap()
            .flatten()
            .map(|e| e.file_name().to_string_lossy().to_string())
            .collect();
        assert!(
            entries.iter().all(|n| !n.contains("dlt")),
            "缓存目录不得出现 DLT 条目：{entries:?}"
        );
    }
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_export_text_direct_read() {
    let dir = temp_dir("dlt-export-text");
    // dlt-viewer 2.31.0 导出形态（design D15 锁定）
    let lines = [
        "2 2026/10/13 08:00:02.000222 3.0000 2 TEST TAPP TCTX 1 log info non-verbose 0 [4660] e8 03 00 00 07",
        "3 2026/10/13 08:00:03.000333 4.0000 3 TEST TAPP TCTX 1 log error non-verbose 0 [22136] aa bb",
    ];
    let file = text_file(&dir, "export.txt", &lines);
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    // plan 阶段行首形态判出：路由本地直读、格式 Dlt、骨架期列声明即 DLT 列集
    assert_eq!(h.plan_json()["route"], "LocalDirect");
    assert_eq!(h.plan_json()["format"], "Dlt");
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["format"], "Dlt");
    assert_eq!(desc["sourcePath"], file.to_string_lossy().as_ref());
    let cols: Vec<&str> = desc["columns"]
        .as_array()
        .unwrap()
        .iter()
        .map(|c| c["id"].as_str().unwrap())
        .collect();
    assert_eq!(
        cols,
        ["time", "timestamp", "ecu", "session", "mcnt", "noar", "type", "subtype", "apid", "ctid", "level", "message"]
    );
    assert_eq!(h.row_count().unwrap(), 2);
    let texts = page_texts(&h.page(0, 2).unwrap());
    assert_eq!(texts[0], lines[0]);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_export_original_text_preserved() {
    // 导出文本直读：原文不改写，元数据按 token 回填
    let lines = [
        "2 2026/10/13 08:00:02.000222 3.0000 77 MGUL MON CPUS 42 log error verbose 1 CPU usage",
        "3 2026/10/13 08:00:03.000333 4.0000 78 TEST - - 0 log info verbose 0 idle",
    ];
    let data = lines.join("\n");
    let payload = crate::parse::parse_bytes(data.as_bytes());
    assert_eq!(payload.row_count(), 2);
    for (i, line) in lines.iter().enumerate() {
        let off = payload.offs[i].max(0) as usize;
        let len = payload.lens[i].max(0) as usize;
        assert_eq!(&data.as_bytes()[off..off + len], line.as_bytes(), "原文保持文件原值");
    }
    let dlt = payload.dlt.expect("导出形态应回填 DLT 元数据");
    assert_eq!(dlt.ecus[dlt.ecu_ids[0] as usize], "MGUL");
    assert_eq!(dlt.apids[dlt.apid_ids[0] as usize], "MON");
    assert_eq!(dlt.apid_ids[1], -1, "`-` 视为缺失");
    assert_eq!(dlt.mcnts, vec![77, 78]);
    assert_eq!(dlt.noars, vec![1, 0]);
    assert_eq!(dlt.sessions, vec![42, 0]);
    assert_eq!(dlt.has_session, vec![true, true], "导出形态会话字段恒有数值");
}

#[test]
fn dlt_decode_progress_total_is_source_size() {
    let dir = temp_dir("dlt-progress");
    let bytes = dlt_three_records();
    let file = dlt_write(&dir, "sample.dlt", &bytes);
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    // 阶段事件携带总量：解码阶段总量 = 源文件大小（不可得时为空）；阶段单调：解码 → 索引
    let events = h.poll_events().unwrap();
    let stage_events: Vec<(&str, Option<u64>)> = events
        .iter()
        .filter_map(|e| match e {
            Event::Stage { stage, total, .. } => Some((stage.wire(), *total)),
            _ => None,
        })
        .collect();
    let decode_pos = stage_events.iter().position(|(s, _)| *s == "Decoding").unwrap();
    let index_pos = stage_events.iter().position(|(s, _)| *s == "Indexing").unwrap();
    assert!(decode_pos < index_pos, "阶段序固定：解码先于索引（{stage_events:?}）");
    assert_eq!(
        stage_events[decode_pos].1,
        Some(bytes.len() as u64),
        "解码阶段总量 = 源文件大小"
    );
    h.close().unwrap();
    drop(h);
    assert_no_dlt_artifact(&dir);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_decode_cancel_removes_artifact() {
    let dir = temp_dir("dlt-cancel");
    let mut bytes = Vec::new();
    for i in 0..200u32 {
        bytes.extend(gen::nonverbose_record(i, (i % 255) as u8, i, &[0x00]));
    }
    let file = dlt_write(&dir, "sample.dlt", &bytes);
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    h.hold_loader();
    h.commit().unwrap();
    h.cancel().unwrap();
    // 取消后产物删除（规范「解码进度与取消」）
    assert!(wait_until(|| {
        !fs::read_dir(&dir).unwrap().flatten().any(|e| {
            e.file_name().to_string_lossy().starts_with("logcat_dlt_")
        })
    }));
    h.release_loader();
    h.close().unwrap();
    drop(h);
    assert_no_dlt_artifact(&dir);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn maintain_spares_held_dlt_artifact_and_cleans_orphans() {
    let dir = temp_dir("dlt-maintain");
    let artifact = dir.join("logcat_dlt_99");
    fs::write(&artifact, b"text").unwrap();
    let orphan = dir.join("logcat_dlt_100");
    fs::write(&orphan, b"text").unwrap();
    // 活动源持锁：本进程独占取得标记 → 维护必须跳过（7.1 core 侧单测）
    let held = locks::claim(&artifact).unwrap();
    // 孤儿无标记 → 无主删除
    let req = json!({
        "cacheDir": dir.join("cache").to_string_lossy(),
        "tempDir": dir.to_string_lossy(),
        "entryLimitBytes": 8_388_608,
        "dirLimitBytes": 134_217_728,
    })
    .to_string();
    crate::maintain::maintain(&req).unwrap();
    assert!(artifact.exists(), "标记被占用的解码产物 MUST 跳过");
    assert!(!orphan.exists(), "无主解码产物被维护删除");
    drop(held);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_proxy_spool_copy_decodes_locally() {
    // 显式开启模式：暂存副本判出 DLT → 按本地解码执行，不按非文本拒收（5.3）
    let dir = temp_dir("dlt-proxy");
    let file = dlt_write(&dir, "sample.dlt", &dlt_three_records());
    let pipe = unique_pipe("dlt-proxy");
    let req = file_request(&file, &dir, &dir.join("cache"), &pipe, "", &[], 5000, "On");
    let _server = TestProxyServer::start(&pipe);
    let h = match SourceHandle::plan(&req) {
        Ok(h) => h,
        Err(e) => panic!("显式开启模式 plan 应成功拉起代理：{e:?}"),
    };
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["format"], "Dlt");
    assert_eq!(h.row_count().unwrap(), 3, "暂存副本按本地解码");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

/// 8.1 合成大样本解码探针（ignored 单跑，不设阈值）：20 万条 verbose STRG，
/// 输出解码耗时、索引耗时、总耗时与规范文本体积比；结论记验收说明。
/// 真实样本探针待外部路径提供后以同口径补跑（外部路径不入库）。
#[test]
#[ignore = "解码探针：cargo test -p logcore_core --lib dlt_decode_probe_synthetic -- --ignored --nocapture"]
fn dlt_decode_probe_synthetic() {
    const ROWS: u32 = 200_000;
    let dir = temp_dir("dlt-probe");
    let mut bytes = Vec::new();
    for i in 0..ROWS {
        let msg = format!("sensor value row {i} with padding text for realistic size");
        bytes.extend(gen::log_record(
            i / 10_000,
            ((i % 10_000) * 100) as i32,
            (i % 256) as u8,
            0, // MSTP=log
            4, // MTIN=info
            true,
            "TAPP",
            "TCTX",
            &gen::str_param(&msg, false),
            1,
        ));
    }
    let source_len = bytes.len() as u64;
    let file = dlt_write(&dir, "probe.dlt", &bytes);

    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    let started = std::time::Instant::now();
    h.commit().unwrap();

    // 轮询阶段切换：解码耗时 / 索引耗时（轮询间隔 2ms，大样本不会错过阶段）
    let mut decode_ms = None;
    let mut index_ms = None;
    let mut artifact_len = 0u64;
    let loaded;
    loop {
        if h.state() == State::Loaded {
            loaded = started.elapsed();
            break;
        }
        if let Ok(p) = h.progress_json() {
            let stage = p["stage"].as_str().unwrap_or("");
            let ms = started.elapsed().as_millis();
            if stage == "Decoding" && decode_ms.is_none() {
                decode_ms = Some(ms);
            }
            if stage == "Indexing" {
                index_ms = Some(ms);
            }
        }
        // 产物大小在 Loaded 前探测（Loaded 即清理）；解码未完成时按当前落盘值计
        for entry in dir.read_dir().unwrap().flatten() {
            if entry.file_name().to_string_lossy().starts_with("logcat_dlt_") {
                if let Ok(m) = entry.metadata() {
                    artifact_len = artifact_len.max(m.len());
                }
            }
        }
        std::thread::sleep(std::time::Duration::from_millis(2));
    }
    assert_eq!(h.row_count().unwrap(), ROWS as u64);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);

    let decode_ms = decode_ms.unwrap_or(0);
    let index_ms = index_ms.unwrap_or_else(|| loaded.as_millis());
    println!("== DLT 解码探针（合成 20 万条 verbose STRG） ==");
    println!("源大小: {source_len} bytes");
    println!("产物大小(峰值): {artifact_len} bytes（体积比 {:.2}x）", artifact_len as f64 / source_len as f64);
    println!("解码耗时: {} ms（commit 到进入 Indexing）", index_ms);
    println!("索引耗时: {} ms（进入 Indexing 到 Loaded）", loaded.as_millis() - index_ms);
    println!("回填总耗时: {} ms", loaded.as_millis());
}

// ── 行数上限守卫（R17）──

#[test]
fn row_limit_guard_override_is_scoped() {
    let dir = temp_dir("row-limit-scope");
    let a = device_plan(&dir);
    let b = device_plan(&dir);
    assert_eq!(a.shared.max_rows(), i32::MAX as usize, "默认取本代上限");
    assert_eq!(b.shared.max_rows(), i32::MAX as usize);
    a.set_row_limit(3);
    assert_eq!(a.shared.max_rows(), 3, "覆盖生效");
    assert_eq!(b.shared.max_rows(), i32::MAX as usize, "覆盖只作用本句柄");

    assert!(super::check_row_limit(super::MAX_ROWS, super::MAX_ROWS).is_ok());
    assert_eq!(
        super::check_row_limit(super::MAX_ROWS + 1, super::MAX_ROWS)
            .unwrap_err()
            .code,
        FAILED,
        "上限 + 1 拒绝"
    );
    drop(a);
    drop(b);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn row_limit_guard_rejects_oversized_payload() {
    let dir = temp_dir("row-limit-oversized");
    let (h, _file) = local_plan(
        &dir,
        &[
            "11-14 12:00:01.123  1  2 I T: a",
            "11-14 12:00:01.124  1  2 I T: b",
            "11-14 12:00:01.125  1  2 I T: c",
        ],
    );
    h.set_row_limit(2);
    h.commit().unwrap();
    wait_state(&h, State::Failed);
    let events = h.poll_events().unwrap();
    assert!(
        events
            .iter()
            .any(|e| matches!(e, Event::Error(err) if err.code == FAILED)),
        "超限装载发布失败事件"
    );
    assert_eq!(h.row_count().unwrap_err().code, INVALID_STATE);
    assert_eq!(h.page(0, 10).unwrap_err().code, INVALID_STATE);
    assert!(!h.has_source_handle(), "失败收尾释放源句柄");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn row_limit_guard_promote_rejects_oversized_capture() {
    let dir = temp_dir("row-limit-promote");
    let h = device_plan(&dir);
    h.commit().unwrap();
    h.feed(batch("p", 4)).unwrap();
    wait_rows(&h, 4);
    h.stop().unwrap();
    h.set_row_limit(3);
    assert_eq!(h.promote().unwrap_err().code, FAILED);
    assert_eq!(h.state(), State::Failed, "超限提升进入失败态");
    let events = h.poll_events().unwrap();
    assert!(
        events
            .iter()
            .any(|e| matches!(e, Event::Error(err) if err.code == FAILED)),
        "超限提升发布失败事件"
    );
    assert!(h.row_count().is_err(), "行数读取返回失败");
    assert!(h.page(0, 4).is_err(), "页读取不返回行");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn row_limit_guard_fails_without_truncated_rows() {
    let dir = temp_dir("row-limit-no-truncated");
    let (h, _file) = local_plan(
        &dir,
        &[
            "11-14 12:00:01.123  1  2 I T: a",
            "11-14 12:00:01.124  1  2 I T: b",
            "11-14 12:00:01.125  1  2 I T: c",
            "11-14 12:00:01.126  1  2 I T: d",
        ],
    );
    h.set_row_limit(3);
    h.commit().unwrap();
    wait_state(&h, State::Failed);
    assert!(h.row_count().is_err(), "行数读取返回失败");
    assert!(h.page(0, 4).is_err(), "页读取不返回行");
    assert_eq!(
        h.descriptor_json().unwrap()["rowCount"].as_u64(),
        Some(0),
        "行数不呈现截断值"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn row_limit_guard_allows_normal_payload() {
    let dir = temp_dir("row-limit-normal");
    let (h, _file) = local_plan(
        &dir,
        &[
            "11-14 12:00:01.123  1  2 I T: a",
            "11-14 12:00:01.124  1  2 I T: b",
            "11-14 12:00:01.125  1  2 I T: c",
        ],
    );
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 3);
    assert_eq!(
        page_texts(&h.page(0, 3).unwrap()).len(),
        3,
        "正常规模页读取不受守卫影响"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── 压缩打开（压缩 change D1–D8）──

use crate::compress;

fn gzip_bytes(data: &[u8]) -> Vec<u8> {
    let mut enc = flate2::write::GzEncoder::new(Vec::new(), flate2::Compression::default());
    enc.write_all(data).unwrap();
    enc.finish().unwrap()
}

fn gz_write(dir: &Path, name: &str, data: &[u8]) -> PathBuf {
    let path = dir.join(name);
    fs::write(&path, data).unwrap();
    path
}

fn zip_write(
    dir: &Path,
    name: &str,
    entries: &[(&str, &[u8], zip::CompressionMethod)],
) -> PathBuf {
    let path = dir.join(name);
    let _ = fs::remove_file(&path);
    let file = File::create(&path).unwrap();
    let mut zw = zip::ZipWriter::new(file);
    let opts: zip::write::SimpleFileOptions = Default::default();
    for (ename, data, method) in entries {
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

fn sevenz_write(dir: &Path, name: &str, entries: &[(&str, &[u8])]) -> PathBuf {
    use sevenz_rust::SevenZWriter;
    let path = dir.join(name);
    let _ = fs::remove_file(&path);
    let mut writer = SevenZWriter::create(&path).unwrap();
    for (ename, data) in entries {
        let mut entry = sevenz_rust::SevenZArchiveEntry::new();
        entry.name = (*ename).to_string();
        entry.has_stream = true;
        entry.size = data.len() as u64;
        writer
            .push_archive_entry(entry, Some(std::io::Cursor::new(*data)))
            .unwrap();
    }
    writer.finish().unwrap();
    path
}

fn compressed_request(file: &Path, dir: &Path, entry: Option<&str>) -> String {
    let mut v: serde_json::Value = serde_json::from_str(&file_request(
        file,
        dir,
        &dir.join("cache"),
        &unique_pipe("cz"),
        "",
        &[],
        500,
        "Auto",
    ))
    .unwrap();
    if let Some(e) = entry {
        v["entry"] = json!(e);
    }
    v.to_string()
}

fn gz_text_lines() -> Vec<&'static str> {
    vec![
        "11-14 12:00:01.123  1  2 I T: one",
        "11-14 12:00:01.124  1  2 I T: two",
        "11-14 12:00:01.125  1  2 I T: three",
    ]
}

fn text_bytes(lines: &[&str]) -> Vec<u8> {
    lines.join("\n").into_bytes()
}

/// 轮询扫描事件直至终态，跨轮累积全部事件（poll 为排空语义，单批可能不含终态前的清单项）。
fn collect_scan_until_terminal(h: &SourceHandle) -> (bool, Vec<serde_json::Value>) {
    let acc: std::sync::Mutex<Vec<serde_json::Value>> = std::sync::Mutex::new(Vec::new());
    let saw = wait_until(|| {
        let batch = h.poll_scan_events().unwrap();
        let arr = batch.as_array().unwrap().to_vec();
        let terminal = arr.iter().any(|e| {
            matches!(
                e["type"].as_str(),
                Some("done") | Some("cancelled") | Some("error")
            )
        });
        acc.lock().unwrap().extend(arr);
        terminal
    });
    (saw, acc.into_inner().unwrap())
}

#[test]
fn plan_compressed_gzip_text_routes_text() {
    let dir = temp_dir("cz-gz-text");
    let payload = text_bytes(&gz_text_lines());
    let file = gz_write(&dir, "app.log.gz", &gzip_bytes(&payload));
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    assert_eq!(h.plan_json()["route"], "Compressed");
    assert_eq!(h.plan_json()["format"], "Logcat");
    let cz = &h.plan_json()["compressed"];
    assert_eq!(cz["kind"], "Gzip");
    assert_eq!(cz["listing"], "Stream");
    assert!(cz["entries"].is_null(), "流式压缩源无 entry 清单");
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 3);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_compressed_gzip_dlt_routes_local_decode() {
    let dir = temp_dir("cz-gz-dlt");
    let inner = dlt_three_records();
    let file = gz_write(&dir, "trace.dlt.gz", &gzip_bytes(&inner));
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    assert_eq!(h.plan_json()["route"], "Compressed");
    assert_eq!(h.plan_json()["format"], "Dlt", "gzip 内层命中 DLT 魔数走本地解码");
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 3);
    assert_eq!(h.descriptor_json().unwrap()["format"], "Dlt");
    h.close().unwrap();
    drop(h);
    assert_no_dlt_artifact(&dir);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_compressed_inner_binary_rejected() {
    let dir = temp_dir("cz-gz-bin");
    let binary: Vec<u8> = (0u8..=255).cycle().take(4096).collect();
    let file = gz_write(&dir, "blob.gz", &gzip_bytes(&binary));
    let req = compressed_request(&file, &dir, None);
    let err = match SourceHandle::plan(&req) {
        Err(e) => e,
        Ok(_) => panic!("内层二进制应按不支持格式拒收"),
    };
    assert_eq!(err.code, UNSUPPORTED_FORMAT);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_compressed_writes_no_artifact() {
    let dir = temp_dir("cz-plan-nowrite");
    let payload = text_bytes(&gz_text_lines());
    let file = gz_write(&dir, "a.log.gz", &gzip_bytes(&payload));
    let before = plan_dir_snapshot(&dir);
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    let after = plan_dir_snapshot(&dir);
    assert_eq!(before, after, "plan 阶段不得产生解压产物或锁标记");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

fn plan_dir_snapshot(dir: &Path) -> Vec<String> {
    let mut names: Vec<String> = fs::read_dir(dir)
        .unwrap()
        .flatten()
        .map(|e| e.file_name().to_string_lossy().to_string())
        .collect();
    names.sort();
    names
}

#[test]
fn load_multimember_gzip_covers_all_members() {
    let dir = temp_dir("cz-gz-multi");
    let mut bytes = gzip_bytes(b"11-14 12:00:01.123  1  2 I T: a\n11-14 12:00:01.124  1  2 I T: b\n");
    bytes.extend(gzip_bytes(b"11-14 12:00:01.125  1  2 I T: c\n"));
    let file = gz_write(&dir, "joined.log.gz", &bytes);
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(
        h.row_count().unwrap(),
        3,
        "多成员 gzip 须覆盖全部成员，不得静默截断"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn load_corrupt_gzip_fails_handle() {
    let dir = temp_dir("cz-gz-corrupt");
    let mut bytes = gzip_bytes(b"11-14 12:00:01.123  1  2 I T: ok\n");
    bytes.extend_from_slice(&[0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x01, 0x02, 0x03]);
    let file = gz_write(&dir, "bad.log.gz", &bytes);
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Failed);
    let events = h.poll_events().unwrap();
    assert!(
        events
            .iter()
            .any(|e| matches!(e, Event::Error(err) if err.code == UNSUPPORTED_FORMAT)),
        "损坏 gzip 解压失败应有终态错误事件"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_zip_lists_entries() {
    let dir = temp_dir("cz-zip-list");
    let payload = text_bytes(&gz_text_lines());
    let file = zip_write(
        &dir,
        "logs.zip",
        &[
            ("a.log", &payload[..], zip::CompressionMethod::Deflated),
            ("b.log", b"11-14 12:00:02.123  1  2 I T: x\n", zip::CompressionMethod::Deflated),
        ],
    );
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    let cz = &h.plan_json()["compressed"];
    assert_eq!(cz["kind"], "Zip");
    assert_eq!(cz["listing"], "Directory");
    let entries = cz["entries"].as_array().unwrap();
    assert_eq!(entries.len(), 2);
    assert_eq!(entries[0]["name"], "a.log");
    assert_eq!(entries[0]["size"], payload.len() as u64);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_targz_returns_stream_kind_without_full_scan() {
    let dir = temp_dir("cz-targz-list");
    let file = targz_write(
        &dir,
        "logs.tar.gz",
        &[
            ("a.log", &text_bytes(&gz_text_lines())[..]),
            ("b.log", b"11-14 12:00:02.123  1  2 I T: x\n"),
        ],
    );
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    let cz = &h.plan_json()["compressed"];
    assert_eq!(cz["kind"], "TarGz");
    assert_eq!(cz["listing"], "Stream");
    assert!(cz["entries"].is_null(), "流式列举型容器 plan 不等待全量解压");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_7z_lists_entries() {
    let dir = temp_dir("cz-7z-list");
    let payload = text_bytes(&gz_text_lines());
    let file = sevenz_write(
        &dir,
        "logs.7z",
        &[("a.log", &payload[..]), ("b.log", b"11-14 12:00:02.123  1  2 I T: x\n")],
    );
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    let cz = &h.plan_json()["compressed"];
    assert_eq!(cz["kind"], "SevenZ");
    assert_eq!(cz["listing"], "Directory");
    assert_eq!(cz["entries"].as_array().unwrap().len(), 2);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_corrupt_container_rejected() {
    let dir = temp_dir("cz-zip-corrupt");
    let mut bytes = Vec::new();
    bytes.extend_from_slice(&[0x50u8, 0x4B, 0x03, 0x04]);
    bytes.extend_from_slice(&[0u8; 256]);
    let file = gz_write(&dir, "broken.zip", &bytes);
    let req = compressed_request(&file, &dir, None);
    let err = match SourceHandle::plan(&req) {
        Err(e) => e,
        Ok(_) => panic!("损坏容器应按不支持格式拒收"),
    };
    assert_eq!(err.code, UNSUPPORTED_FORMAT);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn commit_multi_entry_without_selection_rejected() {
    let dir = temp_dir("cz-zip-nosel");
    let file = zip_write(
        &dir,
        "logs.zip",
        &[
            ("a.log", b"11-14 12:00:01.123  1  2 I T: a\n", zip::CompressionMethod::Deflated),
            ("b.log", b"11-14 12:00:02.123  1  2 I T: b\n", zip::CompressionMethod::Deflated),
        ],
    );
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    let err = h.commit().unwrap_err();
    assert_eq!(err.code, ENTRY_NOT_SELECTED, "多 entry 未选择受理前同步拒绝");
    assert_eq!(
        err.params.get("kind").and_then(|v| v.as_str()),
        Some("Zip")
    );
    assert_eq!(h.state(), State::PlanReady, "拒收后保持计划态");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn commit_missing_entry_rejected() {
    let dir = temp_dir("cz-zip-miss");
    let file = zip_write(
        &dir,
        "logs.zip",
        &[("a.log", b"11-14 12:00:01.123  1  2 I T: a\n", zip::CompressionMethod::Deflated)],
    );
    let req = compressed_request(&file, &dir, Some("nope.log"));
    let h = SourceHandle::plan(&req).unwrap();
    let err = h.commit().unwrap_err();
    assert_eq!(err.code, ENTRY_NOT_FOUND);
    assert_eq!(err.params.get("entry").and_then(|v| v.as_str()), Some("nope.log"));
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn commit_single_entry_container_loads_without_selection() {
    let dir = temp_dir("cz-zip-single");
    let file = zip_write(
        &dir,
        "logs.zip",
        &[("only.log", &text_bytes(&gz_text_lines())[..], zip::CompressionMethod::Deflated)],
    );
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 3);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn commit_selected_entry_loads_content() {
    let dir = temp_dir("cz-zip-select");
    let file = zip_write(
        &dir,
        "logs.zip",
        &[
            ("a.log", &text_bytes(&gz_text_lines())[..], zip::CompressionMethod::Deflated),
            ("b.log", b"11-14 12:00:02.123  1  2 I T: x\n", zip::CompressionMethod::Deflated),
        ],
    );
    let req = compressed_request(&file, &dir, Some("b.log"));
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 1, "按所选 entry 装载");
    assert_eq!(
        h.descriptor_json().unwrap()["identity"]["size"].as_u64(),
        Some(fs::metadata(&file).unwrap().len()),
        "描述符身份取压缩文件字节"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn commit_targz_selected_entry_loads_content() {
    let dir = temp_dir("cz-targz-select");
    let file = targz_write(
        &dir,
        "logs.tar.gz",
        &[
            ("a.log", &text_bytes(&gz_text_lines())[..]),
            ("b.log", b"11-14 12:00:02.123  1  2 I T: x\n"),
        ],
    );
    let req = compressed_request(&file, &dir, Some("b.log"));
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 1);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn commit_nested_compressed_entry_rejected() {
    let dir = temp_dir("cz-zip-nested");
    let inner = gzip_bytes(b"11-14 12:00:01.123  1  2 I T: nested\n");
    let file = zip_write(
        &dir,
        "nested.zip",
        &[("app.log.gz", &inner[..], zip::CompressionMethod::Deflated)],
    );
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Failed);
    let events = h.poll_events().unwrap();
    let err = events
        .iter()
        .find_map(|e| match e {
            Event::Error(err) => Some(err),
            _ => None,
        })
        .expect("嵌套压缩 entry 应有终态错误事件");
    assert_eq!(err.code, UNSUPPORTED_FORMAT, "嵌套压缩 entry v1 明确拒收");
    assert_eq!(err.params.get("format").and_then(|v| v.as_str()), Some("Gzip"));
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn commit_unsupported_method_entry_rejected() {
    let dir = temp_dir("cz-zip-bzip2");
    let file = zip_write(
        &dir,
        "bzip2.zip",
        &[("a.log", &text_bytes(&gz_text_lines())[..], zip::CompressionMethod::Bzip2)],
    );
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    // 列举可见：supported = false 如实标注
    let plan = h.plan_json();
    let entries = plan["compressed"]["entries"].as_array().unwrap();
    assert_eq!(entries[0]["supported"], false);
    drop(plan);
    h.commit().unwrap();
    wait_state(&h, State::Failed);
    let events = h.poll_events().unwrap();
    let err = events
        .iter()
        .find_map(|e| match e {
            Event::Error(err) => Some(err),
            _ => None,
        })
        .expect("不支持压缩方法应有终态错误事件");
    assert_eq!(err.code, ENTRY_UNSUPPORTED);
    assert_eq!(err.params.get("entry").and_then(|v| v.as_str()), Some("a.log"));
    assert_eq!(
        err.params.get("reason").and_then(|v| v.as_str()),
        Some("compressionMethod")
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn scan_zip_reports_ranges_progressively() {
    let dir = temp_dir("cz-scan-zip");
    let file = zip_write(
        &dir,
        "logs.zip",
        &[
            ("a.log", &text_bytes(&gz_text_lines())[..], zip::CompressionMethod::Deflated),
            ("b.log", b"11-14 12:00:02.123  1  2 I T: x\n", zip::CompressionMethod::Deflated),
        ],
    );
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    h.begin_scan().unwrap();
    let (done, events) = collect_scan_until_terminal(&h);
    assert!(done, "扫描应完成并上报 done 终态");
    let ranges: Vec<&serde_json::Value> = events
        .iter()
        .filter(|e| e["type"] == "range")
        .collect();
    assert_eq!(ranges.len(), 2);
    assert_eq!(ranges[0]["name"], "a.log");
    assert_eq!(ranges[0]["first"], "11-14 12:00:01");
    assert_eq!(ranges[0]["last"], "11-14 12:00:01");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn scan_targz_reports_entries_with_ranges() {
    let dir = temp_dir("cz-scan-targz");
    let file = targz_write(
        &dir,
        "logs.tar.gz",
        &[
            ("a.log", &text_bytes(&gz_text_lines())[..]),
            ("b.log", b"11-14 12:00:02.123  1  2 I T: x\n"),
        ],
    );
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    h.begin_scan().unwrap();
    let (done, events) = collect_scan_until_terminal(&h);
    assert!(done);
    let entries: Vec<&serde_json::Value> = events
        .iter()
        .filter(|e| e["type"] == "entry")
        .collect();
    assert_eq!(entries.len(), 2, "流式列举型清单随扫描渐进上报");
    assert_eq!(entries[0]["name"], "a.log");
    assert_eq!(entries[0]["first"], "11-14 12:00:01");
    assert_eq!(entries[0]["size"], text_bytes(&gz_text_lines()).len() as u64);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn scan_entry_without_timestamp_reports_unavailable() {
    let dir = temp_dir("cz-scan-bin");
    let binary: Vec<u8> = (0u8..=255).cycle().take(2048).collect();
    let file = zip_write(
        &dir,
        "mixed.zip",
        &[("blob.bin", &binary[..], zip::CompressionMethod::Stored)],
    );
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    h.begin_scan().unwrap();
    let (done, events) = collect_scan_until_terminal(&h);
    assert!(done);
    let ranges: Vec<&serde_json::Value> = events
        .iter()
        .filter(|e| e["type"] == "range")
        .collect();
    assert_eq!(ranges.len(), 1);
    assert!(ranges[0]["first"].is_null(), "无时间戳如实上报不可用");
    assert!(ranges[0]["last"].is_null());
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn scan_cancel_stops_reports() {
    let dir = temp_dir("cz-scan-cancel");
    let file = targz_write(
        &dir,
        "big.tar.gz",
        &[("a.log", &text_bytes(&gz_text_lines())[..])],
    );
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    h.begin_scan().unwrap();
    h.close().unwrap();
    // 句柄收尾联动取消：扫描终态只可能是 cancelled / done / error，不再持续上报
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn scan_terminated_on_commit_accepted() {
    let dir = temp_dir("cz-scan-commit");
    let file = zip_write(
        &dir,
        "logs.zip",
        &[
            ("a.log", &text_bytes(&gz_text_lines())[..], zip::CompressionMethod::Deflated),
            ("b.log", b"11-14 12:00:02.123  1  2 I T: x\n", zip::CompressionMethod::Deflated),
        ],
    );
    let req = compressed_request(&file, &dir, Some("b.log"));
    let h = SourceHandle::plan(&req).unwrap();
    h.begin_scan().unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    // commit 受理即终止扫描（压缩 D4）：事件队列清空，不再有 range 上报
    let drained = h.poll_scan_events().unwrap();
    assert!(
        !drained
            .as_array()
            .unwrap()
            .iter()
            .any(|e| e["type"] == "range"),
        "commit 受理后扫描不再上报"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn entry_cache_keys_isolated() {
    use crate::sidecar::CacheStore;
    let store = CacheStore::new(std::path::PathBuf::from("cache"), 1, 1);
    let a = store.marks_path("D:/logs.zip");
    let b = store.marks_path("D:/logs.zip\u{1f}a.log");
    let c = store.marks_path("D:/logs.zip\u{1f}b.log");
    assert_ne!(a, b);
    assert_ne!(b, c, "entry 维度入缓存键，不同 entry 天然隔离");
}

#[test]
fn plan_compressed_via_proxy_spool_matches_direct() {
    proxy::shutdown();
    let dir = temp_dir("cz-spool");
    let payload = text_bytes(&gz_text_lines());
    let file = gz_write(&dir, "app.log.gz", &gzip_bytes(&payload));
    let (h, _pipe) = proxy_plan(&dir, &file);
    // 暂存副本判出压缩源：行为与直读一致（压缩 D8）
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 3);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn entry_error_codes_distinct_from_unsupported_format() {
    assert_ne!(ENTRY_NOT_SELECTED, UNSUPPORTED_FORMAT);
    assert_ne!(ENTRY_NOT_FOUND, UNSUPPORTED_FORMAT);
    assert_ne!(ENTRY_UNSUPPORTED, UNSUPPORTED_FORMAT);
    assert_ne!(ENTRY_NOT_SELECTED, ENTRY_NOT_FOUND);
    assert_ne!(ENTRY_NOT_SELECTED, ENTRY_UNSUPPORTED);
    assert_ne!(ENTRY_NOT_FOUND, ENTRY_UNSUPPORTED);
}

#[test]
fn identity_entry_cache_isolation() {
    use crate::sidecar::tests::sample_payload;
    use crate::sidecar::CacheStore;
    let dir = temp_dir("cz-cache-iso");
    let store = CacheStore::new(dir.join("cache"), 1 << 20, 1 << 20);
    let identity = Identity {
        size: 100,
        mtime_ticks: 1,
        head_hash: 2,
        tail_hash: 3,
    };
    let payload = sample_payload();
    let key_a = "D:/logs.zip\u{1f}a.log";
    let key_b = "D:/logs.zip\u{1f}b.log";
    // 同 entry：save 后探测命中
    assert!(store.save(key_a, Some(&identity), &identity, &payload, Encoding::Utf8));
    assert!(store.probe_header(key_a, &identity, Encoding::Utf8).is_some());
    // 跨 entry：不命中（entry 维度入缓存键）
    assert!(store.probe_header(key_b, &identity, Encoding::Utf8).is_none());
    // 文件字节变化（身份变化）：不命中
    let changed = Identity {
        size: 100,
        mtime_ticks: 9,
        head_hash: 2,
        tail_hash: 3,
    };
    assert!(store.probe_header(key_a, &changed, Encoding::Utf8).is_none());
    // 裸文件键形态不变（entry 维度只作用压缩源）
    assert!(store.save("D:/y.log", Some(&identity), &identity, &payload, Encoding::Utf8));
    assert!(store.probe_header("D:/y.log", &identity, Encoding::Utf8).is_some());
    let _ = fs::remove_dir_all(&dir);
}

/// 翻转 zip 加密位（本地头 + 中央目录）：构造加密 entry 样本，无需写端加密支持。
fn zip_patch_encrypted_flag(path: &Path) {
    let mut data = fs::read(path).unwrap();
    for i in 0..data.len().saturating_sub(30) {
        if data[i..i + 4] == [0x50, 0x4B, 0x03, 0x04] {
            data[i + 6] |= 0x01;
        }
        if data[i..i + 4] == [0x50, 0x4B, 0x01, 0x02] {
            data[i + 8] |= 0x01;
        }
    }
    fs::write(path, data).unwrap();
}

#[test]
fn commit_encrypted_entry_rejected() {
    let dir = temp_dir("cz-zip-enc");
    let file = zip_write(
        &dir,
        "enc.zip",
        &[("a.log", &text_bytes(&gz_text_lines())[..], zip::CompressionMethod::Deflated)],
    );
    zip_patch_encrypted_flag(&file);
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    // 列举可见：encrypted 如实标注（spec「加密/不支持成员拒收」）
    let plan = h.plan_json();
    assert_eq!(plan["compressed"]["entries"][0]["encrypted"], true);
    drop(plan);
    h.commit().unwrap();
    wait_state(&h, State::Failed);
    let events = h.poll_events().unwrap();
    let err = events
        .iter()
        .find_map(|e| match e {
            Event::Error(err) => Some(err),
            _ => None,
        })
        .expect("加密 entry 应有终态错误事件");
    assert_eq!(err.code, ENTRY_UNSUPPORTED);
    assert_eq!(err.params.get("entry").and_then(|v| v.as_str()), Some("a.log"));
    assert_eq!(err.params.get("reason").and_then(|v| v.as_str()), Some("encrypted"));
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn commit_entry_content_dlt_routes_local_decode() {
    let dir = temp_dir("cz-zip-dlt");
    let inner = dlt_three_records();
    let file = zip_write(
        &dir,
        "dlt.zip",
        &[("trace.dlt", &inner[..], zip::CompressionMethod::Deflated)],
    );
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 3);
    assert_eq!(h.descriptor_json().unwrap()["format"], "Dlt", "entry 内容判 DLT 走本地解码");
    h.close().unwrap();
    drop(h);
    assert_no_dlt_artifact(&dir);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn commit_entry_content_binary_rejected() {
    let dir = temp_dir("cz-zip-bin");
    let binary: Vec<u8> = (0u8..=255).cycle().take(4096).collect();
    let file = zip_write(
        &dir,
        "bin.zip",
        &[("blob.bin", &binary[..], zip::CompressionMethod::Stored)],
    );
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Failed);
    let events = h.poll_events().unwrap();
    assert!(
        events
            .iter()
            .any(|e| matches!(e, Event::Error(err) if err.code == UNSUPPORTED_FORMAT)),
        "entry 内容二进制按既有判定链拒收"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn close_removes_zsrc_artifact() {
    let dir = temp_dir("cz-close-clean");
    let payload = text_bytes(&gz_text_lines());
    let file = gz_write(&dir, "app.log.gz", &gzip_bytes(&payload));
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    // 装载中产物在位（tempDir 下）
    assert!(
        fs::read_dir(&dir)
            .unwrap()
            .flatten()
            .any(|e| e.file_name().to_string_lossy().starts_with("logcat_zsrc_")),
        "装载期间解压产物应在 tempDir"
    );
    h.close().unwrap();
    drop(h);
    let left: Vec<String> = fs::read_dir(&dir)
        .unwrap()
        .flatten()
        .map(|e| e.file_name().to_string_lossy().to_string())
        .filter(|n| n.starts_with("logcat_zsrc_"))
        .collect();
    assert!(left.is_empty(), "close 应删净解压产物与锁标记：{left:?}");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn plan_corrupt_targz_stream_reports_via_task() {
    let dir = temp_dir("cz-targz-corrupt");
    // 破坏首块校验和再压缩：plan 只认 ustar 魔数（首块判定）仍通过，
    // 流损坏经装载任务报错 —— gzip 字节截断会让 plan 阶段就内层判死，走不到装载。
    let mut tar_bytes: Vec<u8> = {
        let mut builder = tar::Builder::new(Vec::new());
        let data = text_bytes(&gz_text_lines());
        let mut h = tar::Header::new_gnu();
        h.set_size(data.len() as u64);
        h.set_mode(0o644);
        h.set_cksum();
        builder.append_data(&mut h, "a.log", data.as_slice()).unwrap();
        builder.into_inner().unwrap()
    };
    tar_bytes[148] ^= 0xFF;
    let file = gz_write(&dir, "bad.tar.gz", &gzip_bytes(&tar_bytes));
    let req = compressed_request(&file, &dir, Some("a.log"));
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Failed);
    let events = h.poll_events().unwrap();
    assert!(
        events
            .iter()
            .any(|e| matches!(e, Event::Error(err) if err.code == UNSUPPORTED_FORMAT)),
        "顺序流损坏经装载失败通道报错"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn scan_failure_reports_error_event() {
    let dir = temp_dir("cz-scan-fail");
    // 破坏首块校验和再压缩：plan 只认 ustar 魔数不受影响，扫描遍历报错。
    // gzip 字节截断会让 plan 阶段就内层判死；tar 次级块截断会被 tar crate 当干净收尾。
    let mut tar_bytes: Vec<u8> = {
        let mut builder = tar::Builder::new(Vec::new());
        let data = text_bytes(&gz_text_lines());
        let mut h = tar::Header::new_gnu();
        h.set_size(data.len() as u64);
        h.set_mode(0o644);
        h.set_cksum();
        builder.append_data(&mut h, "a.log", data.as_slice()).unwrap();
        builder.into_inner().unwrap()
    };
    tar_bytes[148] ^= 0xFF;
    let file = gz_write(&dir, "bad.tar.gz", &gzip_bytes(&tar_bytes));
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    // sidecar 目录（缓存）不受扫描失败影响：扫描不写缓存
    h.begin_scan().unwrap();
    let saw_terminal = wait_until(|| {
        h.poll_scan_events()
            .unwrap()
            .as_array()
            .unwrap()
            .iter()
            .any(|e| e["type"] == "error" || e["type"] == "done" || e["type"] == "cancelled")
    });
    assert!(saw_terminal, "扫描失败应有终态事件");
    let cache_dir = dir.join("cache");
    let cache_files = fs::read_dir(&cache_dir)
        .map(|rd| rd.flatten().count())
        .unwrap_or(0);
    assert_eq!(cache_files, 0, "扫描失败不写缓存");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

// ── DLT 解码诊断（dlt-decode-diagnostics change：tasks 3.1–3.5 / 4.1）──

/// 诊断文件名集合（非锁标记的 `logcat_dtdiag_<纯数字>` 文件）。
fn dtdiag_files(dir: &Path) -> Vec<PathBuf> {
    fs::read_dir(dir)
        .unwrap()
        .flatten()
        .map(|e| e.path())
        .filter(|p| {
            let n = p.file_name().unwrap().to_string_lossy().to_string();
            n.starts_with("logcat_dtdiag_")
                && !n.ends_with(".lock")
                && p.is_file()
        })
        .collect()
}

fn dlt_request_snap(file: &Path, dir: &Path, snap: u64) -> String {
    let mut v: serde_json::Value = serde_json::from_str(&dlt_request(file, dir, "Auto")).unwrap();
    v["options"]["dltPayloadSnapshot"] = json!(snap);
    v.to_string()
}

/// 完好 + 损坏 + 完好：损坏记录（len=0 → LenMin）位于首条记录之后。
fn dlt_corrupt_middle() -> (Vec<u8>, usize) {
    let good = dlt_one_record();
    let mut bytes = good.clone();
    bytes.extend(gen::corrupt_record(b"garbage"));
    bytes.extend(dlt_one_record());
    bytes.extend(dlt_one_record());
    (bytes, good.len())
}

#[test]
fn dlt_diag_file_survives_source_close() {
    let dir = temp_dir("dlt-diag-survive");
    let (bytes, _) = dlt_corrupt_middle();
    let file = dlt_write(&dir, "sample.dlt", &bytes);
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 3);
    // 装载完成即有诊断文件：元数据头 + 细节事件
    let diags = dtdiag_files(&dir);
    assert_eq!(diags.len(), 1, "诊断文件应在 tempDir：{:?}", dtdiag_files(&dir));
    let content = fs::read_to_string(&diags[0]).unwrap();
    assert!(content.starts_with("# dlt-diag v1\n"), "元数据头起始");
    assert!(content.contains("# object "), "解码对象标识在位");
    assert!(content.contains("# time "), "生成时间在位");
    assert!(content.contains("DLT_SKIP_LEN_MIN"), "损坏事件已记录");
    // 源关闭：解码产物删净，诊断文件保留（design D2 租约解耦）
    h.close().unwrap();
    drop(h);
    assert_no_dlt_artifact(&dir);
    assert_eq!(dtdiag_files(&dir).len(), 1, "源关闭后诊断文件保留");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_diag_file_summary_written_on_normal_finish() {
    let dir = temp_dir("dlt-diag-summary");
    let (bytes, good_len) = dlt_corrupt_middle();
    let file = dlt_write(&dir, "sample.dlt", &bytes);
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    h.close().unwrap();
    drop(h);
    let diag = &dtdiag_files(&dir)[0];
    let content = fs::read_to_string(diag).unwrap();
    // 汇总段：行数、分桶（count + 首次偏移）、聚合口径合计
    assert!(content.contains("# summary\n"), "收尾汇总段在位");
    assert!(content.contains("# rows 3\n"), "总解码行数 3");
    assert!(
        content.contains(&format!("# DLT_SKIP_LEN_MIN count=1 first={good_len}\n")),
        "分桶计数与首次偏移在位"
    );
    assert!(content.contains("# DLT_RECORD_SKIPPED total=1\n"), "聚合损坏合计");
    assert!(content.contains("# DLT_TRUNCATED total=0\n"), "聚合超长合计");
    assert!(!content.contains("# cancelled"), "正常完成无取消标注");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_diag_path_in_error_detail_on_first_record_failure() {
    let dir = temp_dir("dlt-diag-firstfail");
    let mut bytes = vec![0x44u8, 0x4C, 0x54, 0x01];
    bytes.extend_from_slice(&[0x00u8; 32]);
    let file = dlt_write(&dir, "bad.dlt", &bytes);
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Failed);
    let events = h.poll_events().unwrap();
    let err = events
        .iter()
        .find_map(|e| match e {
            Event::Error(err) => Some(err),
            _ => None,
        })
        .expect("应有终态错误事件");
    assert_eq!(err.code, DLT_DECODE_FAILED);
    // design D7：错误详情附诊断文件路径字段
    let diag_path = err
        .params
        .get("diagPath")
        .and_then(|v| v.as_str())
        .expect("终态错误应携带 diagPath");
    assert!(Path::new(diag_path).starts_with(&dir), "diagPath 指向 tempDir");
    let content = fs::read_to_string(diag_path).unwrap();
    assert!(content.contains("# summary\n"));
    assert!(content.contains("# rows 0\n"), "首条失败零行");
    h.close().unwrap();
    drop(h);
    assert_no_dlt_artifact(&dir);
    assert!(Path::new(diag_path).exists(), "失败收尾后诊断文件保留");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_diag_summary_written_on_cancel() {
    let dir = temp_dir("dlt-diag-cancel");
    let (bytes, _) = dlt_corrupt_middle();
    let file = dlt_write(&dir, "sample.dlt", &bytes);
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    h.hold_loader();
    h.commit().unwrap();
    h.cancel().unwrap();
    h.release_loader();
    // 取消后解码产物删净、诊断文件保留且汇总段标注未完整解码（spec「取消收尾汇总照写」）
    assert!(wait_until(|| {
        !fs::read_dir(&dir)
            .unwrap()
            .flatten()
            .any(|e| e.file_name().to_string_lossy().starts_with("logcat_dlt_"))
    }));
    let diags = dtdiag_files(&dir);
    assert_eq!(diags.len(), 1, "取消收尾诊断文件保留");
    let content = fs::read_to_string(&diags[0]).unwrap();
    assert!(content.contains("# summary\n"), "取消出口汇总段照写");
    assert!(content.contains("# cancelled true\n"), "取消标注在位");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_diag_write_failure_does_not_block_decode() {
    // best-effort：诊断文件命名冲突耗尽重试 → 创建放弃，解码与警告不受影响
    let dir = temp_dir("dlt-diag-blocked");
    let (bytes, _) = dlt_corrupt_middle();
    let file = dlt_write(&dir, "sample.dlt", &bytes);
    // 序号拨到预占用段：产物 seq 取 base，诊断 seq 取 base+1.. 起连续冲突 ≥ 重试上限 8
    set_seq_for_test(300_000);
    for k in 300_001..=300_040 {
        fs::write(dir.join(format!("logcat_dtdiag_{k}")), b"occupied").unwrap();
    }
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 3, "诊断创建失败不阻断解码");
    let desc = h.descriptor_json().unwrap();
    let warnings = desc["warnings"].as_array().unwrap();
    assert_eq!(warnings.len(), 2, "警告计数不受诊断缺失影响");
    h.close().unwrap();
    drop(h);
    assert_no_dlt_artifact(&dir);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_diag_payload_snapshot_absent_by_default() {
    // 默认档（快照关）：事件不含 payload 字段
    let dir = temp_dir("dlt-diag-nosnap");
    let mut bytes = dlt_one_record();
    bytes.extend(gen::log_record(0, 0, 1, 0, 4, true, "A", "B",
        &gen::raw_ti_param(0x0000_0200, &[0x0a, 0x00, b'a', b'b'], false), 1));
    bytes.extend(dlt_one_record());
    let file = dlt_write(&dir, "sample.dlt", &bytes);
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let content = fs::read_to_string(&dtdiag_files(&dir)[0]).unwrap();
    let event_line = content.lines().find(|l| l.starts_with("{\"offset\"")).unwrap();
    let ev: serde_json::Value = serde_json::from_str(event_line).unwrap();
    assert_eq!(ev["reason"], "DLT_SKIP_PARAM_SHORT");
    assert!(ev.get("payload").is_none(), "默认档不记 payload");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_diag_payload_snapshot_truncated_to_record_bounds() {
    // 快照长度 4：payload 前 4 字节，不超配置值与记录边界
    let dir = temp_dir("dlt-diag-snap4");
    let mut bytes = dlt_one_record();
    bytes.extend(gen::log_record(0, 0, 1, 0, 4, true, "A", "B",
        &gen::raw_ti_param(0x0000_0200, &[0x0a, 0x00, b'a', b'b', b'c', b'd', b'e', b'f'], false), 1));
    bytes.extend(dlt_one_record());
    let file = dlt_write(&dir, "sample.dlt", &bytes);
    let req = dlt_request_snap(&file, &dir, 4);
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let content = fs::read_to_string(&dtdiag_files(&dir)[0]).unwrap();
    let event_line = content.lines().find(|l| l.starts_with("{\"offset\"")).unwrap();
    let ev: serde_json::Value = serde_json::from_str(event_line).unwrap();
    assert_eq!(ev["reason"], "DLT_SKIP_PARAM_SHORT");
    assert_eq!(ev["payload"], "00 02 00 00");
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_warnings_carry_fine_grained_codes() {
    // 细分原因码随警告计数下发（{ code, count } 形状不变），聚合在前细分在后
    let dir = temp_dir("dlt-warn-fine");
    let (bytes, _) = dlt_corrupt_middle();
    let file = dlt_write(&dir, "sample.dlt", &bytes);
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let warnings = h.descriptor_json().unwrap()["warnings"].as_array().unwrap().clone();
    assert_eq!(warnings.len(), 2);
    assert_eq!(warnings[0]["code"], "DLT_RECORD_SKIPPED");
    assert_eq!(warnings[0]["count"], 1);
    assert_eq!(warnings[1]["code"], "DLT_SKIP_LEN_MIN");
    assert_eq!(warnings[1]["count"], 1);
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_aggregate_warning_counts_unchanged() {
    // 聚合口径 = 细分之和：LenMin + ParamShort 两类损坏 → RECORD_SKIPPED=2 + 两条细分
    let dir = temp_dir("dlt-warn-agg");
    let mut bytes = dlt_one_record();
    bytes.extend(gen::corrupt_record(b"g1")); // LenMin
    bytes.extend(gen::log_record(0, 0, 1, 0, 4, true, "A", "B",
        &gen::raw_ti_param(0x0000_0200, &[0x0a, 0x00, b'a', b'b'], false), 1)); // ParamShort
    bytes.extend(dlt_one_record());
    let file = dlt_write(&dir, "sample.dlt", &bytes);
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 2);
    let warnings = h.descriptor_json().unwrap()["warnings"].as_array().unwrap().clone();
    assert_eq!(warnings.len(), 3, "聚合 1 + 细分 2");
    assert_eq!(warnings[0]["code"], "DLT_RECORD_SKIPPED");
    assert_eq!(warnings[0]["count"], 2, "聚合损坏 = 各细分之和");
    let codes: Vec<&str> = warnings[1..].iter().map(|w| w["code"].as_str().unwrap()).collect();
    assert!(codes.contains(&"DLT_SKIP_LEN_MIN"));
    assert!(codes.contains(&"DLT_SKIP_PARAM_SHORT"));
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_display_path_unchanged_with_diag_detail() {
    // 诊断存在时源描述显示路径仍取用户所选源文件（design D7 不碰显示路径口径）
    let dir = temp_dir("dlt-diag-display");
    let (bytes, _) = dlt_corrupt_middle();
    let file = dlt_write(&dir, "sample.dlt", &bytes);
    let req = dlt_request(&file, &dir, "Auto");
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    let desc = h.descriptor_json().unwrap();
    assert_eq!(desc["displayPath"], file.to_string_lossy().as_ref());
    assert!(
        !desc["displayPath"].as_str().unwrap().contains("logcat_dtdiag_"),
        "显示路径不得出现诊断文件路径"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_diag_offset_anchored_to_gzip_stream() {
    // gzip+DLT 直解：诊断文件标识解压流为解码对象，事件偏移为解压流内偏移
    let dir = temp_dir("dlt-diag-gz");
    let good = dlt_one_record();
    let mut inner = good.clone();
    inner.extend(gen::corrupt_record(b"g"));
    inner.extend(dlt_one_record());
    let file = gz_write(&dir, "trace.dlt.gz", &gzip_bytes(&inner));
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 2);
    let diags = dtdiag_files(&dir);
    assert_eq!(diags.len(), 1, "直解诊断文件应在 tempDir");
    let content = fs::read_to_string(&diags[0]).unwrap();
    assert!(content.contains("(decompressed stream)"), "元数据头标识解压流：{}", content.lines().nth(1).unwrap_or(""));
    assert!(
        content.contains(&format!("# DLT_SKIP_LEN_MIN count=1 first={}\n", good.len())),
        "事件偏移为解压流内偏移（首条记录之后）"
    );
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn dlt_diag_written_for_compressed_entry_decode() {
    // zip entry 暂存解码：诊断文件元数据头标识暂存副本（zsrc）
    let dir = temp_dir("dlt-diag-zip");
    let mut inner = dlt_one_record();
    inner.extend(gen::corrupt_record(b"g"));
    inner.extend(dlt_one_record());
    let file = zip_write(
        &dir,
        "dlt.zip",
        &[("trace.dlt", &inner[..], zip::CompressionMethod::Deflated)],
    );
    let req = compressed_request(&file, &dir, None);
    let h = SourceHandle::plan(&req).unwrap();
    h.commit().unwrap();
    wait_state(&h, State::Loaded);
    assert_eq!(h.row_count().unwrap(), 2);
    let diags = dtdiag_files(&dir);
    assert_eq!(diags.len(), 1);
    let content = fs::read_to_string(&diags[0]).unwrap();
    assert!(
        content.contains("# object ") && content.contains("logcat_zsrc_"),
        "元数据头标识暂存副本为解码对象"
    );
    // 暂存副本内偏移：损坏记录位于首条记录之后（zsrc 即解压流）
    let good_len = dlt_one_record().len();
    assert!(content.contains(&format!("# DLT_SKIP_LEN_MIN count=1 first={good_len}\n")));
    h.close().unwrap();
    drop(h);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn maintain_reclaims_orphan_diag_file() {
    // 无锁标记诊断文件按前缀识别回收（design D2 孤儿模型）
    let dir = temp_dir("dlt-diag-maintain");
    fs::write(dir.join("logcat_dtdiag_7"), b"# dlt-diag v1\n").unwrap();
    let req = json!({
        "cacheDir": dir.join("cache").to_string_lossy(),
        "tempDir": dir.to_string_lossy(),
        "entryLimitBytes": 8_388_608,
        "dirLimitBytes": 134_217_728,
    })
    .to_string();
    crate::maintain::maintain(&req).unwrap();
    assert!(!dir.join("logcat_dtdiag_7").exists(), "孤儿诊断文件被维护回收");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn maintain_skips_diag_file_with_marker() {
    // 同名标记被占用（并发装载中）→ 跳过不回收
    let dir = temp_dir("dlt-diag-maintain-held");
    let diag = dir.join("logcat_dtdiag_8");
    fs::write(&diag, b"# dlt-diag v1\n").unwrap();
    let held = locks::claim(&diag).unwrap();
    let req = json!({
        "cacheDir": dir.join("cache").to_string_lossy(),
        "tempDir": dir.to_string_lossy(),
        "entryLimitBytes": 8_388_608,
        "dirLimitBytes": 134_217_728,
    })
    .to_string();
    crate::maintain::maintain(&req).unwrap();
    assert!(diag.exists(), "标记占用的诊断文件跳过");
    drop(held);
    let _ = fs::remove_dir_all(&dir);
}
