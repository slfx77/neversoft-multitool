# Audio source retirement

Current R11 at source `da98af76` / fixture `ac241325` passes all nine controlled
native observations against the retained Windows application `caacf744`, exact
Shared `15d3458e`. Graph, probe Full23 warnings/0errors (26.08s) and four-document
source/payload binding pass. Native process73800 exits0 normally, is absent,
releases its lease and records no cleanup failures. Two existing reflection
findings remain; this proves the controlled source-retirement scenarios, not
real decoding/listening, complete shutdown, or application/release readiness.

The initial source candidate at NMT e9a023cfe93cdc7ab8bf26a4532ca68caf5de9ac uses unchanged recorded and working
Shared 15d3458e67a4feb407f10175684ff40049069606. It was **unbuilt / unexecuted** at that initial checkpoint.
The separately authored native probe was also unexecuted at that checkpoint. Earlier qualification
retains its recorded source limits and does not qualify this Windows-only change.

Audio delegates failed root cleanup retention and explicit retry to existing
Shared RetainedAsyncDisposal. Raw pending roots remain until scan, preview and
conversion readers drain, allowing a failed scan to move its root behind its
declared failed child in the existing preview owner chain. Remaining roots
transfer to captured handles before any retry callback. Older failed owners get
one explicit retry, then each fresh handle gets its first attempt. New failures
wait for a later reset.

The reset task now publishes before native/user callbacks. This deliberately
repairs synchronous reentry; overlaps join complete retirement. Caught cleanup
and cancellation keep the existing aggregate. Genuinely escaping cancellation
keeps canceled task status and token; the TCS does not promise original awaited
OCE identity. Private preview files remain while any raw or Shared-retained root
is pending, including final disposal.

Preview owners, child-before-source barriers, real leases, conversion drain,
playback, decoding, checks, focus and selection retain their existing owners.
No decoder, lifetime framework, worker or automatic retry was introduced.

Windows compilation/source binding and native held-lease, explicit-retry,
reentry and temp-retention observations remain required. Marked scan failure,
source replacement and full-tab shutdown are not closed by this source review.
No performance, codec, GUI fidelity, platform or release acceptance is claimed.
The scoped review is docs/complexity/audio-source-retirement-20261019.json.


## Qualification — October 20, 2026

Committed source935/exact15d now passes the scoped112-case test successor and
Windows293/0 build with actual source binding. The four changed Windows drivers
report no warnings. The probe build failed WMC1006; native Audio9 did not run,
and other native lifecycle gates remain open. Earlier unbuilt and historical
results above retain their original source scope.
[Exact results and limits](../../Multitool.Shared/docs/foundation-source-qualification-20261020.md).


## Actual native probe attempt — October 20, 2026

R6 fixes the transitive project graph and passes its exact path/count/hash gate,
probe-only Full build23warnings/0errors31.97s and source/deployed binding against
retained Windows935. No application or Shared dependency rebuild was needed.
The native process exited0xC000027B before writing observations, with empty logs,
normal deadline/cleanup handling, process absent and lease released. Audio9 is
not accepted. The diagnostic-only successor reports native unhandled exceptions
without handling them; it is unbuilt/unexecuted. Playback, lifecycle and broader
acceptance remain open. Preserve all earlier failures and original source scopes.

R7 also passes the exact graph gate, probe-only Full build (23 warnings/0 errors,
28.86s) and source/deployed binding at NMT 5b0f04dd/exact15d against retained
Windows935. Native PID 71536 exited 0xC000027B before producing any Audio9 observations.
Its new diagnostic stderr reports HRESULT 0x80004005 and the missing
`ms-appx:///NeversoftMultitool/App/Styles/TabStyles.xaml` resource, OnLaunched line 56.
The process is absent, lease released, no timeout/forced termination and no cleanup failures.
All R7 receipts remain in canonical Shared
`TestOutput/nmt-native-audio-retirement-20261020/probe-r7`.

The following source-only correction removes just the app-name URI path prefix,
using `ms-appx:///App/Styles/TabStyles.xaml` as production App.xaml:12 already does.
The existing SDK PRI dump identifies an embedded `Files/App/Styles/TabStyles.xbf`;
the exact retained TabStyles and AudioConverterTab XBF bytes are already embedded
in R7's final probe PRI. No resources are copied and no project/default/assertion,
handler or Handled policy changes. This successor remains **UNBUILT/UNEXECUTED**;
future probe-only build/binding and native observations remain required. The scoped
source/range evidence is [native-probe-launch-diagnostics-20261020.json](complexity/native-probe-launch-diagnostics-20261020.json).


## R8 construction failure and localization successor - October 20, 2026

