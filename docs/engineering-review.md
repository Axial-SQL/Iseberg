# Iseberg engineering review

**December 16, 2026 • Windows x64 • Baseline 9b51507**

The primary risks were silent loss of edits, running a different document than the user selected, work continuing during shutdown, and unpredictable resource use with large transcripts. The existing separation of the engine, standalone editor and workbench is worth keeping. The changes concentrate on ownership and validation as work crosses those boundaries.

## Decision and scope

Use the Windows CI outputs for an internal pilot once the build, test, package, and runtime checks pass on the merge commit. A desktop rollout also needs the hands-on checks below. An interactive script is trusted code running with the user's permissions. An untrusted script must be reviewed before execution. Neither the command form nor the editor provides process isolation.

The review included code inspection, failure-oriented tests, package-consumer tests, headless UI rendering, application execution, and before/after measurements. The scores below are engineering judgments. A 5 means normal use works with substantial failure cases, 8 means automated coverage includes recovery and abnormal paths, and 10 would require operational evidence from representative installations. Scores do not estimate uptime.

| Area | Before | After | Evidence and remaining exposure |
|---|---:|---:|---|
| File integrity and recovery | 5 | 8 | Conflicting writers, duplicate opens, dirty edits during save and corrupt records tested. An unrelated process can still replace a path after the final check. |
| Execution and debugging | 7 | 8 | F5 rechecks identity and content, F8 checks remote ownership. Breakpoint and nested-prompt suites exercise suspended scopes. A noncooperative native process can still delay stopping. |
| Session lifetime and availability | 6 | 8 | Late stop, duplicate disposal, queued work and discovery cancellation covered. Multi-hour session churn remains to be measured. |
| Remoting | 6 | 7 | Windows named-pipe tests cover remote file conflicts, disconnection and debugging. Real SSH and WSMan authentication need separate coverage. |
| Sensitive data and trust | 6 | 7 | Prompt undo and clearing, quoting, private temporary files and updates improved. Recovery copies still contain plaintext script text. |
| Responsiveness and memory | 5 | 8 | Bounded output queue, background parsing, reduced allocations and style-aware batching. Very large files remain memory-resident. |
| Architecture and maintainability | 6 | 7 | Files, persistence, editing, completion and commands have clearer owners. Workbench partial classes still share mutable UI state. |
| Interface and accessibility | 6 | 8 | Scalable icons, command state, high contrast, system palettes and error navigation tested. Manual screen-reader and mixed-scale displays remain. |
| Build and distribution | 5 | 8 | Reproducible editor locks, package-only hosts, archive extraction, executable checks, WiX validation. Unsigned builds still need installation and upgrade validation. |
| Testability and diagnosis | 7 | 8 | New regression scenarios, repeatable performance probe, separate package checks and test-result artifacts. No long-term crash or hang data is available. |

## Findings and disposition

Each entry links to the implementation or a reproducible test. P0 protects data and execution, P1 covers performance and stability, P2 covers user interaction, and P3 covers verification and delivery.

