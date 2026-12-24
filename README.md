# logcat

[![Version: V0.2.0](https://img.shields.io/badge/version-V0.2.0-green)](Directory.Build.props)
[![License: Apache-2.0](https://img.shields.io/badge/License-Apache--2.0-blue.svg)](LICENSE)
[![Platform: Windows](https://img.shields.io/badge/platform-Windows-lightgrey)](#requirements)
[![CI](https://github.com/daitouniao/logcat-viewer/actions/workflows/ci.yml/badge.svg)](https://github.com/daitouniao/logcat-viewer/actions/workflows/ci.yml)
[![Tests: 3,868 passing](https://img.shields.io/badge/tests-3%2C868%20passing-green)](docs/TESTING.md)
[![Coverage: core 94.66%](https://img.shields.io/badge/coverage-core%2094.66%25%20lines-blue)](docs/TESTING.md)
[![Coverage: legacy C# 94.26%](https://img.shields.io/badge/coverage-legacy%20C%23%2094.26%25%20lines-blue)](docs/TESTING.md)

An Android log (`logcat`) toolkit for Windows — **one repo, one Rust engine, two actively developed delivery surfaces**:

| Surface | What it is | Shape |
| --- | --- | --- |
| **`logcat-next/`** | Desktop client (**primary**) | Avalonia + Rust engine, `Next.App.exe` |
| **`mcp/`** | MCP server (**primary**) | Node / TypeScript over stdio, so AI coding agents can query logs directly |
| `crates/` | The engine both of them share | Rust workspace producing `logcore.dll` (C ABI + JSON) |
| `logcat-viewer/` + `logcat-uicore/` + `logcat-android-tools/` | Legacy WinForms pair (`logcat.exe` + `logcat-andtools.exe`) | **No longer maintained** — source and builds kept, no new features |

The UI speaks **Chinese and English** and switches at runtime — `Language → 简体中文 / English` in next.

**English** | [简体中文](README.zh-CN.md)

Repositories:

- Gitee (primary): <https://gitee.com/dyugao/logcat-viewer>
- GitHub (mirror): <https://github.com/daitouniao/logcat-viewer>
- GitCode (mirror): <https://gitcode.com/gcw_WDXl5paK/logcat-viewer>

> Mirrors (GitHub / GitCode) lag behind the primary — pushes are synced there with a delay, so the latest commits and releases always land on Gitee first.

> Current version **V0.2.0**. On the .NET side `<Version>` in [Directory.Build.props](Directory.Build.props) is the single source of truth (next and the legacy projects all inherit it); the MCP server keeps its own version in its `package.json`.

## Delivery lines and status

| Line | Status | Notes |
| --- | --- | --- |
| `logcat-next/` desktop client | **Primary, active** | Wired to the Rust engine; new features land here |
| `mcp/` MCP server | **Primary, active** | Shares the engine with the desktop client |
| `crates/` engine (logcore) | Active | Parsing / indexing / filtering / crashes / export / directory scan / containers / proxy orchestration |
| Legacy WinForms pair | **Frozen** | No new features, no routine maintenance; runnable builds and source are kept |

New features, behaviour fixes and specs (`openspec/specs/`) target **next and mcp**. The legacy pair's feature list is kept in its own section at the end of this file, for reference only — it is no longer the headline of the project.

## logcat-next: the desktop client

Avalonia (.NET 10) + the Rust engine. The log text stays on disk; the engine holds a columnar index and derived caches, and the host pulls rows page by page — so a file with tens of millions of lines scrolls steadily without waiting for a full index build.

### Opening and browsing

- **Open**: `File → Open…` (with an explicit encoding when needed: auto / UTF-8 / GBK / UTF-16 LE / UTF-16 BE)
- **Progressive load**: the index is built in chunks and rows appear while scanning; the progress is cancellable and the status bar shows progress and stage
- **Reload**: `F5` or *Reload current file* — refresh the view after external appends
- **Recent files**: long paths are elided to the available menu width
- **Full record**: right-click → *View full record*; multi-line records (stack traces) are shown merged, crash records carry their crash sections
- **Virtual rows + paged fetch**: scrolling only reads the visible range, so frame rate is decoupled from file size

### Formats and containers

| Kind | Coverage |
| --- | --- |
| Text formats | `threadtime` / `time` / `long` / `brief` / `tag` / `ymd`, auto-detected |
| DLT | Binary DLT recognised by file magic; columns declared dynamically from the descriptor (ECU / Session / MCnt / Noar / Type / Subtype / APID / CTID and friends); DLT-exported text also opens |
| Containers | gzip (multi-member included), zip, 7z, tar.gz; multi-entry containers ask for the entry first |
| Level colours | V/D/I/W/E/F/A colour-coded |

### Filtering

- **Level**: freely toggle V/D/I/W/E/F/A
- **Tag / Message / other columns**: space-separated keywords with `or` / `and`, case-sensitivity and exclude mode; several column conditions can be active at once (cross-column conjunction)
- **PID / TID / minute**: multiple values; PID/TID can be excluded
- **DLT columns**: ECU / Session / MCnt / Noar / Type / Subtype / APID / CTID each filterable
- **Time range** (`MM-DD HH:MM:SS`) and **crash kinds** (with the capture-time disabled rule)
- **Marked rows only**
- **Auto-apply** after you stop typing; hit count and elapsed time show in the status bar
- **Filter favourites** for Tag and Message
- **Remembered per format**: Logcat and DLT each keep their own filter state

### Marking, selection and export

- `M` toggles the mark on the current row, `F2` / `Shift+F2` navigate marks, *Clear all marks* wipes them
- Multi-range selection; `Ctrl+C` and the context-menu *Copy* share one path — Logcat sources copy the source text verbatim, DLT sources assemble the visible columns
- Row context menu filters by that tag / PID / TID, toggles marks, opens the full record
- **Three exports**: marked rows, selected rows, current result set — the result-set export additionally offers **text / CSV / JSON, a column picker and gzip**; all three show progress, support cancel, and write atomically through a temp file

### Capture (ADB)

Toolbar: start / stop / clear / follow / retry, plus *Save as…* to keep the capture.

- Device dropdown and refresh; the capture streams to a local temp file and syncs into the view incrementally
- Filters stay live during capture; stopping promotes the capture to a normal document; a dropped device can be retried
- Clear means "discard this capture + clear the device log buffer + start over" (confirmation dialog)

### Directory timeline and per-directory workspace

A non-modal *Directory timeline* window (`File → Directory timeline…`): pick a folder and it recursively scans every log file inside — plain text, DLT, gzip and zip / 7z / tar.gz containers — reporting each file's time coverage **without loading it**. Files are listed flat with relative paths, sorted by start time, and containers expand to per-entry ranges.

- Each file can be opened directly, or opened and jumped to its displayed start / end moment (the jump lands on the first row at or after that moment, clamped to the ends)
- Per-file filter conditions and scroll position persist per directory; `Ctrl+Tab` / `Ctrl+Shift+Tab` cycle recently used files in the directory, restored across sessions
- Marks are kept by the engine per file

### Stats and crashes

`File → Stats and crashes…` works on the **whole document** or the **current filter result**.

- Distributions by level / tag / PID / minute, with counts (truncated with a hint when over the limit)
- Crash events listed by kind, filterable, click to jump; rows outside the current result set are reported as such

### Look and feel

- **Theme**: light / dark / follow system
- **Font size**: 9–14, applied to the log area immediately
- **Bilingual**: runtime switch, no restart; translation catalogues ship next to the app
- **Column widths**: remembered per format; DLT sources can toggle hidden columns from the header context menu (also per format)
- **Window geometry**: position / size / maximised state saved on close and validated on launch (falls back to the default layout if that monitor is gone)
- **File proxy**: proxy mode (off / auto / on), pipe name and launch command, for files that are locked or fail to read directly
- **Status bar**: load channel (direct / file proxy / ADB capture), hit count and elapsed time
- **Portable layout**: settings, cache and temp artefacts stay in the application directory (see *Data storage*)

## logcat-mcp: the log interface for AI agents

A standalone MCP server (Node ≥ 22.6, TypeScript) over **stdio** — stdout carries only protocol messages, diagnostics go to stderr. The data plane drives the real engine (`logcore.dll`) through koffi: the same parsing and indexing the desktop client uses, not a second grep implementation.

### Tools

| Tool | Purpose |
| --- | --- |
| `info` | Self-description: server / protocol / contract versions, capability set, engine runtime (availability, ABI, version, library path) and cache usage; never triggers an engine load |
| `list` | Open a log file and list the documents resident in the session (with an `active` marker) |
| `search` | Query by column conditions (level / tag / message / PID / TID / time …) with substring or regex text matching, case and exclude options; returns counts and a summary |
| `rows` | Fetch a row range; with conditions it pages the hit set and reports `hitCount` |
| `context` | Fetch context around a hit |
| `export` | Start an export job (progress, cancel) |
| `marks` | Read / write marks and navigate between them; writes return the **number of rows actually changed** |
| `crashes` | Crash / ANR / native fault events with the kind taxonomy |
| `summarize` | Aggregated statistics (level, tag, process, time distribution …) |
| `close` | Release a resident document (idempotent) |
| `rgsearch` | Generic file search (ripgrep kernel) — only inside the configured allow-list, disabled by default |
| `dirscan` | Read-only directory scan answering "what time span do these logs cover, and which file covers which window" |

### Session document model (multi-resident)

- **Resident on open**: opening via `list` keeps earlier documents; document ids (`doc-N`) increase monotonically and are never reused
- **Active document**: the most recently opened one; any tool's `doc` argument defaults to it
- **Capacity and eviction**: 4 resident documents by default (`maxResidentDocs` in `config.json`); the least recently used one is evicted silently and its id then returns `TOOL_DOC_NOT_FOUND`
- **Freshness**: each query checks the source file and rebuilds only the target document

### Configuration and layout

| Item | Location |
| --- | --- |
| Cache | `<deploy dir>/cache` (falls back to `%LOCALAPPDATA%\logcat-mcp\cache` if the deploy dir is read-only) |
| Config | `<deploy dir>/config.json` (optional: `cacheDir` / `entryLimitBytes` / `dirLimitBytes` / `maxResidentDocs` / `settingsPath`) |
| Search allow-list | `<deploy dir>/search.json` (`allowRoots` / `defaultExcludes` / `timeoutMs`, hot-reloaded per call) |
| Temp artefacts | `%TEMP%\logcat-mcp` |

`rgsearch` is a **deliberate safe default**: an empty `allowRoots` disables it entirely (calls return `TOOL_PATH_FORBIDDEN` with a description that explains how to fix it). On first use the server writes a default configuration for you to fill in; upgrading by copying the directory never overwrites your settings.

Engine library discovery: explicit path → `LOGCAT_LOGCORE_DLL` → `<deploy dir>/vendor/logcore.dll` → development-tree fallback (`logcore/target/{debug,release}/`).

**Tool sets**: the same `dist` can run as a search-only instance — set `LOGCAT_MCP_TOOLSET=search` and only `info` + `rgsearch` are registered (log tools answer `TOOL_NOT_FOUND`; the instance keeps no document manager, resolves no storage roots and writes no cache). Default (`all`) registers every tool. Unknown values fall back to `all` with a stderr diagnostic, and the startup line names the effective tool set. Both instances still need `vendor/logcore.dll`.

### Wiring it up

Point any MCP client at the entry script in your deploy directory (replace the path with yours). Register two entries to get the full and the search-only surfaces side by side:

```json
{
  "mcpServers": {
    "logcat": {
      "command": "node",
      "args": ["<deploy dir>/dist/src/index.js"]
    },
    "logcat-search": {
      "command": "node",
      "args": ["<deploy dir>/dist/src/index.js"],
      "env": { "LOGCAT_MCP_TOOLSET": "search" }
    }
  }
}
```

Build and deployment steps — including the hard rule that the JS artefacts and the engine DLL must come from the same build, and the deployment smoke checklist — are in [docs/BUILDING.md](docs/BUILDING.md).

## The Rust engine (logcore)

The repository root is a Cargo workspace, and both primary surfaces share the engine:

| Crate | Contents |
| --- | --- |
| `crates/core` | Parsing / indexing / page layout / filtering (substring and regex) / crash detection and aggregation / export / directory scan / containers / sidecar cache / proxy orchestration / startup maintenance |
| `crates/cabi` | Thin C ABI producing `logcore.dll` (crate and artefact still named `logcore`), JSON string framing |
| `crates/cli` | Debug shell (`plan` oracle) |

- Contract: C ABI + JSON framing; hosts are C# (`Next.Interop`) and TypeScript (`mcp/src/logcore`)
- **Build prerequisite**: `crates/core` takes a relative path dependency on a **ripgrep clone next to the repo** (pinned rev in [docs/BUILDING.md](docs/BUILDING.md))
- The toolchain is pinned by `rust-toolchain.toml`; the target directory is fixed at `logcore/target`

```powershell
cargo build            # debug: logcore/target/debug/logcore.dll
cargo build --release  # release: logcore/target/release/logcore.dll
cargo build -p logcore # engine cdylib only (used by the MCP job)
```

## Requirements

- **To run the next client**: Windows x64 (10 or later) and `adb` on `PATH` (device features only; opening and filtering log files needs no adb)
- **To build from source**: .NET 10 SDK, a Rust toolchain, Node ≥ 22.6 (MCP)
- **Legacy pair**: Windows x64; the framework-dependent zip needs the .NET 10 Desktop Runtime

> **Prebuilt releases**: the release pages still carry the **legacy pair's** packages (`logcat-V<version>-win-x64.zip` self-contained / `-win-x64-fd.zip` framework-dependent; the project version is V0.2.0 — check the release page for what is actually published). The next client and the MCP server are currently built from source and deployed locally as described in [docs/BUILDING.md](docs/BUILDING.md).

## Build

```powershell
# 1) engine (prerequisite: sibling ripgrep clone, see docs/BUILDING.md)
cargo build

# 2) next client
dotnet build logcat-next\logcat-next.slnx -c Release
# publish to a directory (framework-dependent; copy logcore.dll by hand):
dotnet publish logcat-next\Next.App\Next.App.csproj -c Release -r win-x64 `
  --self-contained false -p:PublishDir=<repo root>\publish\Release\next\ -p:DebugType=none

# 3) MCP server
npm --prefix mcp ci
npm --prefix mcp run build      # outputs mcp/dist/
node mcp/dist/src/index.js      # run once by hand (stdio, waits for a client)

# 4) legacy pair (archive only)
dotnet build logcat.slnx -c Release
```

Artifact layout, smoke checklists and the pitfall table live in [docs/BUILDING.md](docs/BUILDING.md).

## Tests and coverage

Four suites, each run on its own; **counts are never added across suites** — the 3,868 total is only a convenience sum.

| Suite | Command | Cases |
| --- | --- | --- |
| Rust engine | `cargo test --workspace -- --test-threads=1` | 1,247 pass (plus 2 `#[ignore]`d) |
| next client | `dotnet test logcat-next/Next.Tests/Next.Tests.csproj -c Release` | 1,125 |
| MCP server | `npm --prefix mcp test` | 541 (main run) + 1 (discovery-fallback pin) |
| Legacy C# | `dotnet test tests/logcat.Tests/logcat.Tests.csproj -c Release` | 954 |

- **Prerequisites**: the C# engine integration tests (next and legacy) need a real `logcore.dll` — run `cargo build` first; the MCP engine e2e tests need it too, and `LOGCAT_LOGCORE_DLL` pointing at the DLL means zero skips
- **Rust must run serially**: the proxy registry and shutdown are process-global state and trample each other in parallel
- **Coverage** (separate sampling runs): engine 94.66% lines (2026-12-02); legacy C# 94.26% lines / 88.64% branches (2026-11-08)
- In a restricted sandbox the test host may be denied writes to `%TEMP%`; point `TMP` / `TEMP` inside the workspace before running

Operational details, known environment flakes and the definition of "passing" are in [docs/TESTING.md](docs/TESTING.md) (the single authority).

## Keyboard shortcuts (next)

| Shortcut | Action |
| --- | --- |
| `F5` | Reload the current file |
| `M` | Mark / unmark the current row |
| `F2` / `Shift+F2` | Next / previous mark |
| `Ctrl+C` | Copy selected rows |
| `Ctrl+End` | Jump to the end of the file |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | Cycle files inside the directory, most-recently-used order |

Everything else is reachable from the menus and the row context menu.

## Project structure

```
logcat-next/            Desktop client (primary)
  logcat-next.slnx      Standalone solution (Next.App + Next.Interop + Next.Tests)
  Next.App/             Avalonia app: Views / ViewModels / Services / Storage / Localization
  Next.Interop/         Engine bindings (P/Invoke + JSON contracts, page decoding, export jobs, marks)
  Next.Tests/           xUnit suite (1,125 cases)
mcp/                    MCP server (primary, Node + TypeScript)
  src/                  The shell itself; all FFI is confined to src/logcore/
    tools/              12 tools: info / list / search / rows / context / export / marks / crashes / summarize / close / rgsearch / dirscan
  test/                 node:test cases; dev/ holds probes and the manual harness (not shipped)
crates/                 Rust engine (Cargo workspace)
  core/                 Parsing / indexing / filtering / crashes / export / dir scan / containers / sidecar / proxy
  cabi/                 Thin C ABI -> logcore.dll
  cli/                  Debug shell
logcat-viewer/          Legacy viewer exe (unmaintained)
logcat-uicore/          Legacy shared library (unmaintained)
logcat-android-tools/   Legacy Android toolbox exe (unmaintained)
tests/logcat.Tests/     Legacy xUnit suite (954 cases, also covers engine FFI integration)
openspec/               Specs and workflow: specs (per module, per capability) / changes / notes
docs/                   BUILDING / TESTING / UT-AUDIT / images / memory / archive
Cargo.toml              Cargo workspace (crates/core, crates/cabi, crates/cli)
Directory.Build.props   Version single source for the .NET side
logcat.slnx             Legacy solution (viewer + uicore + andtools + legacy tests)
```

## Documentation

| Document | When to read it |
| --- | --- |
| [docs/BUILDING.md](docs/BUILDING.md) | Building, publishing or deploying — engine prerequisite, next publish, MCP deployment smoke, legacy packaging and pitfalls |
| [docs/TESTING.md](docs/TESTING.md) | Running the suites or producing coverage — four-suite baseline, sandbox workarounds, known flakes |
| [docs/UT-AUDIT.md](docs/UT-AUDIT.md) | Whether the tests actually bite — the mutation-testing audit |
| [docs/REPO-METADATA.md](docs/REPO-METADATA.md) | Filling in the repo description, About or topics — ready-to-paste blurbs and keywords in both languages |
| [openspec/specs/](openspec/specs/) | Behaviour contracts per capability, grouped by `next` / `mcp` / `logcore` / `viewer` / `uicore` / `android-tools` |
| [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) | Dependencies and licences — versions, licence ids, copyright lines, distribution checklist |
| [DISCLAIMER.md](DISCLAIMER.md) | The full terms to read before using the tool |

## Data storage

**next client** (portable: settings, cache and temp artefacts in the application directory)

| Item | Location |
| --- | --- |
| Settings / favourites / column widths / filter snapshots / window geometry | `next-settings.json` |
| Per-directory workspace (filter and scroll position per folder) | `dir-workspace.json` |
| Derived cache (sidecar) | `cache/core/` |
| Temp artefacts | `temp/` |
| Startup diagnostics | `next-startup.log` |

When the application directory is not writable the app degrades to "session only": settings are not persisted, no log is written, and the cache and temp artefacts fall back to the system temp directory — the UI says so.

**MCP server**: `<deploy dir>/cache` (falls back to `%LOCALAPPDATA%\logcat-mcp\cache`), `config.json`, `search.json`, `%TEMP%\logcat-mcp`.

**Legacy pair**: `settings.json` / `andtools.json` / `language.json` / `favorites.json` / `commands.json`, all next to the exe.

## Legacy: the WinForms pair (unmaintained)

The legacy build is two exes: `logcat.exe` (log viewer) and `logcat-andtools.exe` (Android toolbox), both WinForms. The viewer's *Device operations* entry launches the toolbox; either can also run on its own.

**Status: frozen.** No new features, no routine maintenance; new capabilities go to next and mcp only. Source and builds are kept for people still using the old packages.

What it still does (details in the source):

- **Viewer**: mmap + columnar index, chunked progressive loading, virtual list, six text formats, level colours, filter-while-loading, detached filter window, filter favourites, `F3` find, `F5` incremental reload, crash summary window, result-set / marked-row export, copy raw text or TSV, drag-and-drop open, right-click filter by tag/PID/TID/minute, MRU, font size, multi-monitor geometry, single instance, file proxy, sidecar cache
- **Toolbox**: screenshots / screen recording / two-pane file transfer (drag-and-drop, directory favourites, run-as, `sync` after upload) / APK install and uninstall (both `adb install` and `pm install` channels, installed-app list, favourites) / command window (112 built-in commands in 5 categories, categories, favourites, history, `{placeholder}` parameters, streaming output)
- **Bilingual UI**: every label in Chinese and English, switched at runtime

![Legacy viewer UI (unmaintained)](docs/images/main.gif)

Builds (still the legacy pair's two packages — pick one for your machine):

- Gitee (primary): <https://gitee.com/dyugao/logcat-viewer/releases>
- GitHub (mirror): <https://github.com/daitouniao/logcat-viewer/releases>
- GitCode (mirror): <https://gitcode.com/gcw_WDXl5paK/logcat-viewer/releases>

> Mirrors sync with a delay — if a release is not there yet, get it from Gitee.

| Package | Target machine | Size |
| --- | --- | --- |
| `logcat-V<version>-win-x64.zip` | Windows only — unzip and run | ~120 MB |
| `logcat-V<version>-win-x64-fd.zip` | Needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) | ~1.8 MB |

## License

[Apache License 2.0](LICENSE) (full text in `LICENSE`). The dependency tree is Apache-2.0 and MIT (plus a few BSD-3-Clause / Unlicense OR MIT Rust crates), which Apache-2.0 covers without conflict while adding the patent grant. Free to use, modify and distribute under the Apache-2.0 terms, including commercially.

> The source was produced with AI assistance and is not attributed to a named individual author; copyright is declared collectively as `logcat viewer contributors`. To put your own attribution in place, change two places: the `Copyright` line in the `LICENSE` appendix and `<Copyright>` in `logcat-viewer/logcat.csproj`.

### Licence compatibility

| Used | Licence | Relationship |
| --- | --- | --- |
| AdvancedSharpAdbClient 3.6.16 | Apache-2.0 | ADB client library; its DLL ships with the build |
| Avalonia 11.3.23 | MIT | UI framework of the next client |
| Microsoft.Extensions.* (13 packages) | MIT | Logging and configuration, shipped |
| @modelcontextprotocol/server 2.4.0 / koffi 3.3.8 / zod 4.6.7 | MIT | Runtime dependencies of the MCP server |
| .NET SDK / runtime / WinForms | Source MIT; installed binaries under the Microsoft .NET Library terms | Build toolchain and runtime |
| Rust crates (ripgrep family / sevenz-rust / encoding_rs / flate2 …) | Unlicense OR MIT / Apache-2.0 / BSD-3-Clause / MIT OR Apache-2.0 | Statically linked into `logcore.dll` and shipped |
| adb.exe (Android platform-tools) | Apache-2.0 | An external program in the user's environment — not bundled or modified |

### Details and compliance

- The full inventory (package names, versions, licence identifiers, copyright lines, transitive dependencies, distribution checklist) is in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- `dotnet build` / `dotnet publish` copy `README.md` (English), `README.zh-CN.md` (Chinese), `LICENSE`, `THIRD-PARTY-NOTICES.md` and `DISCLAIMER.md` into the output directory, so every binary release carries its own notices.
- Assembly copyright information is written into the exe's *Properties → Details*.

### Contributions are licensed as Apache-2.0

Per Apache-2.0 §5, contributions submitted to this repository are licensed under Apache-2.0 by default and need no separate declaration. When you modify a source file, note the modification there as required by §4(b).

## Disclaimer

See [DISCLAIMER.md](DISCLAIMER.md) for the full terms. Using this software means you have read, understood and agreed to all of them; **if you disagree with any of them, stop using it and delete it immediately.** In short:

- **Device operations are at your own risk** — screenshots, screen recording, file transfer, APK install/uninstall and `adb shell` / root commands act directly on your device; confirm what each command does. Loss of data, system instability or device damage caused by a mistake is borne by you, the operator.
- **root and restricted directories** — accessing `/data/data` and similar requires root or run-as, and may damage app data or affect your warranty
- **The MCP server reads local files** — `rgsearch` only searches inside the allow-list you configure explicitly; `list` / `dirscan` open logs read-only at the paths you supply. Use it only on files and directories you are authorised to access
- **Logs contain sensitive data** — logcat output often includes credentials, tokens and location data; sanitise before exporting, sharing or handing to an AI
- **Lawful use only** — only on devices and data you are authorised to access
- **Not an official tool** — not affiliated with Google, Android or the ADB team
