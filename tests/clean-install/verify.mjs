import assert from 'node:assert/strict';
import { readFile, readdir, mkdir, writeFile } from 'node:fs/promises';
import { existsSync } from 'node:fs';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { randomBytes, createHash } from 'node:crypto';

const root = fileURLToPath(new URL('../../', import.meta.url));
const site = resolve(process.env.APPBLOCKS_CLEAN_SITE || resolve(root, 'artifacts/clean-install/site'));
const url = process.env.APPBLOCKS_CLEAN_URL || 'http://localhost:5189';
assert.ok(['localhost', '127.0.0.1'].includes(new URL(url).hostname), 'Use a disposable local site.');
import { request, chromium, expect } from "@playwright/test";
const settings = JSON.parse(await readFile(resolve(site, 'appsettings.Development.json'), 'utf8'));
const unattended = existsSync(resolve(site, 'test-account.json'))
  ? JSON.parse(await readFile(resolve(site, 'test-account.json'), 'utf8')) : settings.Umbraco.CMS.Unattended;
const assets = JSON.parse(await readFile(resolve(site, 'obj/project.assets.json'), 'utf8'));
const libraries = Object.keys(assets.libraries);
assert.ok(!libraries.some(name => /usync|UmbracoAppHost|StarterKit/i.test(name)), 'No non-AppBlocks CMS plugins.');
assert.ok(Object.values(assets.libraries).every(library => library.type === 'package'), 'Consume NuGet packages, not project references.');
const companions = libraries.some(name => name.startsWith('AurorisNet.Umbraco.AppBlocks.InteractiveReports/'));
const pluginNames = ['AccountPickers', 'AntiSpam', 'AntiSpamFormComponent', 'Attachments', 'AttachmentsFormComponent', 'Code', 'Documents', 'GroupPickerDataTypeComponent', 'InteractiveReports', 'InteractiveReportsFormComponent', 'PeoplePickerFormComponent', 'ScheduleFormComponent'];
// The core package installs its default packs in every stage, and each reports its own definitions.
const defaultPacks = ['BasicDataTypeComponents', 'ConditionsDataTypeComponents', 'ContentFormComponents', 'LayoutFormComponents', 'BasicFormComponents', 'BasicListFormComponents', 'TabularFormComponent'];
assert.ok(defaultPacks.every(name => libraries.some(id => id.startsWith('AurorisNet.Umbraco.AppBlocks.' + name + '/'))), 'The core package brings its default packs');
const installedPlugins = pluginNames.filter(name => libraries.some(id => id.startsWith('AurorisNet.Umbraco.AppBlocks.' + name + '/')));
const documents = libraries.some(name => name.startsWith('AurorisNet.Umbraco.AppBlocks.Documents/'));
const output = resolve(site, '../results');
const stage = process.env.APPBLOCKS_CLEAN_STAGE || (companions ? 'companions' : 'core');
assert.deepEqual(installedPlugins, stage === 'core' ? [] : pluginNames, 'The site receives only its selected plugins');
await mkdir(output, { recursive: true });
const results = [];
function passed(message) { results.push(message); console.log('PASS ' + message); }
function key(name) {
  const bytes = createHash('sha256').update('AppBlocks.Blocks.v1:standalone-demo:' + name).digest().subarray(0, 16);
  return [Buffer.from(bytes.subarray(0, 4)).reverse().toString('hex'), Buffer.from(bytes.subarray(4, 6)).reverse().toString('hex'), Buffer.from(bytes.subarray(6, 8)).reverse().toString('hex'), bytes.subarray(8, 10).toString('hex'), bytes.subarray(10).toString('hex')].join('-');
}

const anonymous = await request.newContext({ baseURL: url });
const security = '/umbraco/management/api/v1/security/back-office';
// The backoffice shell can respond before unattended installation has finished.
let login;
for (let attempt = 0; attempt < 90; attempt++) {
  login = await anonymous.post(security + '/login', { data: { username: unattended.UnattendedUserEmail, password: unattended.UnattendedUserPassword } });
  if (login.status() !== 503) break;
  await new Promise(resolve => setTimeout(resolve, 1000));
}
assert.ok(login.ok(), `Administrator login: ${login.status()} ${await login.text()}`);
const verifier = randomBytes(32).toString('base64url');
const redirect = url + '/umbraco/oauth_complete';
const authorization = await anonymous.get(security + '/authorize?' + new URLSearchParams({
  client_id: 'umbraco-back-office', response_type: 'code', redirect_uri: redirect,
  code_challenge: createHash('sha256').update(verifier).digest('base64url'), code_challenge_method: 'S256', state: 'clean-install',
}), { maxRedirects: 0 });
assert.equal(authorization.status(), 302, await authorization.text());
const code = new URL(authorization.headers().location).searchParams.get('code');
const exchange = await anonymous.post(security + '/token', { form: { grant_type: 'authorization_code', client_id: 'umbraco-back-office', redirect_uri: redirect, code, code_verifier: verifier } });
assert.ok(exchange.ok(), 'Obtain management API token');
const token = (await exchange.json()).access_token;
const admin = await request.newContext({ baseURL: url, storageState: await anonymous.storageState(), extraHTTPHeaders: { Authorization: 'Bearer ' + token } });
await anonymous.dispose();
const publicClient = await request.newContext({ baseURL: url });
passed('Fresh Umbraco administrator can sign in');

