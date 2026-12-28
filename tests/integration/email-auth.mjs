import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHash, randomUUID } from 'node:crypto';
import { setTimeout as delay } from 'node:timers/promises';

const web = 'http://127.0.0.1:' + (process.env.WEB_PORT || 8080);
const mail = 'http://127.0.0.1:' + (process.env.MAILPIT_PORT || 8025);
const email = 'a11-' + randomUUID() + '@example.test';
const missingEmail = 'missing-' + email;
const password = 'First-test-password!';
const newPassword = 'Second-test-password!';
const startedAt = new Date().toISOString();
const docker = (...args) => execFileSync('docker', ['compose', ...args], { encoding: 'utf8' });
const sql = input => execFileSync('docker', ['compose', 'exec', '-T', 'postgres', 'psql',
  '-X', '-qAt', '-U', 'netflix', '-d', 'netflix', '-v', 'ON_ERROR_STOP=1'], { input, encoding: 'utf8' }).trim();
const request = (path, body, headers) => fetch(web + '/api/auth/' + path, body === undefined ? { headers } : {
  method: 'POST', headers: { 'Content-Type': 'application/json', ...headers }, body: JSON.stringify(body),
});
const bearer = token => ({ Authorization: 'Bearer ' + token });

async function eventually(check) {
  for (let attempt = 0; attempt < 80; attempt++) {
    const result = await check();
    if (result) return result;
    await delay(400);
  }
  assert.fail('Timed out waiting for the email worker');
}

async function findLink(subject, previousId) {
  return eventually(async () => {
    const inbox = await fetch(mail + '/api/v1/messages').catch(() => null);
    if (!inbox?.ok) return;
    const { messages } = await inbox.json();
    const item = messages.find(row => row.ID !== previousId && row.Subject === subject
      && row.To.some(to => to.Address === email));
    if (!item) return;
    const message = await (await fetch(mail + '/api/v1/message/' + item.ID)).json();
    const url = new URL(message.Text.match(/https?:\/\/[^\s]+/)[0]);
    assert.equal(url.origin, web);
    assert.ok(/^#[A-F0-9]{64}$/.test(url.hash), 'Email link contains a token in its fragment');
    return { id: item.ID, path: url.pathname, token: url.hash.slice(1) };
  });
}

const absent = await request('forgot-password', { email: missingEmail });
assert.equal(absent.status, 202, 'Forgot password accepts an unknown email');
let mailStopped = false;
try {
  docker('stop', 'mailpit');
  mailStopped = true;
  assert.equal((await request('register', { email, password, profileName: 'A11 Viewer' })).status, 202);
  const accountId = sql(`SELECT id FROM identity.accounts WHERE email = '${email}';`);
  assert.match(accountId, /^[a-f0-9-]{36}$/);
  const login = await request('login', { email, password, rememberMe: true });
  const { accessToken } = await login.json();
  const oldCookie = login.headers.get('set-cookie').split(';')[0];
  const second = await request('login', { email, password });
  const secondCookie = second.headers.get('set-cookie').split(';')[0];
  const secondAccess = (await second.json()).accessToken;
  assert.equal((await fetch(web + '/api/billing/upgrade-eligibility', { headers: bearer(accessToken) })).status, 403);
  assert.equal((await request('me', undefined, bearer(accessToken)).then(r => r.json())).emailVerified, false);

  const present = await request('forgot-password', { email });
  assert.equal(present.status, absent.status);
  assert.equal(await present.text(), await absent.text());
  assert.equal((await request('forgot-password', { email })).status, 202);
  assert.equal(sql(`SELECT count(*) FROM platform.jobs WHERE payload->>'accountId' = '${accountId}'
    AND kind = 'identity.reset_password' AND state IN ('queued', 'running');`), '1');

  await eventually(() => sql(`SELECT 1 FROM platform.jobs WHERE payload->>'accountId' = '${accountId}'
    AND kind = 'identity.verify_email' AND state = 'queued' AND last_error_code = 'smtp_error';`));
  docker('start', 'mailpit');
  mailStopped = false;
  const expired = await findLink('Verify your K-Flex email');
  await eventually(() => sql(`SELECT 1 FROM platform.jobs WHERE payload->>'accountId' = '${accountId}'
    AND kind = 'identity.verify_email' AND state = 'succeeded';`));
  assert.equal(expired.path, '/verify-email');
  sql(`UPDATE identity.email_tokens SET issued_at = now() - interval '25 hours', expires_at = now() - interval '1 hour'
       WHERE account_id = '${accountId}' AND purpose = 'verify_email';`);
  assert.equal((await request('verify-email', { token: expired.token })).status, 400);
  assert.equal((await request('resend-verification', {}, bearer(accessToken))).status, 202);
  assert.equal((await request('resend-verification', {}, bearer(accessToken))).status, 429);
  const { token } = await findLink('Verify your K-Flex email', expired.id);
  const digest = createHash('sha256').update(Buffer.from(token, 'hex')).digest('hex');
  assert.equal(sql(`SELECT count(*) FROM identity.email_tokens WHERE encode(token_hash, 'hex') = '${digest}';`), '1');
  assert.equal(sql(`SELECT count(*) FROM platform.jobs WHERE payload::text LIKE '%${token}%';`), '0');
  const outcomes = await Promise.all([request('verify-email', { token }), request('verify-email', { token })]);
  assert.deepEqual(outcomes.map(response => response.status).sort(), [204, 400]);
  assert.equal((await request('me', undefined, bearer(accessToken)).then(r => r.json())).emailVerified, true);
  assert.equal((await fetch(web + '/api/billing/upgrade-eligibility', { headers: bearer(accessToken) })).status, 204);

  const reset = await findLink('Reset your K-Flex password');
  assert.equal(reset.path, '/reset-password');
  assert.equal((await request('reset-password', { token: reset.token, password: newPassword })).status, 204);
  assert.equal((await request('reset-password', { token: reset.token, password })).status, 400);
  for (const [cookie, access] of [[oldCookie, accessToken], [secondCookie, secondAccess]]) {
    assert.equal((await request('refresh', {}, { Cookie: cookie })).status, 401);
    assert.equal((await request('me', undefined, bearer(access))).status, 401);
  }
  assert.equal((await request('login', { email, password })).status, 401);
  assert.equal((await request('login', { email, password: newPassword })).status, 200);
  assert.equal(sql(`SELECT count(*) FROM identity.audit_log
       WHERE account_id = '${accountId}' AND event_type = 'password_reset';`), '1');
  const logs = docker('logs', '--no-color', '--since', startedAt, 'api', 'api2', 'proxy', 'worker');
  assert.ok(!logs.includes(token) && !logs.includes(reset.token) && !logs.includes(newPassword));
  console.log('Queued verification and reset, retry, token expiry, Premium gate, audit and session revocation passed.');
} finally {
  if (mailStopped) docker('start', 'mailpit');
  sql(`DELETE FROM platform.jobs WHERE payload->>'accountId' IN
       (SELECT id::text FROM identity.accounts WHERE email = '${email}');
       DELETE FROM identity.audit_log WHERE account_id IN (SELECT id FROM identity.accounts WHERE email = '${email}');
       DELETE FROM identity.accounts WHERE email = '${email}';`);
}
