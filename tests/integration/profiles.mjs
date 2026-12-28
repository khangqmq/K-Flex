import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';

const base = 'http://127.0.0.1:' + (process.env.WEB_PORT || '8080');
const prefix = 'profiles-' + randomUUID();
const password = randomUUID();
const retired = randomUUID();
const recommendations = Object.fromEntries(
  ['seedA', 'seedB', 'matchA', 'matchB', 'saved', 'completed', 'buffered', 'hidden'].map(name => [name, randomUUID()]),
);
const genreA = randomUUID();
const genreB = randomUUID();
const pendingKey = (id) => 'activity:progress:profile:' + id.replaceAll('-', '');
let bufferedProfile;
const sql = (query) => execFileSync('docker', [
  'compose', 'exec', '-T', 'postgres', 'psql', '-X', '-U', 'netflix', '-d', 'netflix',
  '-v', 'ON_ERROR_STOP=1', '-Atc', query,
], { encoding: 'utf8' }).trim();

async function request(method, path, token, body) {
  return fetch(base + '/api/' + path, {
    method,
    headers: {
      ...(token && { authorization: 'Bearer ' + token }),
      ...(body && { 'content-type': 'application/json' }),
    },
    body: body && JSON.stringify(body),
  });
}

async function check(method, path, status, token, body) {
  const response = await request(method, path, token, body);
  assert.equal(response.status, status, method + ' ' + path + ' returned ' + response.status);
  assert.equal(response.headers.get('cache-control'), 'no-store');
  if (status !== 204) return response.json();
}

async function account(suffix) {
  const email = prefix + '-' + suffix + '@example.com';
  await check('POST', 'auth/register', 202, null, { email, password, profileName: 'First' });
  const session = await check('POST', 'auth/login', 200, null, { email, password });
  return session.accessToken;
}

