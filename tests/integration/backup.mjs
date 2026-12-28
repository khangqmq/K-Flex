import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { readdirSync, readFileSync } from 'node:fs';
import { setTimeout as delay } from 'node:timers/promises';

const id = randomBytes(6).toString('hex');
const source = 'backup_source_' + id;
const restored = 'restore_check_' + id;
const bucket = 'a9-backup-' + id;
const api = 'a9-restore-' + id;
const endpoint = 'http://127.0.0.1:' + (process.env.STORAGE_PORT || '9000');
const curl = process.platform === 'win32' ? 'curl.exe' : 'curl';
const bash = process.env.TEST_BASH || (process.platform === 'win32' ? 'C:/Program Files/Git/bin/bash.exe' : 'bash');
const run = (cmd, args, options = {}) => execFileSync(cmd, args, { encoding: 'utf8', ...options }).trim();
const docker = (...args) => run('docker', args);
const sql = (database, input) => run('docker', ['compose', 'exec', '-T', 'postgres', 'psql',
  '-X', '-qAt', '-U', 'netflix', '-d', database, '-v', 'ON_ERROR_STOP=1'], { input });
const storage = (method, path) => run(curl, ['-fsS', '--aws-sigv4', 'aws:amz:us-east-1:s3',
  '--user', 'netflix-local:netflix-local-storage', '-X', method, endpoint + '/' + bucket + path]);
const env = { ...process.env, BACKUP_S3_ENDPOINT: endpoint, BACKUP_BUCKET: bucket, BACKUP_DATABASE: source,
  AWS_ACCESS_KEY_ID: 'netflix-local', AWS_SECRET_ACCESS_KEY: 'netflix-local-storage', AWS_REGION: 'us-east-1' };
const snapshot = database => sql(database, `SELECT
  (SELECT count(*) FROM catalog.movies),
  (SELECT count(*) FROM search.documents),
  (SELECT count(*) FROM identity.profiles),
  (SELECT count(*) FROM activity.my_list);`);

let key;
let bucketCreated = false;
let apiStarted = false;
try {
  const mailpit = 'http://127.0.0.1:' + (process.env.MAILPIT_PORT || '8025');
  const messages = await (await fetch(mailpit + '/api/v1/messages')).json();
  assert.ok(messages.messages.some(message => message.Subject === 'K-Flex local mail check'),
    'Run the seed command first and check SMTP delivery to Mailpit');
  sql('postgres', `CREATE DATABASE ${source};`);
  const dir = 'apps/backend/migrations';
  for (const file of readdirSync(dir).filter(file => /^\d.*\.sql$/.test(file)).sort()) {
    sql(source, readFileSync(dir + '/' + file, 'utf8'));
  }
  sql(source, readFileSync('infra/catalog.sql', 'utf8'));
  sql(source, `WITH account AS (
    INSERT INTO identity.accounts (id, email, normalized_email, password_hash)
    VALUES (gen_random_uuid(), 'backup@example.test', 'BACKUP@EXAMPLE.TEST', 'fixture') RETURNING id
  ), profile AS (
    INSERT INTO identity.profiles (id, account_id, name)
    SELECT gen_random_uuid(), id, 'Restore fixture' FROM account RETURNING id
  )
  INSERT INTO activity.my_list (profile_id, movie_id)
  SELECT profile.id, movie.id FROM profile CROSS JOIN (SELECT id FROM catalog.movies LIMIT 1) movie;`);
  const before = snapshot(source);
  assert.match(before, /^[1-9]\d*\|[1-9]\d*\|1\|1$/);
  storage('PUT', '');
  bucketCreated = true;
  key = run(bash, ['infra/backup.sh', 'backup'], { env });
  assert.match(key, /^postgres\/[A-Za-z0-9._-]+\.dump$/);
  run(bash, ['infra/backup.sh', 'restore', key, restored], { env });
  assert.equal(snapshot(restored), before);
  assert.notEqual(spawnSync(bash, ['infra/backup.sh', 'restore', key, restored], { env }).status, 0,
    'Restores must refuse an existing database');
  assert.equal(snapshot(restored), before);

  docker('compose', 'run', '--detach', '--no-deps', '--name', api, '-p', '127.0.0.1::8080',
    '-e', `ConnectionStrings__Postgres=Host=postgres;Database=${restored};Username=netflix;Password=netflix-local;Timeout=3`, 'api');
  apiStarted = true;
  const origin = 'http://' + docker('port', api, '8080/tcp');
  let ready = false;
  for (let attempt = 0; attempt < 30 && !ready; attempt++) {
    ready = await fetch(origin + '/health/ready').then(response => response.ok, () => false);
    if (!ready) await delay(500);
  }
  assert.ok(ready, 'API did not become ready using the restored database');
  const movies = await (await fetch(origin + '/api/catalog/movies?year=2010&limit=12')).json();
  assert.ok(movies.items.some(movie => movie.title === 'Sintel'));
  console.log('Mailpit, backup upload and restore to a fresh database passed at ' + new Date().toISOString());
} finally {
  if (apiStarted) docker('rm', '-f', api);
  if (key && /^postgres\/[A-Za-z0-9._-]+\.dump$/.test(key)) storage('DELETE', '/' + key);
  if (bucketCreated) storage('DELETE', '');
  sql('postgres', `DROP DATABASE IF EXISTS ${restored} WITH (FORCE); DROP DATABASE IF EXISTS ${source} WITH (FORCE);`);
}
