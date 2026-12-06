/**
 * dll 发现链探针：打印解析结果，并在命中的途径与预期不符时以非零码退出。
 *
 * 用途：CI 的发现链验证步骤——清空 `LOGCAT_LOGCORE_DLL` 后跑本脚本，确认
 * 宿主确实走的是开发树回退（而不是显式路径或环境变量）。带环境变量跑时
 * 命中的途径是 `env`，故预期途径可由命令行参数指定：
 *
 *     node dev/probe-dll-path.mjs [期望途径]
 */
import { resolveDllPath } from '../dist/src/logcore/discovery.js';

const expected = process.argv[2] ?? 'devtree';
const resolution = resolveDllPath();

console.log(`dll source = ${resolution.source ?? '(none)'}`);
console.log(`dll path   = ${resolution.path ?? '(none)'}`);

if (resolution.source !== expected) {
  console.error(`expected dll source = ${expected}, got = ${resolution.source ?? '(none)'}`);
  process.exit(1);
}

if (resolution.path === null) {
  console.error('no engine library resolved');
  process.exit(1);
}