try {
  await check('GET', 'profiles', 401);
  const a = await account('a');
  const b = await account('b');
  const [first] = await check('GET', 'profiles', 200, a);
  const [other] = await check('GET', 'profiles', 200, b);
  assert.equal(first.name, 'First');
  await check('DELETE', 'profiles/' + first.id, 409, a);
  await check('PATCH', 'profiles/' + first.id, 400, a, { name: '' });
  const second = await check('POST', 'profiles', 201, a, { name: 'Second' });
  assert.equal((await check('GET', 'profiles', 200, a)).length, 2);
  const outcomes = await Promise.all(
    Array.from({ length: 10 }, (_, index) => request('POST', 'profiles', a, { name: 'Candidate ' + index })),
  );
  assert.deepEqual(outcomes.map(response => response.status).sort(), [201, ...Array(9).fill(409)]);
  const extra = await outcomes.find(response => response.status === 201).json();
  const profiles = await check('GET', 'profiles', 200, a);
  assert.deepEqual(profiles.map(profile => profile.id).sort(), [first.id, second.id, extra.id].sort());
  const renamed = await check('PATCH', 'profiles/' + extra.id, 200, a, { name: ' Renamed ' });
  assert.equal(renamed.name, 'Renamed');

  const movies = await (await request('GET', 'catalog/movies')).json();
  const [movie, secondMovie] = movies.items;
  assert.ok(movie && secondMovie, 'Seed the catalog before running the profile integration test');
  const privatePath = 'profiles/' + extra.id;
  const myList = privatePath + '/my-list';
  const item = myList + '/' + movie.id;
  await check('PUT', item, 204, a);
  await check('PUT', item, 204, a);
  await check('PUT', myList + '/' + secondMovie.id, 204, a);
  sql(`INSERT INTO catalog.movies (id, title, overview, attribution, deleted_at)
    VALUES ('${retired}', 'Retired fixture', '', 'Test fixture', now());
    INSERT INTO activity.my_list (profile_id, movie_id) VALUES ('${extra.id}', '${retired}');`);
  const page = await check('GET', myList + '?limit=1', 200, a);
  assert.equal(page.items[0].id, secondMovie.id);
  const next = await check('GET', myList + '?limit=1&after=' + page.nextCursor, 200, a);
  assert.equal(next.items[0].id, movie.id);
  assert.equal(next.nextCursor, null);
  await check('GET', 'profiles/' + first.id + '/my-list?after=' + page.nextCursor, 400, a);
  await check('GET', privatePath + '/continue-watching?after=' + page.nextCursor, 400, a);
  assert.deepEqual((await check('GET', 'profiles/' + first.id + '/my-list', 200, a)).items, []);
  assert.deepEqual((await check('GET', 'profiles/' + other.id + '/my-list', 200, b)).items, []);
  for (const [method, path] of [
    ['PATCH', privatePath], ['DELETE', privatePath], ['GET', myList], ['GET', privatePath + '/continue-watching'],
    ['PUT', item], ['DELETE', item],
  ]) {
    await check(method, path, 404, b, method === 'PATCH' ? { name: 'Denied' } : undefined);
  }
  await check('DELETE', myList + '/' + secondMovie.id, 204, a);
  assert.equal((await check('GET', myList, 200, a)).items.length, 1);

  sql(`INSERT INTO activity.progress (profile_id, movie_id, position_ms, playback_epoch, report_seq)
    VALUES ('${extra.id}', '${movie.id}', 90000, 1, 1), ('${first.id}', '${secondMovie.id}', 21000, 1, 1);`);
  sql(`INSERT INTO activity.progress (profile_id, movie_id, position_ms, playback_epoch, report_seq, completed_at)
    VALUES ('${extra.id}', '${secondMovie.id}', 80000, 1, 1, now());`);
  const history = await check('GET', privatePath + '/continue-watching', 200, a);
  assert.deepEqual(history.items.map(movie => movie.positionMs), [90000]);
  const otherHistory = await check('GET', 'profiles/' + first.id + '/continue-watching', 200, a);
  assert.deepEqual(otherHistory.items.map(movie => movie.positionMs), [21000]);

  const { seedA, seedB, matchA, matchB, saved, completed, buffered, hidden } = recommendations;
  sql(`DELETE FROM activity.progress WHERE profile_id IN ('${first.id}', '${extra.id}');
    INSERT INTO catalog.genres (id, slug, name) VALUES
    ('${genreA}', 'b19-${genreA}', 'B19 A'), ('${genreB}', 'b19-${genreB}', 'B19 B');
    INSERT INTO catalog.movies (id, title, overview, attribution)
    VALUES ${Object.entries(recommendations).map(([name, id]) => `('${id}', 'B19 ${name}', '', 'Test fixture')`).join(',')};
    UPDATE catalog.movies SET deleted_at = now() WHERE id = '${hidden}';
    INSERT INTO catalog.movie_genres (movie_id, genre_id) VALUES
    ${[seedA, matchA, saved, completed, buffered, hidden].map(id => `('${id}', '${genreA}')`).join(',')},
    ('${seedB}', '${genreB}'), ('${matchB}', '${genreB}');
    INSERT INTO activity.progress (profile_id, movie_id, position_ms, playback_epoch, report_seq, reported_at, completed_at)
    VALUES ('${first.id}', '${seedA}', 90000, 1, 1, now(), now()),
           ('${extra.id}', '${seedB}', 90000, 1, 1, now(), now()),
           ('${first.id}', '${completed}', 90000, 1, 1, now() - interval '1 day', now() - interval '1 day');`);
  await check('PUT', 'profiles/' + first.id + '/my-list/' + saved, 204, a);
  bufferedProfile = first.id;
  execFileSync('docker', ['compose', 'exec', '-T', 'redis-progress', 'redis-cli', 'HSET',
    pendingKey(first.id), buffered.replaceAll('-', ''), '00000000000000020000000000000001|90000|1|' + (Date.now() - 60_000)]);
  const forProfile = (id) => 'profiles/' + id + '/recommendations';
  const home = await request('GET', 'catalog/home');
  assert.equal(home.status, 200);
  assert.match(home.headers.get('cache-control'), /public/);
  const publicHome = await home.json();
  const [forA, forB, fresh] = await Promise.all([first, extra, second].map(
    profile => check('GET', forProfile(profile.id), 200, a)));
  assert.equal(forA[0].id, matchA, JSON.stringify(forA.slice(0, 3)));
  assert.equal(forA[0].reason, 'Because you watched B19 seedA');
  assert.equal(forB[0].id, matchB, JSON.stringify(forB.slice(0, 3)));
  assert.equal(forB[0].reason, 'Because you watched B19 seedB');
  assert.ok(forA.every(movie => ![seedA, saved, completed, buffered, hidden].includes(movie.id)));
  assert.ok(fresh.length > 0 && fresh.every(movie =>
    ['Popular on TMDB', 'From the catalog'].includes(movie.reason) && movie.id !== hidden));
  await check('GET', forProfile(first.id), 404, b);
  await check('GET', forProfile(first.id), 401);
  const signedInHome = await request('GET', 'catalog/home', a);
  assert.equal(signedInHome.headers.get('cache-control'), home.headers.get('cache-control'));
  assert.deepEqual(await signedInHome.json(), publicHome);

  await check('DELETE', privatePath, 204, a);
  assert.equal(sql(`SELECT (SELECT count(*) FROM activity.progress WHERE profile_id = '${extra.id}') +
    (SELECT count(*) FROM activity.my_list WHERE profile_id = '${extra.id}');`), '0');
  await check('GET', myList, 404, a);
  const remaining = await check('GET', 'profiles', 200, a);
  const deletions = await Promise.all(remaining.map(profile => request('DELETE', 'profiles/' + profile.id, a)));
  assert.deepEqual(deletions.map(response => response.status).sort(), [204, 409]);
  assert.equal((await check('GET', 'profiles', 200, a)).length, 1);
  console.log('B5 passed: 10 concurrent creates with two existing profiles returned one 201 and nine 409s.');
  console.log('Profile ownership, concurrent deletion, My List, progress isolation and cleanup passed.');
  console.log('B19 passed: profile-specific recommendations, exclusions, cold start and shared catalog.');
} finally {
  if (bufferedProfile) execFileSync('docker', ['compose', 'exec', '-T', 'redis-progress', 'redis-cli', 'HDEL',
    pendingKey(bufferedProfile), recommendations.buffered.replaceAll('-', '')]);
  const fixtureProfiles = `SELECT p.id FROM identity.profiles p JOIN identity.accounts a ON a.id = p.account_id
    WHERE a.email IN ('${prefix}-a@example.com', '${prefix}-b@example.com')`;
  sql(`DELETE FROM activity.progress WHERE profile_id IN (${fixtureProfiles});
    DELETE FROM activity.my_list WHERE profile_id IN (${fixtureProfiles});
    DELETE FROM identity.accounts WHERE email IN ('${prefix}-a@example.com', '${prefix}-b@example.com');
    DELETE FROM catalog.movies WHERE id IN ('${[retired, ...Object.values(recommendations)].join("','")}');
    DELETE FROM catalog.genres WHERE id IN ('${genreA}', '${genreB}');`);
}
