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
| R6.6 local Windows UI rerun | 77 | 512 | 8 | n/a | 597 |
| PR #25 squash `68d48d2` hosted | 77 | 370 | 8 | 4 | 459 |
| Same PR #25 main Windows UI rerun | 77 | 512 | 8 | n/a | 597 |

PR #24 local waveOut, reader navigation, all seven Enter diagnostics and prior 34/34 manual checks passed at identical application code; optional real MP3 skipped. Main CI [46606060750](https://github.com/chenjing2000/audioplayer/actions/runs/46606060750); final documentation CI [46617682274](https://github.com/chenjing2000/audioplayer/actions/runs/46617682274). Do not attribute these local results to PR #25.

PR #25 T05 [branch CI](https://github.com/chenjing2000/audioplayer/actions/runs/46793507302) / [PR CI](https://github.com/chenjing2000/audioplayer/actions/runs/46793512090): both first attempts, zero failures; all three named UI scenarios, 458 checks plus 6 workflow smoke (including new tools/ASCII/parser checks). Optional valid-MP3 and waveOut skipped. T01–T04 and earlier exact runs in historical record below. Both T06 [branch CI](https://github.com/chenjing2000/audioplayer/actions/runs/46794609683) and [PR CI](https://github.com/chenjing2000/audioplayer/actions/runs/46794618276) at `28bb499` passed first attempts: 458 distinct checks (77 Core, 369 UI, 8 safeguards, 4 EXE) plus 6 workflow smoke; zero failures. R4 ordinary CI accepted. R5 F01/F02 test-only remediation subsequently passed [branch CI](https://github.com/chenjing2000/audioplayer/actions/runs/46796353260) and [PR CI](https://github.com/chenjing2000/audioplayer/actions/runs/46796359806) at `fbabfb9`.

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

User approved F01/F02/F03. F01: await Closed for still-registered MainWindow fixtures, including hidden or already-closing windows, with a five-second test-only timeout; record cleanup exceptions as failures, attempt remaining owners, signal completion after WPF dispatcher exits. The normal reader and benchmark closures reuse the same helper. F02: fresh WAV path, close synchronously on AnalysisStarted (after cache inspection, before PCM detector is queued) with IsAnalyzing/path check, await Closed and retain exclusive file access/player release checks. This proves cancellation at the analysis-start boundary, not guaranteed interruption of a PCM read in progress. Existing held/faulted selection, analysis and trim shutdown fixtures remain to test waiting. No production modifications. F01/F02 passed the local R6.5B Full suite; R6.5A separately verified gate-scenario failure isolation and normal cleanup. At the R6.5 acceptance stage, hosted CI for the then-uncommitted final tree remained pending; actual device-stop callback loss remains unverified.

F03: archive `archive/comprehensive-review-2026-12-02` was created before the authorized squash merge, verified at final accepted head `d20c1b83c3552b14a2cc1d746ddb23935adeea0f`, and confirmed to contain pre-compaction commit `0331acb`. After merge and tree verification the user superseded the retention requirement and directed deletion of the temporary archive. No tag/release.

## R6 final acceptance (2026-12-02)

The following is local Windows evidence recorded during R6 acceptance for `refactor/comprehensive-review` at HEAD `fbabfb9e90550af9bca1d89f5545e060291d2230`, with the then-uncommitted R6.3.3 `UiChecks.cs` source (SHA-256 `05CECBDEF51615E1A54A33C6C712E8E2C6CF1C2981F9661334A8EE55B4C24F7D`). It is historical local evidence, not hosted CI for the current pushed revision.

