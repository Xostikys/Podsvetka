"use strict";
const $ = (q) => document.querySelector(q);
const all = (q) => [...document.querySelectorAll(q)];
const icon = (name, size = 18) =>
  `<svg width="${size}" height="${size}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${icons[name]}</svg>`;
const labels = ["Обзор", "Охлаждение", "Подсветка", "Телеметрия и ML"];
const navIcons = ["layout-dashboard", "fan", "lightbulb", "activity"];
const probes = [
  ["Процессор", "CPU", "cpu", "#50dfbe"],
  ["Видеокарта", "GPU", "memory-stick", "#a28bff"],
  ["Плата", "VRM", "circuit-board", "#f6b56c"],
  ["Накопитель", "SSD", "hard-drive", "#65b7ff"],
];
const host = window.chrome?.webview;
const send = (message) => host?.postMessage(message);
const dot = (color) => `<i style="background:${color}"></i>`;
const toggle = (key, on, title) =>
  `<button role="switch" aria-label="${title}" aria-checked="${on}" data-toggle="${key}" class="toggle"></button>`;
const preset = () => ({
  profile: 1,
  configs: Engine.profiles.map((_, i) => Engine.defaults(i)),
  light: true,
  brightness: 85,
  sync: false,
  night: false,
  fullscreen: false,
  effect: 0,
  colors: ["#52e9d1", "#58e3ff", "#a589ff", "#a589ff", "#52e9d1", "#52e9d1"],
});
let prefs = preset();
try {
  prefs = JSON.parse(localStorage.getItem("podsvetka-v1")) ?? prefs;
} catch {}
// Older installations shared the pump colour with the CPU block.
prefs.fadeMs ??= 600;
prefs.colors[6] ??= prefs.colors[1];
// Hardware drafts are independent of simulated channels and active profiles.
function defaultDraft(profile) {
  return {
    curve: [
      [40, 40, 47, 63, 88, 100],
      [50, 50, 59, 75, 92, 100],
      [70, 72, 80, 90, 100, 100],
      [40, 40, 45, 60, 88, 100],
    ][profile],
    hyst: [4, 3, 2, 5][profile],
    down: [10, 6, 3, 15][profile],
  };
}
prefs.drafts ??= Engine.profiles.map((_, i) => defaultDraft(i));
prefs.byFan ??= {};
let editing = prefs.profile,
  draftFan = "",
  tuneNote = "";
function draftsForFan(write = false) {
  if (!draftFan) return prefs.drafts;
  if (write && !prefs.byFan[draftFan])
    prefs.byFan[draftFan] = structuredClone(prefs.drafts);
  return prefs.byFan[draftFan] ?? prefs.drafts;
}
function fanList() {
  const fans = fresh() ? readings.fans : [];
  return fans.filter(
    (f) =>
      f.id.startsWith("/lpc/") &&
      f.id !== prefs.pump &&
      !/pump|aio|помп|сжо|насос/i.test(f.name) &&
      fans.filter((x) => x.id === f.id).length === 1,
  );
}
function refreshDraftFan() {
  const select = $("#draftFan");
  if (!select) return;
  const list = fanList();
  const key = JSON.stringify(list.map((f) => [f.id, f.name]));
  if (select.dataset.list !== key) {
    select.dataset.list = key;
    select.replaceChildren(
      new Option("Общая кривая платы", ""),
      ...list.map((f) => new Option(f.name + " · " + f.id, f.id)),
    );
    if (draftFan && !list.some((f) => f.id === draftFan))
      select.add(new Option("Нет данных · " + draftFan, draftFan));
    select.value = draftFan;
  }
  const fan = list.find((f) => f.id === draftFan);
  $("#fanRPM").textContent = fan
    ? number(fan.rpm) + " RPM"
    : draftFan
      ? "Нет данных"
      : list.length + " кан.";
}
function tuneDraft() {
  // Estimate short-term variation, without changing fan output or calibrating a motor.
  const samples = history
    .slice(-30)
    .filter((row) => Number.isFinite(row[0]))
    .map((row) => Math.max(row[0], row[1] ?? 0))
    .sort((a, b) => a - b);
  if (!fresh() || !Number.isFinite(readings.temps[0]) || !samples.length) {
    tuneNote = "Для автонастройки дождитесь температуры CPU.";
    render();
    return;
  }
  const q = (f) => samples[Math.floor((samples.length - 1) * f)];
  const spread = q(0.9) - q(0.1),
    profile = defaultDraft(editing);
  const increase = Math.min(12, Math.max(0, Math.round((q(0.9) - 55) * 0.6)));
  profile.curve = profile.curve.map((v, i) =>
    Math.min(100, v + (i >= 2 && i <= 4 ? increase : 0)),
  );
  profile.hyst = Math.min(8, profile.hyst + Math.floor(spread / 4));
  profile.down = Math.min(20, profile.down + Math.floor(spread / 2));
  if (current().temps) {
    profile.temps = [...current().temps];
    profile.curve = profile.temps.map((t) =>
      Math.round(interpolatePoint(baseTemps(editing), profile.curve, t)),
    );
  }
  draftsForFan(true)[editing] = profile;
  tuneNote =
    "Кривая рассчитана по " +
    samples.length +
    " отсч. CPU/GPU · диапазон " +
    number(q(0)) +
    "–" +
    number(q(1)) +
    " °C. Обороты не менялись.";
  save();
  render();
}
function save() {
  try {
    localStorage.setItem("podsvetka-v1", JSON.stringify(prefs));
  } catch {}
}
let page = 0,
  channel = 0,
  zone = 0,
  span = 60,
  panic = false,
  full = false,
  live = !!host;
