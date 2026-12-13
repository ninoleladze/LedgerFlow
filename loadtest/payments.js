// k6 load test: many customers paying each other concurrently through the gateway.
//   k6 run loadtest/payments.js                        (defaults: 50 VUs for 1 minute)
//   k6 run -e BASE_URL=http://localhost:8080 -e VUS=100 -e DURATION=2m loadtest/payments.js
import http from 'k6/http';
import { check } from 'k6';
import { uuidv4 } from 'https://jslib.k6.io/k6-utils/1.4.0/index.js';

const BASE_URL = __ENV.BASE_URL || 'http://localhost:8080';
const ACCOUNTS = Number(__ENV.ACCOUNTS || 50);
const json = { headers: { 'Content-Type': 'application/json' } };

export const options = {
  vus: Number(__ENV.VUS || 50),
  duration: __ENV.DURATION || '1m',
  thresholds: {
    http_req_failed: ['rate<0.01'],
    'http_req_duration{name:submit}': ['p(95)<250'],
  },
};

export function setup() {
  const ids = [];
  for (let i = 0; i < ACCOUNTS; i++) {
    const res = http.post(`${BASE_URL}/api/accounts`, JSON.stringify({ ownerName: `load-${i}`, currency: 'GEL' }), json);
    const id = res.json('id');
    http.post(`${BASE_URL}/api/accounts/${id}/deposits`, JSON.stringify({ amount: 1000000, reference: 'load test' }), json);
    ids.push(id);
  }
  return { ids };
}

export default function ({ ids }) {
  const source = ids[Math.floor(Math.random() * ids.length)];
  let destination = source;
  while (destination === source) destination = ids[Math.floor(Math.random() * ids.length)];

  const res = http.post(
    `${BASE_URL}/api/payments`,
    JSON.stringify({ sourceAccountId: source, destinationAccountId: destination, amount: 1 + Math.floor(Math.random() * 100), currency: 'GEL' }),
    { headers: { ...json.headers, 'Idempotency-Key': uuidv4() }, tags: { name: 'submit' } },
  );
  check(res, { 'payment accepted (202)': (r) => r.status === 202 });
}

export function teardown() {
  const res = http.get(`${BASE_URL}/api/ledger/trial-balance`);
  check(res, { 'ledger balances to zero': (r) => r.json().every((line) => line.total === 0) });
}
