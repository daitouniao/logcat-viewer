/**
 * 文件代理设置复用（change next-file-proxy / spec mcp/log-access）。
 * 与 C# NextSettingsStore 同源：`FileProxy` 节为 PascalCase。
 */
import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { after, before, describe, it } from 'node:test';

import type { McpConfig } from '../src/logcore/config.js';
import {
  DEFAULT_LAUNCH_TIMEOUT_MS,
  FILE_PROXY_SETTINGS_ENV,
  OFF_FILE_PROXY,
  parseFileProxySettings,
  readFileProxySettings,
  resolveSettingsFilePath,
  toOpenRequestProxy,
} from '../src/logcore/file-proxy.js';

const SAMPLE = {
  SchemaVersion: 1,
  Lang: 'en',
  Theme: 'dark',
  FileProxy: {
    Mode: 'on',
    PipeName: 'logcat-fileproxy',
    LaunchFile: 'C:\\tools\\proxy.exe',
    LaunchArgs: '--serve {pipe} --flag',
    LaunchTimeoutMs: 7000,
  },
};

let dir: string;
before(() => {
  dir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-file-proxy-'));
});
after(() => {
  rmSync(dir, { recursive: true, force: true });
});

describe('file proxy settings discovery', () => {
  it('env var wins over config', () => {
    const configDir = path.join(dir, 'conf');
    const config: McpConfig = { settingsPath: 'from-config.json' };
    const resolved = resolveSettingsFilePath(configDir, config, {
      [FILE_PROXY_SETTINGS_ENV]: 'D:\\explicit\\next-settings.json',
      LOCALAPPDATA: 'D:\\appdata',
    });
    assert.equal(resolved, 'D:\\explicit\\next-settings.json');
  });

  it('config settingsPath resolves relative to config dir', () => {
    const configDir = path.join(dir, 'conf');
    const config: McpConfig = { settingsPath: 'next-settings.json' };
    assert.equal(
      resolveSettingsFilePath(configDir, config, { LOCALAPPDATA: 'D:\\appdata' }),
      path.join(configDir, 'next-settings.json'),
    );
  });

  it('no explicit source resolves to null (default off)', () => {
    assert.equal(
      resolveSettingsFilePath(path.join(dir, 'conf'), {}, { LOCALAPPDATA: 'D:\\appdata' }),
      null,
    );
  });

  it('default location file is never read without explicit configuration', () => {
    const appData = path.join(dir, 'appdata');
    const legacyDir = path.join(appData, 'logcat-next');
    mkdirSync(legacyDir, { recursive: true });
    writeFileSync(path.join(legacyDir, 'next-settings.json'), JSON.stringify(SAMPLE), 'utf8');
    assert.deepEqual(
      readFileProxySettings(dir, {}, { LOCALAPPDATA: appData }),
      OFF_FILE_PROXY,
    );
  });

  it('reads each time (no cache)', () => {
    const file = path.join(dir, 'next-settings.json');
    writeFileSync(file, JSON.stringify(SAMPLE), 'utf8');
    const env = { [FILE_PROXY_SETTINGS_ENV]: file };
    assert.equal(readFileProxySettings(dir, {}, env).mode, 'on');

    writeFileSync(
      file,
      JSON.stringify({ ...SAMPLE, FileProxy: { ...SAMPLE.FileProxy, Mode: 'auto' } }),
      'utf8',
    );
    assert.equal(readFileProxySettings(dir, {}, env).mode, 'auto');
  });

  it('missing or corrupt settings fall back to off', () => {
    const env = { [FILE_PROXY_SETTINGS_ENV]: path.join(dir, 'missing.json') };
    assert.deepEqual(readFileProxySettings(dir, {}, env), OFF_FILE_PROXY);

    const corrupt = path.join(dir, 'corrupt.json');
    writeFileSync(corrupt, '{not json', 'utf8');
    assert.deepEqual(
      readFileProxySettings(dir, {}, { [FILE_PROXY_SETTINGS_ENV]: corrupt }),
      OFF_FILE_PROXY,
    );
  });
});

