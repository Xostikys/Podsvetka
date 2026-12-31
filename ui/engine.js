"use strict";
// Simulation only. The Windows adapter exposes no write operations.
const Engine = (() => {
  const profiles = ["Тихий", "Баланс", "Игры", "Ночной"];
  const temps = [25, 40, 55, 65, 75, 85];
  const channels = [
    { name: "Процессор", id: "CPU_FAN", max: 2100, inputs: [0] },
    { name: "Видеокарта", id: "GPU_FAN", max: 2650, inputs: [1], stop: true },
    { name: "Передняя панель", id: "SYS_FAN1", max: 1700, inputs: [0, 1, 2] },
    { name: "Задняя панель", id: "SYS_FAN2", max: 1550, inputs: [0, 1, 2] },
  ];
  function defaults(profile) {
    const curve = [
      [20, 25, 36, 49, 74, 100],
      [25, 34, 48, 63, 82, 100],
      [35, 49, 65, 78, 94, 100],
      [20, 23, 32, 49, 75, 100],
    ][profile];
    return channels.map((ch, i) => ({
      curve: curve.map((v) => Math.max(20, v - (i > 1 && v < 100 ? 5 : 0))),
      up: [3, 1, 0, 3][profile],
      down: [12, 7, 3, 15][profile],
      rate: [5, 9, 18, 4][profile],
      hyst: [4, 3, 2, 5][profile],
      zero: !!ch.stop && profile !== 2,
      manual: false,
      fixed: 50,
    }));
  }
  function interpolate(curve, t) {
    if (t <= temps[0]) return curve[0];
    const i = temps.findIndex((x) => x >= t);
    if (i < 0) return 100;
    return (
      curve[i - 1] +
      ((curve[i] - curve[i - 1]) * (t - temps[i - 1])) /
        (temps[i] - temps[i - 1])
    );
  }
  function control(ch, c, s, values, dt, emergency = false) {
    const input = ch.inputs.map((i) => values[i]);
    const invalid = input.some((t) => !Number.isFinite(t) || t < 0 || t > 130);
    const critical = input.some((t) => t >= 85);
    if (emergency || invalid || critical || !(dt > 0 && dt <= 3)) {
      return {
        pwm: 100,
        cmd: 100,
        delay: 0,
        dir: 0,
        reason: invalid
          ? "Датчик"
          : critical
            ? "Перегрев"
            : emergency
              ? "Вручную"
              : "Таймаут",
      };
    }
    const t = Math.max(...input);
    const held = Math.max(t, Math.min(s?.held ?? t, t + c.hyst));
    const stopped = !!(
      ch.stop &&
      c.zero &&
      !c.manual &&
      (t <= 35 || (s?.stopped && t < 43))
    );
    const cmd = c.manual ? c.fixed : interpolate(c.curve, held);
    const target = stopped ? 0 : Math.min(100, Math.max(20, cmd));
    const prev = s?.pwm ?? target;
    const dir = Math.sign(target - prev);
    const delay = (dir === s?.dir ? s.delay : 0) + dt;
    let pwm = prev;
    if (t >= 75)
      pwm = Math.max(target, interpolate([20, 20, 20, 20, 80, 100], t));
    else if (!stopped && prev === 0) pwm = Math.max(35, target);
    else if (delay > (dir > 0 ? c.up : c.down))
      pwm += dir * Math.min(Math.abs(target - prev), c.rate * dt);
    if (pwm < 20) pwm = stopped ? 0 : 20;
    return { pwm, cmd, held, stopped, dir, delay, reason: "" };
  }
  function sample(t) {
    const wave = (a, b) => Math.sin(t / a + b);
    const noise = () => Math.random() - 0.5;
    return [
      49 + 5 * wave(16, 0) + 3 * wave(6, 1) + noise() * 6,
      42 + 4 * wave(21, 2) + 2 * wave(8, 0) + noise() * 4,
      36 + 1.6 * wave(26, 3) + noise() * 1.6,
      33 + wave(22, 0) + noise() * 1.3,
    ].map(Math.round);
  }
  return { profiles, temps, channels, defaults, control, interpolate, sample };
})();
if (typeof module !== "undefined") module.exports = Engine;
