# SPDX-License-Identifier: 0BSD
"""Pack editable console shader inputs alongside the connected surface."""
import os
import tempfile

import bpy


def _packed_image(data, name):
    # The source PNG already contains decoded channel bytes. Packing that PNG directly
    # avoids Blender's display transform, generated-image encoding and alpha synthesis.
    fd, path = tempfile.mkstemp(prefix="nmt-source-image-", suffix=".png")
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


def retain_p8_ps3_terrain_lighting(material, source, read_bytes, image_cache):
    frame = _sampler_frame(material, source, read_bytes, "DiffuseTerrain3 ambient and shadow", "961C0A84",
                           "Project 8 PS3 | DiffuseTerrain3 | ambient and shadow inputs (mip 0)",
                           image_cache=image_cache, connect_uvs=True)
    frame["technique"] = 15
    tree = material.node_tree
    active = tree.nodes.active
    samplers = {node["uv_input"]: node for node in tree.nodes
                if node.parent == frame and node.bl_idname == "ShaderNodeTexImage"}

    shadow_floor = tree.nodes.new("ShaderNodeVectorMath")
    shadow_floor.parent = frame
    shadow_floor.name = shadow_floor.label = "Shadow RGB floor"
    shadow_floor.location = (560, -330)
    shadow_floor.select = False
    shadow_floor.operation = "MAXIMUM"
    shadow_floor.inputs[1].default_value = (0.3, 0.3, 0.3)
    tree.links.new(samplers[6].outputs["Color"], shadow_floor.inputs[0])

    lighting = tree.nodes.new("ShaderNodeVectorMath")
    lighting.parent = frame
    lighting.name = lighting.label = "Ambient × shadow RGB"
    lighting.location = (820, 0)
    lighting.select = False
    lighting.operation = "MULTIPLY"
    tree.links.new(samplers[5].outputs["Color"], lighting.inputs[0])
    tree.links.new(shadow_floor.outputs["Vector"], lighting.inputs[1])
    tree.nodes.active = active


def retain_p8_xen_vertex_color(material, source, read_bytes, image_cache, color_layer):
    tree = material.node_tree
    active = tree.nodes.active
    frame = tree.nodes.new("NodeFrame")
    decal = source.get("Decal")
    shader = "Decal" if decal is not None else "VertexColorOnly"
    frame.name = shader + " inputs"
    frame.label = "Project 8 Xbox 360 | " + shader + " | source channels (mip 0)"
    frame["material_checksum"] = source["MaterialChecksum"]
    frame["shader_checksum"] = "2BE4DCB2" if decal is not None else "A61354DB"
    if decal is not None:
        frame["uses_vertex_alpha"] = False
        frame["m_bias_property"] = [float(value) for value in decal["BiasProperty"]]
        frame["material_render_state_words"] = " ".join(f"{word:08X}" for word in decal["RenderState"])
        frame["sampler_override_words"] = " ".join(f"{word:08X}" for word in decal["SamplerOverrides"])
    if source.get("TextureFetch"):
        frame["xenos_texture_fetch"] = source["TextureFetch"]
    has_uv = source.get("HasAuthoredUv0", True)
    frame["authored_uv0_on_every_draw"] = has_uv
    if not has_uv:
        frame.label += " | UV0 unavailable"
    frame.location = (0, -900)
    frame.select = False

    def add(kind, name, x, y):
        node = tree.nodes.new(kind)
        node.parent = frame
        node.name = node.label = name
        node.location = (x, y)
        node.select = False
        return node

    texture = add("ShaderNodeTexImage", "m_sampPass0Diffuse (s0)", 200, 0)
    path = source["PngPath"]
    if path not in image_cache:
        image_cache[path] = _packed_image(read_bytes(path), "Xbox 360 " + source["TextureChecksum"])
    texture.image = image_cache[path]
    vertex = add("ShaderNodeVertexColor", "Vertex color", 200, -320)
    vertex.layer_name = color_layer
    multiplier = source["Pass0Color"]
    rgb = add("ShaderNodeCombineXYZ", "m_psPass0Color RGB", 440, -480)
    for i in range(3):
        rgb.inputs[i].default_value = multiplier[i]
    alpha = add("ShaderNodeValue", "m_psPass0Color A", 440, -660)
    alpha.outputs[0].default_value = multiplier[3]

    if not has_uv:
        tree.nodes.active = active
        return
    uv = add("ShaderNodeUVMap", "UV0", 0, 0)
    uv.uv_map = "UVMap"
    tree.links.new(uv.outputs["UV"], texture.inputs["Vector"])

    for kind, output, factor, y in (("ShaderNodeVectorMath", "Color", rgb, 0),
                                    ("ShaderNodeMath", "Alpha", alpha, -250)):
        if decal is not None:
            # Decal's pixel instructions multiply the sample by the pass color before vertex RGB.
            # Its exported alpha uses the sample and pass alpha directly.
            modulate = add(kind, "Pass 0 Alpha" if output == "Alpha" else "Diffuse × pass color", 440, y)
            first_factor, second_factor = factor.outputs[0], vertex.outputs["Color"]
        else:
            modulate = add(kind, "Diffuse × vertex " + output, 440, y)
            first_factor, second_factor = vertex.outputs[output], factor.outputs[0]
        modulate.operation = "MULTIPLY"
        tree.links.new(texture.outputs[output], modulate.inputs[0])
        tree.links.new(first_factor, modulate.inputs[1])
        if decal is not None and output == "Alpha":
            continue
        result = add(kind, "Pass 0 " + output, 680, y)
        result.operation = "MULTIPLY"
        tree.links.new(modulate.outputs[0], result.inputs[0])
        tree.links.new(second_factor, result.inputs[1])
    tree.nodes.active = active


def _sampler_frame(material, source, read_bytes, template, shader, label, *, image_cache=None, connect_uvs=False):
    tree = material.node_tree
    nodes = tree.nodes
    active = nodes.active
    frame = nodes.new("NodeFrame")
    frame.label = label
    frame.name = template + " inputs"
    frame["material_checksum"] = source["MaterialChecksum"]
    frame["shader_checksum"] = shader
    frame.location = (min((n.location.x for n in nodes if n != frame), default=0.0), -900.0)
    frame.select = False
    loaded = {} if image_cache is None else image_cache
    for index, sampler in enumerate(source["Samplers"]):
        role = sampler["Name"]
        face = sampler.get("Face")
        unit = sampler["TextureUnit"]
        checksum = sampler["Checksum"]
        node = nodes.new("ShaderNodeTexImage")
        node.parent = frame
        node.location = (260, -330 * index) if connect_uvs else (270 * (index % 3), -330 * (index // 3))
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
        if connect_uvs:
            uv_name = f"UV{sampler['UvInput']}"
            uv = nodes.new("ShaderNodeUVMap")
            uv.parent = frame
            uv.location = (0, -330 * index)
            uv.name = uv.label = uv_name
            uv.uv_map = uv_name
            uv.select = False
            tree.links.new(uv.outputs["UV"], node.inputs["Vector"])
    nodes.active = active
    return frame
