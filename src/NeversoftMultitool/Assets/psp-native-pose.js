// Authenticated Remix CUT pose payloads. No script or expression is evaluated.
// This is an independent-segment float32 input clock, NOT the game's dynamic
// cinematic clock correction/accumulation. Portable glTF TRS remains separate.
const f = Math.fround;
const add = (a, b) => f(f(a) + f(b));
const sub = (a, b) => f(f(a) - f(b));
const mul = (a, b) => f(f(a) * f(b));
const div = (a, b) => f(f(a) / f(b));
const MAX_BONES = 1024;
const MAX_KEYS = 1000000;
const MAX_CLIPS = 4096;
const IDENTITY = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];

function requireValue(condition, message) {
  if (!condition) throw new Error('Invalid PSP native pose: ' + message);
}

function object(value, name) {
  requireValue(value !== null && typeof value === 'object' && !Array.isArray(value), name);
}

function floats(values, count, name) {
  requireValue(Array.isArray(values) && values.length === count, name + ' length');
  const result = new Float32Array(count);
  for (let i = 0; i < count; i++) {
    requireValue(typeof values[i] === 'number' && Number.isFinite(values[i]) && Number.isFinite(f(values[i])), name + ' value');
    result[i] = values[i];
  }
  return result;
}

function ticks(values, maximum, name, allowEmpty, budget) {
  requireValue(Array.isArray(values) && values.length <= MAX_KEYS && (allowEmpty || values.length > 0), name + ' length');
  budget.remaining -= values.length;
  requireValue(budget.remaining >= 0, 'key budget');
  let previous = -1;
  for (const value of values) {
    requireValue(Number.isInteger(value) && value >= 0 && value <= maximum && value > previous, name + ' ordering/range');
    previous = value;
  }
  return new Int32Array(values);
}

function track(value, profile, budget) {
  object(value, 'track');
  requireValue(value.profile === profile, 'track profile');
  const qTicks = ticks(value.qTicks, 16383, 'rotation ticks', profile === 'compressed', budget);
  const tTicks = ticks(value.tTicks, 32767, 'translation ticks', false, budget);
  const q = floats(value.q, qTicks.length * 4, 'rotation values');
  const t = floats(value.t, tTicks.length * 3, 'translation values');
  for (let i = 0; i < q.length; i += 4)
    requireValue(q[i] !== 0 || q[i + 1] !== 0 || q[i + 2] !== 0 || q[i + 3] !== 0, 'zero quaternion');
  return { profile, qTicks, tTicks, q, t };
}

function affine(value, name) {
  const result = floats(value, 16, name);
  requireValue(Math.abs(result[3]) <= 1e-6 && Math.abs(result[7]) <= 1e-6
    && Math.abs(result[11]) <= 1e-6 && Math.abs(result[15] - 1) <= 1e-6, name + ' affine form');
  return result;
}

/** Validate and copy untrusted JSON before it can modify a loaded scene. */
export function validatePspNativePose(value, nodeCount) {
  object(value, 'descriptor');
  requireValue(value.version === 1 && value.clock === 'remix_segment_float32', 'version/clock');
  requireValue(Number.isInteger(nodeCount) && nodeCount > 0, 'scene node count');
  const times = floats([value.startTime, value.endTime], 2, 'segment');
  const [startTime, endTime] = times;
  // Integer packet limits do not cap a float-seconds window holding the last key.
  requireValue(startTime >= 0 && endTime > startTime && Number.isFinite(mul(endTime, 60)), 'segment range');
  requireValue(Array.isArray(value.nodes) && value.nodes.length > 0 && value.nodes.length <= MAX_BONES, 'nodes');
  const count = value.nodes.length;
  requireValue(Array.isArray(value.parents) && value.parents.length === count
    && Array.isArray(value.bones) && value.bones.length === count, 'bone topology lengths');
  requireValue(new Set(value.nodes).size === count, 'duplicate target node');
  const nodes = value.nodes.map(index => {
    requireValue(Number.isInteger(index) && index >= 0 && index < nodeCount, 'target node range');
    return index;
  });
  const parents = value.parents.map((parent, index) => {
    requireValue(Number.isInteger(parent) && parent >= -1 && parent < count && parent !== index, 'parent range');
    requireValue(index === 0 ? parent === -1 : parent >= 0, 'single authored root');
    return parent;
  });
  for (let i = 0; i < count; i++) {
    let parent = i;
    for (let depth = 0; parent >= 0; depth++) {
      requireValue(depth < count, 'parent cycle');
      parent = parents[parent];
    }
  }
  const budget = { remaining: MAX_KEYS };
  const bones = value.bones.map(value => track(value, 'compressed', budget));
  const world = track(value.world, 'float_components', budget);
  let head = null;
  if (value.head !== undefined && value.head !== null) {
    object(value.head, 'head');
    requireValue(Array.isArray(value.head.chain) && value.head.chain.length > 0 && value.head.chain.length <= MAX_BONES, 'neck chain');
    head = {
      chain: value.head.chain.map(value => track(value, 'compressed', budget)),
      inverseNeck: affine(value.head.inverseNeck, 'neck inverse'),
      inverseDummy: value.head.inverseDummy == null ? null : affine(value.head.inverseDummy, 'dummy inverse')
    };
  }
  return { version: 1, clock: value.clock, startTime, endTime, duration: sub(endTime, startTime), nodes, parents, bones, world, head };
}

