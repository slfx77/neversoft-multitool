import * as THREE from './three/three.module.min.js';

const owners = new WeakMap();
const word24 = value => Number.isInteger(value) && value >= 0 && value <= 0xffffff;
const FIELD_NAMES = ['blending', 'transparent', 'blendSrc', 'blendDst', 'blendEquation',
  'blendSrcAlpha', 'blendDstAlpha', 'blendEquationAlpha', 'forceSinglePass', 'alphaTest'];
const METADATA = {
  neversoftPspGeBlendProjection: 'webgl_rgb_equation',
  neversoftPspGeNativeBlendArithmetic: false,
  neversoftPspGeBlendAlphaPolicy: 'preserve_destination_not_stencil',
  neversoftPspGeDepthPolicy: 'portable_unchanged',
  neversoftPspGeDrawOrder: 'single_pass_portable_object_sort',
  neversoftPspGeNativeAlphaArithmetic: false
};

function requireValue(condition, message) {
  if (!condition) throw new Error(message);
}

function profile(native) {
  requireValue(word24(native.blend), 'invalid 24-bit blend register');
  let source, destination, equation = THREE.AddEquation, fixed = null;
  switch (native.blend) {
    case 0xaa:
      requireValue(word24(native.blendFixA) && word24(native.blendFixB), 'missing/invalid active fixed A/B');
      source = THREE.ConstantColorFactor;
      fixed = native.blendFixA;
      if (native.blendFixB === (0xffffff ^ native.blendFixA)) destination = THREE.OneMinusConstantColorFactor;
      else {
        requireValue(native.blendFixB === 0xffffff, 'unsupported pair of fixed RGB coefficients');
        destination = THREE.OneFactor;
      }
      break;
    case 0xa2:
    case 0x2a2:
      requireValue(native.blendFixB === 0xffffff, 'active fixed B is not explicit ONE');
      source = THREE.SrcAlphaFactor;
      destination = THREE.OneFactor;
      if (native.blend === 0x2a2) equation = THREE.ReverseSubtractEquation;
      break;
    case 0x2aa:
      requireValue(word24(native.blendFixA) && native.blendFixB === 0xffffff, 'missing/invalid active fixed A or non-ONE B');
      source = THREE.ConstantColorFactor;
      destination = THREE.OneFactor;
      equation = THREE.ReverseSubtractEquation;
      fixed = native.blendFixA;
      break;
    case 0x2a:
      requireValue(native.blendFixA === 0, 'active fixed A is not explicit ZERO');
      source = THREE.ZeroFactor;
      destination = THREE.SrcAlphaFactor;
      break;
    default:
      throw new Error('unsupported GE blend profile');
  }
  let cutoff = 0, tested = false;
  if (native.alphaTestEnable === 1) {
    requireValue(word24(native.alphaTest) && (native.alphaTest & 7) === 7
      && ((native.alphaTest >>> 16) & 255) === 255, 'unsupported/invalid enabled GE alpha test');
    cutoff = ((native.alphaTest >>> 8) & 255) / 255;
    tested = true;
  } else requireValue(native.alphaTestEnable === 0, 'GE alpha-test enable state is unspecified/unsupported');
  return { source, destination, equation, fixed, cutoff, tested };
}

function sameColor(change) {
  return !change.appliedColor || change.material.blendColor === change.appliedColor
    && change.appliedColor.r === change.coefficients[0] && change.appliedColor.g === change.coefficients[1]
    && change.appliedColor.b === change.coefficients[2];
}

/**
 * Five source-proven DF profiles projected as continuous RGB blend equations.
 * The GE's integer arithmetic, runtime framebuffer/stencil/depth state, and
 * whole-model submission order are NOT reconstructed. Install on final material
 * instances, after clone/cutout passes and before the standard DF=32 alpha helper.
 */
