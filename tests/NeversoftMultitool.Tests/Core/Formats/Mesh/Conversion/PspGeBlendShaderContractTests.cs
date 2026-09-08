namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Always-on routing checks complement the headless Blender pixel regression.
///     They do not substitute source text for render correctness.
/// </summary>
public sealed class PspGeBlendShaderContractTests
{
    [Fact]
    public void PspShader_IsSeparateFromLegacyAlphaAndFramebufferRecipes()
    {
        var shader = Function("_build_psp_ge_shader");
        Assert.DoesNotContain("_apply_recipe", shader);
        Assert.DoesNotContain("_wire_unlit_texture", shader);
        Assert.DoesNotContain("ShaderNodeRGBToBW", shader);
        Assert.DoesNotContain("_texture_has_uniform_alpha", shader);
        Assert.DoesNotContain("_ps2_modulate_alpha", shader);
        Assert.Contains("material_texture_vertex_product", shader);
        Assert.Contains("vertex.outputs[\"Alpha\"]", shader);
        Assert.Contains("texture.outputs[\"Alpha\"]", shader);
        Assert.Contains("base_color[3]", shader);
    }

    [Fact]
    public void PspMask_KeepsEqualityAtTheNormalizedCutoffAndUsesBinaryCoverage()
    {
        var shader = Function("_build_psp_ge_shader");
        Assert.Contains("test.operation = \"LESS_THAN\"", shader);
        Assert.Contains("test_cutoff = float(alpha_cutoff)", shader);
        Assert.Contains("test.inputs[1].default_value = test_cutoff", shader);
        Assert.Contains("coverage.operation = \"SUBTRACT\"", shader);
        Assert.Contains("coverage.inputs[0].default_value = 1.0", shader);
        Assert.DoesNotContain("float(alpha_cutoff) /", shader);
        Assert.DoesNotContain("material.alpha_threshold", shader);
    }

    [Fact]
    public void PspShader_UsesTheCurrentEeveeBlendEnumAndDoesNotRewritePixels()
    {
        var shader = Function("_build_psp_ge_shader");
        Assert.Contains("\"surface_render_method\", \"BLENDED\" if mode == \"blend\" else \"DITHERED\"", shader);
        Assert.DoesNotContain("image.pixels", shader);
        Assert.DoesNotContain("image.alpha_mode", shader);
        var materials = Function("_make_materials");
        Assert.Contains("synthesize_alpha=synthesize_texture_alpha and not is_psp_ge", materials);
        Assert.Contains("reuse_file_image=not is_psp_ge", materials);
        Assert.Contains("image.alpha_mode = \"CHANNEL_PACKED\"", materials);
        Assert.Contains("if is_psp_ge:\n            _build_psp_ge_shader", materials);
    }

    [Fact]
    public void PspMixedSampler_IsScopedAndKeepsTheBaseLevelLimitationVisible()
    {
        var sampler = Function("_new_psp_ge_image_node");
        Assert.Contains("{wrap_u, wrap_v} == {\"Repeat\", \"ClampToEdge\"}", sampler);
        Assert.Contains("if not mixed or width < 1 or height < 1:", sampler);
        Assert.Contains("_new_image_node(node_tree, image, wrap_u=wrap_u, wrap_v=wrap_v)", sampler);
        Assert.Contains("tap.interpolation = \"Closest\"", sampler);
        Assert.Contains("tap.extension = \"EXTEND\"", sampler);
        Assert.DoesNotContain("image.pixels", sampler);
        Assert.DoesNotContain("image.scale", sampler);
        var shader = Function("_build_psp_ge_shader");
        Assert.Contains("_new_psp_ge_image_node(nt, image, wrap_u, wrap_v)", shader);
        Assert.Contains("neversoft_psp_generated_mips_unapplied", shader);
        Assert.Contains("projection == \"base_level_bilinear\"", shader);
    }

    [Fact]
    public void PspMixedSampler_AddressesEachTapBeforeFilteringBothRgbAndAlpha()
    {
        var sampler = Function("_new_psp_ge_image_node");
        Assert.Contains("math_node(\"SUBTRACT\", prefix + \"_TEXEL\", scaled, 0.5)", sampler);
        Assert.Contains("math_node(\"FLOOR\", prefix + \"_LOWER\", texel)", sampler);
        Assert.Contains("math_node(\"FLOOR\", name + \"_PERIOD\", quotient)", sampler);
        Assert.Contains("math_node(\"SUBTRACT\", name + \"_WRAPPED\", tap, cycles)", sampler);
        Assert.Contains("math_node(\"MINIMUM\", name + \"_CLAMPED\", positive, size - 1)", sampler);
        Assert.Contains("samples[x, y] = tap", sampler);
        Assert.Contains("color_mix(\"PSP_BILINEAR_COLOR\", fv, colors[0], colors[1])", sampler);
        Assert.Contains("alpha_mix(\"PSP_BILINEAR_ALPHA\", fv, alphas[0], alphas[1])", sampler);
    }

    private static string Function(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "BlenderExporter", "import_package.py");
        Assert.True(File.Exists(path), $"Packaged Blender importer missing: {path}");
        var source = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = source.IndexOf($"def {name}(", StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing Blender function {name}");
        var end = source.IndexOf("\ndef ", start + 1, StringComparison.Ordinal);
        return end >= 0 ? source[start..end] : source[start..];
    }
}