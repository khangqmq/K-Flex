import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHmac, randomUUID } from 'node:crypto';
import { resolve } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';

const suffix = randomUUID().replaceAll('-', '');
const fixture = 'a12-stripe-' + suffix;
const database = 'b9-postgres-' + suffix;
const api = 'a12-api-' + suffix;
const endpointSecret = 'whsec_fixture_only';
const password = randomUUID();
const email = `a12-${suffix}@example.com`;
const movieId = randomUUID();
const assetId = randomUUID();
const docker = (...args) => execFileSync('docker', args, { encoding: 'utf8' }).trim();
const sql = (input) => execFileSync('docker', ['exec', '-i', database,
  'psql', '-X', '-qAt', '-U', 'netflix', '-d', 'netflix', '-v', 'ON_ERROR_STOP=1'],
{ input, encoding: 'utf8' }).trim();
let origin = 'http://127.0.0.1:' + (process.env.WEB_PORT || 8080);
let account;
let token;
let fixtureStarted = false;
let apiStarted = false;
let databaseStarted = false;

const call = (method, path, { body, signature } = {}) => fetch(origin + path, {
  method,
  headers: {
    ...(token && { authorization: 'Bearer ' + token }),
    ...(signature && { 'stripe-signature': signature }),
    ...(body && { 'content-type': 'application/json' }),
  },
  body: typeof body === 'string' ? body : body && JSON.stringify(body),
});

async function expect(responsePromise, status) {
  const response = await responsePromise;
  const body = await response.text();
  assert.equal(response.status, status, body);
  return body && JSON.parse(body);
}

const billing = '/api/billing/';
const subscription = () => expect(call('GET', billing + 'subscription'), 200);
const checkout = () => expect(call('POST', billing + 'checkout'), 200);
const eventId = (name) => `evt_${suffix}${name}`;
const eventOutcome = (name) => sql(`SELECT outcome FROM billing.payment_events WHERE provider_event_id = '${eventId(name)}';`);
async function waitForEvent(name, outcome) {
  const deadline = Date.now() + 20_000;
  let actual;
  do {
    actual = eventOutcome(name);
    if (actual === outcome) return;
    await delay(200);
  } while (Date.now() < deadline);
  assert.equal(actual, outcome, `Outcome for ${name}`);
}
const webhook = (name, type, id, { status = 204, live = false, invalid = false, offset = 0 } = {}) => {
  const body = JSON.stringify({ id: eventId(name), type, livemode: live, data: { object: { id } } });
  const timestamp = Math.floor(Date.now() / 1000) + offset;
  const signature = invalid ? '0'.repeat(64) : createHmac('sha256', endpointSecret)
    .update(`${timestamp}.${body}`).digest('hex');
  return expect(call('POST', billing + 'webhook', { body, signature: `t=${timestamp},v1=${signature}` }), status);
};

