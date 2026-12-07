import * as THREE from './three/three.module.min.js';
import { prepareWiiCoverageMips } from './psp-authored-mips.js';

// The admitted retail program has eleven TEV stages: shade the base, then
// shade/mix three overlays. Each stage clamps independently in encoded bytes.
const vertexShader = `
#include <common>
#include <logdepthbuf_pars_vertex>
#ifndef USE_UV1
attribute vec2 uv1;
#endif
#ifndef USE_UV2
attribute vec2 uv2;
#endif
#ifndef USE_UV3
attribute vec2 uv3;
#endif
#ifdef WII_RAW_COLOR
attribute vec4 _psx_color_0;
#endif
uniform float wiiUOffset;
varying vec2 vWiiUv0;
varying vec2 vWiiUv1;
varying vec2 vWiiUv2;
varying vec2 vWiiUv3;
varying vec4 vWiiColor;
void main() {
  vWiiUv0 = uv;
  vWiiUv1 = uv1 + vec2(wiiUOffset, 0.0);
  vWiiUv2 = uv2;
  vWiiUv3 = uv3;
  #ifdef WII_RAW_COLOR
    vWiiColor = _psx_color_0;
  #else
    vWiiColor = color;
  #endif
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
  // Cancel perspective interpolation for GX's screen-affine raster color.
  // UVs deliberately retain their ordinary perspective interpolation.
  vWiiColor *= gl_Position.w;
  #include <logdepthbuf_vertex>
}`;

const fragmentShader = `
#include <logdepthbuf_pars_fragment>
uniform sampler2D wiiLayer0;
uniform sampler2D wiiLayer1;
uniform sampler2D wiiLayer2;
uniform sampler2D wiiLayer3;
uniform vec4 wiiLodBias;
varying vec2 vWiiUv0;
varying vec2 vWiiUv1;
varying vec2 vWiiUv2;
varying vec2 vWiiUv3;
varying vec4 vWiiColor;
vec4 bytes(vec4 value) { return floor(clamp(value, 0.0, 1.0) * 255.0 + 0.5); }
vec3 q2(vec3 a, vec3 c) {
  return clamp(floor((2.0 * a * (c + floor(c / 128.0)) + 128.0) / 256.0), 0.0, 255.0);
}
float q1(float a, float c) {
  return clamp(floor((a * (c + floor(c / 128.0)) + 128.0) / 256.0), 0.0, 255.0);
}
vec4 shade(vec4 texel, vec3 konst, vec4 raster) {
  return vec4(q2(texel.rgb, q2(raster.rgb, konst)), q1(texel.a, raster.a));
}
vec3 layerMix(vec3 a, vec3 b, float mask) {
  float f = mask + floor(mask / 128.0);
  return clamp(floor((a * (256.0 - f) + b * f + 128.0) / 256.0), 0.0, 255.0);
}
void main() {
  #include <logdepthbuf_fragment>
  // NMT retains raw overbright RGB as byte/128; Wii coverage alpha is byte/255.
  vec4 raster = floor(clamp(vWiiColor * gl_FragCoord.w * vec4(128.0, 128.0, 128.0, 255.0), 0.0, 255.0));
  vec4 base = shade(bytes(texture2D(wiiLayer0, vWiiUv0, wiiLodBias.x)), vec3(66.0, 193.0, 204.0), raster);
  vec4 one = shade(bytes(texture2D(wiiLayer1, vWiiUv1, wiiLodBias.y)), vec3(255.0), raster);
  vec4 two = shade(bytes(texture2D(wiiLayer2, vWiiUv2, wiiLodBias.z)), vec3(255.0), raster);
  vec4 three = shade(bytes(texture2D(wiiLayer3, vWiiUv3, wiiLodBias.w)), vec3(255.0), raster);
  vec3 rgb = layerMix(layerMix(layerMix(base.rgb, one.rgb, one.a), two.rgb, two.a), three.rgb, three.a);
  gl_FragColor = sRGBTransferEOTF(vec4(rgb, base.a) / 255.0);
  #include <colorspace_fragment>
}`;

