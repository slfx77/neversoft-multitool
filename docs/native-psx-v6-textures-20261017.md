# Static PSX v6 native textures (unreleased)

The existing native preview and thumbnail route now admits resolved opaque textures
and explicit texture-alpha cutouts on rigid, explicitly source-unlit PSX v6 scenes.
This revision is the PC/Dreamcast family, not the PS1 packet-rendering path.

The application shader uses Shared's prepared raw level-zero texture and sampler.
It interpolates source display colors, multiplies texture components in display
space, and converts the result for the existing sRGB target. Color and integer
inspection use the same texture, sampler and original alpha cutoff. Source
geometry, UVs, material/image order, identities, culling and leases are retained.
The gallery recipe changes so older cached images cannot mask this capability.

Dynamic or unknown source lighting, skins, animation, source blending/effects,
unresolved textures, authored mips, unsupported samplers and nonneutral surfaces
retain the compatibility route. PNG admission is bounded to 64 MiB encoded,
16 Mi pixels, a 16384-pixel edge, one frame and at most eight-bit samples. These
are native-preview capability limits, not restrictions on the source format.

The affected 117 portable cases pass, including 35 new texture/cutout cases.
Final Full test and Windows builds complete with 625 and 293 existing warnings,
zero errors and no changed-file findings. Seven selected PE/PDB source documents
and the test-deployed application match. A 460-byte synthetic PSX file passes
through the actual parser, embedded texture resolver and preview producer without
GLB encoding. Two identical native captures check display multiplication,
repeat/bilinear sampling and cutouts; seven points verify depth and original
picking identities. Three render owners drain before the retained source closes.

These checks qualify the synthetic producer/rendering mechanism. Real-game
PC/Dreamcast appearance, native GUI interaction, other PSX paths, platform
publishes and release acceptance remain open. The full foundation program is
unchanged. Canonical evidence is `Multitool.Shared/docs/validation/nmt-psx-v6-textured-static-20261017.json`;
the exact Shared submodule pin remains `9dc5490df1f82923ed7563bda6a2322c495c5a4c`.
