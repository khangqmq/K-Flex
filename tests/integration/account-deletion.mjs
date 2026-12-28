import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { resolve } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';

const root = 'http://127.0.0.1:' + (process.env.WEB_PORT || 8080);
const email = 'a8-' + randomUUID() + '@example.com';
const password = randomUUID();
const suffix = email.slice(3, 11);
const fixture = 'a8-stripe-' + suffix;
const api = 'a8-api-' + suffix;
const docker = (...args) => execFileSync('docker', args, { encoding: 'utf8' }).trim();
const sql = (input) => execFileSync('docker', ['compose', 'exec', '-T', 'postgres',
  'psql', '-X', '-qAt', '-U', 'netflix', '-d', 'netflix', '-v', 'ON_ERROR_STOP=1'],
{ input, encoding: 'utf8' }).trim();

const call = (method, path, { token, body, cookie, accept, raw, origin = root } = {}) => fetch(origin + path, {
  method,
  headers: {
    ...(token && { authorization: 'Bearer ' + token }),
    ...(cookie && { cookie }),
    ...(accept && { accept }),
    ...((body || raw) && { 'content-type': 'application/json' }),
  },
  body: raw ?? (body && JSON.stringify(body)),
});

async function problem(response, status) {
  assert.equal(response.status, status);
  assert.match(response.headers.get('content-type'), /^application\/problem\+json/);
  const data = await response.json();
  assert.equal(data.status, status);
  assert.equal(typeof data.title, 'string');
  assert.equal(typeof data.type, 'string');
  return data;
}

