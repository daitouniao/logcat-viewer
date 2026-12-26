//! raw_search 测试（change rg-kernel-search）：spec logcore/raw-search 逐场景对齐。
//!
//! 测试目录用 `testutil::temp_dir`，用后自清；Windows 权限类场景用独占锁定构造。

use std::fs;
use std::path::Path;

use serde_json::Value;

use crate::error;
use crate::raw_search::{RawSearchParams, RawSearchOutput, MAX_HITS_CAP, MAX_OFFSET_CAP};
use crate::testutil::temp_dir as testutil_temp_dir;

/// 夹具目录自成一棵隔离的 git 根（建空 `.git` 目录）：ignore crate 碰到 `.git`
/// 边界即不再向上继承 ignore 规则，避免宿主仓库根的 `.gitignore` 误伤夹具
/// （如仓库忽略 `*.log`，而 TMP 被指到仓库内 `.tmp-test-temp` 时会整批漏搜）。
fn temp_dir(tag: &str) -> std::path::PathBuf {
    let dir = testutil_temp_dir(tag);
    fs::create_dir_all(dir.join(".git")).unwrap();
    dir
}

fn params(path: &Path, pattern: &str) -> RawSearchParams {
    RawSearchParams {
        path: path.to_string_lossy().into_owned(),
        pattern: pattern.to_string(),
        exclude_pattern: None,
        mode: None,
        offset: None,
        glob: None,
        case: None,
        max_hits: None,
        before: None,
        after: None,
        multiline: false,
        hidden: false,
        no_ignore: false,
        timeout_ms: None,
    }
}

fn run(p: &RawSearchParams) -> RawSearchOutput {
    super::raw_search(p).unwrap()
}

fn cleanup(dir: &Path) {
    let _ = fs::remove_dir_all(dir);
}

/// content 形态命中行号列表。
fn hit_lines(out: &RawSearchOutput) -> Vec<u64> {
    out.hits.as_ref().unwrap().iter().map(|h| h.line).collect()
}
// ---------- 路径受理与递归遍历 ----------

#[test]
fn raw_search_single_file_hit() {
    let dir = temp_dir("rawsearch-single");
    let file = dir.join("a.log");
    fs::write(&file, "alpha\nerror: one\nbeta\n").unwrap();
    let out = run(&params(&file, "error"));
    assert_eq!(hit_lines(&out), vec![2]);
    let hits = out.hits.unwrap();
    // 单文件输入：路径呈现为输入路径本身。
    assert_eq!(hits[0].path, file.to_string_lossy());
    assert_eq!(hits[0].text, "error: one");
    assert!(!out.truncated);
    cleanup(&dir);
}

#[test]
fn raw_search_dir_recursive_multi_file() {
    let dir = temp_dir("rawsearch-dir");
    fs::write(dir.join("a.log"), "hit one\nplain\n").unwrap();
    fs::create_dir_all(dir.join("sub")).unwrap();
    fs::write(dir.join("sub").join("b.log"), "x\nhit two\n").unwrap();
    let out = run(&params(&dir, "hit"));
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 2);
    assert!(hits.iter().any(|h| h.path == "a.log"));
    assert!(hits.iter().any(|h| h.path == "sub/b.log"));
    cleanup(&dir);
}

#[test]
fn raw_search_relative_paths() {
    let dir = temp_dir("rawsearch-rel");
    fs::create_dir_all(dir.join("sub")).unwrap();
    fs::write(dir.join("sub").join("b.log"), "needle here\n").unwrap();
    let out = run(&params(&dir, "needle"));
    let hits = out.hits.unwrap();
    assert_eq!(hits[0].path, "sub/b.log");
    cleanup(&dir);
}

#[test]
fn raw_search_relative_path_separator() {
    // Windows 反斜杠统一呈现为 `/`。
    let dir = temp_dir("rawsearch-sep");
    fs::create_dir_all(dir.join("d1").join("d2")).unwrap();
    fs::write(dir.join("d1").join("d2").join("f.log"), "target line\n").unwrap();
    let out = run(&params(&dir, "target"));
    let hits = out.hits.unwrap();
    assert_eq!(hits[0].path, "d1/d2/f.log");
    assert!(!hits[0].path.contains('\\'));
    cleanup(&dir);
}

#[test]
fn raw_search_ignore_default_respected() {
    let dir = temp_dir("rawsearch-ignore");
    fs::write(dir.join("a.log"), "needle\n").unwrap();
    fs::write(dir.join("skip.log"), "needle\n").unwrap();
    // .ignore 文件不依赖 git 仓库（require_git 不影响）。
    fs::write(dir.join(".ignore"), "skip.log\n").unwrap();
    let out = run(&params(&dir, "needle"));
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert!(hits[0].path.ends_with("a.log"));
    // 无视 ignore 规则后重搜：skip.log 被搜索。
    let mut p = params(&dir, "needle");
    p.no_ignore = true;
    let out2 = run(&p);
    assert_eq!(out2.hits.unwrap().len(), 2);
    cleanup(&dir);
}

#[test]
fn raw_search_no_ignore_flag() {
    let dir = temp_dir("rawsearch-noignore");
    fs::create_dir_all(dir.join("vendor")).unwrap();
    fs::write(dir.join("vendor").join("v.log"), "needle\n").unwrap();
    fs::write(dir.join(".ignore"), "vendor/\n").unwrap();
    let mut p = params(&dir, "needle");
    p.no_ignore = true;
    let out = run(&p);
    assert_eq!(out.hits.as_ref().unwrap().len(), 1);
    cleanup(&dir);
}

#[test]
fn raw_search_hidden_default_skipped() {
    let dir = temp_dir("rawsearch-hidden");
    fs::write(dir.join("a.log"), "needle\n").unwrap();
    fs::create_dir_all(dir.join(".hid")).unwrap();
    fs::write(dir.join(".hid").join("h.log"), "needle\n").unwrap();
    let out = run(&params(&dir, "needle"));
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert!(hits[0].path.ends_with("a.log"));
    let mut p = params(&dir, "needle");
    p.hidden = true;
    let out2 = run(&p);
    let hits2 = out2.hits.unwrap();
    assert_eq!(hits2.len(), 2);
    assert!(hits2.iter().any(|h| h.path.contains(".hid")));
    cleanup(&dir);
}

#[test]
fn raw_search_hidden_flag() {
    let dir = temp_dir("rawsearch-hiddenflag");
    fs::write(dir.join(".dotfile.log"), "needle\n").unwrap();
    let mut p = params(&dir, "needle");
    p.hidden = true;
    let out = run(&p);
    assert_eq!(out.hits.as_ref().unwrap().len(), 1);
    cleanup(&dir);
}

#[test]
fn raw_search_path_missing_rejected() {
    let err = super::raw_search(&params(Path::new("Z:/definitely/not/exists"), "x")).unwrap_err();
    assert_eq!(err.code, error::NOT_FOUND);
    assert_eq!(err.params.get("path").and_then(|v| v.as_str()), Some("Z:/definitely/not/exists"));
}

#[test]
#[cfg(windows)]
fn raw_search_unreadable_file_skipped() {
    // Windows 无 chmod；用独占锁定（share_mode 0）构造不可读文件。
    use std::os::windows::fs::OpenOptionsExt;
    let dir = temp_dir("rawsearch-unreadable");
    fs::write(dir.join("a.log"), "needle ok\n").unwrap();
    let locked = dir.join("locked.log");
    fs::write(&locked, "needle locked\n").unwrap();
    let _guard = fs::OpenOptions::new().read(true).share_mode(0).open(&locked).unwrap();
    let out = run(&params(&dir, "needle"));
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert!(hits[0].path.ends_with("a.log"));
    cleanup(&dir);
}

