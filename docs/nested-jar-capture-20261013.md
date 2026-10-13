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
costs, public byte-array reads, or nested non-JAR buffering. It does not make this
synchronous API cancellable through a new token.

The one-statement S1854 suppression preserves the intermediate cursor owner:
if constructing the snapshot preparation throws, the catch path must still be
able to retire that cursor. The assignment is required for exception cleanup.
The [callable inventory](nested-jar-complexity-20261013.json) records source hashes
and the costs of admission, metadata, retirement and the regression helpers.

## Qualification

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
