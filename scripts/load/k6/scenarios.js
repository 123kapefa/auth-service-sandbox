// Сценарии нагрузки на сервис входа (docs/load-testing.md). Какой идёт — SCENARIO: login, refresh, revocation, services.
//   login      — вход целиком (страница, пароль, callback): самое дорогое, что делает человек;
//   refresh    — POST /auth/refresh с живой сессией (сервис ходит в Keycloak);
//   revocation — GET /me/ с живой сессией: проверка токена и отметки отзыва в Redis, Keycloak не участвует;
//   services   — GET /auth/services/users/{id}/access по ключу сервиса (токен сервиса, права из токена, Keycloak admin API).
// Нагрузка — арифметика прибытий (constant-arrival-rate): RATE запросов в секунду независимо от скорости ответов, как у настоящих людей.
// Насыщение видно по dropped_iterations (k6 не успел начать итерацию) и росту задержек.
import http from 'k6/http';
import { check } from 'k6';
import { API, KC, CSRF, HOST, USERS, signIn, userFor, arrival } from './common.js';

const SCENARIO = __ENV.SCENARIO || 'login';
const RATE = parseInt(__ENV.RATE || '5', 10);
const DURATION = __ENV.DURATION || '20s';
// Виртуальных пользователей не больше, чем людей: у каждого свой человек (и своя сессия для refresh).
const MAX_VUS = Math.min(parseInt(__ENV.MAX_VUS || '300', 10), USERS.length);

