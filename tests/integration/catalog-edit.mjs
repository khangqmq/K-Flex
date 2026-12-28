import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';

const base = 'http://127.0.0.1:' + (process.env.WEB_PORT || '8080');
const id = randomUUID();
const missingId = randomUUID();
const admin = 'a3-admin-' + id + '@example.com';
const viewer = 'a3-viewer-' + id + '@example.com';
const password = randomUUID();
const sql = (query) => execFileSync('docker', [
  'compose', 'exec', '-T', 'postgres', 'psql', '-X', '-U', 'netflix', '-d', 'netflix', '-v', 'ON_ERROR_STOP=1',
], { input: query, encoding: 'utf8' });
const writePath = '/api/admin/catalog/movies/' + id;
const publicPath = '/api/catalog/movies/' + id;
const missingPath = '/api/catalog/movies/' + missingId;
const edit = { title: 'Catalog edit ' + id, overview: 'Updated by the admin.' };

async function call(method, path, token, body) {
  return fetch(base + path, {
    method,
    headers: {
      ...(token && { authorization: 'Bearer ' + token }),
      ...(body && { 'content-type': 'application/json' }),
    },
    body: body && JSON.stringify(body),
  });
}

async function login(email) {
  const response = await call('POST', '/api/auth/login', null, { email, password });
  assert.equal(response.status, 200);
  return (await response.json()).accessToken;
}

try {
  execFileSync('docker', ['compose', 'exec', '-T', 'api', 'dotnet', 'Netflix.Api.dll', 'create-admin', admin],
    { input: password + '\n', stdio: ['pipe', 'pipe', 'pipe'] });
  assert.equal((await call('POST', '/api/auth/register', null, { email: viewer, password, profileName: 'Test' })).status, 202);
  const adminToken = await login(admin);
  const viewerToken = await login(viewer);
  sql(`INSERT INTO catalog.movies (id, title, overview, attribution, release_year)
    VALUES ('${id}', 'Original fixture', 'Old', 'Fixture', 1779);`);

  const warm = await call('GET', publicPath);
  assert.match(warm.headers.get('cache-control'), /public.*s-maxage=20/);
  assert.equal((await warm.json()).movie.title, 'Original fixture');
  const listPath = '/api/catalog/movies?year=1779';
  const originalList = await (await call('GET', listPath)).json();
  assert.equal(originalList.items.find(movie => movie.id === id)?.title, 'Original fixture');
  assert.match((await fetch(base + '/movies')).headers.get('cache-control'), /public.*s-maxage=20/);
  const missing = await call('GET', missingPath);
  assert.equal(missing.status, 404);
  assert.match(missing.headers.get('cache-control'), /public.*s-maxage=8/);
  sql(`INSERT INTO catalog.movies (id, title, overview, attribution) VALUES ('${missingId}', 'Added fixture', '', 'Fixture');`);
  assert.equal((await call('GET', missingPath)).status, 404, 'The negative cache should avoid rereading a missing record');
  assert.equal((await call('PATCH', writePath, null, edit)).status, 401);
  const denied = await call('PATCH', writePath, viewerToken, edit);
  assert.equal(denied.status, 403);
  assert.match(denied.headers.get('cache-control'), /no-store/);
  assert.equal((await call('PATCH', writePath, adminToken, { ...edit, title: '' })).status, 400);
  const saved = await call('PATCH', writePath, adminToken, edit);
  assert.equal(saved.status, 204);
  assert.match(saved.headers.get('cache-control'), /no-store/);
  const updated = await (await call('GET', publicPath)).json();
  assert.equal(updated.movie.title, edit.title, 'After a successful cache invalidation the origin must already show the edit');
  assert.equal(updated.movie.overview, edit.overview);
  const updatedList = await (await call('GET', listPath)).json();
  assert.equal(updatedList.items.find(movie => movie.id === id)?.title, edit.title);
  assert.equal((await call('GET', missingPath)).status, 200, 'The old negative cache must expire with the catalog revision');

  const profiles = await call('GET', '/api/profiles', viewerToken);
  assert.match((await fetch(base + '/profiles')).headers.get('cache-control'), /no-store/);
  const [profile] = await profiles.json();
  for (const page of ['my-list', 'continue-watching']) {
    const response = await call('GET', '/api/profiles/' + profile.id + '/' + page, viewerToken);
    assert.equal(response.status, 200);
    assert.equal(response.headers.get('cache-control'), 'no-store');
  }
  console.log('Admin catalog edit, cache invalidation and private cache headers passed.');
} finally {
  sql(`DELETE FROM catalog.movies WHERE id IN ('${id}', '${missingId}');
    DELETE FROM identity.accounts WHERE email IN ('${admin}', '${viewer}');`);
}
