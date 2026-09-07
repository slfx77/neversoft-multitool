"""Decode source-bound THAW key-time tables without running Java or gameplay.

i.a(int,int[],int,short,short[]) addresses channel-major signed short/packed
signed-byte records. a.a(int,int) supplies table[6] modulo time and step/linear
selection; THAW.run -> i.a(long,r) -> k.a(int,int) supplies milliseconds.
This census decodes key values only; it does not execute target mutations.
"""
import argparse
import json
from pathlib import Path

from render_thaw_container import Renderer, binding
from resolve_thaw_graph import resolved


def table(node):
    values = node["values"]
    assert node["type"] == 21 and len(values) >= 7
    keys, tracks, components, storage, fraction, interpolation, period = values[:7]
    assert keys > 0 and tracks > 0 and components in range(1, 5) and storage in (1, 2)
    assert fraction in range(17) and interpolation in (0, 1) and period >= 0
    value_bytes = keys * tracks * components * storage
    assert len(values) == 7 + keys + (value_bytes + 1) // 2
    times = values[7:7 + keys]
    assert times[0] >= 0 and all(a < b for a, b in zip(times, times[1:]))
    assert period == 0 or period > times[-1]
    data = values[7 + keys:]
    channels = []
    for track in range(tracks):
        frames = []
        for key in range(keys):
            components_out = []
            for component in range(components):
                position = (track * keys + key) * components + component
                if storage == 2:
                    value = data[position]
                else:
                    shift = ((~position) & 1) * 8
                    value = (data[position // 2] >> shift) & 255
                    if value >= 128:
                        value -= 256
                components_out.append(value)
            frames.append(components_out)
        channels.append(dict(index=track, keyValues=frames))
    return dict(binding=binding(node), keyCount=keys, trackCount=tracks, components=components,
                storageBytes=storage, fractionalBits=fraction, interpolation=interpolation, periodMilliseconds=period,
                keyMilliseconds=times, channels=channels,
                unusedPackedTailByte=(data[-1] & 255) if value_bytes % 2 else None)


def inspect(first):
    report, readers = resolved(first, return_readers=True)
    helper = Renderer(readers, 1, 1)
    selected, actions = {}, []
    # h.m(): the 32 skater sequence tables are member18 roots16..47;
    # i.a(short,int,h) changes all seven track objects to that chosen table.
    skater = readers[18]
    assert len(skater.roots) >= 48
    sequence_bindings = []
    for sequence, root in enumerate(skater.roots[16:48]):
        parsed = table(root)
        assert parsed["trackCount"] == 7
        selected[(root["memberIndex"], root["index"])] = parsed
        sequence_bindings.append(dict(index=sequence, table=binding(root)))
    for _, reader in sorted(readers.items()):
        for node in reader.nodes:
            if node["type"] != 20:
                continue
            fields = helper.fields(node)
            target = helper.target(fields["e.b"])
            source = helper.target(fields["a.h"])
            parsed = table(source)
            selected[(source["memberIndex"], source["index"])] = parsed
            channel = fields["a.e"]["value"]
            assert 0 <= channel < parsed["trackCount"]
            actions.append(dict(binding=binding(node), target=binding(target) if target else None,
                                targetType=target["type"] if target else None, propertyId=fields["e.f"]["value"],
                                rawEnabled=fields["e.enabled"]["value"], trackIndex=channel, table=binding(source)))
    # h.m() creation order is0,1,2,3,5,4,6; array positions remain explicit.
    roots = [2, 4, 6, 5, 3, 6, 7]
    parts = []
    for part in range(7):
        action = helper.fields(skater.roots[9 + part])
        bank = skater.roots[roots[part]]
        assert bank["type"] == 10 and action["e.f"]["value"] == 7
        frames = helper.target(helper.fields(bank)["s.m"])["values"]
        count = len(frames) // 8
        for sequence in sequence_bindings:
            decoded = selected[(sequence["table"]["memberIndex"], sequence["table"]["nodeIndex"])]["channels"][action["a.e"]["value"]]["keyValues"]
            # The property setter normalizes by bank count. Raw values can
            # exceed the smaller 46-frame bank; another track uses an authored
            # additional frame range in a shared bank. Parts remain numbered.
            assert all(len(value) == 1 and value[0] >= 0 for value in decoded)
        parts.append(dict(index=part, bank=binding(bank), action=binding(skater.roots[9 + part]),
                          trackIndex=action["a.e"]["value"], positiveDirectionFrameOffset=count // 2))
    return dict(profile=report["profile"], loaderSha256=report["classSha256"], joinedSha256=report["joinedSha256"],
                timeUnit="milliseconds", actions=actions, skaterSequences=sequence_bindings,
                skaterParts=parts, skaterCreationOrder=[0, 1, 2, 3, 5, 4, 6], tables=list(selected.values()),
                limitations="Key times/channel values only. Native target setters, instance visibility and action/layout mutations are not executed.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_zero", type=Path)
    args = parser.parse_args()
    print(json.dumps(inspect(args.game_zero), indent=2))
