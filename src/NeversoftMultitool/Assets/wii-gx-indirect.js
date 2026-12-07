import * as THREE from './three/three.module.min.js';
import { readWiiIndirectLight, wiiLightMatrix, wiiLookupPixels } from './wii-gx-indirect-light.js';
import { wiiIndirectVertexShader, wiiIndirectFragmentShader } from './wii-gx-indirect-shader.js';
import { prepareWiiIndirectTextures } from './wii-gx-indirect-textures.js';

const identity = new THREE.Matrix4();
const lookupSize = 64;
const emptyHandle = Object.freeze({ apply() {}, update() {}, dispose() {} });

function admitsGeometry(geometry, baseTexture) {
  const count = geometry.getAttribute('position')?.count;
  if (!count || geometry.morphAttributes.position?.length) return false;
  const uv = geometry.getAttribute('uv');
  const color = geometry.getAttribute('_psx_color_0');
  const basis = ['_wii_gx_normal', '_wii_gx_tangent', '_wii_gx_binormal']
    .map(name => geometry.getAttribute(name));
  if (uv?.itemSize !== 2 || uv.count !== count || color?.itemSize !== 4 || color.count !== count ||
      basis.some(attribute => attribute?.itemSize !== 3 || attribute.count !== count)) return false;

  const maxS = 0x1000000 / baseTexture.image.width;
  const maxT = 0x1000000 / baseTexture.image.height;
  const range = (value, min, max) => value >= min && value <= max;
  for (let i = 0; i < count; i++) {
    if (!(Math.abs(uv.getX(i)) < maxS && Math.abs(1 - uv.getY(i)) < maxT) ||
        !range(color.getX(i), 0, 255 / 128) || !range(color.getY(i), 0, 255 / 128) ||
        !range(color.getZ(i), 0, 255 / 128) || !range(color.getW(i), 0, 1)) return false;
    for (const attribute of basis) {
      if (!range(attribute.getX(i), -2, 2) || !range(attribute.getY(i), -2, 2) ||
          !range(attribute.getZ(i), -2, 2)) return false;
    }
  }
  return true;
}

/** Installs the six-stage GX material only for original rigid course draws. */
export async function prepareWiiGxIndirect(gltf, options = {}) {
  const isCurrent = options.isCurrent ?? (() => true);
  const light = readWiiIndirectLight(gltf.scene.userData);
  if (!light || gltf.animations?.length || !isCurrent()) return emptyHandle;

  const textures = await prepareWiiIndirectTextures(gltf, options);
  if (!isCurrent()) {
    textures.dispose();
    return emptyHandle;
  }

  let lookup = null;
  const toLightSpace = new THREE.Matrix3().fromArray(wiiLightMatrix(light));
  const direction = new THREE.Vector3();
  const previous = new THREE.Vector3();
  let populated = false, disposed = false;
  const variants = new Map();
  const assignments = [];

  function createMaterial(original, input) {
    if (!lookup) {
      lookup = new THREE.DataTexture(new Uint8Array(lookupSize * lookupSize * 4), lookupSize, lookupSize);
      lookup.colorSpace = THREE.NoColorSpace;
      lookup.flipY = false;
      lookup.premultiplyAlpha = false;
    }
    const material = new THREE.ShaderMaterial({
      name: original.name, glslVersion: THREE.GLSL3,
      vertexShader: wiiIndirectVertexShader, fragmentShader: wiiIndirectFragmentShader,
      uniforms: {
        wiiBase: { value: input.base },
        wiiAuxiliary: { value: input.auxiliary },
        wiiLookup: { value: lookup },
        wiiToLightSpace: { value: toLightSpace },
        wiiIndirectScale: { value: new THREE.Vector2(input.scaleS, input.scaleT) },
        wiiMatrixShift: { value: 17 - input.matrixScale },
        wiiBaseMaxMip: { value: input.baseMaxMip },
        wiiAuxMaxMip: { value: input.auxiliaryMaxMip }
      },
      side: THREE.BackSide, depthTest: true, depthWrite: true, depthFunc: THREE.LessEqualDepth,
      transparent: false, blending: THREE.CustomBlending,
      blendEquation: THREE.AddEquation, blendSrc: THREE.OneFactor, blendDst: THREE.ZeroFactor,
      blendEquationAlpha: THREE.AddEquation, blendSrcAlpha: THREE.ZeroFactor, blendDstAlpha: THREE.OneFactor,
      toneMapped: false, wireframe: original.wireframe
    });
    material.userData = { ...original.userData, neversoftWiiIndirectProjection: 'startup_light_gx_webgl' };
    return material;
  }

  return {
    apply(root) {
      if (!root || disposed || !isCurrent()) return;
      root.updateWorldMatrix(true, true);
      root.traverse(object => {
        if (!object.isMesh || object.isSkinnedMesh || object.isInstancedMesh ||
            !object.geometry || !object.matrixWorld.equals(identity)) return;
        const original = object.material;
        const materials = Array.isArray(original) ? original : [original];
        const replaced = materials.map(material => {
          const input = textures.get(material);
          if (!input || !admitsGeometry(object.geometry, input.base)) return material;
          if (!variants.has(material)) variants.set(material, createMaterial(material, input));
          return variants.get(material);
        });
        if (replaced.every((material, i) => material === materials[i])) return;
        const applied = Array.isArray(original) ? replaced : replaced[0];
        assignments.push({ object, original, applied });
        object.material = applied;
      });
    },
    update(camera) {
      if (!lookup || disposed || !isCurrent()) return;
      camera.getWorldDirection(direction).applyMatrix3(toLightSpace);
      // The game rebuilds the lookup when any component changes by more than 0.01.
      if (populated && Math.abs(direction.x - previous.x) <= 0.01 &&
          Math.abs(direction.y - previous.y) <= 0.01 && Math.abs(direction.z - previous.z) <= 0.01) return;
      lookup.image.data.set(wiiLookupPixels(light, direction));
      lookup.needsUpdate = true;
      previous.copy(direction);
      populated = true;
    },
    dispose() {
      if (disposed) return;
      disposed = true;
      for (const { object, original, applied } of assignments) {
        if (object.material === applied) object.material = original;
      }
      for (const material of variants.values()) material.dispose();
      lookup?.dispose();
      textures.dispose();
      assignments.length = 0;
      variants.clear();
    }
  };
}
