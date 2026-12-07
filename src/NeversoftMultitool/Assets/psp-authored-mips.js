import * as THREE from './three/three.module.min.js';

// The GPU samples the authored images using WebGL LOD. The portable glTF map is the fallback.
const MAX_CHAINS = 4096;
const PSP = { label: 'PSP', materialKey: 'neversoftPspGeMipChain', maxLevels: 8, maxDimension: 512, maxPngBytes: 2 * 1024 * 1024 };
const WII = { label: 'Wii', materialKey: 'neversoftWiiCoverageMipChain', maxLevels: 11, maxDimension: 1024, maxPngBytes: 8 * 1024 * 1024 };
const MAX_TOTAL_BYTES = 128 * 1024 * 1024;
const MAX_TOTAL_PIXELS = 32 * 1024 * 1024;
// Avoid nested repetition: a valid noisy 512px PNG can exceed 1M characters.
const BASE64 = /^[A-Za-z0-9+/]*={0,2}$/;
const SIGNATURE = [137, 80, 78, 71, 13, 10, 26, 10];
const CRC_TABLE = Uint32Array.from({ length: 256 }, (_, n) => {
  for (let bit = 0; bit < 8; bit++) n = (n & 1) ? (0xedb88320 ^ (n >>> 1)) : (n >>> 1);
  return n >>> 0;
});

function requireFor(profile) {
  return (condition, message) => {
    if (!condition) throw new Error('Invalid ' + profile.label + ' authored mip chains: ' + message);
  };
}

function dimension(value, maximum) {
  return Number.isInteger(value) && value > 0 && value <= maximum && (value & (value - 1)) === 0;
}

function crc32(bytes, first, end) {
  let crc = 0xffffffff;
  for (let i = first; i < end; i++) crc = CRC_TABLE[(crc ^ bytes[i]) & 255] ^ (crc >>> 8);
  return (crc ^ 0xffffffff) >>> 0;
}

function pngBytes(value, width, height, budget, maxPngBytes, requireValue) {
  requireValue(typeof value === 'string' && value.length > 0
    && value.length % 4 === 0 && value.length <= Math.ceil(maxPngBytes / 3) * 4
    && BASE64.test(value), 'PNG base64 encoding/size');
  const binary = atob(value);
  requireValue(binary.length <= maxPngBytes && btoa(binary) === value, 'PNG canonical base64/size');
  budget.bytes += binary.length;
  requireValue(budget.bytes <= MAX_TOTAL_BYTES, 'total PNG byte budget');
  const bytes = Uint8Array.from(binary, character => character.charCodeAt(0));
  requireValue(bytes.length >= 57 && SIGNATURE.every((byte, i) => bytes[i] === byte), 'PNG signature/length');
  const view = new DataView(bytes.buffer);
  let offset = 8, chunks = 0, idat = false, idatEnded = false, palette = false, colorType = -1;
  while (offset < bytes.length) {
    requireValue(++chunks <= 256 && offset + 12 <= bytes.length, 'PNG chunk count/header');
    const length = view.getUint32(offset);
    requireValue(length <= bytes.length - offset - 12, 'PNG chunk length');
    const type = String.fromCharCode(...bytes.subarray(offset + 4, offset + 8));
    requireValue(/^[A-Za-z]{4}$/.test(type) && type[2] === type[2].toUpperCase(), 'PNG chunk type');
    const end = offset + 8 + length;
    requireValue(crc32(bytes, offset + 4, end) === view.getUint32(end), 'PNG chunk CRC');
    if (chunks === 1) {
      requireValue(type === 'IHDR' && length === 13, 'PNG first IHDR');
      requireValue(view.getUint32(offset + 8) === width && view.getUint32(offset + 12) === height, 'PNG dimensions');
      const depth = bytes[offset + 16];
      colorType = bytes[offset + 17];
      const depths = { 0: [1, 2, 4, 8, 16], 2: [8, 16], 3: [1, 2, 4, 8], 4: [8, 16], 6: [8, 16] };
      requireValue(depths[colorType]?.includes(depth) && bytes[offset + 18] === 0
        && bytes[offset + 19] === 0 && bytes[offset + 20] <= 1, 'PNG IHDR format');
    } else {
      requireValue(type !== 'IHDR' && !['acTL', 'fcTL', 'fdAT'].includes(type), 'duplicate IHDR/animated PNG');
      if (type === 'PLTE') {
        requireValue(!palette && !idat && length > 0 && length <= 768 && length % 3 === 0
          && colorType !== 0 && colorType !== 4, 'PNG palette');
        palette = true;
      } else if (type === 'IDAT') {
        requireValue(!idatEnded && (colorType !== 3 || palette), 'PNG IDAT ordering/palette');
        idat = true;
      } else if (type === 'IEND') {
        requireValue(idat && length === 0 && end + 4 === bytes.length, 'PNG IEND/trailing data');
        return bytes;
      } else {
        requireValue(type[0] === type[0].toLowerCase(), 'unsupported critical PNG chunk');
        if (idat) idatEnded = true;
      }
    }
    offset = end + 4;
  }
  requireValue(false, 'missing PNG IEND');
}

