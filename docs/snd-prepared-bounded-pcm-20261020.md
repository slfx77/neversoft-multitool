# Bounded prepared-SND PCM candidate

**R1 RUNTIME BUILD ACCEPTED; TEST SOURCE QUALITY FAILED; TESTS/BINDING UNRUN.** Base NMT checkpoint:
`1c01c7af7207db5f34b41b7a15d5611384bd7735`; exact Shared pin:
`15d3458e67a4feb407f10175684ff40049069606`. Scope is the public byte-array
`Thug2PcSndDecoder.ConvertToWav` body/XML, new `Thug2PcSndBytePcmTests.cs`,
this note and the [bounded callable review](complexity/snd-prepared-bounded-pcm-20261020.json).
R1 at NMT `a4f3884c` passes the portable Full runtime build315warnings/0errors
with zero changed-source findings. Its test-project build633/0 fails strict
source quality on one S6966 in the async prepared-operation fixture. All60 cases
and source binding remain unrun. The current one-call test correction below is
**UNBUILT / UNEXECUTED** and performs no SDK, discovery, test, native/GUI,
admission, lease or queue work. No consumer pin, application-wide M6, playback
or release acceptance is implied.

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
failure retaining its result/message. The array-allocation regression is authored
but unexecuted. Existing `Thug2PcSndSourceTests.PreparedPayloadCannotOpenOriginalSource`,
source-window tests, public executable-oracle codec tests and output-stem tests
are unchanged and remain focused future entry points.

## R1 result and test-only source correction

The sole emitted component finding is S6966 at the async
`PreparedOperationKeepsPayloadAndSourceOwnership` file assertion. It now awaits
`File.ReadAllBytesAsync(..., token)` with the existing TestContext-derived token.
All assertions, six new method declarations/16 cases and the full selected
60-case/30-method inventory remain unchanged. Production source retains its
accepted R1 bytes; no runtime rebuild is needed for this test-only correction.

Original R1 seal `60cfbf2e172b7d0ef828241fbc14713dc7ab36b3164fb9e1c1589a54827c2edf`,
build logs and receipts remain untouched under canonical Shared
`TestOutput/nmt-snd-prepared-bounded-pcm-20261020/qualification-r1/`. Neither the
failed test quality gate nor the unexecuted allocation test is relabeled.
The compact unsealed `qualification-r2/` successor plans one test-project build,
the same60 cases and source binding while guarding the actual accepted R1
runtime, unchanged Shared15d producers and original R9 Windows evidence.
No R2 build, tests, binding, resource action or seal has occurred.
