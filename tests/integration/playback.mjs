import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { setTimeout as delay } from 'node:timers/promises';

const base = 'http://127.0.0.1:' + (process.env.WEB_PORT || '8080');
const response = await fetch(base + '/api/playback/movies/' + randomUUID() + '/sessions', {
  method: 'POST', headers: { 'content-type': 'application/json' },
  body: JSON.stringify({ profileId: randomUUID(), deviceId: randomUUID() }),
});
assert.equal(response.status, 401, 'A playback session requires authentication');

const email = 'playback-' + randomUUID() + '@example.test';
const password = 'A preview password for playback';
const movie = randomUUID();
const asset = randomUUID();
const sql = input => execFileSync('docker', ['compose', 'exec', '-T', 'postgres', 'psql',
  '-X', '-qAt', '-U', 'netflix', '-d', 'netflix', '-v', 'ON_ERROR_STOP=1'], { input, encoding: 'utf8' }).trim();
const compose = (...args) => execFileSync('docker', ['compose', ...args], { stdio: 'ignore' });
async function request(path, body, token, method = 'POST') {
  const headers = token ? { Authorization: 'Bearer ' + token } : {};
  if (body !== undefined) headers['Content-Type'] = 'application/json';
  return fetch(base + '/api/' + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
}

let account;
let workerPaused = false;
try {
  assert.equal((await request('auth/register', { email, password, profileName: 'Playback test' })).status, 202);
  const login = await request('auth/login', { email, password });
  assert.equal(login.status, 200);
  const { accessToken, accountId } = await login.json();
  account = accountId;
  const profileId = sql(`UPDATE identity.accounts SET email_verified_at = now() WHERE id = '${account}';
    SELECT id FROM identity.profiles WHERE account_id = '${account}';`);
  const open = (deviceId, profile = profileId) =>
    request('playback/movies/' + movie + '/sessions', { profileId: profile, deviceId }, accessToken);
  assert.equal((await open(randomUUID())).status, 403, 'Free accounts cannot request a full film');
  sql(`INSERT INTO catalog.movies (id,title,overview,attribution) VALUES ('${movie}','Playback fixture','Review test','Test fixture');
    INSERT INTO media.assets (id,movie_id,source_key,expected_bytes,state,master_playlist_key,duration_ms,upload_expires_at)
      VALUES ('${asset}','${movie}','fixture/${asset}',1,'ready','fixture/${asset}/master.m3u8',120000,now());
    UPDATE catalog.movies SET active_asset_id = '${asset}' WHERE id = '${movie}';
    INSERT INTO billing.subscriptions (account_id,provider,status,paid_through_at)
      VALUES ('${account}','stripe','active',now() + interval '1 day');`);
  assert.equal((await open(randomUUID(), randomUUID())).status, 404);
  const device = randomUUID();
  const opened = await open(device);
  assert.equal(opened.status, 200);
  let session = await opened.json();
  assert.equal(session.positionMs, 0);
  const contenders = [randomUUID(), randomUUID()];
  const starts = await Promise.all(contenders.map(deviceId => open(deviceId)));
  assert.deepEqual(starts.map(response => response.status).sort(), [200, 409],
    'Only one device can take the last slot, even with concurrent requests');
  const secondDevice = contenders[starts.findIndex(response => response.ok)];
  const thirdDevice = contenders[starts.findIndex(response => response.status === 409)];
  const progress = (sequence, positionMs) =>
    request(`playback/sessions/${session.sessionId}/progress`, { sequence, positionMs }, accessToken);
  compose('pause', 'worker');
  workerPaused = true;
  assert.equal((await progress(2, 30000)).status, 204);
  assert.equal((await progress(1, 20000)).status, 204);
  const storedPosition = () => sql(`SELECT position_ms FROM activity.progress WHERE profile_id = '${profileId}'
    AND movie_id = '${movie}';`);
  assert.equal(storedPosition(), '', 'Progress is accepted while PostgreSQL progress has no row');
  const history = () => request('profiles/' + profileId + '/continue-watching', undefined, accessToken, 'GET')
    .then(response => response.json());
  assert.equal((await history()).items[0].positionMs, 30000);
  await delay(1600);
  compose('kill', '-s', 'SIGKILL', 'redis-progress');
  compose('up', '-d', '--wait', 'redis-progress');
  const recovery = Date.now() + 10_000;
  let recovered;
  do {
    const response = await request('profiles/' + profileId + '/continue-watching', undefined, accessToken, 'GET');
    if (response.ok) {
      recovered = (await response.json()).items[0]?.positionMs;
      break;
    }
    await delay(200);
  } while (Date.now() < recovery);
  assert.equal(recovered, 30000, 'Buffered progress survives a Redis process crash');
  const replacement = await open(device);
  assert.equal(replacement.status, 200);
  const reset = await replacement.json();
  assert.equal(reset.positionMs, 30000);
  assert.equal((await progress(3, 50000)).status, 404, 'Reopening a device revokes its previous session');
  assert.equal((await fetch(base + session.playlistUrl)).status, 404, 'The revoked manifest is inaccessible');
  session = reset;
  assert.equal((await progress(1, 12000)).status, 204, 'The new epoch can resume at a lower position');
  assert.equal((await history()).items[0].positionMs, 12000);
  compose('unpause', 'worker');
  workerPaused = false;
  const deadline = Date.now() + 30_000;
  while (storedPosition() !== '12000' && Date.now() < deadline) await delay(200);
  assert.equal(storedPosition(), '12000', 'Worker flushes the newest position within 30s');
  assert.equal((await progress(1, 1000)).status, 204);
  assert.equal((await history()).items[0].positionMs, 12000, 'A replay after flush cannot roll back progress');
  assert.equal((await request(`playback/sessions/${session.sessionId}/progress`,
    { sequence: 2, positionMs: Number.MAX_SAFE_INTEGER, completed: true }, accessToken)).status, 204);
  assert.deepEqual((await history()).items, [], 'Buffered completion removes the movie from Continue Watching');
  assert.equal((await fetch(base + session.playlistUrl.replace('master.m3u8', 'unexpected.mp4'))).status, 404);

  const idle = await open(secondDevice);
  assert.equal(idle.status, 200);
  const idleSession = await idle.json();
  let third = await open(thirdDevice);
  assert.equal(third.status, 409, 'Two active devices occupy both slots');
  const expiryDeadline = Date.now() + 55_000;
  let sequence = 3;
  while (third.status === 409 && Date.now() < expiryDeadline) {
    assert.equal((await request(`playback/sessions/${session.sessionId}/progress`,
      { sequence: sequence++, positionMs: 120000, completed: true }, accessToken)).status, 204,
      'Heartbeat renews the device that is still watching');
    await delay(5000);
    third = await open(thirdDevice);
  }
  assert.equal(third.status, 200, 'The idle device frees its slot when its session expires');
  assert.equal((await request(`playback/sessions/${idleSession.sessionId}/progress`,
    { sequence: 1, positionMs: 0 }, accessToken)).status, 404, 'An expired session cannot be renewed');
  assert.equal((await open(randomUUID())).status, 409, 'The renewed session still occupies a slot');
  const thirdSession = await third.json();
  assert.equal((await request(`playback/sessions/${thirdSession.sessionId}`, undefined, accessToken, 'DELETE')).status, 204);

  sql(`UPDATE billing.subscriptions SET paid_through_at = now() - interval '1 second' WHERE account_id = '${account}';`);
  assert.equal((await progress(sequence++, 35000)).status, 403, 'An expired plan cannot renew a session');
  assert.equal((await open(device)).status, 403);
  assert.equal((await request('auth/logout-all', {}, accessToken)).status, 204);
  assert.equal((await progress(sequence, 35000)).status, 401);
  console.log('Verified two-device limit, idle expiry, heartbeat renewal, Premium expiry, buffered resume, Redis crash recovery and batch flush.');
} finally {
  if (workerPaused) compose('unpause', 'worker');
  if (account) sql(`DELETE FROM activity.progress WHERE movie_id = '${movie}';
    DELETE FROM billing.subscriptions WHERE account_id = '${account}';
    DELETE FROM platform.jobs WHERE payload->>'accountId' = '${account}';
    DELETE FROM identity.accounts WHERE id = '${account}';`);
  sql(`UPDATE catalog.movies SET active_asset_id = NULL WHERE id = '${movie}';
    DELETE FROM media.assets WHERE id = '${asset}';
    DELETE FROM catalog.movies WHERE id = '${movie}';`);
}
