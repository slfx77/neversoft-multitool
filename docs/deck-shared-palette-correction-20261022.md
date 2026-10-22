# THPS3 deck preparation: shared-palette correction

The existing 29-list corpus assertion exposed a regression in the new palette
validation. A part's declared upload count is not a limit on every local texel:
the engine's blit adds the part's palette base, and the resulting index can name
a color uploaded by another selected part. Exact declared upload counts and
their order remain unchanged.

Read-only inspection of the 8,388,608-byte issue ROM (SHA-256
`59ed9dc1ff97f5a96d72d1dcffb14c84a2d68aee6155fccd88d497b962860064`)
found the rejected list at index 9, address `0x0816788C`. Its part 1 has art
`0x0835DDF0`, palette `0x0835DDD4`, base 188 and eight declared colors.
Twenty-four of its 121 visible texels use local indices 8–10. These name shared
entries 196–198, uploaded later by part 4 from `0x0835D044` as `A94B`, `C1F0`
and `A0E8`. The old pointer-gap palette heuristic read 12 part-1 colors, but
part 4 subsequently overwrote that window. Independently assembling the final
256-entry palette with the old and declared counts produced identical results
for this list; inflating the declared count would misstate the upload.

[GbaRiderTexturePage.cs](../src/NeversoftMultitool/Core/Formats/Gba/GbaRiderTexturePage.cs)
now tracks uploaded entries in a cleared 256-element stack map. Each index must
remain below 256 before conversion to a byte. After all selected parts have
uploaded and painted in their existing order, every visible final index must
name an uploaded entry. This admits forward shared references without allowing
unmapped colors, byte wrapping, address exceptions or palette inflation.

[GbaRiderTexturePageTests.cs](../tests/NeversoftMultitool.Tests/Core/Formats/Gba/GbaRiderTexturePageTests.cs)
adds one theory with three cases: a forward reference succeeds with its later
owner, the same reference rejects without an owner, and `244 + 140 = 384` rejects
even though its wrapped value 128 has a later upload. The original 29-list,
malformed-deck, UV, color-count and alpha assertions are unchanged. The class
now contains 26 cases across 11 test methods; this change adds 3 cases / 1 method.

Source seals for this correction:

| File | SHA-256 |
|---|---|
| GbaRiderTexturePage.cs | `84cea8e335b0b74ff8e4968a619d1189e37278687f7e3ed4c6ae35003b7802a7` |
| GbaRiderTexturePageTests.cs | `3e9fda9869b3e01fd9a3f48e866d88c147737f03a67b864c33eed58ec5905d05` |

This addendum records source inspection and bounded ROM analysis only. No SDK,
build, test, GUI or native run was performed for these changed bytes. Earlier M6
reviews and passing receipts remain evidence for their recorded source hashes;
they do not qualify this correction. Current validation and native capture must
bind these hashes separately. Cost details are in the
[source-only complexity addendum](complexity/deck-shared-palette-correction-20261022.json).
