# Nintendo DS audio source routing

The Audio pane's batch converter, audition preparation and deferred duration lookup now keep SWAV, STRM and HWAS as sources. CLI conversion does the same when duplicate names require a different output stem. Previously these callers could load a complete encoded payload before reaching the already available bounded decoder, selecting its complete-PCM byte path.

`NdsAudioDecoder.ProbeSource` uses the existing STRM, SWAV and HWAS header readers through `AudioSourceInput`. It preserves content-based dispatch, the original metadata arithmetic and malformed-input behavior without acquiring conversion-only PCM size or block checks. The duration facade and existing background worker use this method. No codec, Shared API, exact Shared pin or CLI command/output contract changes.

The existing owners retain cancellation, original read failures, ordered cursor/snapshot retirement and transactional output. Forward-only inputs still require O(input-size) temporary disk; encoded/PCM working windows stay bounded. Prepared-byte APIs and custom sources whose default `OpenRead` calls `ReadBytes` retain their previous allocation behavior.

Validation against the actual consumer:

- All 142 affected portable cases pass, including 34 new metadata and four new CLI cases. Duplicate names preserve exact output filenames, PCM, rates, counts and exits.
- The warmed synchronous renamed HWAS caller allocates 172,840 managed bytes for 1 MiB encoded input and 4 MiB PCM output. This measures executing-thread allocation, not peak process memory or a measured old-build baseline.
- Final Release/Full portable-tests and Windows builds pass with 625 and 293 warnings, zero errors and no introduced changed-file diagnostics. Existing debt remains. Two initial test-helper style findings were corrected; the initial build record remains separate.
- Fourteen actual PE/PDB source occurrences and the test-deployed application match the frozen source. A windowless probe passes 16 checks invoking the real public Windows batch and audition methods. Sources reject `ReadBytes`, return short seekable/forward reads and retain exact expected WAVs, names, tokens and ownership.

The exact Shared pin stays `9dc5490df1f82923ed7563bda6a2322c495c5a4c`. Scoped evidence is retained in canonical `Multitool.Shared/TestOutput/nmt-nds-gui-streaming-20261017` and `docs/validation/nmt-nds-source-routing-20261017.json`. The probe opens no controls or windows. Actual deferred-duration UI publication, playback/listening, real archives and BrowserSession interaction, clean recursive/platform/publish checks and complete migration/release acceptance remain open.
