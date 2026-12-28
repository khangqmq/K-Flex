import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { createDecipheriv, randomUUID } from 'node:crypto';
import { resolve } from 'node:path';
import { setTimeout as wait } from 'node:timers/promises';

const base = 'http://127.0.0.1:' + (process.env.WEB_PORT || '8080');
const storage = 'http://127.0.0.1:' + (process.env.STORAGE_PORT || '9000') + '/kflex-media/';
const credentials = `${process.env.RUSTFS_ACCESS_KEY || 'netflix-local'}:${process.env.RUSTFS_SECRET_KEY || 'netflix-local-storage'}`;
const compose = (args, options) => execFileSync('docker', ['compose', 'exec', '-T', ...args], options);
const docker = (...args) => execFileSync('docker', args, { encoding: 'utf8' }).trim();
const sql = (input) => compose(['postgres', 'psql', '-XAt', '-U', 'netflix', '-d', 'netflix', '-v', 'ON_ERROR_STOP=1'],
  { input, encoding: 'utf8' }).trim();
function storageRequest(method, key, input) {
  const result = spawnSync('curl', ['--silent', '--show-error', '--aws-sigv4', 'aws:amz:us-east-1:s3',
    '--user', credentials, '--request', method, '--write-out', '\n%{http_code}',
    ...(input ? ['--data-binary', '@-'] : []), storage + key], { input });
  assert.equal(result.status, 0, `Could not reach RustFS using curl (${result.status})`);
  return { body: result.stdout.subarray(0, -4), status: Number(result.stdout.subarray(-3).toString()) };
}
function readObject(key) {
  const result = storageRequest('GET', key);
  assert.equal(result.status, 200, `RustFS did not return ${key}`);
  return result.body;
}
const movie = randomUUID();
const admin = `a6-admin-${movie}@example.com`;
const viewer = `a6-viewer-${movie}@example.com`;
const password = randomUUID();
const startPath = `/api/admin/media/movies/${movie}/uploads`;
const uploadPath = (id) => `/api/admin/media/uploads/${id}`;
const assetKey = (id) => `uploads/${id.replaceAll('-', '')}.source`;
const jobs = [];
const staleAsset = randomUUID();
const staleLease = randomUUID();
const staleOutput = `hls/${staleAsset.replaceAll('-', '')}/${staleLease.replaceAll('-', '')}/v0_00000.ts`;
const faultStorage = 'b3-storage-' + movie;
const competitor = 'b3-competitor-' + movie;
const faultWorker = 'b3-worker-' + movie;
const testContainers = new Set();
let workerStopped = false;

async function testWorker(name, env = []) {
  docker('compose', 'run', '--detach', '--no-deps', '--name', name,
    '-e', 'Tmdb__ReadToken=', '-e', 'Mail__Host=', ...env, 'worker');
  testContainers.add(name);
  await until(() => docker('logs', name).includes('Application started'), 20, 'The test worker did not start');
}

function objects(prefix) {
  const result = storageRequest('GET', '?list-type=2&prefix=' + encodeURIComponent(prefix));
  assert.equal(result.status, 200);
  return [...result.body.toString().matchAll(/<Key>([^<]+)<\/Key>/g)].map(match => match[1]);
}

function job(assetId) {
  const value = sql(`SELECT json_build_object('state', state, 'attempts', attempts, 'lease', lease_token,
    'until', extract(epoch FROM lease_until), 'delay', extract(epoch FROM available_at - now()),
    'error', last_error_code) FROM platform.jobs WHERE kind = 'media.encode' AND dedup_key = '${assetId}';`);
  return value ? JSON.parse(value) : null;
}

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

async function newUpload(token, sizeBytes) {
  const response = await call('POST', startPath, token, { sizeBytes });
  assert.equal(response.status, 200, await response.clone().text());
  const upload = await response.json();
  jobs.push(upload.assetId);
  assert.equal(new URL(upload.uploadUrl).origin, base);
  assert.equal(new URL(upload.uploadUrl).pathname, '/kflex-media/' + assetKey(upload.assetId));
  assert.equal(new URL(upload.uploadUrl).searchParams.get('X-Amz-SignedHeaders'), 'content-length;content-type;host');
  return upload;
}