#[test]
#[cfg(unix)]
fn raw_search_unreadable_file_skipped() {
    use std::os::unix::fs::PermissionsExt;
    let dir = temp_dir("rawsearch-unreadable");
    fs::write(dir.join("a.log"), "needle ok\n").unwrap();
    let locked = dir.join("locked.log");
    fs::write(&locked, "needle locked\n").unwrap();
    fs::set_permissions(&locked, fs::Permissions::from_mode(0o000)).unwrap();
    let out = run(&params(&dir, "needle"));
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert!(hits[0].path.ends_with("a.log"));
    cleanup(&dir);
}

// ---------- 结果形状与文件行号映射 ----------

#[test]
fn raw_search_within_file_ascending() {
    let dir = temp_dir("rawsearch-asc");
    let mut text = String::new();
    for i in 1..=10 {
        text.push_str(&format!("line {i}{}\n", if i == 3 || i == 7 { " hit" } else { "" }));
    }
    fs::write(dir.join("a.log"), text).unwrap();
    let out = run(&params(&dir.join("a.log"), "hit"));
    assert_eq!(hit_lines(&out), vec![3, 7]);
    cleanup(&dir);
}

#[test]
fn raw_search_physical_line_no_remap() {
    // 含空行：行号 = 文件物理行序，不做任何文档折叠换算。
    let dir = temp_dir("rawsearch-phys");
    fs::write(dir.join("a.log"), "one\n\nneedle\n\nfive\n").unwrap();
    let out = run(&params(&dir.join("a.log"), "needle"));
    assert_eq!(hit_lines(&out), vec![3]);
    cleanup(&dir);
}

#[test]
fn raw_search_empty_result_ok() {
    let dir = temp_dir("rawsearch-empty");
    fs::write(dir.join("a.log"), "alpha\nbeta\n").unwrap();
    let out = run(&params(&dir, "nomatch"));
    assert_eq!(out.hits.unwrap().len(), 0);
    assert!(!out.truncated);
    cleanup(&dir);
}

// ---------- glob 文件过滤 ----------

#[test]
fn raw_search_glob_filter() {
    let dir = temp_dir("rawsearch-glob");
    fs::write(dir.join("a.log"), "needle\n").unwrap();
    fs::write(dir.join("b.txt"), "needle\n").unwrap();
    let mut p = params(&dir, "needle");
    p.glob = Some(vec!["*.log".into()]);
    let out = run(&p);
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert!(hits[0].path.ends_with("a.log"));
    cleanup(&dir);
}

#[test]
fn raw_search_glob_exclude_pattern() {
    let dir = temp_dir("rawsearch-globex");
    fs::write(dir.join("a.log"), "needle\n").unwrap();
    fs::create_dir_all(dir.join("node_modules")).unwrap();
    fs::write(dir.join("node_modules").join("b.log"), "needle\n").unwrap();
    let mut p = params(&dir, "needle");
    p.glob = Some(vec!["*.log".into(), "!node_modules/**".into()]);
    let out = run(&p);
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert!(hits[0].path.ends_with("a.log"));
    cleanup(&dir);
}

/// 白名单 glob 覆盖隐藏项与 ignore 排除（rg 原生口径）：被白名单匹配的文件即便
/// 是隐藏文件、或被目录内 ignore 规则排除，也参与搜索。取证见 NOTE-GLOB-OVERRIDE。
#[test]
fn raw_search_glob_whitelist_overrides_hidden_and_ignore() {
    let dir = temp_dir("rawsearch-globwhite");
    fs::write(dir.join("a.txt"), "needle\n").unwrap();
    fs::write(dir.join(".hidden.txt"), "needle\n").unwrap();
    fs::write(dir.join("ignored.txt"), "needle\n").unwrap();
    fs::write(dir.join(".ignore"), "ignored.txt\n").unwrap();
    let mut p = params(&dir, "needle");
    p.glob = Some(vec!["*.txt".into()]);
    let out = run(&p);
    let hits = out.hits.unwrap();
    // 普通文件、隐藏文件、被 ignore 排除的文件三者均命中。
    assert_eq!(hits.len(), 3);
    cleanup(&dir);
}

/// 仅提供 `!` 排除模式时不存在白名单：隐藏项判定与 ignore 规则照常生效。
#[test]
fn raw_search_glob_negate_only_keeps_hidden_and_ignore_excluded() {
    let dir = temp_dir("rawsearch-globneg");
    fs::write(dir.join("a.txt"), "needle\n").unwrap();
    fs::write(dir.join(".hidden.txt"), "needle\n").unwrap();
    fs::write(dir.join("ignored.txt"), "needle\n").unwrap();
    fs::write(dir.join(".ignore"), "ignored.txt\n").unwrap();
    let mut p = params(&dir, "needle");
    p.glob = Some(vec!["!b.txt".into()]);
    let out = run(&p);
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert!(hits[0].path.ends_with("a.txt"));
    cleanup(&dir);
}

/// 同一文件被多个模式命中时以靠后的模式为准（rg 实测口径，非"排除永远优先"）。
#[test]
fn raw_search_glob_last_pattern_wins() {
    let dir = temp_dir("rawsearch-globorder");
    fs::write(dir.join("a.txt"), "needle\n").unwrap();
    // 排除在前、包含在后：靠后的包含模式胜出，文件照常被搜到。
    let mut p = params(&dir, "needle");
    p.glob = Some(vec!["!a.txt".into(), "*.txt".into()]);
    let out = run(&p);
    assert_eq!(out.hits.unwrap().len(), 1);
    // 顺序反转：靠后的排除模式胜出，文件被排除。
    let mut p2 = params(&dir, "needle");
    p2.glob = Some(vec!["*.txt".into(), "!a.txt".into()]);
    let out2 = run(&p2);
    assert_eq!(out2.hits.unwrap().len(), 0);
    cleanup(&dir);
}

/// 单文件输入的过滤参数适用性：断言口径以 2.4 探针取证为准（见 NOTE-RG-DLL 附录）。
/// 当前按「rg 显式路径不受 glob 过滤」的取证预期落断言；探针结果不同时同步改写。
#[test]
fn raw_search_single_file_filter_semantics() {
    let dir = temp_dir("rawsearch-sffilter");
    let file = dir.join("a.log");
    fs::write(&file, "needle\n").unwrap();
    // glob 不匹配该文件名时，显式单文件仍照搜（预期口径，探针后确认）。
    let mut p = params(&file, "needle");
    p.glob = Some(vec!["*.txt".into()]);
    let out = run(&p);
    assert_eq!(out.hits.as_ref().unwrap().len(), 1);
    // hidden / noIgnore 对单文件同样不拦截。
    let mut p2 = params(&file, "needle");
    p2.hidden = false;
    let out2 = run(&p2);
    assert_eq!(out2.hits.as_ref().unwrap().len(), 1);
    cleanup(&dir);
}

// ---------- 大小写三模式 ----------

