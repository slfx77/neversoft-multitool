# Prepared playback storage retirement

The unchanged runtime at NMT `785fd9c832103b7df19d64f5410dba1efc29e460`
and exact Shared `15d3458e67a4feb407f10175684ff40049069606` passed scoped
qualification: Full portable 1,484 warnings / zero errors, Windows 1,037 warnings /
zero errors, and 112 cases across 66 methods with no failures or skips. Actual
source/payload correspondence covers 13 PE/PDB pairs, 28 documents and 66 source
occurrences under the retained `fc805d77` freeze. The original test-launcher
reporter-flag rejection occurred before tests and remains separate from the
subsequent passing run.

Seven new test diagnostics from that build remain recorded open: five S5034
ValueTask findings and two S8969 redundant null-forgiving operators. The current
**test-only correction is unbuilt / unexecuted**. It routes ten repeated retirement
callbacks through one fresh-Task helper and removes only those two operators.
Assertions, tokens, counters, retry order and the 112-case inventory are unchanged.
No runtime, Shared pin or dependency source changed; the passing test payload and
its source proof still refer to the previous test bytes.

The Shared compatibility checkpoint is based on the prior `0a2093e6` pin. Root
deliberately adopted seventeen exact canonical `a4f4a914` blobs, including their
required test fixture. No Shared source was authored inside the consumer checkout.
Earlier NMT and canonical qualifications retain their recorded source limits.

Ordinary encoded audio and eligible VAG preparation now retain a completed
PreparedMediaFile failure owner before their existing cursor and returned-file
owners. They publish NMT's existing playback-retirement marker and preserve the
original error, cancellation token, independent cleanup diagnostics and
returned-file path diagnostic. Declared failed storage receives no fresh cleanup
attempt in these catches.

XA uses AudioSourceInput to retire its borrowed range, snapshot, observer and
original cursor. That inner boundary now defers those components behind failed
prepared storage, before XA's outer catch can run. Existing process ownership
remains first. A distinct normalized source error receives the completed producer
subset before input cleanup; aggregate children and declared preparation links
remain visible. The growing outer input graph is projected only after all its
markers finish publishing. The snapshot convenience and completed-snapshot
retirement paths use the same preparation gate. XA retains any returned file
behind that complete input owner when this new failed-storage condition applies;
ordinary successful-return cleanup stays unchanged.

Seven appended test methods supply fourteen literal cases. The four directly
affected existing classes contain **41 methods / 63 cases**: Audio playback 7/9,
VAG 12/17, XA 6/13 and source retirement 16/24. All prior 34 methods / 49 cases
retain their assertions and bodies. New IO and requested-token cancellation
cases cover all three adapters, normalized result and aggregate forwarding,
snapshot convenience cleanup and process-before-storage-before-snapshot order.
The mixed aggregate case also requires source and nested process owners to remain
first, deduplicating a source owner repeated through the aggregate.

The shared test fixture creates real returned PreparedMediaFile storage, adds
only its known child, then observes an actual nonrecursive directory-cleanup
failure. It declares that exact owner on controlled source failures. This is
adapter marker-contract coverage with real failed-storage cleanup; it does not
inject a failure inside Shared creation. Canonical Shared's independent tests
cover failed creation. Retries must leave cursors and original sources held
while the child exists; tests remove only their own child, then explicitly retire
storage, retryable cursors and source owners. No global temporary-file inventory,
new production service, payload copy or source-text assertion is introduced.

The [initial scoped callable review](complexity/prepared-playback-storage-retirement-20261019.json)
retains the exact first source bytes and analytical costs. The separate
[test-diagnostics addendum](complexity/prepared-playback-test-diagnostics-r3-20261019.json)
records only the four corrected test/fixture sources. These seven diagnostic
findings are not declared cleared until a new test-project-only build and the same
112-case rerun pass with protected qualified runtime/Windows payloads and updated
test-source correspondence. No application or Windows runtime rebuild is required
for this test-only change.

Native preview/poster/playback replacement, cancellation and shutdown remain
pending. No real-codec, rendering fidelity, performance, platform, publish or
release acceptance follows from the scoped qualification. README, dependency
locks, inherited work and the four staged SampleGenerator deletions remain outside
this scope.


## Qualification — October 20, 2026

Committed source935/exact15d now passes the scoped112-case test successor and
Windows293/0 build with actual source binding. The four changed Windows drivers
report no warnings. The probe build failed WMC1006; native Audio9 did not run,
and other native lifecycle gates remain open. Earlier unbuilt and historical
results above retain their original source scope.
[Exact results and limits](../../Multitool.Shared/docs/foundation-source-qualification-20261020.md).
