"""Resolve audited THAW graph tables from static i.a(byte,bool,l) callers.

Read-only source/profile gate; no Java executes. --language-code is the native
selector (3..8), with 7 explicitly choosing members10/11 in both releases.
Every table lists ordered roots separately from local allocation slots.
"""
import argparse
import json
import io
import struct
from pathlib import Path

from inspect_thaw_graph import Reader, digest, members, report_node, graph_digest


PROFILES = {
    "01bde93501fb395c1a2278bcbc06240e409703350754be6bbd12b5d4550b632b": ("1.2.67", 42),
    "6fefd9d5c277118924b124f732bf14b484e2e6c6ed66f5e66d0ad520cd6d35ca": ("1.0.83", 41),
}


def maps(version, language):
    assert language in range(3, 9)
    newer = version == "1.2.67"
    ui = {3: 34 if newer else 33, 4: 35 if newer else 34, 5: 36 if newer else 35,
          6: 34 if newer else 33, 7: 10, 8: 37 if newer else 36}[language]
    game = {3: 38 if newer else 37, 4: 39 if newer else 38, 5: 40 if newer else 39,
            6: 38 if newer else 37, 7: 11, 8: 41 if newer else 40}[language]
    keys = [game, ui, 8, 4]
    if newer:
        keys.append(33)
    keys += [9, 1, 2, 3, 22, None, 15, 16, 14, 17, 19, 18, 7, 12, 13,
             24, 25, 26, 27, 28, 29, 20, 21, 32, 23, 5, 6, 31, 0, 30]
    dependencies = {2: [3, 4], 9: [ui, 33] if newer else [ui], 22: [3, 8, game],
                    16: [3, 4, 9], 25: [19], 27: [19], 29: [19],
                    30: [3, 4, 8, 33] if newer else [3, 4, 8]}
    for index in (7, 12, 13, 14, 15, 17, 20, 21, 31, 32):
        dependencies[index] = [3, 4, 8, 9, game]
    return keys, dependencies


class ResolvedReader(Reader):
    def __init__(self, raw, member, external, owners):
        super().__init__(raw, external, extended=True)
        self.member = member
        self.external_owners = owners

    def object(self, kind=0, typed=True):
        reference_index = len(self.references)
        result = super().object(kind, typed)
        reference = self.references[reference_index]
        if reference["scope"] == "new":
            result["memberIndex"] = self.member
        reference["memberIndex"] = (result["memberIndex"] if result else
                                    self.external_owners[reference["tag"] - 2] if reference["scope"] == "external" else None)
        return result


def resolved_digest(reader, tables):
    """Base typed-field digest plus every explicit cross-member binding."""
    output = io.BytesIO(bytes.fromhex(graph_digest(reader.header, reader.roots, reader.nodes, reader.references)))
    output.seek(0, 2)
    def integer(value): output.write(struct.pack("<i", value))
    def binding(node):
        integer(node["memberIndex"] if node else -1); integer(node["index"] if node else -1)
    for root in reader.roots: binding(root)
    for node in reader.nodes:
        integer(node.get("paletteMemberIndex", -1)); integer(node.get("templateMemberIndex", -1))
        for field in node.get("nativeFields", []):
            integer(field["memberIndex"] if field["memberIndex"] is not None else -1)
    for reference in reader.references:
        integer(reference["memberIndex"] if reference["memberIndex"] is not None else -1)
    integer(len(tables))
    for table in tables:
        integer(table["memberIndex"]); integer(table["flatRootStart"]); integer(len(table["roots"]))
        for root in table["roots"]:
            integer(root["memberIndex"] if root else -1); integer(root["nodeIndex"] if root else -1)
    return digest(output.getvalue())


def resolved(first, language=7, return_readers=False):
    joined, entries = members(first)
    class_sha = digest((first.parent / "i.class").read_bytes())
    assert class_sha in PROFILES, "Unknown static loader profile"
    version, expected_members = PROFILES[class_sha]
    assert len(entries) == expected_members, "Wrong graph bundle/profile pairing"
    keys, dependency_map = maps(version, language)
    readers, visiting, tables = {}, set(), {}

    def binding(node):
        return dict(memberIndex=node["memberIndex"], nodeIndex=node["index"]) if node else None

    def load(index):
        if index in readers:
            return readers[index]
        assert index not in visiting, "External table cycle"
        visiting.add(index)
        external, external_owners, table_info = [], [], []
        for member in dependency_map.get(index, []):
            dependency = load(member)
            table_info.append(dict(memberIndex=member, flatRootStart=len(external),
                                   roots=[binding(root) for root in dependency.roots]))
            external += dependency.roots
            external_owners += [root["memberIndex"] if root else member for root in dependency.roots]
        reader = ResolvedReader(entries[index][1], index, external, external_owners)
        reader.graph()
        refs = {reference["offset"]: reference for reference in reader.references}
        for node in reader.nodes:
            for field in node.get("nativeFields", []):
                field["memberIndex"] = refs[field["offset"]]["memberIndex"] if field["storage"] == "object reference" and field["nodeIndex"] is not None else None
        visiting.remove(index)
        readers[index], tables[index] = reader, table_info
        return reader

    reports = []
    for index, (offset, raw) in enumerate(entries):
        reader = load(index)
        report = dict(member=index, offset=offset, bytes=len(raw), sha256=digest(raw), header=reader.header,
                      rootBindings=[binding(root) for root in reader.roots], externalTables=tables[index],
                      references=reader.references, nodes=[report_node(node) for node in reader.nodes])
        # A canonical independent golden includes all typed fields and absolute
        # member/node bindings, with raw bytes represented by exact SHA/length.
        report["decodedDigest"] = resolved_digest(reader, tables[index])
        reports.append(report)
    result = dict(profile=version, classSha256=class_sha, joinedSha256=digest(joined), languageCode=language,
                  resourceKeys=keys, members=reports,
                  images=sum("pngBytes" in node for report in reports for node in report["nodes"]))
    return (result, readers) if return_readers else result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_zero", type=Path)
    parser.add_argument("--language-code", type=int, choices=range(3, 9), default=7)
    args = parser.parse_args()
    print(json.dumps(resolved(args.game_zero, args.language_code), indent=2))
