import { existsSync, readdirSync } from 'node:fs';
import { readFile } from 'node:fs/promises';
import { extname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const repo = fileURLToPath(new URL('../../', import.meta.url));
const directories = dir => existsSync(dir) ? readdirSync(dir, {withFileTypes: true}).filter(d => d.isDirectory()).map(d => d.name) : [];
export const assetRoots = [
    ...directories(join(repo, 'src')).map(name => join(repo, 'src', name, 'wwwroot')),
    ...directories(join(repo, 'plugins')).map(name => join(repo, 'plugins', name, 'src', 'wwwroot')),
    ...directories(join(repo, 'components')).map(name => join(repo, 'components', name, 'src', 'wwwroot')),
].filter(root => existsSync(join(root, 'App_Plugins')));
export const manifestPaths = assetRoots.flatMap(root =>
    directories(join(root, 'App_Plugins')).map(name => join(root, 'App_Plugins', name, 'umbraco-package.json')).filter(existsSync));
const types = { '.js': 'text/javascript', '.css': 'text/css', '.html': 'text/html', '.json': 'application/json' };

export async function runtimeAsset(pathname) {
    const match = /\/(App_Plugins\/(?:[\w.-]+\/)+[\w.-]+)$/.exec(pathname);
    if (!match || !types[extname(pathname)] || match[1].split('/').includes('..')) return null;
    const file = assetRoots.map(root => join(root, match[1])).find(existsSync);
    return file ? { contentType: types[extname(file)], body: await readFile(file, 'utf8') } : { status: 404, body: '' };
}