/** Copy and validate untrusted payloads before any decoder or scene mutation. */
export function validatePspAuthoredMips(value, onInvalidChain) {
  return validateAuthoredMips(value, onInvalidChain, PSP);
}

function validateAuthoredMips(value, onInvalidChain, profile) {
  const requireValue = requireFor(profile);
  const isObject = item => item !== null && typeof item === 'object' && !Array.isArray(item);
  requireValue(isObject(value), 'descriptor');
  requireValue(value.version === 1, 'version');
  requireValue(Array.isArray(value.chains) && value.chains.length <= MAX_CHAINS, 'chain count');
  const result = new Map();
  const seen = new Set();
  const budget = { bytes: 0, pixels: 0 };
  for (const chain of value.chains) {
    try {
      requireValue(isObject(chain), 'chain');
      requireValue(Number.isInteger(chain.id) && chain.id >= 0 && chain.id <= 0x7fffffff, 'chain id');
      requireValue(!seen.has(chain.id), 'duplicate chain id');
      seen.add(chain.id);
      requireValue(Array.isArray(chain.levels) && chain.levels.length > 0 && chain.levels.length <= profile.maxLevels, 'level count');
      let previous = null;
      const levels = chain.levels.map(level => {
        requireValue(isObject(level), 'level');
        requireValue(dimension(level.width, profile.maxDimension) && dimension(level.height, profile.maxDimension), 'level dimensions');
        if (previous) requireValue((previous.width !== 1 || previous.height !== 1)
          && level.width === Math.max(1, previous.width / 2)
          && level.height === Math.max(1, previous.height / 2), 'mip dimension sequence/excess 1x1 levels');
        budget.pixels += level.width * level.height;
        requireValue(budget.pixels <= MAX_TOTAL_PIXELS, 'decoded pixel budget');
        const png = pngBytes(level.png, level.width, level.height, budget, profile.maxPngBytes, requireValue);
        previous = { width: level.width, height: level.height };
        return { ...previous, png };
      });
      result.set(chain.id, levels);
    } catch (error) {
      // Duplicate ids invalidate BOTH candidates, never choose first/last.
      if (chain) result.delete(chain.id);
      if (!onInvalidChain) throw error;
      onInvalidChain(error.message);
    }
  }
  return result;
}

async function decodePng(bytes) {
  return createImageBitmap(new Blob([bytes], { type: 'image/png' }), {
    imageOrientation: 'none', premultiplyAlpha: 'none', colorSpaceConversion: 'none'
  });
}

/**
 * Prepare only explicitly referenced PSP authored maps. The mip resource contract
 * is independent of GE shading metadata, including exact level-container images.
 * The asynchronous decode phase does
 * not touch materials; isCurrent guards the final synchronous installation.
 * decodeImage(bytes, {width,height}) may be supplied by tests. Its returned image
 * is owned by this handle, including when the load is canceled or decode fails.
 */
export async function preparePspAuthoredMips(root, descriptor, options = {}) {
  return prepareAuthoredMips(root, descriptor, options, PSP);
}

export async function prepareWiiCoverageMips(root, descriptor, options = {}) {
  return prepareAuthoredMips(root, descriptor, options, WII);
}

