# Native codec fallback classification adoption

NMT adopts exact Shared `9368ca9e633284a1d1e484c6f47abd07bfba95e2`, a compatibility child of `7acd9f2d2f9c19b2647b370a30d4ee64d858ee95`. Its only changed files are the canonical `NativeMediaUnsupportedException.cs` implementation and `NativeMediaUnsupportedTests.cs` tests, using the exact blobs qualified at canonical source `d624a831`.

Windows remains the first playback/probe provider. Original I/O, malformed-input, cancellation, access-denial and memory failures take precedence over broad unsupported-source or unsupported-track signals. Genuine unsupported codecs can still enter the existing application/optional FFmpeg provider chain. This changes classification through existing shared callers; it adds no decoder, source owner or application-specific retry loop.

Canonical qualification covers 33 linked portable cases across eight methods. It is historical logical-source evidence, not an executed NMT native codec incident. The consumer's existing `NativeWaveformDecoderFallback` blob is already identical to that tested source; its provider order and ownership policy remain.

Pending: build NMT's own Shared WinUI and Windows application against this exact pin, then bind the changed classifier to the actual deployed assembly. No portable test repeat, Core/Media rebuild, native playback, listening, corpus or release acceptance is claimed by this source checkpoint. N64 mono qualification remains tied to source `6b4410ed` and prior pin `7acd9f2d`.