function bracket(times, time, beforeFirst) {
  if (times.length === 1) return [0, 0, 0];
  // Inclusive FIRST containing pair preserves an authored raw endpoint at
  // shared knots. Searching with '< next' instead changes endpoint semantics.
  for (let i = 0; i + 1 < times.length; i++)
    if (time >= times[i] && time <= times[i + 1])
      return [i, i + 1, div(sub(time, times[i]), sub(times[i + 1], times[i]))];
  const index = time < times[0] && beforeFirst === 'first' ? 0 : times.length - 1;
  return [index, index, 0];
}

function sampleQ(value, tick) {
  if (value.qTicks.length === 0) return [0, 0, 0, 1];
  const [a, b, fraction] = bracket(value.qTicks, tick, 'last');
  const offset = (fraction === 1 ? b : a) * 4;
  if (a === b || fraction === 0 || fraction === 1)
    return Array.from(value.q.subarray(offset, offset + 4));
  const first = value.q.subarray(a * 4, a * 4 + 4);
  const second = value.q.subarray(b * 4, b * 4 + 4);
  let dot = 0;
  for (let i = 0; i < 4; i++) dot = add(dot, mul(first[i], second[i]));
  const sign = dot < 0 ? -1 : 1;
  const result = Array.from(first, (component, i) =>
    add(component, mul(sub(mul(second[i], sign), component), fraction)));
  let squared = 0;
  for (const component of result) squared = add(squared, mul(component, component));
  const inverse = div(1, f(Math.sqrt(squared)));
  return result.map(component => mul(component, inverse));
}

function sampleT(value, tick) {
  const [a, b, fraction] = bracket(value.tTicks, tick, value.profile === 'compressed' ? 'first' : 'last');
  const result = [];
  for (let i = 0; i < 3; i++) {
    const first = value.t[a * 3 + i];
    const second = value.t[b * 3 + i];
    result.push(a === b || fraction === 0 ? first : fraction === 1 ? second : add(first, mul(sub(second, first), fraction)));
  }
  return result;
}

function localMatrix(value, tick) {
  const [x, y, z, w] = sampleQ(value, tick);
  const [tx, ty, tz] = sampleT(value, tick);
  const xx = mul(x, x), yy = mul(y, y), zz = mul(z, z);
  const xy = mul(x, y), xz = mul(x, z), yz = mul(y, z);
  const wx = mul(w, x), wy = mul(w, y), wz = mul(w, z);
  // System.Numerics row-vector CreateFromQuaternion, deliberately without
  // normalization/decomposition. Payload quaternions already use IR conjugation.
  return new Float32Array([
    sub(1, mul(2, add(yy, zz))), mul(2, add(xy, wz)), mul(2, sub(xz, wy)), 0,
    mul(2, sub(xy, wz)), sub(1, mul(2, add(zz, xx))), mul(2, add(yz, wx)), 0,
    mul(2, add(xz, wy)), mul(2, sub(yz, wx)), sub(1, mul(2, add(yy, xx))), 0,
    tx, ty, tz, 1
  ]);
}

function multiply(a, b) {
  const result = new Float32Array(16);
  for (let row = 0; row < 4; row++)
    for (let column = 0; column < 4; column++) {
      let value = 0;
      for (let i = 0; i < 4; i++) value = add(value, mul(a[row * 4 + i], b[i * 4 + column]));
      result[row * 4 + column] = value;
    }
  return result;
}

function invertUniform(m) {
  const dot = (a, b, c) => -add(add(mul(m[12], a), mul(m[13], b)), mul(m[14], c));
  return new Float32Array([
    m[0], m[4], m[8], 0, m[1], m[5], m[9], 0, m[2], m[6], m[10], 0,
    dot(m[0], m[1], m[2]), dot(m[4], m[5], m[6]), dot(m[8], m[9], m[10]), 1
  ]);
}