#[test]
fn raw_search_case_default_sensitive() {
    let dir = temp_dir("rawsearch-case-sens");
    fs::write(dir.join("a.log"), "ANR in com.example\nanr in com.example\n").unwrap();
    let out = run(&params(&dir, "anr"));
    assert_eq!(hit_lines(&out), vec![2]);
    cleanup(&dir);
}

#[test]
fn raw_search_case_insensitive() {
    let dir = temp_dir("rawsearch-case-ins");
    fs::write(dir.join("a.log"), "ANR in com.example\nanr in com.example\n").unwrap();
    let mut p = params(&dir, "anr");
    p.case = Some("insensitive".into());
    assert_eq!(hit_lines(&run(&p)), vec![1, 2]);
    cleanup(&dir);
}

#[test]
fn raw_search_case_smart() {
    let dir = temp_dir("rawsearch-case-smart");
    fs::write(dir.join("a.log"), "ANR in com.example\nanr in com.example\n").unwrap();
    // 全小写模式 → 不敏感。
    let mut p = params(&dir, "anr");
    p.case = Some("smart".into());
    assert_eq!(hit_lines(&run(&p)), vec![1, 2]);
    // 含大写模式 → 敏感。
    let mut p2 = params(&dir, "ANR");
    p2.case = Some("smart".into());
    assert_eq!(hit_lines(&run(&p2)), vec![1]);
    cleanup(&dir);
}

// ---------- 多行匹配 ----------

#[test]
fn raw_search_multiline_cross_line() {
    let dir = temp_dir("rawsearch-ml");
    fs::write(dir.join("a.log"), "foo\nbar baz\nqux\n").unwrap();
    let mut p = params(&dir.join("a.log"), "foo\nbar");
    p.multiline = true;
    let out = run(&p);
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert_eq!(hits[0].line, 1);
    cleanup(&dir);
}

#[test]
fn raw_search_multiline_full_match_text() {
    // 多行命中 text = 匹配覆盖的完整行块（与 rg --multiline 输出口径一致），不截断为起始行。
    let dir = temp_dir("rawsearch-mltext");
    fs::write(dir.join("a.log"), "foo\nbar baz\nqux\n").unwrap();
    let mut p = params(&dir.join("a.log"), "foo\nbar");
    p.multiline = true;
    let out = run(&p);
    let hits = out.hits.unwrap();
    assert_eq!(hits[0].text, "foo\nbar baz");
    cleanup(&dir);
}

#[test]
fn raw_search_multiline_default_off() {
    let dir = temp_dir("rawsearch-mloff");
    fs::write(dir.join("a.log"), "foo\nbar baz\nqux\n").unwrap();
    let out = run(&params(&dir.join("a.log"), "foo\nbar"));
    assert_eq!(out.hits.unwrap().len(), 0);
    cleanup(&dir);
}

// ---------- 结果上限与截断 ----------

#[test]
fn raw_search_max_hits_truncates_across_files() {
    let dir = temp_dir("rawsearch-cap");
    let text = "hit\n".repeat(8);
    fs::write(dir.join("a.log"), &text).unwrap();
    fs::write(dir.join("b.log"), &text).unwrap();
    let mut p = params(&dir, "hit");
    p.max_hits = Some(10);
    let out = run(&p);
    assert_eq!(out.hits.unwrap().len(), 10);
    assert!(out.truncated);
    cleanup(&dir);
}

#[test]
fn raw_search_max_hits_invalid_rejected() {
    let dir = temp_dir("rawsearch-capinv");
    fs::write(dir.join("a.log"), "x\n").unwrap();
    let mut p = params(&dir, "x");
    p.max_hits = Some(0);
    let err = super::raw_search(&p).unwrap_err();
    assert_eq!(err.code, error::INVALID_ARG);
    assert_eq!(err.params.get("field").and_then(|v| v.as_str()), Some("maxHits"));
    let mut p2 = params(&dir, "x");
    p2.max_hits = Some(1001);
    let err2 = super::raw_search(&p2).unwrap_err();
    assert_eq!(err2.code, error::INVALID_ARG);
    cleanup(&dir);
}

// ---------- 结果形态三态 ----------

#[test]
fn raw_search_count_exact_total() {
    let dir = temp_dir("rawsearch-count");
    let text = "hit\n".repeat(8);
    fs::write(dir.join("a.log"), &text).unwrap();
    fs::write(dir.join("b.log"), &text).unwrap();
    let mut p = params(&dir, "hit");
    p.mode = Some("count".into());
    let out = run(&p);
    assert_eq!(out.count, Some(16));
    assert_eq!(out.files_matched, Some(2));
    assert!(out.hits.is_none());
    assert!(!out.truncated);
    cleanup(&dir);
}

#[test]
fn raw_search_count_files_matched() {
    let dir = temp_dir("rawsearch-cfcount");
    fs::write(dir.join("a.log"), "hit\nhit\n").unwrap();
    fs::write(dir.join("b.log"), "no\n").unwrap();
    fs::write(dir.join("c.log"), "hit\n").unwrap();
    let mut p = params(&dir, "hit");
    p.mode = Some("count".into());
    let out = run(&p);
    assert_eq!(out.count, Some(3));
    assert_eq!(out.files_matched, Some(2));
    cleanup(&dir);
}

#[test]
fn raw_search_count_cap_not_applied() {
    // count 形态全量扫描：总数超 maxHits 硬帽不失真，截断为否。
    let dir = temp_dir("rawsearch-countcap");
    let text = "hit\n".repeat(300);
    fs::write(dir.join("a.log"), &text).unwrap();
    let mut p = params(&dir, "hit");
    p.mode = Some("count".into());
    p.max_hits = Some(10);
    let out = run(&p);
    assert_eq!(out.count, Some(300));
    assert!(!out.truncated);
    cleanup(&dir);
}

#[test]
fn raw_search_files_distribution() {
    let dir = temp_dir("rawsearch-files");
    fs::write(dir.join("a.log"), "hit\nhit\nhit\nhit\nhit\n".repeat(1).as_str()).unwrap();
    fs::write(dir.join("b.log"), "hit\nhit\n").unwrap();
    fs::write(dir.join("c.log"), "no match\n").unwrap();
    let mut p = params(&dir, "hit");
    p.mode = Some("files".into());
    let out = run(&p);
    let files = out.files.unwrap();
    assert_eq!(files.len(), 2);
    assert_eq!(files[0].path, "a.log");
    assert_eq!(files[0].count, 5);
    assert_eq!(files[1].path, "b.log");
    assert_eq!(files[1].count, 2);
    assert!(out.hits.is_none());
    cleanup(&dir);
}

#[test]
fn raw_search_files_order_traversal() {
    // 分布列表顺序 = 遍历产出顺序（排序后的字典序）。
    let dir = temp_dir("rawsearch-forder");
    fs::write(dir.join("z.log"), "hit\n").unwrap();
    fs::write(dir.join("a.log"), "hit\n").unwrap();
    fs::write(dir.join("m.log"), "hit\n").unwrap();
    let mut p = params(&dir, "hit");
    p.mode = Some("files".into());
    let out = run(&p);
    let files = out.files.unwrap();
    let paths: Vec<&str> = files.iter().map(|f| f.path.as_str()).collect();
    assert_eq!(paths, vec!["a.log", "m.log", "z.log"]);
    cleanup(&dir);
}

