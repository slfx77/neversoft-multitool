# Shared thumbnail retirement in NMT browsers

Texture, Bitmap, Audio and Mesh browser presentations now reuse pinned Shared
`RetainedAsyncDisposal` for failed-cleanup registration, explicit retry snapshots
and successful removal. Their duplicate retirement-list bookkeeping is removed.
Audio/Mesh retain their ordered `MediaInputOwner`: loader, producer, then the
original source lease. Source admission and callback statement order remain.

Each cleanup captures its current handle before native callbacks. Earlier failed
inputs and that current input receive independent attempts; a fresh failure waits
for a later explicit retry. A native detach failure cannot strand an unattempted
owner, and a lone presentation error retains its original exception and stack.
Audio keeps its combined-error wording; Mesh adds an explicit combined
presentation/source-retirement failure. Original nested cleanup causes remain.

Actual qualification at NMT `8dab4156` (including `fddda032`), unchanged Shared
`9dc5490d`, freeze `6c74a17e`:

- Windows Full Release, isolated, single-node, locked/no-restore build:
  **289 warnings, zero errors**, **5m12.30s**.
- **Four actual consumer source documents** match one PE/PDB pair. Assemblies
  were inspected passively, not loaded.
- **Zero diagnostic occurrences in the four changed source files**. Existing
  compiler, analyzer and dependency warning debt remains.

The [validation receipt](validation/browser-thumbnail-retirement-20261019.json)
records exact source, review, payload and evidence hashes. The two scoped callable
reviews cover eight changed methods. Frozen guards retain README, 25 locks and
four inherited staged deletions; the post-build guard passed.

This establishes the scoped implementation and Windows consumer correspondence.
No portable build/tests, GUI, native probe or forced cleanup/retry interaction ran
in this chain. Source replacement, reentrancy, failed cleanup/retry, full shutdown
and release acceptance remain open. The separate Video candidate is excluded.
Actual evidence remains in the [combined qualification directory](../../Multitool.Shared/TestOutput/nmt-texture-thumbnail-retirement-20261019/combined/).
