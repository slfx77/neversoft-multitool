import * as THREE from './three/three.module.min.js';

// The MP08 program blends two texture stages inside one opaque draw.
// Evaluate in encoded texture space. Each original stage clamps separately.
const vertexShader = `
#include <common>
#include <logdepthbuf_pars_vertex>
#ifndef USE_UV1
attribute vec2 uv1;
#endif
#ifdef WII_RAW_COLOR
attribute vec4 _psx_color_0;
#endif
varying vec2 vWiiBaseUv;
varying vec2 vWiiOverlayUv;
varying vec4 vWiiColor;
void main() {
  vWiiBaseUv = uv;
  vWiiOverlayUv = uv1;
  #ifdef WII_RAW_COLOR
    vWiiColor = _psx_color_0;
  #else
    vWiiColor = color;
  #endif
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
  #include <logdepthbuf_vertex>
}`;

const fragmentShader = `
#include <logdepthbuf_pars_fragment>
uniform sampler2D wiiBase;
uniform sampler2D wiiOverlay;
varying vec2 vWiiBaseUv;
varying vec2 vWiiOverlayUv;
varying vec4 vWiiColor;
void main() {
  #include <logdepthbuf_fragment>
  vec3 base = texture2D(wiiBase, vWiiBaseUv).rgb;
  vec4 overlay = texture2D(wiiOverlay, vWiiOverlayUv);
  // The model stores vertex RGB as byte/128, while GX reads byte/255.
  vec3 lit = clamp(vWiiColor.rgb * (256.0 / 255.0), 0.0, 1.0);
  vec3 lower = clamp(2.0 * base * lit, 0.0, 1.0);
  vec3 upper = clamp(2.0 * overlay.rgb * lit, 0.0, 1.0);
  vec3 encoded = mix(lower, upper, overlay.a * vWiiColor.a);
  gl_FragColor = sRGBTransferEOTF(vec4(encoded, 1.0));
  #include <colorspace_fragment>
}`;

function descriptor(material) {
  const state = material?.userData?.neversoftWiiGxOverlay;
  return state?.kind === 'wii_gx_overlay' && state.depthWrite === true &&
    state.cullFront === true && Number.isInteger(state.overlayTexture) && state.overlayTexture >= 0 &&
    material.transparent === false && material.map?.isTexture && material.map.flipY === false ? state : null;
}

// The loader owns the source image. A private Texture and Source keep the
// upload interpretation and sampler independent of every ordinary glTF map.
function encodedMap(source) {
  const texture = new THREE.Texture(source.image);
  texture.colorSpace = THREE.NoColorSpace;
  texture.flipY = false;
  texture.premultiplyAlpha = false;
  texture.wrapS = texture.wrapT = THREE.RepeatWrapping;
  texture.magFilter = texture.minFilter = THREE.LinearFilter;
  texture.generateMipmaps = false;
  texture.needsUpdate = true;
  return texture;
}

export async function prepareWiiGxOverlays(gltf, { isCurrent, warn }) {
  const parser = gltf.parser;
  const indices = new Set();
  gltf.scene.traverse(object => {
    if (!object.isMesh) return;
    for (const material of Array.isArray(object.material) ? object.material : [object.material]) {
      const state = descriptor(material);
      if (state) indices.add(state.overlayTexture);
    }
  });
  const overlays = new Map();
  for (const index of indices) {
    if (!isCurrent()) break;
    try {
      if (index >= (parser.json.textures?.length ?? 0)) throw new Error('unknown glTF texture index');
      const source = await parser.getDependency('texture', index);
      if (!source?.isTexture || !source.image || source.flipY !== false) throw new Error('unavailable glTF texture');
      overlays.set(index, source);
    } catch (error) {
      if (isCurrent()) warn('Wii overlay texture ' + index + ': ' + error.message);
    }
  }

  const maps = new Map();
  const variants = new Map();
  const assignments = [];
  let disposed = false;
  function mapFor(texture) {
    if (!maps.has(texture)) maps.set(texture, encodedMap(texture));
    return maps.get(texture);
  }
  function variant(original, overlay, raw) {
    let pair = variants.get(original);
    if (!pair) variants.set(original, pair = new Map());
    if (!pair.has(raw)) {
      const material = new THREE.ShaderMaterial({
        name: original.name, vertexShader, fragmentShader, vertexColors: true,
        defines: raw ? { WII_RAW_COLOR: 1 } : {},
        uniforms: { wiiBase: { value: mapFor(original.map) }, wiiOverlay: { value: mapFor(overlay) } },
        side: THREE.BackSide, depthTest: true, depthWrite: true, blending: THREE.NoBlending,
        toneMapped: false, wireframe: original.wireframe
      });
      material.userData = { ...original.userData, neversoftWiiOverlayProjection: 'float_tev_lod0' };
      pair.set(raw, material);
    }
    return pair.get(raw);
  }
  return {
    apply(root) {
      if (!root || !isCurrent() || disposed || !overlays.size) return;
      root.traverse(object => {
        if (!object.isMesh || object.isSkinnedMesh || object.isInstancedMesh ||
            object.geometry.morphAttributes.position?.length) return;
        const original = object.material;
        const source = Array.isArray(original) ? original : [original];
        if (!source.some(material => descriptor(material))) return;
        const geometry = object.geometry;
        const count = geometry.getAttribute('position')?.count;
        const uv = geometry.getAttribute('uv'), uv1 = geometry.getAttribute('uv1');
        const color = geometry.getAttribute('color'), raw = geometry.getAttribute('_psx_color_0');
        if (!count || uv?.itemSize !== 2 || uv1?.itemSize !== 2 || color?.itemSize !== 4 ||
            uv.count !== count || uv1.count !== count || color.count !== count ||
            (raw && (raw.itemSize !== 4 || raw.count !== count))) return;
        const replaced = source.map(material => {
          const state = descriptor(material);
          const overlay = state && overlays.get(state.overlayTexture);
          return overlay && material.map.image ? variant(material, overlay, !!raw) : material;
        });
        if (replaced.every((material, i) => material === source[i])) return;
        const applied = Array.isArray(original) ? replaced : replaced[0];
        assignments.push({ object, original, applied });
        object.material = applied;
      });
    },
    dispose() {
      if (disposed) return;
      disposed = true;
      for (const { object, original, applied } of assignments) {
        if (object.material === applied) object.material = original;
      }
      for (const pair of variants.values()) for (const material of pair.values()) material.dispose();
      for (const texture of maps.values()) texture.dispose();
      assignments.length = 0;
      variants.clear();
      maps.clear();
      overlays.clear();
    }
  };
}
