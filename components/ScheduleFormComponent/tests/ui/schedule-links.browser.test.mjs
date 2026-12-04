import assert from 'node:assert/strict';
import { test } from 'node:test';
import { json, mount } from '../../../../tests/ui/runtime-page.mjs';

test('a schedule bar links only to a path on the site or an http, https, mailto or tel address', async () => {
    const { page } = await mount(`<script type="module">import { scheduleBar } from "/App_Plugins/ApplicationBlocks/schedule.js"; window.scheduleBar = scheduleBar;</script>`, () => json({}, 404));
    try {
        await page.waitForFunction(() => window.scheduleBar);
        const shapes = await page.evaluate(() => ['/rooms/1', 'https://example.com/a', 'mailto:a@example.com', 'tel:+15551234', 'javascript:alert(1)', ' JaVaScRiPt:alert(1)',
            '//evil.example', '/\\evil.example', '/\t/evil.example', 'data:text/html,x', 'rooms/1', './a', '#top'].map(link => {
            const bar = window.scheduleBar({ label: 'Bar', link }).firstElementChild;
            return [link, bar.tagName, bar.getAttribute('href')];
        }));
        for (const [link, tag, href] of shapes.slice(0, 4)) assert.deepEqual([tag, href], ['A', link], link);
        for (const [link, tag, href] of shapes.slice(4)) assert.deepEqual([tag, href], ['SPAN', null], link);
        const popover = await page.evaluate(() => {
            const fragment = window.scheduleBar({ label: 'Bar', description: 'More', link: 'javascript:alert(1)', closeLabel: 'Fermer' });
            return { links: fragment.querySelectorAll('a').length, close: fragment.querySelector('.app-schedule-popover__close').getAttribute('aria-label') };
        });
        assert.deepEqual(popover, { links: 0, close: 'Fermer' });
    } finally { await page.close(); }
});
