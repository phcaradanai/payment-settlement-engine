// Open-model load: flows start at a fixed rate whether or not the system keeps up, so slowness shows as latency and dropped flows.
//
// One flow is 5 requests on average: create, authorize, capture, read (always), list (every 2nd), partial refund (every 4th)
// and a second capture sent at the same moment with the same key (every 4th). RATE is requests per second, so flows start at RATE / 5.
import http from 'k6/http';
import { Counter, Trend } from 'k6/metrics';
import { SharedArray } from 'k6/data';
import exec from 'k6/execution';

const keys = new SharedArray('keys', () => JSON.parse(open('/out/bench/keys.json')));
const rate = Number(__ENV.RATE || 25);
const seconds = Number(__ENV.SECONDS || 45);
const warmup = Number(__ENV.WARMUP || 10);
const faults = Number(__ENV.FAULTS || 0); // share of captures whose reply never arrives
if (!__ENV.RUN_ID) throw new Error('RUN_ID is required');
const base = __ENV.BASE || 'http://api:8080';
const ops = ['create', 'authorize', 'capture', 'duplicate', 'refund', 'read', 'list'];

const total = new Trend('total_ms', true); // what the client waited
const own = new Trend('own_ms', true); // the same without the wait for the simulated provider (Server-Timing)
const replayed = new Counter('replayed'); // stored answers; only the deliberate duplicates may be
const unexpected = new Counter('unexpected');
const accepted = new Counter('accepted');

const scenario = (duration, startTime, phase) => ({
  executor: 'constant-arrival-rate', exec: 'flow', rate, timeUnit: '5s', duration: `${duration}s`, startTime: `${startTime}s`, tags: { phase }, env: { PHASE: phase },
  preAllocatedVUs: Math.max(20, rate), maxVUs: Math.max(60, rate * 3), gracefulStop: '15s',
});
export const options = {
  scenarios: { warmup: scenario(warmup, 0, 'warmup'), measured: scenario(seconds, warmup, 'measured') },
  summaryTrendStats: ['med', 'p(95)', 'p(99)', 'max'],
  thresholds: Object.assign(
    { 'total_ms{phase:measured}': ['p(95)<500'], 'own_ms{phase:measured}': ['p(95)<500'], 'unexpected': ['count==0'], 'replayed': ['count==0'], 'accepted{phase:measured}': ['count>0'], 'dropped_iterations{phase:measured}': ['count==0'], 'iterations{phase:measured}': ['count>0'] },
    ...ops.map(op => ({ [`total_ms{phase:measured,op:${op}}`]: ['p(95)<500'], [`own_ms{phase:measured,op:${op}}`]: ['p(95)<500'], [`accepted{phase:measured,op:${op}}`]: ['count>=0'] })),
  ),
};

// A fixed seed per flow number: every run draws the same merchants, amounts and choices.
function random(seed) {
  let s = (seed * 2654435761) >>> 0;
  return () => { s = (s + 0x6d2b79f5) >>> 0; let t = Math.imul(s ^ (s >>> 15), 1 | s); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
}
function record(op, response, ok) {
  if (!ok.includes(response.status)) { unexpected.add(1, { op, status: String(response.status) }); return false; }
  if (response.headers['Idempotent-Replayed'] && op !== 'capture' && op !== 'duplicate') replayed.add(1, { op });
  const provider = /provider;dur=([\d.]+)/.exec(response.headers['Server-Timing'] || '');
  total.add(response.timings.duration, { op });
  own.add(response.timings.duration - (provider ? Number(provider[1]) : 0), { op });
  accepted.add(1, { op });
  return true;
}

export function flow() {
  const n = exec.scenario.iterationInTest;
  const next = random(n + (__ENV.PHASE === 'warmup' ? 1e6 : 0) + Number(__ENV.SEED || 1) * 1e7);
  // A fifth of the flows goes to ten busy merchants, the rest is spread over all of them.
  const token = keys[Math.floor(next() * (next() < 0.2 ? 10 : keys.length))];
  const run = `${__ENV.NAME}-${__ENV.RUN_ID}-${__ENV.PHASE}-${n}`; // RUN_ID is new every time: a key used before would only return its stored answer
  const params = (op, key) => ({ headers: Object.assign({ Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' }, key && { 'Idempotency-Key': `${run}-${key}` }), tags: { op, name: op } });

  const amount = 2000 + Math.floor(next() * 500000);
  const scenario = next() < faults ? 'capture:timeout,capture:no_webhook' : null;
  const created = http.post(`${base}/v1/payment-intents`, JSON.stringify({ reference: run, amount_minor: amount, currency: 'THB', sandbox_scenario: scenario }), params('create', 'create'));
  if (!record('create', created, [201])) return;
  const url = `${base}/v1/payment-intents/${created.json('id')}`;

  const authorized = http.post(`${url}/authorize`, '{}', params('authorize', 'authorize'));
  if (!record('authorize', authorized, [200, 202]) || authorized.status !== 200) return;

  let captured;
  if (n % 4 === 1) {
    const pair = http.batch([['POST', `${url}/capture`, '{}', params('capture', 'capture')], ['POST', `${url}/capture`, '{}', params('duplicate', 'capture')]]);
    record('capture', pair[0], [200, 202]);
    record('duplicate', pair[1], [200, 202]);
    captured = pair[0].status === 200 || pair[1].status === 200;
  } else {
    const one = http.post(`${url}/capture`, '{}', params('capture', 'capture'));
    record('capture', one, [200, 202]);
    captured = one.status === 200;
  }
  record('read', http.get(url, params('read')), [200]);
  if (n % 2 === 0) record('list', http.get(`${base}/v1/payment-intents?limit=20`, params('list')), [200]);
  if (n % 4 === 3 && captured) record('refund', http.post(`${url}/refunds`, JSON.stringify({ amount_minor: Math.floor(amount / 3) }), params('refund', 'refund')), [200, 202]);
}

export function handleSummary(data) {
  const m = data.metrics;
  const values = name => (m[name] ? m[name].values : null);
  const summary = { name: __ENV.NAME, rate, seconds, warmup, faults, all: { total: values('total_ms{phase:measured}'), own: values('own_ms{phase:measured}') }, ops: {},
    accepted: values('accepted{phase:measured}').count, flows_due: Math.round(rate / 5 * seconds), flows: values('iterations{phase:measured}').count, dropped_flows: (values('dropped_iterations{phase:measured}') || { count: 0 }).count, unexpected: (values('unexpected') || { count: 0 }).count + (values('replayed') || { count: 0 }).count };
  for (const op of ops) if (values(`accepted{phase:measured,op:${op}}`)) summary.ops[op] = { count: values(`accepted{phase:measured,op:${op}}`).count, total: values(`total_ms{phase:measured,op:${op}}`), own: values(`own_ms{phase:measured,op:${op}}`) };
  const line = `${__ENV.NAME}: ${summary.accepted} accepted (${(summary.accepted / seconds).toFixed(1)}/s), flows ${summary.flows} of ${summary.flows_due}, dropped flows ${summary.dropped_flows}, unexpected ${summary.unexpected}, total p95 ${summary.all.total['p(95)'].toFixed(0)} ms p99 ${summary.all.total['p(99)'].toFixed(0)} ms, own p95 ${summary.all.own['p(95)'].toFixed(0)} ms p99 ${summary.all.own['p(99)'].toFixed(0)} ms\n`;
  return { [`/out/bench/${__ENV.NAME}-k6.json`]: JSON.stringify(summary, null, 1), stdout: line };
}
