using System.Diagnostics;
using System.Text.Json;

namespace NeversoftMultitool.Tests.Core.Rendering;

/// <summary>
///     Executes the actual framing and camera placement functions with the shipped Three.js module.
///     Numerical bounds/lifecycle coverage, not a WebGL or native appearance claim.
/// </summary>
public sealed class ViewerSkinnedFramingTests
{
    private const string Harness = """
                                   import assert from 'node:assert/strict';
                                   import fs from 'node:fs';
                                   Error.stackTraceLimit = 0;
                                   const [viewerPath, threePath, group] = process.argv.slice(2);
                                   const THREE = await import('data:text/javascript;base64,' + fs.readFileSync(threePath).toString('base64'));
                                   const source = fs.readFileSync(viewerPath, 'utf8');
                                   function productionFunction(name) {
                                     const start = source.indexOf('function '+name+'(');
                                     const end = source.indexOf('\n    }', start);
                                     assert.ok(start >= 0 && end > start);
                                     return source.slice(start, end + 6);
                                   }
                                   const framing = ['frameModel','updateCameraFrustum','orbitDistance','placeCamera'].map(productionFunction).join('\n');
                                   // Stub only interaction/tuning side effects. Bounds, camera placement
                                   // and projection matrices execute the actual viewer functions.
                                   const create = new Function('THREE', 'pspNativePose', 'viewport', 'mode', `
                                     const window = {innerWidth:viewport?.[0] ?? 640,innerHeight:viewport?.[1] ?? 480};
                                     let framingRadius = 1, framingCenter = new THREE.Vector3();
                                     const perspCamera = new THREE.PerspectiveCamera(45,1,.01,100);
                                     const orthoCamera = new THREE.OrthographicCamera(-1,1,1,-1,.01,100);
                                     const projectionMode = mode ?? 'perspective';
                                     const camera = projectionMode === 'perspective' ? perspCamera : orthoCamera;
                                     const controls = {target:new THREE.Vector3(), update() {}};
                                     let controlMode = 'orbit', walkEyeHeightHint = null, isLevelModel = false;
                                     let flySpeed, eyeHeight, walkSpeed, lastGroundY, walkYSettled, walkAirborne, walkVerticalVelocity;
                                     const FLY_SPEED_FACTOR = 1, EYE_HEIGHT_FACTOR = .05, WALK_SPEED_EYE_FACTOR = 1, WALK_SPEED_FACTOR = 1;
                                     const projectionElevation = () => 0;
                                     ${framing}
                                     return {
                                       frame(root) { frameModel(root); return {radius:framingRadius, center:framingCenter.toArray(), near:perspCamera.near, camera}; },
                                       place(azimuth,elevation) { placeCamera(azimuth,elevation); },
                                       resize(width,height) { window.innerWidth=width;window.innerHeight=height;updateCameraFrustum(); }
                                     };
                                   `);
                                   let checks = 0;
                                   const near = (a,b,tolerance=1e-6) => { assert.equal(a.length,b.length); a.forEach((v,i)=>assert.ok(Number.isFinite(v)&&Math.abs(v-b[i])<=tolerance, `${v} != ${b[i]}`)); checks++; };
                                   const box = (lo,hi) => new THREE.Box3(new THREE.Vector3(...lo),new THREE.Vector3(...hi));
                                   const expect = (actual,bounds) => { const s=bounds.getBoundingSphere(new THREE.Sphere()); near(actual.center,s.center.toArray()); near([actual.radius],[Math.max(s.radius,1e-4)]); near([actual.near],[actual.radius/100]); };
                                   function geometry(points=[-8,-8,-2,8,-8,-2,8,8,2,-8,8,2]) {
                                     const g = new THREE.BufferGeometry();
                                     g.setAttribute('position',new THREE.Float32BufferAttribute(points,3));
                                     const count=points.length/3;
                                     g.setAttribute('normal',new THREE.Float32BufferAttribute(Array.from({length:count},()=>[0,1,0]).flat(),3));
                                     g.setAttribute('skinIndex',new THREE.Uint16BufferAttribute(Array.from({length:count},()=>[0,0,0,0]).flat(),4));
                                     g.setAttribute('skinWeight',new THREE.Float32BufferAttribute(Array.from({length:count},()=>[1,0,0,0]).flat(),4));
                                     return g;
                                   }
                                   function skin(root,g=geometry(),mode=THREE.AttachedBindMode) {
                                     const bone = new THREE.Bone(); root.add(bone);
                                     const material = new THREE.MeshBasicMaterial();
                                     const mesh = new THREE.SkinnedMesh(g,material); root.add(mesh);
                                     mesh.bindMode=mode; mesh.bind(new THREE.Skeleton([bone],[new THREE.Matrix4()]),new THREE.Matrix4());
                                     return {mesh,bone,material,g};
                                   }
                                   if(group==='singular') {
                                     for(const native of [null,{active:false},{active:true}]) {
                                       const root=new THREE.Group(), s=skin(root), viewer=create(THREE,native);
                                       s.bone.scale.set(.25,.5,0); s.bone.position.set(3,-4,5);
                                       const normals=Array.from(s.g.attributes.normal.array), weights=Array.from(s.g.attributes.skinWeight.array);
                                       expect(viewer.frame(root),box([1,-8,5],[5,0,5]));
                                       assert.equal(s.bone.scale.z,0); assert.equal(s.mesh.material,s.material);
                                       assert.deepEqual(Array.from(s.g.attributes.normal.array),normals);
                                       assert.deepEqual(Array.from(s.g.attributes.skinWeight.array),weights); checks+=4;
                                       // Same geometry, different bones: bounds are per posed object and
                                       // must never replace the shared raw geometry bounding box.
                                       s.g.computeBoundingBox(); const raw=s.g.boundingBox.clone();
                                       const second=skin(root,s.g);second.bone.scale.set(.5,.25,0);second.bone.position.set(-3,2,1);
                                       expect(viewer.frame(root),box([-7,-8,1],[5,4,5]));
                                       assert.ok(s.g.boundingBox.equals(raw));checks++;
                                     }
                                   } else if(group==='recompute') {
                                     const root=new THREE.Group(), s=skin(root), viewer=create(THREE,null);
                                     s.bone.scale.set(.25,.5,0);expect(viewer.frame(root),box([-2,-4,0],[2,4,0]));
                                     s.bone.position.set(10,20,30);s.bone.scale.set(.5,.25,0);
                                     expect(viewer.frame(root),box([6,18,30],[14,22,30]));
                                     // PSP native matrices are authored directly with auto-update disabled.
                                     s.bone.matrixAutoUpdate=false;s.bone.matrix.makeScale(.125,.25,0);s.bone.matrix.setPosition(-2,-3,-4);
                                     expect(create(THREE,{active:true}).frame(root),box([-3,-5,-4],[-1,-1,-4]));
                                   } else if(group==='bindings') {
                                     for(const mode of [THREE.AttachedBindMode,THREE.DetachedBindMode]) {
                                       const ancestor=new THREE.Group(), root=new THREE.Group();ancestor.add(root);
                                       const s=skin(root,geometry(),mode), viewer=create(THREE,null);
                                       s.bone.scale.set(.25,.5,0);viewer.frame(root);
                                       // Ancestor and mesh transforms change without a renderer pass.
                                       ancestor.position.set(100,200,300);root.position.set(10,20,30);s.mesh.position.set(7,8,9);
                                       const offset=mode===THREE.AttachedBindMode?[110,220,330]:[227,448,669];
                                       expect(viewer.frame(root),box([offset[0]-2,offset[1]-4,offset[2]],[offset[0]+2,offset[1]+4,offset[2]]));
                                       assert.equal(s.bone.scale.z,0);checks++;
                                     }
                                   } else if(group==='inclusion') {
                                     const root=new THREE.Group(), viewer=create(THREE,null);
                                     const add=(lo,hi)=>{const g=new THREE.BufferGeometry();g.setAttribute('position',new THREE.Float32BufferAttribute([...lo,...hi],3));const m=new THREE.Mesh(g,new THREE.MeshBasicMaterial());root.add(m);return m;};
                                     const visible=add([-1,-2,-3],[1,2,3]);
                                     const hidden=add([10,20,30],[11,21,31]);hidden.visible=false;
                                     const overlay=add([-11,-21,-31],[-10,-20,-30]);overlay.material.name='collision_overlay';
                                     const sky=add([-1000,-1000,-1000],[1000,1000,1000]);sky.userData.neversoftSkyMesh=true;
                                     const marker=new THREE.Object3D();marker.position.set(10000,10000,10000);root.add(marker);
                                     expect(viewer.frame(root),box([-11,-21,-31],[11,21,31]));
                                     assert.equal(hidden.visible,false);assert.equal(overlay.material.name,'collision_overlay');checks+=2;
                                     visible.position.set(20,0,0);expect(viewer.frame(root),box([-11,-21,-31],[21,21,31]));
                                     // Preserve the existing fallback when no eligible mesh contributes.
                                     const empty=new THREE.Group();const e=viewer.frame(empty);near(e.center,[0,0,0]);near([e.radius,e.near],[1,.01]);
                                     const skyOnly=new THREE.Group();skyOnly.add(sky);expect(viewer.frame(skyOnly),box([-1000,-1000,-1000],[1000,1000,1000]));
                                   } else if(group==='viewport-perspective' || group==='viewport-orthographic') {
                                     const mode=group==='viewport-perspective'?'perspective':'orthographic';
                                     // Narrow panel layout, square, landscape, and a valid extreme portrait.
                                     for(const viewport of [[298,647],[640,640],[1280,720],[1,1000]]) {
                                       const root=new THREE.Group(), s=skin(root), viewer=create(THREE,null,viewport,mode);
                                       s.bone.position.set(3,-4,5);
                                       const result=viewer.frame(root), camera=result.camera;
                                       for(const pose of [[0,0],[45,25],[-135,-20]]) {
                                         viewer.place(...pose);camera.updateMatrixWorld(true);
                                         const matrix=new THREE.Matrix4().multiplyMatrices(camera.projectionMatrix,camera.matrixWorldInverse);
                                         const frustum=new THREE.Frustum().setFromProjectionMatrix(matrix);
                                         // All six frustum planes must contain the whole posed bounding
                                         // sphere, not just its centre or a set of favourable sample points.
                                         for(const plane of frustum.planes) {
                                           const clearance=plane.distanceToPoint(new THREE.Vector3(...result.center));
                                           assert.ok(Number.isFinite(clearance) && clearance>=result.radius-1e-6, `${mode} ${viewport}: ${clearance} < ${result.radius}`);checks++;
                                         }
                                       }
                                       // Resizing updates the lens but must not reset a manual view.
                                       camera.position.set(123,456,789);camera.lookAt(2,3,4);
                                       const position=camera.position.clone(), rotation=camera.quaternion.clone();
                                       viewer.resize(777,333);
                                       assert.ok(camera.position.equals(position));assert.ok(camera.quaternion.equals(rotation));checks+=2;
                                     }
                                   } else if(group==='viewport-invalid') {
                                     for(const viewport of [[0,0],[0,500],[500,0],[NaN,500],[500,NaN],[Infinity,500],[-1,500]]) {
                                       for(const mode of ['perspective','orthographic']) {
                                         const root=new THREE.Group();skin(root);
                                         const result=create(THREE,null,viewport,mode).frame(root), camera=result.camera;
                                         assert.ok(camera.position.toArray().every(Number.isFinite));
                                         assert.ok(camera.projectionMatrix.elements.every(Number.isFinite));checks+=2;
                                         if(mode==='perspective') {assert.equal(camera.aspect,1);checks++;}
                                       }
                                     }
                                   } else throw new Error('Unknown group '+group);
                                   console.log(JSON.stringify({group,checks}));
                                   """;

