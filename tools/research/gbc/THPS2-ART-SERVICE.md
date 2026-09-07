# THPS2 GBC skater artwork request and completion

The skater's 43-byte script contract does not make a requested frame immediately
available in VRAM. Original code separates the request, asynchronous decoding,
queued transfer, transfer preparation and actual DMA register submission. The
object's frame and kind are committed when the transfer is queued. A renderer
that uses the new template immediately with its new source art would bypass
this intermediate state.

This investigation uses the verified THPS2 cartridge SHA256
`9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3`.
`thps2_art_service.py` executes the original SM83 routines, checks the decoder
against a separately written state/arithmetic model, and compares retained
native evidence. It does not run an emulator, emulate a clock or modify Core.

The new `GbcThps2SpriteArtService` implements four explicit operations:
`RequestArt`, `ServiceArt`, `PrepareTransfer` and `SubmitTransfer`. It binds
registered sources from the immutable sprite catalog and keeps cloned native
control (116 bytes), output (512 bytes) and history (2,048 bytes). The source
identity of output, queued packets, prepared packets and submitted data is
retained separately. Native restoration clears derived identity; a raw packet
can resolve to all matching source aliases, while a restored compressed buffer
can remain unidentified. `ApplyScriptState` accepts the existing sequencer's
43-byte boundary without simulating a service call.

Preparation accepts only the registered 512-byte skater-art queue branch.
Submission requires a prepared C056 bit-2 packet and rejects higher-priority
bits 0/1. An idle call to the complete original 0358 handler can enter unrelated
palette work through C0AA; that branch is deliberately outside this compact
API. Returned transfer bytes and ordered register writes do not model a DMA
clock, actor scheduling or hardware completion duration. Operations clone
working state and commit only on a successful bounded return.

All seven production test cases passed in the coordinated cross-platform build
and 20-test focused run (zero failures or skips). They
replay all 3,169 original descriptor cases (21,141 calls), four retained-buffer
and VRAM-bank cases, 54 request/queue-gate cases, 29 native progress snapshots
and two native upload endpoints, plus immutable-state, rollback and source
identity assertions. The original-instruction and retained-native fixture
provenance below remains distinct from the C# replay result. The build reported
24 existing warnings and zero errors; the complete focused run took 9.492 seconds.

## Source call and state ownership

| Source | Meaning and observable state |
|---|---|
| `24CA` / `24CE` | Request frame A and art mode B. Both compare frame **and** mode before busy checks. `24CA` blocks on `C3FE & 1`; `24CE` blocks on `C3FE & 3`. |
| `24EF..2501` | Accepted request writes `C3FF=frame`, `C400=mode`, `C3FE=1`, `C629=0`. Same-frame/mode fast path changes none of them. Success returns A=0/Z set; a busy return retains the nonzero mask result. |
| `2502..2513` | Request bit 0 enters the new-request path. Otherwise bit 1 invokes `32B2`; a still-active decoder returns immediately. No request bits means no work even if stale decoder state remains. |
| `2514..2525` | Any nonzero `C03A`, `C056` or `C02F` blocks new queue work. This check occurs **after** continuing an existing decoder. When permitted, bit 0 is cleared. |
| `2527..2553` | Copies requested frame to scratch `C007`; selects source descriptor from `7:4000[character*4+mode]` using character `C273`, then adds `frame*4`. |
| `2555..259A` | New compressed source installs header/token/decoder state, calls `32B2` immediately and sets request bit 1. |
| `259B..25BC` | A completed compressed request writes the seven-byte descriptor `80 00 02 00 80 00 D0` at `C033`, selecting 512 bytes from WRAM bank 2, `D000`. |
| `25BF..25E3` | A raw descriptor writes ROM bank, byte count (`tileCount*16`), destination `8000`, source address at `C033`. All registered nonzero tile counts are 32. |
| `25E4..260D` | Calls `0762` with B=0 to queue that descriptor; clears all request bits and decoder phase; preserves the object's upper two kind flags and installs mode+2, or character+5 for mode 3; commits scratch frame to `C915`. |

The ordinary script request handler supplies the current mode as B. That is
why changing mode first and requesting the same numerical frame can use the
same-frame/mode fast path: `C400` already holds the new mode. The general
request routine itself compares both bytes. The relaxed `24CA` entry can
replace an in-progress compressed request when bit 0 is clear; its accepted
request resets the decoder rather than preserving the old decompression.

