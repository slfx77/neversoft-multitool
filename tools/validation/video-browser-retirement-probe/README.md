# Native retirement probe

Current R11 Audio9 passes all nine controlled observations with normal exit0, process absence, lease release and zero cleanup failures. Graph, probe Full23/0 and four-document source/payload binding pass against retained R9 appcaacf744. Two existing probe reflection findings remain open; real decoding/playback and full-application acceptance remain separate. R9/R10 failed receipts stay historical.

## Modes and current coverage

Pass a new receipt path and at most one mode. Omitting the mode keeps the
existing 26-observation Video cohort. `--bitmap-reset` selects its 13 authored
Bitmap observations; they remain unexecuted. `--audio-reset` selects the nine
controlled Audio observations qualified by R11 above. Those counts and behaviors
are unchanged by the new mode.

`--image-expansion` is a new, **unbuilt/unexecuted** source candidate. It exercises
the real Texture tab's ten planned expansion scenarios using tiny authored image
fixtures, actual decoders, browser generations and source leases. Marked
read/cursor/cancellation checks cover only part of requirement8: deterministic
snapshot-cleanup failure injection remains open. The original ten requirements
are retained in the [source plan](../../../docs/complexity/texture-expansion-streaming-20261019.json).

For this mode only, a normal exit0 means its authored observations and cleanup
passed. The receipt separately records `coverageStatus=COVERAGE_INCOMPLETE`,
`snapshotCleanupFailureCovered=false`, `fullTenItemAcceptance=false` and
`overallAccepted=false`. A successful measured subset cannot establish complete
Texture acceptance. Existing modes retain their original result schema and exit
behavior. No new real-game image, native interaction, playback or release result
is claimed by source preparation. The [scoped harness note](../../../docs/texture-expansion-native-probe-20261020.md)
records the exact witness mapping and limits.

The following sections preserve the earlier attempts under their actual source;
their old candidate/next-step wording is historical rather than current status.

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

R7 builds the diagnostic at NMT 5b0f04dd/exact15d and passes graph validation,
probe-only Full compilation (23 warnings/0 errors, 28.86s) and source/deployed binding
against retained Windows935. Native PID 71536 again exited 0xC000027B before observations.
Its stderr now identifies HRESULT 0x80004005: Cannot locate resource from
`ms-appx:///NeversoftMultitool/App/Styles/TabStyles.xaml`, at OnLaunched line 56.
There was no timeout or forced termination; process absence, lease release and empty
cleanupFailures were recorded. Audio9 remains unaccepted. R7 receipts remain in
canonical Shared `TestOutput/nmt-native-audio-retirement-20261020/probe-r7`.

The next source-only correction changes exactly that URI to
`ms-appx:///App/Styles/TabStyles.xaml`, matching production App.xaml:12 and the existing
SDK PRI dump's `Files/App/Styles/TabStyles.xbf` embedded resource. Unpackaged WinExe
resources use the application root; the app-name path prefix was incorrect. R7's final
probe PRI already contains the exact retained TabStyles and AudioConverterTab XBF bytes
at zero-based offsets 200756 and 210628, respectively; no resource copy or project change
is needed. Existing application and dependency payloads remain retained.

That one-URI successor was subsequently built/bound and launched at R8. Constructors,
diagnostic handler, mode/context checks, dictionary order, assertions and Handled behavior
were unchanged. The handler still writes native unhandled failures to redirected stderr
without suppressing or accepting them; handled scenario failures remain in the result JSON.
No Audio observation, playback or lifecycle acceptance follows from successful resource loading.

## R8 detached-XAML localization failure and current source candidate

R8 native PID 53212 exits 1 with empty stderr, process absent, lease released and
no cleanup failures. Its result JSON records `observations: []` and an
`XamlParseException` assigning `NeversoftMultitool.LiveText.Keys` during actual
`AudioConverterTab.InitializeComponent`. The URI/native launch gate was passed;
all nine lifecycle observations remained unreached. Preserve the canonical Shared
`TestOutput/nmt-native-audio-retirement-20261020/probe-r8/audio-reset-native-1.json`
and `audio-reset-native-1-exit.json`; no prior failure is replaced.

The narrow Windows source successor preserves eager declarations through an
available target or real-window controller and defers only unowned declarations
through existing Shared `Localization.BindKeys`. Initial `ConfigureStatus` assigns
the whole tab its retained window context before initializing the output folder.
Later source scopes retain that owner. This probe creates its real controller with
NMT `ExploreStrings.Create` and configures status/root ownership before mounting
and draining the tab. No dummy MainWindow, Shared API, construction flag or
reflection owner override is introduced. All nine assertion expressions, helpers,
mode/options, deadlines and cleanup bodies are unchanged.