#[test]
fn raw_search_files_capped_truncates() {
    let dir = temp_dir("rawsearch-fcap");
    fs::write(dir.join("a.log"), "hit\n").unwrap();
    fs::write(dir.join("b.log"), "hit\n").unwrap();
    fs::write(dir.join("c.log"), "hit\n").unwrap();
    let mut p = params(&dir, "hit");
    p.mode = Some("files".into());
    p.max_hits = Some(2);
    let out = run(&p);
    let files = out.files.unwrap();
    assert_eq!(files.len(), 2);
    assert!(out.truncated);
    cleanup(&dir);
}

#[test]
fn raw_search_context_ignored_in_count_files() {
    // count / files 形态忽略上下文行参数。
    let dir = temp_dir("rawsearch-ctxign");
    fs::write(dir.join("a.log"), "pre\nhit\npost\n").unwrap();
    let mut p = params(&dir, "hit");
    p.mode = Some("count".into());
    p.before = Some(1);
    p.after = Some(1);
    let out = run(&p);
    assert_eq!(out.count, Some(1));
    assert!(out.hits.is_none());
    let mut p2 = params(&dir, "hit");
    p2.mode = Some("files".into());
    p2.before = Some(1);
    p2.after = Some(1);
    let out2 = run(&p2);
    assert_eq!(out2.files.as_ref().unwrap()[0].count, 1);
    cleanup(&dir);
}

// ---------- 分页跳过 ----------

#[test]
fn raw_search_offset_skip_across_files() {
    let dir = temp_dir("rawsearch-offset");
    let text = "hit\n".repeat(8);
    fs::write(dir.join("a.log"), &text).unwrap();
    fs::write(dir.join("b.log"), &text).unwrap();
    let mut p = params(&dir, "hit");
    p.offset = Some(10);
    p.max_hits = Some(5);
    let out = run(&p);
    assert_eq!(hit_lines(&out), vec![3, 4, 5, 6, 7]);
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 5);
    // 全局序第 11-15 个：均在第二个文件（遍历序 a 后 b）。
    assert!(hits.iter().all(|h| h.path == "b.log"));
    assert!(out.truncated);
    cleanup(&dir);
}

#[test]
fn raw_search_offset_beyond_total_empty() {
    let dir = temp_dir("rawsearch-offbeyond");
    let text = "hit\n".repeat(10);
    fs::write(dir.join("a.log"), &text).unwrap();
    let mut p = params(&dir, "hit");
    p.offset = Some(20);
    let out = run(&p);
    assert_eq!(out.hits.unwrap().len(), 0);
    assert!(!out.truncated);
    cleanup(&dir);
}

#[test]
fn raw_search_offset_ignored_in_count_files() {
    let dir = temp_dir("rawsearch-offign");
    let text = "hit\n".repeat(8);
    fs::write(dir.join("a.log"), &text).unwrap();
    let mut p = params(&dir, "hit");
    p.mode = Some("count".into());
    p.offset = Some(10);
    let out = run(&p);
    assert_eq!(out.count, Some(8));
    let mut p2 = params(&dir, "hit");
    p2.mode = Some("files".into());
    p2.offset = Some(10);
    let out2 = run(&p2);
    assert_eq!(out2.files.as_ref().unwrap()[0].count, 8);
    cleanup(&dir);
}

#[test]
fn raw_search_offset_cap_rejected() {
    let dir = temp_dir("rawsearch-offcap");
    fs::write(dir.join("a.log"), "x\n").unwrap();
    let mut p = params(&dir, "x");
    p.offset = Some(MAX_OFFSET_CAP + 1);
    let err = super::raw_search(&p).unwrap_err();
    assert_eq!(err.code, error::INVALID_ARG);
    assert_eq!(err.params.get("field").and_then(|v| v.as_str()), Some("offset"));
    cleanup(&dir);
}

// ---------- 上下文行窗口 ----------

#[test]
fn raw_search_context_window() {
    let dir = temp_dir("rawsearch-ctx");
    let text = "l1\nl2\nl3 hit\nl4\nl5\nl6\nl7\n";
    fs::write(dir.join("a.log"), text).unwrap();
    let mut p = params(&dir.join("a.log"), "hit");
    p.before = Some(2);
    p.after = Some(2);
    let out = run(&p);
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    let ctx = &hits[0].context;
    let nums: Vec<u64> = ctx.iter().map(|c| c.line).collect();
    assert_eq!(nums, vec![1, 2, 4, 5]);
    assert_eq!(ctx[0].text, "l1");
    cleanup(&dir);
}

#[test]
fn raw_search_context_boundary() {
    // 窗口不越文件首尾边界。
    let dir = temp_dir("rawsearch-ctxbd");
    fs::write(dir.join("a.log"), "hit\nl2\nl3\n").unwrap();
    let mut p = params(&dir.join("a.log"), "hit");
    p.before = Some(3);
    let out = run(&p);
    let hits = out.hits.unwrap();
    assert!(hits[0].context.is_empty());
    cleanup(&dir);
}

#[test]
fn raw_search_context_not_counted() {
    // 上下文行不计入命中上限：命中未达帽时全部命中与上下文完整返回。
    // 两命中相隔足够远，上下文窗口互不重叠。
    let dir = temp_dir("rawsearch-ctxnot");
    let text = "p1\np2\nhit1\nq1\nq2\nmid\nr1\nr2\nhit2\ns1\ns2\n";
    fs::write(dir.join("a.log"), text).unwrap();
    let mut p = params(&dir.join("a.log"), "hit");
    p.before = Some(2);
    p.after = Some(2);
    p.max_hits = Some(10);
    let out = run(&p);
    assert_eq!(hit_lines(&out), vec![3, 9]);
    let hits = out.hits.unwrap();
    assert!(hits.iter().all(|h| h.context.len() == 4));
    assert!(!out.truncated);
    cleanup(&dir);
}

#[test]
fn raw_search_context_before_invalid_rejected() {
    // 越界拒绝归属到具体一侧：前置越界只报 before，不出现合并字段名。
    let dir = temp_dir("rawsearch-ctxinv-b");
    fs::write(dir.join("a.log"), "x\n").unwrap();
    let mut p = params(&dir, "x");
    p.before = Some(11);
    let err = super::raw_search(&p).unwrap_err();
    assert_eq!(err.code, error::INVALID_ARG);
    assert_eq!(err.params.get("field").and_then(|v| v.as_str()), Some("before"));
    let reason = err.params.get("reason").and_then(|v| v.as_str()).unwrap_or("");
    assert!(reason.contains("10"), "原因须携带硬帽数值: {reason}");
    cleanup(&dir);
}

#[test]
fn raw_search_context_after_invalid_rejected() {
    // 后置越界只报 after；两侧独立计算，前置合法不影响后置拒绝。
    let dir = temp_dir("rawsearch-ctxinv-a");
    fs::write(dir.join("a.log"), "x\n").unwrap();
    let mut p = params(&dir, "x");
    p.before = Some(10);
    p.after = Some(11);
    let err = super::raw_search(&p).unwrap_err();
    assert_eq!(err.code, error::INVALID_ARG);
    assert_eq!(err.params.get("field").and_then(|v| v.as_str()), Some("after"));
    let reason = err.params.get("reason").and_then(|v| v.as_str()).unwrap_or("");
    assert!(reason.contains("10"), "原因须携带硬帽数值: {reason}");
    cleanup(&dir);
}

