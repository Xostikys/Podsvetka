"use strict";
const zones = [
  "Вентиляторы",
  "Процессор",
  "Оперативная память",
  "Видеокарта",
  "Материнская плата",
  "Периферия",
  "Помпа СЖО",
];
function tower() {
  const repeat = (n, fn) => Array.from({ length: n }, (_, i) => fn(i)).join("");
  const rotor = (
    x,
    y,
    r,
  ) => `<g transform="translate(${x} ${y}) scale(${r / 40})">
    <rect x="-43" y="-43" width="86" height="86" rx="10" fill="#12151d" stroke="#424856"/>
    <circle r="39" fill="#0b1017" stroke="#020308" stroke-width="4"/>
    <g class="led">${repeat(9, (i) => `<path transform="rotate(${i * 40})" d="M-5-7 Q-22-25 -5-36 Q6-37 14-32 Q0-22 5-7Z" fill="currentColor" opacity=".29"/>`)}</g>
    <circle r="36" class="led glow" fill="none" stroke="currentColor" stroke-width="3.8"/>
    <circle r="34" class="led" fill="none" stroke="currentColor"/>
    <circle r="11" fill="url(#metal)" stroke="#555969"/><circle r="7" fill="#171c24"/>
    <path d="M-4 0L0 -4L4 0L0 4Z" class="led" fill="currentColor"/>
    ${repeat(4, (i) => `<circle transform="rotate(${90 * i})" cx="37" cy="37" r="2" fill="#505461"/>`)}
  </g>`;
  const zone = (i, body) =>
    `<g class="zone" data-zone="${i}" tabindex="0" role="button" aria-label="${zones[i]}"><title>${zones[i]}</title>${body}</g>`;
  return `<svg class="tower" viewBox="0 0 370 385" xmlns="http://www.w3.org/2000/svg">
  <defs>
   <linearGradient id="metal" x2=".8" y2="1"><stop stop-color="#454b58"/><stop offset=".48" stop-color="#252a35"/><stop offset="1" stop-color="#0e1118"/></linearGradient>
   <pattern id="grid" width="5" height="5" patternUnits="userSpaceOnUse"><circle cx="2" cy="2" r="1.25" fill="#07090e"/></pattern>
   <radialGradient id="shadow"><stop stop-opacity=".85"/><stop offset="1" stop-opacity="0"/></radialGradient>
  </defs>
  <ellipse cx="187" cy="338" rx="183" ry="33" fill="url(#shadow)"/>
  <g stroke="#484f5e" stroke-linejoin="round">
    <path d="M35 44L122 12L335 42L248 74Z" fill="url(#metal)"/>
    <path d="M47 44L124 16L289 39L212 67Z" fill="url(#grid)" stroke="#10141c"/>
    <path d="M44 315v13l22 3v-12m151 24v13l25 4v-14m62-25v12l22-8v-12" fill="#0b0e13"/>
    <g transform="translate(35 44) skewY(8)">
      <rect width="213" height="275" rx="2" fill="#191d26"/>
      <rect x="7" y="7" width="198" height="257" fill="#0b0d12" stroke="#303442"/>
      <rect x="14" y="16" width="173" height="189" fill="#191e27" stroke="#252b38"/>
      ${zone(
        4,
        `<rect x="16" y="110" width="166" height="88" fill="url(#grid)"/>
        <path d="M168 24H181V190" stroke="currentColor" stroke-width="3" class="led glow" fill="none"/>
        ${repeat(7, (i) => `<rect x="${82 + i * 6}" y="29" width="3" height="22" fill="url(#metal)"/>`)}
        ${repeat(4, (i) => `<rect x="22" y="${174 + i * 7}" width="77" height="4" fill="url(#metal)"/>`)}`,
      )}
      ${zone(0, rotor(43, 63, 29))}
      ${zone(
        1,
        `<rect x="80" y="59" width="47" height="51" rx="9" fill="#131621"/>
        `,
      )}
      ${zone(
        6,
        `<circle cx="103" cy="84" r="19" fill="url(#metal)" stroke="currentColor" class="led glow" stroke-width="3"/>
        <path d="M95 87L103 74L111 87H106L103 82L100 87Z" fill="currentColor" stroke="none" class="led"/>`,
      )}
      ${zone(
        2,
        repeat(
          2,
          (
            i,
          ) => `<rect x="${136 + i * 13}" y="40" width="11" height="76" rx="2" fill="url(#metal)"/>
        <rect x="${139 + i * 13}" y="43" width="5" height="65" rx="2" fill="currentColor" stroke="none" class="led glow"/>`,
        ),
      )}
      <path d="M101 104C106 139 192 137 190 44M92 104C95 148 201 138 198 47" fill="none" stroke="#07090e" stroke-width="7"/>
      ${zone(
        3,
        `<rect x="13" y="133" width="172" height="35" rx="3" fill="url(#metal)"/>
        <rect x="17" y="137" width="164" height="6" fill="url(#grid)" stroke="none"/>
        <path d="M18 162H124L140 149H180" class="led glow" fill="none" stroke="currentColor" stroke-width="3"/>
        <text x="29" y="155" stroke="none" fill="#e1e4eb" font-size="9" font-weight="800" letter-spacing="2">GPU</text>`,
      )}
      <rect x="8" y="207" width="196" height="56" fill="url(#metal)"/>
      <rect x="14" y="213" width="184" height="42" stroke="none" fill="url(#grid)"/>
      ${zone(5, '<path d="M13 265H199" stroke="currentColor" stroke-width="4" class="led glow"/>')}
      ${repeat(4, (i) => `<circle cx="${i % 2 ? 209 : 4}" cy="${i < 2 ? 5 : 270}" r="2" fill="#090a0d"/>`)}
    </g>
    <g transform="translate(248 74) skewY(-20.2)">
      <rect width="87" height="275" rx="2" fill="#0d1118"/>
      ${zone(
        0,
        repeat(3, (i) => rotor(43, 51 + i * 86, 38)),
      )}
    </g>
  </g></svg>`;
}
