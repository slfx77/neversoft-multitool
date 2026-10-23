"""Enumerate all external calls in the supplied THPS4 J2ME package via javap.

This disassembles each class; it never starts a MIDlet. No disassembly files or
game bytes are published. The report bounds the audio/video applicability audit
to this one supplied build, rather than using a list of media-name keywords.
"""
import hashlib
import json
import pathlib
import re
import shutil
import subprocess
import zipfile
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def main():
    root = pathlib.Path(__file__).resolve().parents[3] / "Sample" / "Builds"
    catalog = json.loads((root / "mobile-catalog.json").read_text(encoding="utf-8-sig"))
    variant, = [v for v in catalog["variants"] if v["status"] == "imported" and v["title"]["id"] == "thps4-j2me"]
    directory = root / variant["outputPath"] / "Contents"
    javap = shutil.which("javap")
    if javap is None:
        raise RuntimeError("A local JDK javap executable is required for static inspection")
    with zipfile.ZipFile(package_in(root / variant["outputPath"])) as jar:
        names = sorted(name for name in jar.namelist() if name.endswith(".class"))
        owners = {name[:-6] for name in names}
        classes, calls, fields, natives, dynamic = [], {}, {}, [], []
        for name in names:
            payload = jar.read(name)
            path = directory / name
            assert path.read_bytes() == payload
            result = subprocess.run([javap, "-c", "-p", "-s", str(path)], capture_output=True, check=True)
            disassembly = result.stdout.decode("utf-8", errors="replace")
            classes.append({"name": name, "sha256": hashlib.sha256(payload).hexdigest()})
            for line in disassembly.splitlines():
                if re.search(r"\bnative\b.*\(", line):
                    natives.append({"class": name, "declaration": line.strip()})
                match = re.search(r"// (InterfaceMethod|Method|Field) ([^:\s]+):(\S+)", line)
                if not match or "." not in match[2]:
                    continue
                owner, member = match[2].rsplit(".", 1)
                if owner in owners:
                    continue
                description = member + ":" + match[3]
                group = fields if match[1] == "Field" else calls
                group.setdefault(owner, set()).add(description)
                if owner == "java/lang/Runtime" or member in ("forName", "loadClass", "loadLibrary", "load"):
                    dynamic.append({"class": name, "owner": owner, "member": description})
        print(json.dumps({"packageSha256": variant["sha256"], "classes": classes,
                          "externalMethods": {owner: sorted(members) for owner, members in sorted(calls.items())},
                          "externalFields": {owner: sorted(members) for owner, members in sorted(fields.items())},
                          "nativeDeclarations": natives, "dynamicCodeReferences": dynamic,
                          "resources": [{"name": name, "bytes": jar.getinfo(name).file_size} for name in jar.namelist()
                                        if not name.endswith("/") and not name.endswith(".class")]}, indent=2))


if __name__ == "__main__":
    main()