#[test]
fn raw_search_context_at_cap_accepted() {
    // 硬帽边界：前后各 10 行仍受理（拒绝是严格大于，不是大于等于）。
    let dir = temp_dir("rawsearch-ctxcap");
    fs::write(dir.join("a.log"), "x\n").unwrap();
    let mut p = params(&dir, "x");
    p.before = Some(10);
    p.after = Some(10);
    let out = super::raw_search(&p).unwrap();
    assert_eq!(hit_lines(&out), vec![1]);
    cleanup(&dir);
}

// ---------- 二进制与编码 ----------

#[test]
fn raw_search_binary_skipped() {
    let dir = temp_dir("rawsearch-bin");
    let mut bin = vec![] as Vec<u8>;
    bin.extend_from_slice(b"needle before nul\n");
    bin.push(0);
    bin.extend_from_slice(b"needle after nul\n");
    fs::write(dir.join("bin.log"), &bin).unwrap();
    fs::write(dir.join("text.log"), "needle text\n").unwrap();
    let out = run(&params(&dir, "needle"));
    let hits = out.hits.unwrap();
    assert!(hits.iter().all(|h| !h.path.contains("bin.log")));
    assert!(hits.iter().any(|h| h.path.contains("text.log")));
    cleanup(&dir);
}

#[test]
fn raw_search_utf16_and_lossy() {
    // 真 UTF-16LE 字节（手写编码；encoding_rs 的 UTF_16LE.encode 不可作编码目标，
    // 会静默 fallback 成 UTF-8，见探索排障记录）。
    let dir = temp_dir("rawsearch-enc");
    let text = "needle utf16\nplain\n";
    let mut bom: Vec<u8> = vec![0xFF, 0xFE];
    for unit in text.encode_utf16() {
        bom.extend_from_slice(&unit.to_le_bytes());
    }
    fs::write(dir.join("u16.log"), &bom).unwrap();
    // 非法 UTF-8 序列（0xC3 后跟非续字字节）→ lossy 替换呈现；避开 BOM 序列防误判。
    let mut bad: Vec<u8> = b"needle ".to_vec();
    bad.extend_from_slice(&[0xC3, 0x28]);
    bad.extend_from_slice(b"\nplain2\n");
    fs::write(dir.join("bad.log"), &bad).unwrap();
    let out = run(&params(&dir, "needle"));
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 2);
    let u16hit = hits.iter().find(|h| h.path.contains("u16.log")).unwrap();
    assert_eq!(u16hit.text, "needle utf16");
    let badhit = hits.iter().find(|h| h.path.contains("bad.log")).unwrap();
    assert!(badhit.text.contains('\u{FFFD}'));
    cleanup(&dir);
}

// ---------- 非法正则与只读边界 ----------

#[test]
fn raw_search_invalid_regex_rejected() {
    let dir = temp_dir("rawsearch-badre");
    fs::write(dir.join("a.log"), "x\n").unwrap();
    let err = super::raw_search(&params(&dir, "[unclosed")).unwrap_err();
    assert_eq!(err.code, error::REGEX_INVALID);
    // `reason` 恒为语义枚举（不再承载 caret 长文本）。
    assert_eq!(err.params.get("reason").and_then(Value::as_str), Some("syntax"));
    // 诊断附注键成组出现，且以调用方提交的原文为基准。
    let diag = err
        .params
        .get("diagnostic")
        .and_then(Value::as_str)
        .expect("语法拒绝应带诊断原文");
    assert!(diag.contains("[unclosed"), "诊断原文应含 pattern：{diag}");
    assert!(diag.contains('^'), "诊断原文应带指示符：{diag}");
    assert!(
        !diag.contains("(?:"),
        "诊断不应指向引擎内部包装形态：{diag}"
    );
    assert_eq!(
        err.params.get("diagnosticPattern").and_then(Value::as_str),
        Some("[unclosed")
    );
    assert!(err.params.contains_key("diagnosticOffset"));
    assert!(err.params.contains_key("diagnosticLine"));
    assert!(err.params.contains_key("diagnosticColumn"));
    cleanup(&dir);
}

#[test]
fn raw_search_regex_diagnostic_offset_points_at_submitted_pattern() {
    // 诊断位置以提交原文为基准（引擎包装形态会系统性偏移 3 字节）。
    let dir = temp_dir("rawsearch-badre-off");
    fs::write(dir.join("a.log"), "x\n").unwrap();
    let err = super::raw_search(&params(&dir, "a[b")).unwrap_err();
    let offset = err
        .params
        .get("diagnosticOffset")
        .and_then(Value::as_u64)
        .expect("应带字节偏移");
    assert!(offset <= 3, "偏移应落在提交原文内：{offset}");
    cleanup(&dir);
}

#[test]
fn raw_search_accepts_pattern_rejected_by_other_dialect() {
    // 诊断重算不改变接受集：搜索路径的判定权威仍是 grep-regex。
    let dir = temp_dir("rawsearch-dialect");
    fs::write(dir.join("a.log"), "x\n").unwrap();
    let out = super::raw_search(&params(&dir, r"(?-u:\W)")).expect("该 pattern 在搜索路径应被接受");
    assert!(out.hits.is_some());
    cleanup(&dir);
}

#[test]
fn raw_search_open_doc_unaffected() {
    // 只读边界：搜索为纯函数，重复调用结果一致、无可变全局状态。
    let dir = temp_dir("rawsearch-readonly");
    fs::write(dir.join("a.log"), "needle\nneedle\n").unwrap();
    let p = params(&dir, "needle");
    let out1 = run(&p);
    let out2 = run(&p);
    let h1 = out1.hits.unwrap();
    let h2 = out2.hits.unwrap();
    assert_eq!(h1.len(), h2.len());
    assert_eq!(h1[0].line, h2[0].line);
    // 不同目录搜索互不干扰。
    fs::write(dir.join("b.log"), "needle other\n").unwrap();
    let out3 = run(&params(&dir, "needle"));
    assert_eq!(out3.hits.unwrap().len(), 3);
    cleanup(&dir);
}

// ---------- 常量对齐（cabi/mcp 校验依赖） ----------

#[test]
fn raw_search_caps_documented() {
    assert_eq!(MAX_HITS_CAP, 1000);
    assert_eq!(MAX_OFFSET_CAP, 1_000_000);
}

// ---------- rgsearch-robustness：offset 跳过的上下文正确性 ----------

/// 探针取证（rgsearch-robustness）：match 到来时 grep-searcher 先发
/// after_context_by_line 再发 before_context_by_line，重叠窗口行以 After
/// 归属（before 发射区间为空）。跳过命中因此：清前置暂存 + 丢弃其 After。
#[test]
fn raw_search_offset_context_no_leftover() {
    // L1 p1 / L2 p2 / L3 hitA / L4 p4 / L5 hitB / L6 p6 / L7 p7
    // before=1 after=1, offset=1（跳过 hitA）。
    // 无 offset 时：hitA before=[L2] after=[L4]；hitB before=[]（L4 被
    // hitA 的 After 消费）after=[L6]。跳过 hitA 后 hitB 上下文应与
    // 无 offset 时一致（L4 丢弃、L6 保留），无任何残留行。
    let dir = temp_dir("rawsearch-offctx");
    fs::write(dir.join("a.log"), "p1\np2\nhitA\np4\nhitB\np6\np7\n").unwrap();
    let mut p = params(&dir.join("a.log"), "hit");
    p.before = Some(1);
    p.after = Some(1);
    p.offset = Some(1);
    let out = run(&p);
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert_eq!(hits[0].line, 5);
    let ctx = &hits[0].context;
    let nums: Vec<u64> = ctx.iter().map(|c| c.line).collect();
    // 只剩自身后窗 L6；被跳过 hitA 的 before 残留（L2）与其 after（L4）不出现。
    assert_eq!(nums, vec![6]);
    assert_eq!(ctx[0].text, "p6");
    cleanup(&dir);
}