const packages = ['AppBlocks', ...defaultPacks.map(name => 'AppBlocks.' + name), ...installedPlugins.filter(name => name !== 'Code' && name !== 'AccountPickers' && name !== 'AntiSpam' && name !== 'Attachments').map(name => 'AppBlocks.' + name)];
// An unattended site's management API accepts logins while its started notification is still installing definitions.
await expect.poll(async () => {
  const response = await admin.get('/umbraco/management/api/v1/appblocks/definitions');
  assert.ok(response.ok(), await response.text());
  const status = await response.json();
  return status.packages.filter(item => item.declared > 0 && item.installed === item.declared).map(item => item.id).sort();
}, { timeout: 90000, intervals: [1000, 2000, 5000], message: 'The packages install their definitions on first boot' }).toEqual([...packages].sort());
for (const name of packages) {
  const unit = name.slice('AppBlocks.'.length);
  const project = name === 'AppBlocks' ? resolve(root, 'src/AppBlocks') :
    ['components', 'plugins'].map(folder => resolve(root, folder, unit, 'src')).find(existsSync);
  assert.ok(project, 'Definition owner: ' + name);
  let count = 0;
  for (const [folder, endpoint] of [['ContentTypes', 'document-type'], ['DataTypes', 'data-type']]) {
    const directory = resolve(project, 'Schema', folder);
    if (!existsSync(directory)) continue;
    for (const file of await readdir(directory)) {
      if (!file.endsWith('.xml')) continue;
      const xml = await readFile(resolve(directory, file), 'utf8');
      const match = folder === 'DataTypes' ? xml.match(/<DataType\b[^>]*\bDefinition="([^"]+)"/) : xml.match(/<Info>\s*<Key>([^<]+)<\/Key>/);
      assert.ok(match, 'Schema key: ' + file);
      const key = match[1];
      const response = await admin.get(`/umbraco/management/api/v1/${endpoint}/${key}`);
      assert.ok(response.ok(), `${name}/${file}: ${response.status()} ${await response.text()}`);
      const definition = await response.json();
      assert.equal(definition.id, key);
      if (key === '97b36051-4abe-e750-6667-9cb7ee6a9a99') {
        const pluginBlocks = {
          AntiSpamFormComponent: 'bb529b16-87cc-a2f5-2806-165bb5edcd8c',
          AttachmentsFormComponent: '0ebcb1a4-fee4-67c0-ffeb-000cf35c2be6',
          InteractiveReportsFormComponent: '9c1967ea-a547-54e4-524c-02ac6c281a06',
          PeoplePickerFormComponent: '56d572c9-2339-06cc-1ce8-4276cd9eeb7b',
          ScheduleFormComponent: 'e3f870e7-e565-c78a-a924-8853afc0acac',
        };
        await expect.poll(async () => {
          const grid = await admin.get('/umbraco/management/api/v1/data-type/' + key);
          assert.ok(grid.ok(), await grid.text());
          const blocks = (await grid.json()).values.find(property => property.alias === 'blocks').value;
          const offered = new Set(blocks.map(block => block.contentElementTypeKey));
          return Object.keys(pluginBlocks).filter(name => offered.has(pluginBlocks[name]));
        }, { timeout: 90000, message: 'The Forms container offers each installed plugin block' })
          .toEqual(installedPlugins.filter(name => Object.hasOwn(pluginBlocks, name)));
        passed('The Forms container offers exactly the installed plugin blocks');
      }
      if (key === 'e40346b8-4576-8645-4dff-f8032990c127') {
        assert.equal(definition.editorAlias, 'Umbraco.SingleBlock');
        assert.equal(definition.editorUiAlias, 'Umb.PropertyEditorUi.BlockSingle');
        passed('Form Interface installs with the native Single Block editor');
      }
      if (key === '0ec4f87b-ecaf-9c30-dbce-df5a5ade88f4') {
        const expectedChildren = ['6a79805a-4170-811d-64a8-83ee1422bade',
          ...(companions ? ['e9054289-9e09-1611-f0d7-022d87544f77'] : []), '82c174da-0007-7152-7971-05a4936aed08',
          '299d9d6d-c1f6-4391-914d-38141159a69b'];
        assert.deepEqual(definition.allowedDocumentTypes.sort((a, b) => a.sortOrder - b.sortOrder).map(child => child.documentType.id), expectedChildren);
        passed('Fresh Data sources structure includes exactly the installed child types');
      }
      const folderPath = xml.match(/\bFolders="([^"]+)"/)?.[1];
      assert.ok(folderPath === 'AppBlocks' || folderPath?.startsWith('AppBlocks/'), `${name}/${file}: AppBlocks folder`);
      const ancestors = await admin.get(`/umbraco/management/api/v1/tree/${endpoint}/ancestors?descendantId=${key}`);
      assert.ok(ancestors.ok(), `${name}/${file}: folder tree ${ancestors.status()}`);
      const folderNames = (await ancestors.json()).filter(item => item.id !== key).map(item => item.name);
      assert.deepEqual(folderNames.sort(), folderPath.split('/').map(name => decodeURIComponent(name.replaceAll('+', ' '))).sort(), `${name}/${file}: backoffice folders`);
      count++;
    }
  }
  assert.ok(count > 0, 'No native definitions checked for ' + name);
  passed(`${name}: all ${count} embedded schema definitions installed automatically in AppBlocks backoffice folders`);
}
const connections = await admin.get('/umbraco/management/api/v1/appblocks/connections');
assert.ok(connections.ok(), await connections.text());
assert.ok((await connections.json()).some(item => item.name === 'AppBlocksDb' && item.isDefault && item.provider === 'sqlite'));
passed('Default separate AppBlocks SQLite connection is available');
const tables = await admin.get('/umbraco/management/api/v1/appblocks/tables?connection=AppBlocksDb');
assert.ok(tables.ok(), await tables.text());
const connectionTest = await admin.post('/umbraco/management/api/v1/appblocks/connections/test', { data: { name: 'AppBlocksDb', provider: 'sqlite' } });
assert.ok(connectionTest.ok(), await connectionTest.text());
passed('The default application database opens, lists tables and passes connection testing');
for (const path of ['/umbraco/management/api/v1/appblocks/connections', '/umbraco/management/api/v1/appblocks/forms']) {
  assert.ok([401, 403].includes((await publicClient.get(path)).status()), 'Anonymous management request denied: ' + path);
}
passed('Management endpoints reject anonymous access');
const assetRoots = [resolve(root, 'src/AppBlocks/wwwroot'), ...[...defaultPacks, ...installedPlugins].map(name => ['plugins', 'components'].map(folder => resolve(root, folder, name, 'src/wwwroot')).find(existsSync)).filter(Boolean)];
for (const base of assetRoots) {
  for (const file of await readdir(base, { recursive: true })) {
    if (!/\.(js|css|json)$/.test(file)) continue;
    const response = await publicClient.get('/' + file.replaceAll('\\', '/'));
    assert.ok(response.ok(), `Packaged asset ${file}: ${response.status()}`);
    assert.equal(await response.text(), await readFile(resolve(base, file), 'utf8'), `Packaged asset matches source: ${file}`);
  }
}
passed('Every packaged JavaScript, CSS and extension manifest is served and matches source');

