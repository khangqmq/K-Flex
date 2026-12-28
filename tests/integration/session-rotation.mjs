import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';

const web = 'http://127.0.0.1:' + (process.env.WEB_PORT || 8080);
const email = 'b4-' + randomUUID() + '@example.test';
const password = 'B4-fixture-password!';
const sql = input => execFileSync('docker', ['compose', 'exec', '-T', 'postgres', 'psql',
  '-X', '-qAt', '-U', 'netflix', '-d', 'netflix', '-v', 'ON_ERROR_STOP=1'], { input, encoding: 'utf8' }).trim();
const request = (path, body, headers) => fetch(web + '/api/auth/' + path, body === undefined ? { headers } : {
  method: 'POST', headers: { 'Content-Type': 'application/json', ...headers }, body: JSON.stringify(body),
});
const bearer = token => ({ Authorization: 'Bearer ' + token });
const refresh = Cookie => request('refresh', {}, { Cookie });
const checkAccess = async (token, status) =>
  assert.equal((await request('me', undefined, bearer(token))).status, status);

async function session(response, remembered) {
  assert.equal(response.status, 200);
  const header = response.headers.get('set-cookie');
  assert.ok(header, 'A successful refresh must issue a replacement cookie');
  for (const flag of ['httponly', 'secure', 'samesite=strict', 'path=/api/auth']) {
    assert.ok(header.toLowerCase().split(';').some(part => part.trim() === flag), 'Missing cookie flag ' + flag);
  }
  assert.equal(/;\s*max-age=\d+/i.test(header), remembered, 'Preserve cookie lifetime mode');
  return { cookie: header.split(';')[0], access: (await response.json()).accessToken };
}

try {
  assert.equal((await request('register', { email, password, profileName: 'B4 Viewer' })).status, 202);
  const initial = await session(await request('login', { email, password, rememberMe: true }), true);
  const independent = await session(await request('login', { email, password }), false);
  const rotated = await session(await refresh(initial.cookie), true);
  const newest = await session(await refresh(rotated.cookie), true);
  assert.ok(new Set([initial.cookie, rotated.cookie, newest.cookie]).size === 3, 'Rotate on every refresh');
  await checkAccess(newest.access, 200);

  assert.equal((await refresh(initial.cookie)).status, 401);
  assert.equal((await refresh(newest.cookie)).status, 401);
  for (const { access } of [initial, rotated, newest]) await checkAccess(access, 401);
  const active = await session(await refresh(independent.cookie), false);

  const racing = await session(await request('login', { email, password }), false);
  const race = await Promise.all([refresh(racing.cookie), refresh(racing.cookie)]);
  assert.deepEqual(race.map(response => response.status).sort(), [200, 401]);
  const winner = await session(race.find(response => response.ok), false);
  await checkAccess(racing.access, 401);
  await checkAccess(winner.access, 401);
  assert.equal((await refresh(winner.cookie)).status, 401);
  assert.equal(sql(`SELECT count(DISTINCT details->>'familyId') || ':' || count(*)
    FROM identity.audit_log WHERE event_type = 'refresh_token_reuse' AND account_id =
      (SELECT id FROM identity.accounts WHERE email = '${email}');`), '2:2');

  const otherDevice = await session(await request('login', { email, password }), false);
  assert.equal((await request('logout-all', {}, { Cookie: active.cookie })).status, 401);
  const logout = await request('logout-all', {}, { Cookie: active.cookie, ...bearer(active.access) });
  assert.equal(logout.status, 204);
  assert.ok(/^__Secure-kflex-refresh=;/i.test(logout.headers.get('set-cookie') ?? ''));
  for (const device of [active, otherDevice]) {
    await checkAccess(device.access, 401);
    assert.equal((await refresh(device.cookie)).status, 401);
  }
  const nextLogin = await session(await request('login', { email, password }), false);
  await checkAccess(nextLogin.access, 200);
  console.log('B4 session rotation, reuse audit and all-device logout passed.');
} finally {
  sql(`DELETE FROM platform.jobs WHERE kind = 'identity.verify_email' AND dedup_key =
    (SELECT id::text FROM identity.accounts WHERE email = '${email}');
    DELETE FROM identity.audit_log WHERE account_id =
    (SELECT id FROM identity.accounts WHERE email = '${email}');
    DELETE FROM identity.accounts WHERE email = '${email}';`);
}
