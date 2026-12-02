# Testing and acceptance

Run serially from the repository root on Windows with .NET 10 SDK; close other application instances and avoid desktop input during UI/device tests. Use Windows PowerShell 5.1 (CI) or PowerShell 7. Current behavior: [program overview](program-overview.md), [project contract](project-contract.md), actual source. Development state: [HANDOFF](HANDOFF.md).

## Test entry points

```powershell
.\tools\Test.ps1 -Suite Core
.\tools\Test.ps1 -Suite UI
.\tools\Test.ps1 -Suite Full
.\tools\Test-Workflow.ps1
.\tools\Publish.ps1
.\tools\Test-PublishedApp.ps1
```

Core: PowerShell source/syntax, publishing safeguards and Core tests. UI includes all of Core and WPF UI; do not run both to duplicate coverage. Full includes UI and optional real MP3 playback when -AudioDirectory is supplied. UI uses generated WAV fixtures for generic controls; actual device checks require waveOut. Reader WebView2 integration runs independently of audio hardware when its runtime exists. UI scenarios separate command gate, reader and dependent main-window/playback sequence; failure stops its scenario, safe independent scenarios can continue, aggregate failure returns nonzero. Benchmarks bypass ordinary UI scenarios.

Test-Workflow.ps1 verifies native command success/failure, optional-media skips and actual source validation. ASCII and syntax checks apply to immediate tools/*.ps1 (all six managed scripts); files elsewhere are intentionally ignored. Keep new managed scripts in tools or explicitly adjust scope. Test-Publish.ps1 exercises actual staged replacement with mocked build. Test-PublishedApp.ps1 checks setup TXT, isolated renamed EXE, configuration/playlist placement, clean closure and missing-.NET instructions; it does not visually verify the error popup or actual reader startup. Use -ExePath for an explicit EXE. Scripts fail on invalid explicit inputs and failed native commands/assertions. If execution policy blocks scripts, invoke `powershell.exe -NoProfile -ExecutionPolicy Bypass -File` with the same path/arguments.

Feature CI executes UI once, workflow smoke, Publish and Test-PublishedApp. Tag-triggered release workflow retains Core, Publish and EXE checks. Hosted CI cannot certify sound, private recordings or all native interactions. Count individual executed assertions once, report smoke separately, never count skips as passes.

## Optional real media and safety

```powershell
.\tools\Test.ps1 -Suite Full -AudioDirectory '<MP3 folder>'
.\tools\Test.ps1 -Suite Full -AudioFile '<recording.wav>'
.\tools\Test.ps1 -Suite Full -AudioFile '<recording.mp3>'
.\tools\Test.ps1 -Suite Full -AudioFile '<AAC recording.m4a>'
```

-AudioDirectory expects a folder with a real MP3; copies one MP3 for metadata and optional --playback. Choose a recording long enough for the playback/seek checks. -AudioFile expects an existing WAV/MP3/M4A with compressible silence; copies it preserving extension. Positive trim requires silence longer than the configured allowed duration. Real trim verifies source/output existence, source SHA-256 before/after successful trim, format/decoded duration and nonempty cut results. AAC/M4A requires separately installed FFmpeg (see [setup](FFmpeg-Setup.txt)); genuine MP3/real trim/report are optional, not replaced by generated WAVs. Script restores environment overrides and cleans task-owned temporary files. Never commit user recordings, settings, test results or dist. Direct --report reads local audio and writes an optional report; use appropriate test copies.

## Current evidence (2026-12-02)

| Revision | Core | UI | Publish safeguards | EXE | Total |
|---|---:|---:|---:|---:|---:|
| Main PR #24 `8c088d7` hosted | 67 | 361 | 5 | 4 | 437 |
| Same main Windows local | 67 | 426 | 5 | 4 | 502 |
| PR #25 `0331acb` hosted | 77 | 369 | 8 | 4 | 458 |

PR #24 local waveOut, reader navigation, all seven Enter diagnostics and prior 34/34 manual checks passed at identical application code; optional real MP3 skipped. Main CI [46606060750](https://github.com/chenjing2000/audioplayer/actions/runs/46606060750); final documentation CI [46617682274](https://github.com/chenjing2000/audioplayer/actions/runs/46617682274). Do not attribute these local results to PR #25.

PR #25 T05 [branch CI](https://github.com/chenjing2000/audioplayer/actions/runs/46793507302) / [PR CI](https://github.com/chenjing2000/audioplayer/actions/runs/46793512090): both first attempts, zero failures; all three named UI scenarios, 458 checks plus 6 workflow smoke (including new tools/ASCII/parser checks). Optional valid-MP3 and waveOut skipped. T01–T04 and earlier exact runs in historical record below. Both T06 [branch CI](https://github.com/chenjing2000/audioplayer/actions/runs/46794609683) and [PR CI](https://github.com/chenjing2000/audioplayer/actions/runs/46794618276) at `28bb499` passed first attempts: 458 distinct checks (77 Core, 369 UI, 8 safeguards, 4 EXE) plus 6 workflow smoke; zero failures. R4 ordinary CI accepted. R5 F01/F02 test-only remediation pending CI.

## Performance checks (opt-in, Windows)

Compare identical harnesses at specified revisions, Release builds, same machine/settings, clean checkout and ABBA ordering when comparing versions. Keep raw samples and report medians/ranges; no general speedup claim from isolated or overlapping samples.

```powershell
dotnet run --project tests/AudioPlayer.Tests -c Release -- --benchmark
dotnet run --project tests/AudioPlayer.Tests -c Release -- --benchmark-library
dotnet run --project tests/AudioPlayer.Tests -c Release -- --benchmark-cuts
dotnet run --project tests/AudioPlayer.Tests -c Release -- --benchmark-progress
dotnet run --project tests/AudioPlayer.Tests -c Release -- --benchmark-reader
```

| Benchmark | Scope and accepted outcome |
|---|---|
| B06/B07 cache/PCM | A=`c1ccfcf`, B=`823b3c2`: pooled ABBA times overlap; retain safer cache path, no robust speedup claim. |
| B04/B05 library | A=`665e596`, B=`3cb8f2e`: sort 1000/10000 files 38%/18% lower median elapsed; all-10000 removal 49% lower; other ranges overlap; no WPF layout timing. |
| Cut eligibility | `ef2a0e3` compares PlanCuts/HasCuts in same process: substantially lower allocation for all-cut cases, 10000-cut median 79.8% lower; no-cuts 1000 slower and overlapping; full validation retained. |
| P07 RMS | `b9c498b`: 5 of 310 boundary cases differed for power comparison on Windows; retain original strict dB threshold. |
| P06 progress | Manual ON/OFF `60293b7`, auto policy `efdb1c8`: idle/paused four rounds zero ticks; CPU fluctuates even with timer off, no reliable CPU/energy estimate. |
| P08 reader | A=`31b6e85`, B=`edf84b2`, 36 ABBA samples on visible WebView2: retain per-paragraph DocumentFragment batching. |

P08 pooled medians, ms, six samples per size/revision:

| Words | Load A/B | Geometry A/B | Geometry reduction |
|---:|---:|---:|---:|
| 1000 | 42.115 / 35.575 | 24.70 / 9.05 | 63.36% |
| 10000 | 331.658 / 240.399 | 227.65 / 109.35 | 51.97% |
| 50000 | 3277.929 / 1350.449 | 2510.80 / 673.85 | 73.16% |

Geometry ranges nonoverlapping at all sizes; load ranges nonoverlapping at 10000/50000. Other timings small and overlapping. Counts restore after switching back; larger candidate heap snapshots (50000-word median ~50.07 MB vs ~31.99 MB) do not establish persistent memory use/leak freedom. JS durations exclude compositor and IPC; host load includes polling. Synthetic, not actual playing/resize presentation. Complete protocols, revisions, sample ranges and CPU data in historical record.

## R5 review remediation

User approved F01/F02/F03. F01: await Closed for still-registered MainWindow fixtures, including hidden or already-closing windows, with a five-second test-only timeout; record cleanup exceptions as failures, attempt remaining owners, signal completion after WPF dispatcher exits. The normal reader and benchmark closures reuse the same helper. F02: fresh WAV path, close synchronously on AnalysisStarted (after cache inspection, before PCM detector is queued) with IsAnalyzing/path check, await Closed and retain exclusive file access/player release checks. This proves cancellation at the analysis-start boundary, not guaranteed interruption of a PCM read in progress. Existing held/faulted selection, analysis and trim shutdown fixtures remain to test waiting. No production modifications. CI and deliberate-failure/device checks pending.

F03: before authorized squash merge/cleanup, retain `archive/comprehensive-review-2026-12-02` at accepted feature head and verify it contains the pre-compaction revision; never delete that archive as a merged working branch. No tag/release. Archive not yet created.

## R6 acceptance still required

At synchronized clean branch after R5 review, save complete logs. Perform Full, Publish, Test-PublishedApp and workflow smoke. Verify real device tests (generated WAV controls and reader timer, playback modes, removal, natural end, seek/preview, settings and close/analysis/trim). Exercise native double-click, selection/keyboard/drag, reader visibility/resize/scroll and punctuation, restart/settings/playlist persistence, safe source/output/cache and EXE replacement. Deliberately fail an independent UI scenario, verify other safe scenarios execute, nonzero exit and cleanup; do not commit intentional failure. Launch published EXE, verify reader and sound. For supplied optional formats verify positive trim, playback/listening and unchanged source; record missing media or codec/device limitations explicitly.

Repeat large/small reader switching and observe process memory/handles and actual playback/resize responsiveness. Record mixed-DPI/multi-monitor, actual device-stop callback failure (C04) and WebView2 init/parse cancellation limits if not testable; no unsafe forced disposal. Earlier accepted M4A listening and historical manual checks are not fresh verification of current code. Do not merge until user approves after review/acceptance; no version/tag/release authorization.

## Historical evidence

[Complete previous Testing.md](https://github.com/chenjing2000/audioplayer/blob/0331acbc680a47a76eccec1269ecadcae73d6c10/docs/Testing.md) at fixed commit `0331acbc680a47a76eccec1269ecadcae73d6c10` preserves every pre-compaction section, including unsuccessful CI/local runs, exact historical acceptance, manual checklists, PR #1–24 and R0–R4.5 logs/protocols. [Previous HANDOFF.md](https://github.com/chenjing2000/audioplayer/blob/0331acbc680a47a76eccec1269ecadcae73d6c10/docs/HANDOFF.md) preserves historical implementation notes. Use `git show 0331acbc680a47a76eccec1269ecadcae73d6c10:docs/Testing.md` to retrieve original text; historical “pending” headings do not describe current status. T05 final CI evidence is recorded in this live file. [2026-10-13 Health Check](Health-Check-2026-10-13.md) is historical only.