describe('file proxy settings parsing', () => {
  it('parses PascalCase C# schema and keeps raw template tokens', () => {
    const parsed = parseFileProxySettings(SAMPLE);
    assert.equal(parsed.mode, 'on');
    assert.equal(parsed.pipeName, 'logcat-fileproxy');
    assert.equal(parsed.launchFile, 'C:\\tools\\proxy.exe');
    assert.deepEqual(parsed.launchArgs, ['--serve', '{pipe}', '--flag']);
    assert.equal(parsed.launchTimeoutMs, 7000);
  });

  it('case and whitespace variants fall back to off', () => {
    for (const mode of ['On', 'ON', 'On ', ' auto', '', 1]) {
      const parsed = parseFileProxySettings({
        ...SAMPLE,
        FileProxy: { ...SAMPLE.FileProxy, Mode: mode },
      });
      assert.equal(parsed.mode, 'off', `Mode=${String(mode)}`);
    }
  });

  it('missing or invalid pipe falls back to off', () => {
    for (const pipeName of [undefined, '', '   ', 'a\\b', 'a/b']) {
      const parsed = parseFileProxySettings({
        ...SAMPLE,
        FileProxy: { ...SAMPLE.FileProxy, PipeName: pipeName },
      });
      assert.equal(parsed.mode, 'off', `PipeName=${String(pipeName)}`);
    }
  });

  it('non-positive or non-integer timeout falls back to default', () => {
    for (const timeout of [undefined, 0, -5, 1.5, '5000']) {
      const parsed = parseFileProxySettings({
        ...SAMPLE,
        FileProxy: { ...SAMPLE.FileProxy, LaunchTimeoutMs: timeout },
      });
      assert.equal(parsed.launchTimeoutMs, DEFAULT_LAUNCH_TIMEOUT_MS);
    }
  });

  it('off mode sends fixed placeholder shape', () => {
    const { mode, proxy } = toOpenRequestProxy(OFF_FILE_PROXY);
    assert.equal(mode, 'Off');
    assert.equal(proxy['pipeName'], 'logcat-mcp-fileproxy');
    assert.equal(proxy['launchFile'], 'logcat-mcp-fileproxy.exe');
    assert.equal(proxy['launchTimeoutMs'], 3000);
    assert.equal(proxy['launchArgs'], undefined);
  });

  it('on/auto modes send configured values and raw tokens', () => {
    const on = toOpenRequestProxy(parseFileProxySettings(SAMPLE));
    assert.equal(on.mode, 'On');
    assert.equal(on.proxy['pipeName'], 'logcat-fileproxy');
    assert.deepEqual(on.proxy['launchArgs'], ['--serve', '{pipe}', '--flag']);

    const manual = toOpenRequestProxy({
      mode: 'auto',
      pipeName: 'manual-pipe',
      launchFile: '',
      launchArgs: [],
      launchTimeoutMs: 3000,
    });
    assert.equal(manual.mode, 'Auto');
    assert.equal(manual.proxy['launchFile'], '');
    assert.equal(manual.proxy['launchArgs'], undefined);
  });

  it('malformed document types fall back to off', () => {
    for (const document of [null, [], 'text', { FileProxy: 'broken' }, { FileProxy: [] }]) {
      assert.deepEqual(parseFileProxySettings(document), OFF_FILE_PROXY);
    }
  });
});

describe('config.settingsPath validation', () => {
  it('settingsPath is accepted only as a non-empty string', () => {
    // 具体校验在 readConfig；此处只固化解析器的容错口径（缺失即无路径 / 关闭）。
    const file = path.join(dir, 'unused.json');
    mkdirSync(dir, { recursive: true });
    writeFileSync(file, '{}', 'utf8');
    assert.equal(
      resolveSettingsFilePath(dir, {}, { LOCALAPPDATA: 'D:\\appdata' }),
      null,
    );
  });
});
