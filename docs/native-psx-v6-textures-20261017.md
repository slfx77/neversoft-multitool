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

## Native v6 surface colors — November 11, 2026

The current development candidate extends this rigid, source-unlit v6 route to
validated per-corner color pulses. A bounded immutable channel table and original
corner codes feed the application shader; channel zero preserves the static
corner color. The native-only **Surface colors** clock supports playback and
seeking through the existing timeline contracts. It retains the viewer's 60 Hz
sampling policy and exact 2^20-frame wrap, without asserting the game's frame rate
or adding authored transform tracks to the source document or exported model.
Native stills evaluate the acknowledged presentation time; the ordinary CLI
continues to select frame zero.

Validation used the candidate over NMT `1385b82f`, consuming unchanged Shared
`1733868e`. One corrected Fast portable/test build passed with 6 warnings and
0 errors in 57.11 seconds; the Windows build passed with 45 warnings and 0 errors
in 3 minutes 11.18 seconds. All 233 focused cases passed without skips. The 41
pulse cases, already included in those 233, also passed under the application's
reflection-disabled JSON policy. They cover source key intervals and accumulators,
zero-duration keys, channel admission, clock seek/wrap and capture restrictions.

A disposable host then exercised the actual Windows adapter, runtime HLSL
compilation, production `NativeSceneCapture` and hardware D3D12 draw route. Two
1920 x 1080 synthetic captures at 0 and 0.5 seconds passed all six independent
interior-pixel checks with a three-byte component tolerance:

| Control | At 0 seconds, RGB | At 0.5 seconds, RGB |
|---|---|---|
| Uniform pulse | 255, 0, 0 | 188, 0, 188 |
| Static corner channel | 0, 255, 0 | 0, 255, 0 |
| Mixed corner channels | 85, 85, 85 | 63, 131, 137 |

Both native draw routes completed retirement and both source owners disposed
exactly once. The build/test logs are under
`TestOutput/resume-native-colour-pulse-20261111/corrections-*`; the two PNGs and
`native-pulse-result.json` are under
`TestOutput/resume-psx-pulse-20261111/native-result/`.

This accepts the bounded synthetic native mechanism only. Original-game visual
parity, complete PSX maps, GUI playback/seek interaction, thumbnail interaction,
and GLB/Blender output are not qualified by these checks. Existing refusals for
genuine geometry animation and other unsupported scene domains remain intact;
the original map investigated for this work remains refused. No release or
platform-publish claim follows from this development acceptance.
