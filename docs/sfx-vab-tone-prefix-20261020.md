# SFX VAB cue metadata prefix

This is a source candidate: **UNBUILT / UNEXECUTED**. Earlier 112-test and Windows qualification receipts remain historical and do not qualify these changed bytes. No codec, CLI policy, GUI behavior, platform, performance, publish or release acceptance is claimed.

`SfxCueResolver.TryCreateVabCueMappings` previously used `File.ReadAllBytes` for a physical companion VAB after the existing sample enumeration. The active filesystem SFX enumeration, extraction and probe paths use this method. Physical acquisition now opens the same file and calls the internal borrowed-stream `ReadVabCueMetadataPrefix` seam. Explicit `BankData` retains precedence and its existing borrowed array.

The maximum addressable complete tone ends at:

```text
0x820 + (127 * 0x200) + (15 * 0x20) + 0x20 = 0x10820 = 67,616 bytes
```

The program mask remains `0x7F`, and categories above 15 remain rejected. The reader allocates this fixed prefix, accumulates short reads without seeking or querying the stream extent, stops without probing the next byte at the cap, and shortens the returned array to the actual EOF length. At early EOF, resizing can transiently retain the original 67,616-byte array and the shorter result, so peak owned prefix storage is at most twice the cap. The caller owns the input cursor; the physical path disposes its newly opened file inside the existing `IOException` catch.

The fixed addressable window can include waveform bytes in banks with fewer programs. Its bound is independent of whole-bank size. Existing upstream `VabExtractor.EnumerateSamples` still reads metadata and scans waveform end markers; this change does not claim that complete SFX resolution avoids all waveform I/O. Archive/GUI callers supplying bank bytes retain their existing upstream arrays.

Only the new prefix constant, prefix-reader method and physical acquisition statement change the runtime source. Reversing those three edits reproduces the runtime source at `935bf2f7ce4744db80f985a1fe56593ca6b4590d` after line-ending normalization. The raw masked program/category tone walk, full 32-byte tone check, signed VAG range and sample membership, cue order/duplicates, note/center/shift rate calculation and zero-valid full-bank fallback remain textually unchanged. The existing catch remains `IOException` only; there is no catch-all probe wrapper or new public API.

There is one intended I/O difference: the bounded metadata read does not observe failures confined to the unneeded waveform tail. Other existing consumers may still access that tail. The slice does not validate or decode omitted payload bytes.

The new `SfxVabMetadataPrefixTests` source declares nine methods and 24 cases. None has been built, discovered or executed for this candidate:

| Authored coverage | Declared cases |
| --- | ---: |
| Forward-only short reads, exact cap and guarded tail with retained cursor ownership | 1 |
| Actual EOF lengths, including empty input and an incomplete tone | 4 |
| Original `IOException` and `UnauthorizedAccessException` identities from the seam | 2 |
| Program 127 and masked `0xFF`, category 15, zero program tone counts | 2 |
| Full-bank fallback for 24-byte and 31-byte incomplete tones | 2 |
| Earlier complete cue retained when a later tone is truncated | 1 |
| Public physical/byte parity, cue identity, neutral/octave/fine-shift rates and both clamps | 5 |
| Public zero-valid fallback for category/program/VAG bounds and missing sample membership | 6 |
| Explicit bytes take precedence over an invalid physical path | 1 |

The tests use at most 67,616-byte custom or physical metadata fixtures and roughly 3 KiB complete synthetic VAB fixtures from the existing builder. There are no giant or sparse physical fixtures. Existing test assertions and fixture builders are untouched by this slice.

The [scoped callable review](complexity/sfx-vab-tone-prefix-20261020.json) records 30 authored or explicitly retained nested callable ranges, nine declaration ranges, raw file/range hashes and analytical time/space costs. This is a scoped M6 source review, not repository-wide M6 completion. Local tree-sitter inspection reports only its known zero-width identifier flags at empty collection expressions; that inspection is not compilation.

Raw source identity at preparation:

| Source | SHA-256 |
| --- | --- |
| `src/NeversoftMultitool/Core/Formats/Audio/SfxCueResolver.cs` | `68a471febcd198b7a16232b6fd9533f90b575a36b567baa9e305bfcad1382e04` |
| `tests/NeversoftMultitool.Tests/Core/Formats/Audio/SfxVabMetadataPrefixTests.cs` | `d671666a6d9f4b554eef6714896045e208281975cf3433d43c3b9b4ba4f0774a` |

Fresh portable compilation and a nonzero matched execution of the authored cohort plus retained affected tests remain required. Any required Windows compilation and source/PDB correspondence also remain open. No SDK, test runner, native process or GUI was used to prepare this slice.
