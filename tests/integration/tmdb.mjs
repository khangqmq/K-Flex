import assert from 'node:assert/strict';
import { execFile, execFileSync } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { readdirSync, readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';

const suffix = randomBytes(8).toString('hex');
const database = 'tmdb_test_' + suffix;
const stub = 'tmdb-fixture-' + suffix;
const testApi = 'tmdb-api-' + suffix;
const cache = 'tmdb-cache-' + suffix;
const docker = (...args) => execFileSync('docker', args, { encoding: 'utf8' }).trim();
const sql = (input, db = database) => execFileSync('docker', [
  'compose', 'exec', '-T', 'postgres', 'psql', '-X', '-qAt', '-U', 'netflix', '-d', db,
  '-v', 'ON_ERROR_STOP=1',
], { input, encoding: 'utf8' }).trim();
const migrationDir = 'apps/backend/migrations';
const pg = docker('compose', 'ps', '-q', 'postgres');
const [network] = Object.keys(JSON.parse(docker('inspect', pg))[0].NetworkSettings.Networks);
let databaseCreated = false;
let stubCreated = false;
let apiCreated = false;
let cacheCreated = false;
const connection = `Host=postgres;Database=${database};Username=netflix;Password=netflix-local;Timeout=3;Command Timeout=5`;

function run(segment) {
  return new Promise((resolve, reject) => execFile('docker', [
    'compose', 'run', '--rm', '--no-deps', '-T',
    '-e', `ConnectionStrings__Postgres=${connection}`,
    '-e', 'Tmdb__ReadToken=fixture', '-e', `Tmdb__BaseUrl=http://${stub}:8080/${segment}/`,
    'worker', 'tmdb-sync-once',
  ], { encoding: 'utf8', timeout: 90000 }, (error, stdout, stderr) => {
    if (error && typeof error.code !== 'number') reject(error);
    else resolve({ status: error?.code ?? 0, log: stdout + stderr });
  }));
}

const due = () => sql("UPDATE platform.jobs SET available_at = now() WHERE kind = 'catalog.tmdb';");
const attempts = (segment) => docker('logs', stub).split(/\r?\n/).filter(Boolean).map(line => JSON.parse(line))
  .filter(call => call.run === segment);

function snapshot() {
  return sql(`SELECT m.id, m.tmdb_id, m.title, m.overview, m.release_year, m.rating,
      m.poster_path, m.trailer_url, m.source_url, g.slug, c.country_code, item.rank, l.refreshed_at
    FROM catalog.movies m JOIN catalog.list_items item ON item.movie_id = m.id
    JOIN catalog.lists l ON l.id = item.list_id JOIN catalog.movie_genres mg ON mg.movie_id = m.id
    JOIN catalog.genres g ON g.id = mg.genre_id JOIN catalog.movie_countries c ON c.movie_id = m.id
    WHERE l.slug = 'tmdb-popular' ORDER BY item.rank;`);
}

try {
  sql(`CREATE DATABASE ${database};`, 'postgres');
  databaseCreated = true;
  for (const file of readdirSync(migrationDir).filter(file => /^\d.*\.sql$/.test(file)).sort()) {
    sql(readFileSync(resolve(migrationDir, file), 'utf8'));
  }
  docker('run', '--detach', '--name', stub, '--network', network, '--mount',
    `type=bind,source=${resolve('tests/integration/tmdb-fixture.mjs')},target=/fixture.mjs,readonly`,
    'node:24-alpine', 'node', '/fixture.mjs');
  stubCreated = true;

  const imported = await run('first');
  assert.equal(imported.status, 0, imported.log);
  assert.match(imported.log, /Refreshed the TMDB popular list/);
  const first = snapshot();
  assert.equal(first.split(/\r?\n/).length, 2);
  assert.match(first, /\|11\|Fixture 11\|Plain overview\|2024\|7\.5\|https:\/\/image\.tmdb\.org\/t\/p\/w500\/Poster01\.jpg/);
  assert.match(first, /youtube\.com\/watch\?v=abcdefghijk\|https:\/\/www\.themoviedb\.org\/movie\/11\|sci-fi\|VN\|1\|/);
  assert.equal(sql("SELECT count(*) FROM search.documents WHERE title LIKE 'Fixture %';"), '2');
  assert.equal(sql("SELECT available_at > now() + interval '11 hours' FROM platform.jobs WHERE kind = 'catalog.tmdb';"), 't');

  // The next due run must preserve local editorial overrides and stable movie IDs.
  sql("UPDATE catalog.movies SET title = 'Local title', editorial_override = true WHERE tmdb_id = 11; " +
      "UPDATE platform.jobs SET available_at = now() WHERE kind = 'catalog.tmdb';");
  const updated = await run('second');
  assert.equal(updated.status, 0, updated.log);
  const beforeFailure = snapshot();
  assert.equal(beforeFailure.split('|')[0], first.split('|')[0]);
  assert.match(beforeFailure, /\|11\|Local title\|/);

  due();
  const failed = await run('failure');
  assert.equal(failed.status, 1, failed.log);
  assert.match(failed.log, /TMDB sync failed \(http_503\)/);
  assert.equal(snapshot(), beforeFailure, 'A partial upstream response must preserve the last catalog byte for byte');
  assert.equal(sql("SELECT last_error_code FROM platform.jobs WHERE kind = 'catalog.tmdb';"), 'http_503');
  assert.equal(sql("SELECT available_at > now() FROM platform.jobs WHERE kind = 'catalog.tmdb';"), 't');

  due();
  const malformed = await run('malformed');
  assert.equal(malformed.status, 1, malformed.log);
  assert.match(malformed.log, /TMDB sync failed \(invalid_data\)/);
  assert.equal(snapshot(), beforeFailure);

  docker('run', '--detach', '--name', cache, '--network', network, 'redis:7.4-alpine');
  cacheCreated = true;
  docker('compose', 'run', '--detach', '--no-deps', '--name', testApi, '-p', '127.0.0.1::8080',
    '-e', `ConnectionStrings__Postgres=${connection}`, '-e', `ConnectionStrings__CatalogRedis=${cache}:6379`, 'api');
  apiCreated = true;
  const origin = 'http://' + docker('port', testApi, '8080/tcp');
  for (let attempt = 0; attempt < 40; attempt++) {
    if (await fetch(origin + '/health/ready').then(r => r.ok, () => false)) break;
    assert.ok(attempt < 39, 'Test API never became ready');
    await delay(250);
  }
  const movieId = first.split('|')[0];
  const paths = [
    ['/api/catalog/home', data => data.rows.find(row => row.slug === 'tmdb-popular').movies[0].title === 'Local title'],
    ['/api/catalog/movies/' + movieId, data => data.movie.overview === 'Plain overview'],
    ['/api/search?q=Local%20title', data => data.items.some(movie => movie.id === movieId)],
  ];

  due();
  const outage = run('down');
  try {
    for (let attempt = 0; !attempts('down').length; attempt++) {
      assert.ok(attempt < 30, 'The worker did not reach the failing TMDB fixture');
      await delay(200);
    }
    await Promise.all(Array.from({ length: 30 }, async (_, worker) => {
      for (let index = 0; index < 10; index++) {
        const [path, matches] = paths[(worker + index) % paths.length];
        const response = await fetch(origin + path, { signal: AbortSignal.timeout(10000) });
        assert.equal(response.status, 200, path);
        assert.ok(matches(await response.json()), 'Previously saved data missing on ' + path);
        await delay(200);
      }
    }));
  } finally {
    const result = await outage;
    assert.equal(result.status, 1, result.log);
  }
  assert.equal(snapshot(), beforeFailure);
  assert.equal(sql("SELECT (payload->>'tmdbOpenUntil')::timestamptz > now() + interval '14 minutes' " +
    "FROM platform.jobs WHERE kind = 'catalog.tmdb';"), 't');

  due();
  const blocked = await run('blocked');
  assert.equal(blocked.status, 0, blocked.log);
  assert.equal(attempts('blocked').length, 0, 'The circuit must reject work even if the job is due');
  sql("UPDATE platform.jobs SET payload = jsonb_set(payload, '{tmdbOpenUntil}', to_jsonb(now() - interval '1 second')) " +
    "WHERE kind = 'catalog.tmdb';");
  const [probe, competitor] = await Promise.all([run('probe-fails'), run('probe-fails')]);
  assert.deepEqual([probe.status, competitor.status].sort(), [0, 1]);
  assert.equal(attempts('probe-fails').length, 1, 'Only one upstream call is allowed to test a half-open circuit');
  due();
  assert.equal((await run('blocked')).status, 0);
  assert.equal(attempts('blocked').length, 0, 'A failed probe must reopen the circuit');
  sql("UPDATE platform.jobs SET payload = jsonb_set(payload, '{tmdbOpenUntil}', to_jsonb(now() - interval '1 second')) " +
    "WHERE kind = 'catalog.tmdb';");
  const recovered = await run('recovery');
  assert.equal(recovered.status, 0, recovered.log);
  assert.equal(sql("SELECT payload->>'tmdbConsecutiveFailures' FROM platform.jobs WHERE kind = 'catalog.tmdb';"), '0');
  assert.match(snapshot(), /\|11\|Local title\|/);

  const calls = docker('logs', stub).split(/\r?\n/).map(line => JSON.parse(line));
  const popular = calls.filter(call => call.run === 'first' && call.id === 'popular');
  assert.equal(popular[0].status, 429);
  assert.ok(popular[1].time - popular[0].time >= 950, '429 Retry-After was ignored');
  assert.equal(calls.filter(call => call.run === 'failure' && call.status === 503).length, 3);
  const down = attempts('down');
  assert.equal(down.length, 3);
  assert.ok(down[1].time - down[0].time >= 1200, 'First HTTP retry should wait at least 1 second plus spacing');
  assert.ok(down[2].time - down[1].time >= 2200, 'Second HTTP retry should wait at least 2 seconds plus spacing');
  console.log('TMDB outage, 300 successful catalog requests, circuit opening and recovery, and retry behavior passed.');
} finally {
  if (apiCreated) docker('rm', '-f', testApi);
  if (cacheCreated) docker('rm', '-f', cache);
  if (stubCreated) docker('rm', '-f', stub);
  if (databaseCreated) sql(`DROP DATABASE ${database} WITH (FORCE);`, 'postgres');
}