| Priority | Failure mode | Change and verification |
|---|---|---|
| P0 | A packaged consumer could drift from its dependency lock. Update links pointed to a different repository. | [PR 7](https://github.com/alex-bochkov/iseberg/pull/7) aligned locks, confined the local feed, restored lock bytes even after errors, and pointed the updater at this fork. [Package checks](../build/Test-EditorPackage.ps1) and [update tests](../tests/Iseberg.Tests/ReleaseUpdateTests.cs) cover these paths. |
| P0 | Competing saves, duplicate tabs or recovery cleanup could discard newer text. | [PR 8](https://github.com/alex-bochkov/iseberg/pull/8) added per-path serialization inside the process, content preconditions, same-directory replacement, per-tab exclusion and recovery of newer edits. [Reliability tests](../tests/Iseberg.Tests/ReliabilityTests.cs) race eight writers and preserve newer edits. |
| P0 | One malformed recovery file could disrupt restoration. | Invalid records are isolated and left for inspection. Record identity, encoding and manifest data are validated. Settings are snapshotted before asynchronous writes. Windows relies on the parent folder's access controls. |
| P0 | F5 could launch changed content. A stale remote document could run after reconnection. | [Run target validation](../src/Iseberg/WorkbenchControl.Files.cs) checks ownership, version, dirty state and connection. The [run path](../src/Iseberg/WorkbenchControl.axaml.cs) checks the request after modal choices and breakpoint synchronization. Tests switch tabs and edit behind the save prompt. |
| P0 | Active discovery could delay shutdown. Password text or malformed literal quoting could outlive its intended scope. | [Engine](../src/Iseberg.Core/PowerShellSession.cs) cancellation and lifetime checks, prompt cleanup and PowerShell-aware quote escaping. Regression tests include discovery on shutdown and typographic apostrophes. Managed strings cannot guarantee memory erasure. |
| P1 | Output could outrun rendering and freeze the UI. | [PR 9](https://github.com/alex-bochkov/iseberg/pull/9) bounds pending output per session, reports dropped history, preserves draft text, coalesces progress and indexes visible spans. [Tests](../tests/Iseberg.Tests/ResponsivenessTests.cs) cover ordering, Clear-Host, ANSI styles, Unicode trimming and overload. |
| P1 | Ordinary input could parse the entire script. Older work could replace newer diagnostics or commands. | Completion rejects ordinary characters before parsing. Analysis snapshots follow debounce and run off the UI thread. Version, runspace and lifetime checks reject stale results. An active synchronous parse may finish before cancellation takes effect. |
| P2 | Hard-coded icons and inconsistent availability obscured current state. | [PR 10](https://github.com/alex-bochkov/iseberg/pull/10) introduced scalable icons, adaptive colors, labeled execution controls, active layout indicators, path tooltips and next-error navigation. [Appearance tests](../tests/Iseberg.Tests/WorkbenchAppearanceTests.cs) cover minimal size, theme changes and host preferences. |
| P3 | A successful publish could still yield an incomplete ZIP. A GUI process could exit without finishing the test. | [Archive verification](../build/Test-Distribution.ps1) extracts into a fresh path with spaces. [Process checks](../build/Invoke-IsebergCheck.ps1) require expected output, the correct exit code and bounded execution. The native editor host uses the newly packaged editor. |

## Performance evidence

The same Release harness ran against the assemblies immediately before and after the performance changes on Debian 13 x64 with .NET 10.0.0 and tiered compilation off. Two warmups preceded seven measured samples. Times and allocations are separate medians. Allocations cover the calling thread.

| Operation | Before | After | Allocated before | Allocated after |
|---|---:|---:|---:|---:|
| Append 10,000 plain console lines in five batches while preserving a draft | 15.004 ms | 3.141 ms | 15,790,504 B | 2,286,432 B |
| Check 24 ordinary end-of-text characters in a 1,001-line script | 58.209 ms | <0.01 ms | 57,984,576 B | 576 B |

The first measurement covers transcript updates. The second measures the early return for ordinary typing. Neither includes the window compositor, a real completion query, or end-to-end keyboard latency. Use [the benchmark](../build/Iseberg.Benchmarks/Program.cs) with the same machine, runtime and configuration for comparisons.

~~~powershell
$env:DOTNET_TieredCompilation = '0'
dotnet run -c Release --project build/Iseberg.Benchmarks
Remove-Item Env:DOTNET_TieredCompilation
~~~

## Verification and rollout

The local Release run passed 370 workbench and 43 editor tests. A package-only build passed all 43 editor tests again. The extracted local build passed runtime checks with PowerShell 7.6.11. Removing a required assembly and adding extra files to a compact layout both caused verification to fail as expected.

The [Windows build](https://github.com/alex-bochkov/iseberg/actions/workflows/build.yml) is the release candidate check. Inspect the workflow run for the exact commit. The editor suite runs against both the project and the locally built package. Count the repeated suite once when reporting distinct tests. Linux validation in this review excluded 15 named-pipe cases because the environment denied pipe creation. The Windows workflow runs the full suite without that filter.

| Check before wider rollout | Acceptance criterion |
|---|---|
| Clean Windows VM and an upgrade from a previous install | Launch from Start and the command line, verify file associations and PATH, uninstall, reinstall and retain user preferences. Exercise both ZIPs as a standard user. |
| Recovery and rollback | Force-close an instance with local drafts and an external file edit. Restore detached drafts without overwriting disk contents. Keep a separate copy of the user data directory and the previous verified package before upgrading. |
| SSH and WSMan | Connect to approved endpoints, edit a remote file, interrupt transport and reconnect. Confirm stale tabs cannot execute and local runspaces and breakpoints remain usable. |
| Accessibility | Exercise keyboard-only usage, Narrator, a Windows contrast theme, 100 to 200 percent display scaling, monitor changes and native credential dialogs. |
| Endurance | Run multiple tabs with sustained output, cancellations, debugging and repeated open/close operations for a full workday. Track private bytes, handles and UI responsiveness. Investigate unbounded growth or stuck operations. |
| Distribution | Confirm publisher identity, signing, release ownership and version before publishing. CI artifacts are unsigned. Tags and release publication have separate distribution side effects. |

Stop rollout on lost edits, execution against the wrong target, startup hangs or broken recovery. Close the application, preserve settings and drafts, reinstall the prior verified package and compare recovered documents to disk before saving. Keep credentials and private script contents out of issue reports.
