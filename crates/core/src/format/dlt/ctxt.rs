//! DLT 上下文注册长短名缓存（dlt-ctxt-longname-cache design D3–D5 / D8）。
//!
//! 会话内映射由流式解码器持有；持久映射为宿主缓存目录下的固定名 JSON 文件，
//! 打开源时加载（缺失 / 不可读 / 损坏一律视为空缓存，MUST NOT 计损坏、MUST NOT
//! 影响解码），解码阶段成功完成时合并写回（读现存 + 合并本次变化键 + 临时文件
//! 改名原子替换，并发写容忍 last-wins）。该文件不属于解码产物（宿主缓存目录），
//! 不适用「解码产物关闭即删」契约。

use std::collections::HashMap;
use std::fs;
use std::io;
use std::path::{Path, PathBuf};

/// 映射键：(存储头 ECU, APID, 短名)（design D3，含 ECU 隔离不同设备短名撞车）。
pub type CtxtKey = (String, String, String);

/// 持久映射文件固定名（宿主缓存目录下，design D4/D8）。
pub const CTXT_CACHE_FILE: &str = "dlt-ctxt-names.json";

/// 键三段在 JSON 键文本中的分隔符（控制字符，不会出现在合法短名 / 长名中：
/// 注册口径拒绝含空白字符的名称，U+001F 亦非合法名称字节）。
const KEY_SEP: char = '\u{1F}';

/// 会话内映射 + 写回待办（design D2/D3/D5）。
pub struct CtxtState {
    /// 命中替换用：持久加载条目 + 会话内注册条目。
    map: HashMap<CtxtKey, String>,
    /// 本次新增 / 更新条目（写回合并源；既有键后写覆盖即更新）。
    pending: HashMap<CtxtKey, String>,
    /// 持久映射文件路径（宿主未提供缓存目录时为 None，纯会话内映射）。
    cache_path: Option<PathBuf>,
}

impl CtxtState {
    pub fn new() -> Self {
        Self {
            map: HashMap::new(),
            pending: HashMap::new(),
            cache_path: None,
        }
    }

    /// 绑定宿主缓存目录并加载持久映射（design D4：打开源时加载）。
    pub fn set_cache_dir(&mut self, dir: &Path) {
        self.cache_path = Some(dir.join(CTXT_CACHE_FILE));
        self.map = read_map_file(self.cache_path.as_deref()).unwrap_or_default();
    }

    /// 注册一条映射（同键后写覆盖，design D3；空名与含空白名已在调用方拦截）。
    pub fn register(&mut self, ecu: &str, apid: &str, short: &str, long: &str) {
        let key = (ecu.to_string(), apid.to_string(), short.to_string());
        self.map.insert(key.clone(), long.to_string());
        self.pending.insert(key, long.to_string());
    }

    /// 按键查找映射长名。
    pub fn lookup(&self, ecu: &str, apid: &str, ctid: &str) -> Option<&str> {
        self.map
            .get(&(ecu.to_string(), apid.to_string(), ctid.to_string()))
            .map(String::as_str)
    }

    /// 映射是否为空（产行替换热路径守卫：空映射零开销）。
    pub fn map_is_empty(&self) -> bool {
        self.map.is_empty()
    }

    /// 本次待写回条目数（测试断言用）。
    pub fn pending_len(&self) -> usize {
        self.pending.len()
    }

    /// 合并写回（design D5：解码阶段成功完成时调用；取消 / 失败不调用）。
    /// 读现存文件 + 合并本次新增 / 更新键 + 临时文件改名原子替换；未绑定缓存目录
    /// 或无待写条目为 no-op。写失败静默返回错误（缓存非解码产物，MUST NOT 影响
    /// 解码流程），由调用方忽略结果。
    pub fn persist(&self) -> io::Result<()> {
        let Some(path) = &self.cache_path else {
            return Ok(());
        };
        if self.pending.is_empty() {
            return Ok(());
        }
        let mut entries = read_map_file(Some(path)).unwrap_or_default();
        for (k, v) in &self.pending {
            entries.insert(k.clone(), v.clone());
        }
        let mut obj = serde_json::Map::new();
        for (k, v) in &entries {
            obj.insert(encode_key(k), serde_json::Value::String(v.clone()));
        }
        let text = serde_json::to_string(&serde_json::json!({ "entries": obj }))?;
        let tmp = path.with_extension("json.tmp");
        fs::write(&tmp, text)?;
        // 改名原子替换（Windows 下对既有文件 rename 覆盖语义由 std 保证）
        fs::rename(&tmp, path)
    }
}

/// 读取持久映射文件：缺失 / 不可读 / 损坏返回 None（调用方视为空缓存）。
fn read_map_file(path: Option<&Path>) -> Option<HashMap<CtxtKey, String>> {
    let path = path?;
    let text = fs::read_to_string(path).ok()?;
    let v: serde_json::Value = serde_json::from_str(&text).ok()?;
    let obj = v.get("entries")?.as_object()?;
    let mut map = HashMap::new();
    for (k, val) in obj {
        let long = val.as_str()?;
        let key = decode_key(k)?;
        map.insert(key, long.to_string());
    }
    Some(map)
}

