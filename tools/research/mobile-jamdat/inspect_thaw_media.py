"""Read-only THAW media applicability census; no Java executes."""
import argparse
import json
from pathlib import Path
from PIL import Image

from inspect_gamemidlet_media import class_file
from inspect_thaw_graph import digest
from resolve_thaw_graph import resolved
from verify_thaw_export import midi_tracks


def inspect(first):
    report, readers = resolved(first, return_readers=True)
    classes = []
    for path in sorted(first.parent.glob("*.class")):
        raw = path.read_bytes()
        constants, _ = class_file(raw)
        media = sorted({value for value in constants if any(fragment in value for fragment in
                       ("microedition/media", "nokia/mid/sound", "audio/", "video/", "VideoControl"))})
        classes.append(dict(file=path.name, sha256=digest(raw), mediaConstants=media))
    media, images = [], []
    for index, reader in readers.items():
        for node in reader.nodes:
            if node["type"] == 12:
                midi = midi_tracks(node["data"])
                assert midi is not None, "Additional opaque media requires investigation"
                media.append(dict(member=index, node=node["index"], offset=node["offset"],
                                  bytes=len(node["data"]), sha256=digest(node["data"]), **midi))
            if "png" in node:
                assert not {"acTL", "fcTL", "fdAT"}.intersection(node["chunks"])
                images.append(dict(member=index, node=node["index"], sha256=digest(node["png"]), chunks=node["chunks"]))
    constants = {value for entry in classes for value in entry["mediaConstants"]}
    assert not any("video/" in value or "VideoControl" in value for value in constants)
    loose = []
    for path in sorted(first.parent.glob("*.png")):
        raw, position, chunks = path.read_bytes(), 8, []
        assert raw[:8] == bytes.fromhex("89504e470d0a1a0a")
        while position < len(raw):
            size = int.from_bytes(raw[position:position + 4], "big")
            chunks.append(raw[position + 4:position + 8].decode("ascii")); position += 12 + size
        assert position == len(raw) and chunks[-1] == "IEND"
        assert not {"acTL", "fcTL", "fdAT"}.intersection(chunks)
        image = Image.open(path); image.load()
        loose.append(dict(file=path.name, sha256=digest(raw), chunks=chunks, width=image.width, height=image.height))
    return dict(profile=report["profile"], joinedSha256=report["joinedSha256"],
                classes=classes, completeGraphs=len(readers), media=media,
                reconstructedStaticPngs=len(images), allImageChunkLists=images,
                looseStaticPngs=loose,
                videoApiOrMimeReferences=False,
                limitation="Static resource and loader census; no Java runs and no gameplay or MIDI synthesizer is emulated.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_zero", type=Path)
    args = parser.parse_args()
    print(json.dumps(inspect(args.game_zero), indent=2))
