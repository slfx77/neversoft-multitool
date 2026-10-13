# Nested JAR input capture

Nested JAR browsing now opens the exact selected archive entry through its
streaming adapter and captures it with the existing Shared snapshot owner.
It no longer requires the complete nested package as a managed byte array.
The child retains an independent ZIP reader and snapshot, so closing its parent
does not invalidate child reads. Completed member cursors also survive child
retirement.

Full input capture still precedes manifest and path validation. Existing depth,
size, duplicate-path and malformed-package rules remain. Source exceptions and
cancellation retain their original identity; failed cleanup remains reachable
through the existing ordered retirement mechanism. Synchronous callers with a
nonpumping synchronization context can finish admission and disposal.

Copy staging is bounded. Capturing a package of n bytes costs O(n) input I/O and
temporary disk; ZIP metadata still scales with entry count and names. A parent
adapter may itself capture or decode its entry. This change does not remove those
costs, public byte-array reads, or nested non-JAR buffering.

The cancellation follow-up adds an admission-token overload while retaining the
original one-argument filesystem and backend methods. JAR admission passes this
token to the parent entry stream and Shared's bounded capture. Cancellation is
checked before and after synchronous ZIP metadata validation; that metadata walk
itself and other nested parsers retain their existing synchronous behavior.
The default interface overload only checks before calling a legacy implementation.

Nine existing CLI, mobile and mesh call sites now forward their operation token.
This improves cancellation timing during admitted JAR capture without changing
format semantics or admitted-source ownership. CUT, NDS and SDAT extraction
explicitly retain their documented noncancellable snapshot preparation.

Animation, source-rig and script catalogs now forward cancellation and retain
marked failed-admission prerequisites before retiring children and parent archives
(`1d76b6d6`). Source-I/O failures use the same ordered retirement. Source-rig and
script catalogs also retain retryable owners for successful synchronous disposal
(`029d7725`); callers must retain a failed catalog to request an explicit retry.
See [catalog admission](catalog-admission-retirement-20261013.md) and
[catalog disposal](catalog-disposal-retirement-20261013.md) for their qualified
scope and remaining native acceptance.

Explore links the request and current source-generation tokens for admission and
disposes that link after the open. Any returned child is registered before the
post-open cancellation checks. Successful children and already admitted jobs keep
their independent ownership; later request cancellation or source replacement
does not cancel their reads. A cancellation after capture but during original
cursor retirement cannot publish a child, and failed retirement remains retryable.

The one-statement S1854 suppression preserves the intermediate cursor owner:
if constructing the snapshot preparation throws, the catch path must still be
able to retire that cursor. The assignment is required for exception cleanup.
The [callable inventory](nested-jar-complexity-20261013.json) records source hashes
and the costs of admission, metadata, retirement and the regression helpers.

## Qualified predecessor

The source candidate retains exact Shared
`8e7fe705633ae390a5d8cc657ba3fdddcb800bf8`. All 56 affected archive and retirement
tests pass, including 14 new cases, with no skips. The locked Release/Full
portable/test build passes with 921 existing warnings and zero errors; changed
files have no diagnostics. The locked Release/Full Windows build also passes
with 311 existing warnings, zero errors and no changed-file diagnostics.

The first test attempt terminated because the new observing stream helper called
its own overrides recursively. Its corrected successor retains every assertion
and completes all cases. The first build's two introduced findings are resolved:
the context callback parameter matches its base declaration, and the required
exception-cleanup assignment has the narrow justification above.

Canonical evidence is in Shared `TestOutput/nmt-nested-jar-20261013/` and
`docs/validation/nmt-nested-jar-20261013.json`. Native interaction, existing
diagnostic debt and broader program acceptance remain separate.

The admission-cancellation successor adds nine focused cases: explicit pre-cancel
gates, cancellation during original close, request and generation cancellation
during a paused copy, failed-close retry, and admitted-job survival through both
Explore routes. The final selected cohort passes all 105 cases with no skips.
The final locked Release/Full portable test-project build passes with 311 warnings
and zero errors (3:42.17); runtime recompiles while unchanged test sources retain
the earlier Full test-compilation evidence of 614 warnings and zero errors. The
final locked Release/Full Windows build passes with 311 warnings and zero errors
(4:29.54). Both use isolated compilation and MaxNodes 1.

Comparing all unique warning identities across the complete qualifying logs,
including project/restore diagnostics, against both predecessor logs finds no
new warnings. The 50 initially introduced source-location diagnostics are
resolved: ordinary test calls forward the test token, the asynchronous read is
awaited, two XML references name the retained overload, and runtime callers make
the forwarding or legacy noncancellable policy explicit. One deliberate old-API
test retains its narrowly documented analyzer suppression.

Evidence, exact commands, checkout and payload hashes, and the explicit commit
manifest are in Shared `TestOutput/nmt-nested-cancellation-20261013/`.
These results bind checkout bytes, not a wholly clean committed test tree:
inherited Mobile corpus edits remain preserved and outside the eventual single
token-argument hunk. The Shared pin and inherited staging are unchanged. Native
interaction, broader corpus acceptance and the catalog lifecycle follow-up above
remain unqualified by this bounded component. The catalog follow-up is qualified
separately by the successor checkpoints above.
