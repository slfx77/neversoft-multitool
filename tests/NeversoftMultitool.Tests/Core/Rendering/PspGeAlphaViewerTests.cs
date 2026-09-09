using System.Diagnostics;
using System.Text.Json;

namespace NeversoftMultitool.Tests.Core.Rendering;

/// <summary>Actual bundled Three material/state tests; GPU blend readback is a separate gate.</summary>
public sealed class PspGeAlphaViewerTests
{
    private const string Harness = """
                                   import assert from 'node:assert/strict';
                                   import fs from 'node:fs';
                                   Error.stackTraceLimit = 0;
                                   const uri = source => 'data:text/javascript;base64,' + Buffer.from(source).toString('base64');
                                   const threeUri = uri(fs.readFileSync(process.argv[3]));
                                   const THREE = await import(threeUri);
                                   const source = fs.readFileSync(process.argv[2], 'utf8');
                                   assert.equal(source.split("'./three/three.module.min.js'").length, 2);
                                   const native = await import(uri(source.replace("'./three/three.module.min.js'", JSON.stringify(threeUri))));
                                   const group = process.argv[4];
                                   let checks = 0;
                                   const check = (actual, expected) => { assert.deepEqual(actual, expected); checks++; };
                                   const projection='neversoftPspGeAlphaTestProjection', arithmetic='neversoftPspGeNativeAlphaArithmetic';
                                   const descriptor=(reference=128)=>({kind:'psp_ge_material',alphaTestEnable:1,alphaBlendEnable:1,
                                     blend:0x32,alphaTest:0xff0007|(reference<<8),alphaTestUnapplied:true});
                                   const material=(reference=128,Constructor=THREE.MeshBasicMaterial)=>{
                                     const result=new Constructor({transparent:true,opacity:.75,depthWrite:false});
                                     result.userData={neversoftPspGeMaterial:descriptor(reference),other:{preserve:true}};return result;
                                   };
                                   const scene=(...materials)=>{
                                     const root=new THREE.Group();
                                     for(const material of materials)root.add(new THREE.Mesh(new THREE.BufferGeometry(),material));return root;
                                   };
                                   const apply=(root)=>{
                                     const warnings=[];const handle=native.applyPspGeAlphaTests(root,{warn:message=>warnings.push(message)});
                                     return {handle,warnings};
                                   };
                                   const unchanged=(m)=>({opacity:m.opacity,transparent:m.transparent,blending:m.blending,
                                     blendSrc:m.blendSrc,blendDst:m.blendDst,blendEquation:m.blendEquation,blendSrcAlpha:m.blendSrcAlpha,
                                     blendDstAlpha:m.blendDstAlpha,blendEquationAlpha:m.blendEquationAlpha,premultipliedAlpha:m.premultipliedAlpha,
                                     alphaHash:m.alphaHash,alphaToCoverage:m.alphaToCoverage,depthWrite:m.depthWrite,depthTest:m.depthTest,
                                     map:m.map,alphaMap:m.alphaMap,onBeforeCompile:m.onBeforeCompile,customProgramCacheKey:m.customProgramCacheKey});
                                   if(group==='projection') {
                                     for(const reference of [0,1,2,127,128,254,255])for(const Constructor of [THREE.MeshBasicMaterial,THREE.MeshStandardMaterial,THREE.MeshPhysicalMaterial]){
                                       const m=material(reference,Constructor),before=unchanged(m),metadata=JSON.stringify(m.userData.neversoftPspGeMaterial),version=m.version;
                                       const {handle,warnings}=apply(scene(m));
                                       check(handle.appliedCount,1);check(m.alphaTest,reference/255);check(unchanged(m),before);check(warnings,[]);
                                       check(m.userData[projection],'gequal_float_before_blend');check(m.userData[arithmetic],false);
                                       check(JSON.stringify(m.userData.neversoftPspGeMaterial),metadata);check(m.userData.neversoftPspGeMaterial.alphaTestUnapplied,true);
                                       check(m.version,version+(reference>0?1:0)); // built-in setter owns shader recompile
                                       handle.dispose();check(m.alphaTest,0);check(Object.hasOwn(m.userData,projection),false);check(Object.hasOwn(m.userData,arithmetic),false);
                                     }
                                     for(let reference=0;reference<256;reference++){
                                       const m=material(reference);m.userData.neversoftPspGeMaterial.alphaTest|=0xf8;
                                       const {handle,warnings}=apply(scene(m));check(handle.appliedCount,1);check(m.alphaTest,reference/255);check(warnings,[]);handle.dispose();
                                     }
                                     // Both textured and genuinely untextured portable materials qualify.
                                     const m=material();m.map=new THREE.Texture();m.alphaMap=new THREE.Texture();m.depthWrite=true;
                                     const map=m.map,alphaMap=m.alphaMap,before=unchanged(m),{handle}=apply(scene(m));
                                     check(unchanged(m),before);check(m.map,map);check(m.alphaMap,alphaMap);handle.dispose();
                                   } else if(group==='gating') {
                                     for(const value of [undefined,null,[],{},42,{kind:'other-platform'},'psp_ge_material']){
                                       const m=material();m.userData.neversoftPspGeMaterial=value;const before=JSON.stringify(m.userData);
                                       const {handle,warnings}=apply(scene(m));check(handle.appliedCount,0);check(m.alphaTest,0);check(JSON.stringify(m.userData),before);check(warnings,[]);
                                     }
                                     for(const [key,values] of [['alphaTestEnable',[undefined,null,0,2,'1',true]],['alphaBlendEnable',[undefined,null,0,2,'1',true]],
                                       ['blend',[0,0x31,0x132]],['alphaTest',[0xff8000,0xff8006,0xfe8007]]])for(const value of values){
                                       const m=material();m.userData.neversoftPspGeMaterial[key]=value;const before=JSON.stringify(m.userData);
                                       const {handle,warnings}=apply(scene(m));check(handle.appliedCount,0);check(m.alphaTest,0);check(JSON.stringify(m.userData),before);check(warnings,[]);
                                     }
                                     for(const key of ['alphaTest','blend'])for(const value of [undefined,null,-1,1.5,NaN,Infinity,'16744455',0x1000000]){
                                       const m=material();m.userData.neversoftPspGeMaterial[key]=value;
                                       const {handle,warnings}=apply(scene(m));check(handle.appliedCount,0);check(m.alphaTest,0);check(warnings.length,1);
                                       assert.match(warnings[0],/malformed enabled GE.*retaining portable material/);checks++;
                                     }
                                     for(const [key,values] of [['transparent',[false,1]],['blending',[THREE.AdditiveBlending,THREE.CustomBlending,THREE.NoBlending]],
                                       ['alphaTest',[.25,NaN,-1]],['alphaToCoverage',[true,undefined]],['alphaHash',[true]],['premultipliedAlpha',[true]],
                                       ['opacity',[NaN,Infinity,-.1,1.1]]])for(const value of values){
                                       const m=material();m[key]=value;const {handle,warnings}=apply(scene(m));
                                       check(handle.appliedCount,0);check(m[key],value);check(Object.hasOwn(m.userData,projection),false);check(warnings.length,1);
                                       assert.match(warnings[0],/incompatible portable.*retaining portable material/);checks++;
                                     }
                                     for(const Constructor of [THREE.ShaderMaterial,THREE.RawShaderMaterial,THREE.MeshNormalMaterial,THREE.MeshDepthMaterial]){
                                       const m=material(128,Constructor),{handle,warnings}=apply(scene(m));check(handle.appliedCount,0);check(warnings.length,1);check(m.alphaTest,0);
                                     }
                                   } else if(group==='lifecycle') {
                                     const a=material(),zero=material(0),before=JSON.stringify(a.userData),map=new THREE.Texture();a.map=map;
                                     let disposals=0;map.addEventListener('dispose',()=>disposals++);a.addEventListener('dispose',()=>disposals++);
                                     const first=apply(scene([a,zero,a],a));check(first.handle.appliedCount,2);check(first.warnings,[]);
                                     const second=apply(scene(a,zero));check(second.handle.appliedCount,0);check(second.warnings,[]);
                                     second.handle.dispose();check(a.alphaTest,128/255);check(zero.userData[projection],'gequal_float_before_blend');
                                     first.handle.dispose();first.handle.dispose();check(a.alphaTest,0);check(zero.alphaTest,0);check(JSON.stringify(a.userData),before);check(disposals,0);check(a.map,map);
                                     const next=apply(scene(a));check(next.handle.appliedCount,1);next.handle.dispose();
                                     const saved=material();saved.userData[projection]='previous-label';saved.userData[arithmetic]=true;
                                     const owned=apply(scene(saved));owned.handle.dispose();check(saved.userData[projection],'previous-label');check(saved.userData[arithmetic],true);
                                     const changed=material(),owner=apply(scene(changed));changed.alphaTest=.25;changed.userData[projection]='external';
                                     const repeated=apply(scene(changed));check(repeated.handle.appliedCount,0);check(repeated.warnings.length,1);
                                     owner.handle.dispose();check(changed.alphaTest,.25);check(changed.userData[projection],'external');check(Object.hasOwn(changed.userData,arithmetic),false);
                                     const replaced=material(),oldData=replaced.userData,replacement=apply(scene(replaced));
                                     replaced.userData={external:true};replacement.handle.dispose();check(replaced.userData,{external:true});check(replaced.alphaTest,0);
                                     check(oldData[projection],'gequal_float_before_blend'); // detached objects are not rewritten
                                     const frozen=material();Object.freeze(frozen.userData);const failed=apply(scene(frozen));
                                     check(failed.handle.appliedCount,0);check(failed.warnings.length,1);check(frozen.alphaTest,0);
                                     check(failed.warnings[0].includes('projection installation failed'),true);failed.handle.dispose();
                                     const locked=material();Object.defineProperty(locked.userData,arithmetic,{value:true,writable:false,configurable:false});
                                     const partial=apply(scene(locked));check(partial.handle.appliedCount,0);check(locked.alphaTest,0);
                                     check(Object.hasOwn(locked.userData,projection),false);check(locked.userData[arithmetic],true);check(partial.warnings.length,1);
                                   } else if(group==='shader') {
                                     const m=material(),hook=(shader)=>{shader.fragmentShader+='\n// existing depth-bias hook';},key=()=> 'existing-depth-bias-key';
                                     m.onBeforeCompile=hook;m.customProgramCacheKey=key;
                                     const {handle}=apply(scene(m));check(m.onBeforeCompile,hook);check(m.customProgramCacheKey,key);
                                     const shader={fragmentShader:'existing'};m.onBeforeCompile(shader);check(shader.fragmentShader,'existing\n// existing depth-bias hook');
                                     const alpha=THREE.ShaderChunk.alphatest_fragment;
                                     check(alpha.includes('if ( diffuseColor.a < alphaTest ) discard;'),true);
                                     check(alpha.includes('#ifdef ALPHA_TO_COVERAGE'),true);check(m.alphaToCoverage,false);check(m.alphaHash,false);
                                     const fragment=THREE.ShaderLib.basic.fragmentShader;
                                     for(const chunk of ['map_fragment','color_fragment','alphamap_fragment'])check(fragment.indexOf('#include <'+chunk+'>')<fragment.indexOf('#include <alphatest_fragment>'),true);
                                     check(fragment.indexOf('#include <alphatest_fragment>')<fragment.indexOf('#include <opaque_fragment>'),true);
                                     // This explicitly pins a reason NOT to call the viewer GE byte-exact.
                                     // Native MODULATE floors ((sourceAlpha+1)*textureAlpha)/256 to128;
                                     // the normalized float product is127.8/255, below reference128/255.
                                     const nativeByte=((153+1)*213)>>8;
                                     const floatProduct=Math.fround(Math.fround(153/255)*Math.fround(213/255));
                                     check(nativeByte,128);check(nativeByte>=128,true);check(floatProduct>=Math.fround(128/255),false);
                                     check(m.userData[arithmetic],false);handle.dispose();check(m.onBeforeCompile,hook);check(m.customProgramCacheKey,key);
                                   } else throw new Error('unknown group '+group);
                                   console.log(JSON.stringify({group,checks}));
                                   """;