This successor is **UNBUILT/UNEXECUTED**. Retained Windows935 is unchanged and
still contains the old callback. Before another run, purposefully build/bind the
Windows application from the new source, then build/bind a successor probe against
that actual application and dependencies. A probe-only refs=false build against
retained935 or a portable test cohort does not qualify this change. Shared's
existing ancestor-load and explicitly owned unopened-menu fixtures are reusable
mechanism coverage, not NMT acceptance. Full tab context does not automatically
adopt detached menu targets without visual ancestry. Scoped raw-source/body
evidence: [audio-localization-construction-20261020.json](../../../docs/complexity/audio-localization-construction-20261020.json).

## R9 actual lifecycle result and diagnostic successor - October 20, 2026

R9 builds/binds the localization repair at NMT `caacf744` (implementation
`2d683fa3`), exact Shared `15d3458e`. Its purposeful application Full build passes
293 warnings/0 errors in208.46s, with zero changed-driver warnings and actual
LiveText/AudioConverterTab source/PE/PDB binding. The exact graph gate passes;
the matching probe Full build passes23warnings/0errors in27.31s and four-document
source/deployed binding. Two existing S3011 reflection findings remain separate
source-quality debt; successful compilation does not clear them.

Native PID53276 reaches the configured actual Audio tab. Empty-folder generation
publication and the armed native reentry witness pass; observation3,
`audio-synchronous-native-reset-reentry-joins-published-marker`, fails and six
later observations are unreached. Exit1 is normal: no timeout/forced termination,
empty stderr, process absent, lease released and no cleanup failures. Audio9
is not accepted. The receipt omits the individual callback-count, timing,
callback-exception and task-identity values, so which conjunct failed is unknown.
No production reset defect or behavioral cause is established.

The probe-only successor adds those four values only when the original combined
Check fails. Its exact name/boolean, nonthrowing callback, nine-observation
inventory, deadlines, cleanup and JSON schema remain unchanged. The original
Check exception remains the inner exception in the existing managed failure
receipt; no console/stderr write or native-ABI exception is added. This diagnostic
source was **UNBUILT/UNEXECUTED** at checkpoint `1c01c7af`; its actual R10 result
below retains the original failed assertion and does not repair or accept the behavior.

Actual R9 references/hashes and the single-callable source review are in
[audio-reset-reentry-diagnostics-20261020.json](../../../docs/complexity/audio-reset-reentry-diagnostics-20261020.json).

## R10 diagnostic result and callback witness correction - October 20, 2026

Actual R10 preserves the failed observation and records `callbacks=3`,
`callbackBeforeReturn=True`, `callbackFailure=none` and `sameTask=True`.
The exact-one count was the observed failing conjunct. Timing and task-identity
fields were overwritten by later callbacks, so those final values do not prove
that every earlier callback joined correctly. No callback exception was recorded.
R10 remains2pass/1fail/
6unreached, normal exit1, process absent and lease released. Its original result
and exit receipts remain in canonical Shared
`TestOutput/nmt-native-audio-retirement-20261020/probe-r10-reset-diagnostics/`.

The source-only fixture correction requires at least one notification and checks
every observed callback: all must enter before the outer call returns, none may
throw, and every returned task must reference the first retained task. That first
task must also reference the outer reset task. AND accumulators, a count, the
first task and first exception keep O(1) witness storage; the native callback
still neither throws nor awaits. Native notification multiplicity is incidental;
the synchronous published-task contract remains strict for every callback.

All nine observation names, witness arming, held-lease/failure/retry scenarios,
deadlines and cleanup remain unchanged. This is a probe-fixture correction,
**UNBUILT/UNEXECUTED** at `ac241325`, with no production lifecycle repair; its later R11 controlled result is recorded below.
Every-callback behavior requires the corrected native probe to run. Scoped
source/range evidence is in
[audio-native-reentry-witness-20261020.json](../../../docs/complexity/audio-native-reentry-witness-20261020.json).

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

## R11 controlled Audio9 result

Current R11 at source `da98af76` / fixture `ac241325` passes all nine controlled
native observations against the retained Windows application `caacf744`, exact
Shared `15d3458e`. Graph, probe Full23 warnings/0errors (26.08s) and four-document
source/payload binding pass. Native process73800 exits0 normally, is absent,
releases its lease and records no cleanup failures. Two existing reflection
findings remain; this proves the controlled source-retirement scenarios, not
real decoding/listening, complete shutdown, or application/release readiness.

Every observed callback joins the exact outer task; the passing run does not log
the callback count. All nine scenario names and cleanup/deadline contracts remain.
R11 uses the retained app/dependencies and has no production lifecycle patch.
[Scoped result and original failures](../../../docs/audio-source-retirement-20261019.md).