| Stage | Command / evidence | Result |
|---|---|---|
| R6.4 workflow smoke | `tools/Test-Workflow.ps1` | 6/6 passed |
| R6.4 publish | `tools/Publish.ps1` | Succeeded; produced `dist/AudioPlayer.exe` |
| R6.4 published EXE checks | `tools/Test-PublishedApp.ps1` | 4/4 passed |
| R6.5A failure isolation | Temporary detached worktree; one intentional assertion failure in the playback command-gate scenario | Expected exit code 1; cleanup marker observed; WebView2 and main-window scenarios continued; 510 UI checks passed and one injected failure; original checkout unchanged; worktree removed |
| R6.5B real MP3 Full suite | `tools/Test.ps1 -Suite Full -AudioDirectory '<real MP3 folder>'` | 81 Core, 512 UI, 8 publishing safeguards; zero failures |
| R6.5C published-app manual checks | User-reported manual acceptance of the published `dist/AudioPlayer.exe` | 16/16 passed: playback/interaction 6/6, Script window 6/6, resources/persistence 4/4 |

R6.5B specifically passed real MP3 album/duration metadata and filename fallback, missing-metadata fallback, concurrent Stop/Seek serialization, and playback lifecycle/seek/file release. The supplied MP3 directory enabled the optional real-MP3 checks that had been skipped in earlier runs.

R6.5C included at least ten large/small subtitle switches without noticeable sustained lag, observation of AudioPlayer/WebView2 memory and handle trends, settings persistence after restart, and source-file release after closing. This is observational evidence, not a quantitative memory-leak test.

The distinct automated assertion total is 605 (81 Core + 512 UI + 8 publishing safeguards + 4 published-EXE checks). The 6 workflow smoke checks are separate. R6.5A is a deliberate negative test and is not included in the pass total.

Still unverified: positive real WAV/MP3/M4A trim with source SHA-256; actual NAudio `PlaybackStopped` callback loss (C04); mixed DPI/multiple monitors; WebView2 initialization/parse cancellation; R6.3.3 deferred-cleanup timeout/late-fault/cancel/race fault injection; M4A playback/listening on the current tree (historical acceptance only); playback responsiveness while resizing the Script window (the manual resize/display/highlight check passed, but concurrent playback during resize was not separately verified). At the R6.5 acceptance stage, the then-uncommitted tree had not yet received hosted branch/PR CI. That acceptance record did not authorize commit, push, merge, version bump, tag or release.
### R6.6 test harness consistency (2026-12-02)

R6.6 changed the three remaining non-atomic failure-counter increments in `tests/AudioPlayer.Tests/UiChecks.cs` to `Interlocked.Increment(ref failed)`. The source contains four atomic increments in total and no remaining `failed++`. Current source SHA-256: C406B833920716FBC320E2772AEB79B2482A22BE8D9C4F2E0A5175716EA94EC1.

The targeted `.\tools\Test.ps1 -Suite UI` run passed 512 UI checks, 77 Core checks and 8 publishing safeguards (597 distinct assertions; zero failures). Valid-MP3 metadata checks were skipped because no local `audio/*.mp3` fixture was supplied. The run reported a temporary WebView2 cache still in use. This was not a Full suite, published-EXE check, workflow-smoke run or hosted CI run. The 597 checks overlap earlier R6.5 evidence and are not additive to the R6.5 total of 605.

No production source, debounce interval, application version, tag or release changed. The R6.6 changes are committed and pushed to PR #25. Final hosted push and PR workflows for the R6 source tree passed: UI 370/370, Core 77/77, publishing safeguards 8/8, workflow smoke 6/6, Publish succeeded and Published EXE checks 4/4. Hosted valid-MP3 metadata tests were skipped because no `audio/*.mp3` fixture was present; audio-device playback checks were skipped because no waveOut device was available. At that stage no merge had been performed; subsequent merge evidence is below.
## Historical evidence