fn encode_key(key: &CtxtKey) -> String {
    format!("{}{}{}{}{}", key.0, KEY_SEP, key.1, KEY_SEP, key.2)
}

/// 键段须恰为三段（splitn(3) 后仍需三段齐备）；多余分隔符归入第三段，短名 /
/// 长名由注册口径保证不含分隔符，故无歧义。
fn decode_key(text: &str) -> Option<CtxtKey> {
    let mut parts = text.splitn(3, KEY_SEP);
    let ecu = parts.next()?;
    let apid = parts.next()?;
    let short = parts.next()?;
    if ecu.is_empty() || short.is_empty() {
        return None;
    }
    Some((ecu.to_string(), apid.to_string(), short.to_string()))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::sidecar::tests::temp_dir;

    fn seed_file(dir: &Path, body: &str) -> PathBuf {
        let path = dir.join(CTXT_CACHE_FILE);
        fs::write(&path, body).unwrap();
        path
    }

    const SEED: &str = r#"{"entries":{"ECU9\u001fAPP9\u001fOLD":"old-long"}}"#;

    #[test]
    fn ctxt_cache_load_missing_empty() {
        // 缓存目录无映射文件：视为空缓存
        let dir = temp_dir("ctxt-miss");
        let mut st = CtxtState::new();
        st.set_cache_dir(&dir);
        assert_eq!(st.lookup("ECU9", "APP9", "OLD"), None);
        assert_eq!(st.pending_len(), 0);
    }

    #[test]
    fn ctxt_cache_load_corrupt_empty() {
        // 文件损坏：视为空缓存，MUST NOT 报错
        let dir = temp_dir("ctxt-corrupt");
        seed_file(&dir, "not-json{{{");
        let mut st = CtxtState::new();
        st.set_cache_dir(&dir);
        assert_eq!(st.lookup("ECU9", "APP9", "OLD"), None);
    }

    #[test]
    fn ctxt_cache_load_and_hit() {
        let dir = temp_dir("ctxt-hit");
        seed_file(&dir, SEED);
        let mut st = CtxtState::new();
        st.set_cache_dir(&dir);
        assert_eq!(st.lookup("ECU9", "APP9", "OLD"), Some("old-long"));
    }

    #[test]
    fn ctxt_cache_register_overwrite_and_pending() {
        let dir = temp_dir("ctxt-reg");
        let mut st = CtxtState::new();
        st.set_cache_dir(&dir);
        st.register("E", "A", "CGMF", "long1");
        st.register("E", "A", "CGMF", "long2");
        assert_eq!(st.lookup("E", "A", "CGMF"), Some("long2"), "同键后写覆盖");
        assert_eq!(st.pending_len(), 1, "后写覆盖为同一条待写条目");
        st.persist().unwrap();
        let text = fs::read_to_string(dir.join(CTXT_CACHE_FILE)).unwrap();
        assert!(text.contains("long2"), "写回值为后写条目：{}", text);
        // 重新加载命中
        let mut st2 = CtxtState::new();
        st2.set_cache_dir(&dir);
        assert_eq!(st2.lookup("E", "A", "CGMF"), Some("long2"));
    }

    #[test]
    fn ctxt_cache_merge_writeback_preserves_unrelated() {
        // 预置文件含无关条目：本次注册写回后既有条目保留
        let dir = temp_dir("ctxt-merge");
        seed_file(&dir, SEED);
        let mut st = CtxtState::new();
        st.set_cache_dir(&dir);
        st.register("E", "A", "NEW", "new-long");
        st.persist().unwrap();
        let mut st2 = CtxtState::new();
        st2.set_cache_dir(&dir);
        assert_eq!(st2.lookup("E", "A", "NEW"), Some("new-long"));
        assert_eq!(st2.lookup("ECU9", "APP9", "OLD"), Some("old-long"), "既有无关条目保留");
    }

    #[test]
    fn ctxt_cache_persist_rebuilds_corrupt_file() {
        // 损坏文件写回时重建（design D5：损坏视为空缓存并在写回时重建）
        let dir = temp_dir("ctxt-rebuild");
        seed_file(&dir, "garbage");
        let mut st = CtxtState::new();
        st.set_cache_dir(&dir);
        st.register("E", "A", "S", "L");
        st.persist().unwrap();
        let mut st2 = CtxtState::new();
        st2.set_cache_dir(&dir);
        assert_eq!(st2.lookup("E", "A", "S"), Some("L"));
    }

    #[test]
    fn ctxt_cache_no_pending_no_write() {
        // 无待写条目：不触碰文件（未注册会话不产生写回）
        let dir = temp_dir("ctxt-nowrite");
        let path = seed_file(&dir, SEED);
        let before = fs::read(&path).unwrap();
        let mut st = CtxtState::new();
        st.set_cache_dir(&dir);
        st.persist().unwrap();
        assert_eq!(fs::read(&path).unwrap(), before, "文件未被触碰");
    }

    #[test]
    fn ctxt_cache_without_dir_is_session_only() {
        let mut st = CtxtState::new();
        st.register("E", "A", "S", "L");
        assert_eq!(st.lookup("E", "A", "S"), Some("L"));
        st.persist().unwrap();
        assert_eq!(st.pending_len(), 1, "未绑定目录时写回为 no-op，不报错");
    }
}
