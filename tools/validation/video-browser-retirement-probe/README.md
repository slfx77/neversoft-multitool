# Native retirement probe

Actual R6 probe-only graph, build and source/payload binding pass. Native Audio9 is **not accepted**: its process exited before writing observations. Earlier video/bitmap evidence does not qualify audio.

The transitive-reference correction passed the exact app/RID-empty path/count/hash gate at R6; probe-only Full compilation reported23warnings/0errors in31.97s. The retained app and dependency payloads were not rebuilt or changed.
The retained `gui-source-r3/windows-probe-build.log` reports WMC1006 for RID-specific
WinUI/Direct3D12 paths; their existing library producers use non-RID paths. Local .NET SDK
10.0.401 `Microsoft.PackageDependencyResolution.targets:489-494` adds transitive project
references without the application's clear-RID edge metadata; `Microsoft.Common.CurrentVersion.targets:2133-2140`
then queries their target paths even with `BuildProjectReferences=false`. The first explicit-edge
correction did not cover those fresh items: preserved `probe-r5/project-reference-paths.json`
contains duplicate slash/backslash item identities with the same normalized project path, one
with correct non-RID output and one with absent RID-qualified output. The graph guard rejected
that evaluation before compilation. R4 separately failed because its evaluator omitted
`AnalyzerProfile=Full` and selected absent development assets; its corrected R5 evaluator
successfully exposed the graph failure. Neither attempt built or ran this probe.

The project now annotates only the two SDK-created WinUI/Direct3D12 items by normalized `FullPath`,
before `AssignProjectConfiguration` copies their metadata. Its target explicitly depends on
`IncludeTransitiveProjectReferences`; it does not add duplicate explicit edges. The application’s
clear-RID library contract is retained, and its RID-specific application reference is unchanged.
WinUI supplies the controls/resources; Direct3D12 satisfies NMT's metadata/XAML dependency without
claiming direct renderer coverage. No binary paths, payload copies or transitive-reference
disable switch replace the normal project graph. The exact path/count/hash guard remains required.

The R6 Audio process74152 exited with signed code-1073741189 (0xC000027B) before
writing its result JSON. It was not timed out or forcibly terminated; its process is absent,
its workload lease was released, and cleanupFailures is empty. Both redirected logs are empty.
No Audio observation, listening or lifecycle pass follows from the build. R6 receipts remain in
canonical Shared `TestOutput/nmt-native-audio-retirement-20261020/probe-r6`.

The follow-up registers a native UnhandledException diagnostic before XAML initialization.
It writes the original exception/HRESULT to the existing redirected stderr without setting
Handled, suppressing the crash, changing assertions, or accepting a failed run. This diagnostic
successor is UNBUILT/UNEXECUTED; its next coordinated probe-only build/binding and native run
will identify the failure before a production change is chosen. Existing application builds
and portable tests are retained; protected dependencies and exact graph gates stay unchanged.

The existing executable accepts a new JSON receipt path followed by at most one optional mode:

- No flag: unchanged video scenarios.
- `--bitmap-reset`: existing bitmap scenarios.
- `--audio-reset`: five bounded audio scenarios below. Both flags together are rejected before application launch.

Audio uses the actual `AudioConverterTab`, real configured window/status/localization services,
production provider order, actual browser snapshots and `ExploreSourceLifetime`. The actual folder
scan runs on an empty directory; a four-byte borrowed-read witness is created only after discovery.
No codec, user corpus, output conversion or application singleton is invoked.
Before constructing the real tab, the existing `UserSettings.OverrideStorageForTesting` seam redirects
its volume/settings reads and any writes to a new `audio-settings.json` inside the owned fixture,
with legacy migration disabled. Ordinary storage is restored only after actual tab disposal succeeds;
only that exact owned settings file is then removed. Toolbar initialization still reads its existing
workflow view-mode setting directly; this probe neither changes that mode nor intentionally writes it.

1. Actual empty-folder load publishes the captured source generation through the configured native browser.
2. An actual acquired input lease keeps the source readable after browser/root release. A nonthrowing
   native `IsEnabled` callback reenters reset before its outer call returns and must receive the exact
   prepublished task. Assertions run outside the native ABI. Missing synchronous notification fails.
3. The first controlled root close fails once, without an immediate retry or temporary-file deletion.
4. An older failed root and fresh real lifetime both receive one independent attempt. Normal loading
   correctly waits for old cleanup; this scenario therefore injects a real constructed/frozen fresh
   lifetime into the existing source field, rather than claiming ordinary admission succeeded.
5. Explicit reset retries finish prerequisites once, release the original sources last and permit
   the tab's own temporary-directory removal.

All modes retain the existing 40-second scenario deadline, 10-second final cleanup deadline, normal
window closure and immutable original-fixture check. A future owner launcher must also enforce its
process deadline and lease cleanup. Audio finalization explicitly retries at most three tab-disposal
attempts to release controlled once-failing prerequisites after an already failed scenario; it never
turns a failed assertion into a pass or deletes fixture paths while source ownership remains pending.
Held-lease, browser, tab and localization cleanup are attempted independently; every cleanup error
remains a failed receipt even if a later explicit attempt releases the resource. Pending roots or an
unrestored settings override prevent fixture deletion.
Unexpected cache files prevent nonrecursive fixture cleanup.

Native TabStyles loading, status/control initialization, reflection signatures and callback timing
remain actual execution gates. This source does not establish playback, conversion fidelity, full
application shutdown or replacement admission during a persistent prior cleanup failure.