    [Theory]
    [InlineData("projection")]
    [InlineData("gating")]
    [InlineData("lifecycle")]
    [InlineData("shader")]
    public async Task AlphaModule_ExecutesExactGatingAndRestorationContract(string group)
    {
        var node = ResolveNode();
        Assert.SkipWhen(node == null, "Node.js is not on PATH.");
        var root = FindRoot();
        var output = Path.Combine(root, "TestOutput", "psp-ge-alpha-" + group + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var script = Path.Combine(output, "alpha-tests.mjs");
        await File.WriteAllTextAsync(script, Harness, TestContext.Current.CancellationToken);
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(node)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
        foreach (var argument in new[]
                 {
                     script,
                     Path.Combine(root, "src", "NeversoftMultitool", "Assets", "psp-ge-alpha.js"),
                     Path.Combine(root, "src", "NeversoftMultitool", "Assets", "three", "three.module.min.js"),
                     group
                 })
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        Assert.True(process.Start());
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }

            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await process.WaitForExitAsync(cleanup.Token);
            await Task.WhenAll(stdout, stderr).WaitAsync(cleanup.Token);
            throw;
        }

        var text = await stdout;
        var errors = await stderr;
        await File.WriteAllTextAsync(Path.Combine(output, "node.log"), text + errors, CancellationToken.None);
        Assert.True(process.ExitCode == 0, text + errors);
        using var json = JsonDocument.Parse(text);
        Assert.Equal(group, json.RootElement.GetProperty("group").GetString());
        Assert.True(json.RootElement.GetProperty("checks").GetInt32() > 0);
    }

    [Fact]
    public void Viewer_InstallsAfterFinalMaterialPassesAndRestoresBeforeResourceDisposal()
    {
        var root = FindRoot();
        var source = File.ReadAllText(Path.Combine(root, "src", "NeversoftMultitool", "Assets", "mesh-viewer.html"));
        Assert.Contains("import { applyPspGeAlphaTests } from './psp-ge-alpha.js'", source);
        var load = Function(source, "loadModel");
        const string install = "applyPspGeAlphaTests(root, { warn: warnPspAlpha })";
        foreach (var before in new[]
                 {
                     "applyPsxSemiTransparentUnlit(modelRoot)", "applyNativeSubtractiveUnlit(modelRoot)",
                     "applyNeversoftDepthBias(modelRoot)", "applyMaskCutoutStability(modelRoot)",
                     "applyMaskCutoutStability(skySceneRoot)"
                 })
        {
            AssertBefore(load, before, install);
        }

        Assert.Contains("for (const root of [modelRoot, skySceneRoot])", load);
        AssertBefore(load, install, "applyWireframe()");
        Assert.Contains("pspAlphaWarnings.length === 0", load);
        var unload = Function(source, "unloadCurrent");
        AssertBefore(unload, "for (const handle of pspAlphaTests) handle.dispose()", "pspAuthoredMips.dispose()");
        AssertBefore(unload, "for (const handle of pspAlphaTests) handle.dispose()", "disposeModel(modelRoot)");
        Assert.Contains("pspAlphaTests = []", unload);
        Assert.Contains("pspAlphaWarnings = []", unload);
        var stability = Function(source, "applyMaskCutoutStability");
        AssertBefore(stability, "material.userData?.neversoftPspGeMaterial?.kind === 'psp_ge_material'",
            "if (!(material.alphaTest > 0)");
        var project = File.ReadAllText(Path.Combine(root, "src", "NeversoftMultitool", "NeversoftMultitool.csproj"));
        Assert.Contains("Assets\\psp-ge-alpha.js\" CopyToOutputDirectory=\"PreserveNewest\"", project);
    }

    private static void AssertBefore(string source, string first, string second)
    {
        var a = source.IndexOf(first, StringComparison.Ordinal);
        var b = source.IndexOf(second, StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a, $"Expected '{first}' before '{second}'.");
    }

    private static string Function(string source, string name)
    {
        var start = source.IndexOf("function " + name + "(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
        Assert.True(end > start);
        return source[start..end];
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory != null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Source checkout root was not found.");
    }

    private static string? ResolveNode()
    {
        var name = OperatingSystem.IsWindows() ? "node.exe" : "node";
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                continue;
            }

            try
            {
                var path = Path.Combine(entry.Trim('"'), name);
                if (File.Exists(path))
                {
                    return path;
                }
            }
            catch (ArgumentException)
            {
                // Ignore malformed PATH entries and continue searching for the runtime.
            }
        }

        return null;
    }
}