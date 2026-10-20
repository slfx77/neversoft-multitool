# Audio source retirement

This source candidate at NMT e9a023cfe93cdc7ab8bf26a4532ca68caf5de9ac uses unchanged recorded and working
Shared 15d3458e67a4feb407f10175684ff40049069606. It is **unbuilt / unexecuted**.
The separately authored native probe is also unexecuted. Earlier qualification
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