R8 passes graph/build/source-deployed binding and the URI correction reaches the
probe window and writes its observation JSON. Native PID 53212 exits 1, with empty
stderr, process absent, lease released and no cleanup failures. The result is
failed with `observations: []`: `XamlParseException` reports failure assigning
`NeversoftMultitool.LiveText.Keys` during `AudioConverterTab.InitializeComponent`,
before any of the nine observations. Native launch/resource admission succeeded;
no lifecycle assertion or lifecycle acceptance was reached. Preserve the actual
[result](../../Multitool.Shared/TestOutput/nmt-native-audio-retirement-20261020/probe-r8/audio-reset-native-1.json)
and [exit receipt](../../Multitool.Shared/TestOutput/nmt-native-audio-retirement-20261020/probe-r8/audio-reset-native-1-exit.json).

Detached XAML currently calls `LiveText.Owner(target).BindKeys`; with neither an
attached context nor a real MainWindow, that fallback assumes an unavailable
window. The narrow source repair retains eager binding through an available
target/window controller and otherwise registers declarations through existing
Shared `Localization.BindKeys`. It creates no controller or global registry.
`ConfigureStatus` attaches the complete tab's initial window context before the
output-folder initialization, within the existing first-pane branch; later source
scopes cannot replace that retained pane owner. The probe uses the real NMT
`ExploreStrings.Create` catalog and configures status/root context before mounting
and draining the tab. All nine assertions, lifecycle helpers, options, deadlines
and cleanup bodies retain their exact source bytes.

Shared's context assignment adopts only its target; descendant declarations adopt
on Loaded. Existing normal-window eager behavior, including unopened detached
menu captions, remains available. This does not audit standalone detached menus
or remove the existing direct-binding owner contract. Existing Shared native
`CheckAncestorLoaded`/`CheckDetachedMenu` source and the recorded historical
10-case/43-assertion localization gate support the reused mechanism, not this
NMT successor.

This Windows-only source is **UNBUILT/UNEXECUTED**. Retained Windows935 remains
unchanged and contains the old LiveText callback. A purposeful Windows application
build with changed-source diagnostics and actual source/PDB/deployment binding,
then a new probe build/binding against that application, are required before
another native Audio9 run. A portable test cohort or probe-only refs=false build
against retained935 cannot qualify this repair. No playback, conversion or wider
application acceptance is claimed. Exact raw ranges/body identity and analytical
costs are in [audio-localization-construction-20261020.json](complexity/audio-localization-construction-20261020.json).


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
[audio-reset-reentry-diagnostics-20261020.json](complexity/audio-reset-reentry-diagnostics-20261020.json).

## R10 diagnostic result and callback witness correction - October 20, 2026

Actual R10 retains the failed observation and reports `callbacks=3`,
`callbackBeforeReturn=True`, `callbackFailure=none` and `sameTask=True`.
The exact-one count was the observed failing conjunct. Timing and task identity
describe only the final callback because earlier values were overwritten; they
do not qualify every earlier callback. No callback exception was recorded.
The result remains2pass/1fail/6unreached, normal
exit1, process absent and lease released. The original R9/R10 receipts and failed
assertion remain historical evidence, with no production reset defect established.

The probe fixture now requires at least one callback and accumulates every
callback's synchronous-before-return and task-identity checks. It retains the
first returned task, ANDs every later task's reference identity, preserves the
first callback exception, and finally compares the retained task with the outer
reset task. No callback exception escapes the native ABI. Count, booleans, first
task and first exception use O(1) state without an event list.

This corrects incidental notification-count assumptions while retaining the
strict prepublished-task contract for every callback. All nine observation
names, witness arming, source/held-lease/failure-retry scenarios, cleanup and
deadlines are unchanged. The correction was **UNBUILT/UNEXECUTED** at `ac241325`; it changes no
production lifecycle code and does not establish every-callback acceptance.
The [compact callable addendum](complexity/audio-native-reentry-witness-20261020.json)
records exact source ranges and original R10 evidence references. This source
checkpoint has no accompanying SDK, test or native run.

## R11 controlled native result - October 20, 2026

The corrected witness passes: at least one callback is observed, every callback
enters before outer return and returns the identical published task, and none
throws. The passing receipt does not log the number of callbacks; R10's count3
belongs to its earlier failed run. All nine authored observations pass, including
held-source readability/retirement, independent failed/fresh roots, explicit
retry and temp retention, plus unchanged fixture bytes. No production repair was
added by the fixture correction.

Original R9/R10 failures remain recorded. R11 rebuilt only the probe; the actual
R9 app and dependency payloads were retained. Its two S3011 reflection findings
remain open, so source-quality and full-application acceptance are separate.
The [callable addendum](complexity/audio-native-reentry-witness-20261020.json)
links the actual R11 receipts and their hashes. There was no extra native retry.