let readings = null,
  received = 0,
  tick = 0,
  states = [],
  history = [],
  fault = 0,
  logs = [],
  recording = false;
let last = performance.now(),
  logError = false;
const current = () =>
  live ? draftsForFan()[editing] : prefs.configs[prefs.profile][channel];
const values = () => history.at(-1);
const number = (n) => (Number.isFinite(n) ? Math.round(n) : "—");
function seed() {
  history = live
    ? []
    : Array.from({ length: 300 }, (_, i) => Engine.sample(i - 300));
  states = [];
  readings = null;
  fault = 0;
}
let manualLight = false;
function lightReason() {
  if (!prefs.light) return "Выключено";
  if (!prefs.brightness) return "Яркость 0%";
  if (manualLight) return "";
  const h = new Date().getHours();
  return prefs.profile === 3
    ? "Ночной профиль"
    : prefs.night && (h >= 23 || h < 7)
      ? "По расписанию"
      : prefs.fullscreen && full
        ? "Полноэкранный режим"
        : "";
}
const effects = ["Статичный", "Дыхание", "Спектр", "Световая волна"];
function lightView() {
  return `<article class="light">
    <div class="row"><h2>${page === 0 ? "Подсветка" : "Схема ПК"}</h2>${toggle("light", prefs.light, "Подсветка")}</div>
    <button class="wide" id="restoreLight">Включить свет без смены охлаждения</button>
    <div class="stage">${tower()}</div>
    <div class="row"><span class="muted">Эффект</span><strong id="effect"></strong></div>
    ${
      page === 0
        ? `<div class="palette">${zones.map((name, i) => `<button style="background:${outputColor(i)}" data-zone="${i}" title="${name}" aria-label="${name}"></button>`).join("")}</div>
      ${range("brightness", "Общая яркость", 0, 100, "%")}
      ${live ? '<p id="rgbStatus"></p>' : ""}
      <button class="wide" data-page="2">Настроить подсветку ${icon("chevron-right", 16)}</button>`
        : ""
    }
  </article>`;
}
function paintLight() {
  if (!$(".tower")) return;
  const reason = lightReason();
  $("#restoreLight").style.display = reason ? "flex" : "none";
  $('[data-toggle="light"]').setAttribute("aria-checked", String(!reason));
  $("#effect").textContent =
    reason || (manualLight ? "Вручную · " : "") + effects[prefs.effect];
  if ($("#lightWarn"))
    $("#lightWarn").textContent = reason
      ? "Свет выключен · " + reason
      : manualLight
        ? "Автовыключение приостановлено до смены профиля или перезапуска."
        : "";
  $(".stage").style.setProperty(
    "--brightness",
    lightReason() ? 0 : prefs.brightness / 100,
  );
  $(".stage").className = "stage fx" + prefs.effect;
  all(".zone").forEach((g) => {
    const k = +g.dataset.zone;
    g.style.color = outputColor(k);
    const levels = live
      ? mappedLevels(k).map(([i, j]) => rgb.levels[i][j])
      : [];
    g.style.setProperty(
      "--brightness",
      (reason ? 0 : prefs.brightness / 100) *
        (levels.length ? Math.max(...levels) / 100 : 1),
    );
  });
}
function range(key, text, min, max, unit) {
  const v = (key === "brightness" ? prefs : current())[key];
  return `<label class="range"><span class="row">${text}<output>${v}${unit}</output></span>
    <input type="range" min="${min}" max="${max}" value="${v}" data-field="${key}" data-unit="${unit}" style="--pct:${(100 * (v - min)) / (max - min)}%"></label>`;
}
function check(key, title, value) {
  return `<div class="row setting">${title}${toggle(key, value, title)}</div>`;
}
function lighting() {
  return `${live ? hardwareLights() : ""}<div class="split">${lightView()}<article>
    <div class="row"><h2>Зоны RGB</h2><small>${live && rgb.enabled ? "OPENRGB" : "ПРЕДПРОСМОТР"}</small></div>
    <div class="zoneList">${zones.map((name, i) => `<button class="${zone === i ? "selected" : ""}" data-zone="${i}">${dot(outputColor(i))}${name}</button>`).join("")}</div>
    <p class="groupHint">${groupHint()}</p>
    ${live ? groupLevels() : ""}
    <div class="row setting">${prefs.sync ? "Общий цвет" : "Цвет группы"}<input type="color" aria-label="Цвет зоны" value="${outputColor(zone)}" id="color"></div>
    ${check("sync", "Общий цвет зон", prefs.sync)}
    <div class="row setting">Эффект<select id="fx">${effects.map((e, i) => `<option value="${i}" ${i === prefs.effect ? "selected" : ""}>${e}</option>`).join("")}</select></div>
    ${
      live
        ? `<div class="row setting">Плавный переход<select id="fadeMs" aria-label="Плавный переход">${[0, 300, 600, 1200, 2000].map((ms) => `<option value="${ms}" ${prefs.fadeMs === ms ? "selected" : ""}>${ms ? ms + " мс" : "Мгновенно"}</option>`).join("")}</select></div>
    <p>Переходы и волна работают на устройствах Direct. Волна движется по адресным светодиодам, на одиночном светодиоде меняется яркость. Static и Custom получают конечный цвет.</p>`
        : ""
    }
    <p id="spectrumHint" ${prefs.effect === 2 ? "" : "hidden"}>«Спектр» заменяет выбранные цвета на устройствах Direct. Для раздельных цветов выберите «Статичный».</p>
    ${range("brightness", "Общая яркость", 0, 100, "%")}
    ${check("night", "Выключать с 23:00 до 07:00", prefs.night)}
    ${check("fullscreen", "Выключать в полном экране", prefs.fullscreen)}
  </article></div>`;
}
function overview() {
  return `${live ? '<div id="sensorHelp"></div>' : ""}<div class="cards">${probes
    .map(
      ([name, tag, sym, color], i) => `
    <article style="--color:${color}"><div class="row"><span>${icon(sym, 19)}${name}</span><small id="probe${i}">${tag}</small></div>
    <div class="reading"><b id="temp${i}"></b> °C</div><div class="spark"></div></article>`,
    )
    .join("")}</div>
    <div class="dashboard"><div class="stack">
    <article class="plot">
      <div class="row"><h2>Температура</h2><div class="segments">${[60, 180, 300].map((s) => `<button data-span="${s}" class="${s === span ? "selected" : ""}">${s / 60} мин</button>`).join("")}</div></div>
      <div class="legend">${probes
        .slice(0, 2)
        .map((p) => `<span>${dot(p[3])}${p[1]}</span>`)
        .join("")}</div>
      <div id="chart"></div>
    </article>
    <article><div class="row"><h2>Вентиляторы</h2><button class="link" data-page="1">Настроить ${icon("chevron-right", 15)}</button></div><div id="fans"></div></article>
    </div>${lightView()}</div>`;
}
function fans() {
  if (live) {
    const list = fresh() ? readings.fans : [];
    return list.length
      ? list
          .map(
            (f) =>
              `<div class="fan">${icon("fan")}<span>${escapeHtml(f.name)}</span><b>${number(f.rpm)} <small>RPM</small></b></div>`,
          )
          .join("")
      : "<p>Нет доступных показаний RPM</p>";
  }
  return Engine.channels
    .map((ch, i) => {
      const s = states[i],
        p = number(s.pwm);
      return `<button class="fan" data-channel="${i}">${icon("fan", 19)}<span>${ch.name}</span>
      <b>${number((s.pwm * ch.max) / 100)} <small>RPM</small></b>
      <span class="bar"><em style="width:${p}%"></em></span><b>${p}%</b></button>`;
    })
    .join("");
}
function escapeHtml(text) {
  const node = document.createElement("span");
  node.textContent = text;
  return node.innerHTML;
}
function lines(i, count, w, h, low, high, id) {
  const points = history.slice(-count);
  let d = "",
    fill = "",
    start,
    end;
  function close() {
    if (d) fill += d + `L${end} ${h}H${start}Z`;
  }
  let path = "";
  points.forEach((v, j) => {
    if (!Number.isFinite(v[i])) {
      close();
      d = "";
      return;
    }
    const x = (((count - points.length + j) * w) / (count - 1)).toFixed(1),
      y = ((h * (high - v[i])) / (high - low)).toFixed(1);
    if (!d) start = x;
    end = x;
    const cmd = (d ? "L" : "M") + x + " " + y;
    path += cmd;
    d += cmd;
  });
  close();
  const color = probes[i][3];
  return `<defs><linearGradient id="${id}" x2="0" y2="1"><stop stop-color="${color}" stop-opacity=".21"/><stop offset="1" stop-color="${color}" stop-opacity="0"/></linearGradient></defs>
    <path d="${fill}" fill="url(#${id})"/><path d="${path}" fill="none" stroke="${color}" stroke-linejoin="round" stroke-width="2" vector-effect="non-scaling-stroke"/>`;
}
function plot() {
  all(".spark").forEach((el, i) => {
    const fallback =
      live && fresh() && !Number.isFinite(values()[i])
        ? i === 2
          ? readings.board
          : i === 3
            ? readings.drive
            : null
        : null;
    $("#temp" + i).textContent = number(values()[i] ?? fallback);
    $("#probe" + i).textContent = Number.isFinite(fallback)
      ? i === 2
        ? "SYSTEM"
        : "ДИСК"
      : probes[i][2];
    const v = history
      .slice(-36)
      .map((row) => row[i])
      .filter(Number.isFinite);
    el.innerHTML = `<svg viewBox="0 0 200 44" preserveAspectRatio="none">${lines(i, 36, 200, 44, Math.min(...v) - 3, Math.max(...v) + 2, "s" + i)}</svg>`;
  });
  const w = Math.max($("#chart").clientWidth - 41, 200),
    h = 144;
  const data = history
    .slice(-span)
    .flatMap((v) => v.slice(0, 2))
    .filter(Number.isFinite);
  const low = Math.floor(Math.min(20, ...data) / 10) * 10,
    hi = Math.ceil(Math.max(80, ...data) / 10) * 10;
  $("#chart").innerHTML =
    `<svg viewBox="0 0 ${w + 41} 183" width="100%" height="183"><g transform="translate(36 10)">
    ${[0, 1, 2, 3, 4].map((i) => `<text x="-9" y="${(i * h) / 4 + 4}" text-anchor="end">${Math.round(hi - (i * (hi - low)) / 4)}°</text><path d="M0 ${(i * h) / 4}h${w}" stroke="#30343e" stroke-dasharray="4 4"/>`).join("")}
    ${[0, 1, 2, 3, 4].map((i) => `<text x="${(w * i) / 4}" y="168" text-anchor="${i === 0 ? "start" : i === 4 ? "end" : "middle"}">${i === 4 ? "Сейчас" : "−" + (span * (4 - i)) / 4 + " с"}</text>`).join("")}
    ${lines(1, span, w, h, low, hi, "gpu")}${lines(0, span, w, h, low, hi, "cpu")}
    </g></svg>`;
}
function cooling() {
  if (live) return draftPanel() + hardwareFans();
  const c = current(),
    ch = Engine.channels[channel];
  return `<div class="segments channels">${Engine.channels.map((v, i) => `<button data-channel="${i}" class="${i === channel ? "selected" : ""}">${v.id}</button>`).join("")}</div>
    <div class="dashboard"><article>
    <div class="row"><h2>${ch.name}</h2><b id="duty"></b></div>
    <p>Источник · ${ch.inputs.map((i) => probes[i][1]).join(" / ")} ${ch.inputs.length > 1 ? "(максимум)" : ""}</p>
    <svg id="curve" viewBox="0 0 550 320"></svg>
    <div class="legend"><span>${dot("#55dfbe")}PWM</span><span>${dot("#325c55")}Гистерезис</span></div>
    <p>Меняйте точки по вертикали мышью или стрелками ↑ ↓. От 75 °C действует защитный минимум, при 85 °C — 100%.</p>
    <button class="wide" id="reset">${icon("rotate-ccw", 16)} Сбросить канал</button>
    </article>
    <article><h2>Управление PWM</h2>
      ${check("manual", "Ручной режим", c.manual)}
      ${c.manual ? range("fixed", "Заданный PWM", 20, 100, "%") : range("hyst", "Гистерезис", 0, 10, " °C")}
      ${range("up", "Задержка разгона", 0, 10, " с")}
      ${range("down", "Задержка снижения", 0, 30, " с")}
      ${range("rate", "Скорость изменения", 1, 30, "%/с")}
      ${ch.stop && !c.manual ? check("zero", "Zero RPM · 35–43 °C", c.zero) : ""}
      <p>Настройки сохраняются отдельно для каждого профиля и канала.</p>
    </article></div>`;
}
function baseTemps(profile) {
  return profile === 2 ? [25, 35, 45, 55, 63, 70] : [25, 40, 55, 65, 73, 78];
}
function interpolatePoint(ts, speeds, t) {
  const i = ts.findIndex((v) => v >= t);
  if (i < 0) return speeds.at(-1);
  if (!i) return speeds[0];
  return (
    speeds[i - 1] +
    ((speeds[i] - speeds[i - 1]) * (t - ts[i - 1])) / (ts[i] - ts[i - 1])
  );
}
function availableTemps() {
  const ts = curveTemps(),
    result = [];
  if (ts.length < 12)
    for (let t = 29; t < ts.at(-2); t++) {
      if (ts.every((v) => Math.abs(t - v) >= 4)) result.push(t);
    }
  return result;
}
function pointToolbar() {
  const options = availableTemps();
  const extra = curveTemps().filter((t) => !baseTemps(editing).includes(t));
  const select = (id, list) =>
    `<select aria-label="${id === "insertTemp" ? "Температура новой точки" : "Удаляемая точка"}" id="${id}">${list.map((t) => `<option value="${t}">${t} °C</option>`).join("")}</select>`;
  return `<div class="pointTools"><span>${curveTemps().length} / 12 точек</span>
    ${options.length ? select("insertTemp", options) + '<button class="link" id="insertPoint">+ Добавить точку</button>' : ""}
    ${extra.length ? select("deleteTemp", extra) + '<button class="link" id="deletePoint">Удалить точку</button>' : ""}</div>`;
}
function changePoints(add) {
  const t = Number($(add ? "#insertTemp" : "#deleteTemp").value);
  if (
    add
      ? !availableTemps().includes(t)
      : baseTemps(editing).includes(t) || !curveTemps().includes(t)
  )
    return;
  const draft = draftsForFan(true)[editing];
  const ts = (draft.temps ??= baseTemps(editing));
  const i = ts.findIndex((v) => v >= t);
  if (add) {
    draft.curve.splice(i, 0, Math.round(interpolatePoint(ts, draft.curve, t)));
    ts.splice(i, 0, t);
  } else {
    draft.curve.splice(i, 1);
    ts.splice(i, 1);
  }
  tuneNote = "Черновик сохранён. Для передачи создайте профили заново.";
  save();
  render();
  if (add) $(`[data-speed="${i}"]`).focus({ preventScroll: true });
}
function draftPanel() {
  return `<div class="dashboard"><article>
    <div class="row"><h2>Кривая вентиляторов</h2><select id="draftProfile" aria-label="Редактируемый профиль">${Engine.profiles.map((name, i) => `<option value="${i}" ${editing === i ? "selected" : ""}>${name}</option>`).join("")}</select></div>
    <div class="row setting draftFan"><label for="draftFan">Вентилятор</label><select id="draftFan"></select><output id="fanRPM"></output></div>
    <svg id="curve" viewBox="0 0 550 320"></svg>
    ${pointToolbar()}
    <div class="pointControls">${curveTemps()
      .slice(0, -1)
      .map(
        (t, i) =>
          `<label>${t} °C <output></output><input type="range" aria-label="Скорость при ${t} °C" data-speed="${i}" min="${speedMin(i)}" max="100"></label>`,
      )
      .join("")}</div>
    <div class="legend"><span>${dot("#55dfbe")}Скорость, %</span><span>${dot("#325c55")}Гистерезис</span></div>
    <p>${speedMin(0) === 20 ? "До 55 °C можно задать от 20%. При создании профиля калибровка может повысить минимум." : "Минимум " + speedMin(0) + "%."} Шаг между точками от 4 °C. Последние две точки защищены минимумами 85% и 100%.</p>
    </article><article><h2>Настройки кривой</h2>
    <p id="draftReading"></p>
    <button class="wide tune" id="tuneDraft">Автонастройка кривой</button>
    <p id="tuneNote" role="status">${tuneNote || "По температурам за последние 30 с для выбранного вентилятора и профиля."}</p>
    ${range("hyst", "Гистерезис", 0, 8, " °C")}
    ${range("down", "Задержка снижения", 0, 20, " с")}
    <button class="wide" id="resetDraft">Сбросить кривую</button>
    <p>Черновик сохраняется на этом ПК. Редактирование не меняет обороты. Для применения создайте профили ниже и проверьте их в Fan Control.</p>
    <button class="wide" data-fan="${fanState.enabled ? "fanOpen" : "fanConnect"}" ${fanState.auto ? "disabled" : ""}>${fanState.enabled ? "Открыть Fan Control" : "Подключить Fan Control"}</button>
    ${fanState.enabled && !fanState.auto ? '<button class="link" data-fan="fanFolder">Папка Fan Control и журнал</button>' : ""}
    ${fanState.note ? `<p role="status">${escapeHtml(fanState.note)}</p>` : ""}
    </article></div>`;
}
const curveTemps = () =>
  live ? (current().temps ?? baseTemps(editing)) : Engine.temps;
