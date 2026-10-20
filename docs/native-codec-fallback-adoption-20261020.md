# Native codec fallback classification adoption

NMT adopts exact Shared `9368ca9e633284a1d1e484c6f47abd07bfba95e2`, a compatibility child of `7acd9f2d2f9c19b2647b370a30d4ee64d858ee95`. Its only changed files are the canonical `NativeMediaUnsupportedException.cs` implementation and `NativeMediaUnsupportedTests.cs` tests, using the exact blobs qualified at canonical source `d624a831`.

Windows remains the first playback/probe provider. Original I/O, malformed-input, cancellation, access-denial and memory failures take precedence over broad unsupported-source or unsupported-track signals. Genuine unsupported codecs can still enter the existing application/optional FFmpeg provider chain. This changes classification through existing shared callers; it adds no decoder, source owner or application-specific retry loop.

Canonical qualification covers 33 linked portable cases across eight methods. It is historical logical-source evidence, not an executed NMT native codec incident. The consumer's existing `NativeWaveformDecoderFallback` blob is already identical to that tested source; its provider order and ownership policy remain.

Qualified at NMT source `17e13a0f5f2ce02f31b53e012a5ae83f09e2e310` and the exact Shared pin above: own WinUI Full builds with 108 warnings / 0 errors in 54.36 seconds, then Windows Full with 293 warnings / 0 errors in 213.16 seconds. The classifier has no findings. Actual PE/PDB correspondence covers 13 source documents / 16 occurrences, and the own WinUI producer and deployed DLL/PDB identities match. All 25 locks, 12 retained Shared producer files, README and inherited staged changes remain unchanged.

[Consumer adoption result](validation/native-codec-fallback-adoption-20261020.json). No portable tests were repeated, and Core/Media/rendering were not rebuilt. This is compilation and source-identity evidence; actual native fallback, listening, malformed-input/native failure handling and complete application acceptance remain open. N64 mono qualification remains tied to source `6b4410ed` and prior pin `7acd9f2d`.
