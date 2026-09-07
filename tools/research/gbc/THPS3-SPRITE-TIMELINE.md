# THPS3 GBC source frame sequences

The original frame-sequence initializer is fixed `37A9`; the player is `37BE`.
`thps3_sprite_timeline.py` reproduces their object-state behavior independently
and compares complete native calls. This research is separate from the sprite
frame catalog and does not yet provide production animation playback.

## Source and state contract

A sequence in ROM bank5 contains one nonzero count byte followed by that many
little-endian words. Each word selects frame `word & 0FFF` and orientation bits
`(word >> 8) & 60`. Bit12 is not consumed by the frame player. Bit15 of the final
word determines whether the sequence loops. The eighteen naturally observed
records currently account for61 entries/140 source bytes; a full source-owned
root/table census remains underway.

The27-byte native object stores the sequence pointer at byte17, an unsigned
8.8 rate at byte19 and an unsigned8.8 accumulator at byte21. Initializer `37A9`
copies pointer and rate and zeros the accumulator, retaining all other object
bytes. It does not immediately assign a displayed frame.

One `37BE` call first selects the word indexed by the old accumulator's high
byte, writes the object's frame at bytes10/11 and replaces only orientation
bits60 of byte0. It then adds the rate with16-bit wrapping. If the resulting
high byte reaches/exceeds the sequence count, a nonlooping sequence clamps to
`(count-1)<<8`; a looping sequence reduces only the high byte modulo count,
retaining the fractional low byte. Carry reports that boundary event. A wrapped
addition is preserved exactly; an unbounded arithmetic shortcut changes native
behavior near65535.

The selector helpers at `384B`, `388E` and `38E3` use bank5 pointer tables and
actor controller state. They are being inspected separately. This frame player
does not choose a named action, calculate motion-dependent rate, update physics,
schedule DMA or decide when the next object update runs.

## Native and original-instruction evidence

The read-only write watch `thps3-frame-writes-01` identified the original frame
assignment at `1DE2` (the write callback reports PC=`1DE3`). The saved caller is
`37F4`, reached from bank2 `4EAC -> 37BE`. No state was changed by this probe.

`run_thps3_sprite_timeline_probe.py` and its private Lua helper observe entry
`37BE` and return instructions `3819`, `3837`, `384A`. The bounded natural run
`TestOutput/gbc-bizhawk/thps3-sprite-timeline-natural-01` records449 paired calls
with ordinary menu/movement/jump inputs. Every27-byte object result and all ten
CPU register values agree with original instruction execution:12,123 object
bytes and4,490 register values. The portable field model agrees on selected
frame, orientation, accumulator and carry for every pair. Native observed rates
are0,128,144,156,224, with437 ordinary returns,8 clamps and4 loop boundaries.

Whole8KiB System Bus snapshots also agree in440 pairs:3,604,480 bytes. Nine calls
overlap memory activity absent from an unclocked instruction runner. Seven show
the packed-wave Timer transition at `C467..C46E` (one block consumed and source
pointer advanced16), plus stack writes. Two have only stack changes consistent
with an interrupt. Every differing byte is retained in the report; these nine
calls are excluded from the full-bus replay claim. Object and restored CPU
register results still agree. This establishes no interrupt/APU/cycle model.

The native replay executes35,306 original instructions. A separate source sweep
checks all eighteen observed clips, every source frame index, four fractional
accumulators and nine explicit rates including0 and65535:162 initializers and
2,196 updates,377 boundary results,185,231 original instructions. These explicit
source cases are separate from natural actor scheduling.

Report: `TestOutput/gbc-thps3-sprite-timeline/native-comparison.json`.
Original ROM/configuration hashes remain unchanged, and every native process
used private runtime/ROM/config copies and a hidden window. Both probes have
completed. The model rejects zero-count/out-of-bank clips and an initial index
beyond its sequence; malformed restored states are not treated as source assets.