function descriptor(material) {
  const value = material?.userData?.neversoftWiiGxFourLayer;
  if (value?.kind !== 'wii_gx_four_layer' || value.uVelocity !== -1 ||
      !Array.isArray(value.layers) || value.layers.length !== 4) return null;
  return value.layers.every(layer => layer && Number.isInteger(layer.texture) && layer.texture >= 0 &&
    typeof layer.clamp === 'boolean' && Number.isFinite(layer.lodBias) &&
    layer.lodBias >= -4 && layer.lodBias <= 3.96875 && Number.isInteger(layer.lodBias * 32) &&
    Number.isInteger(layer.maxMip) && layer.maxMip >= 0 && layer.maxMip <= 10 &&
    (layer.mipChain == null ? layer.maxMip === 0 : Number.isInteger(layer.mipChain) && layer.mipChain >= 0)) ? value : null;
}

function layerKey(layer) {
  return [layer.texture, layer.clamp, layer.lodBias, layer.maxMip, layer.mipChain ?? null].join('/');
}

// Retail 8017E284..8017E2F8 truncates, then masks the integer portion. In
// particular negative offsets are not JavaScript remainder or GLSL mod.
function wrappedOffset(seconds, velocity) {
  const milliseconds = Math.min(0xffffffff, Math.max(0, Math.floor(seconds * 1000)));
  const clock = Math.fround(Math.fround(milliseconds) * Math.fround(0.001));
  const shifted = Math.fround(Math.fround(clock * velocity) + 8);
  const remainder = Math.fround(shifted - (Math.trunc(shifted) & ~15));
  return Math.fround(remainder < 0 ? remainder + 8 : remainder - 8);
}

