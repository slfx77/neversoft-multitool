"""Extract named native Gambatte arrays from an isolated BizHawk text savestate."""
from __future__ import annotations

import argparse
import base64
import hashlib
import json
from pathlib import Path
import re
import zipfile


def read_fields(path: Path) -> tuple[dict, dict[str, bytes]]:
    if path.stat().st_size > 32 * 1024 * 1024:
        raise ValueError("State exceeds 32 MiB")
    with zipfile.ZipFile(path) as archive:
        candidates = [item for item in archive.infolist() if item.filename in {"CoreText", "CoreText.txt"}]
        if len(candidates) != 1 or candidates[0].file_size > 32 * 1024 * 1024:
            raise ValueError("Expected exactly one bounded CoreText member")
        text = archive.read(candidates[0]).decode("utf-8-sig")
        state, end = json.JSONDecoder().raw_decode(text)
        # BizHawk 2.6.3's container can append a hex binary-state backup after
        # the native JSON object. Preserve it separately; it is not JSON data.
        trailer = text[end:].strip()
        if trailer and (len(trailer) % 2 or re.fullmatch(r"[0-9A-Fa-f]+", trailer) is None):
            raise ValueError("Unrecognized text-state trailer")
    fields: dict[str, bytes] = {}

    def visit(node: dict, path: str, depth: int = 0) -> None:
        if depth > 32 or len(fields) > 8192:
            raise ValueError("Native state tree exceeds its bound")
        for name, value in node.get("Data", {}).items():
            fields[path + name] = base64.b64decode(value, validate=True)
        for name, value in node.get("Objects", {}).items():
            visit(value, path + name + "/", depth + 1)

    visit(state["Root"], "")
    if trailer:
        fields["container/binary-state-backup"] = bytes.fromhex(trailer)
    if sum(map(len, fields.values())) > 32 * 1024 * 1024:
        raise ValueError("Decoded native state exceeds 32 MiB")
    return state.get("ExtraData", {}), fields


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("state", type=Path)
    parser.add_argument("--output", type=Path, required=True, help="Fresh TestOutput child directory")
    args = parser.parse_args()
    output = args.output.resolve()
    test_root = Path(__file__).resolve().parents[3] / "TestOutput"
    if output == test_root or not output.is_relative_to(test_root):
        parser.error("Output must be a child of repository TestOutput")
    if output.exists():
        parser.error("Output already exists")
    extra, fields = read_fields(args.state)
    plan = []
    rows = []
    for index, (name, value) in enumerate(sorted(fields.items())):
        basename = re.sub(r"[^A-Za-z0-9_-]", "_", name)
        filename = f"{index:04d}_{basename[:160]}.bin"
        plan.append((filename, value))
        row = dict(nativePath=name, file=filename, bytes=len(value), sha256=hashlib.sha256(value).hexdigest())
        if len(value) <= 16:
            row["hex"] = value.hex()
        rows.append(row)
    manifest = dict(schemaVersion=1, source=str(args.state.resolve()),
                    sourceSha256=hashlib.sha256(args.state.read_bytes()).hexdigest(),
                    extraData=extra, fields=rows)
    manifest_bytes = json.dumps(manifest, indent=2).encode()
    output.mkdir(parents=True)
    for filename, value in plan:
        (output / filename).write_bytes(value)
    (output / "state.json").write_bytes(manifest_bytes)
    print(json.dumps(dict(fields=len(rows), bytes=sum(map(len, fields.values())),
                          paletteFields=[row for row in rows if "pal" in row["nativePath"].lower()])))


if __name__ == "__main__":
    main()