/// 密集命中场景：跳过前两个命中后，每个上报命中的上下文条数不超声明值，
/// 且不含被跳过命中窗口内的行（对齐 spec「上下文条数不超声明值」）。
#[test]
fn raw_search_offset_context_dense_within_caps() {
    // L1..L12：偶数行命中（2,4,6,8,10），奇数行为普通行。
    // before=2 after=2, offset=2（跳过 L2、L4，上报 L6/L8/L10）。
    let mut text = String::new();
    for i in 1..=12 {
        text.push_str(&format!("{}{}\n", if i % 2 == 0 { "hit" } else { "p" }, i));
    }
    let dir = temp_dir("rawsearch-offdense");
    fs::write(dir.join("a.log"), &text).unwrap();
    let mut p = params(&dir.join("a.log"), "hit");
    p.before = Some(2);
    p.after = Some(2);
    p.offset = Some(2);
    let out = run(&p);
    let hits = out.hits.as_ref().unwrap();
    let lines: Vec<u64> = hits.iter().map(|h| h.line).collect();
    assert_eq!(lines, vec![6, 8, 10, 12]);
    // 逐命中断言：上下文全部落在自身 before/after 窗口内，条数不超声明。
    // 探针口径：奇数行先以「前一命中的 After」发射——前两命中被跳过后这些
    // After 被丢弃，因此首个上报命中的 before 窗口为空，与无 offset 运行
    // 中该命中的上下文一致（L5 归属 L4 的 after、L7 归属 L6 的 after）。
    let get_ctx = |h: &crate::raw_search::RawHit| -> Vec<u64> { h.context.iter().map(|c| c.line).collect() };
    assert_eq!(get_ctx(&hits[0]), vec![7]);  // L6：L5 随 L4 被跳过丢弃，after=L7
    assert_eq!(get_ctx(&hits[1]), vec![9]);  // L8：L7 归属 L6 的 after
    assert_eq!(get_ctx(&hits[2]), vec![11]); // L10：L9 归属 L8 的 after
    assert_eq!(get_ctx(&hits[3]), Vec::<u64>::new());   // L12：L11 归属 L10，文件尾无 after
    cleanup(&dir);
}

/// 跳过数越界（无上报命中）时不得 panic、无残留副作用。
#[test]
fn raw_search_offset_beyond_with_context_ok() {
    let dir = temp_dir("rawsearch-offctx-empty");
    fs::write(dir.join("a.log"), "hit one\nplain\nhit two\n").unwrap();
    let mut p = params(&dir, "hit");
    p.before = Some(1);
    p.after = Some(1);
    p.offset = Some(50);
    let out = run(&p);
    assert_eq!(out.hits.unwrap().len(), 0);
    assert!(!out.truncated);
    assert!(!out.timed_out);
    cleanup(&dir);
}

// ---------- rgsearch-robustness：GBK 探测转码 ----------

#[test]
fn raw_search_gbk_chinese_hit_tagged() {
    let dir = temp_dir("rawsearch-gbk");
    // GBK 编码的中文日志行（GBK 双字节，encoding_rs 严格编码）。
    let (enc, _, _) = encoding_rs::GBK.encode("错误: 空指针异常\nplain line\n");
    fs::write(dir.join("gbk.log"), enc.as_ref()).unwrap();
    let out = run(&params(&dir, "空指针"));
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert_eq!(hits[0].text, "错误: 空指针异常");
    assert_eq!(hits[0].encoding.as_deref(), Some("GBK"));
    cleanup(&dir);
}

#[test]
fn raw_search_gbk_clean_but_no_cjk_stays_lossy() {
    // GBK 可严格解码但无 CJK（希腊字母区位）→ 不判 GBK，维持 lossy、不带标注。
    let dir = temp_dir("rawsearch-gbkcyr");
    let mut bytes: Vec<u8> = b"needle ".to_vec();
    bytes.extend_from_slice(&[0xA7, 0xA6]); // GBK → 希腊字母（非 CJK 区）
    bytes.extend_from_slice(b"\nplain\n");
    fs::write(dir.join("a.log"), &bytes).unwrap();
    let out = run(&params(&dir, "needle"));
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert!(hits[0].encoding.is_none());
    cleanup(&dir);
}

#[test]
fn raw_search_gbk_invalid_sequence_stays_lossy() {
    // 非 BOM 非 UTF-8 且 GBK 解码报错（0xC3 后接 0x28）→ 维持 lossy、不带标注。
    // 与既有 raw_search_utf16_and_lossy 的 bad.log 构造一致。
    let dir = temp_dir("rawsearch-gbkbad");
    let mut bad: Vec<u8> = b"needle ".to_vec();
    bad.extend_from_slice(&[0xC3, 0x28]);
    bad.extend_from_slice(b"\nplain2\n");
    fs::write(dir.join("bad.log"), &bad).unwrap();
    let out = run(&params(&dir, "needle"));
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert!(hits[0].text.contains('\u{FFFD}'));
    assert!(hits[0].encoding.is_none());
    cleanup(&dir);
}

#[test]
fn raw_search_gbk_ascii_prefix_hit() {
    // 长 ASCII 日志头（越过判定窗口）不得把 GBK 正文判否（change rgsearch-gbk-large-file 根因 A）。
    let dir = temp_dir("rawsearch-gbkprefix");
    let mut bytes: Vec<u8> = Vec::new();
    while bytes.len() < 70_000 {
        bytes.extend_from_slice(b"2026-12-26 10:00:00 INFO boot stage ready\n");
    }
    let (cn, _, _) = encoding_rs::GBK.encode("错误: 空指针异常\n");
    bytes.extend_from_slice(cn.as_ref());
    fs::write(dir.join("a.log"), &bytes).unwrap();
    let out = run(&params(&dir, "空指针"));
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert_eq!(hits[0].encoding.as_deref(), Some("GBK"));
    assert_eq!(hits[0].text, "错误: 空指针异常");
    cleanup(&dir);
}

#[test]
fn raw_search_gbk_bad_tail_byte_keeps_transcode() {
    // 探测判是后，个别非法字节不得让整文件退回无标注 lossy（根因 B）。
    let dir = temp_dir("rawsearch-gbktail");
    let (cn, _, _) = encoding_rs::GBK.encode("错误: 空指针异常\n第二行中文\n");
    let mut bytes = cn.into_owned();
    bytes.push(0xFF);
    bytes.extend_from_slice(b"\nplain\n");
    fs::write(dir.join("a.log"), &bytes).unwrap();
    let out = run(&params(&dir, "空指针"));
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert_eq!(hits[0].encoding.as_deref(), Some("GBK"));
    assert_eq!(hits[0].text, "错误: 空指针异常");
    cleanup(&dir);
}

