import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { setTimeout as delay } from 'node:timers/promises';

const web = 'http://127.0.0.1:' + (process.env.WEB_PORT || 8080);
const grafana = 'http://127.0.0.1:' + (process.env.GRAFANA_PORT || 3000);
const fixture = randomUUID();
const marker = 'observability-private-query-' + fixture;
const brokenApi = 'a10-limited-' + fixture.slice(0, 8);
let brokenApiStarted = false;
const docker = (...args) => execFileSync('docker', ['compose', ...args], { encoding: 'utf8' });
const sql = input => execFileSync('docker', ['compose', 'exec', '-T', 'postgres',
  'psql', '-X', '-qAt', '-U', 'netflix', '-d', 'netflix', '-v', 'ON_ERROR_STOP=1'], { input, encoding: 'utf8' });
const internal = (host, path = '/metrics') => docker('exec', '-T', 'proxy', 'wget', '-qO-', 'http://' + host + path);
const monitorFetch = url => docker('exec', '-T', 'monitor', 'node', '-e',
  'fetch(process.argv[1]).then(response => response.text()).then(console.log)', url);

try {
  sql(`INSERT INTO billing.payment_events (id, provider, provider_event_id, event_type, provider_object_id, outcome)
       VALUES ('${fixture}', 'stripe', '${fixture}', 'test.fixture', 'fixture', 'failed');
       INSERT INTO platform.jobs (id, kind, dedup_key, payload, state, max_attempts, lease_token, lease_until)
       VALUES ('${fixture}', 'metrics.fixture', '${fixture}', '{}', 'running', 1, gen_random_uuid(), now() - interval '10 minutes');`);
  const request = await fetch(web + '/api/search?q=' + marker);
  assert.equal(request.status, 200);
  const requestId = request.headers.get('x-request-id');
  assert.match(requestId, /^[a-f0-9]{32}$/);
  for (let attempt = 0; attempt < 2; attempt++) {
    assert.equal((await fetch(web + '/api/catalog/movies/' + fixture)).status, 404);
  }
  const metrics = internal('api:8080') + internal('api2:8080');
  assert.match(metrics, /netflix_http_requests_total\{route="\/api\/search",method="GET",status="200"\} [1-9]/);
  assert.match(metrics, /netflix_http_requests_total\{route="\/api\/catalog\/movies\/\{id:guid\}",method="GET",status="404"\} [1-9]/);
  assert.match(metrics, /netflix_http_responses_total\{class="5xx"\} 0/);
  assert.match(metrics, /netflix_catalog_cache_lookups_total\{result="hit"\} [1-9]/);
  assert.match(metrics, /netflix_catalog_cache_lookups_total\{result="miss"\} [1-9]/);
  assert.match(metrics, /netflix_database_connections [1-9]/);
  assert.ok(Number(metrics.match(/netflix_job_queue_oldest_seconds (\S+)/)?.[1]) >= 600);
  assert.match(metrics, /netflix_jobs_with_errors \d/);
  assert.match(metrics, /netflix_email_deliveries_total\{outcome="success"\} [1-9]/);
  assert.match(metrics, /netflix_payment_webhooks_last_24h\{outcome="failed"\} [1-9]/);
  const logs = docker('logs', '--no-color', '--no-log-prefix', 'api', 'api2');
  assert.ok(!logs.includes(marker), 'Raw query was written to logs');
  const log = logs.split(/\r?\n/).filter(line => line.startsWith('{')).map(line => JSON.parse(line))
    .find(event => event.State?.RequestId === requestId);
  assert.equal(log?.State.Route, '/api/search');
  assert.equal(log?.State.StatusCode, 200);
  const proxyLogs = docker('logs', '--no-color', '--no-log-prefix', 'proxy');
  assert.ok(!proxyLogs.includes(marker), 'Raw query was written to proxy logs');
  const proxy = proxyLogs.split(/\r?\n/).filter(line => line.startsWith('{')).map(line => JSON.parse(line))
    .find(event => event.requestId === requestId);
  assert.equal(proxy?.status, 200);
  assert.match(monitorFetch('http://127.0.0.1:9464/metrics'), /netflix_database_disk_used_ratio (?:0(?:\.\d+)?|1)/);
  assert.equal((await fetch(web + '/metrics')).status, 404);

  docker('exec', '-T', 'prometheus', 'promtool', 'check', 'rules', '/etc/prometheus/alerts.yml');
  const alerts = JSON.parse(monitorFetch('http://prometheus:9090/api/v1/rules'));
  const names = alerts.data.groups.flatMap(group => group.rules.map(rule => rule.name));
  assert.ok(names.includes('KFlexR2BudgetNearLimit') && names.includes('KFlexPaymentWebhookErrors'));
  const query = encodeURIComponent('up{job=~"netflix-api|netflix-infrastructure"}');
  let targets;
  for (let attempt = 0; attempt < 20; attempt++) {
    targets = JSON.parse(monitorFetch('http://prometheus:9090/api/v1/query?query=' + query)).data.result;
    if (targets.length === 3 && targets.every(target => target.value[1] === '1')) break;
    await delay(500);
  }
  assert.equal(targets.length, 3);
  assert.ok(targets.every(target => target.value[1] === '1'), 'Prometheus is not scraping all three targets');
  const dashboard = await (await fetch(grafana + '/api/dashboards/uid/netflix-local')).json();
  assert.equal(dashboard.dashboard.title, 'K-Flex operations');

  docker('run', '--detach', '--no-deps', '--name', brokenApi, '-p', '127.0.0.1::8080',
    '-e', 'ConnectionStrings__Postgres=Host=127.0.0.1;Port=1;Database=netflix;Username=netflix;Timeout=1', 'api');
  brokenApiStarted = true;
  const origin = 'http://' + execFileSync('docker', ['port', brokenApi, '8080/tcp'], { encoding: 'utf8' }).trim();
  let live = false;
  for (let attempt = 0; attempt < 30 && !live; attempt++) {
    live = await fetch(origin + '/health/live').then(response => response.ok, () => false);
    if (!live) await delay(500);
  }
  assert.ok(live);
  const failed = await fetch(origin + '/api/catalog/movies?limit=1');
  assert.equal(failed.status, 500);
  const failureId = failed.headers.get('x-request-id');
  assert.match(failureId, /^[a-f0-9]{32}$/);
  const failedMetrics = await (await fetch(origin + '/metrics')).text();
  assert.match(failedMetrics, /netflix_http_requests_total\{route="\/api\/catalog\/movies",method="GET",status="500"\} 1/);
  assert.match(failedMetrics, /netflix_http_responses_total\{class="5xx"\} 1/);
  assert.match(failedMetrics, /netflix_metrics_database_up 0/);
  console.log('Request JSON, cache and PostgreSQL metrics, email, webhooks, disk, alerts and Grafana passed.');
} finally {
  if (brokenApiStarted) execFileSync('docker', ['rm', '-f', brokenApi]);
  sql(`DELETE FROM billing.payment_events WHERE id = '${fixture}';
       DELETE FROM platform.jobs WHERE id = '${fixture}';`);
}
