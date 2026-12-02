import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { join, dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const src = fileURLToPath(new URL('../../src/', import.meta.url));
const roots = readdirSync(src).map(name => join(src, name, 'wwwroot')).filter(existsSync);

test('manifest modules exist and every grid block has a custom preview', () => {
    const previews = new Set();
    for (const root of roots) {
        const plugins = join(root, 'App_Plugins');
        for (const name of readdirSync(plugins)) {
            const path = join(plugins, name, 'umbraco-package.json');
            if (!existsSync(path)) continue;
            const manifest = JSON.parse(readFileSync(path, 'utf8'));
            assert.ok(existsSync(resolve(dirname(path), manifest.$schema)), path);
            for (const extension of manifest.extensions ?? []) {
                for (const asset of [extension.js, extension.element, extension.api, extension.stylesheet].flat().filter(Boolean)) {
                    if (typeof asset === 'string' && asset.startsWith('/App_Plugins/'))
                        assert.ok(roots.some(r => existsSync(join(r, asset.slice(1)))), asset);
                }
                if (extension.type === 'blockEditorCustomView') previews.add(extension.forContentTypeAlias);
            }
        }
    }
    const settingsOnly = new Set(['appFieldCondition', 'appFieldRule', 'appSecurityCondition', 'appReadOnlyCondition', 'appVisibilityCondition']);
    const table = readFileSync(join(src, 'AppBlocks/wwwroot/App_Plugins/ApplicationBlocks/block-types.js'), 'utf8');
    const aliases = [...table.matchAll(/"alias":\s*"([^"]+)"/g)];
    assert.ok(aliases.length > 0);
    for (const [, alias] of aliases)
        if (!settingsOnly.has(alias)) assert.ok(previews.has(alias), alias);
    assert.ok(previews.has('appReport'));
});