The verified catalog already provides all 52 character/mode contexts and 3,169
distinct art-table records. Descriptors, compressed headers and token streams
retain separate source extents and hashes. No new pointer scan or assumed
extent is needed for this service. Script, controller and character selection
ownership remain as described in `THPS2-SPRITES.md`.

## Incremental decoder state

`32B2` dispatches through the four-word table at `32B6`: phase 0 returns, phase
1 enters `32BF`, phase 2 enters `32C8`, and phase 3 enters `3325`. The eight
table bytes are data, not executable instructions.

| Address | Mode-1 role |
|---|---|
| `C629` | Phase 0..3 |
| `C62A` | Decoder mode; this service sets 1 |
| `C62B..C62C` | Retained 16-bit flag shift register |
| `C62D` | Cleared by phase 1; not used by mode-1 token decoding |
| `C62E` | Retained, untouched by this path |
| `C62F..C630` | Initial output length `0200`; initialization changes its high byte to D2 |
| `C631..C632` | Declared stored token length copied from the header; mode 1 stops by output pointer, not this field |
| `C633..C634` | Retained source cursor at the last work-limit yield |
| `C635` | Source ROM bank |
| `C636..C637` | Current destination pointer, initially D000 |
| `C638..C639` | 11-bit history cursor, initially 07EE |

Phase 1 clears `C62D`, advances to phase 2 and falls through. Phase 2 clears
exactly 512 bytes at WRAM bank 2 `D800..D9FF`, initializes flags, destination
and history, advances to phase 3 and falls through. It does not clear the
whole history ring. Boot and the existing source census establish the
zero-valued seed bytes at history `07DC..07ED`. The reusable source model
retains the whole ring and supports forward overlapping copies.

Each phase-3 invocation starts its output-work byte at zero. It checks the
88-byte threshold **between complete tokens**. Literal tokens emit one byte;
back-references emit low-nibble+3 bytes. A token can exceed the threshold,
so a call is not an 88-byte slice. The complete output reaches exactly D200
for every registered stream. No partially copied back-reference is suspended.

At a work-limit yield, the original code saves the local source cursor and
flag register. At completion it clears phase and restores WRAM bank 1, but
**does not save those final local values**. Production state must retain the
last-yield cursor/flags. Computing a final consumed token length by looking at
these retained fields would therefore be wrong. The independent static codec
separately verifies exact stored token consumption.

An existing compressed request continues decoding while the external transfer
gates are busy. Once output is complete, request bit 1 remains set until those
gates clear. If they are already clear on the completion call, that same
`2502` invocation queues the finished upload and commits the object.

## The distinct seven-byte transfer path

Skater art uses `0762`, not the six-byte static-graphics queue at `080C/085B`.
`0762`/`07EA` select one of two queue headers at `C03A` and `C03D`. Each header
has phase/type/slot bytes. Type 0 references a seven-byte RAM descriptor at
`C040` or `C047`. Art service first requires `C03A=0`, so its ordinary isolated
submission takes the first header/slot; the original allocator still retains
the second-slot behavior for other callers.

`0680` prepares one pending operation. `C02F` work has priority. A type-0 queue
entry copies bank/count/destination/source into `C058..C05D`, converts the
byte count into 16-byte blocks at `C059`, sets `C056` bit 2 and advances the
queue header. The shared routine also supports longer transfers in chunks
and other queue types. Skater art is exactly 512 bytes and therefore finishes
its queue header in one preparation. **No VRAM transfer occurs in `0762` or
`0680`.**

The CGB path of `0358` reads `C056` at `03EE`. Bits 0/1 take priority over
bit 2; other transfer/palette paths remain separate. Bit 2 enters `049E`.
For ordinary ROM data, `04AB..0527` maps the source bank and writes the actual
GDMA registers, ending with `FF55=1F` for the 512-byte art. The special bank
marker 80 enters `0533`, selects WRAM bank 2 and submits D000→8000, also with
`FF55=1F`; it restores WRAM bank 1 afterward. Both paths clear bit 2 only
after submission. The special path assumes the caller's VRAM bank; the source
fixtures and retained gameplay context use VRAM bank 0 explicitly.

The research harness retains every original register write with instruction
address and current ROM/WRAM/VRAM bank. It separately applies the submitted
descriptor's source bytes to a VRAM image for byte comparison. This data-copy
model does not stand in for PPU contention, DMA cycles or an interrupt clock.

