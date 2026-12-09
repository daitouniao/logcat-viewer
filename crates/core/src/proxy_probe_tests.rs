//! 1.1 引擎代理面探针（change next-file-proxy）：可复跑的实测取证。
//!
//! 覆盖四项：打开请求 `mode` 三态解析、代理失败错误码分类缺口、
//! `Spooling` 阶段总量与逐块推进、追逐态（实收超过预计大小）进度快照。
//! 结论记入 change 的 design「探针结论（1.1）」。

use std::collections::BTreeSet;
use std::fs;
use std::io::Write;
use std::time::{Duration, Instant};

use super::SourceHandle;
use crate::error::{
    PROXY_DISCONNECT, PROXY_LAUNCH_FAILED, PROXY_NOT_CONNECTED, PROXY_PROTOCOL_MISMATCH,
};
use crate::proxy;
use crate::proxy_support::{test_proxy_exe, TestProxyServer};
use crate::request::{parse, Mode};
use crate::state::State;
use crate::testutil::{file_request, temp_dir, unique_pipe};

const MB: usize = 1024 * 1024;

fn request_json(mode: Option<&str>) -> String {
    let mut value = serde_json::json!({
        "kind": "File",
        "path": "C:\\probe.log",
        "proxy": {
            "pipeName": "probe-pipe",
            "launchFile": "C:\\probe.exe",
            "launchTimeoutMs": 1000
        },
        "options": {
            "tempDir": "C:\\probe-temp",
            "sidecar": { "dir": "C:\\probe-cache" }
        }
    });
    if let Some(mode) = mode {
        value["mode"] = serde_json::Value::from(mode);
    }
    value.to_string()
}

#[test]
fn probe_mode_three_states_and_fallbacks() {
    assert_eq!(parse(&request_json(Some("Off"))).unwrap().mode, Mode::Off);
    assert_eq!(parse(&request_json(Some("On"))).unwrap().mode, Mode::On);
    assert_eq!(parse(&request_json(Some("Auto"))).unwrap().mode, Mode::Auto);
    // 缺省按 Auto；非法值（含大小写与空白变体）一律回退 Off。
    assert_eq!(parse(&request_json(None)).unwrap().mode, Mode::Auto);
    for raw in ["ON", "On ", " Off", "", "weird"] {
        assert_eq!(
            parse(&request_json(Some(raw))).unwrap().mode,
            Mode::Off,
            "mode={raw:?} 应回退 Off"
        );
    }
}

#[test]
fn probe_error_classification_gaps() {
    proxy::shutdown();

    // 缺口一补丁后：未连接与拉起失败已分码（宿主按码分流，不做字符串匹配）。
    let unconnected_pipe = unique_pipe("probe-unconnected");
    let unconnected = proxy::acquire(&unconnected_pipe, "", &[], 300, None)
        .err()
        .expect("无拉起配置且未连接应失败");
    assert_eq!(unconnected.code, PROXY_NOT_CONNECTED);
    assert_eq!(
        unconnected.params.get("pipeName").and_then(|v| v.as_str()),
        Some(unconnected_pipe.as_str())
    );

    let missing = temp_dir("probe-missing-exe").join("no-such-proxy.exe");
    let launch_failed = proxy::acquire(
        &unique_pipe("probe-launch-failed"),
        &missing.to_string_lossy(),
        &[],
        1000,
        None,
    )
    .err()
    .expect("拉起不存在的可执行文件应失败");
    assert_eq!(launch_failed.code, PROXY_LAUNCH_FAILED);
    assert_ne!(
        launch_failed.params.get("proxyPath").and_then(|v| v.as_str()),
        Some("")
    );

    // 缺口二补丁后：协议不符与连接中断已分码。
    let proto_pipe = unique_pipe("probe-proto");
    let server = TestProxyServer::start_with_proto(&proto_pipe, 2);
    let proto = proxy::acquire(&proto_pipe, &test_proxy_exe(), &[], 500, None)
        .err()
        .expect("协议版本不符应失败");
    assert_eq!(proto.code, PROXY_PROTOCOL_MISMATCH);
    assert_eq!(
        proto.params.get("pipeName").and_then(|v| v.as_str()),
        Some(proto_pipe.as_str())
    );
    let proto_reason = proto
        .params
        .get("reason")
        .and_then(|v| v.as_str())
        .unwrap_or_default()
        .to_string();
    assert_eq!(proto_reason, "代理协议版本不匹配");
    assert!(server.is_alive(), "握手失败不得覆盖对方监听");

    let dir = temp_dir("probe-cut");
    let file = dir.join("big.log");
    fs::write(&file, vec![b'a'; 4 * MB]).unwrap();
    let cut_pipe = unique_pipe("probe-cut");
    let args = vec![
        "--serve".to_string(),
        dir.to_string_lossy().to_string(),
        "--pace-ms".to_string(),
        "400".to_string(),
    ];
    let mut lease = proxy::acquire(&cut_pipe, &test_proxy_exe(), &args, 5000, None).unwrap();
    proxy::open_file(&mut lease, &file.to_string_lossy(), None).unwrap();
    let dest = dir.join("spool.bin");
    let spooler = std::thread::spawn(move || {
        proxy::spool(&mut lease, &dest, |_| {}, || false).unwrap_err()
    });
    std::thread::sleep(Duration::from_millis(150));
    proxy::shutdown();
    let cut = spooler.join().unwrap();
    assert_eq!(cut.code, PROXY_DISCONNECT);
    let cut_reason = cut
        .params
        .get("reason")
        .and_then(|v| v.as_str())
        .unwrap_or_default()
        .to_string();
    assert_ne!(cut.code, proto.code, "协议不符与连接中断必须分码");

    println!(
        "[probe] 未连接 code={} pipeName={:?}",
        unconnected.code,
        unconnected.params.get("pipeName")
    );
    println!(
        "[probe] 拉起失败 code={} proxyPath={:?} osError={:?}",
        launch_failed.code,
        launch_failed.params.get("proxyPath"),
        launch_failed.params.get("osError")
    );
    println!(
        "[probe] 协议不符 code={} reason={:?}；连接中断 code={} reason={:?}",
        proto.code, proto_reason, cut.code, cut_reason
    );
}

