import { statfsSync } from 'node:fs';
import { createServer } from 'node:http';
import { pathToFileURL } from 'node:url';

const day = 86_400_000;
const freeActions = new Set(['deleteobject', 'deleteobjects', 'abortmultipartupload']);
const readActions = new Set(['getobject', 'headobject', 'headbucket', 'getbucketlocation', 'getbucketusage',
  'usagesummary', 'getbucketencryption', 'getbucketcors', 'getbucketlifecycleconfiguration']);
const usageQuery = `
  query R2Budget($account: string!, $month: Time, $storageStart: Time, $end: Time) {
    viewer {
      accounts(filter: {accountTag: $account}) {
        operations: r2OperationsAdaptiveGroups(limit: 10000, filter: {datetime_geq: $month, datetime_leq: $end}) {
          sum { requests }
          dimensions { actionType }
        }
        storage: r2StorageAdaptiveGroups(limit: 10000,
          filter: {datetime_geq: $storageStart, datetime_leq: $end}) {
          max { payloadSize metadataSize }
          dimensions { bucketName }
        }
      }
    }
  }`;

function count(value) {
  if (!Number.isSafeInteger(value) || value < 0) throw new Error('Invalid analytics quantity');
  return value;
}

export function estimateR2(input, now, price) {
  const buckets = new Map();
  for (const row of input.storage) {
    const bucket = row.dimensions.bucketName;
    if (typeof bucket !== 'string') throw new Error('Invalid bucket analytics');
    const bytes = count(row.max.payloadSize) + count(row.max.metadataSize);
    buckets.set(bucket, Math.max(bytes, buckets.get(bucket) ?? 0));
  }
  let writes = 0;
  let reads = 0;
  for (const row of input.operations) {
    const action = row.dimensions.actionType.toLowerCase();
    if (freeActions.has(action)) continue;
    if (readActions.has(action)) reads += count(row.sum.requests);
    // shortcut: unknown operation classes are charged at the higher rate, refine the mapping when adding storage classes.
    else writes += count(row.sum.requests);
  }
  const month = Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), 1);
  const nextMonth = Date.UTC(now.getUTCFullYear(), now.getUTCMonth() + 1, 1);
  const scale = (nextMonth - month) / Math.max(day, now.getTime() - month);
  const storageGB = [...buckets.values()].reduce((total, bytes) => total + bytes, 0) / 1e9;
  writes *= scale;
  reads *= scale;
  const fee = (quantity, allowance, unit, rate) =>
    Math.ceil(Math.max(0, quantity - allowance) / unit) * rate;
  return {
    ratio: Math.max(storageGB / 10, writes / 1e6, reads / 1e7),
    usd: fee(storageGB, 10, 1, price) + fee(writes, 1e6, 1e6, 4.50) + fee(reads, 1e7, 1e6, 0.36),
  };
}

async function readR2(account, token, price) {
  const now = new Date();
  const month = Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), 1);
  const response = await fetch('https://api.cloudflare.com/client/v4/graphql', {
    method: 'POST',
    headers: { authorization: 'Bearer ' + token, 'content-type': 'application/json' },
    body: JSON.stringify({ query: usageQuery, variables: {
      account, month: new Date(month).toISOString(), end: now.toISOString(),
      storageStart: new Date(now.getTime() - day).toISOString(),
    } }),
    signal: AbortSignal.timeout(8000),
  });
  if (!response.ok) throw new Error('Analytics request failed');
  const payload = await response.json();
  const result = payload.data?.viewer?.accounts?.[0];
  if (payload.errors?.length || !Array.isArray(result?.operations) || !Array.isArray(result?.storage))
    throw new Error('Incomplete analytics response');
  return estimateR2(result, now, price);
}

function start() {
  const account = process.env.R2_ANALYTICS_ACCOUNT_ID;
  const token = process.env.R2_ANALYTICS_TOKEN;
  const budget = Number(process.env.R2_BUDGET_USD ?? 0);
  const price = Number(process.env.R2_STANDARD_STORAGE_USD ?? 0.0185);
  if (![budget, price].every(value => Number.isFinite(value) && value >= 0))
    throw new Error('R2 budget and storage rate must be nonnegative numbers');

  const enabled = process.env.R2_MONITORING_ENABLED === 'true' || Boolean(account || token);
  let r2;
  if (account && token) {
    const refresh = async () => {
      try { r2 = await readR2(account, token, price); }
      catch { r2 = undefined; }
    };
    void refresh();
    setInterval(refresh, 300_000).unref();
  }
  createServer((request, response) => {
    if (request.url !== '/metrics') {
      response.writeHead(404).end();
      return;
    }
    const series = [
      'netflix_r2_monitoring_enabled ' + Number(enabled),
      'netflix_r2_analytics_up ' + Number(Boolean(r2)),
    ];
    if (r2) series.push(
      'netflix_r2_projected_free_tier_ratio ' + r2.ratio,
      'netflix_r2_projected_monthly_usd ' + r2.usd,
      'netflix_r2_budget_usd ' + budget,
    );
    try {
      const disk = statfsSync('/database-disk');
      if (disk.blocks > 0) series.push('netflix_database_disk_used_ratio ' + (1 - disk.bavail / disk.blocks));
    } catch { /* No value when the filesystem cannot be measured. */ }
    response.writeHead(200, { 'content-type': 'text/plain; version=0.0.4' }).end(series.join('\n') + '\n');
  }).listen(9464, '0.0.0.0');
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) start();
