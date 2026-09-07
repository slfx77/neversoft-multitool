import * as THREE from './three/three.module.min.js';

const PROJECTION_KEY = 'neversoftPspGeAlphaTestProjection';
const ARITHMETIC_KEY = 'neversoftPspGeNativeAlphaArithmetic';
const PROJECTION = 'gequal_float_before_blend';
const owners = new WeakMap();
const word24 = value => Number.isInteger(value) && value >= 0 && value <= 0xffffff;

function restoreProperty(target, key, previous, applied) {
  if (target[key] !== applied) return; // A later owner changed this field.
  if (previous) Object.defineProperty(target, key, previous);
  else delete target[key];
}

/**
 * Project the supported GEQUAL/full-mask test into Three's floating alpha path.
 * Install after final material clone-swaps and generic cutout stabilization.
 * This neither emulates GE byte arithmetic nor changes portable glTF metadata.
 * Repeated calls do not acquire or undo another handle's existing installation.
 */
export function applyPspGeAlphaTests(root, { warn = message => console.warn(message) } = {}) {
  const changes = [];
  let disposed = false;
  const fallback = message => warn('PSP alpha-test fallback: ' + message + '; retaining portable material.');
  const restore = change => {
    const { material, userData, cutoff, originalAlphaTest, projection, arithmetic } = change;
    if (owners.get(material) === change) owners.delete(material);
    try {
      if (material.alphaTest === cutoff) material.alphaTest = originalAlphaTest;
    } catch (error) { fallback('alpha-test restoration failed (' + error.message + ')'); }
    // Do not write into a replacement userData object installed by another owner.
    if (material.userData !== userData) return;
    for (const [key, previous, applied] of [[PROJECTION_KEY, projection, PROJECTION], [ARITHMETIC_KEY, arithmetic, false]]) {
      try { restoreProperty(userData, key, previous, applied); }
      catch (error) { fallback('projection metadata restoration failed (' + error.message + ')'); }
    }
  };
  const handle = {
    appliedCount: 0,
    dispose() {
      if (disposed) return;
      disposed = true;
      for (const change of changes) restore(change);
      changes.length = 0;
    }
  };
  const materials = new Set();
  root.traverse(object => {
    for (const material of Array.isArray(object.material) ? object.material : [object.material]) {
      if (material) materials.add(material);
    }
  });
  for (const material of materials) {
    const native = material.userData?.neversoftPspGeMaterial;
    if (!native || typeof native !== 'object' || Array.isArray(native) || native.kind !== 'psp_ge_material') continue;
    if (native.alphaTestEnable !== 1 || native.alphaBlendEnable !== 1) continue;
    if (!word24(native.alphaTest) || !word24(native.blend)) {
      fallback('malformed enabled GE alpha/blend register');
      continue;
    }
    // Bits 3..7 are not part of the comparison selector. Match the existing C#
    // and Blender consumers and the three fields read by PPSSPP's GPUState:
    // https://github.com/hrydgard/ppsspp/blob/master/GPU/GPUState.h
    if (native.blend !== 0x32 || (native.alphaTest & 7) !== 7 || ((native.alphaTest >>> 16) & 255) !== 255) continue;
    const cutoff = ((native.alphaTest >>> 8) & 255) / 255;
    const prior = owners.get(material);
    if (prior) {
      if (material.alphaTest !== prior.cutoff || material.userData !== prior.userData
        || material.userData[PROJECTION_KEY] !== PROJECTION || material.userData[ARITHMETIC_KEY] !== false)
        fallback('an existing projection was changed by another owner');
      continue;
    }
    // Generic ShaderMaterial/RawShaderMaterial do not automatically include
    // alphatest_fragment. Restrict this to the actual GLTFLoader material paths.
    const supportedShader = material instanceof THREE.Material
      && (material.isMeshBasicMaterial === true || material.isMeshStandardMaterial === true || material.isMeshPhysicalMaterial === true)
      && material.isShaderMaterial !== true;
    if (!supportedShader || material.transparent !== true || material.blending !== THREE.NormalBlending
      || material.alphaTest !== 0 || material.alphaToCoverage !== false || material.alphaHash !== false
      || material.premultipliedAlpha !== false || !Number.isFinite(material.opacity) || material.opacity < 0 || material.opacity > 1) {
      fallback('supported GE test has incompatible portable shader/alpha/blend state');
      continue;
    }
    const userData = material.userData;
    const change = { material, userData, cutoff, originalAlphaTest: material.alphaTest,
      projection: Object.getOwnPropertyDescriptor(userData, PROJECTION_KEY),
      arithmetic: Object.getOwnPropertyDescriptor(userData, ARITHMETIC_KEY) };
    try {
      userData[PROJECTION_KEY] = PROJECTION;
      userData[ARITHMETIC_KEY] = false;
      // Bundled Three's alphaTest setter recompiles when crossing zero. Its
      // non-alpha-to-coverage shader discards diffuseColor.a < alphaTest after
      // material/map/vertex multiplication, and preserves passing fractional
      // alpha for blending. Ref=0 is a valid, explicitly counted inert test.
      material.alphaTest = cutoff;
      owners.set(material, change);
      changes.push(change);
      handle.appliedCount++;
    } catch (error) {
      restore(change);
      fallback('projection installation failed (' + error.message + ')');
    }
  }
  return handle;
}
