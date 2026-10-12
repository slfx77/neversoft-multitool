# CUT source and metadata streaming

October 12, 2026. This component belongs to the existing M1-M6/TB1-TB6 program;
it does not declare NMT migration or release readiness complete.

NMT adopts exact Shared `4c75810f992457f1d9540cccafd6758e0164bd45`. Shared owns
the source read/failure observer. NMT's audio helper is a thin facade retaining
its existing constructor, diagnostic keys/messages and observation alias.

CUT directory, embedded QB, plaintext names, CIF, CIFstruct and member reads use
bounded streams rather than complete encoded CUT or member arrays. Parsed graphs,
decoded strings, directory entries and manifests remain output-sized storage.
`QbStructBuffer` uses one span/stream grammar, retaining Latin-1, symbol types,
nesting and exact-end errors. Span input remains zero-copy; stream input is borrowed.

Physical extraction and retained archive roots own one bounded, delete-on-close
Shared snapshot. Complete source admission precedes metadata and outputs; the
original closes before replacement. This preserves Windows alias overwrite and
path replacement while jobs retain immutable original bytes. Temporary input is
released after dependent work; it is not a persistent backup. Public listing and
borrowed stream/byte-array entry points do not create this snapshot.

The Archive Extractor and CLI use the existing retained operation and lease.
Naming/checksum precedence, platform suffixes, manifest fields/order, relative
outputs, source-size envelope, malformed-metadata fallback and partial success
remain. Source read/restore failures stay failures. Cancellation preserves original
admission/member boundaries and final-callback manifest behavior. Failed capture,
original closure or output retirement remains reachable through Shared owners.

Shared Full runtime/test builds pass with six focused API cases. Consumer Full
portable and test builds pass; 94 runnable checks pass, including 35 new cases.
Three existing explicit corpus sweeps remain unrun. Actual CLI extraction preserves
both members and manifest; malformed CUT retains exit code1. The Windows successor
passes with no changed-source findings. Original held-handle failures and corrected successors remain in
`Multitool.Shared/TestOutput/nmt-cut-streaming-20261012`.

Native GUI listing/extraction, replacement, cancellation and shutdown acceptance;
wider corpus, buffering, fidelity, quality/licensing and Linux/macOS/publish work
remain open. Borrowed inputs require caller-controlled stable bytes. Existing
diagnostic debt remains, including two unchanged CUT JSON trimming warnings.
Original staging, README, locks, other consumer pins and peer ownership are preserved.