/** Apply automatic LOD bias to the final materials using their authored PSP images. */
export function applyPspAuthoredMipBias(roots, { warn = message => console.warn(message) } = {}) {
  const materials = new Set();
  for (const root of roots) root?.traverse(object => {
    for (const material of Array.isArray(object.material) ? object.material : [object.material]) {
      if (material?.userData?.neversoftPspGeMipBias != null) materials.add(material);
    }
  });
  const changes = [];
  const include = '#include <map_fragment>';
  const sample = 'texture2D( map, vMapUv )';
  const chunk = THREE.ShaderChunk.map_fragment;
  const fallback = message => warn('PSP authored mip bias fallback: ' + message + '.');
  for (const material of materials) {
    const bias = material.userData.neversoftPspGeMipBias;
    if (bias === 0) continue;
    if (typeof bias !== 'number' || !Number.isInteger(bias * 16) || bias < -8 || bias > 127 / 16) {
      fallback('invalid GE bias');
      continue;
    }
    const map = material.map;
    if (!map?.isTexture || map.userData?.neversoftPspGeMipProjection !== 'authored_images_webgl_lod'
        || map.mipmaps.length < 2 || map.minFilter !== THREE.LinearMipmapLinearFilter
        || map.magFilter !== THREE.LinearFilter
        || !(material.isMeshBasicMaterial || material.isMeshStandardMaterial) || !chunk.includes(sample)) {
      fallback('unsupported material or authored mip sampler');
      continue;
    }

    const previousHook = material.onBeforeCompile;
    const previousKey = material.customProgramCacheKey;
    const biasedChunk = chunk.replace(sample, `texture2D( map, vMapUv, ${bias.toFixed(4)} )`);
    let active = true;
    let reportedMissingChunk = false;
    const applies = () => active && material.map === map;
    function compile(shader, renderer) {
      previousHook.call(this, shader, renderer);
      if (!applies()) return;
      if (shader.fragmentShader.includes(include)) {
        shader.fragmentShader = shader.fragmentShader.replace(include, biasedChunk);
      } else if (!reportedMissingChunk) {
        reportedMissingChunk = true;
        fallback('diffuse map shader chunk unavailable');
      }
    }
    function key() {
      const baseline = previousKey === THREE.Material.prototype.customProgramCacheKey
        ? previousHook.toString() : previousKey.call(this);
      return applies() ? `${baseline}|neversoftPspGeMipBias=${bias}` : baseline;
    }
    material.onBeforeCompile = compile;
    material.customProgramCacheKey = key;
    material.needsUpdate = true;
    changes.push(() => {
      active = false;
      if (material.onBeforeCompile === compile) material.onBeforeCompile = previousHook;
      if (material.customProgramCacheKey === key) material.customProgramCacheKey = previousKey;
      material.needsUpdate = true;
    });
  }
  return {
    dispose() {
      for (const restore of changes) restore();
      changes.length = 0;
    }
  };
}

