using System.Diagnostics;
using System.Text.Json;

namespace NeversoftMultitool.Tests.Core.Rendering;

/// <summary>
///     Executes the actual pure browser evaluator/controller with the shipped Three.js
///     module. These are numerical/lifecycle tests, not a WebGL render or corpus gate.
/// </summary>
public sealed class PspNativePoseViewerTests
{
    private const string Harness = """
                                   import assert from 'node:assert/strict';
                                   import fs from 'node:fs';
                                   Error.stackTraceLimit = 0; // avoid megabytes of data-URL source in an assertion stack
                                   // Import exact checked-in bytes without changing package/module settings
                                   // or relying on a globally installed Three.js version.
                                   const moduleAt = async path => import('data:text/javascript;base64,' + fs.readFileSync(path).toString('base64'));
                                   const native = await moduleAt(process.argv[2]);
                                   const THREE = await moduleAt(process.argv[3]);
                                   const group = process.argv[4];
                                   let checks = 0;
                                   const near = (actual, expected, epsilon = 3e-6) => {
                                     assert.equal(actual.length, expected.length);
                                     for (let i = 0; i < expected.length; i++)
                                       assert.ok(Math.abs(actual[i] - expected[i]) <= epsilon, `${i}: ${actual[i]} != ${expected[i]}`);
                                     checks++;
                                   };
                                   const identity = [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1];
                                   const clone = value => JSON.parse(JSON.stringify(value));
                                   const track = (profile = 'compressed', q = [0,0,0,1], t = [0,0,0], qTicks = [0], tTicks = [0]) =>
                                     ({ profile, q, t, qTicks, tTicks });
                                   const descriptor = () => ({ version:1, clock:'remix_segment_float32', startTime:0, endTime:1,
                                     nodes:[3,7], parents:[-1,0], bones:[track(),track()], world:track('float_components') });
                                   const validate = d => native.validatePspNativePose(d, 8);
                                   const evaluate = (d, t) => native.evaluatePspNativePose(validate(d), t);
                                   // Independent double-precision matrix equations, not the production
                                   // helpers or Three.js Quaternion normalization.
                                   const matrix = (q, t = [0,0,0]) => {
                                     const [x,y,z,w] = q;
                                     return [1-2*(y*y+z*z),2*(x*y+z*w),2*(x*z-y*w),0,
                                             2*(x*y-z*w),1-2*(z*z+x*x),2*(y*z+x*w),0,
                                             2*(x*z+y*w),2*(y*z-x*w),1-2*(y*y+x*x),0, ...t,1];
                                   };
                                   const product = (a,b) => Array.from({length:16}, (_,i) =>
                                     Array.from({length:4}, (_,k) => a[Math.floor(i/4)*4+k]*b[k*4+i%4]).reduce((a,b)=>a+b,0));
                                   const normalize = q => { const length = Math.hypot(...q); return q.map(v=>v/length); };
                                   const uniformInverse = m => [m[0],m[4],m[8],0,m[1],m[5],m[9],0,m[2],m[6],m[10],0,
                                     -(m[12]*m[0]+m[13]*m[1]+m[14]*m[2]),
                                     -(m[12]*m[4]+m[13]*m[5]+m[14]*m[6]),
                                     -(m[12]*m[8]+m[13]*m[9]+m[14]*m[10]),1];

                                   if (group === 'sampling') {
                                     const d = descriptor();
                                     const a = [0,0,0.8,-0.8], b = [0.3,0,0,0.2];
                                     d.bones[0] = track('compressed', [...a,...b], [1,2,3,4,6,8], [10,20], [10,20]);
                                     near(evaluate(d, 0)[0], matrix(b,[1,2,3])); // before first: Q last, T first
                                     near(evaluate(d, 10/60)[0], matrix(a,[1,2,3]));
                                     near(evaluate(d, 20/60)[0], matrix(b,[4,6,8]));
                                     near(evaluate(d, 0.25)[0], matrix(normalize(a.map((v,i)=>(v-b[i])/2)),[2.5,4,5.5]));
                                     near(evaluate(d, 8)[0], matrix(b,[4,6,8])); // local clamp to segment end
                                     assert.ok(Math.abs(evaluate(d,10/60)[0][0]-matrix(normalize(a))[0]) > 0.2); checks++;
                                     // Zero dot must not negate the second endpoint.
                                     d.bones[0] = track('compressed',[0,0,1,0,1,0,0,0],[0,0,0],[0,60],[0]);
                                     near(evaluate(d,0.5)[0],matrix([Math.SQRT1_2,0,Math.SQRT1_2,0]));
                                     // Empty Q is identity, but empty translation is not admitted.
                                     d.bones[0] = track('compressed',[],[1,0,0],[],[0]);
                                     d.world = track('float_components',[0,0,0,1,0,0,0,1],[10,0,0,20,0,0],[10,20],[10,20]);
                                     near(evaluate(d,0)[0],matrix([0,0,0,1],[21,0,0])); // OBA pre-first T last
                                     near(evaluate(d,10/60)[0],matrix([0,0,0,1],[11,0,0]));
                                     near(evaluate(d,0.25)[0],matrix([0,0,0,1],[16,0,0]));
                                     // Global time is rounded AFTER double local addition, then *60f;
                                     // local input is not prematurely rounded or truncated to a tick.
                                     const clocked = descriptor(); clocked.startTime = Math.fround(3.9666667); clocked.endTime = Math.fround(5.5);
                                     clocked.bones[0] = track('compressed',[0,0,0,1],[0,0,0,1000,0,0],[0],[0,1000]);
                                     const local = 0.123456789012345;
                                     const tick = Math.fround(Math.fround(clocked.startTime+local)*60);
                                     near(evaluate(clocked,local)[0].slice(12,15),[tick,0,0],3e-5);
                                     near(evaluate(clocked,-99)[0],evaluate(clocked,0)[0]);
                                     clocked.startTime=1000; clocked.endTime=1001;
                                     near(evaluate(clocked,.5)[0],matrix([0,0,0,1],[1000,0,0]));

                                     // Non-rigid neck IBM proves InvertUniform cannot be replaced by a
                                     // general inverse or algebraic cancellation. Dummy affects basis only.
                                     const head = descriptor();
                                     const q0=[0.2,0,0,0.7], qn=[0,0,0.4,0.8], qr=[0,0.3,0,0.9];
                                     head.bones[0]=track('compressed',q0,[1,2,3]);
                                     head.bones[1]=track('compressed',[0,0,0,1],[0,2,0]);
                                     head.world=track('float_components',[0,0,0,1],[7,8,9]);
                                     const inv=[2,0.2,0,0,0,1.5,0,0,0,0,0.75,0,3,4,5,1];
                                     const dummy=[1,0.1,0,0,0,2,0,0,0,0,1,0,0,0,0,1];
                                     head.head={ chain:[track('compressed',qn,[4,0,0]),track('compressed',qr,[0,5,0])],
                                                 inverseNeck:inv,inverseDummy:dummy };
                                     let neck=product(matrix(qn,[4,0,0]),matrix(qr,[0,5,0]));
                                     neck=product(uniformInverse(inv),product(inv,neck));
                                     const translation=neck.slice(12,15); neck.splice(12,3,0,0,0);
                                     neck=product(dummy,neck); neck.splice(12,3,...translation);
                                     near(evaluate(head,0)[0],product(matrix(q0,[1,2,3]),product(neck,matrix([0,0,0,1],[7,8,9]))),3e-5);
                                     near(evaluate(head,0)[1],matrix([0,0,0,1],[0,2,0])); // stays local, no double parent accumulation
                                   } else if (group === 'validation') {
                                     const malformed = [
                                       d=>d.version=2, d=>d.clock='evaluate_this_script()', d=>d.endTime=d.startTime,
                                       d=>d.startTime=NaN, d=>d.nodes[1]=3, d=>d.nodes[0]=8, d=>d.parents[1]=1,
                                       d=>d.parents[0]=1, d=>d.parents[1]=-1, d=>d.bones.pop(),
                                       d=>d.bones[0].profile='float_components', d=>d.world.profile='compressed',
                                       d=>d.bones[0].q[0]=Infinity, d=>d.bones[0].t[0]=1e100,
                                       d=>d.bones[0].q=[0,0,0,0], d=>d.bones[0].qTicks=[-1],
                                       d=>d.bones[0].qTicks=[16384], d=>d.bones[0].tTicks=[32768],
                                       d=>d.bones[0].qTicks=[0,0], d=>d.bones[0].tTicks=[],
                                       d=>d.world.qTicks=[], d=>d.world.tTicks=[],
                                       d=>d.bones[0].qTicks.length=1000001,
                                       d=>d.head={chain:[],inverseNeck:identity},
                                       d=>d.head={chain:[track()],inverseNeck:[...identity.slice(0,15),2]}
                                     ];
                                     for(const mutate of malformed) { const d=descriptor(); mutate(d); assert.throws(()=>validate(d)); checks++; }
                                     const copied=descriptor(), validated=validate(copied);
                                     copied.bones[0].q[2]=5; copied.nodes[0]=99; copied.parents[1]=-1;
                                     near(native.evaluatePspNativePose(validated,0)[0],identity);
                                     assert.equal(validated.nodes[0],3); assert.equal(validated.parents[1],0); checks++;
                                     assert.throws(()=>native.evaluatePspNativePose(validated,NaN)); checks++;
                                   } else if (group === 'lifecycle') {
                                     const scene = new THREE.Group();
                                     scene.position.set(10,-2,1); scene.scale.setScalar(0.5);
                                     const root = new THREE.Bone(), child = new THREE.Bone();
                                     root.position.set(5,0,0); child.position.set(0,2,0);
                                     scene.add(root); root.add(child); scene.updateMatrixWorld(true);
                                     const original=root.matrix.clone(), originalChild=child.matrix.clone();
                                     const d=descriptor();
                                     d.bones[0]=track('compressed',[0,0,0.8,0.8],[1,2,3]);
                                     d.bones[1]=track('compressed',[0,0,0,1],[0,4,0]);
                                     const second=clone(d); second.bones[0].t=[9,8,7];
                                     const errors=[];
                                     const controller=native.createPspNativePoseController([d,null,second],new Map([[3,root],[7,child]]),8,
                                       (index,message)=>errors.push({index,message}));
                                     const mixer=new THREE.AnimationMixer(scene);
                                     const clips=[0,1,2].map(i=>new THREE.AnimationClip('clip'+i,1,[
                                       new THREE.VectorKeyframeTrack(root.uuid+'.position',[0,1],[5,0,0,105,0,0])]));
                                     let action=mixer.clipAction(clips[0]); controller.setClip(0); action.play();
                                     mixer.update(0.25); controller.apply(action.time); scene.updateMatrixWorld(true);
                                     near(root.matrix.elements,matrix([0,0,0.8,0.8],[1,2,3]));
                                     assert.equal(root.matrixAutoUpdate,false); assert.equal(child.matrixAutoUpdate,false); checks++;
                                     const expectedWorld=product(matrix([0,0,0,1],[0,4,0]),
                                       product(matrix([0,0,0.8,0.8],[1,2,3]),scene.matrix.elements));
                                     near(child.matrixWorld.elements,expectedWorld);
                                     // Independent weighted position, including native affine distortion
                                     // and an authored IBM, consumed by the real Three matrix convention.
                                     const point=new THREE.Vector3(2,3,4), ibm=new THREE.Matrix4().makeTranslation(-1,0,0);
                                     const actual=point.clone().applyMatrix4(ibm).applyMatrix4(child.matrixWorld).multiplyScalar(0.6)
                                       .add(point.clone().applyMatrix4(root.matrixWorld).multiplyScalar(0.4));
                                     const apply=(p,m)=>[0,1,2].map(c=>p[0]*m[c]+p[1]*m[4+c]+p[2]*m[8+c]+m[12+c]);
                                     const p0=apply([1,3,4],expectedWorld), p1=apply([2,3,4],product(matrix([0,0,0.8,0.8],[1,2,3]),scene.matrix.elements));
                                     near(actual.toArray(),p0.map((v,i)=>v*0.6+p1[i]*0.4));
                                     // The viewer's native framing branch uses the posed SkinnedMesh
                                     // bounds, not the unchanged geometry box at the authored bind pose.
                                     const geometry=new THREE.BufferGeometry();
                                     geometry.setAttribute('position',new THREE.Float32BufferAttribute([2,3,4,3,3,4,2,4,4],3));
                                     geometry.setAttribute('skinIndex',new THREE.Uint16BufferAttribute([0,1,0,0,0,1,0,0,0,1,0,0],4));
                                     geometry.setAttribute('skinWeight',new THREE.Float32BufferAttribute([0.4,0.6,0,0,0.4,0.6,0,0,0.4,0.6,0,0],4));
                                     const skinned=new THREE.SkinnedMesh(geometry,new THREE.MeshBasicMaterial());
                                     scene.add(skinned);
                                     skinned.bind(new THREE.Skeleton([root,child],[new THREE.Matrix4(),ibm]),new THREE.Matrix4());
                                     scene.updateMatrixWorld(true); skinned.computeBoundingBox();
                                     const posedBox=skinned.boundingBox.clone().applyMatrix4(skinned.matrixWorld);
                                     assert.ok(posedBox.clone().expandByScalar(1e-6).containsPoint(actual)); checks++;
                                     geometry.computeBoundingBox();
                                     const unposedBox=geometry.boundingBox.clone().applyMatrix4(skinned.matrixWorld);
                                     assert.ok(posedBox.getCenter(new THREE.Vector3()).distanceTo(unposedBox.getCenter(new THREE.Vector3()))>1); checks++;
                                     // Paused seek forward/back still overrides mixer-written TRS.
                                     for(const time of [0.8,0.1,0.1]) { action.time=time; mixer.update(0); controller.apply(time); near(root.matrix.elements,matrix([0,0,0.8,0.8],[1,2,3])); }
                                     controller.restore(); action.stop(); controller.setClip(1); action=mixer.clipAction(clips[1]); action.play();
                                     action.time=0.5; mixer.update(0); controller.apply(action.time); scene.updateMatrixWorld(true);
                                     assert.equal(root.matrixAutoUpdate,true); near(root.position.toArray(),[55,0,0]);
                                     near(child.matrix.elements,originalChild.elements);
                                     controller.restore(); action.stop(); controller.setClip(2); action=mixer.clipAction(clips[2]); action.play();
                                     mixer.update(0); controller.apply(0); near(root.matrix.elements,matrix([0,0,0.8,0.8],[9,8,7]));
                                     controller.dispose(); mixer.stopAllAction(); scene.updateMatrixWorld(true);
                                     assert.equal(controller.active,false); assert.equal(root.matrixAutoUpdate,true);
                                     near(root.matrix.elements,original.elements); near(child.matrix.elements,originalChild.elements);
                                     assert.equal(controller.apply(0),false); assert.deepEqual(errors,[]); checks++;
                                     // A different scene/source parent never receives a partial override.
                                     const wrongParent=new THREE.Bone();
                                     const rejected=native.createPspNativePoseController([d],new Map([[3,root],[7,wrongParent]]),8,
                                       (index,message)=>errors.push({index,message}));
                                     assert.equal(rejected.setClip(0),false); assert.equal(errors.length,1);
                                     near(root.matrix.elements,original.elements);
                                     // Preserve an originally matrix-owned object, not only auto TRS.
                                     root.matrixAutoUpdate=false;
                                     const exact=root.matrix.clone(); exact.elements[4]=0.25; root.matrix.copy(exact);
                                     const matrixOwned=native.createPspNativePoseController([d],new Map([[3,root],[7,child]]),8);
                                     matrixOwned.setClip(0); matrixOwned.apply(0); matrixOwned.restore();
                                     assert.equal(root.matrixAutoUpdate,false); near(root.matrix.elements,exact.elements);
                                   } else throw new Error('Unknown group '+group);
                                   process.stdout.write(JSON.stringify({group,checks}));
                                   """;