#[test]
fn probe_spooling_total_and_chunk_advance() {
    let dir = temp_dir("probe-spooling");
    let file = dir.join("payload.bin");
    let size = 17 * MB;
    fs::write(&file, vec![b'x'; size]).unwrap();
    let pipe = unique_pipe("probe-spooling");
    let _server = TestProxyServer::start_with(
        &pipe,
        1,
        Some(dir.to_string_lossy().to_string()),
        300,
    );
    let req = file_request(&file, &dir, &dir.join("cache"), &pipe, "", &[], 500, "On");
    let handle = SourceHandle::plan(&req).unwrap();
    assert_eq!(handle.plan_json()["estimatedSize"], size);
    handle.commit().unwrap();

    let mut seen: BTreeSet<u64> = BTreeSet::new();
    let mut total = None;
    let deadline = Instant::now() + Duration::from_secs(15);
    while Instant::now() < deadline {
        let progress = handle.progress_json().unwrap();
        if progress["stage"].as_str() == Some("Spooling") {
            total = progress["total"].as_u64();
            if let Some(value) = progress["value"].as_u64() {
                seen.insert(value);
            }
        }
        if seen.contains(&(8 * MB as u64)) && seen.contains(&(16 * MB as u64)) {
            break;
        }
        if handle.state() == State::Failed {
            break;
        }
        std::thread::sleep(Duration::from_millis(5));
    }
    assert_eq!(total, Some(size as u64), "Spooling 总量应为 open 应答的预计大小");
    assert!(seen.contains(&(8 * MB as u64)), "应观测到首块 8 MB：{seen:?}");
    assert!(
        seen.contains(&(16 * MB as u64)),
        "应观测到第二块 16 MB：{seen:?}"
    );
    println!("[probe] Spooling total={total:?} 观测值={seen:?}");
    let _ = handle.close();
}

#[test]
fn probe_chase_progress_snapshot() {
    let dir = temp_dir("probe-chase");
    let file = dir.join("grow.log");
    let initial = MB;
    fs::write(&file, vec![b'a'; initial]).unwrap();
    let pipe = unique_pipe("probe-chase");
    let _server =
        TestProxyServer::start_with(&pipe, 1, Some(dir.to_string_lossy().to_string()), 300);
    let req = file_request(&file, &dir, &dir.join("cache"), &pipe, "", &[], 500, "On");
    let handle = SourceHandle::plan(&req).unwrap();
    assert_eq!(handle.plan_json()["estimatedSize"], initial as u64);
    handle.commit().unwrap();

    // 等首块到账（value == 预计大小）后向源文件追加，制造「实收超预计」。
    let deadline = Instant::now() + Duration::from_secs(15);
    let mut first_received = false;
    while Instant::now() < deadline {
        let progress = handle.progress_json().unwrap();
        if progress["stage"].as_str() == Some("Spooling")
            && progress["value"].as_u64() == Some(initial as u64)
        {
            first_received = true;
            break;
        }
        if handle.state() == State::Failed {
            break;
        }
        std::thread::sleep(Duration::from_millis(5));
    }
    assert!(first_received, "首块未按预计大小到账");
    let mut appender = fs::OpenOptions::new().append(true).open(&file).unwrap();
    appender.write_all(&vec![b'b'; initial / 2]).unwrap();
    appender.flush().unwrap();
    drop(appender);

    let mut max_value = 0u64;
    let mut total = None;
    while Instant::now() < deadline {
        let progress = handle.progress_json().unwrap();
        if progress["stage"].as_str() == Some("Spooling") {
            total = progress["total"].as_u64();
            max_value = max_value.max(progress["value"].as_u64().unwrap_or(0));
        }
        if max_value > initial as u64 || handle.state() == State::Failed {
            break;
        }
        std::thread::sleep(Duration::from_millis(5));
    }
    assert_eq!(total, Some(initial as u64), "总量仍为 open 应答值");
    assert!(
        max_value > initial as u64,
        "追逐态快照应出现实收 > 总量：max={max_value} total={total:?}"
    );
    assert!(
        crate::testutil::wait_until(|| handle.state() == State::Failed),
        "实收与预计不符应以失败收尾"
    );
    let events = handle.poll_events().unwrap();
    let err = events
        .iter()
        .find_map(|event| match event {
            crate::events::Event::Error(err) => Some(err),
            _ => None,
        })
        .expect("追逐态收尾应上报错误事件");
    assert_eq!(err.code, PROXY_DISCONNECT);
    println!(
        "[probe] 追逐态 max_value={max_value} total={total:?} 收尾 code={} reason={:?}",
        err.code,
        err.params.get("reason")
    );
    let _ = handle.close();
}
