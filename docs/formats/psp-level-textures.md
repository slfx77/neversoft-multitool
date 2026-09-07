# PSP static-level authored texture images

Updated 2026-09-06. This describes the static `.psp_level` route in THUG2 Remix
and both Project 8 PSP revisions. Native model/skin containers have a separate
[GE material contract](psp-ge-mesh-textures.md); their lighting state must not
be assigned to level materials merely to enable texture images.

## Source population and the fixed-tile correction

The independent raw-byte census covers all **668 containers / 203,305,594 bytes**:
80 Remix, 294 Project 8 final and 294 Project 8 revision 1. It finds:

| Population | Count |
| --- | ---: |
| Texture command lists | 50,692 |
| Distinct container-local resources | 42,376 |
| T4 / T8 resources | 37,579 / 4,797 |
| Authored images, including mip zero | 168,489 |
| Base / lower-level pixels | 97,087,552 / 31,582,130 |
| One / two / three / four-image chains | 265 / 14 / 192 / 41,905 |

These are physical corpus populations, including repeated assets and the two
Project 8 revisions, not counts of unique artwork. Every sampled fixed-tile
address lies inside its container's declared texture blob, and every sampled
index fits the loaded palette. Source hashes are retained and rechecked.

GE swizzled storage uses fixed **16-byte by eight-row tiles**. For byte-column
`xByte`, row `y` and the existing level-family byte pitch `rowBytes`, the address is:

```text
((y / 8) * (rowBytes / 16) + xByte / 16) * 128
    + (y % 8) * 16 + xByte % 16
```

Divisions here are integer divisions. Short images do not shrink each tile to
their logical row count. The old compact walk differs on **45 images across
30 files**, including **25 base images**: six images/four bases in each Project 8
revision and 33 images/17 bases in Remix. The frozen previous application matches
the independent compact oracle exactly; this is an observed old decoding defect,
not merely a difference between two new implementations.

For example, Project 8 final `z_hi/z_hi.psp_level`, resource 653, starts a T4
64x4 base at texture-blob offset 762,944. Its logical rows total 128 bytes, but
its fixed-tile fetch span is 192 bytes; the next authored mip also starts 192
bytes later. Correct base RGBA SHA-256:
`AF2D5F0C706B77F98868A164AD24CEA2CB8A7CD56FA3093CF567E15FD7B83CEA`.
The following 32x2 and 16x1 images remain separate source levels.

See the [independent census and frozen-baseline comparison](../../TestOutput/psp-lvl-mips-20260906-f18d037b/README.md).
Its digest protocol and T4/T8 fixtures are pinned in `PspLevelMipTests`.

## Parser and ownership contract

`PspLevelTexture.MipLevels` retains all one-to-four authored slots in order.
`Width`, `Height`, `Rgba` and `ResolveTexture` continue to refer to mip zero;
they now use the corrected fixed-tile pixels where the old decoder was wrong.
No lower image is generated from the base. The obsolete compact swizzle helper
has been removed.

Both full parsing and allocation-light inspection validate every sampled mip
index. Unused row padding is not interpreted as extra pixels. Each mip's range
must contain both its declared logical allocation and its last fixed-tile fetch;
following boxes, vertices and command sections cannot supply a truncated tail.
Malformed dimensions, missing slots and invalid lower palette indices reject the
whole source rather than silently falling back to an apparently valid base.

The shared model document receives only resources from the exact parsed owner.
Standalone scenes use their own resource table. Composed sky, main and shell
layers attach mips only to the textures appended by that layer's parser call.
The generated local checksums restart in each container: matching checksums,
names or even identical base PNGs do not establish cross-layer ownership.
This does not broaden the existing runtime-manifest composition resolver.

The measured corpus has no repeated 1x1 slots. Its maximum per-file population
is 915 chains / 2,732,233 pixels; even a conservative two-file main/sky union is
below the existing browser's chain and decoded-pixel limits. Unsupported or
malformed viewer descriptors retain their existing portable-map fallback.

## Export and viewing boundary

The existing version-one `neversoftPspGeMipChains` scene library and explicit
`neversoftPspGeMipChain` material reference now operate independently of native
model GE shading metadata. An internal, validated `NativePspMipLevels` resource
is the image-provenance contract; ordinary base-only materials are unchanged.
No invented `psp_ge_material` state is added to levels. Export rejects a material
recipe that transforms the portable base while claiming the unmodified authored
chain, rather than allowing the two image sources to disagree.

The native-aware browser installs the authored images without regenerating the
chain, retaining its existing portable sampler/color-space policy and bounded
decode, cancellation, fallback and disposal behavior. This is **not** native GE
LOD selection, quantized filtering, lighting or framebuffer arithmetic.

The Blender package already supports the same image-provenance contract. It
retains the authored levels as separate packed image data, including unused
lower images through save/reopen. Its shader still samples the base image;
native mip sampling and level shading fidelity remain separate.
Other glTF consumers may ignore the extras and use the ordinary base PNG.

The shared Blender color-storage follow-up preserves both level vertex-color
encodings: fixed12 records contain RGBA4444 / 15; float20 records contain
RGBA8888 / 255. The raw audit finds 8,339,739 fixed and 306,585 float records
across the same 668 containers, and six retained packages match 505,014 raw
triangle corners. All portable Color attributes now use bulk FLOAT_COLOR
transfer, independently of GE metadata, preserving signed/HDR values too.
Nineteen targeted precision/material/pulse/carrier cases pass. A real old PSP
sky loses precision on all 288 corners; the current-helper replay restores
exact colors before and after save/reopen. This is stored-input fidelity, not
completion of the ordinary untextured/alpha shader paths or native PSP lighting.
See the [color-storage evidence](../../TestOutput/blend-color-int-20260907-c40d9b1e/README.md)
for the pinned diagnostic-build scope, memory tradeoff and remaining gates.

Verification passes: 84 focused cases, 170 native PSP regressions and 2,620
default mesh/animation/rendering cases (787 explicit pending; zero actual skips).
All 168,489 production images match the independent raw-byte oracle. Six actual
level/sky GLBs pass Khronos validation; Blender save/reopen checks 6,735 packed
images twice. The browser witness proves authored-image minification for a
synthetic level and a real composed Remix level. Normal test and Windows builds
pass with warnings. Exact commands, pins, retained failed observer attempts and
the final audit are in the
[integration record](../../TestOutput/psp-level-int-20260906-b63f0a9d/README.md).
