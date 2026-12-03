import { readFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { manifestPaths, runtimeAsset } from './runtime-assets.mjs';

// Use the shipped Umbraco HTTP client in isolated component tests; the clean-install suite exercises its real auth context.
export async function backofficeRoute(route, assets, token, pathBase = '/sub', installed = manifestPaths) {
    const path = new URL(route.request().url()).pathname;
    const js = body => route.fulfill({ contentType: 'text/javascript', body });
    if (path === '/http-client.js') {
        await js(`import { client } from '/native-backend.js';
            client.setConfig({ baseUrl: location.origin + ${JSON.stringify(pathBase)}, credentials: 'include', auth: () => ${JSON.stringify(token)} });
            export { client as umbHttpClient };`);
    } else if (path === '/native-backend.js') {
        const directory = assets.replaceAll('\\', '/').endsWith('/umbraco/backoffice') ? assets : resolve(assets, 'umbraco/backoffice');
        await js(await readFile(resolve(directory, 'packages/core/backend-api/index.js'), 'utf8'));
    } else if (path === '/repository.js') {
        await js('export class UmbRepositoryBase { constructor(host) { this.host = host; } }');
    } else if (path === '/extension-registry.js' || path === '/workspace-harness.js') {
        const manifests = await Promise.all(installed.map(async path => JSON.parse(await readFile(path, 'utf8'))));
        if (path === '/extension-registry.js') {
            const aliases = manifests.flatMap(manifest => (manifest.extensions ?? []).map(extension => extension.alias));
            await js(`const aliases = new Set(${JSON.stringify(aliases)}); export const umbExtensionsRegistry = { isRegistered: alias => aliases.has(alias) };`);
            return true;
        }
        const views = manifests.flatMap(m => m.extensions ?? []).filter(e => e.type === 'workspaceView' &&
            e.conditions?.some(c => c.match === 'AppBlocks.Workspace')).sort((a, b) => (b.weight ?? 0) - (a.weight ?? 0));
        await js(`const views = ${JSON.stringify(views)};
            let element = document.createElement('div');
            document.querySelector('appblocks-dashboard').replaceWith(element);
            const navigation = document.createElement('nav');
            async function open(pathname) {
                const view = views.find(view => view.meta.pathname === pathname) || views[0];
                const {default: View} = await import(${JSON.stringify(pathBase)} + view.element);
                if (!(element instanceof View)) { const next = new View(); element.replaceWith(next); element = next; }
                element.manifest = view;
            }
            for (const view of views) {
                const tab = document.createElement('button'); tab.setAttribute('role', 'tab'); tab.textContent = view.meta.label;
                tab.onclick = () => open(view.meta.pathname); navigation.append(tab);
            }
            document.body.prepend(navigation);
            document.addEventListener('click', event => {
                const link = event.composedPath().find(node => node instanceof HTMLAnchorElement && node.href.includes('/workspace/appblocks/view/'));
                if (link) { event.preventDefault(); open(new URL(link.href).pathname.split('/').at(-1)); }
            });
            open(new URL(location.href).searchParams.get('view') || 'forms');`);
    } else {
        const asset = await runtimeAsset(path);
        if (!asset) return false;
        await route.fulfill(asset);
    }
    return true;
}
