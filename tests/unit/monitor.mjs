import assert from 'node:assert/strict';
import { estimateR2 } from '../../infra/monitor.mjs';

const now = new Date('2026-12-16T12:00:00Z');
const row = (bucketName, payloadSize) => ({ dimensions: { bucketName }, max: { payloadSize, metadataSize: 0 } });
const op = (actionType, requests) => ({ dimensions: { actionType }, sum: { requests } });
assert.deepEqual(estimateR2({ storage: [], operations: [] }, now, 0.0185), { ratio: 0, usd: 0 });
assert.deepEqual(estimateR2({
  storage: [row('media', 7e9), row('media', 6e9), row('backup', 2e9)],
  operations: [op('GetObject', 1e6), op('DeleteObject', 1e7)],
}, now, 0.0185), { ratio: 0.9, usd: 0 });
const overBudget = estimateR2({
  storage: [row('media', 10.1e9)],
  operations: [op('PutObject', 500001), op('GetObject', 5000001)],
}, now, 0.0185);
assert.equal(overBudget.ratio, 1.01);
assert.ok(Math.abs(overBudget.usd - 4.8785) < 1e-9);
assert.throws(() => estimateR2({ storage: [], operations: [op('GetObject', -1)] }, now, 0.0185));
console.log('R2 projection, free quotas and billing unit rounding passed.');