function draftReading() {
  if (!$("#draftReading")) return;
  const ts = curveTemps(),
    a = current().curve;
  const temps = fresh()
    ? readings.temps.slice(0, 2).filter(Number.isFinite)
    : [];
  if (!temps.length) {
    $("#draftReading").textContent =
      "Нет свежих температур. Кривую можно редактировать.";
    return;
  }
  const t = Math.max(...temps),
    target = interpolatePoint(ts, a, t);
  $("#draftReading").textContent =
    "Расчёт по кривой · " + number(t) + " °C → " + number(target) + "%";
}
function speedMin(i) {
  const ts = curveTemps();
  if (i === ts.length - 2) return 85;
  return [ts[i] < 55 ? 20 : 40, 50, 70, ts[i] < 55 ? 20 : 40][editing];
}
function curve() {
  all("[data-speed]").forEach((b) => {
    b.value = current().curve[+b.dataset.speed];
    b.style.setProperty(
      "--pct",
      (100 * (b.value - b.min)) / (100 - b.min) + "%",
    );
    b.parentNode.querySelector("output").textContent = b.value + "%";
  });
  const temperatures = curveTemps();
  const c = current(),
    x = (t) => 46 + ((t - 25) * 480) / (temperatures.at(-1) - 25),
    y = (v) => 280 - v * 2.5;
  const point = (t, i) => x(t) + "," + y(c.curve[i]);
  const points = temperatures.map(point);
  const band = temperatures
    .map((t, i) => point(Math.max(25, t - c.hyst), i))
    .reverse();
  $("#curve").innerHTML =
    [0, 20, 40, 60, 80, 100]
      .map(
        (v) =>
          `<path d="M46 ${y(v)}h480" stroke="#333842"/><text x="35" y="${y(v) + 4}" text-anchor="end">${v}%</text>`,
      )
      .join("") +
    temperatures
      .map((t) => `<text x="${x(t)}" y="306" text-anchor="middle">${t}°</text>`)
      .join("") +
    (c.manual
      ? `<path d="M46 ${y(c.fixed)}h480" stroke="#56debf" stroke-width="3"/>`
      : `<polygon points="${points.concat(band).join(" ")}" fill="#32645c"/>
    <polyline points="${points.join(" ")}" fill="none" stroke="#56debf" stroke-width="3"/>` +
        temperatures
          .map(
            (
              t,
              i,
            ) => `<circle cx="${x(t)}" cy="${y(c.curve[i])}" r="7" stroke="#56debf" stroke-width="3" fill="#16181d" ${i < temperatures.length - 1 ? `data-point="${i}" tabindex="0" role="slider" aria-label="${t} °C" aria-valuenow="${c.curve[i]}"` : ""}/>
      <text x="${x(t)}" y="${y(c.curve[i]) - 14}" text-anchor="middle">${c.curve[i]}%</text>`,
          )
          .join(""));
}
function movePoint(i, v) {
  const a = live ? draftsForFan(true)[editing].curve : current().curve;
  if (live) {
    a[i] = Math.max(speedMin(i), Math.min(100, Math.round(v)));
    for (let k = i - 1; k >= 0; k--) a[k] = Math.min(a[k], a[k + 1]);
    for (let k = i + 1; k < a.length - 1; k++) a[k] = Math.max(a[k], a[k - 1]);
    tuneNote = "";
    $("#tuneNote").textContent =
      "Изменения в черновике. Для передачи создайте профили заново.";
  } else a[i] = Math.max(a[i - 1] ?? 20, Math.min(a[i + 1], Math.round(v)));
  curve();
  draftReading();
  save();
}
let drag = null;
document.addEventListener("pointerdown", (e) => {
  if (e.target.hasAttribute("data-point")) {
    e.preventDefault();
    drag = +e.target.dataset.point;
    $("#curve").setPointerCapture(e.pointerId);
  }
});
document.addEventListener("pointermove", (e) => {
  if (drag === null || !$("#curve")) return;
  const pos = new DOMPoint(e.clientX, e.clientY).matrixTransform(
    $("#curve").getScreenCTM().inverse(),
  );
  movePoint(drag, (280 - pos.y) / 2.5);
});
for (const event of ["pointerup", "pointercancel", "lostpointercapture"])
  document.addEventListener(event, () => (drag = null));
