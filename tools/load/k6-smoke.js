// P13 load smoke (k6, https://k6.io). Run it against STAGING only: it writes attendance and payslips.
//
//   k6 run -e BASE_URL=https://staging-api.example.com \
//          -e EMPLOYEES_FILE=employees.json -e HR_USER=hr@org.test -e HR_PASSWORD=... \
//          -e LAT=30.0444 -e LNG=31.2357 -e PAYROLL_MONTH=1 -e PAYROLL_YEAR=2027 tools/load/k6-smoke.js
//
// employees.json: [{ "username": "...", "password": "..." }, ...] for employees of one branch whose check-in
// method is Location, with LAT/LNG inside one of its check-in points. Every login comes from the k6 machine, so
// with more than 60 employees raise RateLimiting__AuthPermitPerMinute on staging for the run.
//
// Targets (PHASES_ROADMAP.md P13): 200 check-ins a minute with p95 under 1 s and no 5xx, and the payroll of a
// 1000-employee organization generated within the threshold below.
import http from 'k6/http';
import { check, fail } from 'k6';
import { SharedArray } from 'k6/data';

const BASE = __ENV.BASE_URL;
const employees = new SharedArray('employees', () => JSON.parse(open(__ENV.EMPLOYEES_FILE)));
const PAYROLL_SECONDS = Number(__ENV.PAYROLL_MAX_SECONDS || 120);

export const options = {
  scenarios: {
    checkins: {
      executor: 'constant-arrival-rate',
      exec: 'checkIn',
      rate: 200,
      timeUnit: '1m',
      duration: '3m',
      preAllocatedVUs: 20,
      maxVUs: 60,
    },
    payroll: {
      executor: 'shared-iterations',
      exec: 'payroll',
      vus: 1,
      iterations: 1,
      startTime: '3m30s',
      maxDuration: `${PAYROLL_SECONDS + 30}s`,
    },
  },
  thresholds: {
    'http_req_failed{scenario:checkins}': ['rate<0.01'],
    'http_req_duration{scenario:checkins}': ['p(95)<1000'],
    'http_req_duration{scenario:payroll}': [`max<${PAYROLL_SECONDS * 1000}`],
  },
};

function login(username, password) {
  const res = http.post(`${BASE}/api/Auth/login`, JSON.stringify({ username, password }), {
    headers: { 'Content-Type': 'application/json' },
    tags: { name: 'login' },
  });
  if (res.status !== 200) fail(`login ${username}: ${res.status}`);
  const body = res.json();
  return (body.data || body).accessToken;
}

const tokens = {};

export function checkIn() {
  const user = employees[(__VU * 7919 + __ITER) % employees.length];
  tokens[user.username] = tokens[user.username] || login(user.username, user.password);
  // Alternating punches keep each employee's day valid however many times the scenario picks them.
  const punch = __ITER % 2 === 0 ? 1 : 2;
  const res = http.post(`${BASE}/api/Attendance/check`, JSON.stringify({
    punchType: punch,
    method: 2, // Location
    latitude: Number(__ENV.LAT),
    longitude: Number(__ENV.LNG),
  }), {
    headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${tokens[user.username]}` },
    tags: { name: 'check' },
  });
  // A business refusal (400/409: already checked in, outside hours) is fine for load; a 5xx is not.
  check(res, { 'no server error': r => r.status < 500, 'not rate limited': r => r.status !== 429 });
}

export function payroll() {
  const token = login(__ENV.HR_USER, __ENV.HR_PASSWORD);
  const res = http.post(`${BASE}/api/Payroll/generate-payslips`, JSON.stringify({
    month: Number(__ENV.PAYROLL_MONTH),
    year: Number(__ENV.PAYROLL_YEAR),
    updateExisting: true,
  }), {
    headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${token}` },
    timeout: `${PAYROLL_SECONDS + 30}s`,
    tags: { name: 'generate-payslips' },
  });
  check(res, { 'payroll generated': r => r.status === 200 });
}