const appBlocksLibraries = Object.entries(Object.values(assets.targets)[0]).filter(([name]) => name.startsWith('AurorisNet.Umbraco.AppBlocks'));
assert.deepEqual(appBlocksLibraries.flatMap(([, library]) => Object.keys(library.contentFiles ?? {})), [], 'The packages add no content files to a site project');
const installedDrivers = !!settings.AppBlocksDemo?.SeedContent;
const drivers = [
  { provider: 'postgres', package: 'Npgsql', assembly: 'Npgsql.dll', connectionString: 'Host=127.0.0.1;Port=1;Database=probe;Username=probe;Password=driver-probe-secret;Timeout=1' },
  { provider: 'oracle', package: 'Oracle.ManagedDataAccess.Core', assembly: 'Oracle.ManagedDataAccess.dll', connectionString: 'Data Source=127.0.0.1:1/probe;User Id=probe;Password=driver-probe-secret;Connection Timeout=1' },
  { provider: 'oracle11g', package: 'Oracle.ManagedDataAccess.Core', assembly: 'Oracle.ManagedDataAccess.dll', connectionString: 'Data Source=127.0.0.1:1/probe;User Id=probe;Password=driver-probe-secret;Connection Timeout=1' },
];
assert.ok(!existsSync(resolve(site, 'bin/Debug/net10.0/oracle/Oracle.ManagedDataAccess.dll')), 'No obsolete bundled Oracle driver');
for (const driver of drivers) {
  assert.ok(appBlocksLibraries.every(([, library]) => !Object.hasOwn(library.dependencies ?? {}, driver.package)), `AppBlocks packages do not depend on ${driver.package}`);
  assert.equal(libraries.some(name => name.startsWith(driver.package + '/')), installedDrivers, `${driver.package} is present only after the site installs it`);
  assert.equal(existsSync(resolve(site, 'bin/Debug/net10.0', driver.assembly)), installedDrivers, `${driver.assembly} reaches the output only after the site installs it`);
  if (!installedDrivers) {
    for (const action of ['', '/test']) {
      const response = await admin.post('/umbraco/management/api/v1/appblocks/connections' + action, {
        data: { name: 'missing-' + driver.provider, provider: driver.provider, connectionString: driver.connectionString },
      });
      assert.equal(response.status(), 422, `Missing ${driver.package} returns a validation error when ${action ? 'testing' : 'saving'}`);
      const problem = await response.json();
      assert.ok(problem.detail.includes(`Add the ${driver.package} package`), problem.detail);
      assert.ok(!JSON.stringify(problem).includes('driver-probe-secret'), 'Driver errors do not expose credentials');
    }
  }
}
passed('AppBlocks packages leave PostgreSQL and Oracle drivers to the site');
if (!installedDrivers) {
  const saved = await admin.get('/umbraco/management/api/v1/appblocks/connections');
  assert.ok(saved.ok(), await saved.text());
  assert.ok(!(await saved.json()).some(connection => connection.name.startsWith('missing-')), 'Failed driver validation saves no connections');
  passed('Saving and testing without optional drivers names the required package');
} else {
  assert.ok(settings.Umbraco.CMS.TypeFinder.AdditionalAssemblyExclusionEntries.includes('Oracle.ManagedDataAccess'), 'The site excludes Oracle from the Umbraco assembly scan');
  // The probe runs from the started notification, which can finish after the site first answers.
  for (let attempt = 0; attempt < 30 && !existsSync(resolve(site, 'driver-probe.json')); attempt++) await new Promise(done => setTimeout(done, 1000));
  const probe = JSON.parse(await readFile(resolve(site, 'driver-probe.json'), 'utf8'));
  assert.match(probe.postgres, /^Npgsql\.NpgsqlException:/, 'PostgreSQL loads and reports the closed port: ' + probe.postgres);
  for (const provider of ['oracle', 'oracle11g']) {
    assert.match(probe[provider], /^Oracle\.ManagedDataAccess\.Client\.OracleException:/, `${provider} loads and reports the closed port: ` + probe[provider]);
  }
  passed('Site-installed PostgreSQL and Oracle drivers load and attempt connections');
}