async function put(upload, bytes) {
  return fetch(upload.uploadUrl, { method: 'PUT', headers: { 'content-type': upload.contentType }, body: bytes });
}

async function until(check, attempts = 60, message = 'Media workflow did not settle') {
  for (let attempt = 0; attempt < attempts; attempt++) {
    const result = await check();
    if (result) return result;
    await wait(1000);
  }
  assert.fail(message);
}

async function ready(token, assetId) {
  await until(async () => {
    const response = await call('GET', uploadPath(assetId), token);
    assert.equal(response.status, 200);
    const { state, errorCode } = await response.json();
    assert.notEqual(state, 'failed', errorCode);
    return state === 'ready';
  });
}

async function sweepAttempts(condition, afterFirstSweep) {
  const due = () => sql(`UPDATE media.encode_attempts SET cleanup_after = now() WHERE ${condition};`);
  due();
  await until(() => sql(`SELECT count(*) FROM media.encode_attempts
    WHERE ${condition} AND first_swept_at IS NULL;`) === '0');
  afterFirstSweep?.();
  due();
  await until(() => sql(`SELECT count(*) FROM media.encode_attempts WHERE ${condition};`) === '0');
}

try {
  compose(['api', 'dotnet', 'Netflix.Api.dll', 'create-admin', admin], { input: password + '\n' });
  assert.equal((await call('POST', '/api/auth/register', null, { email: viewer, password, profileName: 'Test' })).status, 202);
  const adminToken = await login(admin);
  const viewerToken = await login(viewer);
  sql(`INSERT INTO catalog.movies (id, title, overview, attribution) VALUES ('${movie}', 'Media fixture', '', 'Synthetic');`);

  assert.equal((await call('POST', startPath, null, { sizeBytes: 1 })).status, 401);
  assert.equal((await call('POST', startPath, viewerToken, { sizeBytes: 1 })).status, 403);
  assert.equal((await call('POST', startPath, adminToken, { sizeBytes: 0 })).status, 400);
  assert.equal((await call('POST', startPath, adminToken, { sizeBytes: 5 * 1024 ** 3 + 1 })).status, 400);

  const expired = await newUpload(adminToken, 3);
  const expiredPath = uploadPath(expired.assetId);
  const wrongSize = await put(expired, Buffer.from('wrong'));
  assert.equal(wrongSize.status, 403, await wrongSize.text());
  assert.equal((await call('POST', expiredPath + '/complete', adminToken)).status, 409);
  assert.equal((await call('GET', expiredPath, viewerToken)).status, 403);
  const first = await put(expired, Buffer.from('yes'));
  assert.equal(first.status, 200, await first.text());
  assert.equal(readObject(assetKey(expired.assetId)).toString(), 'yes');
  sql(`UPDATE media.assets SET upload_expires_at = now() - interval '1 second' WHERE id = '${expired.assetId}';`);
  await until(() => sql(`SELECT 1 FROM media.assets WHERE id = '${expired.assetId}' AND state = 'abandoned'
    AND source_deleted_at IS NOT NULL;`) === '1');
  assert.equal((await call('POST', expiredPath + '/complete', adminToken)).status, 410);
  assert.equal(storageRequest('GET', assetKey(expired.assetId)).status, 404);

  const clip = compose(['worker', 'ffmpeg', '-nostdin', '-v', 'error', '-f', 'lavfi', '-i',
    'testsrc2=size=640x360:rate=24', '-f', 'lavfi', '-i', 'sine=frequency=880', '-t', '2', '-threads', '2',
    '-c:v', 'libx264', '-c:a', 'aac', '-movflags', 'frag_keyframe+empty_moov', '-f', 'mp4', '-']);
  const older = await newUpload(adminToken, clip.byteLength);
  await testWorker(competitor);
  const encoded = await newUpload(adminToken, clip.byteLength);
  const clipPut = await put(encoded, clip);
  assert.equal(clipPut.status, 200, await clipPut.text());
  const encodedPath = uploadPath(encoded.assetId);
  const completions = await Promise.all([1, 2].map(() => call('POST', encodedPath + '/complete', adminToken)));
  assert.deepEqual(completions.map(response => response.status), [204, 204]);
  await ready(adminToken, encoded.assetId);
  const masterKey = sql(`SELECT asset.master_playlist_key FROM media.assets AS asset JOIN catalog.movies AS movie
    ON movie.active_asset_id = asset.id WHERE asset.id = '${encoded.assetId}' AND asset.duration_ms > 0;`);
  assert.match(masterKey, /^hls\/[a-f0-9]{32}\/[a-f0-9]{32}\/master\.m3u8$/);
  assert.equal(sql(`SELECT count(*) FROM platform.jobs WHERE kind = 'media.encode' AND dedup_key = '${encoded.assetId}';`), '1');
  assert.equal(job(encoded.assetId).attempts, 1, 'Two workers should claim the ordinary job only once');

  sql(`UPDATE identity.accounts SET email_verified_at = now() WHERE email = '${viewer}';
    INSERT INTO billing.subscriptions (account_id, provider, status, paid_through_at)
    SELECT id, 'stripe', 'active', now() + interval '1 day' FROM identity.accounts WHERE email = '${viewer}';`);
  const premiumToken = await login(viewer);
  const profileId = sql(`SELECT profile.id FROM identity.profiles AS profile JOIN identity.accounts AS account
    ON profile.account_id = account.id WHERE account.email = '${viewer}';`);
  const sessionResponse = await call('POST', `/api/playback/movies/${movie}/sessions`, premiumToken,
    { profileId, deviceId: randomUUID() });
  assert.equal(sessionResponse.status, 200, await sessionResponse.clone().text());
  const { playlistUrl, sessionId } = await sessionResponse.json();
  const masterUrl = new URL(playlistUrl, base);
  async function readFromPlayback(path) {
    const url = new URL(path, masterUrl);
    const response = await fetch(url);
    assert.equal(response.status, 200, `Failed to fetch ${path} through playback`);
    assert.match(response.headers.get('cache-control'), /no-store/);
    return Buffer.from(await response.arrayBuffer());
  }

  const masterBytes = await readFromPlayback('master.m3u8');
  assert.deepEqual(masterBytes, readObject(masterKey));
  const master = masterBytes.toString();
  const variants = master.match(/^v\d+\.m3u8$/gm);
  assert.deepEqual(variants, ['v0.m3u8', 'v1.m3u8']);
  for (const [index, variant] of variants.entries()) {
    const playlist = (await readFromPlayback(variant)).toString();
    const key = playlist.match(/^#EXT-X-KEY:METHOD=AES-128,URI="(key\d+\.bin)",IV=0x([a-f0-9]{32})$/mi);
    assert.ok(key, playlist);
    assert.equal(key[1], `key${index}.bin`);
    const segments = playlist.match(/^v\d+_\d+\.ts$/gm);
    assert.ok(segments?.length);
    const keyBytes = await readFromPlayback(key[1]);
    const decipher = createDecipheriv('aes-128-cbc', keyBytes, Buffer.from(key[2], 'hex'));
    const decrypted = Buffer.concat([decipher.update(await readFromPlayback(segments[0])), decipher.final()]);
    assert.equal(decrypted[0], 0x47, 'Decrypted .ts must start with an MPEG transport stream packet');
    assert.equal(decrypted[188], 0x47);
  }
  assert.equal((await call('DELETE', `/api/playback/sessions/${sessionId}`, premiumToken)).status, 204);

  assert.equal((await put(older, clip)).status, 200);
  assert.equal((await call('POST', uploadPath(older.assetId) + '/complete', adminToken)).status, 204);
  await ready(adminToken, older.assetId);
  assert.equal(sql(`SELECT active_asset_id FROM catalog.movies WHERE id = '${movie}';`), encoded.assetId);

  assert.equal(storageRequest('PUT', staleOutput, 'partial').status, 200);
  jobs.push(staleAsset);
  sql(`BEGIN;
    INSERT INTO media.assets (id, movie_id, source_key, expected_bytes, state, upload_expires_at)
    VALUES ('${staleAsset}', '${movie}', '${assetKey(staleAsset)}', 1, 'processing', now());
    INSERT INTO platform.jobs (id, kind, payload, dedup_key, state, attempts, max_attempts, lease_token, lease_until)
    VALUES (gen_random_uuid(), 'media.encode', '{}', '${staleAsset}', 'running', 3, 3, '${staleLease}', now() - interval '10 minutes');
    INSERT INTO media.encode_attempts (lease_token, asset_id, cleanup_after)
    VALUES ('${staleLease}', '${staleAsset}', now() - interval '5 minutes');
    COMMIT;`);
  await until(() => sql(`SELECT 1 FROM media.assets AS asset
    JOIN platform.jobs AS job ON job.dedup_key = asset.id::text AND job.kind = 'media.encode'
    WHERE asset.id = '${staleAsset}' AND asset.state = 'failed' AND asset.error_code = 'lease_expired' AND job.state = 'dead';`) === '1');
  await sweepAttempts(`lease_token = '${staleLease}'`);
  assert.equal(storageRequest('GET', staleOutput).status, 404);

  const recovered = await newUpload(adminToken, clip.byteLength);
  assert.equal((await put(recovered, clip)).status, 200);
  const recoveredPath = uploadPath(recovered.assetId);
  sql(`INSERT INTO platform.jobs (id, kind, payload, dedup_key, max_attempts, available_at)
    VALUES (gen_random_uuid(), 'media.encode', '{}', '${recovered.assetId}', 3, now() + interval '1 day');`);
  assert.equal((await call('POST', recoveredPath + '/complete', adminToken)).status, 500);
  assert.equal(sql(`SELECT state FROM media.assets WHERE id = '${recovered.assetId}';`), 'pending_upload',
    'A failed job insert must roll back the upload confirmation');
  sql(`DELETE FROM platform.jobs WHERE kind = 'media.encode' AND dedup_key = '${recovered.assetId}';`);

  docker('stop', competitor);
  docker('compose', 'stop', 'worker');
  workerStopped = true;
  docker('run', '--detach', '--name', faultStorage, '--network',
    Object.keys(JSON.parse(docker('inspect', docker('compose', 'ps', '-q', 'postgres')))[0].NetworkSettings.Networks)[0],
    '--mount', `type=bind,source=${resolve('tests/integration/media-storage-fixture.mjs')},target=/fixture.mjs,readonly`,
    'node:24-alpine', 'node', '/fixture.mjs');
  testContainers.add(faultStorage);
  const faultEnv = ['-e', `Media__Endpoint=http://${faultStorage}:8080`, '-e', 'Media__CreateBucket=false'];
  await testWorker(faultWorker, faultEnv);
  assert.equal((await call('POST', recoveredPath + '/complete', adminToken)).status, 204);
  const assetPrefix = `hls/${recovered.assetId.replaceAll('-', '')}/`;
  const firstLease = await until(() => {
    const value = job(recovered.assetId);
    return value?.lease && objects(assetPrefix).length === 1 && value;
  }, 25, 'The worker did not write the first object');
  const scratch = '/tmp/kflex-media-worker/encode-' + firstLease.lease.replaceAll('-', '');
  docker('exec', faultWorker, 'test', '-d', scratch);
  await until(() => job(recovered.assetId)?.until > firstLease.until, 18, 'A running encode did not renew its lease');
  docker('start', competitor);
  docker('compose', 'start', 'worker');
  workerStopped = false;
  await wait(2500);
  assert.equal(job(recovered.assetId).lease, firstLease.lease);
  assert.equal(job(recovered.assetId).attempts, 1, 'A competitor must leave a live lease alone');
  docker('kill', '--signal', 'KILL', faultWorker);

  await ready(adminToken, recovered.assetId);
  const published = sql(`SELECT master_playlist_key FROM media.assets WHERE id = '${recovered.assetId}';`);
  const stalePrefix = assetPrefix + firstLease.lease.replaceAll('-', '') + '/';
  assert.ok(!published.startsWith(stalePrefix), 'Only the replacement attempt can publish');
  assert.equal(job(recovered.assetId).attempts, 2);
  assert.equal(job(recovered.assetId).state, 'succeeded');
  const lateOutput = stalePrefix + 'late.ts';
  await sweepAttempts(`lease_token = '${firstLease.lease}'`, () => {
    assert.equal(objects(stalePrefix).length, 0);
    // Simulate storage completing a previous PUT after the first cleanup pass.
    assert.equal(storageRequest('PUT', lateOutput, 'late partial output').status, 200);
  });
  assert.equal(storageRequest('GET', lateOutput).status, 404);
  const publishedObjects = objects(assetPrefix);
  assert.ok(publishedObjects.includes(published));
  assert.ok(publishedObjects.every(key => key.startsWith(published.slice(0, -'master.m3u8'.length))));

  const failing = await newUpload(adminToken, clip.byteLength);
  assert.equal((await put(failing, clip)).status, 200);
  docker('stop', competitor);
  docker('compose', 'stop', 'worker');
  workerStopped = true;
  docker('exec', faultStorage, 'node', '-e',
    "fetch('http://127.0.0.1:8080/reject-output', {method:'POST'}).then(r => { if (!r.ok) process.exitCode = 1; })");
  docker('start', faultWorker);
  await until(() => spawnSync('docker', ['exec', faultWorker, 'test', '!', '-d', scratch]).status === 0,
    15, 'The restarted worker did not clear its previous scratch files');
  assert.equal((await call('POST', uploadPath(failing.assetId) + '/complete', adminToken)).status, 204);
  for (const attempt of [1, 2]) {
    const retrying = await until(() => {
      const value = job(failing.assetId);
      return value?.state === 'queued' && value.attempts === attempt && value;
    });
    assert.equal(retrying.error, 'media_unavailable');
    assert.ok(retrying.delay > 0, 'A transient failure should back off before retrying');
    sql(`UPDATE platform.jobs SET available_at = now() WHERE kind = 'media.encode' AND dedup_key = '${failing.assetId}';`);
  }
  await until(() => job(failing.assetId)?.state === 'dead');
  assert.equal(job(failing.assetId).attempts, 3);
  assert.equal(sql(`SELECT state FROM media.assets WHERE id = '${failing.assetId}';`), 'failed');
  assert.equal(sql(`SELECT active_asset_id FROM catalog.movies WHERE id = '${movie}';`), recovered.assetId);
  const failurePrefix = `hls/${failing.assetId.replaceAll('-', '')}/`;
  assert.equal(objects(failurePrefix).length, 3);
  await sweepAttempts(`asset_id = '${failing.assetId}'`);
  assert.equal(objects(failurePrefix).length, 0);
  console.log('Atomic enqueue, worker contention, lease renewal, SIGKILL recovery, three-attempt retry and HLS cleanup passed.');
} finally {
  try {
    for (const container of [...testContainers].reverse()) docker('rm', '-f', container);
    sql(`UPDATE catalog.movies SET active_asset_id = NULL WHERE id = '${movie}';
      DELETE FROM platform.jobs WHERE kind = 'media.encode' AND dedup_key IN (${jobs.map(id => `'${id}'`).join(',') || "''"});
      DELETE FROM media.assets WHERE movie_id = '${movie}';
      DELETE FROM catalog.movies WHERE id = '${movie}';
      DELETE FROM billing.subscriptions WHERE account_id IN (SELECT id FROM identity.accounts WHERE email IN ('${admin}', '${viewer}'));
      DELETE FROM platform.jobs WHERE kind LIKE 'identity.%' AND payload->>'accountId' IN
        (SELECT id::text FROM identity.accounts WHERE email IN ('${admin}', '${viewer}'));
      DELETE FROM identity.accounts WHERE email IN ('${admin}', '${viewer}');`);
    for (const id of jobs) {
      const keys = [assetKey(id), ...objects(`hls/${id.replaceAll('-', '')}/`)];
      for (const key of keys) assert.equal(storageRequest('DELETE', key).status, 204);
    }
  } finally {
    if (workerStopped) docker('compose', 'start', 'worker');
  }
}
