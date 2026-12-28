import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { randomBytes, randomUUID } from 'node:crypto';
import { mkdtempSync, rmdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';

const rate = 5000;
const seconds = 10;
const viewers = 128;
const warmupRate = 3000;
const warmupSeconds = 2;
const position = sequence => 1000 + sequence;
const image = 'golang:1.26-alpine';

function compile(buildDir) {
  const source = fileURLToPath(new URL('progress-load.go', import.meta.url));
  execFileSync('docker', ['run', '--rm', '-e', 'CGO_ENABLED=0',
    '--mount', 'type=bind,source=' + source + ',target=/src/main.go,readonly',
    '--mount', 'type=bind,source=' + buildDir + ',target=/out',
    image, 'go', 'build', '-o', '/out/load', '/src/main.go',
  ], { timeout: 180_000 });
}

function measure(project, sessions, buildDir) {
  return JSON.parse(execFileSync('docker', [
    'run', '--rm', '-i', '--network', project + '_ingress', '-e', 'GOMAXPROCS=3',
    '--mount', 'type=bind,source=' + buildDir + ',target=/src,readonly',
    image, 'sh', '-c', 'cp /src/load /tmp/load && chmod 755 /tmp/load && exec /tmp/load',
  ], { input: JSON.stringify({ sessions, rate, seconds, warmupRate, warmupSeconds }),
    encoding: 'utf8', timeout: 45_000 }));
}

const project = process.env.COMPOSE_PROJECT_NAME;
assert.match(project ?? '', /-b6-[a-z0-9-]+$/, 'Use a dedicated Compose project for the B6 fixtures');
const base = 'http://127.0.0.1:' + (process.env.WEB_PORT || 8080);
const run = randomUUID().replaceAll('-', '');
const audit = 'b6_' + run;
const movie = randomUUID();
const asset = randomUUID();
const fixtures = Array.from({ length: viewers }, (_, index) => ({
  account: randomUUID(), profile: randomUUID(), family: randomUUID(), access: randomBytes(32).toString('hex'),
  email: run + '-' + index + '@example.test',
}));
const ids = list => list.map(row => "'" + row + "'").join(',');
const values = (row) => fixtures.map(fixture => '(' + row(fixture) + ')').join(',\n');
const sql = input => execFileSync('docker', ['compose', 'exec', '-T', 'postgres', 'psql',
  '-X', '-qAt', '-U', 'netflix', '-d', 'netflix', '-v', 'ON_ERROR_STOP=1'], { input, encoding: 'utf8' }).trim();
const buildDir = mkdtempSync(join(tmpdir(), 'kflex-b6-load-'));
let seeded = false;
try {
  compile(buildDir);
  sql(`BEGIN;
    CREATE SCHEMA ${audit};
    CREATE TABLE ${audit}.batches (rows_written integer NOT NULL);
    CREATE FUNCTION ${audit}.record_batch() RETURNS trigger LANGUAGE plpgsql AS $$
    BEGIN
      INSERT INTO ${audit}.batches SELECT count(*) FROM changed WHERE movie_id = '${movie}' HAVING count(*) > 0;
      RETURN NULL;
    END $$;
    CREATE TRIGGER ${audit}_insert AFTER INSERT ON activity.progress
    REFERENCING NEW TABLE AS changed FOR EACH STATEMENT EXECUTE FUNCTION ${audit}.record_batch();
    CREATE TRIGGER ${audit}_update AFTER UPDATE ON activity.progress
    REFERENCING NEW TABLE AS changed FOR EACH STATEMENT EXECUTE FUNCTION ${audit}.record_batch();
    INSERT INTO catalog.movies (id,title,overview,attribution) VALUES ('${movie}','Progress load test','','Test fixture');
    INSERT INTO media.assets (id,movie_id,source_key,expected_bytes,state,master_playlist_key,duration_ms,upload_expires_at)
      VALUES ('${asset}','${movie}','fixture/${asset}',1,'ready','fixture/${asset}/master.m3u8',120000,now());
    UPDATE catalog.movies SET active_asset_id = '${asset}' WHERE id = '${movie}';
    INSERT INTO identity.accounts (id,email,normalized_email,password_hash,email_verified_at)
      VALUES ${values(f => `'${f.account}','${f.email}',upper('${f.email}'),'fixture-no-login',now()`)};
    INSERT INTO identity.profiles (id,account_id,name)
      VALUES ${values(f => `'${f.profile}','${f.account}','Load fixture'`)};
    INSERT INTO identity.refresh_families (id,account_id,expires_at)
      VALUES ${values(f => `'${f.family}','${f.account}',now()+interval '15 minutes'`)};
    INSERT INTO identity.access_tokens (token_hash,family_id,expires_at)
      VALUES ${values(f => `sha256(decode('${f.access}','hex')),'${f.family}',now()+interval '15 minutes'`)};
    INSERT INTO billing.subscriptions (account_id,provider,status,paid_through_at)
      VALUES ${values(f => `'${f.account}','stripe','active',now()+interval '1 day'`)};
    COMMIT;`);
  seeded = true;

  async function openSession(f) {
    const result = await fetch(base + `/api/playback/movies/${movie}/sessions`, {
      method: 'POST',
      headers: { Authorization: 'Bearer ' + f.access, 'Content-Type': 'application/json' },
      body: JSON.stringify({ profileId: f.profile, deviceId: randomUUID() }),
    });
    assert.equal(result.status, 200, 'Create playback fixture session');
    return { access: f.access, path: '/api/playback/sessions/' + (await result.json()).sessionId + '/progress' };
  }
  const sessions = [];
  for (let offset = 0; offset < fixtures.length; offset += 16)
    sessions.push(...await Promise.all(fixtures.slice(offset, offset + 16).map(openSession)));
  const report = measure(project, sessions, buildDir);
  console.log(JSON.stringify({ requestsPerSecond: rate, seconds, viewers, ...report }));
  assert.equal(report.sent, rate * seconds, 'Sustain 5000 reports per second');
  assert.deepEqual(report.statuses, { 204: report.sent }, 'Every scheduled report should be accepted');
  assert.ok(report.p95SendLagMs < 10, 'The load generator should keep up with the dispatch schedule');

  const last = report.sent;
  const expected = fixtures.map((f, index) =>
    `('${f.profile}'::uuid, ${position(last - ((last - 1 - index) % viewers) + warmupRate * warmupSeconds)})`).join(',');
  const count = () => sql(`SELECT count(*) FROM activity.progress p JOIN (VALUES ${expected})
    AS expected(profile_id,position_ms) USING (profile_id,position_ms) WHERE p.movie_id = '${movie}';`);
  const drainDeadline = Date.now() + 30_000;
  let persisted = Number(count());
  while (persisted !== viewers && Date.now() < drainDeadline) {
    await delay(200);
    persisted = Number(count());
  }
  assert.equal(persisted, viewers, 'Every latest position is persisted within 30s');
  const [batches, written, largest] = sql(`SELECT count(*), sum(rows_written), max(rows_written) FROM ${audit}.batches;`)
    .split('|').map(Number);
  console.log(JSON.stringify({ batches, rowsWritten: written, largestBatch: largest, latestPositions: persisted }));
  assert.ok(largest > 1 && batches < rate, 'PostgreSQL should see batched writes');
  assert.ok(report.p95Ms < 50, '95% of HTTP reports should finish in under 50 ms');
} finally {
  rmSync(join(buildDir, 'load'), { force: true });
  rmdirSync(buildDir);
  const accounts = ids(fixtures.map(f => f.account));
  if (seeded) sql(`DROP SCHEMA IF EXISTS ${audit} CASCADE;
    DELETE FROM activity.progress WHERE movie_id = '${movie}';
    DELETE FROM billing.subscriptions WHERE account_id IN (${accounts});
    DELETE FROM identity.accounts WHERE id IN (${accounts});
    UPDATE catalog.movies SET active_asset_id = NULL WHERE id = '${movie}';
    DELETE FROM media.assets WHERE id = '${asset}';
    DELETE FROM catalog.movies WHERE id = '${movie}';`);
}
