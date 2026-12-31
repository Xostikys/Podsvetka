const test = require("node:test");
const assert = require("node:assert/strict");
const { channels, defaults, control, interpolate } = require("../ui/engine.js");
const cpu = channels[0],
  gpu = channels[1],
  config = defaults(1)[0];
const previous = { pwm: 40, held: 50 };
test("interpolation clamps at boundaries", () => {
  assert.equal(interpolate(config.curve, 10), 25);
  assert.equal(interpolate(config.curve, 60), 55.5);
  assert.equal(interpolate(config.curve, 90), 100);
});
test("falling temperatures use the hysteresis band", () => {
  const a = control(cpu, config, previous, [49], 1);
  assert.equal(a.held, 50);
  assert.equal(control(cpu, config, a, [43], 1).held, 46);
});
test("independent rise and fall delay, rate limit", () => {
  const c = { ...config, up: 2, down: 3, rate: 4, hyst: 0 };
  let s = previous;
  for (const [t, pwm] of [
    [70, 40],
    [70, 40],
    [70, 44],
    [25, 44],
    [25, 44],
    [25, 44],
    [25, 40],
  ]) {
    s = control(cpu, c, s, [t], 1);
    assert.equal(s.pwm, pwm);
  }
});
test("safety bypasses manual mode, hysteresis, delays, stop and rate limits", () => {
  const c = { ...config, manual: true, fixed: 20, zero: true };
  for (const t of [null, undefined, NaN, Infinity, -1, 85, 110])
    assert.equal(control(cpu, c, previous, [t], 1).pwm, 100);
  assert.equal(control(cpu, c, previous, [75], 1).pwm, 80);
  assert.equal(control(cpu, c, previous, [38], 4).pwm, 100);
  assert.equal(control(cpu, c, previous, [38], 1, true).pwm, 100);
});
test("a missing dependency only trips affected channels", () => {
  const data = [null, 42, 37, 35];
  assert.deepEqual(
    channels.map((ch) => control(ch, config, previous, data, 1).reason),
    ["Датчик", "", "Датчик", "Датчик"],
  );
});
test("stop is opt-in and restart boosts the GPU", () => {
  const c = { ...defaults(1)[1], down: 0, rate: 30 };
  assert.ok(control(cpu, c, undefined, [30], 1).pwm > 0);
  let s = control(gpu, c, undefined, [40, 34], 1);
  assert.equal(s.pwm, 0);
  s = control(gpu, c, s, [40, 42], 1);
  assert.equal(s.pwm, 0);
  assert.ok(control(gpu, c, s, [40, 43], 1).pwm >= 35);
});