if (settings.AppBlocksDemo?.SeedContent) {
  const path = '/a-normal-content-page/';
  const publicPage = await publicClient.get(path);
  assert.ok(publicPage.ok(), await publicPage.text());
  // The page has no Public Access: the demo's form class asks for a sign-in, and its report blocks are public.
  const publicHtml = await publicPage.text();
  assert.match(publicHtml, /Sign in to use this form/);
  assert.doesNotMatch(publicHtml, /data-app-form/);
  assert.match(publicHtml, /data-app-report/);
  const privatePage = await admin.get(path);
  assert.ok(privatePage.ok(), await privatePage.text());
  assert.match(await privatePage.text(), /data-app-form/);
  for (const prefix of ['main', 'side']) {
    const endpoint = `/api/forms/${key('page')}/${key(prefix + '-form')}`;
    assert.equal((await publicClient.get(endpoint + `?${prefix}Id=1`)).status(), 403);
    const loaded = await admin.get(endpoint + `?${prefix}Id=1`);
    assert.ok(loaded.ok(), await loaded.text());
    const original = await loaded.json();
    const headers = { RequestVerificationToken: original.antiforgeryToken };
    const body = { definitionVersion: original.definitionVersion, checksum: original.record.checksum, values: { title: original.record.values.title } };
    assert.equal((await admin.put(endpoint + '/1', { data: body })).status(), 400, 'CSRF protection');
    assert.equal((await admin.put(endpoint + '/1', { headers, data: { ...body, definitionVersion: 'old' } })).status(), 409, 'Stale definition protection');
    assert.equal((await admin.put(endpoint + '/1', { headers, data: { ...body, values: { title: null } } })).status(), 422, 'Required field validation');
    const changed = await admin.put(endpoint + '/1', { headers, data: { ...body, values: { title: 'Clean install update' } } });
    assert.ok(changed.ok(), await changed.text());
    const updated = (await changed.json()).record;
    assert.equal(updated.values.title, 'Clean install update');
    const expectedStatus = original.record.checksum ? 409 : 200;
    assert.equal((await admin.put(endpoint + '/1', { headers, data: body })).status(), expectedStatus, 'The form honors its data source concurrency mode');
    const restored = await admin.put(endpoint + '/1', { headers, data: { ...body, checksum: updated.checksum } });
    assert.ok(restored.ok(), await restored.text());
    passed(`Native ${prefix === 'main' ? 'Block List' : 'Block Grid'} form reads and updates; validation, CSRF and concurrency checks work`);
    if (companions) {
      const report = `/api/reports/page-${key('page').replaceAll('-', '')}-${key(prefix + '-report').replaceAll('-', '')}`;
      const publicReport = await publicClient.get(report + '/default');
      assert.equal(publicReport.status(), 200, 'A report on an unprotected page is public');
      assert.match(await publicReport.text(), /A task from a normal content page/);
      assert.deepEqual(await (await publicClient.get(report)).json(), [], 'An anonymous visitor sees no saved views');
      assert.ok(!(await (await publicClient.get(report + '/schema')).json()).features.includes('savedReports'), 'Saving is not offered to an anonymous visitor');
      const response = await admin.get(report + '/default');
      assert.ok(response.ok(), await response.text());
      assert.match(await response.text(), /A task from a normal content page/);
      const schemaResponse = await admin.get(report + '/schema');
      assert.ok(schemaResponse.ok(), await schemaResponse.text());
      const state = (await schemaResponse.json()).defaultState;
      const query = await admin.post(report + '/query', { data: state });
      assert.ok(query.ok(), await query.text());
      const saved = await admin.post(report + '/saved', { data: { title: 'Clean installation view ' + randomBytes(4).toString('hex'), state } });
      assert.ok(saved.ok(), await saved.text());
      const savedId = (await saved.json()).id;
      const reopened = await admin.get(report + '/' + savedId);
      assert.ok(reopened.ok(), await reopened.text());
      assert.match(await reopened.text(), /Clean installation view/);
      const deleted = await admin.delete('/api/reports/' + savedId);
      assert.ok(deleted.ok(), await deleted.text());
      passed(`${prefix} report executes its block-owned SQL source, publicly on an unprotected page and without saved views`);
      passed(`${prefix} report queries, saves, reopens and deletes a view in the default application database`);
    }
  }
  const inventory = await admin.get('/umbraco/management/api/v1/appblocks/forms');
  assert.equal((await inventory.json()).forms.filter(form => form.pageKey === key('page')).length, 2);
  const sample = await admin.get(`/umbraco/management/api/v1/appblocks/forms/${key('page')}/${key('main-form')}/sample`);
  assert.ok(sample.ok()); assert.match(await sample.text(), /JsonPropertyName\("title"\)/);
  passed('Forms inventory discovers both native forms and generates their C# samples');
  const attachments = `/api/attachments/${key('page')}/${key('files')}`;
  const listed = await admin.get(attachments + '?mainId=1');
  assert.ok(listed.ok(), await listed.text());
  const attachmentState = await listed.json();
  assert.ok(attachmentState.canWrite);
  const attachmentHeaders = { RequestVerificationToken: attachmentState.antiforgeryToken };
  const multipart = { file: { name: 'clean-install.txt', mimeType: 'text/plain', buffer: Buffer.from('Clean installation upload') } };
  assert.equal((await publicClient.get(attachments + '?mainId=1')).status(), 403);
  assert.equal((await admin.post(attachments + '?mainId=1', { multipart })).status(), 400);
  const uploaded = await admin.post(attachments + '?mainId=1', { headers: attachmentHeaders, multipart });
  assert.ok(uploaded.ok(), await uploaded.text());
  const file = await uploaded.json();
  const download = await admin.get(`${attachments}/${file.id}?mainId=1`);
  assert.ok(download.ok(), await download.text());
  assert.equal(await download.text(), 'Clean installation upload');
  assert.match(download.headers()['content-disposition'], /attachment/);
  const removed = await admin.delete(`${attachments}/${file.id}?mainId=1`, { headers: attachmentHeaders });
  assert.ok(removed.ok(), await removed.text());
  assert.equal((await admin.get(`${attachments}/${file.id}?mainId=1`)).status(), 404);
  passed('Attachments upload, download and removal work in the default database with authorization and CSRF protection');
  if (documents) {
    const endpoint = '/api/paper-reports/' + key('document');
    assert.equal((await publicClient.get(endpoint)).status(), 403);
    const document = await admin.get(endpoint);
    assert.ok(document.ok(), await document.text());
    assert.match(document.headers()['content-type'], /text\/html/);
    assert.match(await document.text(), /Clean installation document/);
    assert.match(await document.text(), /A task from a normal content page/);
    assert.match(document.headers()['cache-control'], /no-store/);
    passed('Documents render self-contained authorized HTML without an external PDF service');
  }
}

