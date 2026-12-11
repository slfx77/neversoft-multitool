# THPS2 kind-1 map-18 widgets

Two additional generic templates have a complete authored art/palette context:
**kind 1, frames 39 and 40**, created by the display script for the existing
map-18 screen. This bounded source audit does not change the current ten-frame
Core catalog or its 200-context fixture.

Cartridge SHA256:
`9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3`.
Bank and CPU addresses are hexadecimal; indices and counts are decimal.

## Correlated source selection

`06:6AB7` selects display script `06:6E1D` through fixed `190A`. The script
clears objects, prepares map 18, and selects the following ordered operations:

| Site | Operation |
|---|---|
| `06:6E29` | Transfers 53, 54, 85, 86 |
| `06:6E2F` | Transfers **55, 87**, 118 |
| `06:6E34` | Callback `6E4C`, submit map 18 |
| `06:6E39` | Callback `6E56`, modify background text/map and create the two widgets |
| `06:6E3C` | Callback `6F03`, submit transfer 0 and flush |
| `06:6E3F` | BG palette 21, **OBJ palette 22** |
| `06:6E45` | Fade operation 8; subsequent screen state is separate |

The two widget initializations occur at the end of `6E56`, after the background
map edits and their helper calls. Between widget creation and the palette
command, callback `6F03..6F0B` submits only transfer 0, whose destination is
`9800`; it does not replace their OBJ tiles.

The 18-kind renderer root `08:41C9` selects the existing kind-1 frame pointer
table `08:4943`. The common object initializer is `00:2D37..2D9B`, with its
type pointer table at `03:4AEC`.

| Property | Frame 40 | Frame 39 |
|---|---|---|
| Creator | `06:6EE7..6EEE` | `06:6EF9..6F00` |
| Object type | 11 | 12 |
| Object address | `C938`, first-pool slot 8 | `C95F`, first-pool slot 9 |
| Initializer | `03:4B99`, 11 bytes | `03:4BA4`, 11 bytes |
| Status / flags | `C1 / 00` | `C1 / 00` |
| Base frame / frame offset | 40 / 0 | 39 / 0 |
| Tile addend / palette addend | 0 / 0 | 16 / 1 |
| Frame pointer | `08:4993` | `08:4991` |
| Piece record | `08:4E2E`, 11 bytes | `08:4E28`, 6 bytes |
| Emitted tile indices | 0, 2 | 20 |
| Source bounds | `(0,0,16,16)` | `(0,0,8,16)` |
| Initial object OAM origin X/Y | `34 / 2C` | `20 / 5C` |

Both initializers set object draw-enable and have zero callback, general-script
and frame-program selectors/phases. The object's camera flag byte is zero.
The native position values above are retained separately from a possible
normalized asset preview. Global renderer enables `C025/C026`, later positions
and screen timing still belong to the controller.

## Graphics and palette

Transfer **55**, descriptor `04 7F 70 49 00 80`, uploads **64 bytes from
`7F:4970` to VRAM bank 0, `8000`**. Frame 40's two pieces consume all four
uploaded 8×8 tiles as the tile pairs 0/1 and 2/3.

Transfer **87**, descriptor `06 12 D0 70 00 81`, uploads **96 bytes from
`12:70D0` to VRAM bank 0, `8100`**. Frame 39's stored tile 4 plus object addend
16 gives tile pair 20/21 at `8140`; its exact artwork is the final **32 bytes
at `12:7110..712F`**. The full six-tile upload remains the source owner, with
the piece's consumed subrange preserved separately.

OBJ palette **22** is the 64-byte source at **`04:4D14`**, selected explicitly
at `06:6E3F`. Its SHA256 is
`bb16ff104c7da9cd1345f7c53fd6c243f9fed6d30915119ec6c49f930e7234a4`.
Frame 40 uses slot 0; frame 39 uses slot 1. The source piece flags are zero,
so the object palette addend completely determines those slots. There is no
character, clothing or VRAM-bank ambiguity for these two authored assets.

## Evidence and remaining boundary

`thps2_kind1_widget_audit.py` completed **PASS** in 0.477 seconds. It checks the
literal script selector, exact transfer/callback/palette events, initializer
bytes, frame geometry, physical tile ranges and palette ownership. It inspects
the existing 93 retained WRAM snapshots: **none contains a draw-enabled object
for these two frames**. That absence is an observation, not evidence that the
screen or widgets are unreachable.

The audit adds **zero original instruction calls, zero native emulator calls
and zero rasters**. Current generic Core/golden data remains unchanged. Output
`TestOutput/gbc-thps2-kind1-widgets-01/audit.json` is **35,017 bytes**, SHA256
`8c39d58fd872101ac8364ae6c169de25b9b24e15c7a0605c2e4e0e100606c921`;
the adjacent `source.txt` retains the original creator/upload instructions.

There are no unresolved artwork or authored-palette inputs for this initial
asset pair. The subsequent fixture below adds two bounded original-helper cases
and independent asset rasters. Preserve identity as **kind plus frame index** when
extending the generic API, since other kind-1 indices overlap kind-0 indices.
The source pair does not establish global draw gates, fade timing, natural
screen reachability, or the complete live UI controller.

## Independent asset fixture

`make_thps2_kind1_widget_reference.py` subsequently proved the two normalized
draw-helper calls at `08:40A6`: **321 original instructions**, with **zero
native calls**. The authored initial object fixture retains source-owned UI
positions and fields. Its unused bytes are fixture initialization: original
`2D37` leaves offsets 20..26, 29..33 and 38 untouched, while this constructed
helper input fills those gaps with zero. It is not a captured complete
post-initializer object. Separate helper inputs change only the positions to the normalized
OAM origin `(8,16)`. Every emitted byte, remaining capacity, unchanged object
byte and complete unused OAM tail is checked against the independent emitter.

The Python CGB compositor combines those OAM bytes with source uploads 55/87
and palette 22. The two complete transparent source crops contain **384 RGBA
pixels**, of which **182 are opaque**. Their largest scanline has two candidate
pieces; no native clipping or candidate truncation is involved.

The portable `GbcThps2Kind1Widgets.json` and retained
`TestOutput/gbc-thps2-kind1-widget-proof-01/proof.json` are identical
**25,595-byte** files, SHA256
`ab242d7736b271289a881bbe8d04ed068b2863944417d7fbd9b809f8b22b0214`.
They preserve **25 source ranges / 886 referenced bytes**, with complete upload
owners and separately named consumed piece subranges. The prior kind-0 fixture,
ROM and source audit retain their exact bytes, hash and modification time.

A separate immutable `GbcThps2Kind1WidgetCatalog` now exposes this bounded
asset pair. Its records retain **Kind = 1** and **FrameIndex** explicitly,
ordered by native creation as `[40,39]`, along with initializer, source-owned UI
fields, normalized anchor, complete upload and palette provenance. Source reads,
palette, upload and normalized OAM reads return copies; rendering delegates to
the shared CGB compositor. The established kind-0 API and its 200-context proof
remain unchanged.

Three focused facts compare all source ownership and initial fields, both
complete normalized OAM layouts and raster bytes, then cover source bounds,
invalid inputs, cancellation and immutable data. The Core and tests have passed
independent read-only review; their first compiled run is pending the next root
build.

Any facade or CLI integration should append this pair after the existing
200 CLI contexts and 70 added app entries. No current context IDs, defaults,
source records or prior golden data need to be reordered. Facade and CLI
integration are being prepared separately from this catalog.