export const options = {
  scenarios: arrival(SCENARIO, RATE, DURATION, MAX_VUS),
  // k6 по умолчанию очищает cookie перед каждой итерацией. Вход — каждый раз «чистый браузер»; refresh и проверка токена работают с одной
  // сессией виртуального пользователя, её cookie должны жить между итерациями.
  // setup входит SESSIONS людей подряд: на медленной машине дольше минуты (по умолчанию k6 ждёт 60 с).
  setupTimeout: '300s',
  noCookiesReset: SCENARIO === 'refresh' || SCENARIO === 'revocation',
  // Пороги — для проверки-дымка (check-load.sh); при поиске предела читаем таблицу итогов.
  // Подметрики phase:run нужны итогам (handleSummary видит подметрику, только если на неё есть порог); входы-разминка в итоги не идут.
  thresholds: __ENV.THRESHOLDS === '1'
    ? { 'checks{phase:run}': ['rate>0.99'], 'http_req_failed{phase:run}': ['rate<0.01'], 'http_req_duration{phase:run}': ['p(95)<3000'] }
    : { 'checks{phase:run}': ['rate>=0'], 'http_req_failed{phase:run}': ['rate>=0'], 'http_req_duration{phase:run}': ['p(95)>=0'] },
  summaryTrendStats: ['avg', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
};

// Сессии для refresh и проверки токена готовит setup (SESSIONS людей входят один раз, до начала замера); виртуальный пользователь берёт cookie
// одной из них. Вход каждого из сотен виртуальных пользователей внутри замера забивал бы Keycloak и искажал результат.
// Сессий — по одной на виртуального пользователя: Keycloak не даёт использовать один refresh-токен двум пользователям одновременно (после первого
// обновления прежний недействителен), и общая сессия давала бы ложные отказы.
const SESSIONS = parseInt(__ENV.SESSIONS || String(Math.min(MAX_VUS, USERS.length)), 10);
let cookiesSet = false;
function ensureSession(data) {
  if (!cookiesSet) {
    const session = data.sessions[(__VU - 1) % data.sessions.length];
    const jar = http.cookieJar();
    // Пути — как у сервиса (AuthCookieWriter): по http refresh-cookie сужена до /auth/, иначе после первого обновления в jar окажутся две
    // одноимённые cookie (старая на «/» и новая на «/auth/»), и сервис будет читать старую.
    Object.keys(session).forEach((name) => jar.set(API, name, session[name], { path: name === 'refreshToken' ? '/auth/' : '/' }));
    cookiesSet = true;
  }
  return true;
}

export function setup() {
  if (SCENARIO === 'refresh' || SCENARIO === 'revocation') {
    const sessions = [];
    for (let i = 0; i < SESSIONS; i++) {
      // Чистый браузер на каждого: иначе SSO-сессия Keycloak первого человека войдёт «за» остальных.
      const jar = new http.CookieJar();
      if (!signIn(userFor(i + 1), 'warmup', jar)) throw new Error(`не удалось войти для сессии ${i + 1}`);
      // cookie, применимые к /auth/refresh: и общие, и узкие (токены обновления живут на узком пути).
      const cookies = jar.cookiesForURL(`${API}/auth/refresh`);
      const flat = {};
      Object.keys(cookies).forEach((name) => { flat[name] = cookies[name][0]; });
      sessions.push(flat);
    }
    return { sessions };
  }
  if (SCENARIO !== 'services') return {};
  // Токен сервиса — один на прогон (живёт минуты); ключ выдаёт scripts/load/run.sh.
  const res = http.post(`${KC}/realms/${__ENV.REALM || 'sandbox'}/protocol/openid-connect/token`, {
    grant_type: 'client_credentials',
    client_id: __ENV.CLIENT_ID,
    client_secret: __ENV.CLIENT_SECRET,
  });
  if (res.status !== 200) throw new Error(`токен сервиса не выдан: ${res.status} ${res.body}`);
  return { token: res.json('access_token'), userId: __ENV.USER_ID };
}

export function login() {
  signIn(userFor(__VU));
}

export function refresh(data) {
  ensureSession(data);
  const res = http.post(`${API}/auth/refresh`, null, { headers: CSRF, tags: { name: 'POST /auth/refresh', phase: 'run' } });
  check(res, { 'refresh: 200': (r) => r.status === 200 }, { phase: 'run' });
}

export function revocation(data) {
  ensureSession(data);
  const res = http.get(`${API}/me/`, { headers: HOST, tags: { name: 'GET /me/', phase: 'run' } });
  check(res, { 'проверка токена: 200': (r) => r.status === 200 }, { phase: 'run' });
}

export function services(data) {
  const res = http.get(`${API}/auth/services/users/${data.userId}/access?permission=profile.view`, {
    headers: { Authorization: `Bearer ${data.token}`, ...HOST },
    tags: { name: 'GET /auth/services/users/{id}/access', phase: 'run' },
  });
  check(res, { 'сервис: 200': (r) => r.status === 200 }, { phase: 'run' });
}

function seconds(duration) {
  // «25s», «2m», «1m30s», «500ms»
  let total = 0;
  String(duration).replace(/(\d+)(ms|h|m|s)/g, (_, n, unit) => { total += parseInt(n, 10) * { ms: 0.001, h: 3600, m: 60, s: 1 }[unit]; return ''; });
  return total || 1;
}

// Итоги — на экран короткой строкой и в JSON (OUT — каталог для файлов): их читают run.sh и bench.sh.
export function handleSummary(data) {
  const d = (name, key) => (data.metrics[name] && data.metrics[name].values[key] !== undefined ? data.metrics[name].values[key] : 0);
  const summary = {
    scenario: SCENARIO,
    target_rate: RATE,
    duration: DURATION,
    iterations: d('iterations', 'count'),
    // Итераций за длительность ступени (а не за время всего прогона: в него входит setup — вход людей для сессий).
    achieved_rate: Number((d('iterations', 'count') / seconds(DURATION)).toFixed(2)),
    dropped: d('dropped_iterations', 'count'),
    http_requests: d('http_reqs', 'count'),
    http_failed_rate: Number(d('http_req_failed{phase:run}', 'rate').toFixed(4)),
    checks_rate: Number(d('checks{phase:run}', 'rate').toFixed(4)),
    http_ms: {
      avg: Math.round(d('http_req_duration{phase:run}', 'avg')),
      p50: Math.round(d('http_req_duration{phase:run}', 'med')),
      p95: Math.round(d('http_req_duration{phase:run}', 'p(95)')),
      p99: Math.round(d('http_req_duration{phase:run}', 'p(99)')),
      max: Math.round(d('http_req_duration{phase:run}', 'max')),
    },
    iteration_ms: { avg: Math.round(d('iteration_duration', 'avg')), p95: Math.round(d('iteration_duration', 'p(95)')) },
    max_vus: d('vus_max', 'max'),
  };
  // Какие проверки не прошли — по именам: по ним видно, на каком шаге входа ломается.
  const failed = [];
  const walk = (group) => {
    (group.checks || []).forEach((c) => { if (c.fails > 0) failed.push(`${c.name}: ${c.fails} из ${c.passes + c.fails}`); });
    (group.groups || []).forEach(walk);
  };
  if (data.root_group) walk(data.root_group);
  summary.failed_checks = failed;
  const out = {};
  out[`${__ENV.OUT || '/out'}/summary-${SCENARIO}.json`] = JSON.stringify(summary, null, 2);
  out.stdout = `${SCENARIO}: ${summary.achieved_rate}/с из ${RATE}, пропущено ${summary.dropped}, ошибок ${(summary.http_failed_rate * 100).toFixed(2)} %, `
    + `проверок прошло ${(summary.checks_rate * 100).toFixed(1)} %, HTTP p50 ${summary.http_ms.p50} мс, p95 ${summary.http_ms.p95} мс, p99 ${summary.http_ms.p99} мс\n`
    + failed.map((f) => `  не прошло: ${f}\n`).join('');
  return out;
}