const deletion = '/api/auth/account/delete';
let id;
let profile;
let fixtureStarted = false;
let apiStarted = false;
try {
  assert.equal((await call('GET', '/health/live')).status, 200);
  assert.equal((await call('GET', '/health/ready')).status, 200);
  assert.equal((await call('GET', '/metrics')).status, 404);
  const privacy = await call('GET', '/privacy');
  assert.equal(privacy.status, 200);
  assert.match(await privacy.text(), /app-root/);
  await problem(await call('GET', '/api/unknown', { accept: 'text/html' }), 404);
  await problem(await call('GET', '/api'), 404);
  await problem(await call('POST', '/api/auth/login', { raw: ' '.repeat(1024 * 1024 + 1) }), 413);
  await problem(await call('POST', '/api/auth/login', { raw: '{' }), 400);
  await problem(await call('POST', deletion, { body: { password } }), 401);
  assert.equal((await call('POST', '/api/auth/register', { body: { email, password, profileName: 'Fixture' } })).status, 202);
  const loggedIn = await call('POST', '/api/auth/login', { body: { email, password, rememberMe: true } });
  assert.equal(loggedIn.status, 200);
  const session = await loggedIn.json();
  const token = session.accessToken;
  id = session.accountId;
  const cookie = loggedIn.headers.get('set-cookie').split(';')[0];
  assert.match(id, /^[a-f0-9-]{36}$/i);
  const profiles = await (await call('GET', '/api/profiles', { token })).json();
  profile = profiles[0].id;
  const movie = sql('SELECT id FROM catalog.movies WHERE deleted_at IS NULL LIMIT 1;');
  assert.match(movie, /^[a-f0-9-]{36}$/i);
  sql(`INSERT INTO activity.my_list (profile_id, movie_id) VALUES ('${profile}', '${movie}');
       INSERT INTO activity.progress (profile_id, movie_id, position_ms, playback_epoch, report_seq)
           VALUES ('${profile}', '${movie}', 1000, 1, 1);
       INSERT INTO billing.subscriptions (account_id, provider, provider_subscription_id, status, paid_through_at)
           VALUES ('${id}', 'unsupported-fixture', 'sub_fixture', 'active', now() + interval '1 day');`);
  await problem(await call('POST', deletion, { token, body: { password: 'wrong-password' } }), 403);
  await problem(await call('POST', deletion, { token, body: { password } }), 503);
  assert.equal(sql(`SELECT count(*) FROM billing.subscriptions WHERE account_id = '${id}';`), '1');
  assert.equal((await call('GET', '/api/auth/me', { token })).status, 200);

  const postgres = JSON.parse(docker('inspect', docker('compose', 'ps', '-q', 'postgres')))[0];
  const [network] = Object.keys(postgres.NetworkSettings.Networks);
  docker('run', '-d', '--name', fixture, '--network', network, '--mount',
    `type=bind,source=${resolve('tests/integration/stripe-delete-fixture.mjs')},target=/fixture.mjs,readonly`,
    'node:24-alpine', 'node', '/fixture.mjs');
  fixtureStarted = true;
  docker('compose', 'run', '--detach', '--no-deps', '--name', api, '-p', '127.0.0.1::8080',
    '-e', 'Stripe__TestSecretKey=' + ['sk', 'test', 'fixture'].join('_'),
    '-e', `Stripe__BaseUrl=http://${fixture}:8080/v1/`, 'api');
  apiStarted = true;
  const origin = 'http://' + docker('port', api, '8080/tcp');
  let ready = false;
  for (let attempt = 0; attempt < 30 && !ready; attempt++) {
    ready = await fetch(origin + '/health/ready').then(response => response.ok, () => false);
    if (!ready) await delay(500);
  }
  assert.ok(ready, 'Test API did not become ready');
  sql(`UPDATE billing.subscriptions SET provider = 'stripe' WHERE account_id = '${id}';`);
  await problem(await call('POST', deletion, { origin, token, body: { password } }), 503);
  assert.equal(sql(`SELECT count(*) FROM identity.accounts WHERE id = '${id}';`), '1');
  const [deleted, refreshRace, loginRace] = await Promise.all([
    call('POST', deletion, { origin, token, cookie, body: { password } }),
    call('POST', '/api/auth/refresh', { origin, cookie, body: {} }),
    call('POST', '/api/auth/login', { origin, body: { email, password } }),
  ]);
  assert.equal(deleted.status, 204);
  assert.equal(deleted.headers.get('cache-control'), 'no-store');
  assert.match(deleted.headers.get('set-cookie'), /kflex-refresh=;/i);
  const remaining = sql(`SELECT
    (SELECT count(*) FROM identity.accounts WHERE id = '${id}') +
    (SELECT count(*) FROM identity.profiles WHERE id = '${profile}') +
    (SELECT count(*) FROM identity.refresh_families WHERE account_id = '${id}') +
    (SELECT count(*) FROM billing.subscriptions WHERE account_id = '${id}') +
    (SELECT count(*) FROM activity.my_list WHERE profile_id = '${profile}') +
    (SELECT count(*) FROM activity.progress WHERE profile_id = '${profile}');`);
  assert.equal(remaining, '0');
  await problem(await call('GET', '/api/auth/me', { token }), 401);
  for (const raced of [refreshRace, loginRace]) {
    if (raced.status === 200) {
      await problem(await call('GET', '/api/auth/me', { token: (await raced.json()).accessToken }), 401);
    } else {
      await problem(raced, 401);
    }
  }
  await problem(await call('POST', '/api/auth/refresh', { cookie, body: {} }), 401);
  await problem(await call('POST', '/api/auth/login', { body: { email, password } }), 401);
  assert.deepEqual(docker('logs', fixture).split(/\r?\n/), [
    'GET /v1/subscriptions/sub_fixture', 'DELETE /v1/subscriptions/sub_fixture',
    'GET /v1/subscriptions/sub_fixture',
  ]);
  console.log('API Problem Details, health, private metrics, account deletion and session revocation passed.');
} finally {
  if (apiStarted) docker('rm', '-f', api);
  if (fixtureStarted) docker('rm', '-f', fixture);
  if (profile && id) sql(`DELETE FROM activity.progress WHERE profile_id = '${profile}';
    DELETE FROM activity.my_list WHERE profile_id = '${profile}';
    DELETE FROM billing.subscriptions WHERE account_id = '${id}';`);
  sql(`DELETE FROM identity.accounts WHERE email = '${email}';`);
}
