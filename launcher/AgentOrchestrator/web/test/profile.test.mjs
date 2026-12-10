import test from 'node:test';
import assert from 'node:assert/strict';
import { heatLevels, duration, days, money } from '../js/profile.js';

// GET /api/profile's activity.tokens: from a Sunday 51 weeks back to today, not padded to the end of this week.
const year = (today, f) => Array.from({ length: 51 * 7 + today + 1 }, (_, i) => f(i));

test('heatLevels: 52 weeks, a column of 7 per week, levels against the busiest day shown, the rest of this week blank', () => {
  const tokens = year(3, i => i === 10 ? 1000 : i === 20 ? 500 : i === 30 ? 1 : 0); // today is a Wednesday
  const l = heatLevels(tokens, 52);
  assert.equal(l.length, 52 * 7);
  assert.equal(l[10], 4);
  assert.equal(l[20], 2);
  assert.equal(l[30], 1); // any use shows
  assert.equal(l[0], 0);
  assert.deepEqual(l.slice(-3), [null, null, null]); // Thursday to Saturday are still to come
  assert.equal(l[l.length - 4], 0); // today
});

test('heatLevels: 12 weeks are the last 12 columns, levels against the busiest of those days only', () => {
  const tokens = year(6, i => i === 0 ? 1e9 : i >= 40 * 7 ? 100 : 0); // a busy day 52 weeks ago is out of view; today is Saturday
  tokens[tokens.length - 1] = 400;
  const l = heatLevels(tokens, 12);
  assert.equal(l.length, 12 * 7);
  assert.equal(l[l.length - 1], 4);
  assert.equal(l[0], 1);
  assert.ok(!l.includes(null)); // a full week: nothing to come
});

test('heatLevels: a partial last week and fewer days than the grid', () => {
  assert.deepEqual(heatLevels([5, 0, 10], 1), [2, 0, 4, null, null, null, null]);
  assert.deepEqual(heatLevels([7], 2), [0, 0, 0, 0, 0, 0, 0, 4, null, null, null, null, null, null]);
});

test('heatLevels: all zeros are level 0', () => {
  const l = heatLevels(year(0, () => 0), 52);
  assert.equal(l.filter(x => x === 0).length, 51 * 7 + 1);
  assert.equal(l.filter(x => x === null).length, 6);
});

test("duration: the desktop's UsageStats.Duration", () => {
  assert.equal(duration(8 * 3600 + 13 * 60 + 20), '8h 13m');
  assert.equal(duration(37 * 3600), '37h 0m');
  assert.equal(duration(4 * 60 + 5), '4m 05s');
  assert.equal(duration(60), '1m 00s');
  assert.equal(duration(12.4), '12s');
  assert.equal(duration(0), '0s');
});

test('days: "1 day" or "N days"', () => {
  assert.equal(days(1), '1 day');
  assert.equal(days(0), '0 days');
  assert.equal(days(17), '17 days');
});

test('money: the sign comes before the $', () => {
  assert.equal(money(5.64), '$5.64');
  assert.equal(money(-0.43), '-$0.43');
  assert.equal(money(0), '$0.00');
});