const browser = await chromium.launch({ headless: true, ...(existsSync(chromium.executablePath()) ? {} : { executablePath: process.env.BROWSER_PATH || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe' }) });
const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
page.setDefaultTimeout(15000);
page.setDefaultNavigationTimeout(20000);
try {
  const errors = [];
  const stampedEntries = new Set();
  page.on('pageerror', error => errors.push(error.message));
  page.on('response', async response => {
    const resource = new URL(response.url());
    if (response.ok() && resource.searchParams.has('umb__rnd'))
      stampedEntries.add(resource.pathname);
    // The reports library deliberately probes this opt-in diagnostic endpoint, which is disabled by default.
    if (response.status() >= 400 && new URL(response.url()).pathname.startsWith('/api/') && !new URL(response.url()).pathname.endsWith('/whoami'))
      console.log(`HTTP ${response.status()} ${response.request().method()} ${new URL(response.url()).pathname}: ${(await response.text()).slice(0, 1000)}`);
  });
  await page.goto(url + '/umbraco');
  await page.getByRole('textbox').nth(0).fill(unattended.UnattendedUserEmail);
  await page.getByRole('textbox').nth(1).fill(unattended.UnattendedUserPassword);
  await page.getByRole('button', { name: 'Login', exact: true }).click();
  await page.locator('umb-backoffice').waitFor();
  await page.goto(url + '/umbraco/section/settings/workspace/appblocks');
  await page.locator('appblocks-dashboard').waitFor();
  await page.getByRole('tab', { name: 'Connections', exact: true }).click();
  await page.getByRole('row').filter({ hasText: 'AppBlocks database' }).waitFor();
  await page.screenshot({ path: resolve(output, stage + '-dashboard.png'), fullPage: true });
  const preview = await page.evaluate(async () => {
    const { umbExtensionsRegistry, createExtensionApiByAlias } = await import('@umbraco-cms/backoffice/extension-registry');
    const aliases = umbExtensionsRegistry.getByAlias('AppBlocks.BlockTypeAliases').meta.aliases;
    const keyOf = alias => Object.keys(aliases).find(key => aliases[key] === alias);
    const { nestedBlockPreviews } = await import('/App_Plugins/ApplicationBlocks/block-preview.js');
    const block = document.createElement('app-block-preview');
    const keys = [keyOf('appText'), keyOf('appUmbracoAccountPicker')].filter(Boolean);
    const contentData = keys.map((contentTypeKey, index) => ({ key: String(index), contentTypeKey }));
    contentData[0].values = [{ alias: 'field', value: 'title' }];
    const items = contentData.map(item => ({ contentKey: item.key }));
    const layout = { 'Umbraco.BlockGrid': items };
    const { enclosingForm, writableTextBindings } = await import('/App_Plugins/ApplicationBlocks/form-context.js');
    const form = enclosingForm([...contentData, { key: 'form', contentTypeKey: keyOf('appForm') }],
      [{ contentKey: 'form', areas: [{ items }] }], contentData[0].key);
    const writable = [...writableTextBindings(form)];
    const condition = await createExtensionApiByAlias(block, 'AppBlocks.PropertyValuePreset.BlockCondition');
    const preset = await condition.processValue(undefined, {}, {}, {
      entityType: 'block', alias: 'comparison', entityTypeUnique: keyOf('appVisibilityCondition'),
    });
    const region = nestedBlockPreviews.get('appRegion');
    const regions = [
      region({ heading: '  ' }, { collapsible: true }),
      region({ heading: 'Section' }, { collapsible: '0' }),
      region({ heading: 'Section' }, { collapsible: true }),
    ];
    return { html: block.nestedGrid({ contentData, layout }), preset, hasPicker: keys.length === 2, regions, writable };
  });
  assert.match(preview.html, /<input disabled type="text"/);
  assert.equal(preview.hasPicker, installedPlugins.includes('PeoplePickerFormComponent'));
  assert.equal(preview.html.includes('Find account'), preview.hasPicker);
  assert.equal(preview.preset, 'Always visible');
  assert.deepEqual(preview.writable, ['title']);
  assert.equal(preview.regions[0], '');
  assert.equal(preview.regions[1], '<h3>Section</h3>');
  assert.match(preview.regions[2], /Collapsible region/);
  passed('The installed definitions resolve nested block previews and condition presets');
  const catalogueRequests = [];
  const trackCatalogue = request => { if (request.url().includes('/application-blocks/catalogue')) catalogueRequests.push(request); };
  page.on('request', trackCatalogue);
  await page.evaluate(async ({ withReports, withPickers }) => {
    const { umbExtensionsRegistry } = await import('@umbraco-cms/backoffice/extension-registry');
    const { createExtensionElement } = await import('@umbraco-cms/backoffice/extension-api');
    const names = ['FormClassPicker', 'FieldPicker', ...(withPickers ? ['WritableTextFieldPicker'] : []), 'ApiRoute', 'ApiEndpointTest',
      'ParentFormPicker', 'DataSourcePicker', ...(withReports ? ['OpenForm', 'CreateForm', 'ReportSource'] : [])];
    for (const name of names) {
      const manifest = umbExtensionsRegistry.getByAlias('AppBlocks.' + name);
      if (!manifest || !await createExtensionElement(manifest)) throw new Error('Could not load ' + name);
    }
  }, { withReports: companions, withPickers: installedPlugins.includes('PeoplePickerFormComponent') });
  for (const entry of ['ApplicationBlocks/field-picker-element.js', 'ApplicationBlocks/parent-form-picker-element.js',
      'ApplicationBlocks/data-source-picker-element.js', 'DataSourceAuthoring/api-route-element.js'])
    assert.ok(stampedEntries.has('/App_Plugins/' + entry), 'Umbraco loads the stamped ' + entry);
  await page.locator('appblocks-dashboard').evaluate(dashboard => {
    const probe = document.createElement('div'); probe.id = 'catalogue-probe';
    for (let i = 0; i < 3; i++) probe.append(document.createElement('appblocks-form-class-picker'));
    dashboard.shadowRoot.append(probe);
  });
  await page.waitForFunction(dashboard => [...dashboard.shadowRoot.querySelectorAll('appblocks-form-class-picker')]
    .every(picker => picker.catalogue), await page.locator('appblocks-dashboard').elementHandle());
  assert.equal(catalogueRequests.length, 1, 'Native picker repositories share one authenticated catalogue request');
  page.off('request', trackCatalogue);
  await page.locator('appblocks-dashboard').evaluate(dashboard => dashboard.shadowRoot.querySelector('#catalogue-probe').remove());
  passed('Native picker repositories share the catalogue using Umbraco authentication');
  await page.goto(url + '/umbraco/section/settings/workspace/appblocks/view/definitions');
  await page.getByRole('heading', { name: 'Package definitions', exact: true }).waitFor();
  await page.goto(url + '/umbraco/section/settings/workspace/appblocks/view/setup');
  await page.locator('appblocks-dashboard .setup').waitFor();
  if (installedPlugins.includes('Attachments')) await page.locator('[data-feature="uploads"]').waitFor();
  else await expect(page.locator('[data-feature="uploads"]')).toHaveCount(0);
  await page.getByRole('tab', { name: 'Getting started', exact: true }).click();
  await page.getByRole('heading', { name: 'Choose what the form edits', exact: true }).waitFor();
  if (documents) {
    await page.getByRole('tab', { name: 'Documents', exact: true }).click();
    await page.locator('appblocks-documents-settings').getByRole('heading', { name: 'Documents', exact: true }).waitFor();
  }
  passed('Native workspace views support direct URLs, form guidance and installed companions');
  await page.getByRole('tab', { name: 'Business rules', exact: true }).click();
  await page.getByRole('heading', { name: 'Business rules for AppBlocks forms', exact: true }).waitFor();
  assert.match(await page.locator('appblocks-business-rules pre code').first().textContent(), /using AurorisNet.AppBlocks\.Forms;/);
  await page.screenshot({ path: resolve(output, stage + '-business-rules.png'), fullPage: true });
  await page.getByRole('navigation', { name: 'Business rules sections' }).getByRole('link', { name: 'Ownership and record status', exact: true }).click();
  assert.equal(await page.locator('appblocks-business-rules').evaluate(element => element.shadowRoot.activeElement?.textContent), 'Ownership and record status');
  passed('Business rules help renders in the backoffice with code examples and section navigation');
  await page.getByRole('tab', { name: 'Connections', exact: true }).click();
  await page.getByRole('row').filter({ hasText: 'AppBlocks database' }).waitFor();
  if (settings.AppBlocksDemo?.SeedContent) {
    const formUrl = url + '/a-normal-content-page/?mainId=1&sideId=1#app-form-' + key('main-form').replaceAll('-', '');
    const response = await page.goto(formUrl);
    assert.match((await response.allHeaders())['set-cookie'] || '', /\.AspNetCore\.Antiforgery\./,
      'The first page response establishes the antiforgery cookie before parallel form loads');
    const openedForm = page.locator('dialog[open][data-app-form-panel] [data-app-form]');
    const field = openedForm.locator('[data-field="title"]');
    await field.waitFor();
    await page.waitForFunction(() => document.querySelector('dialog[open] [data-field="title"]')?.value === 'A task from a normal content page');
    await field.fill('Browser edit from clean installation');
    await openedForm.locator('[data-save]').click();
    await page.locator('dialog[open][data-app-form-panel]').waitFor({ state: 'hidden' });
    await page.waitForURL(current => current.hash === '');
    await page.goto(formUrl);
    await page.waitForFunction(() => document.querySelector('dialog[open] [data-field="title"]')?.value === 'Browser edit from clean installation');
    await field.fill('A task from a normal content page');
    await openedForm.locator('[data-save]').click();
    await page.locator('dialog[open][data-app-form-panel]').waitFor({ state: 'hidden' });
    await page.waitForURL(current => current.hash === '');
    await page.reload();
    if (companions) {
      const reports = page.locator('interactive-report');
      await expect(reports).toHaveCount(2);
      for (const report of await reports.all())
        await report.getByRole('cell', { name: 'A task from a normal content page', exact: true }).waitFor();
      for (const asset of ['script[src$="/reports.js"]', 'link[href$="/report.css"]', 'link[href$="/report-print.css"]'])
        assert.equal(await page.locator(asset).count(), 1, 'Native report blocks share ' + asset);
    }
    await page.screenshot({ path: resolve(output, 'native-blocks.png'), fullPage: true });
    await page.getByRole('link', { name: 'Open AppBlocks' }).click();
    await page.locator('appblocks-dashboard').waitFor();
    passed('Browser form edits persist across reload; both native reports render');

    await page.goto(url + '/umbraco/section/content/workspace/document/edit/' + key('page'));
    // The Edit actions in the native grids are shown on hover. Follow their Umbraco workspace links.
    for (const name of ['main-container', 'main-form']) {
      const edit = page.locator('a[href*="/' + key(name) + '/view/content"]').first();
      await edit.evaluate(link => link.click());
    }
    await page.locator('app-parent-form-picker option[value="' + key('side-form') + '"]').waitFor({ state: 'attached' });
    await page.locator('app-field-picker option[value="title"]').waitFor({ state: 'attached' });
    for (const name of ['Field rule', 'Field condition']) {
      await page.getByRole('link', { name: 'Add ' + name, exact: true }).click();
      await page.getByRole('link', { name, exact: true }).click();
    }
    const ruleFields = page.locator('app-rule-field-picker');
    for (let i = 0; i < 3; i++) {
      await ruleFields.nth(i).locator('option[value="title"]').waitFor({ state: 'attached' });
    }
    passed('The native form workspace offers the other form on the page and its nested rule and condition editors list the bound resource fields');
  }
  assert.deepEqual(errors, [], 'Backoffice JavaScript errors');
  passed('Real backoffice sign-in and AppBlocks Connections dashboard render without JavaScript errors');
} catch (error) {
  await page.screenshot({ path: resolve(output, 'failure.png'), fullPage: true });
  console.log(await page.locator('body').ariaSnapshot());
  throw error;
} finally { await browser.close(); }

await writeFile(resolve(output, stage + '.json'), JSON.stringify({ url, packages, results }, null, 2));
await admin.dispose();
await publicClient.dispose();
