import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { KINDS, TABLE, shows, slips } from './digits.js';

const read = (name) => readFileSync(new URL(name, import.meta.url), 'utf8');
const R = JSON.parse(read('results.json'));
const before = read('index.html');
await import('./build.mjs');

test('the samples have the same last digit as the C# program', () => {
  for (const r of R) assert.equal(KINDS.find((k) => k.id === r.id).digit(r.sample.slice(0, -1)), r.sample.at(-1));
  // Published examples: ISO 6346, a GS1 barcode, and a book.
  const digit = (id, body) => KINDS.find((k) => k.id === id).digit(body);
  assert.equal(digit('container', 'CSQU305438'), '3');
  assert.equal(digit('barcode', '400638133393'), '1');
  assert.equal(digit('book', '030640615'), '2');
});

test('the share of slips that get through matches the full count', () => {
  for (const r of R) {
    const kind = KINDS.find((k) => k.id === r.id);
    const count = { typed: [0, 0], swapped: [0, 0] };
    for (let n = 7; n < 1e6; n += 211) {
      const body = r.sample.slice(0, -7) + String(n).padStart(6, '0');
      for (const s of slips(body + kind.digit(body))) {
        count[s.how][0]++;
        count[s.how][1] += shows(kind, s.number);
      }
    }
    for (const how of ['typed', 'swapped']) {
      const here = count[how][1] / count[how][0], full = r[how].caught / r[how].tried;
      assert.ok(full === 1 ? here === 1 : Math.abs(here - full) < 0.004, `${r.id} ${how}: ${here} and ${full}`);
    }
  }
});

test('the table is one that has to work', () => {
  // Each row and column holds every digit once, so one wrong digit always changes where you end up.
  for (let i = 0; i < 10; i++) {
    assert.equal(new Set(TABLE[i]).size, 10);
    assert.equal(new Set(TABLE.map((row) => row[i])).size, 10);
    assert.equal(TABLE[i][i], '0');
  }
  // And swapping any two neighbours lands you somewhere else, from any row.
  for (let r = 0; r < 10; r++)
    for (let a = 0; a < 10; a++) for (let b = 0; b < a; b++) assert.notEqual(TABLE[TABLE[r][a]][b], TABLE[TABLE[r][b]][a]);
});

test('the committed page is current', () => assert.equal(read('index.html'), before));
