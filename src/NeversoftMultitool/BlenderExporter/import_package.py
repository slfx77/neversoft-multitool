# SPDX-License-Identifier: 0BSD
"""Import a NeversoftMultitool stdin blend export payload and save a .blend file."""

import json
import hashlib
import io
import math
import os
import re
import runpy
import struct
import sys
import zipfile
from array import array

import bpy
from mathutils import Matrix, Quaternion, Vector


VERTEX_STRUCT = struct.Struct("<12f")
UV_STRUCT = struct.Struct("<2f")
INDEX_STRUCT = struct.Struct("<i")
# 4 joint indices (int32) + 4 weights (float32), parallel to vertex buffer.
SKIN_STRUCT = struct.Struct("<4i4f")
# Animation buffers are flat little-endian float32 arrays; size is implicit
# from ValueStride × KeyCount in the manifest.
ANIM_FLOAT_STRUCT = struct.Struct("<f")
# Parallel-to-vertex PS1 UV animation payload:
# uVel, vVel, frequency, enabled, uAmp, uPhase, vAmp, vPhase, width, height.
WIBBLE_STRUCT = struct.Struct("<10f")
# Parallel-to-vertex morph-target position delta.
MORPH_DELTA_STRUCT = struct.Struct("<3f")

# Set on every object whose primitive carried morph targets; carries the IR mesh
# index so the weights track — which addresses a MESH, not a primitive — can find
# every object built from that mesh.
_MORPH_MESH_INDEX_PROPERTY = "neversoft_morph_mesh_index"
_JOINT_LOCAL_BIND_MODE = "FlatJointLocalIdentityInverseBindV1"

_PSX_COLOUR_PULSE_ATTRIBUTE = "neversoft_psx_colour_pulse_channel"
_PSX_COLOUR_PULSE_GROUP = "Neversoft PSX Colour Pulses"

# Source data is glTF-style Y-up (PS2 worldzones are emitted with Y as height,
# X/Z forming the ground plane). Blender uses Z-up natively, so each imported
# node's world transform is pre-multiplied by this matrix:
#   X_blender = X_source
#   Y_blender = -Z_source
#   Z_blender = Y_source
# Equivalent to a +90 deg rotation about the X axis.
Y_UP_TO_Z_UP = Matrix((
    (1.0, 0.0, 0.0, 0.0),
    (0.0, 0.0, -1.0, 0.0),
    (0.0, 1.0, 0.0, 0.0),
    (0.0, 0.0, 0.0, 1.0),
))

# PSX geometry arrives in raw model units (the converter's /2.25 world space):
# a human character spans ~90 units and a big super like Doc Ock ~470, so at
# Blender's default 1 unit = 1 m they overflow the viewport and its 1000 m clip.
# Bake ONE uniform downscale into the single root matrix that orients BOTH the
# armature world and the mesh-node world, so mesh, bones, and pose-bone
# translation channels all shrink together (a mathematically exact similarity —
# proportions and animation are preserved). ~90 units -> ~1.8 m; ~470 -> ~9.4 m.
_PSX_IMPORT_SCALE = 0.02


def _root_matrix(manifest):
    """The matrix that lifts a source rig from its Y-up space into Blender's
    Z-up world. PSX sources additionally get the uniform metres-normalising
    downscale baked in; every other source (THAW/PS2/Xbox/RW) keeps the bare
    Y_UP_TO_Z_UP so its .blend output is byte-identical to before."""
    if manifest.get("SourceKind", "") == "Psx":
        return Matrix.Scale(_PSX_IMPORT_SCALE, 4) @ Y_UP_TO_Z_UP
    return Y_UP_TO_Z_UP


def _input_args():
    if "--" in sys.argv:
        args = sys.argv[sys.argv.index("--") + 1 :]
    else:
        args = sys.argv[1:]
    if not args:
        raise RuntimeError("Missing export payload argument after --")
    return args


def _load_package():
    args = _input_args()
    if args[0] == "--stdin-zip":
        data = sys.stdin.buffer.read()
        package = zipfile.ZipFile(io.BytesIO(data), "r")
        manifest = json.loads(package.read("manifest.json").decode("utf-8"))
        return manifest, package, None

    path = args[0]
    with open(path, "r", encoding="utf-8") as handle:
        manifest = json.load(handle)
    return manifest, None, os.path.dirname(os.path.abspath(path))


def _read_package_bytes(package, package_dir, relative_path):
    if not relative_path:
        return None
    normalized = relative_path.replace("\\", "/")
    if package is not None:
        try:
            return package.read(normalized)
        except KeyError:
            return None
    path = os.path.join(package_dir, normalized.replace("/", os.sep))
    if not os.path.exists(path):
        return None
    with open(path, "rb") as handle:
        return handle.read()


def _json(value):
    return json.dumps(value, separators=(",", ":"), sort_keys=True)


def _clear_scene():
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete()


def _ps2_alpha_fields(item):
    alpha = item.get("alpha")
    if alpha is None:
        return None
    alpha = int(alpha)
    alpha_byte = alpha & 0xFF
    return {
        "a": alpha_byte & 0x3,
        "b": (alpha_byte >> 2) & 0x3,
        "c": (alpha_byte >> 4) & 0x3,
        "d": (alpha_byte >> 6) & 0x3,
        "fix": (alpha >> 32) & 0xFF,
    }


def _ps2_material_alpha_fields(metadata):
    for item in metadata:
        if item.get("kind") != "ps2_gs":
            continue
        return _ps2_alpha_fields(item)
    return None


def _ps2_test_fields(item):
    test = item.get("test")
    if test is None:
        return None
    test = int(test)
    return {
        "ate": test & 0x1,
        "atst": (test >> 1) & 0x7,
        "aref": (test >> 4) & 0xFF,
        "afail": (test >> 12) & 0x3,
    }


def _ps2_alpha_test_discards_color(test_fields):
    if not test_fields:
        return False
    if not test_fields["ate"] or test_fields["atst"] == 1:
        return False
    return test_fields["afail"] in (0, 2)


def _ps2_alpha_mask_ref(test_fields):
    if not test_fields:
        return None
    aref = test_fields["aref"]
    if test_fields["atst"] == 6:
        aref = min(255, aref + 1)
    return aref


def _ps2_alpha_classification(item):
    """Decode the PS2 GS ALPHA register into a blend recipe.

    PS2 GS blend equation: Output = (A - B) * C / 0x80 + D.
    Field layout: A=bits[1:0], B=bits[3:2], C=bits[5:4], D=bits[7:6].
    A/B/D values: 0=Cs (source color), 1=Cd (destination color), 2=0 (zero).
    C values: 0=As (source alpha), 1=Ad (destination alpha), 2=FIX (constant).

    Common patterns:
      0x44 (A=0,B=1,C=0,D=1)  standard blend   (Cs-Cd)*As + Cd  =  Cs*As + Cd*(1-As)
      0x54 (A=0,B=1,C=1,D=1)  dst-alpha blend  (Cs-Cd)*Ad + Cd  =  Cs*Ad + Cd*(1-Ad)
      0x64 (A=0,B=1,C=2,D=1)  fixed blend     (Cs-Cd)*FIX + Cd =  Cs*(FIX/128) + Cd*(1-FIX/128)
      0x48 (A=0,B=2,C=0,D=1)  additive         (Cs-0)*As + Cd   =  Cs*As + Cd
      0x68 (A=0,B=2,C=2,D=1)  additive w/ FIX  (Cs-0)*FIX + Cd  =  Cs*FIX + Cd
      0x42 (A=2,B=0,C=0,D=1)  subtractive      (0-Cs)*As + Cd   =  Cd - Cs*As (clamped)
    """
    fields = _ps2_alpha_fields(item)
    if fields is None:
        return None
    a = fields["a"]
    b = fields["b"]
    c = fields["c"]
    d = fields["d"]
    if a == 0 and b == 2 and c in (0, 2) and d == 1:
        return "additive"
    if a == 2 and b == 0 and c in (0, 2) and d == 1:
        return "subtractive"
    # Standard alpha blend (Cs*As + Cd*(1-As)) only — `c` must be As (=0) so the
    # blend factor is per-pixel source alpha. Patterns like 0x54 (c=Ad,
    # destination-alpha blend) typically render opaque on PS2 because the
    # destination is opaque (e.g. grass over ground) and we can't sample
    # destination alpha in Blender; defer to the C# alpha-mode classification
    # for those cases.
    if a == 0 and b == 1 and c == 0 and d == 1:
        return "blend"
    if (
        a == 0
        and b == 1
        and c == 2
        and d == 1
        and fields["fix"] < _PS2_FIX_BLEND_OPAQUE_THRESHOLD
    ):
        return "blend"
    return None


def _metadata_blend_hint(metadata):
    hint = "opaque"
    alpha_ref = None
    for item in metadata:
        kind = item.get("kind")
        if kind == "rw_gs_alpha":
            if item.get("isAdditive"):
                return "additive", alpha_ref
            if item.get("isSubtractive"):
                return "subtractive", alpha_ref
            if item.get("isBlend"):
                hint = "blend"
        elif kind == "ps2_gs":
            test_fields = _ps2_test_fields(item)
            alpha_ref = _ps2_alpha_mask_ref(test_fields)
            if alpha_ref is None:
                alpha_ref = item.get("alphaRef")
            ps2_recipe = _ps2_alpha_classification(item)
            # PS2 ALPHA register definitively says blend mode → prefer that over
            # alpha-test mask classification. PS2 hardware does alpha test FIRST
            # (potentially discarding fully-empty pixels) then alpha-blends the
            # rest. For materials like water with ALPHA=0x44 + AREF=1, the alpha
            # test only discards alpha=0 pixels; the visual intent is alpha blend.
            if ps2_recipe in ("additive", "subtractive", "blend"):
                return ps2_recipe, alpha_ref
            # PS2 ALPHA is opaque-equivalent (0x00 / 0x0A / 0x1A). Check alpha
            # test for masking: TEST register bit 0 = ATE (Alpha Test Enable).
            if _ps2_alpha_test_discards_color(test_fields) and alpha_ref not in (None, 0):
                hint = "mask"
        elif kind == "ddm_blend":
            # The old blendMode key contains raw DDM flags. Bit 1 disables
            # culling; it is not a blend/cutoff declaration. Keep old packages
            # readable while preferring the source state in current packages.
            source_alpha = item.get("sourceAlphaMode")
            blend_mode = str(item.get("flags", item.get("blendMode")) or "").lower()
            if source_alpha == "Additive" or "add" in blend_mode or blend_mode in ("1", "3"):
                return "additive", alpha_ref
            if source_alpha == "Cutout":
                hint, alpha_ref = "mask", 149.0 / 255.0
            elif source_alpha == "AlphaBlend":
                hint = "blend"
            elif source_alpha == "Opaque":
                hint = "opaque"
            elif "sub" in blend_mode:
                return "subtractive", alpha_ref
            elif blend_mode not in ("", "0", "2", "opaque", "none"):
                hint = "blend"
        elif kind == "xbx_material":
            # PC/Xbox sort and alpha-cutoff fields are not sufficient evidence
            # of transparency in THAW worldzones. ModelDocument has already
            # combined texture alpha and pass blend state; trust AlphaMode —
            # EXCEPT for a baked pass-0 ADD blend (bakedRecipe), which gets the
            # emissive-additive shader: the baked texture carries its strength
            # in alpha (the PSX ABR-conversion convention). A baked SUBTRACT
            # deliberately stays on the plain alpha-blend recipe — the texture
            # is already black-with-luminance-alpha, and alpha-blending it IS
            # the darkening approximation (_build_subtractive_shader expects a
            # raw texture and must not run on baked input).
            if item.get("bakedRecipe") == "additive":
                return "additive", alpha_ref
    return hint, alpha_ref


_PSX_ADDITIVE_MATERIAL_SUFFIX = re.compile(r"__st[13](?:__2sided)?$", re.IGNORECASE)


def _is_psx_additive_material(material_name):
    """Return whether a PS1 material uses an additive ABR equation.

    ABR1 is B + F and ABR3 is B + F/4. The converted ABR3 texture already
    carries its quarter strength in alpha, just like the live viewer expects,
    so selecting the additive shader must not scale it a second time. Mixed
    STP/non-STP palettes carry a terminal ``__conditional`` marker because
    whole-material additive blending would incorrectly affect their ordinary
    opaque texels; leave those on the portable alpha recipe.
    """
    name = str(material_name or "")
    if "__conditional" in name.lower():
        return False
    return _PSX_ADDITIVE_MATERIAL_SUFFIX.search(name) is not None


_standard_material = runpy.run_path(os.path.join(os.path.dirname(__file__), "standard_material.py"))
_set_if_present = _standard_material["set_if_present"]
_clear_default_nodes = _standard_material["clear_default_nodes"]
_build_standard_shader = _standard_material["build_standard_shader"]


def _set_blend_method(material, method):
    # Eevee Next (Blender 4.2+) split blend_method into surface_render_method;
    # older Blender uses blend_method. Set both when present because recent
    # builds can expose both while only surface_render_method drives viewport
    # behavior.
    _set_if_present(material, "blend_method", method)
    _set_if_present(material, "surface_render_method", method)


_WRAP_MODE_MAP = {
    "Repeat": "REPEAT",
    "ClampToEdge": "EXTEND",
    "MirrorRepeat": "MIRROR",
    "ClampToBorder": "CLIP",
}


def _new_image_node(node_tree, image, label=None, wrap_u="Repeat", wrap_v="Repeat"):
    node = node_tree.nodes.new("ShaderNodeTexImage")
    node.image = image
    if label:
        node.label = label
    # Apply texture wrap mode from manifest. Blender's TEX_IMAGE node has a single
    # `extension` property that applies to both U and V; if the manifest says U
    # and V differ we pick whichever is non-Repeat (CLAMP wins) since the common
    # PS2 case is "both clamped or both repeated".
    mode = wrap_u if wrap_u != "Repeat" else wrap_v
    node.extension = _WRAP_MODE_MAP.get(mode, "REPEAT")
    return node


_PRINCIPLED_BASE_COLOR = "Base Color"
_PRINCIPLED_ALPHA = "Alpha"
_PS2_FIX_BLEND_OPAQUE_THRESHOLD = 96


def _configure_unlit_principled(node, color):
    """Configure a Principled BSDF so it renders as unlit (texture color shows
    through emission, lit contribution suppressed). PS2 game textures bake their
    own shading.

    Using Principled BSDF rather than a bare Emission node is important because
    Eevee Next's surface_render_method (DITHERED for alpha-clip, BLENDED for
    alpha-blend) reads the `Alpha` input directly off Principled. A Mix Shader
    of Transparent+Emission does not expose alpha in a form Eevee's render
    method picks up reliably.
    """
    node.inputs[_PRINCIPLED_BASE_COLOR].default_value = (0.0, 0.0, 0.0, 1.0)
    if "Specular IOR Level" in node.inputs:
        node.inputs["Specular IOR Level"].default_value = 0.0
    elif "Specular" in node.inputs:
        node.inputs["Specular"].default_value = 0.0
    if "Metallic" in node.inputs:
        node.inputs["Metallic"].default_value = 0.0
    if "Roughness" in node.inputs:
        node.inputs["Roughness"].default_value = 1.0
    emission_input = node.inputs.get("Emission Color") or node.inputs.get("Emission")
    if emission_input is not None:
        emission_input.default_value = color
    if "Emission Strength" in node.inputs:
        node.inputs["Emission Strength"].default_value = 1.0
    if _PRINCIPLED_ALPHA in node.inputs:
        node.inputs[_PRINCIPLED_ALPHA].default_value = color[3]


_VERTEX_COLOR_LAYER = "Color"


def _scalar_to_color_socket(node_tree, scalar_socket):
    """Convert a scalar value socket into a 3-channel color socket so it can be
    fed into a MixRGB Color input."""
    combine = node_tree.nodes.new("ShaderNodeCombineColor")
    combine.mode = "RGB"
    node_tree.links.new(scalar_socket, combine.inputs["Red"])
    node_tree.links.new(scalar_socket, combine.inputs["Green"])
    node_tree.links.new(scalar_socket, combine.inputs["Blue"])
    return combine.outputs["Color"]


def _multiply_floats(node_tree, *sockets):
    """Multiply 2+ scalar sockets together via chained ShaderNodeMath nodes."""
    if len(sockets) < 2:
        raise ValueError("_multiply_floats needs at least 2 sockets")
    current = sockets[0]
    for nxt in sockets[1:]:
        node = node_tree.nodes.new("ShaderNodeMath")
        node.operation = "MULTIPLY"
        node_tree.links.new(current, node.inputs[0])
        node_tree.links.new(nxt, node.inputs[1])
        current = node.outputs["Value"]
    return current


def _ps2_modulate_color(node_tree, color_a_socket, color_b_socket):
    """PS2 GS MODULATE TFX (per-channel): out = clamp((Cv * Ct) >> 7, 0, 255).

    In normalized [0,1] space this is `clamp(2 * Cv * Ct, 0, 1)`. Reference:
    `pcsx2/GS/Renderers/SW/GSDrawScanlineCodeGenerator.all.cpp:198` —
    `modulate16<1>` is `psllw a, 2; pmulhw a, f` which on u8-in-u16 inputs
    computes `(a << 2) * f >> 16 = a * f / 16384`. With `f` loaded as
    `value << 7` (so 0..255 maps to 0..32640), the high 16 bits give
    `a*f/128` — exactly the GS `(Cv*Ct)>>7` formula.

    Implementation: `MixRGB(MULTIPLY)` then `MixRGB(ADD)` to itself, both
    with Clamp Result so values >1 saturate (matching PS2 hardware).
    """
    multiply = node_tree.nodes.new("ShaderNodeMixRGB")
    multiply.blend_type = "MULTIPLY"
    multiply.inputs["Fac"].default_value = 1.0
    multiply.use_clamp = True
    node_tree.links.new(color_a_socket, multiply.inputs["Color1"])
    node_tree.links.new(color_b_socket, multiply.inputs["Color2"])

    double_clamp = node_tree.nodes.new("ShaderNodeMixRGB")
    double_clamp.blend_type = "ADD"
    double_clamp.inputs["Fac"].default_value = 1.0
    double_clamp.use_clamp = True
    node_tree.links.new(multiply.outputs["Color"], double_clamp.inputs["Color1"])
    node_tree.links.new(multiply.outputs["Color"], double_clamp.inputs["Color2"])
    return double_clamp.outputs["Color"]


def _ps2_modulate_alpha(node_tree, alpha_a_socket, alpha_b_socket):
    """PS2 GS MODULATE alpha (TCC=1): same `clamp(2 * Cv_a * Ct_a, 0, 1)`.

    Visible knock-on effects of getting this right (vs naive Cv*Ct):
    - Shadow surfaces with VC.alpha=0.65 stop dithering: 2*0.65*1.0 → clamp 1.0.
    - Foliage/decals with mid texture alpha render solid: 2*0.5*1.0 → clamp 1.0.
    Both match how they look on PS2 hardware.
    """
    mul = node_tree.nodes.new("ShaderNodeMath")
    mul.operation = "MULTIPLY"
    mul.use_clamp = False
    node_tree.links.new(alpha_a_socket, mul.inputs[0])
    node_tree.links.new(alpha_b_socket, mul.inputs[1])

    double_clamp = node_tree.nodes.new("ShaderNodeMath")
    double_clamp.operation = "MULTIPLY"
    double_clamp.use_clamp = True  # clamps result to [0,1]
    node_tree.links.new(mul.outputs["Value"], double_clamp.inputs[0])
    double_clamp.inputs[1].default_value = 2.0
    return double_clamp.outputs["Value"]


def _wire_unlit_texture(
    node_tree,
    principled,
    tex,
    *,
    invert_color=False,
    alpha_source="alpha",
    premultiply_alpha=True,
    alpha_scale=1.0,
    color_scale=1.0,
    alpha_cutoff=None,
    use_vertex_alpha=True,
):
    """Wire a TEX_IMAGE to a Principled BSDF in unlit mode, modulating by the
    mesh's vertex colors so PS2 GS TFX=MODULATE (Cv * Tx) renders correctly.

    Three key parameters:

    * `invert_color` (subtractive): inverts (color * VC) before emission so
      bright source texels darken the destination via standard alpha blend.
    * `alpha_source` selects how the Alpha input is derived:
         "alpha"      - TEX.Alpha * VC.Alpha (default; opaque/mask/blend with
                        real alpha channel)
         "luminance"  - TEX.luminance * VC.Alpha (subtractive, or blend/additive
                        textures with chroma-key transparency)
         "opaque"     - alpha is fixed to 1.0
         "constant"   - alpha is a fixed scalar (PS2 C=FIX with no alpha test)
         "constant_coverage" - fixed scalar gated by TEX.Alpha coverage, ignoring
                        VC.Alpha (PS2 C=FIX plus alpha-test cutout)
    * `premultiply_alpha`: if True, pre-multiplies emission color by the final
      Alpha. Required for opaque/mask/blend/additive because Blender's Principled
      BSDF emits Emission Color *independently* of Alpha (so transparent texels
      otherwise still show their authored color). Should be False for the
      subtractive recipe: that recipe relies on the standard alpha-over BLEND
      formula `(1-Cs)*alpha + dst*(1-alpha)` to approximate `Cd - Cs*As`, and
      pre-multiplying the inverted color collapses bright pixels back to mid-tone.

    Topology summary:
        TEX.Color * VC.Color [-> Invert if subtractive] -> color_source
        alpha_source         -> Alpha (Math.Multiply chain)
        color_source [* alpha_as_color if premultiply] -> Emission Color
    """
    vc = node_tree.nodes.new("ShaderNodeVertexColor")
    vc.layer_name = _VERTEX_COLOR_LAYER

    color_mul = node_tree.nodes.new("ShaderNodeMixRGB")
    color_mul.blend_type = "MULTIPLY"
    color_mul.inputs["Fac"].default_value = 1.0
    node_tree.links.new(tex.outputs["Color"], color_mul.inputs["Color1"])
    node_tree.links.new(vc.outputs["Color"], color_mul.inputs["Color2"])

    color_source = color_mul.outputs["Color"]
    if invert_color:
        invert = node_tree.nodes.new("ShaderNodeInvert")
        invert.inputs["Fac"].default_value = 1.0
        node_tree.links.new(color_source, invert.inputs["Color"])
        color_source = invert.outputs["Color"]

    if color_scale != 1.0:
        scale_color = node_tree.nodes.new("ShaderNodeMixRGB")
        scale_color.blend_type = "MULTIPLY"
        scale_color.inputs["Fac"].default_value = 1.0
        scale_color.inputs["Color2"].default_value = (color_scale, color_scale, color_scale, 1.0)
        node_tree.links.new(color_source, scale_color.inputs["Color1"])
        color_source = scale_color.outputs["Color"]

    # Alpha source:
    alpha_value = None
    if alpha_source == "luminance":
        rgb_to_bw = node_tree.nodes.new("ShaderNodeRGBToBW")
        node_tree.links.new(tex.outputs["Color"], rgb_to_bw.inputs["Color"])
        alpha_value = (
            _multiply_floats(node_tree, rgb_to_bw.outputs["Val"], vc.outputs["Alpha"])
            if use_vertex_alpha
            else rgb_to_bw.outputs["Val"]
        )
    elif alpha_source == "opaque":
        alpha_value = None
    elif alpha_source == "constant":
        value = node_tree.nodes.new("ShaderNodeValue")
        value.outputs["Value"].default_value = alpha_scale
        alpha_value = value.outputs["Value"]
    elif alpha_source == "constant_coverage":
        value = node_tree.nodes.new("ShaderNodeValue")
        value.outputs["Value"].default_value = alpha_scale
        if "Alpha" in tex.outputs:
            coverage = tex.outputs["Alpha"]
            if alpha_cutoff is not None and alpha_cutoff > 0.0:
                compare = node_tree.nodes.new("ShaderNodeMath")
                compare.operation = "GREATER_THAN"
                node_tree.links.new(coverage, compare.inputs[0])
                compare.inputs[1].default_value = alpha_cutoff
                coverage = compare.outputs["Value"]
            alpha_value = _multiply_floats(node_tree, value.outputs["Value"], coverage)
        else:
            alpha_value = value.outputs["Value"]
    else:
        if "Alpha" in tex.outputs:
            alpha_value = (
                _multiply_floats(node_tree, tex.outputs["Alpha"], vc.outputs["Alpha"])
                if use_vertex_alpha
                else tex.outputs["Alpha"]
            )
        else:
            alpha_value = vc.outputs["Alpha"] if use_vertex_alpha else None

    if alpha_value is not None and alpha_scale != 1.0 and alpha_source not in ("constant", "constant_coverage"):
        scale_alpha = node_tree.nodes.new("ShaderNodeMath")
        scale_alpha.operation = "MULTIPLY"
        scale_alpha.use_clamp = True
        node_tree.links.new(alpha_value, scale_alpha.inputs[0])
        scale_alpha.inputs[1].default_value = alpha_scale
        alpha_value = scale_alpha.outputs["Value"]

    if premultiply_alpha and alpha_value is not None:
        # Pre-multiply emission color by the final alpha so transparent texels
        # emit nothing. Blender's Principled BSDF adds Emission on top of the
        # BSDF lobes and bypasses the Alpha input entirely; without this gate,
        # Alpha=0 pixels still show the texture color.
        alpha_color = _scalar_to_color_socket(node_tree, alpha_value)
        color_premul = node_tree.nodes.new("ShaderNodeMixRGB")
        color_premul.blend_type = "MULTIPLY"
        color_premul.inputs["Fac"].default_value = 1.0
        node_tree.links.new(color_source, color_premul.inputs["Color1"])
        node_tree.links.new(alpha_color, color_premul.inputs["Color2"])
        emission_color_socket = color_premul.outputs["Color"]
    else:
        emission_color_socket = color_source

    emission_input = principled.inputs.get("Emission Color") or principled.inputs.get("Emission")
    if emission_input is not None:
        node_tree.links.new(emission_color_socket, emission_input)

    if _PRINCIPLED_ALPHA in principled.inputs and alpha_value is not None:
        node_tree.links.new(alpha_value, principled.inputs[_PRINCIPLED_ALPHA])
    elif _PRINCIPLED_ALPHA in principled.inputs and alpha_source == "opaque":
        principled.inputs[_PRINCIPLED_ALPHA].default_value = 1.0