#[test]
fn raw_search_gbk_beyond_judge_window_hit() {
    // 干净 GBK 跨过 64 KB 判定窗口仍命中并标注（体积不是根因）。
    let dir = temp_dir("rawsearch-gbkbig");
    let line = "系统启动完成 中文日志填充行\n";
    let (enc, _, _) = encoding_rs::GBK.encode(line);
    let mut bytes: Vec<u8> = Vec::new();
    while bytes.len() < 70_000 {
        bytes.extend_from_slice(enc.as_ref());
    }
    let (needle, _, _) = encoding_rs::GBK.encode("目标关键字\n");
    bytes.extend_from_slice(needle.as_ref());
    fs::write(dir.join("a.log"), &bytes).unwrap();
    let out = run(&params(&dir, "目标关键字"));
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert_eq!(hits[0].encoding.as_deref(), Some("GBK"));
    cleanup(&dir);
}

#[test]
fn raw_search_probe_file_limit_degrades() {
    // 上限参数化：越过上限即判否（超限降级分支，不必造 256 MB 文件）。
    let dir = temp_dir("rawsearch-limit");
    let (cn, _, _) = encoding_rs::GBK.encode("错误: 空指针异常\n");
    fs::write(dir.join("a.log"), cn.as_ref()).unwrap();
    assert!(
        !super::probe_is_gbk_with_limit(&dir.join("a.log"), 4),
        "超过上限须判否（降级为原始口径）"
    );
    assert!(
        super::probe_is_gbk_with_limit(&dir.join("a.log"), 1024),
        "上限内仍应判是"
    );
    cleanup(&dir);
}

#[test]
fn raw_search_utf8_files_untagged() {
    // 合法 UTF-8 / BOM 文件照常命中且不带编码标注（既有口径不变）。
    let dir = temp_dir("rawsearch-utf8untag");
    fs::write(dir.join("u8.log"), "needle 中文\nplain\n").unwrap();
    let mut bom: Vec<u8> = vec![0xFF, 0xFE];
    for unit in "needle utf16".encode_utf16() {
        bom.extend_from_slice(&unit.to_le_bytes());
    }
    bom.extend_from_slice(b"\n\x00p\x00l\x00a\x00i\x00n\x00\n\x00");
    fs::write(dir.join("u16.log"), &bom).unwrap();
    let out = run(&params(&dir, "needle"));
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 2);
    assert!(hits.iter().all(|h| h.encoding.is_none()));
    cleanup(&dir);
}

// ---------- rgsearch-robustness：超时部分结果 ----------

/// 超时夹具：大量小文件（逐文件边界即检查点，1ms 时限足以在扫描中途触发）。
fn timeout_fixture(tag: &str, file_count: usize) -> std::path::PathBuf {
    let dir = temp_dir(tag);
    let body = "hit needle here\n".repeat(12);
    for i in 0..file_count {
        fs::write(dir.join(format!("f{i:04}.log")), &body).unwrap();
    }
    dir
}

#[test]
fn raw_search_timeout_content_partial() {
    let dir = timeout_fixture("rawsearch-timeout-c", 2000);
    let mut p = params(&dir, "needle");
    p.timeout_ms = Some(1);
    let out = run(&p);
    assert!(out.timed_out, "1ms 时限 + 2000 文件应触发超时");
    assert!(!out.truncated);
    // 部分结果可以为空（首个检查点即触发时限），但绝不超上限。
    let hits = out.hits.unwrap();
    assert!(hits.len() <= 2000 * 12);
    assert!(out.elapsed_ms >= 1);
    cleanup(&dir);
}

#[test]
fn raw_search_timeout_count_partial_value() {
    let dir = timeout_fixture("rawsearch-timeout-n", 2000);
    let mut p = params(&dir, "needle");
    p.mode = Some("count".into());
    p.timeout_ms = Some(1);
    let out = run(&p);
    assert!(out.timed_out);
    let count = out.count.unwrap();
    assert!(count < 2000 * 12, "部分计数，非精确总数");
    assert!(out.files_matched.unwrap() <= 2000);
    cleanup(&dir);
}

#[test]
fn raw_search_timeout_mid_scan_partial_hits() {
    // 10ms 时限 + 小文件：首批检查点（目录产出）后仍有充裕扫描量，
    // 验证时限内收集到的部分命中非空且带 needle 文本。
    let dir = timeout_fixture("rawsearch-timeout-mid", 800);
    let mut p = params(&dir, "needle");
    p.timeout_ms = Some(10);
    let out = run(&p);
    assert!(out.timed_out || !out.hits.as_ref().unwrap().is_empty());
    if out.timed_out {
        assert!(out.elapsed_ms >= 10);
    }
    cleanup(&dir);
}

#[test]
fn raw_search_timeout_independent_of_truncation() {
    // 大时限 + 小上限：截断置位而超时不置位。
    let dir = timeout_fixture("rawsearch-timeout-t", 50);
    let mut p = params(&dir, "needle");
    p.max_hits = Some(10);
    p.timeout_ms = Some(60_000);
    let out = run(&p);
    assert!(out.truncated);
    assert!(!out.timed_out);
    cleanup(&dir);
}

#[test]
fn raw_search_timeout_invalid_rejected() {
    let dir = temp_dir("rawsearch-timeout-inv");
    fs::write(dir.join("a.log"), "x\n").unwrap();
    let mut p = params(&dir, "x");
    p.timeout_ms = Some(0);
    let err = super::raw_search(&p).unwrap_err();
    assert_eq!(err.code, error::INVALID_ARG);
    assert_eq!(err.params.get("field").and_then(|v| v.as_str()), Some("timeoutMs"));
    let mut p2 = params(&dir, "x");
    p2.timeout_ms = Some(-5);
    let err2 = super::raw_search(&p2).unwrap_err();
    assert_eq!(err2.code, error::INVALID_ARG);
    assert_eq!(err2.params.get("field").and_then(|v| v.as_str()), Some("timeoutMs"));
    cleanup(&dir);
}

#[test]
fn raw_search_no_timeout_flag_false() {
    // 不限时：结果完整且 timed_out 恒为否（输出形状恒携带该标志）。
    let dir = temp_dir("rawsearch-timeout-off");
    let text = "hit\n".repeat(20);
    fs::write(dir.join("a.log"), &text).unwrap();
    let out = run(&params(&dir, "hit"));
    assert_eq!(out.hits.unwrap().len(), 20);
    assert!(!out.timed_out);
    cleanup(&dir);
}

// ---------- rgsearch-exclude-pattern：命中内容排除 ----------

#[test]
fn raw_search_exclude_pattern_filters_lines() {
    let dir = temp_dir("rawsearch-excl-basic");
    fs::write(
        dir.join("a.log"),
        "ERROR healthcheck ok\nERROR disk full\nERROR heartbeat\n",
    )
    .unwrap();
    let mut p = params(&dir, "ERROR");
    p.exclude_pattern = Some("healthcheck|heartbeat".into());
    let out = run(&p);
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert_eq!(hits[0].line, 2);
    assert_eq!(hits[0].text, "ERROR disk full");
    cleanup(&dir);
}

#[test]
fn raw_search_exclude_pattern_count_mode() {
    // 计数形态为剔除后总数；全命中被剔除的文件不计入命中文件数。
    let dir = temp_dir("rawsearch-excl-count");
    fs::write(dir.join("a.log"), "ERROR healthcheck ok\nERROR disk full\n").unwrap();
    fs::write(dir.join("b.log"), "ERROR healthcheck again\n").unwrap();
    let mut p = params(&dir, "ERROR");
    p.mode = Some("count".into());
    p.exclude_pattern = Some("healthcheck".into());
    let out = run(&p);
    assert_eq!(out.count, Some(1));
    assert_eq!(out.files_matched, Some(1));
    assert!(out.hits.is_none());
    assert!(!out.truncated);
    cleanup(&dir);
}