document.addEventListener("keydown", (e) => {
  if (e.target.hasAttribute("data-zone") && ["Enter", " "].includes(e.key)) {
    e.preventDefault();
    selectZone(+e.target.dataset.zone);
  }
  if (
    e.target.hasAttribute("data-point") &&
    ["ArrowUp", "ArrowDown"].includes(e.key)
  ) {
    e.preventDefault();
    const i = +e.target.dataset.point;
    movePoint(i, current().curve[i] + (e.key === "ArrowUp" ? 1 : -1));
    all("[data-point]")[i].focus();
  }
});
function advanced() {
  return `<div class="split"><article><h2>Источник данных</h2>
    <p>Симуляция создаёт тестовые температуры и обороты. В режиме «Этот ПК» датчики читает встроенная библиотека LibreHardwareMonitor. Отдельная программа не нужна.</p>
    <div class="segments"><button data-live="0" class="${live ? "" : "selected"}">Симуляция</button><button data-live="1" class="${live ? "selected" : ""}" ${host ? "" : "disabled"}>Этот ПК</button></div>
    <p id="status"></p>
    ${live ? sensorButton() : ""}
    ${live ? ["Плата", "Видеокарта", "Процессор"].map((label, i) => `<div class="row setting"><strong>${label}</strong><span>${escapeHtml(machine[["board", "gpu", "cpu"][i]] || "—")}</span></div>`).join("") : ""}
    ${live ? '<button class="wide" id="diagnostics">Сохранить отчёт об устройствах</button>' : ""}
    <h2>Телеметрия</h2>
    ${check("recording", "Запись CSV · 1 Гц", recording)}
    <p id="count"></p>
    <button class="wide" id="export">${icon("download", 16)} Сохранить CSV</button>
    ${host ? "<p>Файлы в %LOCALAPPDATA%\\Podsvetka\\Logs. Новый файл каждый час UTC. Старые файлы сохраняются.</p>" : ""}
    <p>Буфер хранит последние 3600 отсчётов. При смене источника он очищается. Выгрузите данные перед переключением или выходом.</p>
    </article><article><h2>Контур управления</h2>
    <div class="row setting">Алгоритм<strong>${live ? "Мониторинг" : "Классический"}</strong></div>
    <div class="row setting">ML-коррекция<strong>Отключена · ±0%</strong></div>
    <p>Модель не подключена. Прямое управление PWM выключено. Для реальных профилей выберите «Этот ПК» и откройте «Охлаждение».</p>
    ${
      live
        ? ""
        : `<h2>Проверка защиты</h2><p>Выберите событие для тестирования симуляции.</p>
    <select id="fault">${["Обычная нагрузка", "Потеря датчика CPU", "Перегрев GPU · 92 °C", "Простой · 30 °C"].map((n, i) => `<option value="${i}" ${i === fault ? "selected" : ""}>${n}</option>`).join("")}</select><div id="fans"></div>`
    }
    </article></div>`;
}
function render() {
  $("h1").textContent = labels[page];
  $("nav").innerHTML = labels
    .map(
      (v, i) =>
        `<button title="${v}" class="${i === page ? "selected" : ""}" data-page="${i}">${icon(navIcons[i], 19)}${v}</button>`,
    )
    .join("");
  $("#profiles").innerHTML = Engine.profiles
    .map(
      (v, i) =>
        `<button class="${prefs.profile === i ? "selected" : ""}" data-profile="${i}">${icon(["leaf", "sliders-horizontal", "gamepad-2", "moon"][i], 16)}${v}</button>`,
    )
    .join("");
  $("#panic").innerHTML =
    icon("shield-alert", 17) + (panic ? "Вернуть авто" : "100% PWM");
  $("#panic").className = panic ? "active" : "";
  $("#panic").disabled = live;
  $("#panic").style.display = live ? "none" : "";
  $("#load").style.display = live ? "flex" : "none";
  $("#panic").title = "Все вентиляторы симуляции";
  $("#automation").innerHTML =
    icon("shield-check", 21) +
    `<span>Автоматика<strong>${live ? (fanState.auto ? "Авто · " + Engine.profiles[fanState.requested] : "Внешнее ПО") : panic ? "100% PWM" : "Классическая"}</strong></span>`;
  $("#source").innerHTML =
    `<button data-page="3">${dot(live ? "#69bfff" : "#efba72")}${live ? "Этот ПК" : "Симуляция"}${icon("chevron-right", 15)}</button>`;
  $("#content").innerHTML =
    hardwareStrip() + [overview, cooling, lighting, advanced][page]();
  if ($("#curve")) curve();
  updateHardwareStatus();
  refresh();
}
function fresh() {
  return readings && performance.now() - received < 3000;
}
function refresh() {
  const fail = states.find((s) => s.reason);
  const message = live
    ? !fresh() || !Number.isFinite(values()[0])
      ? page === 0 || page === 3
        ? sensorIssue ||
          (fresh()
            ? "Температура CPU недоступна. Проверьте доступ к датчикам и драйвер PawnIO."
            : "Проверка датчиков…")
        : ""
      : ""
    : fail
      ? `Симуляция · ${fail.reason} · Защита 100% PWM — ${Engine.channels
          .filter((_, i) => states[i].reason)
          .map((c) => c.id)
          .join(", ")}`
      : "";
  $("#alert").textContent = [
    message,
    logError ? "Не удалось записать CSV на диск. Сохраните буфер вручную." : "",
  ]
    .filter(Boolean)
    .join(" · ");
  if ($("#sensorHelp")) {
    const missing = !fresh() || values().some((t) => !Number.isFinite(t));
    const help = $("#sensorHelp");
    const state = missing
      ? fresh() && readings.elevated
        ? "admin"
        : packages.pawn
          ? "pawn"
          : "setup"
      : "";
    if (help.dataset.state !== state) {
      help.dataset.state = state;
      help.innerHTML = !missing
        ? ""
        : `<div class="row sensorHelp"><span>${state === "admin" ? "Расширенный доступ включён. Часть датчиков недоступна." : "Для датчиков процессора, платы и дисков может понадобиться доступ Windows."}</span>${state === "admin" ? '<button class="link" data-page="1">Все показания</button>' : sensorButton()}</div>`;
    }
  }
  draftReading();
  refreshDraftFan();
  refreshPump();
  if ($("#autoReading"))
    $("#autoReading").textContent = fresh()
      ? "CPU " +
        number(readings.temps[0]) +
        " °C · GPU " +
        number(readings.temps[1]) +
        " °C"
      : "Нет свежих температур";
  if ($("#rawTemps"))
    $("#rawTemps").textContent = fresh()
      ? (readings.elevated ? "Расширенный доступ" : "Обычный доступ") +
        "\n" +
        (readings.temperatures || [])
          .map((t) => t.name + " · " + number(t.value) + " °C")
          .join("\n")
      : "Ожидание данных";
  if ($("#fans")) $("#fans").innerHTML = fans();
  if ($("#chart")) plot();
  if ($("#duty"))
    $("#duty").textContent = number(states[channel].pwm) + "% PWM";
  if ($("#count")) {
    $("#count").textContent = logs.length + " из 3600 отсчётов";
    $("#export").disabled = !logs.length;
    $("#status").textContent = live
      ? fresh()
        ? "Встроенный монитор подключён"
        : "Ожидание датчиков"
      : "Источник · Симуляция";
  }
  paintLight();
  send({
    type: "status",
    profile: prefs.profile,
    light: !lightReason(),
    live,
    cpu: number(values()[0]),
    gpu: number(values()[1]),
  });
}
function step(dt) {
  const v = live
    ? fresh()
      ? readings.temps
      : [null, null, null, null]
    : Engine.sample(++tick);
  if (!live) {
    if (fault === 1) v[0] = null;
    if (fault === 2) v[1] = 92;
    if (fault === 3) v.fill(30);
  }
  history.push(v);
  if (history.length > 300) history.shift();
  states = live
    ? []
    : Engine.channels.map((ch, i) =>
        Engine.control(
          ch,
          prefs.configs[prefs.profile][i],
          states[i],
          v,
          dt,
          panic,
        ),
      );
  if (recording) record(v);
}
function record(v) {
  const base = [
    new Date().toISOString(),
    live ? "lhm" : "simulation",
    ...v,
    Engine.profiles[prefs.profile],
    +full,
    new Date().getHours(),
    Math.round(performance.now()),
    ...metrics.map((key) => (live && fresh() ? readings.metrics?.[key] : null)),
  ];
  const rows = live
    ? (fresh() && readings.fans.length ? readings.fans : [{}]).map((f) => [
        f.id,
        "",
        "",
        f.rpm,
        "",
        "",
      ])
    : states.map((s, i) => [
        Engine.channels[i].id,
        number(s.cmd),
        number(s.pwm),
        number((s.pwm * Engine.channels[i].max) / 100),
        s.reason,
        +(panic || prefs.configs[prefs.profile][i].manual),
      ]);
  logs.push(rows.map((row) => base.concat(row)));
  if (logs.length > 3600) logs.shift();
  if (host) send({ type: "record", header, csv: encodeCsv(logs.at(-1)) });
}
const metrics = [
  "cpu_ccd_max_c",
  "gpu_hotspot_c",
  "gpu_vram_c",
  "ambient_c",
  "cpu_util_pct",
  "cpu_pkg_w",
  "gpu_util_pct",
  "gpu_pwr_w",
  "ram_util_pct",
  "disk_active_pct",
];
const header =
  "utc,source,cpu_pkg_c,gpu_core_c,mobo_vrm_c,ssd_max_c,active_profile,fullscreen_flag,hour_of_day,monotonic_ms," +
  metrics.join(",") +
  ",channel,pwm_cmd_pct,pwm_applied_pct,rpm_actual,safety_reason,manual_override";