The normal non-reentrant VBlank handler calls `0358` at `02AF`, actor scripts
at `0301`, art service at `0310`, source OAM assembly at `0322`, and transfer
preparation at `0325`. A queued new art upload thus follows a later submission
call, rather than the call that changed the object's frame. Reentrant VBlank
(`C024!=0`) and alternate graphics work (`C023`) have explicit alternate
branches; actor gate `C26D` skips controllers but still reaches art service.
Do not turn this call order into an unconditional frame duration.

## Independent evidence

The six initial source cases cover raw and compressed art across modes 0..3,
including the character-3 mode-3 last valid frame. They execute 79,917 original
instructions and compare every decoder boundary against the independent
arithmetic/state model. Another 48 request cases cover both entry points,
same/different frame and mode, busy bits and the relaxed replacement gate.
Six external-gate cases verify new-request blocking and continued decoding
while queue publication waits.

The retained `thps2-sprites-timeline-01` trace contains **29 phase-3 decoder
snapshots across six compressed source requests**. Every 17-byte snapshot,
request tuple and committed object kind/frame matches its corresponding
source service boundary. These are recorded original returns/next entries;
the comparison does not invent intermediate bank-2 snapshots.

The separate retained `thps2-sprites-compressed-01` comparison starts from
frame-3200 WRAM, preserves and submits its pending previous art transfer,
then applies the recorded four-byte intervention. Original service,
preparation and submission calls produce the exact frame-3220 and frame-3240
endpoints: all 17 decoder bytes, all 4,096 WRAM-bank-2 bytes and all 512 VRAM
bytes match, along with request and committed kind/frame. This takes 26,516
original instructions including the previous transfer. The new frame uses
six decoder services emitting `88, 88, 89, 102, 103, 42` bytes. Those are
explicit service calls, not inferred elapsed frames.

The helper stores source cases, source identities, exact register writes,
retained trace/state hashes and scope statements under
`TestOutput/gbc-thps2-art-service`. Its optional all-record sweep validates
every one of the 3,169 unique descriptors with original instructions and the
independent partial decoder. The full sweep passed: **1,476 raw and 1,693
compressed records, 11,634 service calls and 45,184,304 original instructions**.
Every compressed record used six service calls under the explicit initial
state and idle-queue conditions. The maximum token-complete work chunk was
105 bytes. Every completed source upload matched its catalog asset. The
32,842,809-byte report is `all-records.json`; `source-cases.json` separately
holds the focused gates and retained native comparisons.

## Bounded production design

A useful next layer can retain immutable artwork state alongside the proven
43-byte sequencer contract. It needs the character selector, all 17 decoder
bytes, the 512-byte output buffer and 2,048-byte history ring, original queue
headers/descriptors and active-transfer state, scratch frame, and explicit
ROM/WRAM/VRAM bank context. The whole 4 KiB bank is useful for native snapshot
replay, although its D200..D7FF bytes are untouched by this art path.

Keep these as separate untimed operations:

1. `RequestArt(frame, mode, strict/relaxed)` preserves the original fast and
   busy paths and records accepted versus retained state.
2. `ServiceArt()` performs one original `2502` call, returning decode progress
   or an exact queued descriptor and committed object state.
3. `PrepareTransfer()` represents an explicit `0680` call. Unknown/foreign
   shared-queue work remains an explicit external boundary, not a silently
   completed job.
4. `SubmitTransfer()` retains the ordered original CGB register writes and
   exact source payload ownership. Source-only rendering can consume that
   completed data result under a declared schedule without claiming a clock.

Snapshots and output arrays should be cloned; cancellation, invalid source
ownership and work bounds should roll back the whole operation. Retain the
same-frame/mode fast path, decoder completion's stale cursor/flags, the
object's upper kind flags and the queued-versus-submitted distinction.
Controllers, sound, physics, unrelated shared queue jobs, OAM/framebuffer
synchronization and timed animation playback remain separate work. The new
research supports this bounded service design, not a whole-game scheduler.

```powershell
python -B tools/research/gbc/thps2_art_service.py
python -B tools/research/gbc/thps2_art_service.py --all-records
```

## Compact original-output fixtures and state contract

`build_thps2_art_service_golden.py` constructs portable expected data using
only the original SM83 routines and retained native capture bytes. It never
calls the translated decoder. Source metadata supplies descriptor identity;
expected states, output/history hashes and submitted payload bytes come from
the original instruction runner. The separate native file retains actual
capture expectations, with its narrower comparison fields stated explicitly.

The compact control block has the following fixed layout. Source RAM addresses
are preserved, while three final bytes carry explicit bank context:

| Offset | Bytes | Native field |
|---:|---:|---|
| 0 | 39 | Skater object `C911..C937` |
| 39 | 1 | Character `C273` |
| 40 | 3 | Request/frame/mode `C3FE..C400` |
| 43 | 17 | Decoder `C629..C639` |
| 60 | 1 | Scratch frame `C007` |
| 61 | 47 | Queue/active packet `C02F..C05D` |
| 108 | 1 | Source bank shadow `C021` |
| 109 | 1 | Raw bank/flags scratch `C000` |
| 110 | 3 | Decoder/transfer scratch `FFFA..FFFC` |
| 113 | 1 | Current ROM bank, separate from the shadow |
| 114 | 1 | Current WRAM bank |
| 115 | 1 | Current VRAM bank |

The buffer state is 512 output bytes (`2:D000..D1FF`) plus 2,048 history bytes
(`2:D800..DFFF`). The state hash is SHA256 over the 116-byte control block,
then output, then history: 2,676 bytes total. The unowned gap `D200..D7FF`
is excluded and independently checked as unchanged in native endpoint data.
The existing 43-byte script contract can be assembled from the object,
request tuple and decoder phase; applying a script result must preserve the
remaining decoder/queue/buffer bytes.

An observed scalar-read audit executes six complete source cases across raw
and all compressed modes. Its 80,043 original instructions read only the
listed state/buffers, ROM, local stack and the additional fixed input
`C02B=11` (CGB mode). It reports 80 control read sites covering 50 addresses;
the mode byte is included in that count. Host bank-window and DMA helper reads
are excluded from this CPU-read audit. The all-record fixture independently
rejects every original write outside the same control, buffer, transfer/bank
register and local-stack domains. The audit is
`golden/compact-contract-census.json` under the research output directory.

The source fixture stores a shared initial template, exact per-call control
byte replacements, every 17-byte decoder state, output/history/state hashes,
ordered original register writes with PC and bank context, and the exact
submitted payload hash. Full buffers accompany representative records, three
nonzero stale-buffer cases and an explicit VRAM-bank-1 case. Fifty-four
additional cases retain strict/relaxed request and external queue-gate edges.
Each source record follows explicit Request, Service, Prepare and Submit
calls. No call is assigned a duration.

The native fixture retains all 29 partial snapshots and both complete
endpoints. Its portable initial state distinguishes actual captured control
bytes from explicit bank/history inputs used for source replay. In particular,
the hardware ROM bank was not independently captured at those frame snapshots;
the endpoint replay supplies bank 1, which the original code replaces before
reading switched ROM. Native progress comparisons cover the observed decoder,
request and object kind/frame fields, not invented intermediate bank buffers.

Logical source ownership needs a separate derived ledger. Neither the native
control block nor the marker-80 packet records which logical authored frame
produced a pending upload. A newer request can change the request tuple before
the previous packet is submitted. Record source ownership when decoding or
queueing establishes it; native restoration can retain unknown/aliased source
identity rather than guessing from the current requested frame.

The full fixture build passed: **3,169 records, 21,141 original calls, 11,634
service calls and 45,250,853 original instructions**. This count includes
the explicit request routine that the earlier all-record service sweep seeded
directly. The source fixture is 12,795,235 bytes, SHA256
`16cafc6e398fbefaa5e5bc21efbd0aedbcad5ca9dd77af8bcf946ef5e0239a61`.
The native fixture is 34,304 bytes, SHA256
`0fb1ccaec87ba66967aeaa02d16df28b4e89de561307729955ac25320909b873`.
Both are retained as `GbcThps2SpriteArtService.json` and
`GbcThps2SpriteArtNative.json` in the test project's `GoldenFiles` directory,
byte-identical to the staged research outputs. No production art-service
implementation or C# test result is claimed at this checkpoint.

A separate portability check restores only the serialized compact inputs and
replays 64 representative/edge cases (147 calls, 264,612 original instructions).
All states, buffers and ordered register events match; all 3,169 record deltas
also pass structural checks. The same verifier replays the 29 native snapshots
and two endpoints using their declared comparison scope. Its report is
`golden/portable-replay-validation.json`. Development `--limit` builds always
use `-PARTIAL` filenames and cannot replace the full fixtures.

```powershell
python -B tools/research/gbc/build_thps2_art_service_golden.py --contract-only
python -B tools/research/gbc/build_thps2_art_service_golden.py
python -B tools/research/gbc/build_thps2_art_service_golden.py --verify-existing
```
