# SPDX-License-Identifier: 0BSD
"""Validate the named THUG2 outfit's unweighted static scale parents for Blender pose space."""

import math


def validated_scales(manifest, read_influences):
    """Return only proved helper scales; unrelated rigs retain the importer's rigid-bind checks.

    THUG2 composition preserves its 50 source joint indices and appends one pure
    scale parent for each inherited body-shape adjustment. An identity edit rest
    plus an unanimated pose scale represents that parent exactly, without
    decomposing animated descendants or changing their supplied inverse binds.
    """
    metadata = [item for item in manifest.get("NativeMetadata", [])
                if item.get("kind") == "thug2_xbx_skater"]
    if not metadata:
        return {}
    if (len(metadata) != 1 or not isinstance(metadata[0].get("id"), str)
            or not metadata[0]["id"] or manifest.get("SourceKind") != "XbxScene"):
        raise ValueError("Invalid named THUG2 body-scale owner.")
    skeletons = manifest.get("Skeletons", [])
    if len(skeletons) != 1 or skeletons[0].get("BindMode") is not None:
        raise ValueError("Named THUG2 body scales require one ordinary source rig.")
    bones = skeletons[0].get("Bones", [])
    source_count = 50
    if len(bones) < source_count:
        raise ValueError("Named THUG2 body scales require all 50 source joints.")
    if len(bones) == source_count:
        return {}

    children = [[] for _ in bones]
    for index, bone in enumerate(bones):
        parent = bone.get("ParentIndex", -1)
        if type(parent) is not int or parent < -1 or parent >= len(bones) or parent == index:
            raise ValueError("Invalid THUG2 body-scale hierarchy.")
        if parent >= 0:
            children[parent].append(index)
    # This small source rig is checked independently of the generic importer's
    # historical parent-cycle fallback; a malformed scale path must not be moved.
    for index in range(len(bones)):
        seen = set()
        while index >= 0:
            if index in seen:
                raise ValueError("Cyclic THUG2 body-scale hierarchy.")
            seen.add(index)
            index = bones[index].get("ParentIndex", -1)

    scales = {}
    identity = (1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1)
    for index in range(source_count, len(bones)):
        bone = bones[index]
        if (len(children[index]) != 1 or children[index][0] >= source_count
                or bone.get("ParentIndex", -1) >= source_count
                or bone.get("NativeChecksum", 0) != 0
                or bone.get("Name") != bones[children[index][0]].get("Name", "") + "__body_scale"
                or tuple(bone.get("InverseBindMatrix", [])) != identity):
            raise ValueError("An appended THUG2 joint is not a static body-scale parent.")
        matrix = bone.get("LocalTransform", [])
        if (len(matrix) != 16 or not all(isinstance(x, (int, float)) and math.isfinite(x) for x in matrix)
                or any(matrix[i] != identity[i] for i in range(16) if i not in (0, 5, 10))
                or any(matrix[i] <= 0 for i in (0, 5, 10))):
            raise ValueError("A THUG2 body-scale parent is not a positive diagonal scale.")
        scales[index] = tuple(matrix[i] for i in (0, 5, 10))

    for animation in manifest.get("Animations", []):
        for channel in animation.get("Channels", []):
            if channel.get("SkeletonIndex") == 0 and channel.get("BoneIndex") in scales:
                raise ValueError("THUG2 body-scale parents must remain unanimated.")
    for mesh in manifest.get("Meshes", []):
        for primitive in mesh.get("Primitives", []):
            skin = primitive.get("Skin")
            if not skin or skin.get("SkeletonIndex") != 0:
                raise ValueError("Named THUG2 outfit geometry must address its source rig.")
            palette = skin.get("InverseBindMatrices")
            if (palette is None or len(palette) != len(bones)
                    or any(tuple(palette[index]) != identity for index in scales)):
                raise ValueError("THUG2 body-scale geometry must retain its explicit inverse-bind palette.")
            influences = read_influences(skin)
            if not influences:
                raise ValueError("THUG2 body-scale geometry has no source influences.")
            for row in influences:
                if any(weight > 0 and joint in scales for joint, weight in zip(row[:4], row[4:])):
                    raise ValueError("THUG2 body-scale parents must remain unweighted.")
    return {0: scales}