    [Theory]
    [InlineData("sampling")]
    [InlineData("validation")]
    [InlineData("lifecycle")]
    public async Task NativeModule_ExecutesNumericalAndLifecycleContract(string group)
    {
        var node = ResolveNode();
        Assert.SkipWhen(node == null, "Node.js is not on PATH.");
        var root = FindRoot();
        var output = Path.Combine(root, "TestOutput",
            "psp-native-viewer-" + group + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var script = Path.Combine(output, "native-pose-tests.mjs");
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
                     Path.Combine(root, "src", "NeversoftMultitool", "Assets", "psp-native-pose.js"),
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
    public void ViewerLifecycle_AppliesNativeLocalsAfterMixerAndRestoresBeforeStopping()
    {
        var root = FindRoot();
        var source = File.ReadAllText(Path.Combine(root, "src", "NeversoftMultitool", "Assets", "mesh-viewer.html"));
        Assert.Contains("from './psp-native-pose.js'", source);
        Assert.Contains("gltf.parser.json.animations", source);
        Assert.Contains("gltf.parser.associations", source);
        Assert.Contains("animation.extras.neversoftPspNativePose", source);
        var loop = source[source.IndexOf("renderer.setAnimationLoop", StringComparison.Ordinal)..];
        AssertBefore(loop, "mixer.update(dt)", "pspNativePose.apply(currentAnimTime())");
        AssertBefore(loop, "pspNativePose.apply(currentAnimTime())", "renderer.render(scene, camera)");
        AssertBefore(Function(source, "seekAnim"), "mixer.update(0)", "pspNativePose.apply(currentAnimTime())");
        AssertBefore(Function(source, "setAnim"), "pspNativePose.restore()", "activeAction.stop()");
        AssertBefore(Function(source, "setAnim"), "mixer.update(0)", "pspNativePose.apply(currentAnimTime())");
        AssertBefore(Function(source, "unloadCurrent"), "pspNativePose.dispose()", "mixer.stopAllAction()");
        Assert.Contains("pspNativePose = null", Function(source, "unloadCurrent"));
        Assert.DoesNotContain("restore()", Function(source, "pauseAnim"));
        Assert.Contains("obj.computeBoundingBox()", Function(source, "frameModel"));
        Assert.Contains("obj.boundingBox", Function(source, "frameModel"));
        AssertBefore(Function(source, "setAnim"), "pspNativePose.apply(currentAnimTime())", "frameModel(modelRoot)");
        Assert.Contains("pspNativeCulling.set(obj, obj.frustumCulled)", Function(source, "syncPspNativeCulling"));
        Assert.Contains("obj.frustumCulled = culled", Function(source, "syncPspNativeCulling"));
        Assert.Contains("syncPspNativeCulling()", Function(source, "unloadCurrent"));
        var project = File.ReadAllText(Path.Combine(root, "src", "NeversoftMultitool", "NeversoftMultitool.csproj"));
        Assert.Contains("Assets\\psp-native-pose.js\" CopyToOutputDirectory=\"PreserveNewest\"", project);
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