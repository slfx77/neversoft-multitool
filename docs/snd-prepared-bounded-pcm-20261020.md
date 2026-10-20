# Bounded prepared-SND PCM candidate

**ACTUAL R2 PORTABLE QUALIFICATION ACCEPTED: 60/60 CASES / 30 METHODS.** Original base NMT checkpoint:
`1c01c7af7207db5f34b41b7a15d5611384bd7735`; exact Shared pin:
`15d3458e67a4feb407f10175684ff40049069606`. Scope is the public byte-array
`Thug2PcSndDecoder.ConvertToWav` body/XML, new `Thug2PcSndBytePcmTests.cs`,
this note and the [bounded callable review](complexity/snd-prepared-bounded-pcm-20261020.json).
R2 at NMT `da98af76` accepts the corrected test-only Full build, the focused
60-case run and final source binding. It reuses the accepted R1 runtime315/0 at
`a4f3884c` without rebuilding it. Original R1 test633/0 still failed strict
source quality on S6966; its cases and binding were unrun. This update records
existing receipts and performs no SDK, discovery, test, native/GUI, admission,
lease or queue work. No consumer pin, application-wide M6, playback or release
acceptance is implied.

The byte compatibility method previously decoded all samples into one `short[]`
before passing them to the existing Shared-backed WAV writer. It now wraps the
already supplied bytes in a non-writable, non-copying `MemoryStream` and calls
the existing `WriteDecodedSamples` helper. That helper keeps the original SND
predictor and step index across even 32,768-sample windows, consumes low nibble
then high nibble, and omits the unused final high nibble for an odd count.
Its header still delegates through `WavWriter.WritePcm16Header` to pinned Shared.
No decoder, Shared API, iterator, transaction, snapshot or source owner is added.

The existing byte `TryDescribe` runs first, retaining RIFF/chunk interpretation,
the complete-input decoded-RIFF discriminator, exact error ordering and mono
rate/count admission. The explicit no-audio result is retained. The existing
`ValidateOutputSampleCount` enforces the old PCM-byte `Array.MaxLength` cap
before parent creation or `File.Create`; the broader header-only RIFF limit is
not substituted. Missing parents are created as before. Output retains exact
stem spelling, direct overwrite/truncation and partial files on output failure;
success still counts one completed WAV as one sample. The public API catches
exceptions into its existing `ErrorMessage` result and adds no cancellation.
Removing the complete decoded array does not retain incidental allocation/OOM
failure modes. Concurrent mutation of the caller's encoded array is not frozen.

Normal GUI and CLI SND conversion already select the bounded source converter.
Prepared operation payloads still select this compatibility API without opening,
reading or owning the original asset. The existing source converter, public file
facade (`File.ReadAllBytes`) and public array-returning `Thug2PcSndCodec.Decode`
bodies remain unchanged. The supplied encoded array remains part of the API;
this is a bound on additional conversion scratch, not all input memory.

For S decoded samples and E encoded/container bytes, admitted metadata traversal
and conversion remain O(E + S) time. Decoder-owned scratch is at most 16,384
encoded bytes + 65,536 sample bytes + 65,536 serialized PCM bytes = 147,456
bytes, independent of E/S. Stream/runtime/filesystem buffers and the caller's
encoded bytes are outside that analytical scratch bound. Output disk remains
44 + 2S bytes. Source review is not measured process-memory or timing evidence.

The new tests declare six methods / 16 cases: exact public-decoder plus Shared
writer parity across even/odd boundaries through three PCM windows; both actual
operation entry points retaining prepared-source bypass; invalid stem/container/
decoded-size preflight with no directory or stage; one warmed synchronous
calling-thread allocation assertion below 512 KiB for 1,048,577 samples with
input allocated beforehand and the roughly two-MiB WAV deleted immediately;
parent creation and overwrite/truncation; and a normal valid-input File.Create
failure retaining its result/message. All 16 new cases, including that warmed
calling-thread allocation assertion, passed within the R2 cohort. This asserts
the fixture's below-512-KiB bound, not a measured process-memory bound.
Existing `Thug2PcSndSourceTests.PreparedPayloadCannotOpenOriginalSource`,
source-window tests, public executable-oracle codec tests and output-stem tests
are unchanged and contribute to the focused R2 inventory.

## R1 history and actual R2 test-only result

The sole emitted component finding is S6966 at the async
`PreparedOperationKeepsPayloadAndSourceOwnership` file assertion. It now awaits
`File.ReadAllBytesAsync(..., token)` with the existing TestContext-derived token.
All assertions, six new method declarations/16 cases and the full selected
60-case/30-method inventory remain unchanged. Production source retains its
accepted R1 bytes; no runtime rebuild is needed for this test-only correction.

Original R1 seal `60cfbf2e172b7d0ef828241fbc14713dc7ab36b3164fb9e1c1589a54827c2edf`,
build logs and receipts remain untouched under canonical Shared
`TestOutput/nmt-snd-prepared-bounded-pcm-20261020/qualification-r1/`. Neither the
failed test quality gate nor R1's unexecuted cases/binding is relabeled.

Actual R2 evidence is under canonical Shared
`TestOutput/nmt-snd-prepared-bounded-pcm-20261020/qualification-r2/`, seal
`0d7fc1e5bfeb5a16fb7a6532ff72784649d1b8a42bc94accda3cdcfed50af0f5`:

- The test-only Full build reports 632 warnings / 0 errors, SDK elapsed
  114.37 seconds, zero changed-source findings and accepted strict quality.
  `BuildProjectReferences=false`; accepted R1 runtime315/0 was reused, not rebuilt.
- The same 60 cases / 30 methods pass, with no failed or skipped cases;
  `cases.log` reports 2.653 seconds. The preliminary `case-result.json` accepts
  functionality while leaving identity/overall pending binding.
- Final `source-correspondence.json` accepts five authored documents / six
  occurrences, all 60 cases / 30 methods, with functional, source identity,
  source quality and overall qualification all true. Unchanged Shared15d
  producers and original R9 Windows evidence retain their original scope.

The SND production/test raw hashes and callable ranges remain unchanged by this
receipt-only documentation update. The sealed R2 source-guard proof is now
historical after these docs edits; it is not replayed or relabeled as a current
tree guard. Original R1/R2 receipts remain untouched. No corpus, native/GUI,
playback, broad memory/performance or release acceptance follows.
