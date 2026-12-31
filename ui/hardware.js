"use strict";
// Real outputs require explicit activation in this window. Never reuse server
// device indices after a rescan, and never write while viewing the simulator.
let usage = {},
  machine = {},
  sensorIssue = "",
  fanState = { names: [] };
let rgb = {},
  packages = {},
  retryUntil = 0;
function startHardware() {
  rgb = { devices: [], mappings: [], busy: false, enabled: false, status: "" };
  sensorIssue = "";
  retryUntil = 0;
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
  if (/pump|помп/i.test(name)) return 6;
  if (kind === 2) return 3;
  if (/argb|jrainbow|add_gen|d_led|fan|header|strip|jargb/i.test(name))
    return 0;
  return { 0: 4, 1: 2, 2: 3, 3: 1, 4: 0, 15: 0 }[kind] ?? 5;
}
// A binding is either a schematic group index or an independent RGB colour.
// Do not persist SDK indices, device selection or ambiguous device identities.
function bindOutputs(devices) {
  const keys = devices.map((d) =>
    JSON.stringify([d.kind, d.name, d.mode, d.zones]),
  );
  rgb.keys = keys.map((k) =>
    keys.indexOf(k) === keys.lastIndexOf(k) ? k : null,
  );
  return devices.map((d, i) => {
    const saved = rgb.keys[i] && prefs.outputs?.[rgb.keys[i]];
    return d.zones.map((z, j) => {
      const v = saved?.[j];
      if (
        (Number.isInteger(v) && v >= 0 && v < zones.length) ||
        (typeof v === "string" && /^#[0-9a-f]{6}$/i.test(v))
      )
        return v;
      return zoneIndex(d.kind, z.name);
    });
  });
}
function outputColor(binding) {
  if (prefs.sync) return prefs.sharedColor ?? prefs.colors[0];
  return typeof binding === "string" ? binding : prefs.colors[binding];
}
function setBinding(i, j, value) {
  rgb.mappings[i][j] = value;
  if (rgb.keys[i]) {
    prefs.outputs ??= {};
    prefs.outputs[rgb.keys[i]] = rgb.mappings[i];
    save();
  }
  render();
  rgbFrame();
}
function mappedLevels(k) {
  const matches = [];
  rgb.mappings.forEach((map, i) => {
    if (rgb.selected[i])
      map.forEach((binding, j) => {
        if (binding === k) matches.push([i, j]);
      });
  });
  return matches;
}
function groupLevels() {
  return mappedLevels(zone)
    .map(([i, j]) => {
      const device = rgb.devices[i];
      return levelSlider(
        i,
        j,
        escapeHtml(device.name + " · " + device.zones[j].name),
      );
    })
    .join("");
}
function groupHint() {
  if (!live || !rgb.devices.length) return "";
  if (prefs.sync)
    return "Общий цвет для всех выбранных выходов. Отключите синхронизацию, чтобы вернуть отдельные цвета.";
  const targets = [];
  rgb.devices.forEach((d, i) => {
    if (rgb.selected[i])
      d.zones.forEach((z, j) => {
        if (rgb.mappings[i][j] === zone) targets.push(d.name + " · " + z.name);
      });
  });
  return targets.length
    ? escapeHtml(targets.join(", "))
    : "Только схема. Назначьте эту группу выходу OpenRGB выше.";
}
function hardwareMessage(data) {
  if (!live) return;
  switch (data.type) {
    case "packages":
      packages = data;
      render();
      return;
    case "configured":
      if (!rgb.enabled) scanRgb();
      render();
      return;
    case "rgbStarting":
      retryUntil = Date.now() + 25000;
      rgb.status = "Запуск OpenRGB… Ожидаю SDK Server.";
      rgb.busy = true;
      updateHardwareStatus();
      return;
    case "load":
      usage = data;
      paintUsage();
      return;
    case "accessError":
      alert(
        "Расширенный доступ не получен. Возвращаю обычный режим чтения датчиков.",
      );
      return;
    case "sensorError":
      sensorIssue = data.reason;
      return;
    case "sensors":
      sensorIssue = "";
      return;
    case "machine":
      machine = data;
      break;
    case "fans":
      fanState = data;
      if (page !== 1) render();
      break;
    case "rgbDevices":
      retryUntil = 0;
      rgb.busy = false;
      rgb.devices = data.devices;
      rgb.mappings = bindOutputs(data.devices);
      rgb.levels = data.devices.map((d, i) =>
        d.zones.map((_, j) => {
          const saved = rgb.keys[i]
            ? prefs.outputLevels?.[rgb.keys[i]]?.[j]
            : null;
          return Number.isInteger(saved) && saved >= 0 && saved <= 100
            ? saved
            : 100;
        }),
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
        rgb.status = rgb.dark
          ? "OpenRGB подтвердил выключение света"
          : "OpenRGB подтвердил цвет";
        updateHardwareStatus();
      }
      return;
    case "rgbError":
      if (Date.now() < retryUntil) {
        rgb.status = "Ожидаю OpenRGB… Завершите настройку в его окне.";
        rgb.busy = true;
        updateHardwareStatus();
        return;
      }
      retryUntil = 0;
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
      (fanState.auto
        ? "Авто · запрос " + Engine.profiles[fanState.requested]
        : "") ||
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
    <button data-components>${icon("settings-2")}Компоненты</button>
    <button data-page="1">${icon("fan")}<span id="fanInfo"></span></button>
    <button data-page="2">${icon("lightbulb")}<span id="rgbInfo"></span></button>
  </div>`;
}
function levelSlider(i, j, title) {
  const percent = rgb.levels[i][j];
  return `      <label class="range outputLevel"><span class="row">Яркость · ${title}<output>${percent}%</output></span>
      <input type="range" min="0" max="100" value="${percent}" data-level="${i}" data-index="${j}" aria-label="Яркость выхода ${i + 1}.${j + 1}" style="--pct:${percent}%" ${!rgb.selected[i] ? "disabled" : ""}></label>`;
}
function hardwareLights() {
  const controls = rgb.devices
    .map(
      (d, i) => `<div class="rgbDevice">
    <label><input type="checkbox" data-controller="${i}" ${rgb.selected[i] ? "checked" : ""} ${!d.zones.length || rgb.enabled ? "disabled" : ""}> ${escapeHtml(d.name)} · ${escapeHtml(d.mode || "Нет режима")} ${d.animated ? "· плавные переходы" : "· без анимации"}</label>
    ${
      !d.zones.length
        ? "<p>Нет доступных светодиодов или совместимого режима</p>"
        : d.zones
            .map((z, j) => {
              const binding = rgb.mappings[i][j];
              const disabled = prefs.sync || !rgb.selected[i] ? "disabled" : "";
              return `<div class="row outputRow"><span>${escapeHtml(z.name)} · ${z.count} LED</span>
      <select aria-label="Зона ${i + 1}.${j + 1}" data-map="${i}" data-index="${j}" ${disabled}>
      <option value="custom" ${typeof binding === "string" ? "selected" : ""}>Свой цвет</option>
      ${zones.map((name, k) => `<option value="${k}" ${binding === k ? "selected" : ""}>${name}</option>`).join("")}</select>
      <input type="color" aria-label="Цвет выхода ${i + 1}.${j + 1}" data-output="${i}" data-index="${j}" value="${outputColor(binding)}" ${disabled}></div>
      ${levelSlider(i, j, "выход " + (i + 1) + "." + (j + 1))}`;
            })
            .join("")
    }
    </div>`,
    )
    .join("");
  return `<article class="connection"><div class="row"><h2>OpenRGB · Этот ПК</h2>
    <button class="link" id="scan" ${rgb.enabled || rgb.busy ? "disabled" : ""}>${icon("rotate-ccw", 15)} Повторить поиск</button></div>
    <p id="rgbStatus" role="status"></p>
    ${!controls && !rgb.busy ? (packages.rgb ? '<button class="wide" id="startRgb">Запустить OpenRGB с локальным сервером</button>' : '<button class="wide" data-components>Установить OpenRGB</button>') : ""}
    <p id="lightWarn"></p>
    ${controls ? `<p>${prefs.sync ? "Для отдельных цветов отключите синхронизацию зон ниже." : "Нажмите цвет справа от выхода, чтобы задать ему свой цвет. Выберите группу в списке, чтобы вернуть связь со схемой."} Один выход управляет всеми подключёнными к нему светодиодами вместе.</p>` : ""}
    ${controls ? "<p>Яркость каждого выхода задаётся в процентах от общей. Для полного диапазона установите общую яркость на 100%.</p>" : ""}
    ${controls || "<p>Если OpenRGB уже запущен, включите в нём SDK Server → Start Server. Проверьте обнаруженные устройства и подключение хаба.</p>"}
    ${
      controls
        ? `<button id="applyRgb" class="wide" ${!rgb.selected.some(Boolean) ? "disabled" : ""}>${rgb.enabled ? "Остановить синхронизацию" : "Применить к выбранным устройствам"}</button>
    <p>${rgb.enabled ? "Изменения передаются сразу. При остановке последний цвет останется на устройствах." : "После применения будут передаваться цвета, яркость, эффекты и отключение света. Зоны определены приблизительно, проверьте назначения."}</p>`
        : ""
    }
  </article>`;
}
let pumpOpen = false;
function pumpPanel() {
  return `<button class="wide" id="pumpPanel" aria-expanded="${pumpOpen}">Помпа СЖО · <span id="pumpSpeed"></span></button>
    ${
      pumpOpen
        ? `<label class="row setting">Датчик помпы<select id="pumpSource" aria-label="Датчик помпы"></select></label>
    <p>Выберите подтверждённый разъём помпы по инструкции платы. Только мониторинг. Если обороты не видны, проверьте доступ к датчикам и подключение тахометра.</p>
    <button class="link" data-zone="6">Подсветка помпы</button>`
        : ""
    }`;
}
function refreshPump() {
  if (!$("#pumpSpeed")) return;
  const list = fresh() ? readings.fans : [];
  const fan = list.find((f) => f.id === prefs.pump);
  $("#pumpSpeed").textContent = fan
    ? number(fan.rpm) + " RPM"
    : prefs.pump
      ? "Нет данных"
      : "Выбрать датчик";
  const select = $("#pumpSource");
  if (!select) return;
  const keys = JSON.stringify(list.map((f) => [f.id, f.name]));
  if (select.dataset.keys !== keys) {
    select.dataset.keys = keys;
    select.replaceChildren(
      new Option("Не назначен", ""),
      ...list.map((f) => new Option(f.name + " · " + f.id, f.id)),
    );
    select.value = fan?.id ?? "";
  }
}
function autoPanel() {
  const limit = fanState.threshold ?? prefs.fanLimit ?? 65;
  const gpu = fanState.gpuOnly ?? prefs.gpuOnly ?? false;
  const locked = fanState.auto ? "disabled" : "";
  return `<article class="connection"><div class="row"><h2>Автоматическое охлаждение</h2><strong>${fanState.auto ? "Запрошен профиль «" + Engine.profiles[fanState.requested] + "»" : "Выключено"}</strong></div>
    <p>При нагреве включается «Игры». После 20 секунд ниже порога на 5 °C возвращается «Баланс». Обороты внутри профилей регулирует Fan Control.</p>
    <div class="row setting">Источник<select id="autoSource" aria-label="Источник температуры" ${locked}><option value="both">Максимум CPU и GPU</option><option value="gpu" ${gpu ? "selected" : ""}>Только GPU</option></select></div>
    <label class="range"><span class="row">Порог усиления<output>${limit} °C</output></span><input type="range" min="45" max="75" id="autoLimit" value="${limit}" style="--pct:${((limit - 45) / 30) * 100}%" ${locked}></label>
    <p id="autoReading"></p>
    ${
      fanState.auto
        ? ""
        : fanState.enabled
          ? `<button class="wide" id="generateFans">Создать 4 профиля автоматически</button>
    <p>Кривые из редактора заменят привязки всех четырёх профилей. Используем последнюю исходную конфигурацию Fan Control и калибровку вентиляторов платы. Отметьте все нужные вентиляторы. Индивидуальные кривые имеют приоритет над общей. Для помпы сохраните отдельную привязку RPM ниже.</p>`
          : '<button class="wide" data-fan="fanConnect">Подключить Fan Control для создания профилей</button>'
    }
    ${fanState.note ? `<p role="status">${escapeHtml(fanState.note)}</p>` : ""}
    ${fanState.ready ? "" : "<p>Авто станет доступно после назначения профилей «Баланс» и «Игры».</p>"}
    <button class="wide" id="autoSwitch" ${!fanState.ready && !fanState.auto ? "disabled" : ""}>${fanState.auto ? "Выключить авто" : "Включить авто"}</button>
    <p>При потере данных запрашивается «Игры» и авто отключается. Обе кривые должны защищать ПК самостоятельно. При выборе GPU охлаждение CPU должно работать независимо.</p>
    </article>`;
}
function hardwareFans() {
  const options = fanState.options || [];
  const steps = fanState.auto
    ? "<p>Для смены конфигураций выключите авто. Верхние кнопки меняют только профиль приложения.</p>"
    : fanState.enabled
      ? `<p>При первом запуске Fan Control сопоставьте регуляторы и датчики RPM, откалибруйте вентиляторы и сохраните конфигурацию. Кривые создаются кнопкой выше. Применяйте профили кнопками вверху или в трее.</p>
       <button class="wide" data-fan="fanOpen">Открыть Fan Control</button>
       <button class="link" data-fan="fanRefresh">Обновить список</button>
       ${Engine.profiles
         .map(
           (profile, i) => `<div class="row setting"><strong>${profile}</strong>
       ${
         options.length
           ? `<select aria-label="${profile}" data-choice="${i}"><option value="">Не назначено</option>
       ${options.map((file, j) => `<option value="${j}" ${fanState.names[i] === file ? "selected" : ""}>${escapeHtml(file)}</option>`).join("")}</select>`
           : `<button class="link bind" data-fan="fanBind" data-index="${i}">${escapeHtml(fanState.names[i] || "Выбрать файл")}</button>`
       }
       </div>`,
         )
         .join("")}`
      : `<p>Fan Control управляет оборотами. При первом запуске проверьте соответствие вентиляторов и датчиков, затем сохраните профили для этого ПК.</p>
       ${!fanState.found ? '<button class="wide" data-components>Установить Fan Control</button>' : ""}
       <button class="wide" data-fan="fanConnect">${fanState.found ? "Подключить Fan Control" : "Выбрать установленный FanControl.exe"}</button>`;
  return `${autoPanel()}<div class="split"><article><div class="row"><h2>Охлаждение · Fan Control</h2>
    ${fanState.enabled && !fanState.auto ? '<button class="link" data-fan="fanConnect">Отключить</button>' : ""}</div>
    ${steps}
    <p>Не отключайте помпу СЖО. Fan Control продолжает работу после отключения связи. Кривые симуляции не передаются.</p>
    </article><article><h2>Обороты вентиляторов</h2>${pumpPanel()}<p>Данные встроенной библиотеки LibreHardwareMonitor. Некоторые датчики требуют драйвер PawnIO и разрешение Windows.</p><div id="fans"></div>
    ${sensorButton()}<h2>Все температуры</h2><p id="rawTemps"></p></article></div>`;
}
function sensorButton() {
  return packages.pawn
    ? '<button class="wide" data-sensors>Расширенный доступ к датчикам (UAC)</button>'
    : '<button class="wide" data-components>Проверить драйвер PawnIO</button>';
}
setInterval(() => {
  if (!live || !retryUntil) return;
  retryUntil = Date.now() < retryUntil ? retryUntil : 0;
  send({ type: "rgbScan" });
}, 2500);
function rgbFrame() {
  if (!live || rgb.busy || !rgb.devices.length) return;
  const now = performance.now();
  if (!rgb.enabled) {
    if (now - (rgb.checked ?? 0) > 5000) checkRgb(now);
    return;
  }
  const level = lightReason() ? 0 : prefs.brightness / 100;
  const outputs = rgb.mappings.map((map, i) =>
    rgb.selected[i]
      ? map.map((binding, j) => [outputColor(binding), rgb.levels[i][j]])
      : [],
  );
  const key = JSON.stringify([level, prefs.effect, outputs]);
  const direct = rgb.devices.some((d, i) => d.animated && rgb.selected[i]);
  const changed = rgb.key !== key;
  if (changed) {
    // Retarget from the last transmitted frame, including a partially completed fade.
    // A moving slider changes the target on every frame. Carry elapsed time
    // forward so the lights follow the drag instead of waiting for release.
    const elapsed = rgb.transition ? Math.min(80, now - rgb.checked) : 0;
    rgb.transition =
      rgb.key && direct && prefs.fadeMs
        ? { from: rgb.sent, wave: rgb.waveDepth, start: now - elapsed }
        : null;
    rgb.key = key;
  }
  rgb.playing = !!level && prefs.effect !== 0 && direct;
  if (!changed && !rgb.transition && !rgb.playing) {
    if (now - rgb.checked > 5000) checkRgb(now);
    return;
  }
  const fade = rgb.transition;
  const t =
    !fade || !prefs.fadeMs ? 1 : Math.min(1, (now - fade.start) / prefs.fadeMs);
  const verify = t === 1 && (changed || !!fade);
  const mix = (from, to) => Math.round(from + (to - from) * t);
  if (t === 1) rgb.transition = null;
  const wave = rgb.playing && prefs.effect === 3 ? 100 : 0;
  rgb.waveDepth = fade ? mix(fade.wave, wave) : wave;
  const scale =
    prefs.effect === 1
      ? level * (0.56 + 0.44 * Math.cos((now * Math.PI) / 3000))
      : level;
  const encode = ([hex, percent], animated) => {
    const v = parseInt(hex.slice(1), 16);
    const channels = [v >> 16, (v >> 8) & 255, v & 255];
    return channels.reduce((color, value, i) => {
      const component =
        animated && prefs.effect === 2
          ? 127.5 *
            (1 + Math.cos((now * Math.PI) / 4000 - (i * 2 * Math.PI) / 3))
          : value;
      return (
        color * 256 +
        Math.round((component * (animated ? scale : level) * percent) / 100)
      );
    }, 0);
  };
  rgb.sent = outputs.map((map, i) =>
    map.map((entry, j) => {
      const animated = rgb.devices[i].animated;
      const goal = encode(entry, animated);
      if (!fade || t === 1) return goal;
      const from = fade.from[i][j];
      if (!animated) return from;
      return [16, 8, 0].reduce(
        (value, shift) =>
          value * 256 + mix((from >> shift) & 255, (goal >> shift) & 255),
        0,
      );
    }),
  );
  rgb.busy = true;
  rgb.verifying = verify;
  rgb.dark =
    level === 0 || outputs.every((map) => map.every(([, pct]) => !pct));
  rgb.checked = now;
  if (changed && fade) {
    rgb.status = "Плавный переход…";
    updateHardwareStatus();
  }
  send({
    type: "rgbApply",
    verify,
    colors: rgb.sent,
    waveDepth: rgb.waveDepth,
    wavePhase: (now % 3200) / 3200,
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
  if (button.id === "pumpPanel") {
    pumpOpen = !pumpOpen;
    render();
  }
  if (button.id === "generateFans")
    send({
      type: "fanGenerate",
      index: 0,
      choice: prefs.pump || null,
      curves: {
        common: prefs.drafts,
        individual: prefs.byFan,
        selected: draftFan,
      },
    });
  if (button.id === "autoSwitch")
    send({
      type: fanState.auto ? "fanAutoStop" : "fanAuto",
      index: +($("#autoSource").value === "gpu"),
      choice: $("#autoLimit").value,
    });
  if (button.hasAttribute("data-components")) send({ type: "components" });
  if (button.hasAttribute("data-sensors")) send({ type: "sensorAccess" });
  if (button.id === "startRgb") {
    send({ type: "openRgb" });
  }
  if (button.id === "diagnostics") {
    const report = [
      "Podsvetka · диагностика оборудования",
      "Плата: " + (machine.board || "—"),
      "CPU: " + (machine.cpu || "—"),
      "GPU: " + (machine.gpu || "—"),
      "PawnIO: " + (packages.pawn ? "обнаружен" : "не обнаружен"),
      "LibreHardwareMonitor (встроенный): " +
        (fresh() ? "подключён" : sensorIssue || "нет данных"),
      "Доступные температуры: " +
        (fresh()
          ? probes
              .filter((_, i) => Number.isFinite(readings.temps[i]))
              .map((p) => p[1])
              .join(", ")
          : "—"),
      ...(fresh()
        ? [
            readings.elevated ? "Расширенный доступ" : "Обычный доступ",
            ...(readings.temperatures || []).map(
              (t) => t.id + " " + t.name + " " + t.value + " °C",
            ),
          ]
        : []),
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
    if (
      !rgb.enabled &&
      lightReason() &&
      !confirm(
        "Свет будет выключен на выбранных устройствах. Причина — " +
          lightReason() +
          ". Продолжить?",
      )
    )
      return;
    rgb.enabled = !rgb.enabled;
    rgb.key = null;
    rgb.transition = null;
    rgb.playing = false;
    rgb.status = rgb.enabled
      ? "Передача в OpenRGB…"
      : "Синхронизация остановлена. Последний цвет сохранён.";
    render();
    rgbFrame();
  }
});
document.addEventListener("input", ({ target }) => {
  if (live && target.id === "autoLimit") {
    prefs.fanLimit = target.valueAsNumber;
    target.style.setProperty("--pct", ((prefs.fanLimit - 45) / 30) * 100 + "%");
    target.parentNode.querySelector("output").textContent =
      prefs.fanLimit + " °C";
    save();
    return;
  }
  if (!live || !target.hasAttribute("data-level")) return;
  const i = +target.dataset.level,
    j = +target.dataset.index;
  if (!rgb.selected[i]) return;
  const value = target.valueAsNumber;
  rgb.levels[i][j] = value;
  all(`[data-level="${i}"][data-index="${j}"]`).forEach((control) => {
    control.value = value;
    control.style.setProperty("--pct", value + "%");
    control.parentNode.querySelector("output").textContent = value + "%";
  });
  paintLight();
  if (rgb.keys[i]) {
    prefs.outputLevels ??= {};
    prefs.outputLevels[rgb.keys[i]] = rgb.levels[i];
    save();
  }
});
document.addEventListener("change", ({ target }) => {
  const d = target.dataset;
  if (live && target.id === "pumpSource") {
    prefs.pump = target.value;
    if (draftFan && draftFan === prefs.pump) {
      draftFan = "";
      tuneNote = "";
      render();
    }
    save();
    refreshPump();
    return;
  }
  if (live && target.id === "autoSource") {
    prefs.gpuOnly = target.value === "gpu";
    save();
    return;
  }
  if (live && "choice" in d) {
    const file = fanState.options?.[target.value];
    send({
      type: file ? "fanChoose" : "fanClear",
      index: +d.choice,
      choice: file,
    });
    return;
  }
  if (!live) return;
  if (!rgb.enabled && "controller" in d) {
    rgb.selected[+d.controller] = target.checked;
    render();
  }
  if (prefs.sync || (!("map" in d) && !("output" in d))) return;
  const i = +(d.map ?? d.output),
    j = +d.index;
  if (!rgb.selected[i]) return;
  if ("output" in d) setBinding(i, j, target.value);
  else
    setBinding(
      i,
      j,
      target.value === "custom"
        ? outputColor(rgb.mappings[i][j])
        : +target.value,
    );
});
