// The same six check digits as CheckDigits.cs, for the page.
const mod = (n, m) => ((n % m) + m) % m;
const sum = (body, weight) => [...body].reduce((s, c, i) => s + c * weight(i, c), 0);

function container(body) {
  let total = 0;
  [...body].forEach((c, i) => {
    // Letters count up from 10 and skip 11, 22 and 33, which mod 11 can't see.
    let v = c <= '9' ? +c : c.charCodeAt() - 55;
    if (c > '9') v += v >= 31 ? 3 : v >= 21 ? 2 : v >= 11 ? 1 : 0;
    total += v * 2 ** i;
  });
  return String((total % 11) % 10);
}
function card(body) {
  let total = 0;
  [...body].reverse().forEach((c, i) => (total += i % 2 ? +c : c > 4 ? c * 2 - 9 : c * 2));
  return String(mod(-total, 10));
}
export const TABLE = ['0317598642', '7092154863', '4206871359', '1750983426', '6123045978', '3674209581', '5869720134', '8945362017', '9438617205', '2581436790'];
/** Where you stand after each digit, starting in row 0. */
export const walk = (body) => [...body].reduce((rows, c) => [...rows, +TABLE[rows.at(-1)][c]], [0]);

export const KINDS = [
  { id: 'container', name: 'Shipping container', digit: container },
  { id: 'waybill', name: 'Air cargo', digit: (b) => String(b.slice(-7) % 7) },
  { id: 'barcode', name: 'Shop barcode', digit: (b) => String(mod(-sum(b, (i) => (i % 2 ? 3 : 1)), 10)) },
  { id: 'card', name: 'Bank card', digit: card },
  { id: 'book', name: 'Old book number', digit: (b) => ((n) => (n === 10 ? 'X' : String(n)))(mod(-sum(b, (i) => 10 - i), 11)) },
  { id: 'table', name: 'The one that misses nothing', digit: (b) => String(walk(b).at(-1)) },
];

/** True when the number no longer adds up, so somebody would notice. */
export const shows = (kind, number) => /\dX\d/.test(number) || /^\d*X\d/.test(number) || kind.digit(number.slice(0, -1)) !== number.at(-1);

/** Every slip in the last seven places: one digit wrong, or two neighbours swapped. */
export function slips(number) {
  const all = [], from = number.length - 7;
  for (let at = from; at < number.length; at++) {
    for (const now of '0123456789') if (now !== number[at]) all.push({ how: 'typed', at, number: number.slice(0, at) + now + number.slice(at + 1) });
    if (at + 1 < number.length && number[at] !== number[at + 1])
      all.push({ how: 'swapped', at, number: number.slice(0, at) + number[at + 1] + number[at] + number.slice(at + 2) });
  }
  return all;
}