async function prepareAuthoredMips(root, descriptor, options, profile) {
  const requireValue = requireFor(profile);
  const decodeImage = options.decodeImage ?? decodePng;
  const isCurrent = options.isCurrent ?? (() => true);
  const warn = options.warn ?? (message => console.warn(message));
  const changes = [];
  const images = new Set();
  const closed = new Set();
  let disposed = false;
  const closeImage = image => {
    if (image && !closed.has(image)) {
      closed.add(image);
      try { if (typeof image.close === 'function') image.close(); }
      catch (error) { fallback('image cleanup failed (' + error.message + ')'); }
    }
    images.delete(image);
  };
  const handle = {
    appliedCount: 0,
    dispose() {
      if (disposed) return;
      disposed = true;
      for (const { material, original, texture } of changes) {
        // Do not clobber a map installed by a later owner.
        try {
          if (material.map === texture) { material.map = original; material.needsUpdate = true; }
        } catch (error) { fallback('map restoration failed (' + error.message + ')'); }
        try { texture.dispose(); }
        catch (error) { fallback('texture cleanup failed (' + error.message + ')'); }
      }
      changes.length = 0;
      for (const image of images) closeImage(image);
    }
  };
  const fallback = message => warn(profile.label + ' authored mip fallback: ' + message + '; retaining portable glTF map.');
  if (!isCurrent()) return handle;
  const candidates = new Set();
  root.traverse(object => {
    const materials = Array.isArray(object.material) ? object.material : [object.material];
    for (const material of materials) {
      if (material?.map && material.userData?.[profile.materialKey] != null) candidates.add(material);
    }
  });
  if (descriptor === undefined || descriptor === null) {
    if (candidates.size > 0) fallback('referenced chain library is missing');
    return handle;
  }
  let chains;
  try { chains = validateAuthoredMips(descriptor, fallback, profile); }
  catch (error) { fallback(error.message); return handle; }

  const eligible = new Map();
  for (const material of candidates) {
    const id = material.userData[profile.materialKey];
    if (!Number.isInteger(id) || !chains.has(id)) { fallback('missing or invalid chain id'); continue; }
    if (profile === WII) {
      const coverage = material.userData.neversoftWiiGxCoverage;
      if (material.userData[PSP.materialKey] != null || coverage?.kind !== 'wii_gx_coverage' ||
          coverage.maxMip !== chains.get(id).length - 1) {
        fallback('coverage metadata and mip chain disagree');
        continue;
      }
    }
    // GLTFLoader sets flipY=false. ImageBitmap ignores upload-time flipY, so an
    // externally replaced true-flipped map is not silently reinterpreted.
    if (!material.map.isTexture || material.map.flipY !== false) { fallback('unsupported map source/orientation'); continue; }
    eligible.set(material, { id, original: material.map });
  }
  const decoded = new Map();
  for (const id of new Set(Array.from(eligible.values(), value => value.id))) {
    const levels = [];
    try {
      for (const level of chains.get(id)) {
        if (!isCurrent()) { handle.dispose(); return handle; }
        const image = await decodeImage(level.png, { width: level.width, height: level.height });
        if (image) images.add(image);
        levels.push(image);
        if (!isCurrent()) { handle.dispose(); return handle; }
        requireValue(image && image.width === level.width && image.height === level.height, 'decoded PNG dimensions');
      }
      decoded.set(id, levels);
    } catch (error) {
      for (const image of levels) closeImage(image);
      if (!isCurrent()) { handle.dispose(); return handle; }
      fallback('chain ' + id + ' failed (' + error.message + ')');
    }
  }
  if (!isCurrent()) { handle.dispose(); return handle; }
  const usedImages = new Set();
  try {
    for (const [material, { id, original }] of eligible) {
      const levels = decoded.get(id);
      if (!levels || material.map !== original) continue;
      // Own a clone BEFORE copy: cyclic userData or an externally replaced map
      // shape can throw. The transaction then disposes every decoded resource.
      const texture = new THREE.Texture();
      changes.push({ material, original, texture });
      // Texture.copy normally shares Source and bumps its version. Substitute
      // the new source BEFORE copy so the original source stays untouched.
      texture.copy({ ...original, source: new THREE.Source(levels[0]) });
      texture.mipmaps = levels.slice();
      texture.generateMipmaps = false;
      if (profile === WII) {
        texture.userData.neversoftWiiCoverageMipProjection = 'authored_images_webgl_lod';
        texture.userData.neversoftWiiGxLodBiasApplied = false;
      } else {
        texture.userData.neversoftPspGeMipProjection = 'authored_images_webgl_lod';
        texture.userData.neversoftPspGeNativeLod = false;
        texture.userData.neversoftPspGeQuantizedFiltering = false;
      }
      texture.needsUpdate = true;
      for (const image of levels) usedImages.add(image);
    }
    if (!isCurrent()) { handle.dispose(); return handle; }
    for (const { material, texture } of changes) {
      material.map = texture;
      material.needsUpdate = true;
      handle.appliedCount++;
    }
  } catch (error) {
    handle.appliedCount = 0;
    handle.dispose();
    if (isCurrent()) fallback('texture installation failed (' + error.message + ')');
    return handle;
  }
  // Materials can be replaced by another owner during the async decode phase.
  // Do not retain images for a chain that ultimately installed no map.
  for (const image of images) if (!usedImages.has(image)) closeImage(image);
  // Bundled Three's WebGLTextures allocates texStorage2D(mipmaps.length) and
  // uploads all supplied images, including level zero. Immutable textures clamp
  // the usable max level to that allocation, so a chain may end before 1x1.
  // OpenGL ES 3.0.6 sections 3.8.4 and 3.8.7, equations 3.14/3.15:
  // https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf
  return handle;
}