[Complete previous Testing.md](https://github.com/chenjing2000/audioplayer/blob/0331acbc680a47a76eccec1269ecadcae73d6c10/docs/Testing.md) at fixed commit `0331acbc680a47a76eccec1269ecadcae73d6c10` preserves every pre-compaction section, including unsuccessful CI/local runs, exact historical acceptance, manual checklists, PR #1–24 and R0–R4.5 logs/protocols. [Previous HANDOFF.md](https://github.com/chenjing2000/audioplayer/blob/0331acbc680a47a76eccec1269ecadcae73d6c10/docs/HANDOFF.md) preserves historical implementation notes. The archive branch has been deleted, so availability of the historical commit and links is not guaranteed. If the commit remains locally available, use `git show 0331acbc680a47a76eccec1269ecadcae73d6c10:docs/Testing.md` to retrieve original text; historical “pending” headings do not describe current status. T05 final CI evidence is recorded in this live file. [2026-10-13 Health Check](Health-Check-2026-10-13.md) is historical only.


## R6.7 hosted CI for the final R6 source tree (2026-12-02)

The final hosted push workflow [46877283013](https://github.com/chenjing2000/audioplayer/actions/runs/46877283013) and PR #25 workflow [46877292498](https://github.com/chenjing2000/audioplayer/actions/runs/46877292498) both passed on source tree commit `0649cf9808ab5a687075c0971fa11187bf360ced`. Each completed Core and WPF UI regression, workflow smoke, portable EXE publish and published-EXE checks successfully. Results: 77 Core checks, 370 UI checks, 8 publishing safeguards, 6 workflow smoke checks and 4 published-EXE checks passed; publishing succeeded. The hosted runner skipped valid-MP3 metadata checks because no `audio/*.mp3` fixture was present and skipped audio-device playback checks because no waveOut device was available. The local R6.5B Full suite separately passed the supplied real-MP3 checks. At that stage no merge had been performed; no version bump, tag or release was performed.

## PR #25 merge and post-merge acceptance (2026-12-02)

User explicitly authorized Ready for review and Squash Merge. PR #25 merged into main at `68d48d2413cc10a0230ee04af482599272b78265`, parent `efb45a1`. GitHub tree identity was verified: the accepted development head `d20c1b83c3552b14a2cc1d746ddb23935adeea0f` and the squash commit both have tree `fcb4b1269313e4c4befbbbca33ae7bcf3a71dc36`. Before cleanup F03 archive pointed to the accepted head and contained `0331acb`; it was subsequently deleted at the user's direction.

| Stage | Evidence | Result |
|---|---|---|
| Final accepted feature push CI | [46878085336](https://github.com/chenjing2000/audioplayer/actions/runs/46878085336) | Passed |
| Final accepted PR CI | [46878093989](https://github.com/chenjing2000/audioplayer/actions/runs/46878093989) | Passed |
| Post-merge main CI | [46880499078](https://github.com/chenjing2000/audioplayer/actions/runs/46880499078) | 77 Core, 370 UI, 8 safeguards, 4 EXE = 459 checks passed; 6 workflow smoke passed; Publish succeeded |
| Post-merge Windows regression | `tools/Test.ps1 -Suite UI` at `68d48d2` | 77 Core, 512 UI, 8 safeguards = 597 checks passed, zero failures |

Local regression guarded branch, HEAD, tree and clean working tree before running; unchanged HEAD and clean working tree after running. Stop completed before ActiveOperation observation; pending-preview cancellation, held asynchronous gate, real analysis-start close and file-release checks passed. The optional valid-MP3 metadata check was skipped (no fixture); a temporary WebView2 cache still-in-use message was reported. Hosted CI also skipped waveOut playback tests because no device was available. The hosted Actions Node.js 20 deprecation warning is non-blocking. These repeated checks overlap earlier R6 evidence, not additional distinct coverage; no new post-merge Full, manual, standalone EXE or performance run is claimed. Previously listed optional verification boundaries remain unverified.

Closeout documentation CI [46882006609](https://github.com/chenjing2000/audioplayer/actions/runs/46882006609) passed at `1442a1ad6b783420e2d25339dc421889f7161c91`. Local main was synchronized; the merged working branch and temporary F03 archive were deleted. Local and remote listings confirmed main only. No further application regression is required solely for branch deletion or this documentation-only correction. Keep only main long-term, with temporary branches for active work; archive branches require separate justification and authorization. No version bump, tag or release.