function encodeCsv(rows) {
  const quote = (v) =>
    '"' +
    (typeof v === "string"
      ? v.replace(/^\s*[=+@-]/, "'$&")
      : String(v ?? "")
    ).replaceAll('"', '""') +
    '"';
  return rows.map((row) => row.map(quote).join(",")).join("\r\n");
}
function exportCsv() {
  const csv = header + "\r\n" + encodeCsv(logs.flat());
  download("podsvetka-" + Date.now() + ".csv", csv, "text/csv");
}
function download(name, contents, type) {
  const a = document.createElement("a");
  a.download = name;
  a.href = URL.createObjectURL(
    new Blob(["\uFEFF", contents], { type: type + ";charset=utf-8" }),
  );
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 30000);
}
function selectZone(i) {
  zone = i;
  page = 2;
  render();
}
function setProfile(i) {
  manualLight = false;
  if (live) {
    editing = i;
    tuneNote = "";
    if (fanState.auto) fanState.note = "Авто управляет охлаждением";
    else if (fanState.enabled) send({ type: "fanApply", index: i });
    else fanState.note = "Вентиляторы не изменены · Подключите Fan Control";
  }
  prefs.profile = i;
  save();
  render();
}
function toggleKey(k) {
  if (k === "light") {
    const turnOn = !!lightReason();
    prefs.light = turnOn;
    if (turnOn && !prefs.brightness) prefs.brightness = 70;
    manualLight = false;
    manualLight = turnOn && !!lightReason();
  } else if (k === "recording") {
    recording = !recording;
    logError = false;
    if (!recording) send({ type: "stop" });
  } else if (Object.hasOwn(prefs, k)) {
    if (k === "night" || k === "fullscreen") manualLight = false;
    prefs[k] = !prefs[k];
    if (k === "sync" && prefs.sync) prefs.sharedColor = prefs.colors[zone];
  } else current()[k] = !current()[k];
  save();
  render();
}
document.addEventListener("click", (e) => {
  const b = e.target.closest("button,[data-zone]");
  if (!b) return;
  if (b.id === "tuneDraft") return tuneDraft();
  if (live && ["insertPoint", "deletePoint"].includes(b.id))
    return changePoints(b.id === "insertPoint");
  if (b.id === "resetDraft") {
    draftsForFan(true)[editing] = defaultDraft(editing);
    tuneNote = "";
    save();
    render();
    return;
  }
  if (b.id === "restoreLight") return toggleKey("light");
  const d = b.dataset;
  if ("zone" in d) return selectZone(+d.zone);
  if ("profile" in d) return setProfile(+d.profile);
  if (d.toggle) return toggleKey(d.toggle);
  if ("page" in d) page = +d.page;
  else if ("span" in d) span = +d.span;
  else if ("channel" in d) {
    channel = +d.channel;
    page = 1;
  } else if (b.id === "reset")
    prefs.configs[prefs.profile][channel] = Engine.defaults(prefs.profile)[
      channel
    ];
  else if (b.id === "export") return exportCsv();
  else if (b.id === "panic") {
    panic = !panic;
    if (panic)
      states = Engine.channels.map((ch, i) =>
        Engine.control(ch, current(), states[i], values(), 1, true),
      );
  } else if ("live" in d && live !== !!+d.live) {
    if (
      logs.length &&
      !confirm("Очистить буфер телеметрии и сменить источник?")
    )
      return;
    recording = false;
    send({ type: "stop" });
    manualLight = false;
    live = !!+d.live;
    startHardware();
    logs = [];
    panic = false;
    seed();
    step(1);
  } else return;
  save();
  render();
});
document.addEventListener("input", ({ target: b }) => {
  if (b.hasAttribute("data-speed"))
    return movePoint(+b.dataset.speed, b.valueAsNumber);
  if (b.id === "draftFan") {
    draftFan = b.value;
    tuneNote = "";
    render();
    return;
  }
  if (b.id === "draftProfile") {
    tuneNote = "";
    editing = +b.value;
    render();
    return;
  }
  const key = b.dataset.field;
  if (key) {
    (key === "brightness"
      ? prefs
      : live
        ? draftsForFan(true)[editing]
        : current())[key] = +b.value;
    b.style.setProperty(
      "--pct",
      (100 * (b.value - b.min)) / (b.max - b.min) + "%",
    );
    b.parentNode.querySelector("output").textContent = b.value + b.dataset.unit;
    if ($("#curve")) curve();
  } else if (b.id === "color") {
    if (prefs.sync) prefs.sharedColor = b.value;
    else prefs.colors[zone] = b.value;
    all("[data-output]").forEach((el) => {
      el.value = outputColor(
        rgb.mappings[+el.dataset.output][+el.dataset.index],
      );
    });
    all(".zoneList i").forEach(
      (el, i) => (el.style.background = outputColor(i)),
    );
  } else if (b.id === "fadeMs") prefs.fadeMs = +b.value;
  else if (b.id === "fx") {
    prefs.effect = +b.value;
    $("#spectrumHint").hidden = prefs.effect !== 2;
  } else if (b.id === "fault") fault = +b.value;
  else return;
  save();
  paintLight();
});
host?.addEventListener("message", ({ data }) => {
  hardwareMessage(data);
  if (data.type === "logError") {
    if (!logError) send({ type: "stop" });
    recording = false;
    logError = true;
    render();
  }
  if (data.type === "sensors" && live) {
    if (!(data.temps[0] >= 1 && data.temps[0] <= 150)) data.temps[0] = null;
    readings = data;
    received = performance.now();
  }
  if (data.type === "profile") setProfile(data.index);
  if (data.type === "light") toggleKey("light");
  if (data.type === "fullscreen") full = data.active;
});
document.addEventListener(
  "fullscreenchange",
  () => (full = !!document.fullscreenElement),
);
window.addEventListener("resize", () => {
  if ($("#chart")) plot();
});
startHardware();
seed();
step(1);
render();
setInterval(() => {
  const now = performance.now();
  step((now - last) / 1000);
  last = now;
  refresh();
}, 1000);

if (host) {
  function nextRgbFrame() {
    rgbFrame();
    setTimeout(
      nextRgbFrame,
      rgb.enabled && (rgb.transition || rgb.playing) ? 40 : 125,
    );
  }
  nextRgbFrame();
}
