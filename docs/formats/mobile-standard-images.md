# Standard mobile images

PNG, BMP, and static GIF resources use the shared texture pipeline. `StandardImageFile` decodes them into straight RGBA pixels through the repository's existing ImageSharp dependency. This covers standalone files, images extracted from game packages, and images reached through the shared archive filesystem, including `original.jar → res.raw → resource_017_type_00.png`.

## User routes

- **Textures tab, Select Folder:** discover loose `.png`, `.bmp`, and static `.gif` files recursively, inspect dimensions, preview, and export PNGs.
- **Textures tab, Select Archive:** browse images in supported archives and nested archives. The picker includes `.jar`, `.raw`, `.dat`, `.dz`, and `.0`; content validation still determines whether a container is readable.
- **CLI:** `image <file-or-folder-or-archive> -o <output-folder> [-v]` decodes standard images and exports PNGs. Folder input processes loose images; use an archive as input to traverse its nested containers.

Output keeps source directories and container names. For example, a resource from `game.jar::res.raw::resource_017_type_00.png` becomes `game.jar/res.raw/resource_017_type_00.png` under the output folder. BMP output retains its original suffix (`textures/sky.bmp.png`) to distinguish it from an existing `sky.png` resource. The GUI can flatten folders, but rejects selected images that would then share an output filename.

The GUI skips existing image output files. CLI writes use the shared transactional source-preservation helper: choosing a source PNG's directory as its output cannot overwrite that source. Folder CLI scans exclude a distinct output subtree, so repeated exports do not recursively import their own output. Output paths must remain within the selected destination.

Folder export resolves source paths and fingerprints their bytes once for the fixed input batch. Each output revalidates its directory links before staging and replacement. This avoids comparing every output against every source. The prepared guard retains the existing helper's conservative rule: an existing output whose bytes equal a protected source is rejected even if it is an independent copy. This is not proof of a filesystem alias. Such a repeat PNG export should use a fresh destination or the GUI's existing-output skip behavior; repeat BMP-to-PNG folder exports are covered by the CLI tests.

## Detection and validation

Discovery requires a final `.png`, `.bmp`, or `.gif` extension. A compound console filename such as `texture.png.ps2` does not enter this route. The decoder then checks PNG, BMP, or GIF magic and validates the actual image; a filename alone cannot make an image supported. GIF output retains the source suffix, such as `logo.gif.png`.

PNG validation checks the signature, first IHDR, every chunk's bounds and CRC, image data, and a final complete IEND at EOF. Animated PNG is rejected because this route exports one still image. BMP validation checks file and pixel bounds before decoding. GIF validation walks the complete block stream, requires exactly one image and a final trailer, and rejects animations, interactive input, and text-rendering extensions before the image decoder's one-frame limit can discard them. All routes reject encoded inputs above 64 MiB and decoded dimensions above 16,777,216 pixels. The texture probe and archive scanner use this same decoder, so a malformed standard image is reported as unsupported.

Indexed PNG transparency and BMP palette/row orientation are covered by exact RGBA tests. This implementation adds no interpretation of proprietary sprite tables, image atlases, MBAC/MTRA models, or mobile animation streams. Standard PNG/BMP image access does not imply those formats are supported.

## Corpus and regression evidence

The imported **197 native J2ME JARs** contain **9,226 PNGs and 65 BMPs**, including PNG entries inside Project 8 and Proving Ground resource bundles. This total excludes N-Gage BMPs and out-of-scope VERT and MeBoy packages. `StandardImageFileTests.ImportedJ2me_AllStandardImagesDecodeThroughNestedFilesystem` opens the imported JARs through `ArchiveFileSystem`, traverses nested bundles, actually decodes each image, checks dimensions against the RGBA byte count, and asserts this census.

`ImageCommandTests` exercises JAR-to-resource-bundle-to-PNG export and compares decoded pixels, protects same-folder source PNGs, and checks BMP folder output and repeated scans. `StandardImageFileTests` additionally checks palette transparency, bottom-up BMP rows, corrupt CRCs, truncation, unrelated file contents, final-extension routing, nested output names, and destination traversal rejection.

