import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { execFileSync, spawn } from 'node:child_process';
import { once } from 'node:events';
import { setTimeout as delay } from 'node:timers/promises';

const id = randomUUID();
const title = 'Stampede ' + id;
const psql = ['compose', 'exec', '-T', 'postgres', 'psql', '-XqAt', '-U', 'netflix', '-d', 'netflix',
  '-v', 'ON_ERROR_STOP=1'];
const sql = input => execFileSync('docker', psql, { input, encoding: 'utf8' }).trim();
const monitor = ['compose', 'exec', '-T', 'monitor', 'node', '-e'];
const loads = () => Number(execFileSync('docker', [...monitor, `
  Promise.all(['api','api2'].map(async host => {
    const response = await fetch('http://' + host + ':8080/metrics', { signal: AbortSignal.timeout(5000) });
    if (!response.ok) throw new Error('Cannot load API metrics');
    return Number((await response.text()).match(/^netflix_catalog_cache_loads_total (\\d+)$/m)[1]);
  })).then(counts => console.log(counts[0] + counts[1]));
`], { encoding: 'utf8' }).trim());
const waitingQueries = () => Number(sql(`SELECT count(*) FROM pg_stat_activity
  WHERE pid <> pg_backend_pid() AND state = 'active' AND wait_event_type = 'Lock'
    AND position('LEFT JOIN catalog.movie_genres' IN query) > 0;`));
const probe = async (movieId, expected, count, title) => {
  const promises = Array.from({ length: Number(count) }, async (_, index) => {
    const host = index % 2 ? 'api' : 'api2';
    const response = await fetch('http://' + host + ':8080/api/catalog/movies/' + movieId, {
      signal: AbortSignal.timeout(20000),
    });
    const body = await response.json();
    if (response.status !== Number(expected) || (title && body.movie?.title !== title))
      throw new Error('Unexpected movie response from ' + host + ': ' + response.status);
  });
  await Promise.all(promises);
};

async function wave(movieId, status, count, title = '') {
  const before = loads();
  // Hold the movie read briefly so both API replicas see a cold key while the first load is in flight.
  const blocker = spawn('docker', psql, { stdio: ['pipe', 'pipe', 'inherit'] });
  const exit = once(blocker, 'exit');
  const ready = once(blocker.stdout, 'data');
  blocker.stdin.write("BEGIN; LOCK TABLE catalog.movies IN ACCESS EXCLUSIVE MODE;\n\\echo locked\n");
  let clientExit;
  let observed;
  try {
    const [marker] = await Promise.race([ready, exit.then(() => { throw new Error('Could not hold the movie table'); })]);
    assert.match(marker.toString(), /locked/);
    const client = spawn('docker', [...monitor,
      '(' + probe.toString() + ')(...process.argv.slice(1))', movieId, String(status), String(count), title],
    { stdio: 'inherit' });
    clientExit = once(client, 'exit');
    const start = Date.now();
    while (!(observed = waitingQueries()) && Date.now() - start < 3000) {
      await delay(70);
    }
    if (observed) {
      await delay(350);
      observed = waitingQueries();
    }
  } finally {
    blocker.stdin.end('COMMIT;\n');
    await exit;
  }
  assert.equal((await clientExit)[0], 0, 'All concurrent requests must return the expected response');
  assert.equal(observed, 1, 'PostgreSQL should see exactly one movie query while the cache fill is waiting');
  assert.equal(loads() - before, 1, 'All requests combined should start exactly one cache fill');
}

try {
  sql(`INSERT INTO catalog.movies (id, title, overview, attribution) VALUES ('${id}', '${title}', '', 'Test fixture');`);
  await wave(id, 200, 1000, title);
  await wave(randomUUID(), 404, 100);
  console.log('1,000 concurrent requests used one movie query. Concurrent misses for an unknown film also used one query.');
} finally {
  sql(`DELETE FROM catalog.movies WHERE id = '${id}';`);
}
