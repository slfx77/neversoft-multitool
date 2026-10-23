"""Static class-pool/media inventory of accepted J2ME packages; never executes Java."""
from collections import Counter, defaultdict
import json
from pathlib import Path
import struct
import zipfile
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def utf8_constants(data):
    if data[:4] != b"\xca\xfe\xba\xbe":
        raise ValueError("Not a Java class")
    count = struct.unpack_from(">H", data, 8)[0]
    offset, index = 10, 1
    strings = []
    sizes = {3: 4, 4: 4, 5: 8, 6: 8, 7: 2, 8: 2, 9: 4, 10: 4, 11: 4,
             12: 4, 15: 3, 16: 2, 17: 4, 18: 4, 19: 2, 20: 2}
    while index < count:
        tag = data[offset]
        offset += 1
        if tag == 1:
            length = struct.unpack_from(">H", data, offset)[0]
            offset += 2
            # Media API names/MIME strings are ASCII, unaffected by Java's
            # modified UTF-8 encoding of NUL and supplementary characters.
            strings.append(data[offset:offset + length].decode("utf-8", errors="replace"))
            offset += length
        else:
            offset += sizes[tag]
        if offset > len(data):
            raise ValueError("Truncated class constant pool")
        index += 2 if tag in (5, 6) else 1
    return strings


def main():
    root = Path(__file__).resolve().parents[3] / "Sample" / "Builds"
    catalog = json.loads((root / "mobile-catalog.json").read_text(encoding="utf-8-sig"))
    result = defaultdict(lambda: {"packages": 0, "classes": 0, "mediaConstants": Counter(),
                                  "videoCandidates": [], "videoFileNames": [], "classErrors": []})
    video_extensions = {".3gp", ".mp4", ".mpg", ".mpeg", ".avi", ".mov", ".m4v", ".h263", ".mng"}
    for variant in catalog["variants"]:
        if variant["status"] != "imported" or variant["title"]["platform"] != "J2ME":
            continue
        group = result[variant["title"]["id"]]
        group["packages"] += 1
        with zipfile.ZipFile(package_in(root / variant["outputPath"])) as archive:
            for name in archive.namelist():
                if Path(name).suffix.lower() in video_extensions:
                    group["videoFileNames"].append({"variant": variant["sha256"], "entry": name})
                if not name.endswith(".class"):
                    continue
                group["classes"] += 1
                try:
                    strings = utf8_constants(archive.read(name))
                except (ValueError, KeyError, IndexError, struct.error) as error:
                    group["classErrors"].append({"variant": variant["sha256"], "entry": name, "error": str(error)})
                    continue
                media = sorted({text for text in strings if text.startswith("audio/") or
                                "javax/microedition/media" in text or "com/nokia/mid/sound" in text or
                                "com/samsung/util/Audio" in text})
                group["mediaConstants"].update(media)
                video = sorted({text for text in strings if "VideoControl" in text or
                                text.lower().startswith("video/") or
                                Path(text).suffix.lower() in video_extensions})
                if video:
                    group["videoCandidates"].append({"variant": variant["sha256"], "entry": name, "constants": video})
    print(json.dumps(dict(result), indent=2))


if __name__ == "__main__":
    main()