Independent read-only chunk inspection validated all **9,226 PNGs' CRCs** before integration. The first coordinated net10 test run passed **83 of 83 targeted tests without skips**, including the actual C# decode of all **9,291 J2ME images** and the image CLI regression tests. The updated compiled `image` command additionally exported all **293 N-Gage standard images** (289 BMPs and four static GIFs), both directly from imported `game_data.dz` and from its extracted folder, with zero failures. Every exported N-Gage image matches an independent Pillow decode pixel-for-pixel in RGBA. Together these validate **9,584 mobile standard images**.

The native folder sweep with prepared source protection finished in **20.23 seconds** under concurrent build load; the uncached implementation had taken several minutes for only about 40 files and was replaced. Logs are `TestOutput/mobile-ngage-images-from-archive.log` and `TestOutput/mobile-ngage-standard-images.log`. Both the CLI and Windows builds completed without errors.

## GIF census and still-image boundary

The 197 imported J2ME JARs and all 611 nested resource bundles contain no GIF signatures. N-Gage's `game_data.dz` contains four: `splashes/Activision_Splash.gif` (5,338 bytes), `i3d_Splash.gif` (10,564), `neversoft_splash.gif` (4,749), and `Nokia_Splash.gif` (4,363). Pillow independently identifies each as one 176×208 frame, without a frame-delay or loop field and with unspecified disposal. Their decoded RGBA hashes are asserted by `ImportedNgage_StaticGifsMatchIndependentRgbaHashes` through the original DTRZ container.

GIF block structure, control scope, and disposal/delay fields follow the primary [GIF89a specification](https://www.w3.org/Graphics/GIF/spec-gif89a.txt). A still-image export cannot preserve a multi-frame GIF's timing and compositing. Such inputs are explicitly rejected, as are text-rendering or interactive extensions. The Video tab and video format probe currently have no GIF route. Tests check a transparent still, exact native splash pixels, animation rejection, truncation, trailer bounds, filename routing, and GIF-to-PNG command output. The four GIFs are additional to the 9,580 PNG/BMP images and passed the compiled export and independent pixel comparison above.

## N-Gage PSX final alignment

N-Gage's `bits.psx` is byte-identical to the corresponding shipped PS1 resource (SHA-256 `94a6b213471bd642fb2cb70e6d5119e7f808e533e9a89dbaf30ee5c9b5228fbd`, 26,942 bytes). Its final texture, physical ordinal 115 and name hash `F417058B`, is a 10×21 4-bit image. The header begins at offset 26,796; all 126 pixel bytes begin at 26,816 and end exactly at EOF. The two bytes ordinarily used to align the next texture header are absent. This caused the existing decoder to export only 115 of 116 textures.

PSX enumeration, hash/ordinal preview, and bulk extraction now provide explicit final-record context. They allow the complete trailing alignment gap to be absent only for the final physical texture when all pixel rows end exactly at EOF. Direct indexed-decoder calls retain strict alignment by default. Missing pixel bytes, partial alignment, and non-final records remain rejected. `PsxFinalAlignmentTests` covers these boundaries for 4-bit and 8-bit images and decodes all 116 textures from the original imported N-Gage container; its corpus assertion also checks the package member hash and rejects removal of the final actual pixel byte.

The updated compiled PSX command exported **2,334 of 2,334 textures from all 88 N-Gage libraries** in 39.50 seconds with no errors, including **116 of 116** from `bits.psx` (`TestOutput/mobile-ngage-psx-final-alignment.log`). Representative GIF, BMP, and recovered PSX texture output was also visually inspected.

## Source locations

- Decoder and output naming: `Core/Formats/Texture/StandardImageFile.cs`, `StandardImagePaths.cs`.
- Shared classification: `Core/FormatProbeTexture.cs`.
- GUI: `App/Tabs/TextureTabFileScanner.cs`, `TextureTabTextureOperations.cs`, `TextureTab.xaml.cs`, `Models/TextureFileFormat.cs`.
- CLI: `CLI/ImageCommand.cs`, registered in `Program.cs`.
- Resource-container evidence: [Later J2ME packages](mobile-later-j2me.md).
