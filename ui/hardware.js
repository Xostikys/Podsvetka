"use strict";
// Real outputs require explicit activation in this window. Never reuse server
// device indices after a rescan, and never write while viewing the simulator.
let usage = {},
  machine = {},
  wmiIssue = "",
  fanState = { names: [] };
let rgb = {};
function startHardware() {
  rgb = { devices: [], mappings: [], busy: false, enabled: false, status: "" };
  wmiIssue = "";
  send({ type: "source", live });
  if (live) {
    send({ type: "hardware" });
    scanRgb();
  }
}
function scanRgb() {
  rgb = {
    devices: [],
    mappings: [],
    busy: true,
    enabled: false,
    status: "Поиск устройств OpenRGB…",
  };
  send({ type: "rgbScan" });
}
function zoneIndex(kind, name) {
  if (/argb|jrainbow|add_gen|d_led|fan|header|strip|jargb/i.test(name))
    return 0;
  return { 0: 4, 1: 2, 2: 3, 3: 1, 4: 0, 15: 0 }[kind] ?? 5;
}
function hardwareMessage(data) {
  if (!live) return;
  switch (data.type) {
    case "load":
      usage = data;
      paintUsage();
      return;
    case "wmiError":
      wmiIssue = data.reason;
      return;
    case "sensors":
      wmiIssue = "";
      return;
    case "machine":
      machine = data;
      break;
    case "fans":
      fanState = data;
      break;
    case "rgbDevices":
      rgb.busy = false;
      rgb.devices = data.devices;
      rgb.mappings = data.devices.map((d) =>
        d.zones.map((z) => zoneIndex(d.kind, z.name)),
      );
      rgb.selected = data.devices.map((d) => d.zones.length > 0);
      rgb.status = !rgb.devices.length
        ? "OpenRGB подключён, устройства не найдены."
        : rgb.selected.some(Boolean)
          ? "Найдено устройств: " +
            rgb.devices.length +
            ". Проверьте зоны и нажмите «Применить»."
          : "Нет доступных светодиодов или совместимых режимов. Проверьте настройки OpenRGB.";
      break;
    case "rgbAck":
      rgb.busy = false;
      if ($("#scan")) $("#scan").disabled = rgb.enabled;
      if (data.action === "rgbApply" && rgb.enabled && rgb.verifying) {
        rgb.status = "OpenRGB подтвердил цвет";
        updateHardwareStatus();
      }
      return;
    case "rgbError":
      rgb = {
        devices: [],
        mappings: [],
        busy: false,
        enabled: false,
        status: data.reason,
      };
      break;
    default:
      return;
  }
  if (
    (page === 2 && data.type.startsWith("rgb")) ||
    (page === 1 && data.type === "fans") ||
    (page === 3 && data.type === "machine")
  )
    render();
  else updateHardwareStatus();
}
function paintUsage() {
  if ($("#cpuLoad"))
    $("#cpuLoad").textContent = "CPU " + number(usage.cpu) + "%";
  if ($("#ramLoad"))
    $("#ramLoad").textContent = "RAM " + number(usage.ram) + "%";
}
function updateHardwareStatus() {
  paintUsage();
  if (!live) return;
  if ($("#rgbInfo"))
    $("#rgbInfo").textContent = rgb.enabled
      ? "OpenRGB включён"
      : rgb.devices.length
        ? "OpenRGB · Настроить"
        : "Подключить OpenRGB";
  const status = $("#rgbStatus");
  if (status) status.textContent = rgb.status;
  const summary = $("#devices");
  if (summary)
    summary.textContent =
      [machine.board, machine.gpu].filter(Boolean).join("  ·  ") ||
      "Оборудование Windows";
  if ($("#fanInfo"))
    $("#fanInfo").title = $("#fanInfo").textContent =
      fanState.note ||
      (fanState.enabled
        ? "Fan Control подключён"
        : fanState.found
          ? "Найден Fan Control · Подключить"
          : "Подключить Fan Control");
}
function hardwareStrip() {
  if (!live)
    return '<div class="simNote">Симуляция · Настройки не передаются на ПК.</div>';
  return `<div class="hwStrip">
    <button data-page="3">${icon("pc-case")}<span id="devices"></span></button>
    <button data-page="1">${icon("fan")}<span id="fanInfo"></span></button>
    <button data-page="2">${icon("lightbulb")}<span id="rgbInfo"></span></button>
  </div>`;
}
function hardwareLights() {
  const controls = rgb.devices
    .map(
      (d, i) => `<div class="rgbDevice">
    <label><input type="checkbox" data-controller="${i}" ${rgb.selected[i] ? "checked" : ""} ${!d.zones.length || rgb.enabled ? "disabled" : ""}> ${escapeHtml(d.name)} · ${escapeHtml(d.mode || "Нет режима")} ${d.animated ? "" : "· без анимации"}</label>
    ${
      !d.zones.length
        ? "<p>Нет доступных светодиодов или совместимого режима</p>"
        : d.zones
            .map(
              (
                z,
                j,
              ) => `<label class="row"><span>${escapeHtml(z.name)} · ${z.count} LED</span>
      <select aria-label="Зона ${i + 1}.${j + 1}" data-map="${i}" data-index="${j}" ${rgb.enabled || !rgb.selected[i] ? "disabled" : ""}>
      ${zones.map((name, k) => `<option value="${k}" ${rgb.mappings[i][j] === k ? "selected" : ""}>${name}</option>`).join("")}</select></label>`,
            )
            .join("")
    }
    </div>`,
    )
    .join("");
  return `<article class="connection"><div class="row"><h2>OpenRGB · Этот ПК</h2>
    <button class="link" id="scan" ${rgb.enabled || rgb.busy ? "disabled" : ""}>${icon("rotate-ccw", 15)} Повторить поиск</button></div>
    <p id="rgbStatus" role="status"></p>
    ${controls || "<p>Откройте OpenRGB → SDK Server → Start Server. Если устройства нет в самом OpenRGB, проверьте его совместимость и подключение хаба.</p>"}
    ${
      controls
        ? `<button id="applyRgb" class="wide" ${!rgb.selected.some(Boolean) ? "disabled" : ""}>${rgb.enabled ? "Остановить синхронизацию" : "Применить к выбранным устройствам"}</button>
    <p>${rgb.enabled ? "Изменения передаются сразу. При остановке последний цвет останется на устройствах." : "После применения будут передаваться цвета, яркость, эффекты и отключение света. Зоны определены приблизительно, проверьте назначения."}</p>`
        : ""
    }
  </article>`;
}
function hardwareFans() {
  return `<div class="split"><article><div class="row"><h2>Fan Control</h2>
    <button class="link" data-fan="fanConnect">${fanState.enabled ? "Отключить" : "Подключить"}</button></div>
    <p>${escapeHtml(fanState.note || (fanState.found ? "Fan Control обнаружен на ПК." : "Откройте Fan Control или выберите FanControl.exe при подключении."))}</p>
    <p>Проверьте охлаждение в Fan Control и сохраните конфигурации для этого ПК. Привяжите их к кнопкам профилей. Для применения нажмите нужный профиль вверху или в трее.</p>
    ${Engine.profiles
      .map(
        (
          profile,
          i,
        ) => `<div class="row setting"><strong>${profile}</strong><button class="link bind" data-fan="fanBind" data-index="${i}" ${fanState.enabled ? "" : "disabled"}>${escapeHtml(fanState.names[i] || "Выбрать JSON")}</button>
      ${fanState.names[i] && fanState.enabled ? `<button data-index="${i}" data-fan="fanClear" aria-label="Убрать привязку">${icon("x", 14)}</button>` : ""}</div>`,
      )
      .join("")}
    <p>Кривые симуляции не передаются. Не отключайте помпу СЖО. Fan Control продолжает работу после отключения связи.</p>
    </article><article><h2>Показания LibreHardwareMonitor</h2><p>Только чтение. Включайте один источник управления для каждого контроллера.</p><div id="fans"></div></article></div>`;
}
function rgbFrame() {
  if (!live || rgb.busy || !rgb.devices.length) return;
  const now = performance.now();
  if (!rgb.enabled) {
    if (now - (rgb.checked ?? 0) > 5000) checkRgb(now);
    return;
  }
  const level = lightReason() ? 0 : prefs.brightness / 100;
  const key = JSON.stringify([level, prefs.effect, prefs.colors]);
  const verify = rgb.key !== key;
  if (
    !verify &&
    (!level ||
      prefs.effect === 0 ||
      !rgb.devices.some((d, i) => d.animated && rgb.selected[i]))
  ) {
    if (now - rgb.checked > 5000) checkRgb(now);
    return;
  }
  const scale =
    prefs.effect === 1
      ? level * (0.56 + 0.44 * Math.cos((now * Math.PI) / 3000))
      : level;
  const palette = (animated) =>
    prefs.colors.map((hex) => {
      const v = parseInt(hex.slice(1), 16);
      const channels = [v >> 16, (v >> 8) & 255, v & 255];
      return channels.reduce((color, value, i) => {
        const component =
          animated && prefs.effect === 2
            ? 127.5 *
              (1 + Math.cos((now * Math.PI) / 4000 - (i * 2 * Math.PI) / 3))
            : value;
        return color * 256 + Math.round(component * (animated ? scale : level));
      }, 0);
    });
  const animated = palette(true),
    steady = palette(false);
  rgb.busy = true;
  rgb.key = key;
  rgb.verifying = verify;
  rgb.checked = now;
  send({
    type: "rgbApply",
    verify,
    colors: rgb.mappings.map((map, i) =>
      rgb.selected[i]
        ? map.map((k) => (rgb.devices[i].animated ? animated : steady)[k])
        : [],
    ),
  });
}
function checkRgb(now) {
  rgb.busy = true;
  rgb.checked = now;
  send({ type: "rgbCheck" });
}
document.addEventListener("click", (e) => {
  const button = e.target.closest("button");
  if (!button || !live) return;
  if (button.id === "diagnostics") {
    const report = [
      "Podsvetka · диагностика оборудования",
      "Плата: " + (machine.board || "—"),
      "CPU: " + (machine.cpu || "—"),
      "GPU: " + (machine.gpu || "—"),
      "LibreHardwareMonitor: " +
        (fresh() ? "подключён" : wmiIssue || "нет данных"),
      "Доступные температуры: " +
        (fresh()
          ? probes
              .filter((_, i) => Number.isFinite(readings.temps[i]))
              .map((p) => p[1])
              .join(", ")
          : "—"),
      "Датчиков RPM: " + (fresh() ? readings.fans.length : 0),
      "Fan Control: " +
        (fanState.enabled
          ? "подключён"
          : fanState.found
            ? "найден"
            : "не подключён"),
      "OpenRGB: " + rgb.status,
      ...rgb.devices.map((d) =>
        [
          d.name,
          d.mode || "—",
          ...d.zones.map((z) => z.name + " (" + z.count + " LED)"),
        ].join(" · "),
      ),
    ];
    download("podsvetka-devices.txt", report.join("\r\n"), "text/plain");
  }
  if (button.dataset.fan)
    send({
      type: button.dataset.fan,
      index: Number(button.dataset.index ?? 0),
    });
  if (button.id === "scan") {
    scanRgb();
    render();
  }
  if (button.id === "applyRgb") {
    rgb.enabled = !rgb.enabled;
    rgb.key = null;
    rgb.status = rgb.enabled
      ? "Передача в OpenRGB…"
      : "Синхронизация остановлена. Последний цвет сохранён.";
    render();
    rgbFrame();
  }
});
document.addEventListener("change", ({ target }) => {
  const d = target.dataset;
  if (!live || rgb.enabled) return;
  if ("controller" in d) {
    rgb.selected[+d.controller] = target.checked;
    render();
  }
  if ("map" in d) rgb.mappings[+d.map][+d.index] = +target.value;
});
