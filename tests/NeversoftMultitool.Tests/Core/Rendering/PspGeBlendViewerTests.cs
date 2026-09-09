using System.Diagnostics;
using System.Text.Json;

namespace NeversoftMultitool.Tests.Core.Rendering;

/// <summary>Actual bundled Three state/lifecycle tests; real framebuffer readback is a separate gate.</summary>
public sealed class PspGeBlendViewerTests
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
                                   const fields=['blending','transparent','blendSrc','blendDst','blendEquation','blendSrcAlpha','blendDstAlpha',
                                     'blendEquationAlpha','forceSinglePass','alphaTest'];
                                   const labels={neversoftPspGeBlendProjection:'webgl_rgb_equation',neversoftPspGeNativeBlendArithmetic:false,
                                     neversoftPspGeBlendAlphaPolicy:'preserve_destination_not_stencil',neversoftPspGeDepthPolicy:'portable_unchanged',
                                     neversoftPspGeDrawOrder:'single_pass_portable_object_sort',neversoftPspGeNativeAlphaArithmetic:false,
                                     neversoftPspGeAlphaTestProjection:'gequal_float_before_blend'};
                                   const descriptor=(blend=0xaa,reference=128)=>({kind:'psp_ge_material',alphaBlendEnable:1,blend,
                                     blendFixA:blend===0x2a?0:0x123456,blendFixB:blend===0xaa?0xedcba9:0xffffff,
                                     alphaTestEnable:1,alphaTest:0xff0007|(reference<<8),blendUnapplied:true,alphaTestUnapplied:true,
                                     generatedCoordinatesUnapplied:true});
                                   const material=(blend=0xaa,reference=128,Constructor=THREE.MeshBasicMaterial)=>{
                                     const result=new Constructor({transparent:false,opacity:.75,depthWrite:true});
                                     result.blendColor.setRGB(.3,.4,.5,THREE.LinearSRGBColorSpace);result.blendAlpha=.37;
                                     result.userData={neversoftPspGeMaterial:descriptor(blend,reference),other:{preserve:true}};return result;
                                   };
                                   const scene=(...materials)=>{
                                     const root=new THREE.Group();
                                     for(const material of materials)root.add(new THREE.Mesh(new THREE.BufferGeometry(),material));return root;
                                   };
                                   const apply=root=>{const warnings=[];const handle=native.applyPspGeBlending(root,{warn:m=>warnings.push(m)});return {handle,warnings};};
                                   const state=m=>({...Object.fromEntries(fields.map(key=>[key,m[key]])),blendColor:m.blendColor});
                                   const untouched=m=>({opacity:m.opacity,transmission:m.transmission,blendAlpha:m.blendAlpha,premultipliedAlpha:m.premultipliedAlpha,
                                     alphaHash:m.alphaHash,alphaToCoverage:m.alphaToCoverage,depthWrite:m.depthWrite,depthTest:m.depthTest,
                                     map:m.map,alphaMap:m.alphaMap,color:m.color,side:m.side,polygonOffset:m.polygonOffset,
                                     polygonOffsetFactor:m.polygonOffsetFactor,polygonOffsetUnits:m.polygonOffsetUnits,
                                     onBeforeCompile:m.onBeforeCompile,customProgramCacheKey:m.customProgramCacheKey});
                                   const modes=[
                                     [0xaa,THREE.ConstantColorFactor,THREE.OneMinusConstantColorFactor,THREE.AddEquation],
                                     [0xa2,THREE.SrcAlphaFactor,THREE.OneFactor,THREE.AddEquation],
                                     [0x2a2,THREE.SrcAlphaFactor,THREE.OneFactor,THREE.ReverseSubtractEquation],
                                     [0x2aa,THREE.ConstantColorFactor,THREE.OneFactor,THREE.ReverseSubtractEquation],
                                     [0x2a,THREE.ZeroFactor,THREE.SrcAlphaFactor,THREE.AddEquation]
                                   ];
                                   if(group==='projection') {
                                     for(const [blend,src,dst,equation] of modes)for(const ref of [0,1,128,255])
                                     for(const Constructor of [THREE.MeshBasicMaterial,THREE.MeshStandardMaterial,THREE.MeshPhysicalMaterial]) {
                                       const m=material(blend,ref,Constructor),before=state(m),preserved=untouched(m),data=JSON.stringify(m.userData),version=m.version;
                                       const {handle,warnings}=apply(scene(m));
                                       check(handle.appliedCount,1);check(warnings,[]);check(m.blending,THREE.CustomBlending);check(m.transparent,true);
                                       check([m.blendSrc,m.blendDst,m.blendEquation],[src,dst,equation]);
                                       check([m.blendSrcAlpha,m.blendDstAlpha,m.blendEquationAlpha],[THREE.ZeroFactor,THREE.OneFactor,THREE.AddEquation]);
                                       check(m.forceSinglePass,true);check(m.alphaTest,ref/255);check(untouched(m),preserved);check(m.version>version,true);
                                       for(const [key,value] of Object.entries(labels))check(m.userData[key],value);
                                       check(m.userData.neversoftPspGeMaterial,JSON.parse(data).neversoftPspGeMaterial);
                                       if(src===THREE.ConstantColorFactor){check(m.blendColor===before.blendColor,false);check(m.blendColor.toArray(),[0x56/255,0x34/255,0x12/255]);}
                                       else check(m.blendColor,before.blendColor);
                                       handle.dispose();check(state(m),before);check(m.blendColor,before.blendColor);check(JSON.stringify(m.userData),data);
                                     }
                                     for(const [a,b,dst] of [[0,0xffffff,THREE.OneMinusConstantColorFactor],[0xffffff,0,THREE.OneMinusConstantColorFactor],
                                       [0x123456,0xffffff,THREE.OneFactor],[0xffffff,0xffffff,THREE.OneFactor]]){
                                       const m=material();Object.assign(m.userData.neversoftPspGeMaterial,{blendFixA:a,blendFixB:b});
                                       const {handle,warnings}=apply(scene(m));check(handle.appliedCount,1);check(warnings,[]);check(m.blendDst,dst);
                                       check(m.blendColor.toArray(),[(a&255)/255,((a>>>8)&255)/255,((a>>>16)&255)/255]);handle.dispose();
                                     }
                                     for(let ref=0;ref<256;ref++){
                                       const m=material(0xa2,ref);m.userData.neversoftPspGeMaterial.alphaTest|=0xf8;
                                       const {handle,warnings}=apply(scene(m));check(handle.appliedCount,1);check(m.alphaTest,ref/255);check(warnings,[]);handle.dispose();
                                     }
                                     for(const blend of [0xa2,0x2a2,0x2a])for(const stale of [undefined,null,NaN,'unused',-1,0x1000000]){
                                       const m=material(blend);m.userData.neversoftPspGeMaterial[blend===0x2a?'blendFixB':'blendFixA']=stale;
                                       const {handle,warnings}=apply(scene(m));check(handle.appliedCount,1);check(warnings,[]);handle.dispose();
                                     }
                                     for(const blend of modes.map(mode=>mode[0]))for(const ignored of [undefined,null,NaN,0x1000000,'disabled']){
                                       const m=material(blend);Object.assign(m.userData.neversoftPspGeMaterial,{alphaTestEnable:0,alphaTest:ignored});
                                       const {handle,warnings}=apply(scene(m));check(handle.appliedCount,1);check(warnings,[]);check(m.alphaTest,0);
                                       check(m.userData.neversoftPspGeAlphaTestProjection,'none');handle.dispose();
                                     }
                                     // Existing portable RGB can be projected even when generated native UVs remain unbound.
                                     const m=material(),map=new THREE.Texture(),alphaMap=new THREE.Texture();m.map=map;m.alphaMap=alphaMap;
                                     m.depthWrite=false;m.depthTest=false;m.side=THREE.DoubleSide;m.polygonOffset=true;m.polygonOffsetFactor=-2;
                                     const root=scene(m);root.children[0].renderOrder=17;const before=untouched(m),{handle}=apply(root);
                                     check(untouched(m),before);check(root.children[0].renderOrder,17);check(root.children[0].material,m);
                                     check(m.userData.neversoftPspGeMaterial.generatedCoordinatesUnapplied,true);handle.dispose();
                                   } else if(group==='gating') {
                                     for(const value of [undefined,null,[],{},42,{kind:'other-platform'},'psp_ge_material']){
                                       const m=material();m.userData.neversoftPspGeMaterial=value;const before=state(m),data=JSON.stringify(m.userData);
                                       const {handle,warnings}=apply(scene(m));check(handle.appliedCount,0);check(warnings,[]);check(state(m),before);check(JSON.stringify(m.userData),data);
                                     }
                                     for(const value of [undefined,null,0,2,'1',true]){
                                       const m=material();m.userData.neversoftPspGeMaterial.alphaBlendEnable=value;const before=state(m);
                                       const {handle,warnings}=apply(scene(m));check(handle.appliedCount,0);check(warnings,[]);check(state(m),before);
                                     }
                                     const standard=material(0x32);standard.transparent=true;
                                     const skipped=apply(scene(standard));check(skipped.handle.appliedCount,0);check(skipped.warnings,[]);check(standard.alphaTest,0);
                                     const malformed=[undefined,null,-1,1.5,NaN,Infinity,'16777215',true,0x1000000];
                                     const bad=[];
                                     for(const value of [...malformed,0,0x132,0x1aa,0x100aa,0x6a])bad.push([0xaa,'blend',value]);
                                     for(const blend of [0xaa,0x2aa])for(const value of malformed)bad.push([blend,'blendFixA',value]);
                                     for(const blend of [0xaa,0xa2,0x2a2,0x2aa])for(const value of [...malformed,0x101010])bad.push([blend,'blendFixB',value]);
                                     for(const value of [...malformed,1,0xffffff])bad.push([0x2a,'blendFixA',value]);
                                     for(const value of [...malformed,0xff8000,0xff8006,0xfe8007])bad.push([0xaa,'alphaTest',value]);
                                     for(const value of [undefined,null,2,'1',true])bad.push([0xaa,'alphaTestEnable',value]);
                                     for(const [blend,key,value] of bad){
                                       const m=material(blend);m.userData.neversoftPspGeMaterial[key]=value;const before=state(m),data=JSON.stringify(m.userData);
                                       const {handle,warnings}=apply(scene(m));check(handle.appliedCount,0);check(warnings.length,1);check(state(m),before);check(JSON.stringify(m.userData),data);
                                       check(warnings[0].includes('retaining portable material'),true);
                                     }
                                     for(const [key,values] of [['transparent',[true,0]],['blending',[THREE.AdditiveBlending,THREE.CustomBlending,THREE.NoBlending]],
                                       ['alphaTest',[.25,NaN,-1]],['alphaToCoverage',[true,undefined]],['alphaHash',[true,undefined]],['premultipliedAlpha',[true,undefined]],
                                       ['opacity',[NaN,Infinity,-.1,1.1]],['blendColor',[null,{r:0,g:0,b:0}]]])for(const value of values){
                                       const m=material();m[key]=value;const before=state(m),{handle,warnings}=apply(scene(m));
                                       check(handle.appliedCount,0);check(warnings.length,1);check(state(m),before);check(m[key],value);
                                       check(warnings[0].includes('incompatible portable'),true);
                                     }
                                     for(const Constructor of [THREE.ShaderMaterial,THREE.RawShaderMaterial,THREE.MeshNormalMaterial,THREE.MeshDepthMaterial]){
                                       const m=material(0xaa,128,Constructor),before=state(m),{handle,warnings}=apply(scene(m));
                                       check(handle.appliedCount,0);check(warnings.length,1);check(state(m),before);
                                     }
                                     for(const transmission of [.5,1,-.1,NaN,Infinity,-Infinity,undefined,null,'0',false]){
                                       const m=material(0xaa,128,THREE.MeshPhysicalMaterial);m.transmission=transmission;
                                       const before=state(m),preserved=untouched(m),data=JSON.stringify(m.userData),version=m.version;
                                       const {handle,warnings}=apply(scene(m));check(handle.appliedCount,0);check(warnings.length,1);
                                       check(warnings[0].includes('incompatible portable'),true);check(state(m),before);check(untouched(m),preserved);
                                       check(JSON.stringify(m.userData),data);check(m.version,version);handle.dispose();check(state(m),before);
                                     }
                                     for(const opacity of [0,1]){const m=material();m.opacity=opacity;const {handle}=apply(scene(m));check(handle.appliedCount,1);check(m.opacity,opacity);handle.dispose();}
                                     const badMaterial=material();badMaterial.userData.neversoftPspGeMaterial.blend=0x6a;const good=material(0xa2);
                                     const mixed=apply(scene(badMaterial,good));check(mixed.handle.appliedCount,1);check(mixed.warnings.length,1);check(badMaterial.transparent,false);check(good.transparent,true);mixed.handle.dispose();
                                   } else if(group==='lifecycle') {
                                     const a=material(),zero=material(0xa2,0),before=state(a),data=JSON.stringify(a.userData),map=new THREE.Texture();a.map=map;
                                     let disposals=0,clones=0;map.addEventListener('dispose',()=>disposals++);a.addEventListener('dispose',()=>disposals++);
                                     a.clone=()=>{clones++;throw new Error('must not clone material');};map.clone=()=>{clones++;throw new Error('must not clone map');};
                                     const first=apply(scene([a,zero,a],a));check(first.handle.appliedCount,2);check(first.warnings,[]);
                                     const second=apply(scene(a,zero));check(second.handle.appliedCount,0);check(second.warnings,[]);second.handle.dispose();
                                     check(a.transparent,true);check(zero.userData.neversoftPspGeBlendProjection,'webgl_rgb_equation');
                                     first.handle.dispose();first.handle.dispose();check(state(a),before);check(zero.transparent,false);check(JSON.stringify(a.userData),data);
                                     check(disposals,0);check(clones,0);check(a.map,map);
                                     const next=apply(scene(a));check(next.handle.appliedCount,1);next.handle.dispose();
                                     const saved=material();for(const key of Object.keys(labels))Object.defineProperty(saved.userData,key,{value:'previous',writable:true,enumerable:false,configurable:true});
                                     const descriptors=Object.getOwnPropertyDescriptors(saved.userData),owned=apply(scene(saved));owned.handle.dispose();
                                     check(Object.getOwnPropertyDescriptors(saved.userData),descriptors);
                                     const changed=material(),owner=apply(scene(changed));changed.alphaTest=.25;changed.blendDst=THREE.ZeroFactor;changed.transparent=false;
                                     changed.userData.neversoftPspGeBlendProjection='external';
                                     const repeated=apply(scene(changed));check(repeated.handle.appliedCount,0);check(repeated.warnings.length,1);
                                     owner.handle.dispose();check(changed.alphaTest,.25);check(changed.blendDst,THREE.ZeroFactor);check(changed.transparent,false);
                                     check(changed.userData.neversoftPspGeBlendProjection,'external');check(Object.hasOwn(changed.userData,'neversoftPspGeNativeBlendArithmetic'),false);
                                     const replaced=material(),oldData=replaced.userData,replacement=apply(scene(replaced));
                                     replaced.userData={external:true};replacement.handle.dispose();check(replaced.userData,{external:true});check(replaced.transparent,false);
                                     check(oldData.neversoftPspGeBlendProjection,'webgl_rgb_equation');
                                     // A shared original Color is never changed, even when one channel is locked.
                                     const sharedA=material(),sharedB=material(),shared=sharedA.blendColor;sharedB.blendColor=shared;
                                     Object.defineProperty(shared,'g',{value:.4,writable:false,configurable:false});const originalRGB=shared.toArray();
                                     const sharedOwner=apply(scene(sharedA));check(sharedOwner.handle.appliedCount,1);check(shared.toArray(),originalRGB);
                                     check(sharedB.blendColor,shared);check(sharedA.blendColor===shared,false);sharedOwner.handle.dispose();check(sharedA.blendColor,shared);
                                     const both=apply(scene(sharedA,sharedB));check(both.handle.appliedCount,2);check(sharedA.blendColor===sharedB.blendColor,false);
                                     both.handle.dispose();check(sharedA.blendColor,shared);check(sharedB.blendColor,shared);check(shared.toArray(),originalRGB);
                                     const recolored=material(),colorOwner=apply(scene(recolored)),ownedColor=recolored.blendColor;ownedColor.g=.91;
                                     colorOwner.handle.dispose();check(recolored.blendColor,ownedColor);check(recolored.blendColor.g,.91);
                                     const colorReplaced=material(),colorReplacement=apply(scene(colorReplaced)),externalColor=new THREE.Color(.1,.2,.3);
                                     colorReplaced.blendColor=externalColor;colorReplacement.handle.dispose();check(colorReplaced.blendColor,externalColor);
                                     const frozen=material(),frozenBefore=state(frozen);Object.freeze(frozen.userData);const failed=apply(scene(frozen));
                                     check(failed.handle.appliedCount,0);check(failed.warnings.length,1);check(state(frozen),frozenBefore);failed.handle.dispose();
                                     const locked=material(),lockedBefore=state(locked);
                                     Object.defineProperty(locked.userData,'neversoftPspGeNativeBlendArithmetic',{value:true,writable:false,configurable:false});
                                     const partial=apply(scene(locked));check(partial.handle.appliedCount,0);check(partial.warnings.length,1);check(state(locked),lockedBefore);
                                     check(Object.hasOwn(locked.userData,'neversoftPspGeBlendProjection'),false);check(locked.userData.neversoftPspGeNativeBlendArithmetic,true);
                                     // Fail after metadata and early material fields have already been installed.
                                     const late=material(),lateBefore=state(late),lateData=JSON.stringify(late.userData);
                                     Object.defineProperty(late,'alphaTest',{get:()=>0,set:value=>{if(value!==0)throw new Error('locked alpha test');}});
                                     const rolled=apply(scene(late));check(rolled.handle.appliedCount,0);check(rolled.warnings.length,1);check(state(late),lateBefore);check(JSON.stringify(late.userData),lateData);
                                     const colorLocked=material(),colorBefore=state(colorLocked),colorData=JSON.stringify(colorLocked.userData),lockedColor=colorLocked.blendColor;
                                     Object.defineProperty(colorLocked,'blendColor',{get:()=>lockedColor,set:()=>{throw new Error('locked color property');}});
                                     const colorFailed=apply(scene(colorLocked));check(colorFailed.handle.appliedCount,0);check(colorFailed.warnings.length,1);
                                     check(state(colorLocked),colorBefore);check(JSON.stringify(colorLocked.userData),colorData);check(lockedColor.toArray(),[.3,.4,.5]);
                                     const updateLocked=material(),updateBefore=state(updateLocked),updateData=JSON.stringify(updateLocked.userData);
                                     Object.defineProperty(updateLocked,'needsUpdate',{set:()=>{throw new Error('locked notification');}});
                                     const updateFailed=apply(scene(updateLocked));check(updateFailed.handle.appliedCount,0);check(updateFailed.warnings.length>=1,true);
                                     check(state(updateLocked),updateBefore);check(JSON.stringify(updateLocked.userData),updateData);
                                     // A failed one does not prevent an independent valid material from installing.
                                     const survivor=material(),survival=apply(scene(colorLocked,survivor));check(survival.handle.appliedCount,1);check(survival.warnings.length,1);survival.handle.dispose();
                                   } else if(group==='composition') {
                                     const m=material(),hook=shader=>{shader.fragmentShader+='\n// existing depth-bias hook';},key=()=> 'existing-depth-bias-key';
                                     m.onBeforeCompile=hook;m.customProgramCacheKey=key;const before=untouched(m),{handle}=apply(scene(m));
                                     check(untouched(m),before);check(m.onBeforeCompile,hook);check(m.customProgramCacheKey,key);
                                     const shader={fragmentShader:'existing'};m.onBeforeCompile(shader);check(shader.fragmentShader,'existing\n// existing depth-bias hook');
                                     const fragment=THREE.ShaderLib.basic.fragmentShader,alpha=THREE.ShaderChunk.alphatest_fragment;
                                     check(alpha.includes('if ( diffuseColor.a < alphaTest ) discard;'),true);check(m.alphaToCoverage,false);check(m.alphaHash,false);
                                     for(const chunk of ['map_fragment','color_fragment','alphamap_fragment'])check(fragment.indexOf('#include <'+chunk+'>')<fragment.indexOf('#include <alphatest_fragment>'),true);
                                     check(fragment.indexOf('#include <alphatest_fragment>')<fragment.indexOf('#include <opaque_fragment>'),true);
                                     check(THREE.ShaderChunk.opaque_fragment.includes('#ifdef OPAQUE'),true);check(m.transparent,true);
                                     const physical=THREE.ShaderLib.physical.fragmentShader;
                                     check(physical.indexOf('#include <alphatest_fragment>')<physical.indexOf('#include <opaque_fragment>'),true);
                                     check(THREE.ShaderChunk.opaque_fragment.includes('diffuseColor.a *= material.transmissionAlpha;'),true);
                                     // Compare is GEQUAL in normalized float space; passing alpha remains fractional.
                                     const cutoff=m.alphaTest,pass=alpha=>alpha<cutoff?null:alpha;
                                     check(pass(128/255),128/255);check(pass(127/255),null);check(pass(.75),.75);
                                     for(const sourceAlpha of [0,.3,1])for(const destinationAlpha of [0,.4,1])check(sourceAlpha*0+destinationAlpha*1,destinationAlpha);
                                     check(m.userData.neversoftPspGeBlendAlphaPolicy,'preserve_destination_not_stencil');
                                     // Fixed register coefficients are linear numbers, not sRGB color values.
                                     check(m.blendColor.r,0x56/255);check(Math.abs(m.blendColor.r-new THREE.Color(0x563412).r)>.1,true);
                                     // GE integer ADD rounds each term separately, unlike this continuous projection.
                                     const term=(color,factor)=>Math.floor(((2*color+1)*(2*factor+1))/1024);
                                     check(term(1,128)+term(1,128),0);check(Math.round(2*1*128/255),1);
                                     check(m.userData.neversoftPspGeNativeBlendArithmetic,false);check(m.userData.neversoftPspGeNativeAlphaArithmetic,false);
                                     check(m.userData.neversoftPspGeMaterial.blendUnapplied,true);check(m.userData.neversoftPspGeMaterial.alphaTestUnapplied,true);
                                     handle.dispose();check(m.onBeforeCompile,hook);check(m.customProgramCacheKey,key);
                                   } else throw new Error('unknown group '+group);
                                   console.log(JSON.stringify({group,checks}));
                                   """;

    [Theory]
    [InlineData("projection")]
    [InlineData("gating")]
    [InlineData("lifecycle")]
    [InlineData("composition")]
    public async Task BlendModule_ExecutesMeasuredProfileAndOwnershipContract(string group)
    {
        var node = ResolveNode();
        Assert.SkipWhen(node == null, "Node.js is not on PATH.");
        var root = FindRoot();
        var output = Path.Combine(root, "TestOutput", "psp-ge-blend-" + group + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var script = Path.Combine(output, "blend-tests.mjs");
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
                     Path.Combine(root, "src", "NeversoftMultitool", "Assets", "psp-ge-blend.js"),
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
    public void Viewer_InstallsBothRootsAfterFinalMaterialsAndDisposesInReverseOrder()
    {
        var root = FindRoot();
        var source = File.ReadAllText(Path.Combine(root, "src", "NeversoftMultitool", "Assets", "mesh-viewer.html"));
        Assert.Contains("import { applyPspGeBlending } from './psp-ge-blend.js'", source);
        var load = Function(source, "loadModel");
        const string install = "applyPspGeBlending(root, { warn: warnPspBlend })";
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
        Assert.Contains("pspBlendHandles.push(" + install + ")", load);
        AssertBefore(load, install, "applyPspGeAlphaTests(root, { warn: warnPspAlpha })");
        AssertBefore(load, install, "applyWireframe()");
        Assert.Contains("pspBlendWarnings.length === 0", load);
        var unload = Function(source, "unloadCurrent");
        AssertBefore(unload, "for (const handle of pspAlphaTests) handle.dispose()",
            "for (const handle of pspBlendHandles) handle.dispose()");
        AssertBefore(unload, "for (const handle of pspBlendHandles) handle.dispose()", "pspAuthoredMips.dispose()");
        AssertBefore(unload, "for (const handle of pspBlendHandles) handle.dispose()", "disposeModel(modelRoot)");
        Assert.Contains("pspBlendHandles = []", unload);
        Assert.Contains("pspBlendWarnings = []", unload);
        var project = File.ReadAllText(Path.Combine(root, "src", "NeversoftMultitool", "NeversoftMultitool.csproj"));
        Assert.Contains("Assets\\psp-ge-blend.js\" CopyToOutputDirectory=\"PreserveNewest\"", project);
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