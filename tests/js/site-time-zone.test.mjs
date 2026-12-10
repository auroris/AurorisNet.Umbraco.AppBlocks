import test from 'node:test';
import assert from 'node:assert/strict';

const runtime = '../../src/AppBlocks/wwwroot/App_Plugins/ApplicationBlocks/';
globalThis.location ??= new URL('http://site.test/page?id=1');
const { instantAt, wallTimeText, siteTimeZone } = await import(runtime + 'runtime-text.js');
const wall = text => Date.parse(text + 'Z');
const iso = instant => new Date(instant).toISOString();

test('without a meta tag there is no site time zone, so the browser keeps its own', () => assert.equal(siteTimeZone, undefined));

test('an ordinary wall time is the one instant that shows it', () => {
    assert.equal(iso(instantAt(wall('2026-07-01T09:30:00'), 'America/Edmonton')), '2026-07-01T15:30:00.000Z');
    assert.equal(iso(instantAt(wall('2026-01-15T09:30:00'), 'America/Edmonton')), '2026-01-15T16:30:00.000Z');
    assert.equal(wallTimeText(Date.parse('2026-07-01T15:30:00Z'), 'America/Edmonton'), '2026-07-01T09:30');
});

test('a wall time the clocks skip moves forward by the length of the gap', () => {
    // New York springs forward from 02:00 to 03:00 on 8 March 2026.
    assert.equal(iso(instantAt(wall('2026-03-08T02:17:00'), 'America/New_York')), '2026-03-08T07:17:00.000Z');
    assert.equal(wallTimeText(Date.parse('2026-03-08T07:17:00Z'), 'America/New_York'), '2026-03-08T03:17');
});

test('a wall time the clocks show twice is the earlier instant', () => {
    // New York falls back from 02:00 to 01:00 on 1 November 2026, so 01:30 happens at 05:30Z and again at 06:30Z.
    assert.equal(iso(instantAt(wall('2026-11-01T01:30:00'), 'America/New_York')), '2026-11-01T05:30:00.000Z');
    assert.equal(wallTimeText(Date.parse('2026-11-01T06:30:00Z'), 'America/New_York'), '2026-11-01T01:30');
});

test('a zone whose midnight is skipped starts the day at one in the morning', () => {
    // Santiago springs forward at midnight on 6 September 2026.
    assert.equal(wallTimeText(instantAt(wall('2026-09-06T00:00:00'), 'America/Santiago'), 'America/Santiago'), '2026-09-06T01:00');
});
