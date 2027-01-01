// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// The implement as seen from behind, for its window (js/terminal-card.js).

// ---- The picture of an implement ----
// draw(sort, n): the inside of an svg of WIDE x HIGH: a spreader, a sprayer, a seed drill or a general implement over a row of
// n section boxes. What belongs to a section is in a <g data-i>, which is given the class "on" while it is open
// (css/terminal-card.css): what comes out is seen only then. Shapes only, no maker's.
const ImplementPicture = (() => {
  const WIDE = 520, HIGH = 250, TOP = 200, STRIP = 38, MID = WIDE / 2, NUMBERED = 16;
  const grad = (id, stops, across) => `<linearGradient id="ip-${id}" ${across ? 'x1="0" y1="0" x2="1" y2="0"' : 'x1="0" y1="0" x2="0" y2="1"'}>${stops.map(([at, c, o]) => `<stop offset="${at}" stop-color="${c}"${o != null ? ` stop-opacity="${o}"` : ''}/>`).join('')}</linearGradient>`;
  const DEFS = '<defs>'
    + grad('sheet', [[0, '#b52f14'], [0.07, '#e8502a'], [0.5, '#f4683c'], [0.93, '#e04822'], [1, '#a82a11']], true)
    + grad('funnel', [[0, '#b93416'], [1, '#6f1d0b']])
    + grad('red', [[0, '#f0555a'], [0.4, '#cf222c'], [1, '#86131b']])
    + grad('green', [[0, '#5cc069'], [0.45, '#2c8a3b'], [1, '#175223']])
    + grad('greenx', [[0, '#1b6029'], [0.45, '#55b563'], [1, '#1b6029']], true)
    + grad('bluex', [[0, '#123f78'], [0.1, '#2566b0'], [0.5, '#3f8bdc'], [0.9, '#2566b0'], [1, '#123f78']], true)
    + grad('blue', [[0, '#4a93e0'], [1, '#174a87']])
    + grad('cover', [[0, '#c3c9ce'], [0.55, '#9199a1'], [1, '#666e76']])
    + grad('steel', [[0, '#f0f3f6'], [0.5, '#a3adb8'], [1, '#59636e']])
    + grad('steelx', [[0, '#59636e'], [0.5, '#e2e7ec'], [1, '#59636e']], true)
    + grad('dark', [[0, '#5d6772'], [1, '#232a32']])
    + grad('tank', [[0, '#c9bd94'], [0.16, '#efe6c6'], [0.5, '#fbf6e2'], [0.84, '#e9dfba'], [1, '#b8ab7f']], true)
    + grad('liquid', [[0, '#8fc9c4', 0.85], [1, '#4f9c9a', 0.9]])
    + grad('box', [[0, '#4a5460'], [1, '#2e3640']])
    + grad('open', [[0, '#35c968'], [1, '#15803d']])
    + grad('ordered', [[0, '#e0a03a'], [1, '#a1660f']])
    + grad('dust', [[0, '#f3e6bf', 0.5], [1, '#f3e6bf', 0.12]])
    + grad('spray', [[0, '#e6f6ff', 0.8], [0.5, '#c6e8fc', 0.32], [1, '#c6e8fc', 0.1]])
    + grad('soil', [[0, '#9a7a52', 0.95], [1, '#5a4228', 0.45]])
    + `<pattern id="ip-grain" width="40" height="36" patternUnits="userSpaceOnUse">${'10.6 19.4 1 0,15.3 21.3 1.3 1,24.5 4.1 1.3 0,2.5 28.8 1.3 2,11.3 9.5 1 1,37.8 17 1.7 2,32.1 17.2 1 0,24.9 29.8 1.7 1,20.8 25.7 1 1,12.8 3 1.7 1,16.2 27.6 1 1,33.6 5.1 1.7 1,24.6 11.6 1.3 1,20.3 14.3 1 0,32.8 33.7 1.7 2,16.8 6.8 1 2,20.2 34 1.3 2,13.3 32.7 1.3 0,25.2 21.1 1 2,2.7 21.7 1.3 0,27.5 25.6 1.7 2,2.8 3.9 1 2,30.9 9.6 1 2,6.7 11.3 1 0,14.5 15.3 1.3 0,34.5 24.2 1.3 0,8.2 27.3 1.7 2,37.1 29.3 1 0,7.2 33.7 1.7 2,35.6 11.6 1.7 2'
      .split(',').map(p => { const [x, y, r, c] = p.split(' '); return `<circle cx="${x}" cy="${y}" r="${r}" fill="${['#fffdf4', '#fff6dc', '#e8d6a6'][c]}"/>`; }).join('')}</pattern>`
    + '<pattern id="ip-board" width="26" height="26" patternUnits="userSpaceOnUse" patternTransform="rotate(45)"><rect width="26" height="26" fill="#f6f6f6"/><rect width="13" height="26" fill="#d81f2a"/></pattern>'
    + '</defs>';
  const both = f => f(-1) + f(1);          // on the left and on the right
  const at = (s, x) => MID + s * x;
  const lamp = (x, y) => `<circle cx="${x}" cy="${y}" r="8.5" fill="#1a1f25" stroke="#c9d0d6" stroke-width="1.5"/><circle cx="${x}" cy="${y}" r="5.5" fill="#ff4034"/><circle cx="${x - 1.5}" cy="${y - 1.5}" r="2" fill="#ffd0cb"/>`;
  const board = (x, y, w, h) => `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="2" fill="url(#ip-board)" stroke="#20262d" stroke-width="1.5"/>`;

  const tower = both(s => `<path d="M${at(s, 30)} 14L${at(s, 62)} 92" stroke="#7d1119" stroke-width="13" stroke-linecap="round"/><path d="M${at(s, 30)} 14L${at(s, 62)} 92" stroke="#dc3039" stroke-width="8" stroke-linecap="round"/>`)
    + '<rect x="222" y="6" width="76" height="14" rx="4" fill="url(#ip-red)" stroke="#6d0f16"/><circle cx="260" cy="13" r="5" fill="#14181d" stroke="#dde3e9" stroke-width="2"/><path d="M260 20V88" stroke="#7d1119" stroke-width="11"/><path d="M260 20V88" stroke="#dc3039" stroke-width="6"/><rect x="236" y="46" width="48" height="9" rx="2" fill="url(#ip-red)" stroke="#6d0f16"/>';

  const BODY = {
    // A mounted twin disc spreader: the sheet over its wide hopper, the board with the lamps across it, the guard, and under
    // the hopper a funnel for each of the two discs, on the legs of the frame.
    spread: () => both(s => `<path d="M${at(s, 100)} 110L${at(s, 72)} 158" stroke="#7d210d" stroke-width="10"/><path d="M${at(s, 100)} 110L${at(s, 72)} 158" stroke="#d9431f" stroke-width="5"/>`)
      + '<rect x="250" y="108" width="20" height="44" rx="3" fill="url(#ip-steelx)" stroke="#4b545e"/>'
      + both(s => { const x = at(s, 52); return `<path d="M${at(s, 8)} 104H${at(s, 116)}L${x + s * 14} 131H${x - s * 14}Z" fill="url(#ip-funnel)" stroke="#5c1608"/><path d="M${x - 28} 110L${x - 10} 129" stroke="#ff8a63" stroke-opacity="0.45" stroke-width="2.5"/><path d="M${x - 12} 129h24v6h-24z" fill="url(#ip-steelx)" stroke="#4b545e"/>`
          + `<ellipse cx="${x}" cy="146" rx="36" ry="8" fill="#20262d"/><ellipse cx="${x}" cy="143" rx="36" ry="8" fill="url(#ip-steel)" stroke="#4b545e"/><path d="M${x - 31} 142L${x - 6} 139.5V143.5ZM${x + 31} 144.5L${x + 6} 139.5V143.5Z" fill="#333c46" stroke="#20262d"/><path d="M${x - 8} 143L${x - 4} 135H${x + 4}L${x + 8} 143Z" fill="url(#ip-steelx)" stroke="#4b545e" stroke-width="0.7"/>`; })
      + '<path d="M204 154H316L324 165H196Z" fill="url(#ip-sheet)" stroke="#7d210d"/><path d="M218 157h12v5h-12zM254 157h12v5h-12zM290 157h12v5h-12z" fill="#ffd21f"/>'
      + '<path d="M134 30L144 98H376L386 30Z" fill="url(#ip-sheet)" stroke="#8a260f" stroke-width="1.5"/><path d="M139.5 66H380.5" stroke="#8a260f" stroke-width="2"/><path d="M140 68.5H380" stroke="#ff9a75" stroke-opacity="0.6"/><path d="M146 96H374" stroke="#7d210d" stroke-opacity="0.5" stroke-width="3"/>'
      + both(s => `<path d="M${at(s, 106)} 42H${at(s, 76)}L${at(s, 70)} 49L${at(s, 78)} 57H${at(s, 98)}L${at(s, 106)} 50Z" fill="#20262d"/><path d="M${at(s, 103)} 50L${at(s, 74)} 51L${at(s, 79)} 55H${at(s, 97)}Z" fill="#efe2bd"/>`)
      + '<path d="M129 36V18Q129 9 147 8Q260 0 373 8Q391 9 391 18V36Q380 33 369 36T347 36T325 36T303 36T281 36T260 36T238 36T216 36T194 36T172 36T151 36T129 36Z" fill="url(#ip-cover)" stroke="#565e66"/>'
      + '<path d="M168 10Q174 20 170 34M214 6Q219 18 215 34M262 4Q258 18 263 34M309 6Q305 18 310 34M352 10Q346 20 351 34" stroke="#5d656d" stroke-opacity="0.55" fill="none" stroke-width="1.5"/><path d="M130 27H390" stroke="#4b535b" stroke-width="1.5" stroke-dasharray="9 3"/><path d="M150 12Q260 5 370 12" stroke="#fff" stroke-opacity="0.5" stroke-width="2" fill="none"/>'
      + '<path d="M136 92Q134 90 138 90H382Q386 90 384 92L380 108Q379 112 374 112H146Q141 112 140 108Z" fill="#14181d"/><path d="M160 94H360V108H160Z" fill="url(#ip-board)"/>' + both(s => lamp(at(s, 111), 101))
      + '<path d="M146 112V118Q146 128 158 128H196M374 112V118Q374 128 362 128H324" fill="none" stroke="#59636e" stroke-width="6"/><path d="M146 112V118Q146 128 158 128H196M374 112V118Q374 128 362 128H324" fill="none" stroke="#e2e7ec" stroke-width="3"/>',

    // A mounted sprayer: the moulded tank of light plastic with its cap and the level in it, before it the two masts the boom
    // is lifted on, the hoses between them, and the lattice boom, deep in the middle and low at its ends.
    spray: () => '<path d="M166 38Q166 12 194 12H326Q354 12 354 38V76Q354 104 326 104H194Q166 104 166 76Z" fill="url(#ip-tank)" stroke="#8f8459" stroke-width="1.5"/><path d="M168 56H352V76Q352 102 326 102H194Q168 102 168 76Z" fill="url(#ip-liquid)"/><path d="M168 56H352" stroke="#e7fbf8" stroke-width="2"/>'
      + '<path d="M167 40Q260 47 353 40M167 84Q260 92 353 84" stroke="#9c9067" stroke-opacity="0.6" stroke-width="1.5" fill="none"/><path d="M184 20Q176 25 176 38V78" stroke="#fff" stroke-opacity="0.65" stroke-width="5" fill="none" stroke-linecap="round"/><rect x="180" y="3" width="40" height="11" rx="4" fill="url(#ip-dark)" stroke="#11161b"/>'
      + '<rect x="334" y="24" width="7" height="70" rx="3" fill="#fbf6e2" stroke="#8f8459"/><rect x="335.5" y="56" width="4" height="36" rx="2" fill="#3f9c9a"/><path d="M343 30h5M343 43h5M343 56h5M343 69h5M343 82h5" stroke="#3b4148" stroke-width="1.4"/>'
      + [0, 1, 2, 3, 4].map(i => `<path d="M${252 + i * 4} 8V74Q${252 + i * 4} 96 ${228 + i * 16} 112" fill="none" stroke="${i % 2 ? '#1d4fa3' : '#3a7be0'}" stroke-width="2.6"/>`).join('') + '<rect x="246" y="14" width="28" height="7" rx="2" fill="#20262d"/><rect x="246" y="60" width="28" height="7" rx="2" fill="#20262d"/>'
      + boom()
      + both(s => `<rect x="${at(s, 38) - 6}" y="2" width="12" height="140" rx="2" fill="url(#ip-greenx)" stroke="#123f1b"/>`) + '<rect x="214" y="3" width="92" height="9" rx="2" fill="url(#ip-green)" stroke="#123f1b"/><rect x="206" y="98" width="108" height="11" rx="2" fill="url(#ip-green)" stroke="#123f1b"/><rect x="206" y="125" width="108" height="9" rx="2" fill="url(#ip-green)" stroke="#123f1b"/>',

    // A drill with an air stream: the hopper with its lid, the platform with its rails behind it, and the head that shares the
    // seed out into a hose for each coulter.
    seed: () => '<path d="M112 22Q114 8 132 8H388Q406 8 408 22Z" fill="url(#ip-dark)"/><path d="M124 12H396" stroke="#9aa5b0" stroke-width="2"/><path d="M110 22H410L384 82H136Z" fill="url(#ip-bluex)" stroke="#0d3059" stroke-width="1.5"/><path d="M111 26H409" stroke="#b9d8fa" stroke-opacity="0.55" stroke-width="2"/><path d="M119 44H401" stroke="#0d3059" stroke-width="1.5"/><path d="M119 46H401" stroke="#8fc0f5" stroke-opacity="0.5"/><path d="M136 82L146 104H374L384 82Z" fill="url(#ip-blue)"/>'
      + both(s => `<path d="M${at(s, 158)} 118V84Q${at(s, 158)} 76 ${at(s, 150)} 76H${at(s, 128)}M${at(s, 158)} 98H${at(s, 134)}" fill="none" stroke="#c9d0d6" stroke-width="3"/>` + board(at(s, 196) - 15, 62, 30, 46) + `<rect x="${at(s, 196) - 3}" y="106" width="6" height="16" fill="#3a434d"/>` + lamp(at(s, 176), 100))
      + '<rect x="8" y="118" width="504" height="14" rx="2" fill="url(#ip-blue)" stroke="#0d3059"/><path d="M12 121H508" stroke="#b9d8fa" stroke-opacity="0.6" stroke-width="1.5"/>',
    head: '<rect x="251" y="64" width="18" height="56" fill="url(#ip-steelx)" stroke="#59636e"/><rect x="247" y="110" width="26" height="10" rx="2" fill="url(#ip-dark)"/><path d="M214 52H306L300 66H220Z" fill="#20262d"/><path d="M216 52Q260 20 304 52Z" fill="url(#ip-steel)" stroke="#59636e"/><path d="M232 46Q256 31 280 37" stroke="#fff" stroke-opacity="0.8" stroke-width="3" fill="none" stroke-linecap="round"/>'
      + '<circle cx="222" cy="52" r="3" fill="#11161b"/><circle cx="260" cy="53" r="3" fill="#11161b"/><circle cx="298" cy="52" r="3" fill="#11161b"/>',

    // A stubble cultivator: the headstock, two beams with a row of legs each, and the bar roller that follows them, seen
    // through between the legs.
    till: () => '<path d="M22 154H498M22 164H498" stroke="#77828d" stroke-width="2.5"/><path d="M22 176H498M22 188H498" stroke="#48525c" stroke-width="2.5"/>'
      + [-246, -123, 0, 123, 246].map(x => `<rect x="${MID + x - 3}" y="100" width="6" height="60" fill="#8b161e"/><ellipse cx="${MID + x}" cy="172" rx="${x % 246 ? 3.5 : 6}" ry="25" fill="${x % 246 ? 'none' : 'url(#ip-dark)'}" stroke="#77828d" stroke-width="1.5"/>`).join('')
      + tower
      + '<rect x="30" y="74" width="460" height="13" rx="2" fill="#8b161e" stroke="#4f0a10"/>' + both(s => [70, 150, 222].map(x => `<rect x="${at(s, x) - 6}" y="80" width="12" height="30" fill="#a51a23"/>`).join('')),
    // A row crop hoe, for a general implement with more than one section: a stubble cultivator is lifted as a whole, a hoe unit
    // by unit.
    hoe: () => tower + both(s => `<path d="M${at(s, 62)} 88V104" stroke="#7d1119" stroke-width="13"/>`),
    front: '<rect x="14" y="100" width="492" height="18" rx="2" fill="url(#ip-red)" stroke="#6d0f16" stroke-width="1.5"/><path d="M18 104H502" stroke="#fff" stroke-opacity="0.4" stroke-width="2"/>' + both(s => board(at(s, 214) - 20, 90, 40, 14) + lamp(at(s, 184), 109)),
  };

  // The boom: three parts to a side, its upper rail falling towards the end, where a yellow guard closes it.
  function boom() {
    const top = x => 98 + Math.abs(x - MID) * 0.085, rail = 132;
    let z = '';
    for (let x = 10, up = true; x < 510; x += 14, up = !up) z += `${z ? 'L' : 'M'}${x} ${up ? rail : top(x).toFixed(1)}`;
    const line = (w, c) => `<path d="M8 ${top(8)}L${MID} ${top(MID)}L512 ${top(512)}M8 ${rail}H512" fill="none" stroke="${c}" stroke-width="${w}" stroke-linecap="round"/>`;
    return `<path d="${z}" fill="none" stroke="#175223" stroke-width="4.5"/><path d="${z}" fill="none" stroke="#3da04d" stroke-width="2"/>${line(7, '#175223')}${line(3, '#62c470')}<path d="M8 138H512" stroke="#2563c9" stroke-width="3"/>`
      + both(s => [88, 170].map(x => `<rect x="${at(s, x) - 5}" y="${top(at(s, x)) - 4}" width="10" height="${138 - top(at(s, x))}" rx="2" fill="url(#ip-dark)" stroke="#aeb7c0" stroke-width="0.8"/>`).join('')
        + `<rect x="${at(s, 251) - 3.5}" y="${top(8) - 3}" width="7" height="22" rx="2" fill="#f2c21a" stroke="#20262d"/>`);
  }

  // What belongs to one section, from a to b.
  const PART = {
    spread(a, b) {
      const m = (a + b) / 2, x = MID + (m < MID ? -52 : 52), near = v => x + (v - x) * 0.17;
      const way = `M${near(a)} 146Q${(near(a) + a) / 2} 152 ${a} ${TOP}H${b}Q${(near(b) + b) / 2} 152 ${near(b)} 146Z`;
      return `<path class="ip-out" d="${way}" fill="url(#ip-dust)"/><path class="ip-out" d="${way}" fill="url(#ip-grain)"/>`;
    },
    // flat fans that lap over each other, as under a real boom
    spray(a, b) {
      const [many, apart] = share(a, b, 22);
      let s = '';
      for (let i = 0; i < many; i++) {
        const x = a + (i + 0.5) * apart, w = Math.min(apart * 0.8, (b - a) / 2 + 1);
        s += `<path class="ip-out" d="M${x - 1.5} 151H${x + 1.5}L${x + w} ${TOP}H${x - w}Z" fill="url(#ip-spray)"/><path class="ip-out" d="M${x} 152L${x - w * 0.55} ${TOP}M${x} 152V${TOP}M${x} 152L${x + w * 0.55} ${TOP}" stroke="#f2faff" stroke-opacity="0.4" stroke-width="0.8"/>`
          + `<path d="M${x - 4.5} 136h9v7h-9z" fill="#14181d" stroke="#77828d" stroke-width="0.7"/><path class="ip-cap" d="M${x - 3} 143h6l-1 7h-4z"/>`;
      }
      return s;
    },
    // a coulter: the pair of discs that open the furrow, and nearer to us the rubber wheel that presses it shut
    seed(a, b) {
      const [many, apart] = share(a, b, 30);
      let s = '';
      for (let i = 0; i < many; i++) {
        const x = a + (i + 0.5) * apart, side = x < MID ? -1 : 1, from = MID + side * (14 + Math.abs(x - MID) * 0.11), r = Math.min(8, apart * 0.38);
        const way = `M${from.toFixed(1)} 62C${(from + (x - from) * 0.5).toFixed(1)} ${(66 - Math.abs(x - MID) * 0.12).toFixed(1)} ${x} ${(70 - Math.abs(x - MID) * 0.03).toFixed(1)} ${x} 122`;
        const disc = t => `<ellipse cx="${x + t * r * 0.8}" cy="168" rx="${r * 0.55}" ry="18" transform="rotate(${t * -11} ${x} 188)" fill="url(#ip-cover)" stroke="#3a434d"/>`;
        s += `<path d="${way}" fill="none" stroke="#14181d" stroke-width="6.5"/><path d="${way}" fill="none" stroke="#39424c" stroke-width="4.5"/><path class="ip-hose" d="${way}"/><rect x="${x - 3}" y="130" width="6" height="26" fill="url(#ip-steelx)"/><path d="M${x - 6} 134h12v7h-12z" fill="url(#ip-blue)" stroke="#0d3059" stroke-width="0.7"/>`
          + `<path class="ip-out" d="M${x - r * 1.5} 184H${x + r * 1.5}V${TOP}H${x - r * 1.5}Z" fill="url(#ip-grain)"/>` + disc(-1) + disc(1)
          + `<rect x="${x - r * 0.6}" y="176" width="${r * 1.2}" height="23" rx="${r * 0.5}" fill="url(#ip-dark)" stroke="#11161b"/><path d="M${x - r * 0.4} 182h${r * 0.8}m${-r * 0.8} 5h${r * 0.8}m${-r * 0.8} 5h${r * 0.8}" stroke="#8b96a1" stroke-opacity="0.7"/>`;
      }
      return s;
    },
    till(a, b) {
      const [many, apart] = share(a, b, 30);
      let s = '';
      for (let i = 0; i < many; i++) {
        const x = a + (i + 0.5) * apart, w = Math.min(12, apart * 0.42), back = Math.floor(x / apart) % 2 === 1;
        // every other one is on the front beam, farther away: darker and shorter
        const leg = back ? `M${x} 84C${x + 2} 118 ${x + 9} 128 ${x + 3} 150L${x} 168` : `M${x} 112C${x + 3} 140 ${x + 12} 148 ${x + 4} 170L${x} 180`, y = back ? 164 : 178, v = back ? w * 0.8 : w;
        s += `<path class="ip-out" d="M${x - v - 7} ${back ? y + 15 : TOP}Q${x - v} ${y + 4} ${x} ${y + 3}Q${x + v} ${y + 4} ${x + v + 7} ${back ? y + 15 : TOP}Z" fill="url(#ip-soil)"/>`
          + `<path d="${leg}" fill="none" stroke="#14181d" stroke-width="${back ? 8 : 10}"/><path d="${leg}" fill="none" stroke="${back ? '#4b545e' : '#8b96a1'}" stroke-width="${back ? 5 : 6.5}"/>`
          + `<path class="ip-share${back ? ' ip-far' : ''}" d="M${x - v} ${y + 8}L${x - 3} ${y - 6}H${x + 3}L${x + v} ${y + 8}L${x + 3} ${y + 5}L${x} ${y + (back ? 12 : 17)}L${x - 3} ${y + 5}Z"/>`;
      }
      return s;
    },
    hoe(a, b) {
      const [many, apart] = share(a, b, 64), k = Math.min(1, apart / 60), row = x => apart < 24 ? ''
        : `<path d="M${x} ${TOP}V184M${x} 194Q${x - 9} 190 ${x - 10} 180Q${x - 2} 182 ${x} 194Q${x + 9} 190 ${x + 10} 180Q${x + 2} 182 ${x} 194M${x} 186Q${x - 6} 180 ${x - 4} 172Q${x + 1} 177 ${x} 186Q${x + 6} 180 ${x + 4} 172Q${x - 1} 177 ${x} 186" fill="#4f9a3c" stroke="#2c6a22"/>`;
      let s = '';
      for (let i = 0; i < many; i++) {
        const x = a + (i + 0.5) * apart, d = 17 * k, w = 8.5 * k + 1;
        const leg = (x, y) => `<path d="M${x} 146V${y - 12}Q${x} ${y - 4} ${x} ${y}" fill="none" stroke="#14181d" stroke-width="${6 * k + 2}"/><path d="M${x} 146V${y}" fill="none" stroke="#8b96a1" stroke-width="${4 * k + 0.5}"/>`;
        const blade = (x, y) => `<path class="ip-out" d="M${x - w - 5 * k} ${TOP}Q${x} ${y - 2} ${x + w + 5 * k} ${TOP}Z" fill="url(#ip-soil)"/><path class="ip-share" d="M${x - w} ${y + 6}L${x - 2 * k} ${y - 5}H${x + 2 * k}L${x + w} ${y + 6}L${x} ${y + 3}Z"/>`;
        s += (i || a < 9 ? '' : row(a - 1.5)) + (i ? row(x - apart / 2) : '') + `<rect x="${x - 6 * k}" y="112" width="${12 * k}" height="24" rx="2" fill="url(#ip-dark)"/>`
          + `<g class="ip-lift"><path d="M${x - 5 * k} 120V148M${x + 5 * k} 120V148" stroke="#59636e" stroke-width="${3.5 * k}"/><rect x="${x - 2.5 * k}" y="118" width="${5 * k}" height="28" fill="url(#ip-steelx)"/>`
          + `<rect x="${x - 6.5 * k}" y="150" width="${13 * k}" height="46" rx="${5 * k}" fill="#20262d" stroke="#6b7681"/><path d="M${x - 4 * k} 158H${x + 4 * k}M${x - 4 * k} 166H${x + 4 * k}M${x - 4 * k} 174H${x + 4 * k}M${x - 4 * k} 182H${x + 4 * k}" stroke="#6b7681"/>`
          + `<rect x="${x - d - 4 * k}" y="143" width="${2 * d + 8 * k}" height="8" rx="2" fill="url(#ip-red)" stroke="#6d0f16"/>${leg(x - d, 186)}${leg(x + d, 186)}${blade(x - d, 188)}${blade(x + d, 188)}</g>`;
      }
      return s;
    },
  };
  const share = (a, b, each) => { const many = Math.max(1, Math.round((b - a) / each)); return [many, (b - a) / many]; };

  function draw(sort, n) {
    if (sort === 'till' && n > 1) sort = 'hoe';
    let s = '';
    for (let i = 0; i < n; i++) {
      const a = 8 + i * (WIDE - 16) / n, b = 8 + (i + 1) * (WIDE - 16) / n - (n > 32 ? 1 : 3);
      s += `<g data-i="${i}">${PART[sort](a, b)}<rect class="ip-sec" x="${a}" y="${TOP}" width="${b - a}" height="${STRIP}" rx="${Math.min(5, (b - a) / 4)}"/>`
        + `<rect class="ip-way" x="${a}" y="${TOP + STRIP + 4}" width="${b - a}" height="7" rx="2"/>`
        + (n <= NUMBERED ? `<text x="${(a + b) / 2}" y="${TOP + 27}">${i + 1}</text>` : '') + '</g>';
    }
    return DEFS + (sort === 'till' || sort === 'hoe' ? BODY[sort]() + s + BODY.front : sort === 'seed' ? BODY.seed() + s + BODY.head : s + BODY[sort]());
  }

  return { draw, box: `0 0 ${WIDE} ${HIGH}`, numbered: NUMBERED };
})();