    [Theory]
    [InlineData("singular")]
    [InlineData("recompute")]
    [InlineData("bindings")]
    [InlineData("inclusion")]
    [InlineData("viewport-perspective")]
    [InlineData("viewport-orthographic")]
    [InlineData("viewport-invalid")]
    public async Task Framing_UsesCurrentPosedBoundsAndPreservesExistingInclusion(string group)
    {
        var node = ResolveNode();
        Assert.SkipWhen(node == null, "Node.js is not on PATH.");
        var root = FindRoot();
        var output = Path.Combine(root, "TestOutput",
            "viewer-skinned-framing-" + group + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var script = Path.Combine(output, "framing-tests.mjs");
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
                     Path.Combine(root, "src", "NeversoftMultitool", "Assets", "mesh-viewer.html"),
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
    public void InitialAndSelectedSkinClips_ReframeAfterSamplingWithoutChangingSeekPolicy()
    {
        var source =
            File.ReadAllText(Path.Combine(FindRoot(), "src", "NeversoftMultitool", "Assets", "mesh-viewer.html"));
        var load = Function(source, "loadModel");
        var sampled = load.IndexOf("mixer.update(0)", StringComparison.Ordinal);
        Assert.True(sampled >= 0);
        var afterSample = load[sampled..];
        Assert.Contains("pspNativePose && pspNativePose.active", afterSample);
        Assert.Contains("modelRoot.getObjectByProperty('isSkinnedMesh', true)", afterSample);
        Assert.Contains("frameModel(modelRoot)", afterSample);
        Assert.Contains("restoreCameraState(cameraState)", afterSample);
        var select = Function(source, "setAnim");
        Assert.True(select.IndexOf("mixer.update(0)", StringComparison.Ordinal)
                    < select.IndexOf("frameModel(modelRoot)", StringComparison.Ordinal));
        Assert.Contains("modelRoot.getObjectByProperty('isSkinnedMesh', true)", select);
        // Ordinary playback/seek must not jerk the user's camera every frame.
        Assert.DoesNotContain("frameModel", Function(source, "seekAnim"));
        var loopStart = source.IndexOf("renderer.setAnimationLoop", StringComparison.Ordinal);
        var loopEnd = source.IndexOf("window.addEventListener('resize'", loopStart, StringComparison.Ordinal);
        Assert.DoesNotContain("frameModel", source[loopStart..loopEnd]);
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