def _ps2_alpha_ref_to_coverage_cutoff(alpha_ref):
    if alpha_ref in (None, 0):
        return None
    try:
        ref = float(alpha_ref)
    except (TypeError, ValueError):
        return None
    if ref <= 0.0:
        return None
    # GS alpha-test references are integer 0..255 values. Use a half-step
    # threshold with Blender's GREATER_THAN node to approximate >= AREF.
    return max(0.0, min(1.0, (ref - 0.5) / 255.0))


def _multiply_textured_color(material, base_color, unlit, label):
    """Multiply the connected textured surface by its RGB factor, preserving its sampling and coverage."""
    tree = material.node_tree
    shader = next(node for node in tree.nodes if node.type == "BSDF_PRINCIPLED")
    color = ((shader.inputs.get("Emission Color") or shader.inputs["Emission"])
             if unlit else shader.inputs[_PRINCIPLED_BASE_COLOR])
    if not color.is_linked:
        # An untextured material already uses the authored factor as its socket value.
        return
    source = color.links[0].from_socket
    tint = tree.nodes.new("ShaderNodeMixRGB")
    tint.label = label
    tint.blend_type = "MULTIPLY"
    tint.inputs["Fac"].default_value = 1.0
    tint.inputs["Color2"].default_value = base_color
    tree.links.new(source, tint.inputs["Color1"])
    tree.links.new(tint.outputs["Color"], color)


def _build_opaque_shader(
    material,
    base_color,
    image,
    alpha_threshold=None,
    blend_recipe="opaque",
    unlit=True,
    wrap_u="Repeat",
    wrap_v="Repeat",
    constant_alpha=None,
    constant_alpha_ref=None,
    use_vertex_alpha=True,
):
    """Textured shader for opaque/mask/blend recipes."""
    nt = _clear_default_nodes(material)
    output = nt.nodes.new("ShaderNodeOutputMaterial")
    principled = nt.nodes.new("ShaderNodeBsdfPrincipled")
    if unlit:
        _configure_unlit_principled(principled, base_color)
        if constant_alpha is not None and _PRINCIPLED_ALPHA in principled.inputs:
            principled.inputs[_PRINCIPLED_ALPHA].default_value = constant_alpha
        if image is not None:
            tex = _new_image_node(nt, image, label="diffuse", wrap_u=wrap_u, wrap_v=wrap_v)
            # For BLEND recipe, if texture alpha is uniform but luminance varies,
            # use luminance as alpha so brightness-driven transparency works
            # (e.g. PS2 destination-alpha blend modes like 0x54 used for water,
            # puddles, and similar reflective overlays).
            if blend_recipe == "opaque":
                _wire_unlit_texture(nt, principled, tex, alpha_source="opaque", premultiply_alpha=False)
            elif constant_alpha is not None:
                alpha_source = "constant_coverage" if constant_alpha_ref not in (None, 0) else "constant"
                _wire_unlit_texture(
                    nt,
                    principled,
                    tex,
                    alpha_source=alpha_source,
                    alpha_scale=constant_alpha,
                    alpha_cutoff=_ps2_alpha_ref_to_coverage_cutoff(constant_alpha_ref),
                    use_vertex_alpha=use_vertex_alpha)
            elif blend_recipe == "blend" and _texture_has_uniform_alpha(image):
                _wire_unlit_texture(nt, principled, tex, alpha_source="luminance", use_vertex_alpha=use_vertex_alpha)
            else:
                _wire_unlit_texture(nt, principled, tex, use_vertex_alpha=use_vertex_alpha)
    else:
        principled.inputs[_PRINCIPLED_BASE_COLOR].default_value = base_color
        if _PRINCIPLED_ALPHA in principled.inputs:
            principled.inputs[_PRINCIPLED_ALPHA].default_value = base_color[3]
        if image is not None:
            tex = _new_image_node(nt, image, label="diffuse", wrap_u=wrap_u, wrap_v=wrap_v)
            nt.links.new(tex.outputs["Color"], principled.inputs[_PRINCIPLED_BASE_COLOR])
            if _PRINCIPLED_ALPHA in principled.inputs and "Alpha" in tex.outputs:
                nt.links.new(tex.outputs["Alpha"], principled.inputs[_PRINCIPLED_ALPHA])
    nt.links.new(principled.outputs["BSDF"], output.inputs["Surface"])

    if blend_recipe == "mask":
        _set_blend_method(material, "CLIP")
        if alpha_threshold is not None:
            try:
                material.alpha_threshold = max(0.0, min(1.0, float(alpha_threshold) / 255.0))
            except Exception:
                pass
    elif blend_recipe == "blend":
        _set_blend_method(material, "BLEND")
    else:
        _set_blend_method(material, "OPAQUE")


def _new_psp_ge_image_node(node_tree, image, wrap_u, wrap_v):
    """Independent repeat/clamp with exact portable base-level bilinear taps.

    Blender exposes one extension mode for BOTH image axes. A UV fract/half-
    texel clamp workaround either loses seam taps or fails at generated mips.
    Mixed axes therefore use four explicit Closest level-zero lookups. Native
    mip selection, 1/16 GE weights and byte-rounded filtering remain unapplied.
    """
    width, height = image.size
    mixed = {wrap_u, wrap_v} == {"Repeat", "ClampToEdge"}
    if not mixed or width < 1 or height < 1:
        texture = _new_image_node(node_tree, image, wrap_u=wrap_u, wrap_v=wrap_v)
        texture.name = texture.label = "PSP_TEXTURE"
        return texture

    group = bpy.data.node_groups.new("PSP base-level bilinear " + image.name, "ShaderNodeTree")
    group.interface.new_socket(name="Vector", in_out="INPUT", socket_type="NodeSocketVector")
    group.interface.new_socket(name="Color", in_out="OUTPUT", socket_type="NodeSocketColor")
    group.interface.new_socket(name="Alpha", in_out="OUTPUT", socket_type="NodeSocketFloat")

    def node(kind, name):
        result = group.nodes.new(kind)
        result.name = result.label = name
        return result

    def wire(value, socket):
        if isinstance(value, (int, float)):
            socket.default_value = value
        else:
            group.links.new(value, socket)

    def math_node(operation, name, *values):
        result = node("ShaderNodeMath", name)
        result.operation = operation
        for index, value in enumerate(values):
            wire(value, result.inputs[index])
        return result.outputs[0]

    inputs = node("NodeGroupInput", "PSP_SAMPLE_INPUT")
    split = node("ShaderNodeSeparateXYZ", "PSP_SAMPLE_UV")
    group.links.new(inputs.outputs["Vector"], split.inputs["Vector"])

    def axis(component, size, wrap):
        prefix = "PSP_" + component
        scaled = math_node("MULTIPLY", prefix + "_SCALED", split.outputs[component], size)
        texel = math_node("SUBTRACT", prefix + "_TEXEL", scaled, 0.5)
        lower = math_node("FLOOR", prefix + "_LOWER", texel)
        fraction = math_node("SUBTRACT", prefix + "_FRACTION", texel, lower)
        upper = math_node("ADD", prefix + "_UPPER", lower, 1.0)
        centers = []
        for index, tap in enumerate((lower, upper)):
            name = prefix + "_" + str(index)
            if wrap == "Repeat":
                # Floor-based modulo also wraps negative texel indices.
                quotient = math_node("DIVIDE", name + "_QUOTIENT", tap, size)
                period = math_node("FLOOR", name + "_PERIOD", quotient)
                cycles = math_node("MULTIPLY", name + "_CYCLES", period, size)
                addressed = math_node("SUBTRACT", name + "_WRAPPED", tap, cycles)
            else:
                positive = math_node("MAXIMUM", name + "_POSITIVE", tap, 0.0)
                addressed = math_node("MINIMUM", name + "_CLAMPED", positive, size - 1)
            center = math_node("ADD", name + "_CENTER", addressed, 0.5)
            centers.append(math_node("DIVIDE", name + "_UV", center, size))
        return centers, fraction

    u, fu = axis("X", width, wrap_u)
    v, fv = axis("Y", height, wrap_v)
    samples = {}
    for y in range(2):
        for x in range(2):
            suffix = str(x) + str(y)
            coord = node("ShaderNodeCombineXYZ", "PSP_TAP_UV_" + suffix)
            group.links.new(u[x], coord.inputs["X"])
            group.links.new(v[y], coord.inputs["Y"])
            tap = node("ShaderNodeTexImage", "PSP_TEXTURE_" + suffix)
            tap.image = image
            tap.interpolation = "Closest"
            tap.extension = "EXTEND"
            group.links.new(coord.outputs["Vector"], tap.inputs["Vector"])
            samples[x, y] = tap

    def color_mix(name, factor, low, high):
        result = node("ShaderNodeMixRGB", name)
        result.blend_type = "MIX"
        group.links.new(factor, result.inputs["Fac"])
        group.links.new(low, result.inputs["Color1"])
        group.links.new(high, result.inputs["Color2"])
        return result.outputs["Color"]

    def alpha_mix(name, factor, low, high):
        delta = math_node("SUBTRACT", name + "_DELTA", high, low)
        weighted = math_node("MULTIPLY", name + "_WEIGHTED", delta, factor)
        return math_node("ADD", name, low, weighted)

    colors, alphas = [], []
    for y in range(2):
        low, high = samples[0, y], samples[1, y]
        colors.append(color_mix("PSP_COLOR_ROW_" + str(y), fu,
                                low.outputs["Color"], high.outputs["Color"]))
        alphas.append(alpha_mix("PSP_ALPHA_ROW_" + str(y), fu,
                                low.outputs["Alpha"], high.outputs["Alpha"]))
    color = color_mix("PSP_BILINEAR_COLOR", fv, colors[0], colors[1])
    alpha = alpha_mix("PSP_BILINEAR_ALPHA", fv, alphas[0], alphas[1])
    output = node("NodeGroupOutput", "PSP_SAMPLE_OUTPUT")
    group.links.new(color, output.inputs["Color"])
    group.links.new(alpha, output.inputs["Alpha"])

    texture = node_tree.nodes.new("ShaderNodeGroup")
    texture.node_tree = group
    texture.name = texture.label = "PSP_TEXTURE"
    texture["neversoft_sampler_projection"] = "base_level_bilinear"
    uv = node_tree.nodes.new("ShaderNodeUVMap")
    uv.name = uv.label = "PSP_TEXTURE_UV"
    uv.uv_map = "UVMap"
    node_tree.links.new(uv.outputs["UV"], texture.inputs["Vector"])
    return texture


def _build_psp_ge_shader(material, base_color, image, alpha_mode, alpha_cutoff,
                         wrap_u="Repeat", wrap_v="Repeat", ge_state=None):
    """Consume the PSP portable material projection, without Xbox/PS2 recipes.

    RGB remains the existing linear base-texture approximation, NOT GE lighting
    or RGB doubling. Alpha follows the IR/glTF product of material, vertex and
    bound texture alpha. Coverage is applied once, by Transparent/Emission mix;
    neither source RGB nor the embedded image is premultiplied or rewritten.
    """
    nt = _clear_default_nodes(material)

    def node(kind, name):
        result = nt.nodes.new(kind)
        result.name = result.label = name
        return result

    vertex = node("ShaderNodeVertexColor", "PSP_VERTEX_COLOR")
    vertex.layer_name = _VERTEX_COLOR_LAYER
    color = node("ShaderNodeMixRGB", "PSP_BASE_COLOR")
    color.blend_type = "MULTIPLY"
    color.inputs["Fac"].default_value = 1.0
    color.inputs["Color2"].default_value = base_color
    nt.links.new(vertex.outputs["Color"], color.inputs["Color1"])
    color_value = color.outputs["Color"]
    texture = None
    material["neversoft_psp_sampler_projection"] = "untextured"
    material["neversoft_psp_generated_mips_unapplied"] = False
    if image is not None:
        texture = _new_psp_ge_image_node(nt, image, wrap_u, wrap_v)
        projection = texture.get("neversoft_sampler_projection", "blender_image_sampler")
        material["neversoft_psp_sampler_projection"] = projection
        material["neversoft_psp_generated_mips_unapplied"] = projection == "base_level_bilinear"
        modulate = node("ShaderNodeMixRGB", "PSP_MODULATE_COLOR")
        modulate.blend_type = "MULTIPLY"
        modulate.inputs["Fac"].default_value = 1.0
        nt.links.new(color_value, modulate.inputs["Color1"])
        nt.links.new(texture.outputs["Color"], modulate.inputs["Color2"])
        color_value = modulate.outputs["Color"]

    emission = node("ShaderNodeEmission", "PSP_EMISSION")
    nt.links.new(color_value, emission.inputs["Color"])
    emission.inputs["Strength"].default_value = 1.0
    output = node("ShaderNodeOutputMaterial", "PSP_OUTPUT")
    mode = alpha_mode if alpha_mode in ("mask", "blend") else "opaque"
    material["neversoft_viewport_blend_hint"] = "psp_portable_" + mode
    material["neversoft_psp_alpha_projection"] = "material_texture_vertex_product"
    material["neversoft_psp_alpha_test_projection"] = "none"

    # Eevee Next uses different enum values from old blend_method. Passing
    # BLEND/CLIP to surface_render_method fails and silently leaves DITHERED.
    # Mask coverage is explicitly binary in the graph, not a removed/renormalized
    # alpha_threshold property. This same graph also works in Cycles.
    _set_if_present(material, "surface_render_method", "BLENDED" if mode == "blend" else "DITHERED")
    _set_if_present(material, "blend_method", "BLEND" if mode == "blend" else "HASHED" if mode == "mask" else "OPAQUE")
    if mode == "opaque":
        nt.links.new(emission.outputs["Emission"], output.inputs["Surface"])
        return

    alpha = node("ShaderNodeMath", "PSP_BASE_ALPHA")
    alpha.operation = "MULTIPLY"
    alpha.use_clamp = True
    nt.links.new(vertex.outputs["Alpha"], alpha.inputs[0])
    alpha.inputs[1].default_value = base_color[3]
    alpha_value = alpha.outputs["Value"]
    if texture is not None:
        textured_alpha = node("ShaderNodeMath", "PSP_TEXTURE_ALPHA")
        textured_alpha.operation = "MULTIPLY"
        textured_alpha.use_clamp = True
        nt.links.new(alpha_value, textured_alpha.inputs[0])
        nt.links.new(texture.outputs["Alpha"], textured_alpha.inputs[1])
        alpha_value = textured_alpha.outputs["Value"]
    test_cutoff = None
    if mode == "mask":
        test_cutoff = float(alpha_cutoff)
        material["neversoft_psp_alpha_test_projection"] = "normalized_mask"
    elif mode == "blend" and ge_state is not None:
        raw_test = ge_state.get("alphaTest")
        if (ge_state.get("alphaTestEnable") == 1 and raw_test is not None
                and (raw_test & 7) == 7 and ((raw_test >> 16) & 255) == 255):
            # glTF cannot combine an alpha test with alpha blending, but this
            # consumer can retain a supported GEQUAL/full-mask test before the
            # blend. This is a float projection, NOT GE's integer sampler math.
            test_cutoff = ((raw_test >> 8) & 255) / 255.0
            material["neversoft_psp_alpha_test_projection"] = "gequal_float_before_blend"
    if test_cutoff is not None:
        # glTF MASK keeps equality: alpha >= normalized AlphaCutoff. An
        # additional /255 or strict GREATER_THAN changes the authored boundary.
        test = node("ShaderNodeMath", "PSP_ALPHA_TEST")
        test.operation = "LESS_THAN"
        nt.links.new(alpha_value, test.inputs[0])
        test.inputs[1].default_value = test_cutoff
        coverage = node("ShaderNodeMath", "PSP_COVERAGE")
        coverage.operation = "SUBTRACT"
        coverage.inputs[0].default_value = 1.0
        nt.links.new(test.outputs["Value"], coverage.inputs[1])
        if mode == "blend":
            tested_alpha = node("ShaderNodeMath", "PSP_BLEND_TEST_ALPHA")
            tested_alpha.operation = "MULTIPLY"
            nt.links.new(alpha_value, tested_alpha.inputs[0])
            nt.links.new(coverage.outputs["Value"], tested_alpha.inputs[1])
            alpha_value = tested_alpha.outputs["Value"]
        else:
            alpha_value = coverage.outputs["Value"]

    transparent = node("ShaderNodeBsdfTransparent", "PSP_TRANSPARENT")
    surface = node("ShaderNodeMixShader", "PSP_SURFACE")
    nt.links.new(alpha_value, surface.inputs[0])
    nt.links.new(transparent.outputs["BSDF"], surface.inputs[1])
    nt.links.new(emission.outputs["Emission"], surface.inputs[2])
    nt.links.new(surface.outputs["Shader"], output.inputs["Surface"])


def _build_additive_shader(
    material,
    base_color,
    image,
    wrap_u="Repeat",
    wrap_v="Repeat",
    fix_scale=None,
    force_texture_alpha=False,
):
    """PS2 GS additive: Cs*As/128 + Cd. True additive isn't expressible in Eevee
    Next's BLEND mode (no native add blend), so approximate by alpha-blending an
    emissive texture: bright source pixels overlay as bright, dark/transparent
    source pixels let the destination show through.

    Cycles renders this correctly via the emission contribution.
    """
    nt = _clear_default_nodes(material)
    output = nt.nodes.new("ShaderNodeOutputMaterial")
    principled = nt.nodes.new("ShaderNodeBsdfPrincipled")
    _configure_unlit_principled(principled, base_color)
    if image is not None:
        tex = _new_image_node(nt, image, label="additive_color", wrap_u=wrap_u, wrap_v=wrap_v)
        # PSX ABR conversion encodes blend strength in alpha even when that
        # alpha is uniform (ABR3 uses 64/255), so it must bypass the generic
        # PS2 luminance fallback for uniform-alpha glow textures.
        alpha_source = (
            "alpha"
            if force_texture_alpha
            else ("luminance" if _texture_has_uniform_alpha(image) else "alpha")
        )
        scale = 1.0 if fix_scale is None else fix_scale
        _wire_unlit_texture(nt, principled, tex, alpha_source=alpha_source, alpha_scale=scale)
    nt.links.new(principled.outputs["BSDF"], output.inputs["Surface"])
    _set_blend_method(material, "BLEND")
    material.use_backface_culling = False


