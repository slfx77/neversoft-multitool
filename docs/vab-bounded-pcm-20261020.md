# Bounded selected-VAB PCM candidate

**ACTUAL R3 PORTABLE QUALIFICATION ACCEPTED.** The initial candidate
is based on NMT `7841338166bfe1d7aa0c839ca0c16ee3e15c4f9b`, with Shared pin
`15d3458e67a4feb407f10175684ff40049069606`. That runtime slice changes
VabExtractor, VagDecoder and SpuAdpcm and adds VabBoundedPcmTests. The current
follow-up forwards test cancellation and adds explicit braces in that test
source, with this note and the scoped [callable review](complexity/vab-bounded-pcm-20261020.json).
Historical R2 compilation and strict-gate failures remain below; actual R3
qualification is recorded separately at the end.

VAB single and batch extraction replace the selected encoded array and decoded
PCM array with a bounded full-extent observation, sample count and mono write.
The existing VagDecoder.WriteMonoSamples implementation moves to internal
SpuAdpcm.WriteMonoSamples without changing its body. VAG changes only its call
target; no parallel decoder or writer is added. The existing scalar SPU decode
math, predictor continuity and little-endian serialization remain shared.

Observation reads at most 64 KiB per request and continues through the complete
selected extent, including bytes after an end marker. A late input failure is
therefore observed before counting, decoding or opening that sample's output,
as with the former BinaryReader.ReadBytes(size). A zero read stops observation;
only that actual prefix is subsequently counted and decoded. Ordinary positive
short reads continue until size or EOF. Complete sixteen-byte blocks count;
the first end-marked block is included, later padding and partial tails are not.
The original single-range and complete batch-range preflight remain unchanged.

The borrowed seekable cursor is then reread, following the existing complete-VAG
policy. This is stable-input parity, **not a frozen snapshot of mutable input**.
Bytes can change, an earlier EOF can become a later read failure, or a failure
can arise during count/write after the initial observation succeeded. Rereads
never deliberately expand beyond the first observed prefix. File/byte-array
entry points keep their existing owners. AssetSource entry points retain their
already-existing complete-bank Shared snapshot and source-close ordering; this
candidate adds no selected-payload snapshot, disk copy or retirement owner.

The drain uses at most 65,536 encoded bytes; counting uses its existing 4,096-byte
stack window. The reused writer holds at most 18,720 encoded bytes, 32,760
shorts (65,520 bytes), and 65,520 serialized PCM bytes: 149,760 bytes of writer
scratch. These are per-selected-waveform windows, excluding existing layout,
source capture, stream/runtime buffers, output storage and garbage-collector
retention. This is an analytical allocation bound, not a measured application
RAM or performance improvement. Time remains proportional to bytes observed
plus frames emitted; selected-byte observation and up to two rereads add I/O.
Each VAB extent is still bounded by the existing ushort size entry times eight
(maximum 524,280 encoded bytes / 917,476 mono frames).

Public APIs, sparse indices, packed offsets, flat stem_index.wav previews,
bank/index.wav batch names, Auto tone rates, default 11025-Hz batch rate and
positive overrides remain. Empty decodes produce no file. The existing public
null/ErrorMessage normalization and batch failure count conventions remain;
completed earlier files survive a later failure. Outputs still use direct
File.Create overwrite and truncation. No transactional or atomic-publication
policy is introduced. Cancellation is checked around bounded reads/writes and
after output close; cancellation or a new reread failure during streaming can
leave a partial current file under that direct-output policy.

The new test source declares nine methods / 22 cases, now passed within R3:
bounded request and predictor-window parity for both flows; empty/end/tail
parity; advertised-length versus actual-short-prefix cases; original late
failure after an end marker; cancellation identity; sparse names/rates; earlier
output retention; direct overwrite/truncation; and standalone VAGp parity.
The real stream flows are internal test seams; their public wrappers and
existing assertions are unchanged. No current Audio9 or retained935 Windows
app qualification is attributed to these new source bytes.

The R2 checkpoint at `64b76699933288fe8dc20e66ae655f4c28391c98` completed the
portable runtime build with SDK exit 0, 315 warnings / 0 errors in 00:02:33.61;
its strict changed-source gate accepted zero owned findings. The test-project
build also exited 0, with 662 warnings / 0 errors in 00:01:56.64, but its strict
gate rejected 30 findings: 13 in VabBoundedPcmTests and 17 in KatBoundedPcmTests.
The actual receipts remain under Shared
`TestOutput/nmt-vab-kat-bounded-pcm-20261020/qualification-r2/` as
`portable-runtime-build.log.json` and `portable-test-build.log.json`.
No 154-case run or source binding followed that rejected test gate.

This source-only VAB correction forwards `TestContext.Current.CancellationToken`
at six ordinary calls, including the existing zero VAG rate override, and adds
seven explicit `if` blocks. The linked token canceled by the fixture, original
failure identity/precedence, every assertion/attribute/expected datum and the
nine-method / 22-case inventory remain. The ledger refreshes exact test-source
and declaration/body ranges while retaining all runtime source identities and
historical raw/normalized body proofs. At that source-only checkpoint these
corrected test bytes were **UNBUILT / UNEXECUTED**; that correction itself performed
no SDK, evaluation, discovery, workload, native, admission or queue action.

R3 at NMT `2d683fa3` completed the test-only Full build: SDK exit0,632 warnings,
zero errors,102.70s and zero changed-source findings. All154 selected cases passed
across76 methods,zero failed/skipped,2.829s, with normal exit, process absence and
released lease. This includes 22 new VAB cases across 9 methods. Final functional,
source-identity,source-quality and overall acceptance are all true.

Passive binding confirms13 unique source documents/17 occurrences,one new test
PE/PDB pair,two retained NMT runtime pairs and eight retained Shared identity pairs.
Runtime was not rebuilt: the original accepted R2 `64b76699` receipt is retained.
The [R3 final binding receipt](../../Multitool.Shared/TestOutput/nmt-vab-kat-bounded-pcm-20261020/qualification-r3/source-correspondence.json)
has SHA256 `6d7dc6ca185cb1fa3bb169cee9de13e0b813c535261bba386bba48aad5587fbb`;
M6 records the seal and every receipt/log hash. Prior R1/R2 failures, source review
hashes and compatibility limits remain historical. This selected portable result
does not establish Windows/native/GUI,corpus,performance or application-wide memory
acceptance.
