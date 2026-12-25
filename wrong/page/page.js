const R = JSON.parse(document.getElementById('data').textContent);
const $ = (id) => document.getElementById(id);
const el = (tag, text, cls) => Object.assign(document.createElement(tag), { textContent: text ?? '', className: cls ?? '' });
const START = { container: 'CSQU3054280', waybill: '00018123453', barcode: '5012345678900', card: '1234567890123452', book: '123456789X', table: '1234567894' };
const COLOUR = { container: '#e4571b', waybill: '#0d7c86', barcode: '#7a3fa0', card: '#b3203a', book: '#8a5a20', table: '#17714a' };
let kind = KINDS[0], right = START.container, now = right;

function choose(id) {
  kind = KINDS.find((k) => k.id === id);
  right = now = START[id];
  for (const b of $('kinds').children) b.setAttribute('aria-pressed', b.dataset.id === id);
  $('hung').style.setProperty('--c', COLOUR[id]);
  draw();
}
const locked = (i) => now[i] > '9' && !(now[i] === 'X' && i === now.length - 1);
function draw() {
  const wide = now.length > 13 ? 7.2 : now.length > 11 ? 8.6 : 10;
  $('number').style.setProperty('--size', innerWidth < 760 ? '46px' : `clamp(${now.length > 13 ? 44 : 54}px, ${wide}vw, ${wide * 11.8}px)`);
  const parts = [];
  [...now].forEach((c, i) => {
    const d = el('div', '', `d${locked(i) ? ' fixed' : ''}${i === now.length - 1 ? ' last' : ''}${c !== right[i] ? ' off' : ''}`);
    const up = el('button', '▲'), down = el('button', '▼');
    up.ariaLabel = `Digit ${i + 1} up`;
    down.ariaLabel = `Digit ${i + 1} down`;
    const turn = (by) => set(now.slice(0, i) + (((c === 'X' ? 0 : +c) + by + 10) % 10) + now.slice(i + 1));
    up.onclick = () => turn(1);
    down.onclick = () => turn(-1);
    d.append(up, el('b', c), down);
    parts.push(d);
    if (i + 1 < now.length && !locked(i) && !locked(i + 1)) {
      const s = el('button', '⇄', 'swap');
      s.ariaLabel = `Swap digits ${i + 1} and ${i + 2}`;
      s.onclick = () => set(now.slice(0, i) + now[i + 1] + c + now.slice(i + 2));
      parts.push(s);
    }
  });
  $('number').replaceChildren(...parts);
  const same = now === right, caught = !same && shows(kind, now);
  $('lamp').className = $('hung').className = same ? 'fine' : caught ? 'held' : 'gone';
  $('hung').classList.add('box');
  $('lamp').textContent = same ? 'This one’s right' : caught ? 'Stop. That doesn’t add up' : 'Off it goes. Nobody noticed';
  const sneaky = slips(right).filter((s) => !shows(kind, s.number));
  $('sneak').hidden = !sneaky.length;
  $('hint').textContent = same
    ? `Use the arrows to change a digit, or ⇄ to swap two. The one in the box is the check digit.${sneaky.length ? '' : ' Try to sneak one past it.'}`
    : `It should be ${right}.`;
}
function set(next) {
  now = next;
  draw();
}
const pick = (list) => list[Math.floor(Math.random() * list.length)];
$('slip').onclick = () => set(pick(slips(right)).number);
$('sneak').onclick = () => set(pick(slips(right).filter((s) => !shows(kind, s.number) && s.number !== now)).number);
$('fix').onclick = () => set(right);
$('kinds').append(...KINDS.map((k) => Object.assign(el('button', k.name), { onclick: () => choose(k.id) })));
KINDS.forEach((k, i) => ($('kinds').children[i].dataset.id = k.id));

// ---- the scores
const WHY = {
  container: 'A slip that turns a remainder of 10 into 0. There’s no digit for 10, so they share.',
  waybill: 'Any two digits 7 apart: 0 and 7, 1 and 8, 2 and 9.',
  barcode: 'Swapping two digits 5 apart, like 1 and 6.',
  card: 'Swapping a 0 and a 9.',
  book: 'Nothing. But 1 in 11 needs an X, because there’s no digit for 10.',
  table: 'Nothing, and it’s always an ordinary digit.',
};
const miss = (t) => (t.tried === t.caught ? 'Misses none' : `Misses 1 in ${Math.round(t.tried / (t.tried - t.caught))}`);
$('score').append(
  ...R.map((r) => {
    const tr = el('tr'), cell = (t, h) => {
      const td = el('td');
      td.dataset.h = h;
      td.append(el('span', miss(t), 'miss' + (t.tried === t.caught ? ' none' : '')));
      return td;
    };
    tr.append(el('td', KINDS.find((k) => k.id === r.id).name), cell(r.typed, 'One digit wrong'), cell(r.swapped, 'Two swapped'), el('td', WHY[r.id], 'why'));
    return tr;
  }),
);
$('how').textContent = 'A million numbers of each kind, and every slip you could make in the last seven places.';

// ---- the table
let step = 0, timer;
$('grid').append(el('span', '', 'h'), ...[...'0123456789'].map((c) => el('span', c, 'h')), ...TABLE.flatMap((row, i) => [el('span', i, 'h'), ...[...row].map((c) => el('span', c))]));
function trace() {
  const digits = $('mine').value.replace(/\D/g, ''), rows = walk(digits);
  if ($('mine').value !== digits) $('mine').value = digits;
  const cells = $('grid').children;
  for (const c of cells) c.classList.remove('on', 'was');
  const at = (i) => cells[(rows[i] + 1) * 11 + +digits[i] + 1];
  for (let i = 0; i < step && i < digits.length; i++) at(i).classList.add('was');
  if (step < digits.length) at(step).classList.add('on');
  $('steps').replaceChildren(...[...digits].map((d, i) => el('li', i <= step ? `Row ${rows[i]}, digit ${d}: ${rows[i + 1]}` : '…', i === step ? 'on' : '')));
  $('end').textContent = digits && step >= digits.length - 1 ? `You end on ${rows.at(-1)}, so the full number is ${digits}${rows.at(-1)}.` : '';
  clearTimeout(timer);
  if (step < digits.length - 1) timer = setTimeout(() => (step++, trace()), 850);
}
$('mine').oninput = () => {
  step = 0;
  trace();
};
if (matchMedia('(prefers-reduced-motion: reduce)').matches) step = $('mine').value.length - 1;
trace();
choose('container');