def _build_subtractive_shader(material, base_color, image, wrap_u="Repeat", wrap_v="Repeat", fix_scale=None):
    """PS2 GS subtractive: Cd - Cs*As/128. No native Eevee/Cycles equivalent.

    Approximate via Eevee BLEND with src.color=(0,0,0) and src.alpha=luminance
    of (texture * vertex_color), boosted ~2x and clamped. Eevee's alpha-over
    composites this as
        result = 0*alpha + Cd*(1-alpha) = Cd*(1-2*luminance)  (clamped)
    which scales the destination toward black proportionally to source
    brightness. PS2's true subtract `Cd - Cs*As` darkens by an *additive*
    amount, not multiplicative — so for darker destinations our (1-luminance)
    form under-darkens. Doubling the alpha shifts the curve so the darkening
    strength near typical mid-tone destinations (~0.5-0.7) lines up with PS2's
    additive subtract within ~0.05 luminance. Without this boost the road
    asphalt rendered ~50% too light: PS2's 0.64 - 0.36 = 0.28 vs our
    0.64*(1-0.36) = 0.41.
    """
    nt = _clear_default_nodes(material)
    output = nt.nodes.new("ShaderNodeOutputMaterial")
    principled = nt.nodes.new("ShaderNodeBsdfPrincipled")
    _configure_unlit_principled(principled, (0.0, 0.0, 0.0, 1.0))
    if image is not None:
        tex = _new_image_node(nt, image, label="subtractive_source", wrap_u=wrap_u, wrap_v=wrap_v)
        vc = nt.nodes.new("ShaderNodeVertexColor")
        vc.layer_name = _VERTEX_COLOR_LAYER

        # Modulate texture by vertex color (PS2 MODULATE TFX), then take
        # luminance for the darkening intensity.
        color_mul = nt.nodes.new("ShaderNodeMixRGB")
        color_mul.blend_type = "MULTIPLY"
        color_mul.inputs["Fac"].default_value = 1.0
        nt.links.new(tex.outputs["Color"], color_mul.inputs["Color1"])
        nt.links.new(vc.outputs["Color"], color_mul.inputs["Color2"])

        luminance = nt.nodes.new("ShaderNodeRGBToBW")
        nt.links.new(color_mul.outputs["Color"], luminance.inputs["Color"])

        # Modulate by VC alpha so geometry can fade the subtraction strength.
        alpha_value = _multiply_floats(nt, luminance.outputs["Val"], vc.outputs["Alpha"])
        # Boost factor brings the multiplicative `1-luminance` curve closer
        # to PS2's additive `Cd - Cs` for typical mid-tone destinations.
        # Combined with fix_scale (PS2 ALPHA register's FIX value, only set
        # for ALPHA=0x62 fixed-blend subtract; defaults to 1).
        boost = 2.0 * (fix_scale if fix_scale is not None else 1.0)
        if boost != 1.0:
            scale_alpha = nt.nodes.new("ShaderNodeMath")
            scale_alpha.operation = "MULTIPLY"
            scale_alpha.use_clamp = True
            nt.links.new(alpha_value, scale_alpha.inputs[0])
            scale_alpha.inputs[1].default_value = boost
            alpha_value = scale_alpha.outputs["Value"]
        if _PRINCIPLED_ALPHA in principled.inputs:
            nt.links.new(alpha_value, principled.inputs[_PRINCIPLED_ALPHA])
        # Emission Color stays at its configured default (0,0,0). Do NOT route
        # texture color into emission — that would defeat the darkening math.
    else:
        if _PRINCIPLED_ALPHA in principled.inputs:
            # Without a texture, fall back to base_color luminance as the strength.
            principled.inputs[_PRINCIPLED_ALPHA].default_value = (
                base_color[0] * 0.299 + base_color[1] * 0.587 + base_color[2] * 0.114
            ) * base_color[3]
    nt.links.new(principled.outputs["BSDF"], output.inputs["Surface"])
    _set_blend_method(material, "BLEND")
    material.use_backface_culling = False


def _apply_recipe(
    material,
    recipe,
    base_color,
    image,
    alpha_ref,
    unlit=True,
    wrap_u="Repeat",
    wrap_v="Repeat",
    ps2_alpha_fields=None,
    additive_scale=None,
    additive_uses_texture_alpha=False,
    use_vertex_alpha=True,
):
    material["neversoft_viewport_blend_hint"] = recipe
    if alpha_ref is not None:
        material["neversoft_alpha_ref"] = alpha_ref
    constant_alpha = None
    fix_scale = None
    if ps2_alpha_fields and ps2_alpha_fields.get("c") == 2:
        fix_scale = max(0.0, min(1.0, float(ps2_alpha_fields.get("fix", 128)) / 128.0))
        if ps2_alpha_fields.get("a") == 0 and ps2_alpha_fields.get("b") == 1 and ps2_alpha_fields.get("d") == 1:
            constant_alpha = fix_scale
    if recipe == "additive":
        strength = additive_scale if additive_scale is not None else fix_scale
        _build_additive_shader(
            material,
            base_color,
            image,
            wrap_u=wrap_u,
            wrap_v=wrap_v,
            fix_scale=strength,
            force_texture_alpha=additive_uses_texture_alpha,
        )
    elif recipe == "subtractive":
        _build_subtractive_shader(material, base_color, image, wrap_u=wrap_u, wrap_v=wrap_v, fix_scale=fix_scale)
    elif recipe == "mask":
        _build_opaque_shader(
            material,
            base_color,
            image,
            alpha_threshold=alpha_ref,
            blend_recipe="mask",
            unlit=unlit,
            wrap_u=wrap_u,
            wrap_v=wrap_v,
            use_vertex_alpha=use_vertex_alpha)
    elif recipe == "blend":
        _build_opaque_shader(
            material,
            base_color,
            image,
            blend_recipe="blend",
            unlit=unlit,
            wrap_u=wrap_u,
            wrap_v=wrap_v,
            constant_alpha=constant_alpha,
            constant_alpha_ref=alpha_ref,
            use_vertex_alpha=use_vertex_alpha)
    else:
        _build_opaque_shader(
            material,
            base_color,
            image,
            blend_recipe="opaque",
            unlit=unlit,
            wrap_u=wrap_u,
            wrap_v=wrap_v,
            use_vertex_alpha=use_vertex_alpha)


def _maybe_synthesize_alpha_from_luminance(image):
    """Many PS2 textures use a chroma-key convention where black RGB pixels are
    meant to be transparent, but the PNG decoder records alpha=1.0 throughout
    because the underlying GS pixel format had no alpha bits. Detect this case
    (uniform alpha AND visible black areas) and synthesize alpha from luminance
    so additive overlays, light textures, and decals render correctly in Blender.

    Uses NumPy foreach for speed (purely-Python pixel iteration is too slow with
    hundreds of textures).
    """
    if image is None or image.size[0] == 0 or image.size[1] == 0:
        return
    try:
        import numpy as np
    except ImportError:
        return
    n = image.size[0] * image.size[1]
    if n == 0 or image.channels != 4:
        return
    pixels = np.empty(n * 4, dtype=np.float32)
    try:
        image.pixels.foreach_get(pixels)
    except Exception:
        return
    alphas = pixels[3::4]
    if alphas.size == 0:
        return
    if float(alphas.max() - alphas.min()) > 0.01:
        return  # texture has real alpha variation; trust it
    # Luminance in BT.601 weights (matches typical PS2/PSX conversions).
    r = pixels[0::4]
    g = pixels[1::4]
    b = pixels[2::4]
    lum = r * 0.299 + g * 0.587 + b * 0.114
    if float(lum.min()) > 0.05:
        return  # texture has no black pixels; alpha=1 is genuinely opaque
    pixels[3::4] = np.clip(lum, 0.0, 1.0)
    image.pixels.foreach_set(pixels)
    image.update()


def _load_rgba_image(name, width, height, data, synthesize_alpha=True, *, colorspace="sRGB", alpha_mode=None):
    if not data or width <= 0 or height <= 0:
        return None
    expected_len = width * height * 4
    if len(data) < expected_len:
        return None

    image = bpy.data.images.new(name=name or "texture", width=width, height=height, alpha=True)
    # Set the colorspace BEFORE writing pixel data. Setting
    # colorspace_settings.name AFTER foreach_set causes Blender to re-read pixel
    # data from the (non-existent) source file, zeroing out the in-memory
    # pixels and making every imported texture render as RGBA(0,0,0,0).
    try:
        image.colorspace_settings.name = colorspace
    except Exception:
        if colorspace != "sRGB":
            raise
    if alpha_mode is not None:
        image.alpha_mode = alpha_mode

    loaded = False
    try:
        import numpy as np

        pixels = np.frombuffer(data[:expected_len], dtype=np.uint8).reshape((height, width, 4))
        # ImageSharp writes PNG scanlines top-down. Blender pixel arrays are bottom-up,
        # so reverse rows to match the orientation produced by bpy.data.images.load().
        pixels = pixels[::-1, :, :].astype(np.float32) / 255.0
        image.pixels.foreach_set(pixels.reshape(expected_len))
        loaded = True
    except Exception:
        loaded = False

    if not loaded:
        values = [0.0] * expected_len
        out = 0
        for y in range(height - 1, -1, -1):
            row = y * width * 4
            for offset in range(row, row + width * 4, 4):
                values[out] = data[offset] / 255.0
                values[out + 1] = data[offset + 1] / 255.0
                values[out + 2] = data[offset + 2] / 255.0
                values[out + 3] = data[offset + 3] / 255.0
                out += 4
        image.pixels.foreach_set(values)
    image.update()
    # Run alpha-from-luminance synthesis BEFORE packing so any alpha rewrites
    # are captured in the packed PNG.
    if synthesize_alpha:
        _maybe_synthesize_alpha_from_luminance(image)
    # Force the in-memory pixel data to be encoded into a packed PNG so the
    # data survives the .blend save/reload cycle. `image.pack()` on a freshly-
    # created image (no source filepath) does NOT reliably preserve pixel data
    # — the saved .blend ends up referencing an empty packed_file and every
    # texture renders as RGBA(0,0,0,0), which makes the entire model invisible.
    # Blender 4.4+ also tightened pack() so passing a filepath that has already
    # been deleted produces "Unable to pack file" errors; read the PNG bytes
    # back in and feed them to pack(data=...) so the source-file lifetime no
    # longer matters.
    import tempfile
    fd, temp_path = tempfile.mkstemp(suffix=".png", prefix="nsmt_blend_tex_")
    os.close(fd)
    try:
        image.filepath_raw = temp_path
        image.file_format = "PNG"
        image.save()
        try:
            with open(temp_path, "rb") as png_file:
                png_bytes = png_file.read()
            image.pack(data=png_bytes, data_len=len(png_bytes))
        except (TypeError, AttributeError):
            # Older Blender: pack() with no args reads from filepath_raw.
            image.pack()
    except Exception:
        pass
    finally:
        try:
            os.remove(temp_path)
        except Exception:
            pass
    # Detach the now-stale filepath so Blender doesn't try to find the temp
    # file later (it's been deleted, but the packed_file still has the data).
    image.filepath = ""
    image.filepath_raw = ""
    return image


def _load_image(package, package_dir, texture_entry, synthesize_alpha=True, reuse_file_image=True, *,
                colorspace="sRGB", alpha_mode=None):
    if not texture_entry:
        return None

    rgba_path = texture_entry.get("RgbaPath")
    if rgba_path:
        data = _read_package_bytes(package, package_dir, rgba_path)
        # _load_rgba_image runs alpha synthesis and packs the image internally
        # because Blender's pack() on a freshly-created image needs a real
        # source file to encode pixel data — see comment there for details.
        return _load_rgba_image(
            texture_entry.get("Name"),
            int(texture_entry.get("Width") or 0),
            int(texture_entry.get("Height") or 0),
            data,
            synthesize_alpha=synthesize_alpha,
            colorspace=colorspace,
            alpha_mode=alpha_mode,
        )

    relative_path = texture_entry.get("PngPath")
    if not relative_path or package is not None:
        return None
    path = os.path.join(package_dir, relative_path.replace("/", os.sep))
    if not os.path.exists(path):
        return None
    image = bpy.data.images.load(path, check_existing=reuse_file_image)
    if colorspace != "sRGB":
        image.colorspace_settings.name = colorspace
    if alpha_mode is not None:
        image.alpha_mode = alpha_mode
    if synthesize_alpha:
        _maybe_synthesize_alpha_from_luminance(image)
    # The package directory lives in the temp tree and is deleted after the
    # Blender helper finishes, so pack the file into the .blend now. Otherwise
    # the saved scene references a missing path and Blender can't display the
    # texture.
    try:
        image.pack()
    except Exception:
        pass
    return image


def _retain_psp_mip_images(package, package_dir, texture_entry, texture_index):
    return _retain_mip_images(package, package_dir, texture_entry, texture_index, "psp")


