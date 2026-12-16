//! raw_search 测试（change rg-kernel-search）：spec logcore/raw-search 逐场景对齐。
//!
//! 测试目录用 `testutil::temp_dir`，用后自清；Windows 权限类场景用独占锁定构造。

use std::fs;
use std::path::Path;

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
fn raw_search_context_invalid_rejected() {
    let dir = temp_dir("rawsearch-ctxinv");
    fs::write(dir.join("a.log"), "x\n").unwrap();
    let mut p = params(&dir, "x");
    p.before = Some(11);
    let err = super::raw_search(&p).unwrap_err();
    assert_eq!(err.code, error::INVALID_ARG);
    assert_eq!(err.params.get("field").and_then(|v| v.as_str()), Some("before/after"));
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
    assert!(err.params.contains_key("reason"));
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
