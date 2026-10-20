# Bounded prepared-SND PCM candidate

**SOURCE ONLY — UNBUILT / UNEXECUTED.** Base NMT checkpoint:
`1c01c7af7207db5f34b41b7a15d5611384bd7735`; exact Shared pin:
`15d3458e67a4feb407f10175684ff40049069606`. Scope is the public byte-array
`Thug2PcSndDecoder.ConvertToWav` body/XML, new `Thug2PcSndBytePcmTests.cs`,
this note and the [bounded callable review](complexity/snd-prepared-bounded-pcm-20261020.json).
No SDK, build, analyzer, test/discovery, native/GUI, admission, lease or queue
work was performed. This candidate does not update a consumer pin or establish
qualification, application-wide M6 completion, playback or release acceptance.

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