/** Return source-joint LOCAL affine matrices; scene hierarchy/IBMs apply later. */
export function evaluatePspNativePose(pose, localTime) {
  requireValue(typeof localTime === 'number' && Number.isFinite(localTime), 'local time');
  const local = Math.max(0, Math.min(localTime, pose.duration));
  const global = Math.max(pose.startTime, Math.min(f(pose.startTime + local), pose.endTime));
  const tick = mul(global, 60);
  const matrices = pose.bones.map(value => localMatrix(value, tick));
  let world = localMatrix(pose.world, tick);
  if (pose.head) {
    let neck = new Float32Array(IDENTITY);
    for (const bone of pose.head.chain) neck = multiply(neck, localMatrix(bone, tick));
    neck = multiply(invertUniform(pose.head.inverseNeck), multiply(pose.head.inverseNeck, neck));
    if (pose.head.inverseDummy) {
      const translation = neck.slice(12, 15);
      neck[12] = neck[13] = neck[14] = 0;
      neck = multiply(pose.head.inverseDummy, neck);
      neck.set(translation, 12);
    }
    world = multiply(neck, world);
  }
  matrices[0] = multiply(matrices[0], world);
  requireValue(matrices.every(matrix => matrix.every(Number.isFinite)), 'nonfinite evaluated matrix');
  return matrices;
}

/** Three.js-compatible controller with no dependency on Three.js itself. */
export function createPspNativePoseController(descriptors, nodesByIndex, nodeCount, onInvalid = () => {}) {
  requireValue(Array.isArray(descriptors) && descriptors.length <= MAX_CLIPS && nodesByIndex instanceof Map, 'controller inputs');
  const snapshots = new Map();
  const clips = descriptors.map((value, index) => {
    if (value === undefined || value === null) return null;
    try {
      const pose = validatePspNativePose(value, nodeCount);
      const targets = pose.nodes.map(index => nodesByIndex.get(index));
      requireValue(targets.every(target => target && target.matrix && target.position && target.quaternion && target.scale), 'unresolved target node');
      requireValue(new Set(targets).size === targets.length, 'aliased target node');
      for (let i = 0; i < targets.length; i++) {
        const parent = pose.parents[i];
        requireValue(parent < 0 ? !targets.includes(targets[i].parent) : targets[i].parent === targets[parent], 'scene/source parent mismatch');
      }
      for (const target of targets)
        if (!snapshots.has(target)) snapshots.set(target, {
          matrix: target.matrix.clone(), position: target.position.clone(), quaternion: target.quaternion.clone(),
          scale: target.scale.clone(), auto: target.matrixAutoUpdate
        });
      return { pose, targets };
    } catch (error) {
      onInvalid(index, error.message);
      return null;
    }
  });
  let active = null;
  let activeIndex = -1;
  let lastTime = NaN;
  const restore = () => {
    if (active)
      for (const target of active.targets) {
        const saved = snapshots.get(target);
        target.position.copy(saved.position);
        target.quaternion.copy(saved.quaternion);
        target.scale.copy(saved.scale);
        target.matrix.copy(saved.matrix);
        target.matrixAutoUpdate = saved.auto;
        target.matrixWorldNeedsUpdate = true;
      }
    active = null;
    activeIndex = -1;
    lastTime = NaN;
  };
  return {
    setClip(index) {
      restore();
      if (Number.isInteger(index) && index >= 0 && index < clips.length) {
        active = clips[index];
        activeIndex = index;
      }
      return active !== null;
    },
    apply(time) {
      if (!active) return false;
      if (time === lastTime) return true;
      try {
        const matrices = evaluatePspNativePose(active.pose, time);
        for (let i = 0; i < active.targets.length; i++) {
          const target = active.targets[i];
          target.matrixAutoUpdate = false;
          // Row-flattened Numerics is directly column-flattened Three.js for
          // the equivalent transform. Do NOT transpose or decompose it again.
          target.matrix.fromArray(matrices[i]);
          target.matrixWorldNeedsUpdate = true;
        }
        lastTime = time;
        return true;
      } catch (error) {
        const index = activeIndex;
        restore();
        clips[index] = null;
        onInvalid(index, error.message);
        return false;
      }
    },
    restore,
    dispose() { restore(); snapshots.clear(); clips.length = 0; },
    get active() { return active !== null; }
  };
}
