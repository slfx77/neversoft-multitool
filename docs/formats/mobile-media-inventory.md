# Mobile video and media API inventory

`tools/research/mobile-later-j2me/media_api_census.py` inspects constant pools in every class of the 197 accepted J2ME JARs. It does not execute Java. All **3,165 class pools** were read without parser errors. ASCII API/MIME names are unaffected by Java's modified UTF-8 convention for other strings.

| Family | Packages | Classes | Video-looking filenames | Video API / MIME candidates |
| --- | ---: | ---: | ---: | --- |
| American Wasteland | 11 | 281 | 0 | One bundled SDK interface, described below |
| Downhill Jam | 13 | 1,419 | 0 | 0 |
| Project 8 | 88 | 179 | 0 | 0 |
| Proving Ground | 76 | 1,223 | 0 | 0 |
| Pro Skater 4 | 1 | 15 | 0 | 0 |
| Underground | 7 | 46 | 0 | 0 |
| Underground Level Pack | 1 | 2 | 0 | 0 |

The sole candidate is `javax/microedition/media/control/VideoControl.class` inside American Wasteland variant `455cf2538c732e0fd4874e871563cf6356be99cf932c1daafe1ebdcf248b95c2`. Its two matches are its own type name and `VideoControl.java` source name. No other class references that API, and no `video/*` MIME type occurs. This package carries other SDK media interfaces as well. The interface's presence is not evidence that the game plays video.

The filename check covers 3GP, MP4, MPG/MPEG, AVI, MOV, M4V, H263, and MNG. This is source evidence for prioritization, not a claim that extension checks prove the absence of every custom movie codec. Opaque American Wasteland object graphs and the remaining proprietary resource schemas still need full interpretation. Sprite sequences and animated scene assets are tracked under animation rather than being labeled prerecorded video.

Audio API constants agree with the resource census: American Wasteland uses `audio/midi`; Downhill Jam has AMR/MIDI variants and one MPEG-audio variant; Project 8/Proving Ground contain multi-format audio loaders and Nokia/Samsung vendor APIs. Their loader's supported MIME list does not establish that every listed codec has a sample in the collection. THPS4 J2ME has no matching MMAPI/Nokia sound references in this audit; that alone does not establish silence through every possible vendor API.

The follow-up `tools/research/mobile-native/inspect_thps4_media.py` disassembles all 15 THPS4 classes and enumerates every external method/field owner, instead of filtering by media keywords. All 28 external method owners are ordinary Java IO/language/utility classes, MIDP display/lifecycle/storage APIs, or Nokia FullCanvas. The FullCanvas calls are constructor/getWidth/getHeight; the only external field is `System.out`. No class declares a native method or references dynamic class loading, Runtime or native-library loading. The 60 non-class resources are 27 static PNGs, fourteen BOXs, fourteen SEQs, three source-name lists, a Windows thumbnail database and the manifest. The image/BOX/SEQ drawing paths account for the authored animation; no authored audio or prerecorded-video route exists in this supplied build. Audio and prerecorded video are therefore not applicable to this THPS4 package. This finding is scoped to package `45d613c2f60fad9635f96780d16506c08740352cf98409027b81cceebf118922`; it does not classify unsupplied releases or phone-generated notification sounds.

The [standard-image investigation](mobile-standard-images.md) found all four N-Gage GIF splash screens to be single-frame 176x208 images, with no delay, loop, or disposal extensions. No loose GIF payload was found in the J2ME JARs. The completed [native carrier and loader audit](mobile-native-video.md) finds no prerecorded video in the supplied N-Gage or Zodiac packages: N-Gage's ten REC files and Zodiac's 21 embedded View Movies recordings are game-state/controller replays. This conclusion is scoped to the supplied carriers; replay preservation remains a separate asset task in the [parity tracker](mobile-parity.md).

The [early Java follow-up](mobile-jamdat.md) also closes prerecorded-video applicability for all eight imported Underground/Level Pack packages. The six Screen packages contain twelve examined classes and 54 static PNGs; the two GameMIDlet releases each contain eighteen examined classes and 133 static PNG payloads, including their embedded level images. Their decoded sprite/scene grammars and media loader routes account for authored animation and sound, with no prerecorded-video payload or route. GameMIDlet 1.68.0 has three Nokia tone arrays embedded in `h.class`; its 1.53 counterpart uses eight loose MIDI files. The class-bytecode inspector reconstructs the tone bytes without executing Java.

```powershell
python tools/research/mobile-later-j2me/media_api_census.py
```

The JSON output preserves each candidate's exact package hash and class name, per-title counts, media strings, and any parse errors so the absence result can be rechecked after future imports.
