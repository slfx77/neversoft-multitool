# VID1 video decoder

The video decoder ports Factor 5’s `M4Decoder` pipeline from a Ghidra decompilation of the GameCube executable for Tony Hawk’s American Wasteland. The function inventory in `docs/formats/vid1-decoder-provenance.md` maps the bit reader, coefficient decoder, dequantization, inverse discrete cosine transform and motion compensation to the corresponding game functions. It also identifies the helpers whose original function mapping remains uncertain.

The project retained the function inventory in the matching source bundle. The
build-specific Ghidra project and bulk decompiler output were transient.