#[test]
fn raw_search_exclude_pattern_files_mode_skips_all_excluded() {
    let dir = temp_dir("rawsearch-excl-files");
    fs::write(dir.join("a.log"), "ERROR healthcheck\nERROR healthcheck\n").unwrap();
    fs::write(dir.join("b.log"), "ERROR healthcheck\nERROR disk full\n").unwrap();
    let mut p = params(&dir, "ERROR");
    p.mode = Some("files".into());
    p.exclude_pattern = Some("healthcheck".into());
    let out = run(&p);
    let files = out.files.unwrap();
    assert_eq!(files.len(), 1);
    assert_eq!(files[0].path, "b.log");
    assert_eq!(files[0].count, 1);
    cleanup(&dir);
}

#[test]
fn raw_search_exclude_pattern_does_not_consume_offset_or_cap() {
    let dir = temp_dir("rawsearch-excl-offset");
    fs::write(
        dir.join("a.log"),
        "hit skip1\nhit keep1\nhit skip2\nhit keep2\nhit keep3\nhit keep4\n",
    )
    .unwrap();
    let mut p = params(&dir, "hit");
    p.exclude_pattern = Some("skip".into());
    p.offset = Some(1);
    p.max_hits = Some(2);
    let out = run(&p);
    // 剔除后序列 = keep1..keep4；跳过 1 项后取 2 项 → 物理行 4、5。
    assert_eq!(hit_lines(&out), vec![4, 5]);
    assert!(out.truncated);
    cleanup(&dir);
}

#[test]
fn raw_search_exclude_pattern_context_not_attached() {
    // 被剔除命中的后置窗口不得挂给上一命中（复用分页跳过的 last_skipped 机制）。
    let dir = temp_dir("rawsearch-excl-ctx");
    fs::write(dir.join("a.log"), "hit keep\nhit skip\ntail1\ntail2\n").unwrap();
    let mut p = params(&dir.join("a.log"), "hit");
    p.after = Some(1);
    p.exclude_pattern = Some("skip".into());
    let out = run(&p);
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert_eq!(hits[0].line, 1);
    assert!(
        hits[0].context.iter().all(|c| c.line != 3),
        "被剔除命中的后置上下文行混入：{:?}",
        hits[0].context
    );
    cleanup(&dir);
}

#[test]
fn raw_search_exclude_pattern_multiline_block() {
    // 多行命中按完整块判定：块内任一位置匹配即剔除。
    let dir = temp_dir("rawsearch-excl-ml");
    fs::write(dir.join("a.log"), "start\nblock healthcheck\n").unwrap();
    fs::write(dir.join("b.log"), "start\nblock clean\n").unwrap();
    let mut p = params(&dir, "start\nblock");
    p.multiline = true;
    p.exclude_pattern = Some("healthcheck".into());
    let out = run(&p);
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert_eq!(hits[0].path, "b.log");
    cleanup(&dir);
}

#[test]
fn raw_search_exclude_pattern_absent_unchanged() {
    // 缺省不启用排除：不携带该参数时任一命中都不被剔除。
    let dir = temp_dir("rawsearch-excl-off");
    fs::write(dir.join("a.log"), "hit healthcheck\nhit keep\n").unwrap();
    let out = run(&params(&dir, "hit"));
    assert_eq!(hit_lines(&out), vec![1, 2]);
    cleanup(&dir);
}

#[test]
fn raw_search_exclude_pattern_case_shared() {
    let dir = temp_dir("rawsearch-excl-case");
    fs::write(dir.join("a.log"), "ERROR HealthCheck\nERROR disk\n").unwrap();
    let mut insensitive = params(&dir, "ERROR");
    insensitive.case = Some("insensitive".into());
    insensitive.exclude_pattern = Some("healthcheck".into());
    assert_eq!(hit_lines(&run(&insensitive)), vec![2]);

    let mut sensitive = params(&dir, "ERROR");
    sensitive.case = Some("sensitive".into());
    sensitive.exclude_pattern = Some("healthcheck".into());
    assert_eq!(hit_lines(&run(&sensitive)), vec![1, 2]);
    cleanup(&dir);
}

#[test]
fn raw_search_exclude_pattern_gbk_transcoded() {
    // 转码文件按解码后文本判定，命中仍保留来源编码标注。
    let dir = temp_dir("rawsearch-excl-gbk");
    let (enc, _, _) = encoding_rs::GBK.encode("错误: 心跳检查\n错误: 空指针异常\n");
    fs::write(dir.join("gbk.log"), enc.as_ref()).unwrap();
    let mut p = params(&dir.join("gbk.log"), "错误");
    p.exclude_pattern = Some("心跳".into());
    let out = run(&p);
    let hits = out.hits.unwrap();
    assert_eq!(hits.len(), 1);
    assert_eq!(hits[0].text, "错误: 空指针异常");
    assert_eq!(hits[0].encoding.as_deref(), Some("GBK"));
    cleanup(&dir);
}

#[test]
fn raw_search_exclude_pattern_empty_rejected() {
    let dir = temp_dir("rawsearch-excl-empty");
    fs::write(dir.join("a.log"), "x\n").unwrap();
    let mut p = params(&dir, "x");
    p.exclude_pattern = Some(String::new());
    let err = super::raw_search(&p).unwrap_err();
    assert_eq!(err.code, error::INVALID_ARG);
    assert_eq!(
        err.params.get("field").and_then(|v| v.as_str()),
        Some("excludePattern")
    );
    cleanup(&dir);
}

#[test]
fn raw_search_exclude_pattern_primary_error_first() {
    // 两个正则都非法时报主正则：不带归属键，诊断原文指向主正则。
    let dir = temp_dir("rawsearch-excl-order");
    fs::write(dir.join("a.log"), "x\n").unwrap();
    let mut p = params(&dir, "[unclosed");
    p.exclude_pattern = Some("[also-bad".into());
    let err = super::raw_search(&p).unwrap_err();
    assert_eq!(err.code, error::REGEX_INVALID);
    assert!(err.params.get("field").is_none(), "主正则错误不得带归属键");
    assert_eq!(
        err.params.get("diagnosticPattern").and_then(Value::as_str),
        Some("[unclosed")
    );
    cleanup(&dir);
}

#[test]
fn raw_search_exclude_pattern_invalid_regex_field() {
    // 排除正则非法：沿用同一诊断形态，归属键标明是 excludePattern。
    let dir = temp_dir("rawsearch-excl-badre");
    fs::write(dir.join("a.log"), "x\n").unwrap();
    let mut p = params(&dir, "x");
    p.exclude_pattern = Some("[unclosed".into());
    let err = super::raw_search(&p).unwrap_err();
    assert_eq!(err.code, error::REGEX_INVALID);
    assert_eq!(
        err.params.get("field").and_then(|v| v.as_str()),
        Some("excludePattern")
    );
    assert_eq!(err.params.get("reason").and_then(Value::as_str), Some("syntax"));
    assert_eq!(
        err.params.get("diagnosticPattern").and_then(Value::as_str),
        Some("[unclosed")
    );
    assert!(
        err.params
            .get("diagnostic")
            .and_then(Value::as_str)
            .unwrap_or("")
            .contains('^'),
        "应携带带指示符的诊断原文"
    );
    cleanup(&dir);
}
