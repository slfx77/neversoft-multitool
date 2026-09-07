# Project 8 J2ME prerecorded-video applicability

The supplied 88 Project 8 J2ME packages contain no prerecorded-video asset. This conclusion is scoped to the imported originals and rests on complete resource accounting and static source consumers, together with the media API audit. Ordinary sprite poses, generated terrain and bitmap-font glyphs are accounted for as their own asset types. The conclusion does not claim anything about other releases or remotely supplied content.

`python tools/research/mobile-later-j2me/p8_video_resource_audit.py` verifies every original JAR SHA-256 and ZIP CRC, inventories every member, reuses the previously verified scene/body/pose resource bindings, and independently parses the remaining font/menu/gameplay records. Its report is `output/mobile-p8-video-resource-audit.json`. Each resource retains its full hash, containing archive and absolute byte offset. The report also retains all 179 source-class hashes, relevant media calls and 446 complete loader/field-consumer method proofs. No game code executes.

## Complete inventory

All 8,815 records in 249 `res*.raw` bundles are classified; no unassigned opaque payload remains:

| Resource family | Records |
| --- | ---: |
| Standard PNG images | 3,225 |
| Standard MIDI streams | 395 |
| Source-routed Nokia OTA tones | 49 |
| Authored empty records | 154 |
| Verified body, pose, clip and level-path resources | 1,144 |
| Verified scene tables, placements, image banks, offsets and individual indexed images | 3,153 |
| Remaining UI/language/gameplay records, parsed below | 695 |

Every loose member is also accounted for: 179 Java classes, 89 manifest/JAD text files, 428 completely bounded language-string tables, 91 PNGs, 19 MIDI files, 41 bundle-route tables, and 81 one-byte empty URL directories. The `url.dat` value is `00` in every occurrence; the source reads its directory count before considering any strings. There is no hidden unclassified loose carrier.

The already implemented [scene](mobile-p8-scenes.md), [body-cell](mobile-p8-body-cells.md), [typed-pose](mobile-p8-poses-research.md), [assembled-pose](mobile-p8-pose-rendering.md), standard-image and audio readers supply the prior resource interpretation. This audit does not reinterpret a generic binary payload as a media format from its filename.

## Remaining source consumers and grammars

These are the 695 records left after the established asset families are removed. IDs vary with handset layout; the report records actual IDs and direct loader instructions for every original.

| Role | Records | Verified representation and source use |
| --- | ---: | --- |
| Locale codes | 88 | `en` or `enfritdees`; the short-array loader converts each two-byte pair into a language-code string. |
| Menu records | 88 | Big-endian integer arrays; all close as 23 records of `4 + (itemCount + 2) * 4` integers. Source copies these into menu item/action arrays. There are three distinct payload hashes. |
| Score thresholds | 88 | Exactly 60 big-endian unsigned shorts, indexed as twelve groups of five by the score/rank calculation. One distinct payload. |
| Trick tables | 88 | Four one-byte group counts followed by exactly their summed count of four-byte name/duration/flag records; `4 + 4 * sum(counts) == 212`. Source uses the values for trick names, duration and eligibility bits. One distinct payload. |
| Font registries | 88 | Big-endian integer count followed by zero or one ten-integer font descriptor. The bitmap descriptor routes glyph and palette resource IDs; three originals retain only the four-byte empty registry and use handset fonts. |
| Bitmap glyph banks | 85 | Thirteen-byte header, 100 glyph records, eight-byte crop/record headers, and command/length/literal RLE streams. Eight distinct banks; all command bounds, two-color indices, decoded crop sizes and final EOF close exactly. |
| Bitmap palettes | 85 | One-byte palette count minus one, then RGB triplets; every record is exactly seven bytes for two colors. |
| Bitmap character/metric tables | 85 | Font-registry index, Java UTF string and four signed metric bytes. Each string maps 97 characters to the bank's 100 glyphs; the remaining three glyphs stay ordinary authored images. Every record closes at EOF. |

The independent font scan accounts for 8,500 glyph records and 396,465 decoded indexed pixels. Their glyph order is a font lookup order; these records do not contain a video timeline. The source font loader either builds static indexed glyph images or selects the handset font API.

Readable representative source is `output/mobile-p8-cfr/z.java`: primitive array readers at lines 485–510, font-registry initialization at 601–612, bounded glyph/RLE loading at 616–745, and character/metric loading at 747–813. In `output/mobile-p8-cfr/a.java`, locale construction is at 519–525, score lookup at 2288–2310, trick-table use at 1940–1979, and menu-record copying at 754–822. Original bytecode identities, offsets, destination fields and their full consumers are retained for all revisions in the audit report; these source line references identify the representative only.

## Media boundary

The static audit covers 88 `a.class`, 88 `z.class`, one `b.class`, one `c.class`, and one Motorola `GAMECANVAS.class`. There are no `VideoControl` or `video/*` constants. The actual media paths are the previously verified sound loaders: MIDI/OTA payloads, audio MIME tables, `device://tone`, and Nokia sound APIs. The report preserves media call sites instead of treating the absence of a video filename as sufficient evidence.

Complete source-routed data accounting closes the supplied P8 prerecorded-video applicability gap. UI font export, menu reconstruction, and advancing the authored pose/path clock remain separate implementation work; none is prerecorded-video support.
