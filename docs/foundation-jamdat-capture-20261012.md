# Captured JAMDAT browsing chunks

JAMDAT browsing captures game.0 before header and extent admission, discovers
the exact numeric chunk order once, and retains original companion streams
through existing ownership. Metadata, member reads and weak-buffer reloads
use those same captured inputs even after their naming paths change.

The original member parser, public path reader's sequential opening and closing,
numeric alias/missing/size/count rules, joined coordinate bounds and export behavior
remain. Reloads retain no original joined array or path-opening callback. Cleanup
keeps failed prerequisites ahead of captured companions, cursor and main handle.

Full portable/test and Windows builds pass. 67 focused cases pass, including
8 new capture/lifetime cases and existing JAMDAT/PAK/buffer regressions.
No component diagnostic is introduced; global diagnostic debt remains open.
Existing JamdatArchiveTests.cs contains inherited corpus edits and is byte-preserved.
New fixtures use only a fixed independent two-member table.
Shared remains pinned at `2f7d09ae71113daf61503137d9f6fb747c2c5b64`.
Canonical evidence: Shared `docs/validation/nmt-jamdat-capture-20261012.json`.

Joined data retains the format's existing 64 MiB limit; this is captured-source
adoption, not a new streaming parser. Native interaction, other buffered readers,
clean recursive/platform publishing, fidelity, quality/licensing and full
M1-M6/TB1-TB6 acceptance remain open.
