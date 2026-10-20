# Prepared playback storage retirement

This is a source candidate only: **unbuilt / unexecuted**. The working Shared
compatibility pin is `15d3458e67a4feb407f10175684ff40049069606`, based on the
previous `0a2093e6128c780b231929c943c49313ffd60e4c` pin. Root deliberately
adopted seventeen exact canonical `a4f4a914` blobs, including their required test
fixture. No Shared source was authored inside the consumer checkout. Earlier
NMT and canonical qualifications remain attached to their recorded sources.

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

The [scoped callable review](complexity/prepared-playback-storage-retirement-20261019.json)
records exact source bytes and analytical costs. Portable and Windows builds,
current payload/source correspondence, the selected test cohort and native
preview/poster/playback replacement, cancellation and shutdown remain pending.
No real-codec, rendering fidelity, performance, platform, publish or release
acceptance follows from this source change. README, dependency locks, inherited
work and the four staged SampleGenerator deletions remain outside this scope.
