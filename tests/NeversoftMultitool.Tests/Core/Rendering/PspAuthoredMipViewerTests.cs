using System.Diagnostics;
using System.Text.Json;

namespace NeversoftMultitool.Tests.Core.Rendering;

/// <summary>
///     Executes the shipped mip consumer with actual bundled Three objects. PNGs are
///     independently encoded in Node; this does not replace a WebGL sampling gate.
/// </summary>
public sealed class PspAuthoredMipViewerTests
{
    private const string Harness = """
                                   import assert from 'node:assert/strict';
                                   import fs from 'node:fs';
                                   import zlib from 'node:zlib';
                                   import crypto from 'node:crypto';
                                   Error.stackTraceLimit = 0;
                                   const uri = source => 'data:text/javascript;base64,' + Buffer.from(source).toString('base64');
                                   const threeUri = uri(fs.readFileSync(process.argv[3]));
                                   const THREE = await import(threeUri);
                                   const source = fs.readFileSync(process.argv[2], 'utf8');
                                   assert.equal(source.split("'./three/three.module.min.js'").length, 2);
                                   const native = await import(uri(source.replace("'./three/three.module.min.js'", JSON.stringify(threeUri))));
                                   const requestedGroup = process.argv[4];
                                   const resourceOnly = requestedGroup.endsWith('-resource-only');
                                   const group = resourceOnly ? requestedGroup.slice(0, -'-resource-only'.length) : requestedGroup;
                                   let checks = 0;
                                   const check = (actual, expected) => { assert.deepEqual(actual, expected); checks++; };
                                   const copy = value => JSON.parse(JSON.stringify(value));
                                   const crc = bytes => {
                                     let value = 0xffffffff;
                                     for (const byte of bytes) {
                                       value ^= byte;
                                       for (let bit = 0; bit < 8; bit++) value = (value >>> 1) ^ ((value & 1) ? 0xedb88320 : 0);
                                     }
                                     return (value ^ 0xffffffff) >>> 0;
                                   };
                                   const chunk = (type, data) => {
                                     const bytes = Buffer.concat([Buffer.alloc(4), Buffer.from(type), data, Buffer.alloc(4)]);
                                     bytes.writeUInt32BE(data.length, 0);
                                     bytes.writeUInt32BE(crc(bytes.subarray(4, bytes.length - 4)), bytes.length - 4);
                                     return bytes;
                                   };
                                   const png = (width, height, rgba = [247, 61, 123, 137]) => {
                                     const header = Buffer.alloc(13);
                                     header.writeUInt32BE(width, 0); header.writeUInt32BE(height, 4);
                                     header[8] = 8; header[9] = 6;
                                     const raw = Buffer.alloc(height * (width * 4 + 1));
                                     for (let y = 0; y < height; y++) for (let x = 0; x < width; x++)
                                       for (let c = 0; c < 4; c++) raw[y * (width * 4 + 1) + 1 + x * 4 + c] = rgba[c];
                                     return Buffer.concat([Buffer.from([137,80,78,71,13,10,26,10]), chunk('IHDR', header),
                                       chunk('IDAT', zlib.deflateSync(raw)), chunk('IEND', Buffer.alloc(0))]).toString('base64');
                                   };
                                   const level = (width, height, rgba) => ({ width, height, png: png(width, height, rgba) });
                                   const chain = (id = 7) => ({ id, levels: [level(4, 2), level(2, 1, [3, 217, 91, 43])] });
                                   const descriptor = () => ({ version: 1, chains: [chain()] });
                                   const texture = () => {
                                     const t = new THREE.Texture({ width: 4, height: 2, portable: true });
                                     t.flipY = false; t.colorSpace = THREE.SRGBColorSpace;
                                     t.wrapS = THREE.RepeatWrapping; t.wrapT = THREE.ClampToEdgeWrapping;
                                     t.minFilter = THREE.LinearMipmapLinearFilter; t.magFilter = THREE.NearestFilter;
                                     t.offset.set(.125, .25); t.repeat.set(3, 5); t.center.set(.5, .75); t.rotation = .25;
                                     t.channel = 1; t.anisotropy = 4; t.name = 'authored test'; t.updateMatrix(); t.needsUpdate = true;
                                     return t;
                                   };
                                   const material = (id = 7, map = texture()) => {
                                     const m = new THREE.MeshBasicMaterial({ map });
                                     m.userData = { neversoftPspGeMipChain: id };
                                     if (!resourceOnly) m.userData.neversoftPspGeMaterial = { texfilter: 7 };
                                     return m;
                                   };
                                   const scene = (...materials) => {
                                     const root = new THREE.Group();
                                     for (const material of materials) root.add(new THREE.Mesh(new THREE.BufferGeometry(), material));
                                     return root;
                                   };
                                   const decoder = () => {
                                     const decoded = [], warnings = [];
                                     return { decoded, warnings, warn: value => warnings.push(value),
                                       async decodeImage(bytes, expected) {
                                         const b = Buffer.from(bytes);
                                         const width = b.readUInt32BE(16), height = b.readUInt32BE(20);
                                         check(expected, { width, height });
                                         const dataLength = b.readUInt32BE(33);
                                         const raw = zlib.inflateSync(b.subarray(41, 41 + dataLength));
                                         const image = { width, height, rgba: [...raw.subarray(1, 5)], closes: 0, close() { this.closes++; } };
                                         decoded.push(image); return image;
                                       }
                                     };
                                   };

                                   if (group === 'validation') {
                                     const d = descriptor();
                                     const valid = native.validatePspAuthoredMips(d);
                                     check([...valid.keys()], [7]); check(valid.get(7).map(x => [x.width, x.height]), [[4,2],[2,1]]);
                                     check(valid.get(7)[1].png instanceof Uint8Array, true);
                                     d.chains[0].levels[0].width = 64;
                                     check(valid.get(7)[0].width, 4);
                                     check(native.validatePspAuthoredMips({ version:1, chains:[] }).size, 0);
                                     const invalid = [null, [], {}, {version:2,chains:[]}, {version:1,chains:null},
                                       {version:1,chains:Array(4097).fill(chain())}, {version:1,chains:[chain(),chain()]}];
                                     for (const id of [-1, 1.25, NaN, Infinity, '7', 0x80000000]) {
                                       const x = descriptor(); x.chains[0].id = id; invalid.push(x);
                                     }
                                     for (const dimension of [0, -1, 3, 1024, NaN, Infinity, '4']) {
                                       const x = descriptor(); x.chains[0].levels[0].width = dimension; invalid.push(x);
                                     }
                                     for (const levels of [[], Array(9).fill(level(1,1)), [level(1,1),level(1,1)],
                                       [level(4,2),level(1,1)], [level(4,2),level(4,2)], [null]]) {
                                       const x = descriptor(); x.chains[0].levels = levels; invalid.push(x);
                                     }
                                     for (const value of ['', 'data:image/png;base64,'+png(4,2), png(4,2)+'\n', '!!!!',
                                       'AAAA'.repeat(700000), png(2,2), Buffer.from('not a PNG').toString('base64')]) {
                                       const x = descriptor(); x.chains[0].levels[0].png = value; invalid.push(x);
                                     }
                                     const bytes = Buffer.from(png(4,2), 'base64');
                                     const mutations = [Buffer.concat([bytes, Buffer.from([0])]), bytes.subarray(0,bytes.length-12)];
                                     const badCrc = Buffer.from(bytes); badCrc[29] ^= 1; mutations.push(badCrc);
                                     const badLength = Buffer.from(bytes); badLength.writeUInt32BE(0xffffffff, 33); mutations.push(badLength);
                                     const sig = Buffer.from(bytes); sig[0] = 0; mutations.push(sig);
                                     const header = Buffer.from(bytes.subarray(16,29)); header[8] = 3;
                                     mutations.push(Buffer.concat([bytes.subarray(0,8),chunk('IHDR',header),bytes.subarray(33)]));
                                     mutations.push(Buffer.concat([bytes.subarray(0,33),chunk('ABCD',Buffer.alloc(0)),bytes.subarray(33)]));
                                     mutations.push(Buffer.concat([bytes.subarray(0,33),chunk('acTL',Buffer.alloc(8)),bytes.subarray(33)]));
                                     mutations.push(Buffer.concat([bytes.subarray(0,33),bytes.subarray(8,33),bytes.subarray(33)]));
                                     for (const bytes of mutations) {
                                       const x = descriptor(); x.chains[0].levels[0].png = bytes.toString('base64'); invalid.push(x);
                                     }
                                     for (const x of invalid) { assert.throws(() => native.validatePspAuthoredMips(x), /Invalid PSP authored mip/); checks++; }
                                     // A 512px chain may stop after eight levels, or earlier. No 1x1 fill.
                                     const full = {version:1, chains:[{id:0, levels:Array.from({length:8},(_,i)=>level(512>>i,256>>i))}]};
                                     check(native.validatePspAuthoredMips(full).get(0).length, 8);
                                     // Incompressible valid maximum dimensions: protects the base64 parser
                                     // against RegExp stack overflow on million-character real payloads.
                                     const maxHeader=Buffer.alloc(13);maxHeader.writeUInt32BE(512,0);maxHeader.writeUInt32BE(512,4);
                                     maxHeader[8]=8;maxHeader[9]=6;
                                     const noise=crypto.randomBytes(512*(512*4+1));
                                     for(let y=0;y<512;y++)noise[y*(512*4+1)]=0;
                                     const largePng=Buffer.concat([Buffer.from([137,80,78,71,13,10,26,10]),chunk('IHDR',maxHeader),
                                       chunk('IDAT',zlib.deflateSync(noise)),chunk('IEND',Buffer.alloc(0))]).toString('base64');
                                     check(largePng.length>1300000,true);
                                     check(native.validatePspAuthoredMips({version:1,chains:[{id:0,levels:[{width:512,height:512,png:largePng}]}]}).size,1);
                                   } else if (group === 'lifecycle') {
                                     const m = material(), original = m.map, originalVersion = original.source.version;
                                     let originalDisposes = 0; original.addEventListener('dispose', () => originalDisposes++);
                                     m.alphaMap = original;
                                     const spy = decoder(), handle = await native.preparePspAuthoredMips(scene(m), descriptor(), spy);
                                     const t = m.map;
                                     check(handle.appliedCount, 1); check(t instanceof THREE.Texture, true);
                                     check(t !== original && t.source !== original.source, true);
                                     check(original.source.version, originalVersion); check(original.mipmaps.length, 0);
                                     check(m.alphaMap, original); check(t.image, spy.decoded[0]); check(t.mipmaps, spy.decoded);
                                     check(t.generateMipmaps, false); check(t.mipmaps[1].rgba, [3,217,91,43]);
                                     check(t.userData.neversoftPspGeMipProjection,'authored_images_webgl_lod');
                                     check(t.userData.neversoftPspGeNativeLod,false);check(t.userData.neversoftPspGeQuantizedFiltering,false);
                                     check(original.userData.neversoftPspGeMipProjection,undefined);
                                     for (const key of ['colorSpace','wrapS','wrapT','minFilter','magFilter','anisotropy','channel','rotation',
                                       'name','format','internalFormat','type','flipY','premultiplyAlpha','unpackAlignment','matrixAutoUpdate']) check(t[key], original[key]);
                                     for (const key of ['offset','repeat','center','matrix']) { check(t[key].toArray(),original[key].toArray()); check(t[key] !== original[key],true); }
                                     let disposes = 0; t.addEventListener('dispose', () => disposes++);
                                     handle.dispose(); handle.dispose();
                                     check(m.map, original); check(disposes, 1); check(originalDisposes, 0);
                                     check(spy.decoded.map(x=>x.closes), [1,1]); check(spy.warnings, []);
                                     const other = material(), secondSpy = decoder();
                                     const second = await native.preparePspAuthoredMips(scene(other), descriptor(), secondSpy);
                                     const replacement = texture(); other.map = replacement;
                                     second.dispose(); check(other.map, replacement); check(secondSpy.decoded.map(x=>x.closes),[1,1]);
                                   } else if (group === 'sharing') {
                                     const first = texture(), sameImage = texture(); sameImage.source = first.source;
                                     const a = material(7,first), b = material(8,sameImage), c = material(7,first);
                                     const d = descriptor(); d.chains.push(chain(8),chain(9));
                                     d.chains[1].levels[1] = level(2,1,[97,23,241,173]);
                                     const spy = decoder(), handle = await native.preparePspAuthoredMips(scene([a,b],c,a),d,spy);
                                     check(handle.appliedCount,3); check(spy.decoded.length,4); // unused chain9 not decoded
                                     check(new Set([a.map.source,b.map.source,c.map.source,first.source]).size,4);
                                     check(a.map.mipmaps[1], c.map.mipmaps[1]); check(a.map.mipmaps[1] !== b.map.mipmaps[1],true);
                                     check(a.map.mipmaps[1].rgba,[3,217,91,43]); check(b.map.mipmaps[1].rgba,[97,23,241,173]);
                                     check(a.map.mipmaps !== c.map.mipmaps,true);
                                     handle.dispose(); check(spy.decoded.map(x=>x.closes),[1,1,1,1]);
                                     check(a.map,first); check(b.map,sameImage); check(c.map,first);
                                   } else if (group === 'fallback') {
                                     for (const absent of [undefined,null]) {
                                       const m = material(), t=m.map, spy=decoder();
                                       delete m.userData.neversoftPspGeMipChain; // legacy portable file
                                       const h=await native.preparePspAuthoredMips(scene(m),absent,spy);
                                       check(h.appliedCount,0); check(m.map,t); check(spy.decoded.length,0); check(spy.warnings,[]); h.dispose();
                                       m.userData.neversoftPspGeMipChain=7;
                                       const missing=await native.preparePspAuthoredMips(scene(m),absent,spy);
                                       check(missing.appliedCount,0);check(m.map,t);check(spy.decoded.length,0);check(spy.warnings.length,1);
                                       assert.match(spy.warnings[0],/referenced chain library is missing.*retaining portable glTF map/);checks++;
                                       missing.dispose();
                                     }
                                     for (const malformed of [{version:2,chains:[]},{version:1,chains:null}]) {
                                       const m=material(),t=m.map,spy=decoder();
                                       const h=await native.preparePspAuthoredMips(scene(m),malformed,spy);
                                       check(h.appliedCount,0); check(m.map,t); check(spy.decoded.length,0);
                                       check(spy.warnings.length,1); assert.match(spy.warnings[0],/retaining portable glTF map/); checks++;
                                     }
                                     const a=material(), b=material(8), untouched=material(); untouched.userData={};
                                     const unreferenced=material(); delete unreferenced.userData.neversoftPspGeMipChain;
                                     const missing=material(999), flipped=material(); flipped.map.flipY=true;
                                     const originals=[a,b,untouched,unreferenced,missing,flipped].map(x=>x.map);
                                     const d=descriptor(); d.chains.push(chain(8)); d.chains[0].levels[0].png='broken';
                                     const spy=decoder(), h=await native.preparePspAuthoredMips(scene(a,b,untouched,unreferenced,missing,flipped),d,spy);
                                     check(h.appliedCount,1); check(a.map,originals[0]); check(b.map!==originals[1],true);
                                     check([untouched,unreferenced,missing,flipped].map(x=>x.map),originals.slice(2));
                                     check(spy.decoded.length,2); check(spy.warnings.every(x=>x.includes('retaining portable glTF map')),true); h.dispose();
                                     const dup=descriptor(); dup.chains.push(chain(),chain(8));
                                     const duplicates=decoder(), dh=await native.preparePspAuthoredMips(scene(a,b),dup,duplicates);
                                     check(dh.appliedCount,1); check(a.map,originals[0]); check(b.map!==originals[1],true); dh.dispose();
                                     const bad=decoder(); const decode=bad.decodeImage; let calls=0;
                                     bad.decodeImage=async(bytes, expected)=>{ if(++calls===2) throw new Error('decode rejected'); return decode(bytes,expected); };
                                     const failed=await native.preparePspAuthoredMips(scene(a,b),{version:1,chains:[chain(),chain(8)]},bad);
                                     check(failed.appliedCount,1); check(a.map,originals[0]); check(bad.decoded[0].closes,1);
                                     failed.dispose(); check(bad.decoded.map(x=>x.closes),[1,1,1]);
                                     const mismatch=decoder(), originalDecode=mismatch.decodeImage;
                                     mismatch.decodeImage=async(bytes,expected)=>{ const result=await originalDecode(bytes,expected); result.width++; return result; };
                                     const mh=await native.preparePspAuthoredMips(scene(a),descriptor(),mismatch);
                                     check(mh.appliedCount,0); check(mismatch.decoded[0].closes,1); mh.dispose(); check(mismatch.decoded[0].closes,1);
                                   } else if (group === 'provenance') {
                                     // Exact PSP level resources need no invented GE shading state.
                                     const levelMaterial=material(),legacyGe=material(),ordinary=material(),baseOnly=material();
                                     delete levelMaterial.userData.neversoftPspGeMaterial;
                                     ordinary.userData={};delete baseOnly.userData.neversoftPspGeMipChain;
                                     const originals=[levelMaterial,legacyGe,ordinary,baseOnly].map(m=>m.map);
                                     const spy=decoder(),h=await native.preparePspAuthoredMips(scene(levelMaterial,legacyGe,ordinary,baseOnly),descriptor(),spy);
                                     check(h.appliedCount,2);check(spy.decoded.length,2);
                                     check(levelMaterial.map.mipmaps[1].rgba,[3,217,91,43]);
                                     check(levelMaterial.userData.neversoftPspGeMaterial,undefined);
                                     check([ordinary.map,baseOnly.map],originals.slice(2));
                                     check(levelMaterial.map.colorSpace,originals[0].colorSpace);
                                     check(levelMaterial.map.minFilter,originals[0].minFilter);
                                     check(levelMaterial.map.magFilter,originals[0].magFilter);
                                     h.dispose();check([levelMaterial,legacyGe,ordinary,baseOnly].map(m=>m.map),originals);
                                     check(spy.decoded.map(image=>image.closes),[1,1]);
                                     // A reference is still typed and resolved through the versioned,
                                     // bounded image library; it is never a filename or arbitrary URI.
                                     for(const id of ['7',-1,7.5,NaN,Infinity,0x80000000,{},[],true]) {
                                       const m=material(id),original=m.map,invalid=decoder();
                                       delete m.userData.neversoftPspGeMaterial;
                                       const ih=await native.preparePspAuthoredMips(scene(m),descriptor(),invalid);
                                       check(ih.appliedCount,0);check(m.map,original);check(invalid.decoded.length,0);
                                       check(invalid.warnings.length,1);ih.dispose();
                                     }
                                   } else if (group === 'cancellation') {
                                     const a=material(), original=a.map, sourceVersion=original.source.version;
                                     const spy=decoder();
                                     const before=await native.preparePspAuthoredMips(scene(a),descriptor(),{...spy,isCurrent:()=>false});
                                     check(before.appliedCount,0); check(spy.decoded.length,0); check(a.map,original);
                                     let current=true, release, entered;
                                     const enteredPromise=new Promise(resolve=>entered=resolve);
                                     const pending=new Promise(resolve=>release=resolve);
                                     const base=spy.decodeImage;
                                     const first=native.preparePspAuthoredMips(scene(a),descriptor(),{...spy,isCurrent:()=>current,
                                       decodeImage:async(bytes,expected)=>{ const image=await base(bytes,expected); entered(); await pending; return image; }});
                                     await enteredPromise;
                                     check(a.map,original); check(original.source.version,sourceVersion);
                                     current=false;
                                     // A newer load installs its own handle before the obsolete decode ends.
                                     const nextSpy=decoder(), next=await native.preparePspAuthoredMips(scene(a),descriptor(),nextSpy), nextMap=a.map;
                                     release(); const obsolete=await first;
                                     check(obsolete.appliedCount,0); check(a.map,nextMap); check(spy.decoded.map(x=>x.closes),[1]);
                                     obsolete.dispose(); check(a.map,nextMap); check(spy.decoded[0].closes,1); check(spy.warnings,[]);
                                     next.dispose(); check(a.map,original); check(nextSpy.decoded.map(x=>x.closes),[1,1]);
                                     let calls=0;
                                     const between=decoder(); const betweenDecode=between.decodeImage;
                                     const bh=await native.preparePspAuthoredMips(scene(a,material(8)),{version:1,chains:[chain(),chain(8)]},
                                       {...between,isCurrent:()=>calls<3,decodeImage:async(bytes,expected)=>{calls++;return betweenDecode(bytes,expected);}});
                                     check(bh.appliedCount,0); check(a.map,original); check(between.decoded.map(x=>x.closes),[1,1,1]);
                                     check(original.source.version,sourceVersion);
                                   } else if (group === 'decoder') {
                                     const calls=[], images=[];
                                     globalThis.createImageBitmap=async(blob,options)=>{
                                       const bytes=Buffer.from(await blob.arrayBuffer());
                                       calls.push({type:blob.type,options,bytes:bytes.toString('base64')});
                                       const image={width:bytes.readUInt32BE(16),height:bytes.readUInt32BE(20),closes:0,close(){this.closes++;}};
                                       images.push(image);return image;
                                     };
                                     const d=descriptor(),m=material();
                                     const h=await native.preparePspAuthoredMips(scene(m),d,{warn:message=>assert.fail(message)});
                                     check(h.appliedCount,1); check(calls.length,2);
                                     for(let i=0;i<calls.length;i++) {
                                       check(calls[i].type,'image/png'); check(calls[i].bytes,d.chains[0].levels[i].png);
                                       check(calls[i].options,{imageOrientation:'none',premultiplyAlpha:'none',colorSpaceConversion:'none'});
                                     }
                                     h.dispose(); check(images.map(x=>x.closes),[1,1]);
                                   } else if (group === 'ownership') {
                                     const originalDispose=THREE.Texture.prototype.dispose;
                                     try {
                                       for(const failure of ['cyclic-data','unsupported-shape','installation']) {
                                         const a=material(),b=material(8),first=a.map,firstVersion=first.source.version;
                                         if(failure==='cyclic-data')b.map.userData.loop=b.map.userData;
                                         if(failure==='unsupported-shape')b.map={isTexture:true,flipY:false};
                                         const second=b.map;
                                         if(failure==='installation')Object.defineProperty(b,'map',{
                                           get:()=>second,set:value=>{if(value!==second)throw new Error('test rejected replacement');}});
                                         const disposed=[];
                                         THREE.Texture.prototype.dispose=function(){disposed.push(this);originalDispose.call(this);};
                                         const spy=decoder(),h=await native.preparePspAuthoredMips(scene(a,b),{version:1,chains:[chain(),chain(8)]},spy);
                                         check(h.appliedCount,0);check(a.map,first);check(b.map,second);
                                         check(first.source.version,firstVersion);check(spy.decoded.map(image=>image.closes),[1,1,1,1]);
                                         check(disposed.length,2);check(new Set(disposed).size,2);check(disposed.includes(first),false);check(disposed.includes(second),false);
                                         check(spy.warnings.length,1);assert.match(spy.warnings[0],/texture installation failed[\s\S]*retaining portable glTF map/);checks++;
                                         h.dispose();check(disposed.length,2);check(spy.decoded.map(image=>image.closes),[1,1,1,1]);
                                       }
                                     } finally {THREE.Texture.prototype.dispose=originalDispose;}
                                     // A material replaced during decoding must not retain orphan images
                                     // waiting for an otherwise empty handle to be disposed.
                                     const m=material(),replacement=texture(),spy=decoder(),decode=spy.decodeImage;
                                     spy.decodeImage=async(bytes,expected)=>{
                                       const image=await decode(bytes,expected);if(spy.decoded.length===2)m.map=replacement;return image;
                                     };
                                     const h=await native.preparePspAuthoredMips(scene(m),descriptor(),spy);
                                     check(h.appliedCount,0);check(m.map,replacement);check(spy.decoded.map(image=>image.closes),[1,1]);
                                     h.dispose();check(spy.decoded.map(image=>image.closes),[1,1]);
                                   } else throw new Error('unknown group '+group);
                                   console.log(JSON.stringify({group:requestedGroup,checks}));
                                   """;

    [Theory]
    [InlineData("validation")]
    [InlineData("lifecycle")]
    [InlineData("sharing")]
    [InlineData("fallback")]
    [InlineData("cancellation")]
    [InlineData("decoder")]
    [InlineData("ownership")]
    [InlineData("provenance")]
    [InlineData("sharing-resource-only")]
    [InlineData("fallback-resource-only")]
    [InlineData("cancellation-resource-only")]
    [InlineData("ownership-resource-only")]
    public async Task AuthoredMipModule_ExecutesValidationAndOwnershipContract(string group)
    {
        var node = ResolveNode();
        Assert.SkipWhen(node == null, "Node.js is not on PATH.");
        var root = FindRoot();
        var output = Path.Combine(root, "TestOutput",
            "psp-authored-mips-" + group + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var script = Path.Combine(output, "mip-tests.mjs");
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
                     Path.Combine(root, "src", "NeversoftMultitool", "Assets", "psp-authored-mips.js"),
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