try {
  await expect(call('GET', billing + 'subscription'), 401);
  const postgres = JSON.parse(docker('inspect', docker('compose', 'ps', '-q', 'postgres')))[0];
  const [network] = Object.keys(postgres.NetworkSettings.Networks);
  // Keep the regular API replicas from processing events meant for the fake Stripe server.
  docker('run', '-d', '--name', database, '--network', network, '-e', 'POSTGRES_USER=netflix',
    '-e', 'POSTGRES_PASSWORD=netflix-local', '-e', 'POSTGRES_DB=netflix', '--health-cmd',
    'pg_isready -h 127.0.0.1 -U netflix -d netflix', '--health-interval', '1s', 'postgres:17');
  databaseStarted = true;
  for (let attempt = 0; attempt < 40; attempt++) {
    if (docker('inspect', '-f', '{{.State.Health.Status}}', database) === 'healthy') break;
    assert.ok(attempt < 39, 'Test PostgreSQL did not become ready');
    await delay(500);
  }
  docker('compose', 'run', '--rm', '--no-deps', '-e', `PGHOST=${database}`, '-e', 'PGPASSWORD=netflix-local', 'migrate');
  docker('run', '-d', '--name', fixture, '--network', network, '-p', '127.0.0.1::8080', '--mount',
    `type=bind,source=${resolve('tests/integration/billing-fixture.mjs')},target=/fixture.mjs,readonly`,
    'node:24-alpine', 'node', '/fixture.mjs');
  fixtureStarted = true;
  const control = 'http://' + docker('port', fixture, '8080/tcp') + '/control';
  const provider = (values) => expect(fetch(control, { method: 'POST', body: JSON.stringify(values) }), 200);
  docker('compose', 'run', '--detach', '--no-deps', '--name', api, '-p', '127.0.0.1::8080',
    '-e', `ConnectionStrings__Postgres=Host=${database};Database=netflix;Username=netflix;Password=netflix-local`,
    '-e', 'Stripe__TestSecretKey=' + ['sk', 'test', 'fixture'].join('_'),
    '-e', `Stripe__BaseUrl=http://${fixture}:8080/v1/`,
    '-e', 'Stripe__PremiumPriceId=price_fixture', '-e', `Stripe__WebhookSecret=${endpointSecret}`,
    '-e', 'Stripe__PublicOrigin=http://localhost:8080', 'api');
  apiStarted = true;
  origin = 'http://' + docker('port', api, '8080/tcp');
  for (let attempt = 0; attempt < 40; attempt++) {
    if (await fetch(origin + '/health/ready').then(response => response.ok, () => false)) break;
    assert.ok(attempt < 39, 'Test API did not become ready');
    await delay(500);
  }

  await expect(call('POST', '/api/auth/register', { body: { email, password, profileName: 'Billing fixture' } }), 202);
  ({ accountId: account, accessToken: token } = await expect(call('POST', '/api/auth/login', { body: { email, password } }), 200));
  assert.deepEqual(await subscription(), { status: 'free', paidThroughAt: null, premium: false, checkoutAvailable: true });
  await expect(call('POST', billing + 'checkout'), 403);
  const profileId = sql(`UPDATE identity.accounts SET email_verified_at = now() WHERE id = '${account}';
    INSERT INTO catalog.movies (id,title,overview,attribution)
      VALUES ('${movieId}','Billing playback fixture','A12 test','Test fixture');
    INSERT INTO media.assets (id,movie_id,source_key,expected_bytes,state,master_playlist_key,duration_ms,upload_expires_at)
      VALUES ('${assetId}','${movieId}','fixture/${assetId}',1,'ready','fixture/${assetId}/master.m3u8',120000,now());
    UPDATE catalog.movies SET active_asset_id = '${assetId}' WHERE id = '${movieId}';
    SELECT id FROM identity.profiles WHERE account_id = '${account}';`);
  const deviceId = randomUUID();
  const openFilm = (status) => expect(call('POST', `/api/playback/movies/${movieId}/sessions`, {
    body: { profileId, deviceId },
  }), status);
  await openFilm(403);

  const [{ url }, retry] = await Promise.all([checkout(), checkout()]);
  assert.equal(retry.url, url, 'concurrent checkout returns the same hosted session');
  assert.match(url, /^https:\/\/checkout\.stripe\.com\//);
  const sessionId = url.split('/').at(-1);
  assert.equal((await subscription()).premium, false);
  const paidThrough = Math.floor(Date.now() / 1000) + 3600;
  const invoiceId = 'in_' + suffix;
  const { subscription: reference } = await provider({ sessionId, status: 'active', invoiceId, paidThrough });
  await webhook('forged', 'invoice.paid', invoiceId, { invalid: true, status: 400 });
  await webhook('old', 'invoice.paid', invoiceId, { offset: -600, status: 400 });
  await webhook('live', 'invoice.paid', invoiceId, { live: true, status: 400 });
  const rejectReturn = `billing_fixture_${suffix}`;
  sql(`ALTER TABLE billing.payment_events ADD CONSTRAINT ${rejectReturn}
    CHECK (provider_event_id <> '${eventId('return')}') NOT VALID;`);
  try {
    await webhook('return', 'checkout.session.completed', sessionId, { status: 503 });
    assert.equal(sql(`SELECT count(*) FROM billing.payment_events WHERE provider_event_id = '${eventId('return')}';`), '0');
  } finally {
    sql(`ALTER TABLE billing.payment_events DROP CONSTRAINT ${rejectReturn};`);
  }
  await webhook('return', 'checkout.session.completed', sessionId);
  await waitForEvent('return', 'ignored');
  assert.equal((await subscription()).premium, false);
  await openFilm(403);
  await provider({ sessionId, failNextInvoice: true });
  await Promise.all(Array.from({ length: 5 }, () => webhook('paid', 'invoice.paid', invoiceId)));
  await waitForEvent('paid', 'error');
  assert.equal((await subscription()).premium, false, 'A failed attempt leaves the subscription pending');
  const activationAudit = () => sql(`SELECT count(*) FROM identity.audit_log
    WHERE event_key = 'stripe:${eventId('paid')}' AND account_id = '${account}';`);
  assert.equal(activationAudit(), '0');
  await waitForEvent('paid', 'processed');
  assert.deepEqual(await subscription(), { status: 'active', paidThroughAt: new Date(paidThrough * 1000).toISOString().replace('.000Z', 'Z'),
    premium: true, checkoutAvailable: false });
  assert.equal(activationAudit(), '1', 'Five deliveries produce one activation audit entry');
  const { sessionId: playbackSession } = await openFilm(200);
  assert.equal(sql(`SELECT count(*) FROM billing.payment_events WHERE provider_event_id = '${eventId('paid')}';`), '1');
  assert.equal(sql(`SELECT count(*) FROM billing.payment_events WHERE provider_event_id = '${eventId('forged')}';`), '0');
  await expect(call('POST', billing + 'checkout'), 409);

  const failedInvoice = 'in_fail' + suffix;
  await provider({ sessionId, status: 'past_due', invoiceId: failedInvoice });
  await webhook('failed', 'invoice.payment_failed', failedInvoice);
  await waitForEvent('failed', 'processed');
  assert.equal((await subscription()).status, 'past_due');
  assert.equal((await subscription()).premium, true, 'failed renewal cannot remove time already paid');
  await provider({ sessionId, status: 'active' });
  await expect(call('POST', billing + 'cancel'), 204);
  assert.equal((await subscription()).status, 'cancel_at_period_end');
  assert.equal((await subscription()).premium, true);
  await webhook('delayed', 'customer.subscription.updated', reference);
  await waitForEvent('delayed', 'ignored');
  assert.equal((await subscription()).status, 'cancel_at_period_end');
  sql(`UPDATE billing.subscriptions SET paid_through_at = now() - interval '1 second' WHERE account_id = '${account}';`);
  assert.equal((await subscription()).premium, false);
  assert.equal((await subscription()).status, 'expired');
  await openFilm(403);
  await expect(call('DELETE', `/api/playback/sessions/${playbackSession}`), 204);
  await expect(call('POST', billing + 'checkout'), 409);
  await provider({ sessionId, status: 'canceled' });
  await webhook('ended', 'customer.subscription.deleted', reference);
  await waitForEvent('ended', 'processed');
  await webhook('latePayment', 'invoice.paid', invoiceId);
  await waitForEvent('latePayment', 'ignored');
  assert.equal((await subscription()).premium, false);
  assert.equal((await subscription()).status, 'expired', 'An older paid invoice cannot reactivate a canceled subscription');
  const next = await checkout();
  assert.equal((await subscription()).status, 'pending');
  assert.notEqual(next.url, url);
  await expect(call('POST', '/api/auth/account/delete', { body: { password } }), 204);
  assert.equal(sql(`SELECT count(*) FROM identity.accounts WHERE id = '${account}';`), '0');
  console.log('A12/B9 billing integration passed');
} finally {
  const containers = [apiStarted && api, fixtureStarted && fixture, databaseStarted && database].filter(Boolean);
  if (containers.length) docker('rm', '-fv', ...containers);
}