export async function prepareWiiGxFourLayers(gltf, options = {}) {
  const isCurrent = options.isCurrent ?? (() => true);
  const warn = options.warn ?? (message => console.warn(message));
  const layers = new Map(), sources = new Map(), variants = new Map();
  const maps = new Set(), assignments = [];
  let mipHandle = null, disposed = false, seconds = 0;
  const handle = {
    apply(root) {
      if (!root || disposed || !isCurrent()) return;
      root.traverse(object => {
        if (!object.isMesh || object.isSkinnedMesh || object.isInstancedMesh ||
            !object.geometry || object.geometry.morphAttributes.position?.length) return;
        const original = object.material;
        const materials = Array.isArray(original) ? original : [original];
        if (!materials.some(material => descriptor(material))) return;
        const geometry = object.geometry, count = geometry.getAttribute('position')?.count;
        const raw = geometry.getAttribute('_psx_color_0'), color = geometry.getAttribute('color');
        if (!count || color?.itemSize !== 4 || color.count !== count ||
            (raw && (raw.itemSize !== 4 || raw.count !== count)) ||
            ['uv', 'uv1', 'uv2', 'uv3'].some(name => {
              const uv = geometry.getAttribute(name);
              return uv?.itemSize !== 2 || uv.count !== count;
            })) return;
        const replaced = materials.map(material => {
          const state = descriptor(material);
          const textures = state?.layers.map(layer => layers.get(layerKey(layer))?.map);
          return textures?.every(texture => texture) ? variant(material, state, textures, !!raw) : material;
        });
        if (replaced.every((material, i) => material === materials[i])) return;
        const applied = Array.isArray(original) ? replaced : replaced[0];
        assignments.push({ object, original, applied });
        object.material = applied;
      });
    },
    update(elapsedSeconds) {
      if (disposed || !isCurrent() || !Number.isFinite(elapsedSeconds) || elapsedSeconds < 0) return;
      // Source time is an unsigned millisecond clock; keep the conversion in
      // its original signed-integer wrap range even after an extreme tab stall.
      seconds = elapsedSeconds % 4294967.296;
      for (const pair of variants.values()) for (const material of pair.values()) {
        material.uniforms.wiiUOffset.value = wrappedOffset(seconds, -1);
      }
    },
    dispose() {
      if (disposed) return;
      disposed = true;
      for (const { object, original, applied } of assignments) if (object.material === applied) object.material = original;
      for (const pair of variants.values()) for (const material of pair.values()) material.dispose();
      for (const texture of maps) texture.dispose();
      mipHandle?.dispose();
      assignments.length = 0;
      variants.clear(); maps.clear(); layers.clear(); sources.clear();
    }
  };

  function variant(original, state, textures, raw) {
    let pair = variants.get(original);
    if (!pair) variants.set(original, pair = new Map());
    if (!pair.has(raw)) {
      const material = new THREE.ShaderMaterial({
        name: original.name, vertexShader, fragmentShader, vertexColors: true,
        defines: raw ? { WII_RAW_COLOR: 1 } : {},
        uniforms: {
          wiiLayer0: { value: textures[0] }, wiiLayer1: { value: textures[1] },
          wiiLayer2: { value: textures[2] }, wiiLayer3: { value: textures[3] },
          wiiLodBias: { value: new THREE.Vector4(...state.layers.map(layer => layer.lodBias)) },
          wiiUOffset: { value: wrappedOffset(seconds, state.uVelocity) }
        },
        side: THREE.BackSide, depthTest: true, depthWrite: true, depthFunc: THREE.LessEqualDepth,
        transparent: true, blending: THREE.CustomBlending,
        blendEquation: THREE.AddEquation, blendSrc: THREE.SrcAlphaFactor, blendDst: THREE.OneFactor,
        blendEquationAlpha: THREE.AddEquation, blendSrcAlpha: THREE.ZeroFactor, blendDstAlpha: THREE.OneFactor,
        toneMapped: false, wireframe: original.wireframe
      });
      // Integer TEV stages are retained; GL filtering, interpolation, target
      // color space and scene submission order are not a GX framebuffer replay.
      material.userData = { ...original.userData, neversoftWiiFourLayerProjection: 'byte_tev_webgl_lod' };
      pair.set(raw, material);
    }
    return pair.get(raw);
  }

  try {
    if (!isCurrent()) return handle;
    gltf.scene.traverse(object => {
      if (!object.isMesh) return;
      for (const material of Array.isArray(object.material) ? object.material : [object.material]) {
        const state = descriptor(material);
        if (state) for (const layer of state.layers) layers.set(layerKey(layer), { layer });
      }
    });
    for (const index of new Set(Array.from(layers.values(), entry => entry.layer.texture))) {
      if (!isCurrent()) { handle.dispose(); return handle; }
      try {
        if (index >= (gltf.parser.json.textures?.length ?? 0)) throw new Error('unknown glTF texture index');
        const texture = await gltf.parser.getDependency('texture', index);
        if (!texture?.isTexture || !texture.image || texture.flipY !== false) throw new Error('unavailable glTF texture');
        sources.set(index, texture);
      } catch (error) {
        if (isCurrent()) warn('Wii four-layer texture ' + index + ': ' + error.message);
      }
    }
    if (!isCurrent()) { handle.dispose(); return handle; }
    // Adapt only private materials to the shared bounded authored-image loader.
    // It owns their clones/bitmaps; it never modifies a GLTFLoader material.
    const proxies = [];
    for (const entry of layers.values()) {
      const source = sources.get(entry.layer.texture);
      if (!source || entry.layer.mipChain == null) continue;
      entry.proxy = { map: source, userData: {
        neversoftWiiCoverageMipChain: entry.layer.mipChain,
        neversoftWiiGxCoverage: { kind: 'wii_gx_coverage', maxMip: entry.layer.maxMip }
      } };
      proxies.push(entry.proxy);
    }
    if (proxies.length) {
      const root = { traverse(visitor) { for (const material of proxies) visitor({ material }); } };
      mipHandle = await prepareWiiCoverageMips(root, gltf.scene.userData?.neversoftWiiCoverageMipChains, options);
    }
    if (!isCurrent()) { handle.dispose(); return handle; }
    for (const entry of layers.values()) {
      const source = sources.get(entry.layer.texture);
      if (!source) continue;
      let texture;
      if (entry.proxy) {
        if (entry.proxy.map === source) continue; // Promised authored chain failed: keep the portable material.
        texture = entry.proxy.map;
      } else {
        texture = new THREE.Texture(source.image);
        maps.add(texture);
      }
      texture.colorSpace = THREE.NoColorSpace;
      texture.flipY = false;
      texture.premultiplyAlpha = false;
      texture.wrapS = texture.wrapT = entry.layer.clamp ? THREE.ClampToEdgeWrapping : THREE.RepeatWrapping;
      texture.magFilter = THREE.LinearFilter;
      texture.minFilter = entry.layer.maxMip > 0 ? THREE.LinearMipmapNearestFilter : THREE.LinearFilter;
      texture.generateMipmaps = false;
      texture.needsUpdate = true;
      entry.map = texture;
    }
    return handle;
  } catch (error) {
    handle.dispose();
    if (isCurrent()) warn('Wii four-layer fallback: ' + error.message + '; retaining portable glTF material.');
    return handle;
  }
}
