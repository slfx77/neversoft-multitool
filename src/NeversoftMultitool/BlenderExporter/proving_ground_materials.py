# SPDX-License-Identifier: 0BSD
"""Pack editable Proving Ground PS3 sampler inputs alongside the connected surface."""
import os
import tempfile

import bpy


def _packed_image(data, name):
    # The source PNG already contains decoded channel bytes. Packing that PNG directly
    # avoids Blender's display transform, generated-image encoding and alpha synthesis.
    fd, path = tempfile.mkstemp(prefix="nmt-ps3-image-", suffix=".png")
    try:
        with os.fdopen(fd, "wb") as stream:
            stream.write(data)
        image = bpy.data.images.load(path, check_existing=False)
        image.name = name
        image.colorspace_settings.name = "Non-Color"
        image.alpha_mode = "CHANNEL_PACKED"
        try:
            image.pack(data=data, data_len=len(data))
        except (TypeError, AttributeError):
            image.pack()
        if image.packed_file is None:
            raise RuntimeError(f"Could not retain the source PNG for {name}")
        image.filepath = "//" + name + ".png"
        return image
    finally:
        os.remove(path)


def retain_water_inputs(material, source, read_bytes):
    material["WaterCubeRefraction"] = {
        name: values[0] if len(values) == 1 else values
        for name, values in source["Parameters"].items()
    }
    _sampler_frame(material, source, read_bytes, "WaterCubeRefraction", "2858C985",
                   "WaterCubeRefraction | PS3 source images (mip 0)")


def retain_skin_layers(material, source, read_bytes):
    _sampler_frame(material, source, read_bytes, "SkinShader_VertexColor_Pass1_Pass2_Pass3", "E577E1E5",
                   "PS3 diffuse layers | source channels (mip 0)")


def _sampler_frame(material, source, read_bytes, template, shader, label):
    nodes = material.node_tree.nodes
    active = nodes.active
    frame = nodes.new("NodeFrame")
    frame.label = label
    frame.name = template + " inputs"
    frame["material_checksum"] = source["MaterialChecksum"]
    frame["shader_checksum"] = shader
    frame.location = (min((n.location.x for n in nodes if n != frame), default=0.0), -900.0)
    frame.select = False
    loaded = {}
    for index, sampler in enumerate(source["Samplers"]):
        role = sampler["Name"]
        face = sampler.get("Face")
        unit = sampler["TextureUnit"]
        checksum = sampler["Checksum"]
        node = nodes.new("ShaderNodeTexImage")
        node.parent = frame
        node.location = (270 * (index % 3), -330 * (index // 3))
        node.width = 240
        node.label = f"{role} {face or ''} | unit {unit}".strip()
        node.name = f"{role} {face}".strip() if face else role
        node["texture_unit"] = unit
        node["texture_checksum"] = checksum
        if face:
            node["cube_face"] = face
        if "UvInput" in sampler:
            uv_input = sampler["UvInput"]
            node["uv_input"] = uv_input
            node.label = f"{role} | unit {unit} | UVIn {uv_input}"
        path = sampler.get("PngPath")
        if path:
            if path not in loaded:
                name = f"PS3 {checksum}" + (f" {face}" if face else "")
                loaded[path] = _packed_image(read_bytes(path), name)
            node.image = loaded[path]
        node.select = False
    nodes.active = active