export function applyPspGeBlending(root, { warn = message => console.warn(message) } = {}) {
  const changes = [];
  let disposed = false;
  const fallback = message => warn('PSP RGB-blend fallback: ' + message + '; retaining portable material.');
  const restore = change => {
    const { material, fields, userData, metadata, descriptors } = change;
    if (owners.get(material) === change) owners.delete(material);
    let needsUpdate = false;
    for (const { name, original, applied } of fields) {
      try {
        if (material[name] === applied && original !== applied) {
          material[name] = original;
          needsUpdate = true;
        }
      } catch (error) { fallback('material restoration failed (' + error.message + ')'); }
    }
    try {
      if (change.appliedColor && sameColor(change)) material.blendColor = change.originalColor;
    } catch (error) { fallback('blend coefficient restoration failed (' + error.message + ')'); }
    if (material.userData === userData) for (const [key, applied] of Object.entries(metadata)) {
      try {
        if (userData[key] !== applied) continue;
        if (descriptors[key]) Object.defineProperty(userData, key, descriptors[key]);
        else delete userData[key];
      } catch (error) { fallback('projection metadata restoration failed (' + error.message + ')'); }
    }
    try { if (needsUpdate) material.needsUpdate = true; }
    catch (error) { fallback('material update notification failed (' + error.message + ')'); }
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
    for (const material of Array.isArray(object.material) ? object.material : [object.material]) if (material) materials.add(material);
  });
  for (const material of materials) {
    const native = material.userData?.neversoftPspGeMaterial;
    if (!native || typeof native !== 'object' || Array.isArray(native) || native.kind !== 'psp_ge_material'
      || native.alphaBlendEnable !== 1 || native.blend === 0x32) continue;
    const prior = owners.get(material);
    if (prior) {
      if (material.userData !== prior.userData || !sameColor(prior)
        || prior.fields.some(field => material[field.name] !== field.applied)
        || Object.entries(prior.metadata).some(([key, value]) => material.userData[key] !== value))
        fallback('an existing projection was changed by another owner');
      continue;
    }
    let selected;
    try { selected = profile(native); }
    catch (error) { fallback(error.message); continue; }
    const supportedShader = material instanceof THREE.Material
      && (material.isMeshBasicMaterial === true || material.isMeshStandardMaterial === true || material.isMeshPhysicalMaterial === true)
      && material.isShaderMaterial !== true;
    if (!supportedShader || material.transparent !== false || material.blending !== THREE.NormalBlending
      || material.alphaTest !== 0 || material.alphaToCoverage !== false || material.alphaHash !== false
      || material.premultipliedAlpha !== false || !Number.isFinite(material.opacity) || material.opacity < 0 || material.opacity > 1
      // Physical transmission changes fragment alpha after alphatest and uses
      // a separate transmissive render pass, outside this RGB projection.
      || (material.isMeshPhysicalMaterial === true && material.transmission !== 0)
      || !(material.blendColor instanceof THREE.Color)) {
      fallback('supported GE blend has incompatible portable shader/alpha/blend state');
      continue;
    }
    const values = {
      blending: THREE.CustomBlending, transparent: true,
      blendSrc: selected.source, blendDst: selected.destination, blendEquation: selected.equation,
      // Source alpha is a blend factor, not the PSP framebuffer's stencil value.
      // Preserve the viewer destination alpha without claiming stencil support.
      blendSrcAlpha: THREE.ZeroFactor, blendDstAlpha: THREE.OneFactor, blendEquationAlpha: THREE.AddEquation,
      // GE emits one PRIM stream. Avoid Three's back/front partition of a
      // transparent DoubleSide draw; global portable object sorting remains.
      forceSinglePass: true, alphaTest: selected.cutoff
    };
    const userData = material.userData;
    const metadata = { ...METADATA,
      neversoftPspGeAlphaTestProjection: selected.tested ? 'gequal_float_before_blend' : 'none' };
    const coefficients = selected.fixed === null ? null
      : [(selected.fixed & 255) / 255, ((selected.fixed >>> 8) & 255) / 255, ((selected.fixed >>> 16) & 255) / 255];
    const change = { material, userData, metadata,
      fields: FIELD_NAMES.map(name => ({ name, original: material[name], applied: values[name] })),
      descriptors: Object.fromEntries(Object.keys(metadata).map(key => [key, Object.getOwnPropertyDescriptor(userData, key)])),
      originalColor: material.blendColor, coefficients,
      appliedColor: coefficients ? new THREE.Color().setRGB(...coefficients, THREE.LinearSRGBColorSpace) : null };
    try {
      for (const [key, value] of Object.entries(metadata)) userData[key] = value;
      for (const { name, applied } of change.fields) material[name] = applied;
      // E0/E1 are low-byte R, then G/B. These are numeric coefficients, not an
      // sRGB colour: neither hexadecimal colour parsing nor gamma conversion.
      // Own the replacement object: a shared or partially locked source Color
      // must never be mutated, including during a failed installation.
      if (change.appliedColor) material.blendColor = change.appliedColor;
      material.needsUpdate = true;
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
