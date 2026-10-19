# Prepared SPU conversion — October 19, 2026

Source checkpoint only. No build, tests, decoder, GUI or allocation benchmark has
run for this candidate. The Shared pin remains `9dc5490d`.

Prepared VAG, raw SPU and stereo conversion now reuse the existing bounded source
converter. The public byte API keeps its signature and default cancellation
behavior; GUI/CLI operations use internal token-aware VAG and KVAG adapters.
Original arrays are borrowed without copying. Decoder state, format precedence,
malformed-header fallback, first-end/tail rules and rate defaults remain.

Two compatibility repairs are explicit: non-KVAG byte conversion now publishes
transactionally, and failed output cleanup propagates its retained owner instead
of becoming an ordinary error result. Output prerequisites retire before the
borrowed range and its backing cursor. Ordinary invalid-input/output diagnostics
remain results; public VAG null handling is preserved.

Twelve additive cases cover independent multi-window PCM/rates, prepared-source
ownership, cancellation admission and destination preservation. Earlier tests,
including the seven prepared-KVAG cases, remain unchanged. Pre-cancellation does
not establish cancellation during a running conversion. All cases are unexecuted.

Current builds, payload correspondence, forced cleanup/retry, allocation evidence
and applicable GUI/platform acceptance remain open. The legacy public VAG file
overload still buffers encoded input; public Decode APIs retain their arrays.

Scoped reviews: [VAG](complexity/prepared-vag-conversion-20261019.json),
[operation/KVAG](complexity/prepared-audio-cancellation-20261019.json),
[new tests](complexity/prepared-spu-byte-conversion-tests-20261019.json).
