# Bounded selected-KAT PCM candidate

**ACTUAL R3 PORTABLE QUALIFICATION ACCEPTED.** Base NMT checkpoint:
`dfcfeb40529acec7edae83a7afb95da893cdc3bc`; Shared pin:
`15d3458e67a4feb407f10175684ff40049069606`. Scope is KatExtractor.cs,
new KatBoundedPcmTests.cs, this note and the
[scoped callable ledger](complexity/kat-bounded-pcm-20261020.json).
This documentation update performs no SDK, tests, native, admission, queue,
benchmark, pin or probe change. Actual R1/R2 failures remain below; terminal R3
qualification is recorded separately at the end.

Single and batch export replace complete selected-entry encoded/decoded arrays
with one bounded observation pass and one bounded PCM pass over the existing
seekable cursor. Observation requests at most 65,536 bytes and continues until
the declared selected end or first actual zero read. Positive short reads
accumulate. The entire observed prefix contributes to the all-zero decision,
including a discarded final PCM16 byte. A late read failure therefore precedes
all-zero, unsupported-encoding and output decisions. Empty/all-zero prefixes
still skip. Zero declared size or zero rate still skips before payload reads;
batch preflight still validates every nonempty range, including unsupported and
zero-rate entries. Single selection retains its existing selected-range policy.

The subsequent PCM pass rereads only the actual observed prefix. It does not
freeze mutable file or caller-array contents: data or failures may differ
between passes, and a later reread failure may occur after output creation.
AssetSource routes keep their existing complete-bank capture, original-cursor
close order and retirement behavior. No second snapshot, payload copy or owner
is introduced. Existing entry-table storage and base OpenRead/ReadBytes fallback
allocations are outside this per-selected-entry bound.

The PCM writer uses at most 16,384 encoded bytes plus 65,536 output bytes,
independent of selected-entry length. AICA starts step127/history0 per entry,
retains both across windows and calls the unchanged DecodeAdpcmNibble routine
low nibble then high nibble. Its magnitude cap, history saturation and step
limits remain. PCM8 retains signed-byte shifting. PCM16 drops its odd tail and
preserves the previous native-short Buffer.BlockCopy interpretation before
little-endian WAV serialization, including the corresponding big-endian branch.
The three original byte-array decoder bodies remain unchanged; their internal
accessibility permits direct parity fixtures. Public signatures are unchanged.

Observation and PCM windows are sequential: 65,536 bytes of observation scratch
and at most 81,920 bytes of PCM-pass scratch. A conservative sum is 147,456
bytes, excluding stream/runtime buffers, metadata, existing source capture,
garbage-collector retention and output disk. This is an analytical allocation
bound, not a measured application-RAM or speed result. Time remains O(observed
bytes + emitted samples), with up to one selected-prefix reread. Removing the
large allocations does not preserve incidental allocation/OOM failure modes.

The original uint-to-int encoded-size rejection remains; this is not new
multi-gigabyte uint-size admission. The signed sample-rate check and the exact
WAV writer's Array.MaxLength PCM-byte cap occur after skip decisions and before
directory/File.Create admission. They do not inherit the header writer's wider
RIFF-only limit. Original zero-based flat stem_index.wav and bank/index.wav
names, rates, mono output and sample counts remain.

Outputs retain direct overwrite/truncation and existing partial-success rules;
there is no new atomic publication or transactional output policy. Completed
earlier files survive later errors/cancellation. Public single null and batch
ErrorMessage/zero-count normalization remain. The single caller retains its
post-close cancellation check; batch retains its existing next-entry/outer
checks. New bounded read/decode checks can observe cancellation while writing,
leaving a partial current file under the existing direct-output policy.

The new source declares eleven test methods / 38 cases, now passed within R3:
four encoding tags across both real flows and multiple windows; golden AICA
ordering/clamp samples; actual short-prefix/EOF handling; zero and odd-tail
rules; late errors despite skip candidates; negative size casts; rate-validation
ordering; cancellation identity; earlier-file retention; original batch versus
single preflight; sparse names/rates and direct overwrite/truncation. Virtual
oversize coverage reads only a tiny table, not a multi-gigabyte body. Existing
fixtures/assertions are unchanged. No GUI, playback, corpus, performance or
native Audio9 acceptance is established by this source review.

Public file and byte-array export overloads now document their existing range,
normalization and output contracts: single selection checks only its selected
range; batch preflights every nonempty range before output. Single caught failures
return null; batch caught failures return an error and zero count even when earlier
files remain. The docs describe first-EOF observation/reread, direct overwrite and
partial files, original indices/rates and the absence of cancellation-token
parameters on those four overloads. That earlier refresh changed only XML documentation: all other raw bytes were
identical at its recorded source hash. This remains historical; the analyzer
correction below is separate.

The preserved VAB/KAT R1 portable-runtime receipt in Shared
`TestOutput/nmt-vab-kat-bounded-pcm-20261020/qualification-r1` records actual
SDK compilation at `5b0f04dd`: exit0,318 warnings,zero errors,2m14.20s. The strict
changed-file gate rejected three KAT findings: S3928/CA2208 on the compatibility
`samples` exception parameter and S3358 on the nested allocation selector.
Test-project qualification, tests and source binding did not run.

The current source correction adds only method-scoped S3928/CA2208 suppressions
on `WriteEntryWav`, preserving its exact `ArgumentException` message, `samples`
parameter name, validation order and body. The PCM multiplier becomes simple
if/else statements:4 for AICA,2 for PCM8,1 otherwise. Both array allocations keep
their order/sizes; all input, decode, output and cancellation statements remain.
The exact three-edit raw-source roundtrip, unchanged other bodies/public headers
and refreshed ranges/hashes are recorded in M6. No tests or API were added. This runtime correction subsequently passed the R2
portable-runtime SDK/owned-warning gate described below. R1 receipts/freeze remain
unchanged; the test-only correction had no SDK acceptance at that checkpoint.

The preserved R2 receipts at `qualification-r2`, NMT `64b76699`, record runtime
SDK exit0,315 warnings,zero errors,2m33.61s and zero owned findings: its runtime
gate accepted. The test-project SDK also exited0,662 warnings,zero errors,1m56.64s,
but the strict gate rejected30 findings in the two new test files (17 KAT,13 VAB):
xUnit1051 default-token calls and IDE0011 statement braces. No154-case run or
source binding followed. These actual compile outcomes do not qualify the tests.

The current KAT test correction forwards `TestContext.Current.CancellationToken`
at nine ordinary default-token calls and braces eight statements. Deliberately
injected `cancellation.Token`, every assertion/attribute/expected value and failure
order remain. Eleven methods/38 declared cases are unchanged; no suppression,
runtime or public API change is made. At that source-only checkpoint the test
correction was **UNBUILT / UNEXECUTED**. Exact source review hashes/ranges and
analytical costs remain in M6; R2 receipts, freeze and runtime bytes are preserved.

R3 at NMT `2d683fa3` completed the test-only Full build: SDK exit0,632 warnings,
zero errors,102.70s and zero changed-source findings. All154 selected cases passed
across76 methods,zero failed/skipped,2.829s, with normal exit, process absence and
released lease. This includes 38 new KAT cases across 11 methods. Final functional,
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