def _retain_mip_images(package, package_dir, texture_entry, texture_index, platform, *, colorspace="sRGB"):
    """Pack authored pixels as independent images for inspection.

    Slot zero is the shader's existing image, not a reloaded or resized copy.
    A separate image per authored slot also preserves native repeated 1x1 slots.
    Fake users keep unused textures and non-shader mips through save/reopen.
    """
    if platform == "psp":
        levels = texture_entry.get("NativePspMipLevels")
        label, max_levels, max_dimension = "PSP", 8, 512
    else:
        levels = texture_entry.get("NativeWiiCoverageMipLevels")
        label, max_levels, max_dimension = "Wii", 11, 1024
    if not isinstance(levels, list) or not 1 <= len(levels) <= max_levels:
        raise ValueError(f"{label} authored mip count must be in 1..{max_levels}")
    data = []
    paths = set()
    previous_size = None
    for index, level in enumerate(levels):
        if not isinstance(level, dict) or type(level.get("Level")) is not int or level["Level"] != index:
            raise ValueError(f"{label} authored mip levels must be in consecutive slot order")
        width, height = level.get("Width"), level.get("Height")
        if any(type(value) is not int or value < 1 or value > max_dimension or value & (value - 1)
               for value in (width, height)):
            raise ValueError(f"{label} authored mip dimensions must be powers of two in 1..{max_dimension}")
        if previous_size is not None:
            if ((platform == "wii" and previous_size == (1, 1)) or
                    (width, height) != tuple(max(1, value // 2) for value in previous_size)):
                raise ValueError(f"{label} authored mip dimensions do not follow the native ladder")
        previous_size = (width, height)
        path = level.get("RgbaPath")
        if not isinstance(path, str) or not path or path in paths:
            raise ValueError(f"{label} authored mip must have its own RGBA payload")
        paths.add(path)
        if index == 0 and (path != texture_entry.get("RgbaPath") or
                           width != texture_entry.get("Width") or height != texture_entry.get("Height")):
            raise ValueError(f"{label} authored mip zero must reference the existing base texture")
        pixels = _read_package_bytes(package, package_dir, path)
        if pixels is None or len(pixels) != width * height * 4:
            raise ValueError(f"{label} authored mip RGBA payload has an incorrect length")
        data.append(pixels)

    images = []
    mapping = []
    for index, (level, pixels) in enumerate(zip(levels, data)):
        name = f"{platform}_texture_{texture_index:04d}_mip_{index}"
        image = _load_rgba_image(name, level["Width"], level["Height"], pixels, synthesize_alpha=False,
                                 colorspace=colorspace, alpha_mode="CHANNEL_PACKED" if colorspace == "Non-Color" else None)
        if image is None or image.packed_file is None or not image.packed_file.data:
            raise ValueError(f"{label} authored mip pixels could not be packed into the blend file")
        image.alpha_mode = "CHANNEL_PACKED"
        image.use_fake_user = True
        image[f"neversoft_{platform}_texture_index"] = texture_index
        image[f"neversoft_{platform}_mip_level"] = index
        image[f"neversoft_{platform}_mip_width"] = level["Width"]
        image[f"neversoft_{platform}_mip_height"] = level["Height"]
        image[f"neversoft_{platform}_mip_retention"] = "data_only"
        image[f"neversoft_{platform}_native_lod_applied"] = False
        mapping.append({"level": index, "width": level["Width"], "height": level["Height"], "image": image.name})
        images.append(image)
    images[0][f"neversoft_{platform}_mip_images"] = _json(mapping)
    images[0][f"neversoft_{platform}_source_texture_name"] = texture_entry.get("Name", "")
    return images[0], mapping


def _texture_mean_alpha(image):
    """Returns the mean alpha of the texture, or None if not computable.

    Used to distinguish "mostly-opaque solid object" (high mean) from "sparse
    decal/cutout" (low mean). Two materials with identical PS2 ALPHA=0x44 +
    AREF=1 register state can be either kind — a semi-truck cutout (mean ~0.93)
    versus a Skillz Inn sign with feathered text on transparent background
    (mean ~0.29). The first wants MASK/DITHERED rendering for proper depth
    write; the second wants BLEND so coplanar decal stacks composite cleanly.
    """
    if image is None or image.size[0] == 0 or image.size[1] == 0 or image.channels != 4:
        return None
    try:
        import numpy as np
        n = image.size[0] * image.size[1]
        sample_step = max(1, n // 1000)
        px = np.empty(n * 4, dtype=np.float32)
        image.pixels.foreach_get(px)
        alphas = px[3::4][::sample_step][:1000]
        return float(alphas.mean())
    except Exception:
        return None


def _texture_has_uniform_alpha(image):
    """Returns True iff the image's alpha channel doesn't carry meaningful
    per-pixel transparency information — used by blend / additive shader builders
    to decide whether to drive alpha from the texture's alpha channel or from
    luminance.

    Two cases count as "uniform":
    * Strictly uniform (alpha range < 0.01): the texture has no real alpha at all.
    * Near-uniform compared to luminance variation (alpha range tiny while lum
      varies widely): the alpha channel is just compression noise; the actual
      shape information lives in the RGB. Many PS2 additive overlays (lamp glow,
      litter, ground lights) have alpha ranges like 0.96..1.00 with black RGB
      backgrounds — without this heuristic those backgrounds render solid black.
    """
    if image is None or image.size[0] == 0 or image.size[1] == 0 or image.channels != 4:
        return True
    try:
        import numpy as np
        n = image.size[0] * image.size[1]
        if n == 0:
            return True
        sample_step = max(1, n // 1000)
        px = np.empty(n * 4, dtype=np.float32)
        image.pixels.foreach_get(px)
        alphas = px[3::4][::sample_step][:1000]
        alpha_range = float(alphas.max() - alphas.min())
        if alpha_range < 0.01:
            return True
        r = px[0::4][::sample_step][:1000]
        g = px[1::4][::sample_step][:1000]
        b = px[2::4][::sample_step][:1000]
        lum = r * 0.299 + g * 0.587 + b * 0.114
        lum_range = float(lum.max() - lum.min())
        # If luminance varies substantially (>2x alpha variation) AND alpha is
        # nearly-uniform (< ~0.1 range), treat as uniform-alpha so the shader
        # uses luminance for transparency instead of trusting the noisy alpha.
        if alpha_range < 0.15 and lum_range > 2.0 * alpha_range:
            return True
        return False
    except Exception:
        return True


def _joint_local_standard_material_indices(manifest):
    """Explicit binding + standard unlit IR semantics, never source/name inference."""
    skeletons = manifest.get("Skeletons", [])
    marked = {i for i, skeleton in enumerate(skeletons)
              if skeleton.get("BindMode") == "FlatJointLocalIdentityInverseBindV1"}
    materials = manifest.get("Materials", [])
    result = set()
    for mesh in manifest.get("Meshes", []):
        for primitive in mesh.get("Primitives", []):
            skin = primitive.get("Skin")
            index = primitive.get("MaterialIndex", -1)
            if (skin is None or skin.get("SkeletonIndex") not in marked
                    or not isinstance(index, int) or not 0 <= index < len(materials)):
                continue
            material = materials[index]
            if not material.get("NativeMetadata") and bool(material.get("Unlit", True)):
                result.add(index)
    return result


def _make_materials(manifest, package, package_dir):
    textures = manifest.get("Textures", [])
    material_entries = manifest.get("Materials", [])
    joint_local_materials = _joint_local_standard_material_indices(manifest)
    # A composed document can carry independently owned textures from different sources.
    mip_images = {}
    wii_raw_mips = {}
    wii_four_layer_materials = {}
    wii_raw_slots = set()
    ordinary_texture_slots = set()
    for index, material_entry in enumerate(material_entries):
        metadata = material_entry.get("NativeMetadata", [])
        indirect = next((item for item in metadata if item.get("kind") == "wii_gx_indirect_inputs"), None)
        if indirect is not None:
            auxiliary = indirect.get("auxiliary")
            slot = auxiliary.get("texture") if isinstance(auxiliary, dict) else None
            if type(slot) is not int or not 0 <= slot < len(textures) or auxiliary.get("mipChain") != slot:
                raise ValueError("Invalid Wii GX indirect texture binding")
            wii_raw_slots.add(slot)
        recipe = next((item for item in metadata
                       if item.get("kind") == "wii_gx_four_layer"), None)
        if recipe is None:
            ordinary_texture_slots.add(material_entry.get("TextureIndex"))
            continue
        layers = recipe.get("layers")
        if not isinstance(layers, list) or len(layers) != 4 or recipe.get("uVelocity") != -1:
            raise ValueError("Invalid Wii GX four-layer material program")
        for layer in layers:
            slot = layer.get("texture") if isinstance(layer, dict) else None
            if (type(slot) is not int or not 0 <= slot < len(textures) or
                    type(layer.get("clamp")) is not bool or type(layer.get("maxMip")) is not int or
                    not 0 <= layer["maxMip"] <= 2 or type(layer.get("lodBias")) not in (int, float) or
                    layer.get("mipChain") not in (None, slot)):
                raise ValueError("Invalid Wii GX four-layer texture binding")
            wii_raw_slots.add(slot)
        if material_entry.get("TextureIndex") != layers[0]["texture"]:
            raise ValueError("Wii GX four-layer base texture does not match layer zero")
        wii_four_layer_materials[index] = recipe

    for index, texture in enumerate(textures):
        for platform, field in (("psp", "NativePspMipLevels"), ("wii", "NativeWiiCoverageMipLevels")):
            if texture.get(field) is None:
                continue
            if index in mip_images or index in wii_raw_mips:
                raise ValueError(f"Texture {index} declares two authored mip chains")
            if platform == "wii" and index in wii_raw_slots:
                wii_raw_mips[index] = _retain_mip_images(package, package_dir, texture, index, platform, colorspace="Non-Color")
                if index not in ordinary_texture_slots:
                    continue
            image, mapping = _retain_mip_images(package, package_dir, texture, index, platform)
            mip_images[index] = (platform, image, mapping)
    source_kind = str(manifest.get("SourceKind", ""))
    is_psx = source_kind == "Psx"
    is_xbx_scene = source_kind == "XbxScene"
    is_dhj_course = any(item.get("kind") == "dhj_level_composition" for item in manifest.get("NativeMetadata", []))
    synthesize_texture_alpha = not is_xbx_scene
    materials = []
    p8_xen_images = {}
    p8_ps3_terrain_images = {}
    p8_ps3_wibbler_images = {}
    p8_ps3_water_images = {}
    wii_images = {}
    build_wibbler = None
    apply_pg_xen_wibble = None
    build_project8_water = None
    build_wii_overlay = None
    build_wii_four_layer = None
    source_material_helpers = None
    rw_world_materials = None

    def read_source_image(path):
        return _read_package_bytes(package, package_dir, path)

    def load_wii_image(texture_index):
        if type(texture_index) is not int or not 0 <= texture_index < len(textures):
            raise ValueError("Wii GX texture binding is out of range")
        if texture_index not in wii_images:
            image = _load_image(package, package_dir, textures[texture_index], synthesize_alpha=False,
                                reuse_file_image=False, colorspace="Non-Color", alpha_mode="CHANNEL_PACKED")
            if image is None:
                raise ValueError(f"Wii GX texture {texture_index} has no image")
            wii_images[texture_index] = image
        return wii_images[texture_index]

    for index, entry in enumerate(material_entries):
        material_name = entry.get("Name") or f"material_{index:04d}"
        material = bpy.data.materials.new(material_name)
        material.use_nodes = True
        metadata = entry.get("NativeMetadata", [])
        psx_additive = _is_psx_additive_material(material_name) if is_psx else False
        # Binding mode and source kind do not change the portable RGBA product.
        # PSX's pre-existing additive suffix is still a native recipe even
        # though those materials do not yet carry material metadata.
        has_native_recipe = any(item.get("kind") != "gba_dhj_course_material" for item in metadata)
        unlit = bool(entry.get("Unlit", True))
        alpha_mode = str(entry.get("AlphaMode", "")).lower()
        # The qualified THAW 360 park importer projects its base pass into ModelDocument.
        # Its retained v3 shader inputs describe the original, not a Blender recipe.
        xen_park_alpha = (is_xbx_scene and unlit and alpha_mode in ("mask", "blend")
                          and len(metadata) == 1 and metadata[0].get("kind") == "thaw_xen_v3_material")
        ps3_park = (is_xbx_scene and unlit and len(metadata) == 1
                    and metadata[0].get("kind") == "p8_ps3_park_material")
        ps3_park_mask = ps3_park and alpha_mode == "mask"
        ps3_park_decal = (ps3_park and alpha_mode == "blend"
                          and metadata[0].get("inspectionBlend") == "source_alpha")
        skin_alpha = next((item for item in metadata if item.get("kind") in
                           ("p8_ps3_skin_alpha", "p8_xen_skin_alpha", "pg_ps3_hair_alpha")), None)
        pg_hair_test = (skin_alpha is not None and skin_alpha["kind"] == "pg_ps3_hair_alpha"
                        and skin_alpha["alphaTestEnabled"])
        pg_xen_coverage = next((item for item in metadata if item.get("kind") == "pg_xen_blend_coverage"), None)
        pg_xen_wibble = next((item for item in metadata if item.get("kind") == "pg_xen_wibble"), None)
        wii_coverage = next((item for item in metadata if item.get("kind") == "wii_gx_coverage"), None)
        wii_overlay = next((item for item in metadata if item.get("kind") == "wii_gx_overlay"), None)
        wii_four_layer = wii_four_layer_materials.get(index)
        blend_cutoff = None
        if wii_coverage is not None and alpha_mode == "blend":
            reference = wii_coverage["alphaReference"]
            if type(reference) is not int or not 0 <= reference <= 255:
                raise ValueError("Wii alpha reference must be a byte")
            if reference > 0:
                blend_cutoff = reference / 255
        elif skin_alpha is not None and alpha_mode == "blend" and skin_alpha["alphaTestEnabled"]:
            reference = skin_alpha["cutoffByte"]
            if type(reference) is not int or not 0 <= reference <= 255:
                raise ValueError("Skin alpha reference must be a byte")
            if reference > 0 or pg_hair_test:
                blend_cutoff = reference / 255
        elif ps3_park_decal:
            reference = metadata[0]["alphaReference"]
            if type(reference) is not int or not 0 < reference <= 255:
                raise ValueError("Project 8 decal alpha reference must be a positive byte")
            blend_cutoff = reference / 255
        elif (pg_xen_coverage is not None or pg_xen_wibble is not None) and alpha_mode == "blend":
            threshold = (pg_xen_coverage or pg_xen_wibble)["alphaThreshold"]
            if type(threshold) not in (float, int) or not 0 <= threshold <= 1:
                raise ValueError("Proving Ground alpha threshold must be in [0, 1]")
            blend_cutoff = threshold
        # DHJ's lit masonry uses the same authored indexed atlas and nearest/clamp
        # sampler as its unlit pieces. Its texture brightness does not encode opacity.
        is_standard = (xen_park_alpha or ps3_park_mask or ps3_park_decal or skin_alpha is not None or wii_coverage is not None
                       or pg_xen_coverage is not None or pg_xen_wibble is not None
                       or (not has_native_recipe and not psx_additive and (unlit or is_dhj_course)))
        ge_state = next((item for item in metadata if item.get("kind") == "psp_ge_material"), None)
        is_psp_ge = ge_state is not None

        base_color = entry.get("BaseColor") or [1.0, 1.0, 1.0, 1.0]
        base_color = tuple(float(v) for v in (base_color + [1.0, 1.0, 1.0, 1.0])[:4])
        material.diffuse_color = base_color

        image = None
        wrap_u = "Repeat"
        wrap_v = "Repeat"
        nearest = False
        texture_index = entry.get("TextureIndex")
        rw_world = entry.get("RwBspSourceColor")
        if wii_overlay is not None:
            image = load_wii_image(texture_index)
        elif wii_four_layer is None and rw_world is None and texture_index is not None and 0 <= texture_index < len(textures):
            tex_entry = textures[texture_index]
            if texture_index in mip_images:
                platform, image, mapping = mip_images[texture_index]
                material[f"neversoft_{platform}_mip_images"] = _json(mapping)
                material[f"neversoft_{platform}_retained_mip_count"] = len(mapping)
                material[f"neversoft_{platform}_mip_retention"] = "data_only"
                material[f"neversoft_{platform}_native_lod_applied"] = False
            else:
                image = _load_image(package, package_dir, tex_entry,
                                    synthesize_alpha=synthesize_texture_alpha and not is_psp_ge and not is_standard,
                                    reuse_file_image=not is_psp_ge and not is_standard)
            if (is_psp_ge or is_standard) and image is not None:
                # Like Blender's glTF importer, keep RGB and alpha independent.
                # Straight images with an unused Alpha socket are implicitly
                # premultiplied by Eevee, incorrectly darkening OPAQUE draws.
                # This changes interpretation, not pixels. These scoped file
                # images load independently so legacy materials cannot inherit it.
                image.alpha_mode = "CHANNEL_PACKED"
            wrap_u = tex_entry.get("WrapU", "Repeat") or "Repeat"
            wrap_v = tex_entry.get("WrapV", "Repeat") or "Repeat"
            nearest = bool(tex_entry.get("NearestFilter", False))

        hint, alpha_ref = _metadata_blend_hint(metadata)
        # Xbox/PC/GC pass-0 ADD blends arrive with the additive strength BAKED
        # into the texture alpha (XbxPassCompositor), the same convention as the
        # PSX ABR conversion — the additive shader must trust texture alpha and
        # apply no extra scaling.
        xbx_baked_additive = any(
            item.get("kind") == "xbx_material" and item.get("bakedRecipe") == "additive"
            for item in metadata)
        if psx_additive:
            hint = "additive"
            alpha_ref = None
        ps2_alpha_fields = _ps2_material_alpha_fields(metadata)
        # ModelDocument has texture and vertex-alpha context that the raw GS
        # ALPHA register does not. If it downgraded a standard source-alpha
        # blend to opaque/mask, trust that decision so fully-opaque 0x44 draws do
        # not enter Blender's transparent sorting path.
        if hint == "blend" and alpha_mode in ("opaque", "mask"):
            hint = alpha_mode
            if alpha_mode == "mask":
                alpha_ref = entry.get("AlphaCutoff", alpha_ref)
        elif hint == "opaque":
            if alpha_mode == "mask":
                hint = "mask"
                alpha_ref = entry.get("AlphaCutoff", alpha_ref)
            elif alpha_mode == "blend":
                # ModelDocument decides whether C=Ad stays opaque, gets a baked
                # synthetic alpha texture, or falls back to source-alpha blend via
                # THAW_DEST_ALPHA=blend. Trust that document-level decision here.
                hint = "blend"
        # Downgrade hint=blend to mask only for mostly-opaque solid objects
        # (e.g. semi-trucks, glass panels, foliage cards). Sparse cutout decals
        # (signs, posters, shadows — mean alpha < ~0.6) stay in BLEND so they
        # don't trigger Eevee Next's DITHERED depth pre-pass, which would
        # occlude coplanar overlay decals (e.g. the Skillz Inn sign + star
        # are coplanar at exactly the same Z; if the star renders DITHERED its
        # depth pre-pass writes depth across the whole triangle even at
        # alpha=0 areas, hiding the sign behind it).
        if hint == "blend" and alpha_mode == "mask" and image is not None and not _texture_has_uniform_alpha(image):
            mean_alpha = _texture_mean_alpha(image)
            if mean_alpha is not None and mean_alpha > 0.6:
                hint = "mask"
                alpha_ref = entry.get("AlphaCutoff", alpha_ref)

        # PS2 game textures bake their own lighting; the IR flags this with Unlit=true.
        # Use Emission shader for unlit materials so Blender doesn't apply its own
        # specular/roughness that would wash everything out with a hazy overlay.
        ps3_light = ps3_park and image is not None and metadata[0].get("inspectionBlend") == "source_alpha_additive"
        water = entry.get("ProvingGroundWater")
        skin_layers = entry.get("ProvingGroundSkinLayers")
        p8_xen = entry.get("P8XenVertexColor")
        p8_ps3_terrain = entry.get("P8Ps3TerrainLighting")
        p8_ps3_wibbler = entry.get("P8Ps3Wibbler")
        p8_ps3_water = entry.get("P8Ps3Water")
        if source_material_helpers is None and (ps3_light or any(
                layer is not None for layer in (water, skin_layers, p8_xen, p8_ps3_terrain, p8_ps3_water))):
            source_material_helpers = runpy.run_path(
                os.path.join(os.path.dirname(__file__), "proving_ground_materials.py"))

        if wii_four_layer is not None:
            layers = wii_four_layer["layers"]
            layer_images = []
            retained_mips = {}
            for layer_index, layer in enumerate(layers):
                slot = layer["texture"]
                if slot in wii_raw_mips:
                    image, levels = wii_raw_mips[slot]
                    if len(levels) != layer["maxMip"] + 1:
                        raise ValueError("Wii GX authored layer mips do not match the sampler")
                    retained_mips[str(layer_index)] = levels
                elif layer["maxMip"] == 0:
                    image = load_wii_image(slot)
                else:
                    raise ValueError("Wii GX layer is missing its authored mip chain")
                layer_images.append(image)
            if build_wii_four_layer is None:
                build_wii_four_layer = runpy.run_path(
                    os.path.join(os.path.dirname(__file__), "wii_gx_four_layer.py"))["apply"]
            build_wii_four_layer(material, layer_images, layers, wii_four_layer["uVelocity"], _VERTEX_COLOR_LAYER,
                                 _configure_unlit_principled)
            _set_if_present(material, "blend_method", "BLEND")
            _set_if_present(material, "surface_render_method", "BLENDED")
            material["neversoft_wii_gx_blend_preview"] = "source_alpha_over"
            material["neversoft_wii_native_lod_applied"] = False
            material["neversoft_wii_four_layer_mip_images"] = _json(retained_mips)
        elif wii_overlay is not None:
            overlay_index = wii_overlay.get("overlayTexture")
            if (alpha_mode != "opaque" or wii_overlay.get("cullFront") is not True or
                    wii_overlay.get("depthWrite") is not True or overlay_index == texture_index):
                raise ValueError("Unsupported Wii GX overlay material state")
            if build_wii_overlay is None:
                build_wii_overlay = runpy.run_path(
                    os.path.join(os.path.dirname(__file__), "wii_gx_overlay.py"))["apply"]
            build_wii_overlay(material, image, load_wii_image(overlay_index), _VERTEX_COLOR_LAYER,
                              _configure_unlit_principled)
            _set_if_present(material, "blend_method", "CLIP")
            _set_if_present(material, "surface_render_method", "DITHERED")
            material["neversoft_wii_gx_overlay"] = True
        elif p8_ps3_wibbler is not None:
            if build_wibbler is None:
                build_wibbler = runpy.run_path(
                    os.path.join(os.path.dirname(__file__), "project8_wibbler.py"))["apply"]
            build_wibbler(material, p8_ps3_wibbler, read_source_image, p8_ps3_wibbler_images,
                          _VERTEX_COLOR_LAYER, bool(entry.get("DoubleSided", True)))
        elif rw_world is not None:
            if rw_world_materials is None:
                helper = runpy.run_path(os.path.join(os.path.dirname(__file__), "rw_bsp_source_color.py"))
                rw_world_materials = helper["Materials"](read_source_image, _VERTEX_COLOR_LAYER)
            rw_world_materials.apply(material, rw_world, bool(entry.get("DoubleSided", True)))
        elif ps3_light:
            tree = _clear_default_nodes(material)
            texture = _new_image_node(tree, image, label="Light diffuse", wrap_u=wrap_u, wrap_v=wrap_v)
            if nearest:
                texture.interpolation = "Closest"
            source_material_helpers["apply_p8_ps3_light"](
                tree, texture, base_color, _VERTEX_COLOR_LAYER, metadata[0].get("alphaReference"))
            _set_blend_method(material, "BLEND")
            material.use_backface_culling = not bool(entry.get("DoubleSided", True))
            material["neversoft_viewport_blend_hint"] = "additive"
        elif is_standard:
            texture = _build_standard_shader(
                material, base_color, image, alpha_mode, entry.get("AlphaCutoff", 0.5),
                wrap_u, wrap_v, nearest, unlit or pg_xen_wibble is not None, _VERTEX_COLOR_LAYER,
                texture_alpha_only=skin_alpha is not None and skin_alpha["kind"] != "pg_ps3_hair_alpha",
                blend_cutoff=blend_cutoff,
                strict_alpha_test=(pg_hair_test or ps3_park_mask or ps3_park_decal or
                                   pg_xen_coverage is not None or pg_xen_wibble is not None),
                additive=pg_xen_wibble is not None)
            if pg_xen_wibble is not None:
                if apply_pg_xen_wibble is None:
                    apply_pg_xen_wibble = runpy.run_path(
                        os.path.join(os.path.dirname(__file__), "proving_ground_xen_wibble.py"))["apply"]
                apply_pg_xen_wibble(material, texture, pg_xen_wibble)
            if index in joint_local_materials:
                material["neversoft_joint_local_material_projection"] = "portable_unlit"
            material.use_backface_culling = not bool(entry.get("DoubleSided", True))
        elif is_psp_ge:
            _build_psp_ge_shader(material, base_color, image, alpha_mode,
                                 entry.get("AlphaCutoff", 0.5), wrap_u, wrap_v, ge_state)
            # PSP's writer already projects known GE front-face state into
            # triangle order. Honour its cull gate in Eevee too; disabled or
            # unresolved GE culling deliberately remains double-sided.
            material.use_backface_culling = not bool(entry.get("DoubleSided", True))
        else:
            park_pass0_color = (ps3_park and alpha_mode == "opaque"
                                and metadata[0].get("pass0ColorProjected") is True)
            _apply_recipe(
                material,
                hint,
                (*base_color[:3], 1.0) if park_pass0_color else base_color,
                image,
                alpha_ref,
                unlit=unlit,
                wrap_u=wrap_u,
                wrap_v=wrap_v,
                ps2_alpha_fields=ps2_alpha_fields,
                additive_scale=1.0 if (psx_additive or xbx_baked_additive) else None,
                additive_uses_texture_alpha=psx_additive or xbx_baked_additive,
                use_vertex_alpha=not is_xbx_scene,
            )
            if (is_psx or ps3_park) and nearest and image is not None:
                for node in material.node_tree.nodes:
                    if node.bl_idname == "ShaderNodeTexImage" and node.image == image:
                        node.interpolation = "Closest"
            if park_pass0_color and image is not None:
                _multiply_textured_color(material, base_color, unlit,
                                         metadata[0].get("pass0ColorParameter") or "m_psPass0Color")
            elif image is not None and any(m.get("kind") == "rw_gs_alpha" and m.get("skaterColorOverride")
                                           for m in metadata):
                _multiply_textured_color(material, base_color, unlit, "Skater skin tone")
        material["neversoft_native_metadata"] = _json(metadata)
        if p8_ps3_wibbler is not None:
            material["neversoft_alpha_mode"] = "Blend" if p8_ps3_wibbler.get("SourceAlpha", True) else "Mask"
            reference = p8_ps3_wibbler.get("AlphaReference", 0)
            if reference:
                material["neversoft_alpha_cutoff"] = reference / 255
        else:
            material["neversoft_alpha_mode"] = entry.get("AlphaMode", "Opaque")
            material["neversoft_alpha_cutoff"] = entry.get("AlphaCutoff", 0.5)
        if rw_world is None and texture_index is not None and 0 <= texture_index < len(textures):
            tex = textures[texture_index]
            material["neversoft_texture_name"] = tex.get("Name", "")
            material["neversoft_texture_wrap_u"] = tex.get("WrapU", "")
            material["neversoft_texture_wrap_v"] = tex.get("WrapV", "")
            checksum = tex.get("NativeChecksum")
            if checksum is not None:
                # Blender custom properties only accept signed C int; uint32 checksums
                # (e.g. 0xCCAA1B47) overflow. Store as hex string so callers can parse it.
                material["neversoft_texture_checksum"] = f"0x{int(checksum) & 0xFFFFFFFF:08X}"

        if source_material_helpers is not None:
            if water is not None:
                source_material_helpers["retain_water_inputs"](material, water, read_source_image)
            if p8_ps3_water is not None:
                water_frame = source_material_helpers["retain_project8_water_inputs"](
                    material, p8_ps3_water, read_source_image, p8_ps3_water_images)
                if p8_ps3_water.get("InspectionBasis") is not None:
                    if build_project8_water is None:
                        build_project8_water = runpy.run_path(
                            os.path.join(os.path.dirname(__file__), "project8_water.py"))["apply"]
                    build_project8_water(material, p8_ps3_water, water_frame)
            if skin_layers is not None:
                source_material_helpers["retain_skin_layers"](material, skin_layers, read_source_image)
            if p8_xen is not None:
                source_material_helpers["retain_p8_xen_vertex_color"](
                    material, p8_xen, read_source_image, p8_xen_images, _VERTEX_COLOR_LAYER)
            if p8_ps3_terrain is not None:
                source_material_helpers["retain_p8_ps3_terrain_lighting"](
                    material, p8_ps3_terrain, read_source_image, p8_ps3_terrain_images)
        materials.append(material)
    return materials


def _enabled_socket(sockets, name):
    """Return the enabled socket with a repeated UI name (Mix has several)."""
    for socket in sockets:
        if socket.name == name and socket.enabled:
            return socket
    return None


def _enable_psx_untextured_vertex_color_material(material, recipe):
    """Make pulse-bearing, untextured PS1 materials consume the animated
    ``Color`` layer. The old untextured path left the Principled defaults wired,
    which made alpha-only ABR pulses animate geometry data without changing the
    rendered material.
    """
    if (material is None or not material.use_nodes or
            material.get("neversoft_psx_colour_pulse_material")):
        return
    node_tree = material.node_tree
    principled = next(
        (node for node in node_tree.nodes if node.bl_idname == "ShaderNodeBsdfPrincipled"),
        None)
    if principled is None:
        return

    vertex_color = node_tree.nodes.new("ShaderNodeVertexColor")
    vertex_color.layer_name = _VERTEX_COLOR_LAYER
    color_socket = vertex_color.outputs.get("Color")
    alpha_socket = vertex_color.outputs.get("Alpha")
    if color_socket is None or alpha_socket is None:
        return

    # Blender's unlit Principled setup emits independently of its Alpha input.
    # Gate emission for ordinary/additive alpha just like the textured path;
    # subtractive pulses intentionally keep their black RGB un-premultiplied.
    emission_color = color_socket
    if recipe != "subtractive":
        alpha_color = _scalar_to_color_socket(node_tree, alpha_socket)
        multiply = node_tree.nodes.new("ShaderNodeMixRGB")
        multiply.blend_type = "MULTIPLY"
        multiply.inputs["Fac"].default_value = 1.0
        node_tree.links.new(color_socket, multiply.inputs["Color1"])
        node_tree.links.new(alpha_color, multiply.inputs["Color2"])
        emission_color = multiply.outputs["Color"]

    emission_input = principled.inputs.get("Emission Color") or principled.inputs.get("Emission")
    if emission_input is not None:
        node_tree.links.new(emission_color, emission_input)
    if _PRINCIPLED_ALPHA in principled.inputs:
        node_tree.links.new(alpha_socket, principled.inputs[_PRINCIPLED_ALPHA])
    material["neversoft_psx_colour_pulse_material"] = True


def _read_vertices(package, package_dir, primitive):
    data = _read_package_bytes(package, package_dir, primitive["VertexBuffer"])
    if data is None:
        data = b""

    vertices = []
    normals = []
    colors = []
    uvs = []
    for offset in range(0, len(data), VERTEX_STRUCT.size):
        px, py, pz, nx, ny, nz, r, g, b, a, u, v = VERTEX_STRUCT.unpack_from(data, offset)
        vertices.append((px, py, pz))
        normals.append((nx, ny, nz))
        colors.append((r, g, b, a))
        uvs.append((u, v))
    return vertices, normals, colors, uvs


def _read_faces(package, package_dir, primitive):
    data = _read_package_bytes(package, package_dir, primitive["IndexBuffer"])
    if data is None:
        data = b""

    raw_indices = [
        INDEX_STRUCT.unpack_from(data, offset)[0]
        for offset in range(0, len(data), INDEX_STRUCT.size)
    ]
    return [
        tuple(raw_indices[i : i + 3])
        for i in range(0, len(raw_indices) - 2, 3)
    ]


def _read_secondary_uvs(package, package_dir, primitive, vertex_count):
    path = primitive.get("SecondaryTexCoordBuffer")
    if path is None:
        return None
    return _read_uv_buffer(package, package_dir, path, vertex_count, "Secondary UV")


def _assign_wii_gx_basis(mesh, data):
    record = struct.Struct("<9f")
    if len(data) != len(mesh.vertices) * record.size:
        raise ValueError("Wii GX basis buffer does not cover the mesh points")
    columns = [array("f"), array("f"), array("f")]
    for values in record.iter_unpack(data):
        if not all(math.isfinite(value) for value in values):
            raise ValueError("Wii GX basis contains a nonfinite vector")
        for i, column in enumerate(columns):
            column.extend(values[i * 3:i * 3 + 3])
    for name, column in zip(("_WII_GX_NORMAL", "_WII_GX_TANGENT", "_WII_GX_BINORMAL"), columns):
        attribute = mesh.attributes.new(name=name, type="FLOAT_VECTOR", domain="POINT")
        attribute.data.foreach_set("vector", column)


def _read_auxiliary_uvs(package, package_dir, primitive, vertex_count):
    for field, lanes in (
        ("P8Ps3TerrainCoordinates", (("UV5", "Uv5Buffer"), ("UV6", "Uv6Buffer"))),
        ("P8Ps3WibblerCoordinates", (("Wibbler UV1", "DiffuseBuffer"), ("Wibbler UV2", "MaskBuffer"))),
        ("WiiFourLayerCoordinates", (("UVMap.002", "Uv2Buffer"), ("UVMap.003", "Uv3Buffer"))),
    ):
        coordinates = primitive.get(field)
        if coordinates is not None:
            for uv_name, buffer_name in lanes:
                yield uv_name, _read_uv_buffer(package, package_dir, coordinates[buffer_name], vertex_count, uv_name)


def _read_uv_buffer(package, package_dir, path, vertex_count, label):
    data = _read_package_bytes(package, package_dir, path)
    if data is None or len(data) != vertex_count * UV_STRUCT.size:
        raise ValueError(f"{label} buffer {path!r} must contain {vertex_count} coordinate pairs")
    return list(UV_STRUCT.iter_unpack(data))


def _assign_uvs(mesh, uvs, name="UVMap"):
    if not uvs:
        return
    uv_layer = mesh.uv_layers.new(name=name)
    for polygon in mesh.polygons:
        for loop_index in polygon.loop_indices:
            vertex_index = mesh.loops[loop_index].vertex_index
            if 0 <= vertex_index < len(uvs):
                u, v = uvs[vertex_index]
                # The IR carries glTF-convention UVs (V=0 at top of texture). Blender's
                # UV space has V=0 at the bottom, so counter-flip V here. Without this
                # the texture renders upside down.
                uv_layer.data[loop_index].uv = (u, 1.0 - v)


_PSX_WIBBLE_ATTRIBUTE_NAMES = (
    "neversoft_psx_u_velocity",
    "neversoft_psx_v_velocity",
    "neversoft_psx_frequency",
    "neversoft_psx_wibble_enabled",
    "neversoft_psx_u_cos_phase",
    "neversoft_psx_u_sin_phase",
    "neversoft_psx_v_cos_phase",
    "neversoft_psx_v_sin_phase",
    "neversoft_psx_texture_width",
    "neversoft_psx_texture_height",
)


def _read_texture_wibbles(package, package_dir, primitive):
    path = primitive.get("TextureWibbleBuffer")
    data = _read_package_bytes(package, package_dir, path)
    if not data:
        return []
    return [
        WIBBLE_STRUCT.unpack_from(data, offset)
        for offset in range(0, len(data) - WIBBLE_STRUCT.size + 1, WIBBLE_STRUCT.size)
    ]


def _assign_texture_wibble_attributes(mesh, values):
    if not values or len(values) != len(mesh.vertices):
        return False

    columns = [[] for _ in _PSX_WIBBLE_ATTRIBUTE_NAMES]
    for (u_vel, v_vel, frequency, enabled,
         u_amp, u_phase, v_amp, v_phase, width, height) in values:
        u_angle = u_phase * math.tau / 16.0
        v_angle = v_phase * math.tau / 16.0
        converted = (
            u_vel,
            v_vel,
            frequency,
            enabled,
            u_amp * math.cos(u_angle),
            u_amp * math.sin(u_angle),
            v_amp * math.cos(v_angle),
            v_amp * math.sin(v_angle),
            max(width, 1.0),
            max(height, 1.0),
        )
        for column, value in zip(columns, converted):
            column.append(value)

    try:
        for name, column in zip(_PSX_WIBBLE_ATTRIBUTE_NAMES, columns):
            attribute = mesh.attributes.new(name=name, type="FLOAT", domain="POINT")
            attribute.data.foreach_set("value", column)
        return True
    except Exception:
        return False


def _validated_colour_pulse_channels(manifest):
    """Validate without compacting: buffer codes index this list directly.

    A malformed entry stays in its slot as ``None`` so later valid entries can
    never slide under an earlier code. Readers map a code targeting ``None`` to
    zero and retain the mesh's statically baked frame-zero colour.
    """
    channels = []
    raw_channels = manifest.get("ColourPulseChannels", [])
    if not isinstance(raw_channels, list):
        return channels
    for entry in raw_channels[:255]:
        valid = None
        try:
            keys = entry.get("PortableKeys")
            intervals = entry.get("Intervals")
            raw_initial_key = entry.get("InitialKeyIndex", -1)
            raw_accumulator = entry.get("InitialAccumulator", -1)
            # A package written before this field lerps its keys linearly.
            display_interpolation = entry.get("PortableDisplayInterpolation", False)
            initial_key = int(raw_initial_key)
            accumulator = int(raw_accumulator)
            if not isinstance(keys, list) or not isinstance(intervals, list):
                raise ValueError("pulse arrays are missing")
            if not isinstance(display_interpolation, bool):
                raise ValueError("pulse interpolation domain is not a boolean")
            if not keys or len(keys) != len(intervals) or len(keys) > 255:
                raise ValueError("pulse arrays have inconsistent lengths")
            if (isinstance(raw_initial_key, bool) or isinstance(raw_accumulator, bool) or
                    initial_key != raw_initial_key or accumulator != raw_accumulator):
                raise ValueError("pulse playhead is not integral")
            if not 0 <= initial_key < len(keys) or not 0 <= accumulator <= 255:
                raise ValueError("pulse playhead is outside its byte domain")
            converted_keys = []
            for key in keys:
                if not isinstance(key, list) or len(key) != 4:
                    raise ValueError("pulse key is not RGBA")
                if any(
                        not isinstance(component, (int, float)) or isinstance(component, bool)
                        for component in key):
                    raise ValueError("pulse key contains a non-numeric component")
                converted = tuple(float(component) for component in key)
                if not all(
                        math.isfinite(component) and 0.0 <= component <= 3.402823466e38
                        for component in converted):
                    raise ValueError("pulse key is outside Blender's float domain")
                converted_keys.append(converted)
            converted_intervals = []
            for interval in intervals:
                converted = int(interval)
                if (isinstance(interval, bool) or converted != interval or
                        not 0 <= converted <= 255):
                    raise ValueError("pulse interval is outside its byte domain")
                converted_intervals.append(converted)
            valid = {
                "keys": converted_keys,
                "intervals": converted_intervals,
                "initial_key": initial_key,
                "accumulator": accumulator,
                "display_interpolation": display_interpolation,
            }
        except (AttributeError, TypeError, ValueError, OverflowError):
            pass
        channels.append(valid)
    return channels


def _read_colour_pulse_codes(package, package_dir, primitive, vertex_count, channels):
    path = primitive.get("ColourPulseBuffer")
    if not isinstance(path, str):
        return []
    data = _read_package_bytes(package, package_dir, path)
    if not data or len(data) != vertex_count or not channels:
        return []
    values = [
        code if 0 < code <= len(channels) and channels[code - 1] is not None else 0
        for code in data
    ]
    return values if any(values) else []


def _assign_colour_pulse_attribute(mesh, values):
    if not values or len(values) != len(mesh.vertices):
        return False
    try:
        attribute = mesh.attributes.new(
            name=_PSX_COLOUR_PULSE_ATTRIBUTE,
            type="INT",
            domain="POINT")
        attribute.data.foreach_set("value", values)
        return True
    except Exception:
        return False


def _new_rgba_value(node_tree, value, label=None):
    # Geometry node trees reject ShaderNodeRGB in Blender 5.1. An RGBA Mix
    # with Factor=0 is a geometry-compatible constant and, unlike Combine
    # Color's component defaults, preserves positive overbright values > 1.
    node = node_tree.nodes.new("ShaderNodeMix")
    node.data_type = "RGBA"
    if label:
        node.label = label
    factor = _enabled_socket(node.inputs, "Factor")
    color_a = _enabled_socket(node.inputs, "A")
    color_b = _enabled_socket(node.inputs, "B")
    result = _enabled_socket(node.outputs, "Result")
    if factor is None or color_a is None or color_b is None or result is None:
        raise RuntimeError("Blender RGBA Mix sockets are unavailable")
    factor.default_value = 0.0
    color_a.default_value = value
    color_b.default_value = value
    return result


def _new_clamped_factor(node_tree, time_socket, start, end):
    node = node_tree.nodes.new("ShaderNodeMapRange")
    node.clamp = True
    node.interpolation_type = "LINEAR"
    node_tree.links.new(time_socket, node.inputs["Value"])
    node.inputs["From Min"].default_value = float(start)
    node.inputs["From Max"].default_value = float(end)
    node.inputs["To Min"].default_value = 0.0
    node.inputs["To Max"].default_value = 1.0
    return node.outputs["Result"]


def _new_rgba_mix(node_tree, factor, color_a, color_b):
    node = node_tree.nodes.new("ShaderNodeMix")
    node.data_type = "RGBA"
    factor_input = _enabled_socket(node.inputs, "Factor")
    color_a_input = _enabled_socket(node.inputs, "A")
    color_b_input = _enabled_socket(node.inputs, "B")
    result = _enabled_socket(node.outputs, "Result")
    if factor_input is None or color_a_input is None or color_b_input is None or result is None:
        raise RuntimeError("Blender RGBA Mix sockets are unavailable")
    node_tree.links.new(factor, factor_input)
    node_tree.links.new(color_a, color_a_input)
    color_b_input.default_value = color_b
    return result


def _linear_to_display(value):
    """The sRGB encode that undoes the exporter's DisplayRgbToLinear
    (ModelColourPulseChannel.LinearToDisplay)."""
    value = max(value, 0.0)
    if value <= 0.0031308:
        return value * 12.92
    return 1.055 * math.pow(value, 1.0 / 2.4) - 0.055


def _new_display_to_linear(node_tree, color):
    """Linearize a display-domain RGBA socket with the exporter's own decode
    (PsxGeometryHelpers.DisplayRgbToLinear): c / 12.92 up to 0.04045, else
    ((c + 0.055) / 1.055) ** 2.4. A Switch picks one of the two results, so no
    blend of them is ever drawn. Alpha passes through unchanged."""
    separate = node_tree.nodes.new("FunctionNodeSeparateColor")
    separate.mode = "RGB"
    combine = node_tree.nodes.new("FunctionNodeCombineColor")
    combine.mode = "RGB"
    node_tree.links.new(color, separate.inputs["Color"])
    for name in ("Red", "Green", "Blue"):
        component = separate.outputs[name]
        low = _math_binary(node_tree, "DIVIDE", component, constant=12.92)
        shifted = _math_binary(node_tree, "ADD", component, constant=0.055)
        scaled = _math_binary(node_tree, "DIVIDE", shifted, constant=1.055)
        high = _math_binary(node_tree, "POWER", scaled, constant=2.4)
        above = _math_binary(node_tree, "GREATER_THAN", component, constant=0.04045)
        segment = node_tree.nodes.new("GeometryNodeSwitch")
        segment.input_type = "FLOAT"
        node_tree.links.new(above, segment.inputs["Switch"])
        node_tree.links.new(low, segment.inputs["False"])
        node_tree.links.new(high, segment.inputs["True"])
        node_tree.links.new(segment.outputs["Output"], combine.inputs[name])
    node_tree.links.new(separate.outputs["Alpha"], combine.inputs["Alpha"])
    return combine.outputs["Color"]


def _build_colour_pulse_channel(node_tree, native_frame, channel, channel_number):
    # A v6 channel is lerped in the display domain, as Spider-Man PC lerps the
    # key bytes before its gamma table (SpideyPC.exe 0x00476790): the mix chain
    # below runs on the display colours the keys were linearized from, and its
    # result is linearized again. For the same key pair and playhead that is the
    # value the viewer, the native renderer and the exporter's frame-zero check
    # give; the floored timeline holds it until the next 60 Hz frame.
    display = bool(channel.get("display_interpolation", False))
    keys = channel["keys"]
    if display:
        keys = [
            (_linear_to_display(key[0]), _linear_to_display(key[1]), _linear_to_display(key[2]), key[3])
            for key in keys
        ]
    intervals = channel["intervals"]
    key_index = channel["initial_key"]

    time_socket = native_frame
    if channel["accumulator"]:
        add = node_tree.nodes.new("ShaderNodeMath")
        add.operation = "ADD"
        node_tree.links.new(native_frame, add.inputs[0])
        add.inputs[1].default_value = float(channel["accumulator"])
        time_socket = add.outputs["Value"]

    # Traverse in native playhead order. A zero-duration key is reached by the
    # preceding positive interval, then held forever. If every interval is
    # positive, modulo the whole cycle and continue cyclically.
    order = [(key_index + offset) % len(keys) for offset in range(len(keys))]
    first_zero = next((offset for offset, index in enumerate(order) if intervals[index] == 0), None)
    if first_zero is None:
        cycle = sum(intervals[index] for index in order)
        modulo = node_tree.nodes.new("ShaderNodeMath")
        modulo.operation = "MODULO"
        node_tree.links.new(time_socket, modulo.inputs[0])
        modulo.inputs[1].default_value = float(cycle)
        time_socket = modulo.outputs["Value"]
        segment_count = len(order)
    else:
        segment_count = first_zero

    current = _new_rgba_value(
        node_tree,
        keys[order[0]],
        label=f"Pulse {channel_number} Key {order[0]}")
    start = 0
    for offset in range(segment_count):
        current_index = order[offset]
        next_index = order[(offset + 1) % len(order)]
        interval = intervals[current_index]
        factor = _new_clamped_factor(node_tree, time_socket, start, start + interval)
        current = _new_rgba_mix(node_tree, factor, current, keys[next_index])
        start += interval
    if display:
        return _new_display_to_linear(node_tree, current)
    return current


def _colour_pulse_table_signature(channels, scene_fps):
    canonical = _json({"channels": channels, "scene_fps": scene_fps}).encode("utf-8")
    return hashlib.sha256(canonical).hexdigest()


def _make_colour_pulse_node_group(channels):
    scene = bpy.context.scene
    scene_fps = max(float(scene.render.fps) / max(float(scene.render.fps_base), 1e-9), 1e-9)
    signature = _colour_pulse_table_signature(channels, scene_fps)
    for candidate in bpy.data.node_groups:
        if candidate.get("neversoft_psx_colour_pulse_signature") == signature:
            return candidate
    group_name = f"{_PSX_COLOUR_PULSE_GROUP} {signature[:12]}"
    existing = bpy.data.node_groups.get(group_name)
    if existing is not None:
        group_name = f"{_PSX_COLOUR_PULSE_GROUP} {signature}"

    group = bpy.data.node_groups.new(group_name, "GeometryNodeTree")
    group.interface.new_socket(name="Geometry", in_out="INPUT", socket_type="NodeSocketGeometry")
    group.interface.new_socket(name="Geometry", in_out="OUTPUT", socket_type="NodeSocketGeometry")
    group_input = group.nodes.new("NodeGroupInput")
    group_output = group.nodes.new("NodeGroupOutput")

    timeline = group.nodes.new("ShaderNodeValue")
    timeline.label = "PS1 60 Hz timeline"
    driver = timeline.outputs[0].driver_add("default_value").driver
    driver.expression = f"(frame - 1.0) * {60.0 / scene_fps:.17g}"
    floor = group.nodes.new("ShaderNodeMath")
    floor.operation = "FLOOR"
    group.links.new(timeline.outputs[0], floor.inputs[0])
    native_frame = floor.outputs["Value"]

    original = group.nodes.new("GeometryNodeInputNamedAttribute")
    original.data_type = "FLOAT_COLOR"
    original.inputs["Name"].default_value = _VERTEX_COLOR_LAYER
    pulse_code = group.nodes.new("GeometryNodeInputNamedAttribute")
    pulse_code.data_type = "INT"
    pulse_code.inputs["Name"].default_value = _PSX_COLOUR_PULSE_ATTRIBUTE

    select = group.nodes.new("GeometryNodeIndexSwitch")
    select.data_type = "RGBA"
    while len(select.index_switch_items) < len(channels) + 1:
        select.index_switch_items.new()
    group.links.new(pulse_code.outputs["Attribute"], select.inputs["Index"])
    group.links.new(original.outputs["Attribute"], select.inputs[1])
    for index, channel in enumerate(channels, start=1):
        if channel is None:
            group.links.new(original.outputs["Attribute"], select.inputs[index + 1])
        else:
            color = _build_colour_pulse_channel(group, native_frame, channel, index)
            group.links.new(color, select.inputs[index + 1])

    # Portable keys are already transformed. A PS1 channel is interpolated in
    # that linear output domain (matching the GLB/viewer contract), while the
    # native static bake interpolates packet bytes before its nonlinear colour
    # transform, so serialized accumulators can make those two frame-zero
    # values differ. A v6 channel is interpolated in the display domain, but
    # its continuous lerp can still sit up to a byte from the rounded bake.
    # Keep Blender frame 1 exactly on the baked Color fallback; subsequent
    # native frames use the portable evaluator.
    after_frame_zero = group.nodes.new("ShaderNodeMath")
    after_frame_zero.operation = "GREATER_THAN"
    group.links.new(native_frame, after_frame_zero.inputs[0])
    after_frame_zero.inputs[1].default_value = 0.0
    frame_zero_switch = group.nodes.new("GeometryNodeSwitch")
    frame_zero_switch.input_type = "RGBA"
    group.links.new(after_frame_zero.outputs["Value"], frame_zero_switch.inputs["Switch"])
    group.links.new(original.outputs["Attribute"], frame_zero_switch.inputs["False"])
    group.links.new(select.outputs["Output"], frame_zero_switch.inputs["True"])

    store = group.nodes.new("GeometryNodeStoreNamedAttribute")
    store.data_type = "FLOAT_COLOR"
    store.domain = "CORNER"
    store.inputs["Name"].default_value = _VERTEX_COLOR_LAYER
    group.links.new(group_input.outputs["Geometry"], store.inputs["Geometry"])
    group.links.new(frame_zero_switch.outputs["Output"], store.inputs["Value"])
    group.links.new(store.outputs["Geometry"], group_output.inputs["Geometry"])
    group["neversoft_psx_colour_pulse_channels"] = len(channels)
    group["neversoft_psx_colour_pulse_signature"] = signature
    return group


def _enable_colour_pulse_modifier(obj, channels):
    group = _make_colour_pulse_node_group(channels)
    modifier = obj.modifiers.new(name=_PSX_COLOUR_PULSE_GROUP, type="NODES")
    modifier.node_group = group
    obj["neversoft_psx_colour_pulse"] = True


def _named_float(node_tree, name):
    node = node_tree.nodes.new("ShaderNodeAttribute")
    node.attribute_name = name
    return node.outputs["Fac"]


def _math_binary(node_tree, operation, left, right=None, constant=None):
    node = node_tree.nodes.new("ShaderNodeMath")
    node.operation = operation
    node_tree.links.new(left, node.inputs[0])
    if right is not None:
        node_tree.links.new(right, node.inputs[1])
    elif constant is not None:
        node.inputs[1].default_value = constant
    return node.outputs["Value"]


def _math_unary(node_tree, operation, value):
    node = node_tree.nodes.new("ShaderNodeMath")
    node.operation = operation
    node_tree.links.new(value, node.inputs[0])
    return node.outputs["Value"]


def _enable_psx_texture_wibble_material(material):
    if material is None or not material.use_nodes or material.get("neversoft_psx_texture_wibble"):
        return
    node_tree = material.node_tree
    image_nodes = [node for node in node_tree.nodes
                   if node.bl_idname == "ShaderNodeTexImage" or node.get("neversoft_standard_unlit_sampler")]
    if not image_nodes:
        return

    # The driver converts Blender timeline frames to the PS1's 60 Hz Xblank
    # counter while remaining independent of the scene's chosen frame rate
    # (fps / fps_base, which whole_frame_rate.py can set above 1).
    render = bpy.context.scene.render
    scene_fps = max(float(render.fps) / max(float(render.fps_base), 1e-9), 1e-9)
    time_node = node_tree.nodes.new("ShaderNodeValue")
    time_node.label = "PS1 Xblanks"
    driver = time_node.outputs[0].driver_add("default_value").driver
    driver.expression = f"(frame - 1.0) * {60.0 / scene_fps:.12g}"
    native_time = time_node.outputs[0]

    u_velocity = _named_float(node_tree, _PSX_WIBBLE_ATTRIBUTE_NAMES[0])
    v_velocity = _named_float(node_tree, _PSX_WIBBLE_ATTRIBUTE_NAMES[1])
    frequency = _named_float(node_tree, _PSX_WIBBLE_ATTRIBUTE_NAMES[2])
    enabled = _named_float(node_tree, _PSX_WIBBLE_ATTRIBUTE_NAMES[3])
    u_cos_phase = _named_float(node_tree, _PSX_WIBBLE_ATTRIBUTE_NAMES[4])
    u_sin_phase = _named_float(node_tree, _PSX_WIBBLE_ATTRIBUTE_NAMES[5])
    v_cos_phase = _named_float(node_tree, _PSX_WIBBLE_ATTRIBUTE_NAMES[6])
    v_sin_phase = _named_float(node_tree, _PSX_WIBBLE_ATTRIBUTE_NAMES[7])
    texture_width = _named_float(node_tree, _PSX_WIBBLE_ATTRIBUTE_NAMES[8])
    texture_height = _named_float(node_tree, _PSX_WIBBLE_ATTRIBUTE_NAMES[9])

    # baseAngle = Xblanks * Frequency * 2pi / (1024 * 64). Phase coefficients
    # are stored as amp*cos(phase) and amp*sin(phase), so their interpolation
    # reproduces interpolation of the per-vertex UV offsets across each face.
    angle = _math_binary(node_tree, "MULTIPLY", native_time, frequency)
    angle = _math_binary(node_tree, "MULTIPLY", angle, constant=6.283185307179586 / 65536.0)
    sine = _math_unary(node_tree, "SINE", angle)
    cosine = _math_unary(node_tree, "COSINE", angle)

    def animated_axis(velocity, cos_phase, sin_phase, texture_size):
        scroll = _math_binary(node_tree, "MULTIPLY", native_time, velocity)
        scroll = _math_binary(node_tree, "MULTIPLY", scroll, constant=1.0 / 4096.0)
        scroll = _math_binary(node_tree, "DIVIDE", scroll, texture_size)
        wave_sine = _math_binary(node_tree, "MULTIPLY", sine, cos_phase)
        wave_cosine = _math_binary(node_tree, "MULTIPLY", cosine, sin_phase)
        wave = _math_binary(node_tree, "ADD", wave_sine, wave_cosine)
        wave = _math_binary(node_tree, "DIVIDE", wave, texture_size)
        offset = _math_binary(node_tree, "ADD", scroll, wave)
        return _math_binary(node_tree, "MULTIPLY", offset, enabled)

    u_offset = animated_axis(u_velocity, u_cos_phase, u_sin_phase, texture_width)
    v_offset = animated_axis(v_velocity, v_cos_phase, v_sin_phase, texture_height)
    v_offset = _math_binary(node_tree, "MULTIPLY", v_offset, constant=-1.0)

    combine = node_tree.nodes.new("ShaderNodeCombineXYZ")
    node_tree.links.new(u_offset, combine.inputs["X"])
    node_tree.links.new(v_offset, combine.inputs["Y"])
    uv_map = node_tree.nodes.new("ShaderNodeUVMap")
    uv_map.uv_map = "UVMap"
    add = node_tree.nodes.new("ShaderNodeVectorMath")
    add.operation = "ADD"
    node_tree.links.new(uv_map.outputs["UV"], add.inputs[0])
    node_tree.links.new(combine.outputs["Vector"], add.inputs[1])
    for image_node in image_nodes:
        node_tree.links.new(add.outputs["Vector"], image_node.inputs["Vector"])

    material["neversoft_psx_texture_wibble"] = True


def _assign_colors(mesh, colors):
    if not colors:
        return
    # The package carries float32 scene-linear multipliers, not sRGB bytes.
    # BYTE_COLOR would quantize RGB through eight-bit sRGB storage even for
    # normalized n/15, n/31 or n/255 values. Retain the portable input for
    # every primitive, independent of its platform, material or texture.
    # Float storage also preserves overbright and animated pulse values.
    # Failure to retain these inputs must fail export, not publish a colorless
    # model. Only the optional active-layer UI selection below is best-effort.
    color_layer = mesh.color_attributes.new(name="Color", type="FLOAT_COLOR", domain="CORNER")
    # The per-corner RNA .color setter clamps negative components even on a
    # FLOAT_COLOR layer. Bulk float32 transfer preserves signed/HDR values and
    # avoids a Python property assignment for every corner. CORNER order comes
    # from the mesh's actual indexed loops, not the source vertex order.
    loop_colors = array("f", (
        component
        for loop in mesh.loops
        for component in colors[loop.vertex_index]
    ))
    color_layer.data.foreach_set("color", loop_colors)
    try:
        mesh.color_attributes.active_color = color_layer
    except Exception:
        pass


def _matrix_from_manifest(values, root):
    values = list(values or [])
    if len(values) != 16:
        return root.copy()
    # Manifest transforms come from System.Numerics.Matrix4x4. Transpose from
    # its row-vector layout so Blender receives translation in the final column,
    # then pre-multiply by the root matrix (Y-up -> Z-up axis swap, plus the PSX
    # downscale) so the model stands upright and metres-sized in Blender's Z-up
    # viewport.
    base = Matrix(
        (
            (values[0], values[4], values[8], values[12]),
            (values[1], values[5], values[9], values[13]),
            (values[2], values[6], values[10], values[14]),
            (values[3], values[7], values[11], values[15]),
        )
    )
    return root @ base


def _worldzone_leaf_metadata(primitive):
    """Draw-order metadata: the worldzone leaf record or the generic
    draw_order kind (DDM decal ranks, PSX coplanar overlays) — both carry the
    same camelCase drawIndex/passIndex/overlapGroup/blendOffset keys."""
    for item in primitive.get("NativeMetadata", []):
        if item.get("kind") in ("ps2_worldzone_leaf", "draw_order"):
            return item
    return None


def _worldzone_billboard_metadata(primitive):
    for item in primitive.get("NativeMetadata", []):
        if item.get("kind") == "ps2_worldzone_billboard":
            return item
    return None


def _psx_axial_billboard_metadata(primitive):
    for item in primitive.get("NativeMetadata", []):
        if item.get("kind") == "psx_axial_billboard":
            return item
    return None


def _has_draw_order(leaf_meta):
    if leaf_meta is None:
        return False
    return (leaf_meta.get("renderOrder") is not None
            or int(leaf_meta.get("drawIndex", -1)) >= 0)


def _draw_order_sort_key(item):
    """(drawIndex-if-present, legacy renderOrder, leafIndex, node, prim)."""
    leaf_meta = item[5] or {}
    draw_index = int(leaf_meta.get("drawIndex", -1))
    return (
        draw_index if draw_index >= 0 else 0x7FFFFFFF,
        int(leaf_meta.get("renderOrder", 0x7FFFFFFF)),
        int(leaf_meta.get("leafIndex", item[0])),
        item[0],
        item[3],
    )


def _apply_worldzone_blend_offset(obj, leaf_meta):
    """Separate coplanar multi-pass worldzone layers at OBJECT level.

    The converter exports vertices at their authored positions (it no longer
    bakes a depth-bias offset into the mesh) and instead ships the separation
    vector in the leaf metadata, in mesh-local export units. EEVEE has no
    draw-order control for blended surfaces, so without a tiny offset the
    stacked terrain passes z-fight. Applying it to obj.location keeps the mesh
    data pristine — clear the offset (or re-zero obj.location) to recover the
    exact authored geometry."""
    offset = leaf_meta.get("blendOffset")
    if not offset or len(offset) != 3:
        return
    local = Vector((float(offset[0]), float(offset[1]), float(offset[2])))
    if local.length == 0.0:
        return
    world = obj.matrix_world.to_3x3() @ local
    obj.location = obj.location + world
    obj["neversoft_blend_offset"] = [world.x, world.y, world.z]


def _get_or_create_billboard_target():
    """Return the scene's active camera, creating a placeholder Empty if none
    exists. Cached on the scene so subsequent billboards reuse the same target."""
    scene = bpy.context.scene
    stored = scene.get("neversoft_billboard_target_name")
    if stored:
        target = bpy.data.objects.get(stored)
        if target is not None:
            return target
    if scene.camera is not None:
        target = scene.camera
    else:
        target = bpy.data.objects.new("NeversoftBillboardTarget", None)
        target.empty_display_type = 'PLAIN_AXES'
        target.empty_display_size = 1.0
        bpy.context.collection.objects.link(target)
    scene["neversoft_billboard_target_name"] = target.name
    return target


def _get_or_create_billboard_collection():
    """Return (and lazily create) a "NeversoftBillboards" collection so users
    can hide/show all imported billboard quads in one click."""
    scene = bpy.context.scene
    coll = bpy.data.collections.get("NeversoftBillboards")
    if coll is None:
        coll = bpy.data.collections.new("NeversoftBillboards")
        scene.collection.children.link(coll)
    return coll


def _get_or_create_sky_collection():
    """Return (and lazily create) a "NeversoftSky" collection so users can
    hide the level's sky dome (a giant placed shell around the level) in one
    click."""
    scene = bpy.context.scene
    coll = bpy.data.collections.get("NeversoftSky")
    if coll is None:
        coll = bpy.data.collections.new("NeversoftSky")
        scene.collection.children.link(coll)
    return coll


def _is_sky_primitive(primitive, node, mesh_entry):
    """True when the converter tagged this geometry as a PSX sky dome — via
    primitive metadata kind "psx_sky" or the exporter's sky__ name prefix."""
    for meta in primitive.get("NativeMetadata") or []:
        if isinstance(meta, dict) and meta.get("kind") == "psx_sky":
            return True
    node_name = node.get("Name") or ""
    mesh_name = mesh_entry.get("Name") or ""
    return node_name.startswith("sky__") or mesh_name.startswith("sky__")


def _apply_billboard_constraint(obj, mesh, billboard_meta):
    """Attach a Track-To constraint so the quad faces the active camera while
    staying upright. The mesh comes in already centered on the pivot AND
    pre-scaled by the converter's coordinateScale (ModelDocumentGeometryAdapter
    runs LocalizePs2Vertices on every primitive, including billboards). The
    node transform set on the obj puts its origin at pivotCenter * scale in
    Blender world space — exactly where the rotation pivot needs to be.

    Track-To replaces the rotation part of obj.matrix_world, so we bake the
    Y_UP_TO_Z_UP axis swap into the mesh vertices and strip it from
    obj.matrix_world (keeping just the translation). That way the constraint
    is free to orient the obj per-frame without disturbing the axis swap.

    P1 diagnostic on z_sm found every Format-B billboard is axis-aligned with
    axis=(0,1,0) in PS2 space, which becomes world Z up after Y_UP_TO_Z_UP.
    After the bake, the quad's face normal is mesh-local -Y and its vertical
    edge is mesh-local +Z, so track_axis='TRACK_NEGATIVE_Y' + up_axis='UP_Z'
    keeps the quad facing the target with rotation locked to world Z."""
    mesh.transform(Y_UP_TO_Z_UP)
    # obj.matrix_world.translation == Y_UP_TO_Z_UP @ (pivotCenter_ps2 * scale)
    # — the obj origin in Blender world. Replace matrix_world with just that
    # translation so the constraint controls all rotation.
    translation = obj.matrix_world.translation.copy()
    obj.matrix_world = Matrix.Translation(translation)

    target = _get_or_create_billboard_target()
    constraint = obj.constraints.new(type='TRACK_TO')
    constraint.target = target
    constraint.track_axis = 'TRACK_NEGATIVE_Y'
    constraint.up_axis = 'UP_Z'

    obj["neversoft_billboard_kind"] = billboard_meta.get("billboardKind", "ScreenAligned")
    obj["neversoft_billboard_anchor"] = list(billboard_meta.get("anchor", [0.0, 0.0, 0.0]))
    obj["neversoft_billboard_size"] = list(billboard_meta.get("size", [0.0, 0.0]))
    obj["neversoft_billboard_pivot"] = list(billboard_meta.get("pivot", [0.0, 0.0, 0.0]))
    obj["neversoft_billboard_axis"] = list(billboard_meta.get("axis", [0.0, 0.0, 0.0]))


def _apply_axial_billboard_constraint(obj, mesh, billboard_meta):
    """PSX sprite-vertex quad (kind "psx_axial_billboard"): a billboard that
    rotates about ONE authored axis to face the camera (the engine re-derives
    the quad's perpendicular from the projected axis every frame). The
    converter bakes a head-on facing (quad normal = mesh-local glTF +Z
    projected perpendicular to the axis), so a Locked Track constraint with
    the axis locked reproduces the runtime behavior while the axis-locked
    rotation keeps the quad anchored on its trunk/mast.

    Constraints replace the rotation part of obj.matrix_world, so bake the
    node's world rotation (the Y_UP_TO_Z_UP swap from the manifest root; the
    sprite nodes themselves ship identity rotations) into the mesh vertices
    and keep just translation+scale on the object. Post-bake, the corpus'
    universally model-Y-vertical axis is object-local Z and the quad's face
    normal is -Y, so lock_axis='LOCK_Z' + track_axis='TRACK_NEGATIVE_Y'.
    The 5,241-mesh corpus census found every sprite anchor on the mesh-local Y axis,
    so the rotation pivot (the object origin)
    is always on the anchor line."""
    axis = billboard_meta.get("axis") or [0.0, 1.0, 0.0]
    loc, rot, scale = obj.matrix_world.decompose()
    baked_axis = rot @ Vector((float(axis[0]), float(axis[1]), float(axis[2])))
    if not (abs(baked_axis.z) >= abs(baked_axis.x)
            and abs(baked_axis.z) >= abs(baked_axis.y)):
        # Non-vertical axis (absent from the corpus): keep the static bake.
        return

    mesh.transform(rot.to_matrix().to_4x4())
    obj.matrix_world = Matrix.LocRotScale(loc, None, scale)

    target = _get_or_create_billboard_target()
    constraint = obj.constraints.new(type='LOCKED_TRACK')
    constraint.target = target
    constraint.track_axis = 'TRACK_NEGATIVE_Y'
    constraint.lock_axis = 'LOCK_Z'

    obj["neversoft_billboard_kind"] = "PsxAxial"
    obj["neversoft_billboard_anchor"] = list(billboard_meta.get("anchor", [0.0, 0.0, 0.0]))
    obj["neversoft_billboard_axis"] = list(axis)


_LOCKED_BILLBOARD_AXES = {
    (1.0, 0.0, 0.0): ('LOCK_X', 'TRACK_X'),
    (0.0, 1.0, 0.0): ('LOCK_Y', 'TRACK_Y'),
    (0.0, 0.0, 1.0): ('LOCK_Z', 'TRACK_Z'),
    (-1.0, 0.0, 0.0): (None, 'TRACK_NEGATIVE_X'),
    (0.0, -1.0, 0.0): (None, 'TRACK_NEGATIVE_Y'),
    (0.0, 0.0, -1.0): (None, 'TRACK_NEGATIVE_Z'),
}


def _locked_billboard_axes(declaration, context):
    """Map a declared bone-local lock axis and front onto Locked Track's own-axis enums.

    The package writes such a bone in its own frame, so both are one of the bone's
    axes; anything else is refused rather than approximated."""
    def axis_key(values, name):
        if not isinstance(values, list) or len(values) != 3:
            raise RuntimeError(f"{context}: {name} must be three numbers")
        key = tuple(float(value) for value in values)
        if key not in _LOCKED_BILLBOARD_AXES:
            raise RuntimeError(f"{context}: {name} {key} is not one of the bone's own axes")
        return key

    lock_axis = _LOCKED_BILLBOARD_AXES[axis_key(declaration.get("Axis"), "Axis")][0]
    track_axis = _LOCKED_BILLBOARD_AXES[axis_key(declaration.get("Front"), "Front")][1]
    if lock_axis is None:
        raise RuntimeError(f"{context}: the lock axis must be a positive bone axis")
    if lock_axis[-1] == track_axis[-1]:
        raise RuntimeError(f"{context}: the front cannot lie along the lock axis")
    return lock_axis, track_axis


def _apply_node_locked_billboards(manifest, armatures):
    """Turn bones that the source faces to the camera about one of their own axes.

    Doctor Octopus's tentacle ribbon points (Spider-Man PS1: the ribbon draw
    0x8002F828 turns each point's side toward the camera position every frame)
    arrive as bones declaring NodeLockedBillboard. Each gets a Locked Track
    constraint: the declared axis stays locked and the declared front aims at
    the target. The target is the scene camera when the package or the scene
    has one. Without a camera the constraint is left with no target and does
    nothing: the facing baked into the bones' keys (front toward source +Z)
    stays until a camera is assigned as the constraint's target."""
    camera = bpy.context.scene.camera
    for skeleton_index, skeleton in enumerate(manifest.get("Skeletons", [])):
        if not (0 <= skeleton_index < len(armatures)):
            continue
        armature_obj, bone_names = armatures[skeleton_index]
        if armature_obj is None:
            continue
        for bone_index, bone in enumerate(skeleton.get("Bones", [])):
            declaration = bone.get("NodeLockedBillboard")
            if declaration is None or not (0 <= bone_index < len(bone_names)):
                continue
            context = f"Bone '{bone_names[bone_index]}'"
            if declaration.get("Aim") != "CameraPosition":
                raise RuntimeError(f"{context}: only camera-position facing is declared by the package")
            lock_axis, track_axis = _locked_billboard_axes(declaration, context)
            pose_bone = armature_obj.pose.bones[bone_names[bone_index]]
            constraint = pose_bone.constraints.new(type='LOCKED_TRACK')
            constraint.name = "neversoft_node_locked_billboard"
            constraint.lock_axis = lock_axis
            constraint.track_axis = track_axis
            if camera is not None:
                constraint.target = camera
            pose_bone["neversoft_node_locked_billboard"] = json.dumps(declaration, separators=(',', ':'))


def _object_build_items(manifest):
    meshes = manifest.get("Meshes", [])
    items = []
    has_worldzone_order = False
    for node_index, node in enumerate(manifest.get("Nodes", [])):
        mesh_index = node.get("MeshIndex")
        if mesh_index is None or mesh_index < 0 or mesh_index >= len(meshes):
            continue
        mesh_entry = meshes[mesh_index]
        for prim_index, primitive in enumerate(mesh_entry.get("Primitives", [])):
            leaf_meta = _worldzone_leaf_metadata(primitive)
            if _has_draw_order(leaf_meta):
                has_worldzone_order = True
            items.append((node_index, node, mesh_entry, prim_index, primitive, leaf_meta))

    if has_worldzone_order:
        # drawIndex is the converter's exact draw rank (added in B1);
        # (renderOrder, leafIndex) is the equivalent legacy composite for
        # packages exported before it existed.
        items.sort(key=_draw_order_sort_key)
    return items


def _flat_matrix(values):
    """Convert a 16-float row-major System.Numerics.Matrix4x4 into a mathutils Matrix.
    Transposes from row-vector to column-vector convention."""
    if not values or len(values) != 16:
        return Matrix.Identity(4)
    return Matrix((
        (values[0], values[4], values[8], values[12]),
        (values[1], values[5], values[9], values[13]),
        (values[2], values[6], values[10], values[14]),
        (values[3], values[7], values[11], values[15]),
    ))


def _validated_joint_local_bindings(manifest, package, package_dir):
    """Validate the opt-in raw-joint-local representation before building a scene.

    Identity inverse binds require identity edit rests, not a neutral authored
    bind pose. The producer supplies the original finite TRS explicitly: a
    second decomposition of a singular matrix can choose a different rotation.
    Nothing is inferred from source kind, bone names, or a zero determinant.
    Ordinary packages do not enter this validation or change their old path.
    """
    identity = [1.0 if i % 5 == 0 else 0.0 for i in range(16)]
    skeletons = manifest.get("Skeletons", [])
    validated = {}

    def reject(context, reason):
        raise RuntimeError(f"Joint-local identity-bind {context}: {reason}.")

    def finite_array(value, length, context):
        if not isinstance(value, list) or len(value) != length:
            reject(context, f"expected {length} finite numbers")
        for component in value:
            if (isinstance(component, bool) or not isinstance(component, (int, float))
                    or not math.isfinite(component)):
                reject(context, "values must be finite numbers")
        return value

    def require_identity(value, context):
        if finite_array(value, 16, context) != identity:
            reject(context, "matrix must be exactly identity")

    def require_index(value, count, context):
        if type(value) is not int or not (0 <= value < count):
            reject(context, "index is out of range")
        return value

    def require_count(value, context, minimum=0):
        if type(value) is not int or value < minimum:
            reject(context, f"count must be an integer >= {minimum}")
        return value

    def exact_buffer(path, byte_count, context):
        data = _read_package_bytes(package, package_dir, path)
        if data is None or len(data) != byte_count:
            reject(context, f"buffer must contain exactly {byte_count} bytes")
        return data

    def require_unit_rotation(values, context):
        if abs(sum(component * component for component in values) - 1.0) > 1.0e-6:
            reject(context, "rotation quaternion must be unit length")

    for skeleton_index, skeleton in enumerate(skeletons):
        mode = skeleton.get("BindMode")
        if mode is None:
            continue
        context = f"skeleton {skeleton_index}"
        if mode != _JOINT_LOCAL_BIND_MODE:
            reject(context, f"unsupported BindMode {mode!r}")
        require_identity(skeleton.get("RootTransform"), context + " root")
        bones = skeleton.get("Bones", [])
        if not isinstance(bones, list) or not bones:
            reject(context, "marked skeleton must contain bones")
        bind_trs = []
        for bone_index, bone in enumerate(bones):
            bone_context = f"{context} bone {bone_index}"
            if type(bone.get("ParentIndex")) is not int or bone["ParentIndex"] != -1:
                reject(bone_context, "bones must be flat with ParentIndex -1")
            require_identity(bone.get("InverseBindMatrix"), bone_context + " inverse bind")
            source = finite_array(bone.get("LocalTransform"), 16, bone_context + " local matrix")
            if [source[i] for i in (3, 7, 11, 15)] != [0.0, 0.0, 0.0, 1.0]:
                reject(bone_context, "local matrix must be affine")
            translation = finite_array(bone.get("BindTranslation"), 3, bone_context + " translation")
            rotation = finite_array(bone.get("BindRotation"), 4, bone_context + " rotation")
            scale = finite_array(bone.get("BindScale"), 3, bone_context + " scale")
            require_unit_rotation(rotation, bone_context)
            if translation != source[12:15]:
                reject(bone_context, "bind translation does not match the local matrix")
            trs = (Vector(translation), Quaternion((rotation[3], *rotation[:3])), Vector(scale))
            if not all(math.isfinite(value) for component in trs for value in component):
                reject(bone_context, "explicit bind TRS exceeds finite Blender storage")
            rebuilt = Matrix.LocRotScale(*trs)
            if not all(math.isfinite(value) for row in rebuilt for value in row):
                reject(bone_context, "explicit bind TRS recomposition is nonfinite")
            largest = max(abs(source[row * 4 + column]) for row in range(3) for column in range(3))
            error = max(abs(source[row * 4 + column] - rebuilt[column][row])
                        for row in range(3) for column in range(3))
            if not math.isfinite(error) or error > 1.0e-6 * largest:
                reject(bone_context, "explicit bind TRS does not reproduce the local matrix")
            bind_trs.append(trs)
        validated[skeleton_index] = bind_trs

    if not validated:
        return validated

    marked_meshes = set()
    meshes = manifest.get("Meshes", [])
    for mesh_index, mesh in enumerate(meshes):
        for primitive_index, primitive in enumerate(mesh.get("Primitives", [])):
            skin = primitive.get("Skin")
            if skin is None:
                continue
            context = f"mesh {mesh_index} primitive {primitive_index}"
            skeleton_index = require_index(skin.get("SkeletonIndex"), len(skeletons), context + " skin")
            if skeleton_index not in validated:
                continue
            marked_meshes.add(mesh_index)
            if primitive.get("MorphTargets"):
                reject(context, "morph targets are not supported by this bind mode")
            vertex_count = require_count(primitive.get("VertexCount"), context + " vertices")
            influence_count = require_count(skin.get("InfluenceCount"), context + " influences")
            if influence_count != vertex_count:
                reject(context, "influences must parallel every vertex")
            vertices = exact_buffer(primitive.get("VertexBuffer"), vertex_count * VERTEX_STRUCT.size,
                                    context + " vertices")
            for vertex in VERTEX_STRUCT.iter_unpack(vertices):
                if not all(math.isfinite(value) for value in vertex[:3]):
                    reject(context, "vertex positions must be finite")
            influences = exact_buffer(skin.get("InfluenceBuffer"), influence_count * SKIN_STRUCT.size,
                                      context + " influences")
            for influence in SKIN_STRUCT.iter_unpack(influences):
                weights = influence[4:]
                if weights.count(1.0) != 1 or any(weight not in (0.0, 1.0) for weight in weights):
                    reject(context, "each vertex must have exactly one weight 1 and three weights 0")
                require_index(influence[weights.index(1.0)], len(validated[skeleton_index]),
                              context + " active joint")
            index_count = require_count(primitive.get("IndexCount"), context + " indices")
            if index_count % 3 != 0:
                reject(context, "indices must form complete triangles")
            indices = exact_buffer(primitive.get("IndexBuffer"), index_count * INDEX_STRUCT.size,
                                   context + " indices")
            for (index,) in INDEX_STRUCT.iter_unpack(indices):
                require_index(index, vertex_count, context + " vertex")

    # The ordinary importer has its own placement policy. Until the marked
    # representation is proved with placement, every placing node and ancestor
    # must be identity; checking only the direct mesh node is insufficient.
    nodes = manifest.get("Nodes", [])
    parents = [[] for _ in nodes]
    for node_index, node in enumerate(nodes):
        for child_index in node.get("ChildNodeIndices", []):
            require_index(child_index, len(nodes), f"node {node_index} child")
            parents[child_index].append(node_index)
    checked_nodes = set()

    def check_node(node_index, visiting):
        if node_index in visiting:
            reject(f"node {node_index}", "marked mesh ancestry contains a cycle")
        if node_index in checked_nodes:
            return
        require_identity(nodes[node_index].get("Transform"), f"node {node_index} transform")
        for parent_index in parents[node_index]:
            check_node(parent_index, visiting | {node_index})
        checked_nodes.add(node_index)

    for node_index, node in enumerate(nodes):
        if node.get("MeshIndex") in marked_meshes:
            check_node(node_index, set())

    for animation_index, animation in enumerate(manifest.get("Animations", [])):
        context = f"animation {animation_index}"
        morph = animation.get("MorphChannel")
        if morph and morph.get("MeshIndex") in marked_meshes:
            reject(context, "morph animation is not supported by this bind mode")
        seen_channels = set()
        target_skeletons = set()
        for channel in animation.get("Channels", []):
            skeleton_index = require_index(channel.get("SkeletonIndex"), len(skeletons), context + " skeleton")
            target_skeletons.add(skeleton_index)
            if skeleton_index not in validated:
                continue
            bone_index = require_index(channel.get("BoneIndex"), len(validated[skeleton_index]), context + " bone")
            property_name = channel.get("Property")
            stride = {"Translation": 3, "Rotation": 4, "Scale": 3}.get(property_name)
            if stride is None or type(channel.get("ValueStride")) is not int or channel["ValueStride"] != stride:
                reject(context, "channel property/stride is invalid")
            key = (skeleton_index, bone_index, property_name)
            if key in seen_channels:
                reject(context, "duplicate bone/property channel")
            seen_channels.add(key)
            if channel.get("Interpolation") not in ("Linear", "Step"):
                reject(context, "only Linear or Step interpolation is supported")
            key_count = require_count(channel.get("KeyCount"), context + " keys", minimum=1)
            times_data = exact_buffer(channel.get("TimesBuffer"), key_count * ANIM_FLOAT_STRUCT.size,
                                      context + " times")
            times = [value for (value,) in ANIM_FLOAT_STRUCT.iter_unpack(times_data)]
            if (any(not math.isfinite(time) or time < 0.0 for time in times)
                    or any(times[i] <= times[i - 1] for i in range(1, key_count))):
                reject(context, "times must be finite, nonnegative and strictly increasing")
            values_data = exact_buffer(channel.get("ValuesBuffer"), key_count * stride * ANIM_FLOAT_STRUCT.size,
                                       context + " values")
            values = [value for (value,) in ANIM_FLOAT_STRUCT.iter_unpack(values_data)]
            if not all(math.isfinite(value) for value in values):
                reject(context, "channel values must be finite")
            if property_name == "Rotation":
                for offset in range(0, len(values), stride):
                    require_unit_rotation(values[offset:offset + stride], context)
        if len(target_skeletons) > 1 and any(index in validated for index in target_skeletons):
            # The current action builder makes one Action per clip. Bone names
            # are only unique within a rig, so sharing it across rigs can alias
            # FCurve paths. Keep this opt-in contract single-rig per clip.
            reject(context, "a joint-local clip must target only one skeleton")

    return validated


def _local_bind_trs(bone):
    """Return a manifest bone's parent-relative bind TRS in Blender's
    column-vector convention.

    Blender edit bones represent the translation and rotation used by the
    PSX/PS2/RW rigs. Keeping that split explicit gives animation channels the
    exact edit-bone basis they must be converted against. Scaled, reflected,
    or sheared binds cannot be represented exactly by this edit-bone path and
    are rejected instead of silently producing plausible-but-corrupt skinning.
    """
    matrix = _flat_matrix(bone.get("LocalTransform"))
    translation, rotation, scale = matrix.decompose()
    scale_error = max(abs(scale[i] - 1.0) for i in range(3))
    rigid = Matrix.LocRotScale(translation, rotation, (1.0, 1.0, 1.0))
    linear_error = max(
        abs(matrix[row][column] - rigid[row][column])
        for row in range(3)
        for column in range(3)
    )
    if scale_error > 1.0e-4 or linear_error > 1.0e-4:
        bone_name = bone.get("Name") or "<unnamed>"
        raise RuntimeError(
            f"Bone '{bone_name}' has an unsupported non-rigid bind matrix "
            f"(scale {tuple(round(scale[i], 6) for i in range(3))}, "
            f"linear error {linear_error:.6g})."
        )
    return translation, rotation, scale


def _edit_bone_local_matrix(bone):
    translation, rotation, _scale = _local_bind_trs(bone)
    return Matrix.LocRotScale(translation, rotation, (1.0, 1.0, 1.0))


def _make_armatures(manifest, root, joint_local_bindings=None, static_parent_scales=None):
    """Create one Blender Armature object per ModelSkeleton in the manifest.

    Returns a list of (armature_obj, [bone_name, ...]) tuples indexed by
    skeleton index, with (None, []) for empty/missing entries. Bone names match
    the order of the IR's joint indices so a primitive's per-vertex JOINTS_0
    entries resolve directly.

    Edit bones carry bind translation + rotation, so the armature modifier is
    neutral at the authored bind pose and animation can be expressed in the
    correct pose-bone basis. The PSX and PS2 SKE binds covered here are rigid;
    RenderWare rigs use this path when their binds are rigid. Arbitrary
    non-rigid bind matrices are rejected explicitly because a per-vertex
    preblend introduces incorrect cross terms for multi-weight skin. The
    separately validated joint-local mode instead uses identity edit rests
    and puts the authored bind TRS directly into each pose bone."""
    armatures = []
    joint_local_bindings = joint_local_bindings or {}
    static_parent_scales = static_parent_scales or {}
    skeletons = manifest.get("Skeletons", [])
    for skeleton_index, skeleton in enumerate(skeletons):
        bones = skeleton.get("Bones", [])
        if not bones:
            armatures.append((None, []))
            continue

        local_bind_trs = joint_local_bindings.get(skeleton_index)
        parent_scales = static_parent_scales.get(skeleton_index, {})
        if skeleton.get("BindMode") is not None and local_bind_trs is None:
            raise RuntimeError("Joint-local identity-bind skeleton was not validated before armature creation.")

        armature_name = skeleton.get("Name") or f"skeleton_{skeleton_index:04d}"
        armature_data = bpy.data.armatures.new(armature_name)
        armature_obj = bpy.data.objects.new(armature_name, armature_data)
        bpy.context.collection.objects.link(armature_obj)

        # Chain rigid edit-bone transforms up the parent hierarchy. PSX HIER
        # skeletons may store a child BEFORE its parent (Venom's
        # tongue/jaw/forearm chains, e.g. bone 1 parented to bone 2), so a
        # single ordered pass would mis-root those bones: their rest heads
        # land at the bare local offset and every pose stretches the limb
        # (the v1.3.4-era "stretched face/arm/tongue" report). Resolve
        # memoized-recursively instead; a parent cycle falls back to root.
        edit_world_binds = [None] * len(bones)

        def _edit_world_bind(index, visiting):
            if edit_world_binds[index] is not None:
                return edit_world_binds[index]
            local = Matrix.Identity(4) if index in parent_scales else _edit_bone_local_matrix(bones[index])
            parent_index = bones[index].get("ParentIndex", -1)
            if (0 <= parent_index < len(bones) and parent_index != index
                    and parent_index not in visiting):
                edit_world_binds[index] = (
                    _edit_world_bind(parent_index, visiting | {index}) @ local
                )
            else:
                edit_world_binds[index] = local
            return edit_world_binds[index]

        for i in range(len(bones)):
            if local_bind_trs is not None:
                edit_world_binds[i] = Matrix.Identity(4)
            else:
                _edit_world_bind(i, {i})

        bpy.context.view_layer.objects.active = armature_obj
        bpy.ops.object.mode_set(mode='EDIT')
        try:
            edit_bones = armature_data.edit_bones
            bone_names = []
            for i, bone in enumerate(bones):
                bone_name = bone.get("Name") or f"bone_{i:04d}"
                # Blender requires unique bone names within an armature.
                if bone_name in edit_bones:
                    bone_name = f"{bone_name}_{i:04d}"
                eb = edit_bones.new(bone_name)
                # Blender may truncate or further uniquify even our requested
                # suffix. The marked contract is indexed by authored joint, so
                # retain its actual name for pose defaults, groups and channels.
                # Ordinary packages keep their existing name mapping.
                bone_names.append(eb.name if local_bind_trs is not None else bone_name)
                edit_world = edit_world_binds[i]
                head = edit_world @ Vector((0.0, 0.0, 0.0))
                tail = edit_world @ Vector((0.0, 0.05, 0.0))
                if (tail - head).length <= 1.0e-8:
                    tail = head + Vector((0.0, 0.05, 0.0))
                eb.head = head
                eb.tail = tail
                roll_axis = edit_world @ Vector((0.0, 0.0, 1.0)) - head
                if roll_axis.length > 1.0e-8:
                    eb.align_roll(roll_axis)

            for i, bone in enumerate(bones):
                parent_index = bone.get("ParentIndex", -1)
                if 0 <= parent_index < len(bone_names):
                    edit_bones[bone_names[i]].parent = edit_bones[bone_names[parent_index]]
        finally:
            bpy.ops.object.mode_set(mode='OBJECT')

        for bone_index, bone_name in enumerate(bone_names):
            pose_bone = armature_obj.pose.bones[bone_name]
            pose_bone.rotation_mode = 'QUATERNION'
            if bone_index in parent_scales:
                # The checked helper is pure static scale. Keep edit rests rigid,
                # and let its full pose matrix affect every native descendant.
                pose_bone.scale = parent_scales[bone_index]
            if local_bind_trs is not None:
                # Identity edit rests make the authored TRS the pose basis itself.
                # Never invert, decompose again, or replace a collapsed scale.
                translation, rotation, scale = local_bind_trs[bone_index]
                pose_bone.location = translation
                pose_bone.rotation_quaternion = rotation
                pose_bone.scale = scale
        if local_bind_trs is not None:
            armature_obj["neversoft_bind_mode"] = _JOINT_LOCAL_BIND_MODE

        # RootTransform is authored in the manifest's source/Y-up space.
        # _flat_matrix transposes the System.Numerics row-vector matrix into
        # Blender's column-vector convention, so the global source-to-Blender
        # basis must stay on the left: basis @ source_root.
        armature_obj.matrix_world = root @ _flat_matrix(
            skeleton.get("RootTransform")
        )
        armatures.append((armature_obj, bone_names))

    return armatures


def _make_cameras(manifest, armatures):
    """Create static perspective cameras bound to animated rig bones.

    ModelDocument cameras reference the same skeleton/bone indices as animation
    channels. A world-space COPY_TRANSFORMS constraint therefore gives the
    Blender camera exactly the armature pose-bone transform at every frame,
    without baking duplicate object animation. Source and Blender/glTF camera
    conventions both use local -Z as forward and +Y as up, so no view-axis
    correction is applied here.
    """
    created = []
    scene = bpy.context.scene

    for camera_index, camera in enumerate(manifest.get("PerspectiveCameras", [])):
        skeleton_index = camera.get("SkeletonIndex", -1)
        bone_index = camera.get("BoneIndex", -1)
        if not (0 <= skeleton_index < len(armatures)):
            continue

        armature_obj, bone_names = armatures[skeleton_index]
        if armature_obj is None or not (0 <= bone_index < len(bone_names)):
            continue

        vertical_fov = camera.get("VerticalFieldOfViewRadians")
        z_near = camera.get("ZNear")
        z_far = camera.get("ZFar")
        aspect_ratio = camera.get("AspectRatio")
        if (not isinstance(vertical_fov, (int, float)) or
                not math.isfinite(vertical_fov) or
                not (0.0 < vertical_fov < math.pi) or
                not isinstance(z_near, (int, float)) or
                not math.isfinite(z_near) or z_near <= 0.0 or
                not isinstance(z_far, (int, float)) or
                not math.isfinite(z_far) or z_far <= z_near or
                (aspect_ratio is not None and
                 (not isinstance(aspect_ratio, (int, float)) or
                  not math.isfinite(aspect_ratio) or aspect_ratio <= 0.0))):
            continue

        camera_name = camera.get("Name") or f"camera_{camera_index:04d}"
        camera_data = bpy.data.cameras.new(camera_name)
        camera_data.type = 'PERSP'
        camera_data.lens_unit = 'FOV'
        camera_data.sensor_fit = 'VERTICAL'
        camera_data.angle = float(vertical_fov)
        camera_data.clip_start = float(z_near)
        camera_data.clip_end = float(z_far)

        camera_obj = bpy.data.objects.new(camera_name, camera_data)
        bpy.context.collection.objects.link(camera_obj)
        constraint = camera_obj.constraints.new(type='COPY_TRANSFORMS')
        constraint.name = "Neversoft camera bone"
        constraint.target = armature_obj
        constraint.subtarget = bone_names[bone_index]
        constraint.target_space = 'WORLD'
        constraint.owner_space = 'WORLD'
        camera_obj["neversoft_skeleton_index"] = skeleton_index
        camera_obj["neversoft_bone_index"] = bone_index
        created.append(camera_obj)

        if scene.camera is None:
            scene.camera = camera_obj
            if aspect_ratio is not None:
                # THAW authored its static camera masters for a 4:3 viewport.
                # Use an exact integral render size so angle_y and the saved
                # scene projection agree with the manifest's vertical FOV.
                render_height = 480
                scene.render.resolution_x = max(1, round(render_height * aspect_ratio))
                scene.render.resolution_y = render_height
                scene.render.pixel_aspect_x = 1.0
                scene.render.pixel_aspect_y = 1.0

    return created


def _read_skin_influences(package, package_dir, skin):
    """Read parallel-to-vertex influence buffer: (joint, weight) × 4 per vertex."""
    data = _read_package_bytes(package, package_dir, skin.get("InfluenceBuffer", ""))
    if not data:
        return []
    return [
        SKIN_STRUCT.unpack_from(data, offset)
        for offset in range(0, len(data), SKIN_STRUCT.size)
    ]


def _apply_skin(obj, primitive, armatures, package, package_dir, root, joint_local=False, outfit_bones=None):
    """Attach a Blender Armature modifier + vertex groups so the mesh deforms
    with bone pose changes. Called from _make_objects after the mesh object
    exists. No-op when the primitive has no Skin or the referenced skeleton
    is missing/empty."""
    skin = primitive.get("Skin")
    if skin is None:
        return
    skeleton_index = skin.get("SkeletonIndex", -1)
    if not (0 <= skeleton_index < len(armatures)):
        return
    armature_obj, bone_names = armatures[skeleton_index]
    if outfit_bones is not None:
        bone_names = outfit_bones
    if armature_obj is None or not bone_names:
        return

    influences = _read_skin_influences(package, package_dir, skin)
    if not influences:
        return

    # Lazily create only the vertex groups that have at least one non-zero weight.
    vgs = {}
    for vertex_index, (j0, j1, j2, j3, w0, w1, w2, w3) in enumerate(influences):
        for joint, weight in ((j0, w0), (j1, w1), (j2, w2), (j3, w3)):
            if weight <= 0.0 or not (0 <= joint < len(bone_names)):
                continue
            vg = vgs.get(joint)
            if vg is None:
                vg = obj.vertex_groups.new(name=bone_names[joint])
                vgs[joint] = vg
            vg.add([vertex_index], weight, 'REPLACE')

    # The mesh starts at B @ N (global source-to-Blender basis B, authored node
    # transform N), while its armature is at B @ R (skeleton RootTransform R).
    # Insert R between B and N so both the joints and the skinned geometry share
    # the placed skeleton root:
    #
    #   (B @ R) @ inverse(B) @ (B @ N) = B @ R @ N
    #
    # Keeping B on the left is essential for the Y-up -> Z-up conversion. For
    # the identity-default R this reduces exactly to the historical B @ N.
    # Keep the overwhelmingly common identity-root path bit-for-bit on its old
    # object matrix; besides compatibility, this avoids needless B @ inverse(B)
    # floating-point churn.
    if joint_local:
        # Preflight proves identity node/root placement for this representation.
        # Put the shared source-to-Blender basis on the armature exactly once.
        # Preserving an independently decomposed mesh world through B^-1 * B
        # needlessly gives the modifier two slightly different float rotations;
        # their cancellation measurably perturbs the larger DS planar models.
        obj.parent = armature_obj
        obj.parent_type = 'OBJECT'
        obj.matrix_parent_inverse = Matrix.Identity(4)
        obj.matrix_basis = Matrix.Identity(4)
    else:
        if armature_obj.matrix_world != root:
            obj.matrix_world = armature_obj.matrix_world @ root.inverted() @ obj.matrix_world

        # Ordinary rigs preserve their corrected mesh world after parenting.
        obj.parent = armature_obj
        obj.parent_type = 'OBJECT'
        obj.matrix_parent_inverse = armature_obj.matrix_world.inverted()
    mod = obj.modifiers.new(name="Armature", type='ARMATURE')
    mod.object = armature_obj
    mod.use_vertex_groups = True


def _read_morph_deltas(package, package_dir, target, vertex_count):
    """Read one target's per-vertex position deltas, or None when the buffer
    does not parallel the mesh exactly. A short or long buffer would silently
    shift deltas onto the wrong vertices, so it is rejected instead."""
    data = _read_package_bytes(package, package_dir, target.get("PositionDeltaBuffer", ""))
    if not data or len(data) != vertex_count * MORPH_DELTA_STRUCT.size:
        return None
    return [
        MORPH_DELTA_STRUCT.unpack_from(data, index * MORPH_DELTA_STRUCT.size)
        for index in range(vertex_count)
    ]


def _apply_morph_targets(obj, mesh, package, package_dir, primitive, mesh_index):
    """Add one Blender shape key per IR morph target, plus the Basis they are
    relative to.

    Deltas are mesh-local, exactly like the base vertex coordinates the package
    already wrote, so the object's world matrix (including the Y-up -> Z-up root)
    applies to both identically and no conversion belongs here.

    All-or-nothing: a target whose buffer does not parallel the mesh leaves the
    object a plain static mesh rather than a partly-built morph rig."""
    targets = primitive.get("MorphTargets")
    if not targets or not mesh.vertices:
        return False

    vertex_count = len(mesh.vertices)
    deltas = []
    for index, target in enumerate(targets):
        values = _read_morph_deltas(package, package_dir, target, vertex_count)
        if values is None:
            return False
        deltas.append((target.get("Name") or f"target_{index:04d}", values))

    base = [tuple(vertex.co) for vertex in mesh.vertices]
    obj.shape_key_add(name="Basis", from_mix=False)
    for name, values in deltas:
        block = obj.shape_key_add(name=name, from_mix=False)
        for index, (dx, dy, dz) in enumerate(values):
            bx, by, bz = base[index]
            block.data[index].co = (bx + dx, by + dy, bz + dz)

    obj[_MORPH_MESH_INDEX_PROPERTY] = mesh_index
    return True


def _make_objects(
        manifest,
        package,
        package_dir,
        materials,
        root,
        armatures=None,
        colour_pulse_channels=None,
        selection=None):
    collection = bpy.context.collection
    created = []
    outfit_bones = {}
    pg_skin_attributes = None
    if any(p.get("Skin") and p["Skin"].get("InverseBindMatrices") is not None
           for mesh in manifest.get("Meshes", []) for p in mesh.get("Primitives", [])):
        helper = runpy.run_path(os.path.join(os.path.dirname(__file__), "outfit_bindings.py"))
        outfit_bones = helper["make_outfit_bindings"](manifest, armatures, _flat_matrix)
    if colour_pulse_channels is None:
        colour_pulse_channels = _validated_colour_pulse_channels(manifest)

    for node_index, node, mesh_entry, prim_index, primitive, leaf_meta in _object_build_items(manifest):
        vertices, normals, colors, uvs = _read_vertices(package, package_dir, primitive)
        secondary_uvs = _read_secondary_uvs(package, package_dir, primitive, len(vertices))
        if primitive.get("WiiFourLayerCoordinates") is not None and secondary_uvs is None:
            raise ValueError("Four-layer Wii GX draw is missing its second UV set")
        auxiliary_uvs = list(_read_auxiliary_uvs(package, package_dir, primitive, len(vertices)))
        faces = _read_faces(package, package_dir, primitive)
        if not vertices or not faces:
            continue

        mesh_name = f"{mesh_entry.get('Name', 'mesh')}_{prim_index:03d}"
        mesh = bpy.data.meshes.new(mesh_name)
        mesh.from_pydata(vertices, [], faces)
        mesh.update(calc_edges=True)
        if (basis_path := primitive.get("WiiGxNormalBasisBuffer")) is not None:
            _assign_wii_gx_basis(mesh, _read_package_bytes(package, package_dir, basis_path))
        if (lanes := primitive.get("ProvingGroundSkinAttributes")) is not None:
            if pg_skin_attributes is None:
                pg_skin_attributes = runpy.run_path(
                    os.path.join(os.path.dirname(__file__), "proving_ground_skin_attributes.py"))["assign"]
            pg_skin_attributes(mesh, lanes, lambda path: _read_package_bytes(package, package_dir, path))

        material = None
        material_index = primitive.get("MaterialIndex", -1)
        if 0 <= material_index < len(materials):
            material = materials[material_index]
            if material.get("neversoft_wii_gx_overlay") and secondary_uvs is None:
                raise ValueError("Wii GX overlay draw has no secondary UVs")
            mesh.materials.append(material)
            for polygon in mesh.polygons:
                polygon.material_index = 0

        _assign_uvs(mesh, uvs)
        if secondary_uvs is not None:
            _assign_uvs(mesh, secondary_uvs, "UVMap.001")
        for uv_name, uv_coords in auxiliary_uvs:
            _assign_uvs(mesh, uv_coords, uv_name)
        if secondary_uvs is not None or auxiliary_uvs:
            mesh.uv_layers.active_index = 0
            mesh.uv_layers[0].active_render = True
        wibbles = _read_texture_wibbles(package, package_dir, primitive)
        if _assign_texture_wibble_attributes(mesh, wibbles):
            _enable_psx_texture_wibble_material(material)
        pulse_codes = _read_colour_pulse_codes(
            package,
            package_dir,
            primitive,
            len(vertices),
            colour_pulse_channels)
        skin_skeleton_index = (primitive.get("Skin") or {}).get("SkeletonIndex", -1)
        skeletons = manifest.get("Skeletons", [])
        is_joint_local = (isinstance(skin_skeleton_index, int) and
                          0 <= skin_skeleton_index < len(skeletons) and
                          skeletons[skin_skeleton_index].get("BindMode") == _JOINT_LOCAL_BIND_MODE)
        _assign_colors(mesh, colors)
        has_colour_pulses = _assign_colour_pulse_attribute(mesh, pulse_codes)
        if (has_colour_pulses and manifest.get("SourceKind") == "Psx" and material is not None and
                not any(node.bl_idname == "ShaderNodeTexImage" for node in material.node_tree.nodes)):
            _enable_psx_untextured_vertex_color_material(
                material,
                material.get("neversoft_viewport_blend_hint", "opaque"))
        if selection is not None:
            selection.prepare_normals(mesh, primitive, normals)
        else:
            try:
                mesh.normals_split_custom_set_from_vertices(normals)
                mesh.use_auto_smooth = True
            except Exception:
                pass

        object_name = node.get("Name") or f"node_{node_index:04d}"
        if len(mesh_entry.get("Primitives", [])) > 1:
            object_name = f"{object_name}_{prim_index:03d}"
        obj = bpy.data.objects.new(object_name, mesh)
        obj.matrix_world = _matrix_from_manifest(node.get("Transform"), root)
        if has_colour_pulses:
            _enable_colour_pulse_modifier(obj, colour_pulse_channels)
        obj["neversoft_mesh_metadata"] = _json(mesh_entry.get("NativeMetadata", []))
        obj["neversoft_primitive_metadata"] = _json(primitive.get("NativeMetadata", []))
        obj["neversoft_node_metadata"] = _json(node.get("NativeMetadata", []))
        if leaf_meta is not None:
            if leaf_meta.get("renderOrder") is not None:
                obj["neversoft_render_order"] = int(leaf_meta["renderOrder"])
            if leaf_meta.get("leafIndex") is not None:
                obj["neversoft_leaf_index"] = int(leaf_meta["leafIndex"])
            if int(leaf_meta.get("drawIndex", -1)) >= 0:
                obj["neversoft_draw_index"] = int(leaf_meta["drawIndex"])
                obj["neversoft_pass_index"] = int(leaf_meta.get("passIndex", 0))
                obj["neversoft_overlap_group"] = int(leaf_meta.get("overlapGroup", -1))
            _apply_worldzone_blend_offset(obj, leaf_meta)

        billboard_meta = _worldzone_billboard_metadata(primitive)
        axial_billboard_meta = _psx_axial_billboard_metadata(primitive)
        if billboard_meta is not None:
            _apply_billboard_constraint(obj, mesh, billboard_meta)
            _get_or_create_billboard_collection().objects.link(obj)
        elif axial_billboard_meta is not None:
            _apply_axial_billboard_constraint(obj, mesh, axial_billboard_meta)
            _get_or_create_billboard_collection().objects.link(obj)
        elif _is_sky_primitive(primitive, node, mesh_entry):
            _get_or_create_sky_collection().objects.link(obj)
        else:
            collection.objects.link(obj)
        _apply_morph_targets(
            obj, mesh, package, package_dir, primitive, node.get("MeshIndex", -1))
        if armatures:
            _apply_skin(obj, primitive, armatures, package, package_dir, root, joint_local=is_joint_local,
                        outfit_bones=outfit_bones.get(id(primitive)))
        created.append(obj)

    return created


def _read_float_buffer(package, package_dir, path, count, *, exact=False):
    data = _read_package_bytes(package, package_dir, path)
    if exact and (data is None or len(data) != count * ANIM_FLOAT_STRUCT.size):
        raise ValueError(f"buffer '{path}' must contain exactly {count} float32 values")
    if not data:
        return []
    if len(data) < count * ANIM_FLOAT_STRUCT.size:
        return []
    return [ANIM_FLOAT_STRUCT.unpack_from(data, i * ANIM_FLOAT_STRUCT.size)[0] for i in range(count)]


def _bone_bind_local_trs(skeletons, skeleton_index, bone_index):
    """Return the local bind TRS used to construct an edit bone, or an
    identity fallback when indices are invalid."""
    if 0 <= skeleton_index < len(skeletons):
        bones = skeletons[skeleton_index].get("Bones", [])
        if 0 <= bone_index < len(bones):
            return _local_bind_trs(bones[bone_index])
    return (Vector((0.0, 0.0, 0.0)), Quaternion((1.0, 0.0, 0.0, 0.0)),
            Vector((1.0, 1.0, 1.0)))


def _channel_values_in_pose_basis(
        property_name, values, key_count, value_stride,
        edit_translation, edit_rotation):
    """Convert absolute IR local-TRS keys into Blender pose-bone basis keys.

    Blender evaluates BoneTRS = EditBone * PoseBasis.  The IR/glTF channels
    replace the complete local T/R/S, so solving that equation gives:

      basis.translation = inverse(edit.rotation) * (key - edit.translation)
      basis.rotation    = inverse(edit.rotation) * key
      basis.scale       = key

    This is the source-independent matrix_basis form of the old PSX-only
    translation subtraction. It reduces exactly to that subtraction for PSX's
    identity bind rotations."""
    edit_rotation_inverse = edit_rotation.conjugated()
    converted = []

    if property_name == "Translation" and value_stride == 3:
        for key_i in range(key_count):
            offset = key_i * value_stride
            absolute = Vector((
                values[offset], values[offset + 1], values[offset + 2]
            ))
            basis = edit_rotation_inverse @ (absolute - edit_translation)
            converted.extend((basis.x, basis.y, basis.z))
        return converted

    if property_name == "Rotation" and value_stride == 4:
        previous = None
        for key_i in range(key_count):
            offset = key_i * value_stride
            absolute = Quaternion((
                values[offset + 3], values[offset],
                values[offset + 1], values[offset + 2]
            ))
            if absolute.magnitude <= 1.0e-8:
                absolute = Quaternion((1.0, 0.0, 0.0, 0.0))
            else:
                absolute.normalize()
            basis = edit_rotation_inverse @ absolute
            basis.normalize()
            if previous is not None and basis.dot(previous) < 0.0:
                basis.negate()
            # Keep the package's glTF order (X,Y,Z,W); the existing FCurve
            # component mapping below converts it to Blender's (W,X,Y,Z).
            converted.extend((basis.x, basis.y, basis.z, basis.w))
            previous = basis.copy()
        return converted

    # Scale is already the pose-basis scale because edit bones carry no scale.
    return values


def _bind_action_slot(animation_data, action):
    """Blender 4.4+ needs the action's slot explicitly bound to the
    animation_data or the assigned action plays nothing; older Blender has no
    slots and this is a no-op."""
    if hasattr(action, "slots") and len(action.slots) > 0:
        try:
            animation_data.action_slot = action.slots[0]
        except (AttributeError, TypeError):
            pass


def _bind_strip_action_slot(strip, action):
    if hasattr(strip, "action_slot") and hasattr(action, "slots") and len(action.slots) > 0:
        try:
            strip.action_slot = action.slots[0]
        except (AttributeError, TypeError):
            pass


def _read_bone_animation_channel(channel, armatures, package, package_dir):
    """Admit every authored bone channel; omission must fail the export before save.

    Morph buffers retain their separate contract. Unsupported interpolation is
    refused rather than silently changing its meaning to linear playback.
    """
    if not isinstance(channel, dict):
        raise ValueError("channel must be an object")
    skeleton_index = channel.get("SkeletonIndex", -1)
    bone_index = channel.get("BoneIndex", -1)
    if type(skeleton_index) is not int or not 0 <= skeleton_index < len(armatures):
        raise ValueError("skeleton owner does not exist")
    armature_obj, bone_names = armatures[skeleton_index]
    if (armature_obj is None or type(bone_index) is not int or
            not 0 <= bone_index < len(bone_names)):
        raise ValueError("bone owner does not exist")

    key_count = channel.get("KeyCount", 0)
    value_stride = channel.get("ValueStride", 0)
    if type(key_count) is not int or key_count <= 0:
        raise ValueError("key count must be a positive integer")
    expected_stride = {"Translation": 3, "Rotation": 4, "Scale": 3}.get(channel.get("Property"))
    if type(value_stride) is not int or expected_stride is None or value_stride != expected_stride:
        raise ValueError("property and value stride must describe Translation/Scale XYZ or Rotation XYZW")
    interpolation = {"Step": 'CONSTANT', "Linear": 'LINEAR'}.get(channel.get("Interpolation"))
    if interpolation is None:
        raise ValueError("only Step and Linear bone interpolation are supported")
    for field in ("TimesBuffer", "ValuesBuffer"):
        if not isinstance(channel.get(field), str):
            raise ValueError(f"{field} must be a string path")

    times = _read_float_buffer(package, package_dir, channel.get("TimesBuffer", ""), key_count, exact=True)
    values = _read_float_buffer(
        package, package_dir, channel.get("ValuesBuffer", ""), key_count * value_stride, exact=True)
    if (not all(math.isfinite(time) for time in times) or
            any(first >= last for first, last in zip(times, times[1:]))):
        raise ValueError("key times must be finite and strictly increasing")
    if not all(math.isfinite(value) for value in values):
        raise ValueError("channel values must be finite")
    return skeleton_index, bone_index, bone_names[bone_index], times, values, interpolation


def _make_animations(manifest, armatures, package, package_dir, joint_local_bindings=None):
    """Build a Blender Action per ModelAnimation, with FCurves per channel.

    Animation values are absolute local pose transforms (glTF replacement
    semantics). Blender pose-bone properties instead describe matrix_basis,
    relative to the edit bone. Every translation and rotation channel is
    therefore converted through the bone's bind translation/rotation before
    FCurves are emitted. Times are converted from seconds to frames via
    the scene rate, scene.render.fps / scene.render.fps_base.

    The IR stores rotation values as (X, Y, Z, W) per glTF spec; Blender's
    rotation_quaternion is indexed as (W, X, Y, Z) so the components are
    remapped when emitting FCurves.

    The conversion is the same rigid-bind equation used by Blender's glTF
    importer. For PSX, whose edit rotation is identity, it reduces exactly to
    the previous rest-translation subtraction. Explicit joint-local rigs have
    identity edit rests and therefore retain their original channel values."""
    animations = manifest.get("Animations", [])
    if not animations:
        return

    render = bpy.context.scene.render
    scene_fps = render.fps / render.fps_base
    skeletons = manifest.get("Skeletons", [])
    joint_local_bindings = joint_local_bindings or {}
    actions_per_armature = {}

    for animation in animations:
        action_name = animation.get("Name") or "animation"
        action = bpy.data.actions.new(name=action_name)
        native_pose = animation.get("NativePspPose")
        if native_pose is not None:
            # Persist data, not executable callbacks. These ordinary FCurves
            # still use normalized endpoints; full affine Blender playback is
            # a separate consumer and must not be implied by payload retention.
            action["neversoft_psp_native_pose"] = json.dumps(native_pose, separators=(',', ':'), allow_nan=False)
            action["neversoft_psp_native_skeleton"] = animation["NativePspSkeletonIndex"]
            action["neversoft_pose_fidelity"] = "portable_normalized_endpoint_approximation"
        fcurve_target = _get_action_fcurve_container(action)
        action_used_by_armature = set()

        for channel_index, channel in enumerate(animation.get("Channels", [])):
            try:
                skeleton_index, bone_index, bone_name, times, values, interpolation = _read_bone_animation_channel(
                    channel, armatures, package, package_dir)
            except (ValueError, TypeError) as failure:
                raise RuntimeError(
                    f"Animation '{action_name}', channel {channel_index}: {failure}.") from failure
            key_count = len(times)
            value_stride = channel["ValueStride"]
            property_name = channel["Property"]
            data_path, component_indices = _resolve_channel_data_path(
                bone_name, property_name, value_stride)
            # Joint-local values already use an identity edit basis. Ordinary
            # values need the existing bind conversion, with the same authored
            # Step/Linear choice on both paths.
            if skeleton_index not in joint_local_bindings:
                edit_translation, edit_rotation, _bind_scale = _bone_bind_local_trs(
                    skeletons, skeleton_index, bone_index)
                values = _channel_values_in_pose_basis(
                    property_name, values, key_count, value_stride,
                    edit_translation, edit_rotation)

            for component_index, value_offset in component_indices:
                fcurve = fcurve_target.fcurves.new(data_path=data_path, index=component_index)
                fcurve.keyframe_points.add(count=key_count)
                for key_i in range(key_count):
                    frame = times[key_i] * scene_fps
                    value = values[key_i * value_stride + value_offset]
                    fcurve.keyframe_points[key_i].co = (frame, value)
                    fcurve.keyframe_points[key_i].interpolation = interpolation
                fcurve.update()

            action_used_by_armature.add(skeleton_index)

        for skeleton_index in action_used_by_armature:
            actions_per_armature.setdefault(skeleton_index, []).append(action)

    timeline_actions = set()
    for skeleton_index, actions in actions_per_armature.items():
        armature_obj, _ = armatures[skeleton_index]
        if armature_obj is None or not actions:
            continue
        _stash_actions(armature_obj.animation_data_create(), actions)
        timeline_actions.update(actions)

    required_actions = timeline_actions if joint_local_bindings.keys() & actions_per_armature.keys() else ()
    morph_actions = _make_morph_animations(animations, package, package_dir, scene_fps)
    _configure_animation_timeline(timeline_actions.union(morph_actions), required_actions)


def _stash_actions(animation_data, actions):
    """Park each clip on its own muted NLA track and make the first active.

    use_fake_user is the load-bearing persistence fix: bpy.data.actions.new
    yields 0-user datablocks, and wm.save_as_mainfile drops any that lack a
    (fake) user — which is why only the last-assigned action used to survive.
    Set it on EVERY action before anything can fail.

    Stashing mirrors Blender's own glTF importer: one track per animation, all
    muted so they read as separate parked clips (an unmuted stack would blend
    every clip at once and read as "everything grouped under the first one").
    The user solos a track, or picks a clip from the Action dropdown, to play
    one. Best-effort only: the NLA + slotted-action API churned across Blender
    4.4.x and the helper runs under --python-exit-code 1, so a version quirk
    must degrade to fake-user-only persistence, never abort the whole export.

    The first clip becomes the active action so the dope sheet / timeline shows
    one animation by default; the rest are reachable via the NLA editor and the
    Action dropdown."""
    for action in actions:
        action.use_fake_user = True

    try:
        for action in actions:
            track = animation_data.nla_tracks.new()
            track.name = action.name
            track.mute = True
            # The strip and active Action must evaluate the same pose at the same scene time.
            first_frame = action.frame_range[0]
            strip = track.strips.new(action.name, math.floor(first_frame), action)
            _bind_strip_action_slot(strip, action)
            strip.frame_start_ui = first_frame
    except (RuntimeError, AttributeError, TypeError, OverflowError):
        pass

    animation_data.action = actions[0]
    _bind_action_slot(animation_data, actions[0])


def _morph_objects_by_mesh():
    """Group the shape-keyed objects _make_objects built by their IR mesh index.

    A weights track addresses a MESH, and one mesh becomes one Blender object
    per primitive per placing node, so a single track can drive several
    objects."""
    result = {}
    for obj in bpy.data.objects:
        mesh_index = obj.get(_MORPH_MESH_INDEX_PROPERTY)
        if mesh_index is None or obj.type != 'MESH':
            continue
        keys = obj.data.shape_keys
        if keys is None or len(keys.key_blocks) < 2:
            continue
        result.setdefault(int(mesh_index), []).append(obj)
    return result


def _morph_value_data_path(name):
    return 'key_blocks["{}"].value'.format(
        name.replace("\\", "\\\\").replace('"', '\\"'))


def _make_morph_animations(animations, package, package_dir, scene_fps):
    """Build a shape-key Action per ModelAnimation morph channel.

    The FCurves live on the mesh's ShapeKey datablock (not the object), so each
    object gets its own action even when one track drives several. Weights are
    stored key-major and are already the values Blender wants — a shape key's
    `value` IS its weight — so unlike bone channels there is no basis
    conversion, only the same seconds -> frames scaling."""
    channels = [
        (animation, animation.get("MorphChannel"))
        for animation in animations
        if animation.get("MorphChannel")
    ]
    if not channels:
        return []

    objects_by_mesh = _morph_objects_by_mesh()
    if not objects_by_mesh:
        return []

    actions_per_key = {}
    for animation, channel in channels:
        target_count = channel.get("TargetCount", 0)
        key_count = channel.get("KeyCount", 0)
        interpolation = 'CONSTANT' if channel.get("Interpolation") == "Step" else 'LINEAR'
        objects = objects_by_mesh.get(channel.get("MeshIndex", -1), [])
        if not objects or target_count <= 0 or key_count <= 0:
            continue

        times = _read_float_buffer(
            package, package_dir, channel.get("TimesBuffer", ""), key_count)
        weights = _read_float_buffer(
            package, package_dir, channel.get("WeightsBuffer", ""), key_count * target_count)
        if not times or not weights:
            continue

        name = animation.get("Name") or "animation"
        for obj in objects:
            shape_keys = obj.data.shape_keys
            blocks = shape_keys.key_blocks[1:]  # index 0 is the Basis
            if len(blocks) != target_count:
                continue

            action = bpy.data.actions.new(
                name=name if len(objects) == 1 else f"{name}__{obj.name}")
            fcurve_target = _get_action_fcurve_container(action, id_type='KEY')
            # A key block CLAMPS `value` to its slider range (0..1 by default),
            # so a source that over- or under-drives a target would be silently
            # flattened. Widen only when the track actually needs it.
            low = min(0.0, min(weights))
            high = max(1.0, max(weights))
            for target_index, block in enumerate(blocks):
                block.slider_min = low
                block.slider_max = high
                fcurve = fcurve_target.fcurves.new(
                    data_path=_morph_value_data_path(block.name), index=0)
                fcurve.keyframe_points.add(count=key_count)
                for key_i in range(key_count):
                    point = fcurve.keyframe_points[key_i]
                    point.co = (
                        times[key_i] * scene_fps,
                        weights[key_i * target_count + target_index],
                    )
                    point.interpolation = interpolation
                fcurve.update()

            actions_per_key.setdefault(shape_keys.name, (shape_keys, []))[1].append(action)

    for shape_keys, actions in actions_per_key.values():
        if actions:
            _stash_actions(shape_keys.animation_data_create(), actions)
    return [action for _, actions in actions_per_key.values() for action in actions]


def _get_action_fcurve_container(action, id_type='OBJECT'):
    """Return the object exposing `.fcurves.new(data_path, index)` for this Action.

    Blender 4.4+ moved FCurves under a Layer→Strip→Slot→Channelbag tree. The
    legacy `Action.fcurves` accessor was removed for newly-created actions.
    On 4.4+ we materialise a single slot + Keyframe strip and return its
    channelbag. On older Blender the action itself still exposes `fcurves`
    directly.

    A slot's id_type must match the datablock the action is assigned to, so
    shape-key actions pass 'KEY'; bone actions keep the 'OBJECT' default and
    their output is unchanged."""
    if hasattr(action, "layers") and hasattr(action, "slots"):
        layer = action.layers[0] if len(action.layers) else action.layers.new(name="Layer")
        strip = layer.strips[0] if len(layer.strips) else layer.strips.new(type='KEYFRAME')
        slot = action.slots[0] if len(action.slots) else action.slots.new(
            id_type=id_type, name="Default")
        return strip.channelbag(slot, ensure=True)
    return action


def _resolve_channel_data_path(bone_name, property_name, value_stride):
    """Return (fcurve_data_path, [(array_index, value_buffer_offset), ...]).

    IR stores rotation as (X, Y, Z, W) per glTF; Blender's
    rotation_quaternion array indexing is (W, X, Y, Z) — remap accordingly."""
    # All names are identifiers inside an RNA string literal, including
    # ordinary rigs. Quotes and backslashes must not change the target path.
    bone_name = bpy.utils.escape_identifier(bone_name)
    if property_name == "Rotation" and value_stride == 4:
        return (
            f'pose.bones["{bone_name}"].rotation_quaternion',
            [(0, 3), (1, 0), (2, 1), (3, 2)],
        )
    if property_name == "Translation" and value_stride == 3:
        return (
            f'pose.bones["{bone_name}"].location',
            [(0, 0), (1, 1), (2, 2)],
        )
    if property_name == "Scale" and value_stride == 3:
        return (
            f'pose.bones["{bone_name}"].scale',
            [(0, 0), (1, 1), (2, 2)],
        )
    return (None, None)


def _configure_animation_timeline(actions, required_actions=()):
    """Fit scene playback to the actual key range of the exported bone and shape-key Actions."""
    if not actions:
        return
    first = min(float(action.frame_range[0]) for action in actions)
    last = max(float(action.frame_range[1]) for action in actions)
    if not math.isfinite(first) or not math.isfinite(last):
        raise RuntimeError("Animation has a nonfinite timeline extent.")
    scene = bpy.context.scene
    minimum = scene.bl_rna.properties['frame_start'].hard_min
    maximum = scene.bl_rna.properties['frame_end'].hard_max
    # A joint-local export promises that the complete marked animation can play.
    for action in required_actions:
        begin, finish = action.frame_range
        if begin < minimum or max(math.floor(begin) + 1, math.ceil(finish)) > maximum:
            raise RuntimeError("Joint-local animation exceeds Blender's supported timeline range.")
    # Ordinary Actions can carry preroll outside the scene playback range.
    # Keep those keys in their source positions and fit the available playback range.
    first_playable = min(max(first, minimum), maximum)
    start = math.floor(first_playable)
    end = min(max(start + 1, math.ceil(last)), maximum)
    scene.frame_start = start
    scene.frame_end = end
    scene.frame_set(start, subframe=first_playable - start)


def _apply_scene_metadata(manifest):
    scene = bpy.context.scene
    scene["neversoft_exporter"] = "NeversoftMultitool"
    scene["neversoft_source_kind"] = manifest.get("SourceKind", "")
    scene["neversoft_native_metadata"] = _json(manifest.get("NativeMetadata", []))

    # Game colours are display-referred: the unlit emission materials carry the
    # exact colour the console put on screen. Blender's default AgX view
    # transform is a photographic tonemap for scene-referred light — it crushes
    # dark saturated art (a measured 2.3x mid-tone luminance drop on Spider-Man's
    # symbiote gouraud bake, reported as "vertex colors way too dark"). Save the
    # scene with the Standard transform so opening the .blend shows the same
    # colours as the GLB path and the in-app viewer.
    try:
        scene.view_settings.view_transform = "Standard"
        scene.view_settings.look = "None"
    except Exception:
        pass  # older/renamed OCIO configs keep their default transform


def main():
    manifest, package, package_dir = _load_package()
    blend_path = manifest["BlendPath"]
    selection = None
    if any(clip.get("NdsSelectionSamples") for clip in manifest.get("Animations", [])):
        helper = runpy.run_path(os.path.join(os.path.dirname(__file__), "nds_selection.py"))
        selection = helper["SelectionRig"](manifest, lambda path: _read_package_bytes(package, package_dir, path))
    joint_local_bindings = _validated_joint_local_bindings(manifest, package, package_dir)
    static_parent_scales = {}
    if any(item.get("kind") == "thug2_xbx_skater" for item in manifest.get("NativeMetadata", [])):
        body_scale_helper = runpy.run_path(os.path.join(os.path.dirname(__file__), "thug2_body_scale.py"))
        static_parent_scales = body_scale_helper["validated_scales"](
            manifest, lambda skin: _read_skin_influences(package, package_dir, skin))

    _clear_scene()
    _apply_scene_metadata(manifest)
    if any(clip.get("FramesPerSecond") is not None for clip in manifest.get("Animations", [])):
        # Before keys, pulse drivers and the timeline convert seconds with the scene rate.
        frame_rate = runpy.run_path(os.path.join(os.path.dirname(__file__), "whole_frame_rate.py"))
        frame_rate["apply_scene_rate"](manifest)
    root = _root_matrix(manifest)
    colour_pulse_channels = _validated_colour_pulse_channels(manifest)
    materials = _make_materials(manifest, package, package_dir)
    armatures = _make_armatures(manifest, root, joint_local_bindings, static_parent_scales)
    _make_cameras(manifest, armatures)
    objects = _make_objects(
        manifest,
        package,
        package_dir,
        materials,
        root,
        armatures,
        colour_pulse_channels=colour_pulse_channels,
        selection=selection)
    if selection is None:
        _make_animations(manifest, armatures, package, package_dir, joint_local_bindings)
    else:
        selection.animate(armatures, objects, _get_action_fcurve_container, _stash_actions, _configure_animation_timeline)
    _apply_node_locked_billboards(manifest, armatures)
    park = next((m for m in manifest.get("NativeMetadata", []) if m.get("kind") == "thps3_ps2_level_composition"), None)
    is_dhj_course = any(m.get("kind") == "dhj_level_composition" for m in manifest.get("NativeMetadata", []))
    if park or manifest.get("FrameParkOnOpen") or manifest.get("SourceKind") == "NdsLevel" or is_dhj_course:
        park_view = runpy.run_path(os.path.join(os.path.dirname(__file__), "park_view.py"))
        park_view["set_park_view"](
            objects,
            unit_scale=0.0254 if park else None,  # Only THPS3 PS2 has the established inches contract.
            interior_overview=bool(park and park.get("loadScriptName", "").lower() == "load_foun"))

    output_dir = os.path.dirname(blend_path)
    if output_dir:
        os.makedirs(output_dir, exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=blend_path, compress=True)


if __name__ == "__main__":
    main()
