import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { join, dirname, posix, relative, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import ts from 'typescript';
import { assetRoots as roots } from '../ui/runtime-assets.mjs';

const src = fileURLToPath(new URL('../../src/', import.meta.url));

test('manifest modules exist and layout blocks keep their Umbraco cards', () => {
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
    const umbracoCards = new Set(['appFullWidth', 'appFormFullWidth', 'appThreeColumns', 'appFormThreeColumns']);
    const settingsOnly = new Set(['appFieldCondition', 'appFieldRule', 'appSecurityCondition', 'appReadOnlyCondition', 'appVisibilityCondition']);
    const table = readFileSync(join(src, 'AppBlocks/wwwroot/App_Plugins/ApplicationBlocks/block-types.js'), 'utf8');
    const aliases = [...table.matchAll(/"alias":\s*"([^"]+)"/g)];
    assert.ok(aliases.length > 0);
    for (const [, alias] of aliases)
        if (!settingsOnly.has(alias)) assert.equal(previews.has(alias), !umbracoCards.has(alias), alias);
    for (const alias of ['appReport', 'appSchedule', 'appAttachments', 'appAntiSpam', 'appUmbracoAccountPicker'])
        assert.ok(previews.has(alias), alias);
});

test('versioned manifest entries never double as relative module imports', () => {
    const entries = new Set();
    const imports = [];
    for (const root of roots) {
        for (const path of readdirSync(join(root, 'App_Plugins'), {recursive: true, withFileTypes: true})) {
            if (!path.isFile()) continue;
            const file = join(path.parentPath, path.name);
            if (path.name === 'umbraco-package.json') {
                const manifest = JSON.parse(readFileSync(file, 'utf8'));
                if (!manifest.version) continue;
                for (const ext of manifest.extensions ?? [])
                    for (const asset of [ext.js, ext.element, ext.api].flat())
                        if (typeof asset === 'string') entries.add(asset);
            } else if (path.name.endsWith('.js')) {
                const url = '/' + relative(root, file).split(sep).join('/');
                for (const {fileName} of ts.preProcessFile(readFileSync(file, 'utf8'), true, true).importedFiles)
                    if (fileName.startsWith('.')) imports.push([url, posix.join(posix.dirname(url), fileName)]);
            }
        }
    }
    assert.ok(entries.size && imports.length);
    for (const [source, target] of imports)
        assert.ok(!entries.has(target), `${source} imports stamped manifest entry ${target}`);
});
