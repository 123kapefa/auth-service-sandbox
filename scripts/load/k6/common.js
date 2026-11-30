// Общее для сценариев k6 (docs/load-testing.md): адреса, пользователи, вход «как браузер» и разбор страницы Keycloak.
import http from 'k6/http';
import { check } from 'k6';

// Куда ходит k6 (из контейнера k6 — через host.docker.internal) и под какими именами сервис отдаёт адреса в редиректах (publicUrls).
export const API = __ENV.API || 'http://localhost:8080';
export const KC = __ENV.KC || 'http://localhost:8180';
const PUBLIC_API = __ENV.PUBLIC_API || 'http://localhost:8080';
const PUBLIC_KC = __ENV.PUBLIC_KC || 'http://localhost:8180';

// Пользователи нагрузки: USERS_COUNT покупателей 79980000001… (пароль общий; создаёт scripts/load/seed-users.py). Много разных людей, а не
// один: одновременные входы одного человека упираются в блокировку его строки в Keycloak, а так не бывает у настоящих людей.
export const PASSWORD = __ENV.PASSWORD || 'Test1234!';
const COUNT = parseInt(__ENV.USERS_COUNT || '300', 10);
export const USERS = __ENV.USERS
  ? __ENV.USERS.split(',')
  : Array.from({ length: COUNT }, (_, i) => `7998${String(i + 1).padStart(7, '0')}`);

// Имя хоста, под которым стенд знает сам себя: сервис строит redirect_uri по заголовку Host, а Keycloak принимает только адреса проекта, поэтому
// запросы к сервису идут с публичным Host, хотя k6 доходит до него по другому адресу (host.docker.internal).
const PUBLIC_API_HOST = PUBLIC_API.replace(/^https?:\/\//, '');
export const HOST = { Host: PUBLIC_API_HOST };
export const CSRF = { 'X-Requested-With': 'XMLHttpRequest', ...HOST };

// Адрес из редиректа — на тот, по которому k6 действительно доходит до стенда.
export function local(url) {
  if (url.startsWith(PUBLIC_KC)) return KC + url.slice(PUBLIC_KC.length);
  if (url.startsWith(PUBLIC_API)) return API + url.slice(PUBLIC_API.length);
  return url;
}

// Адрес отправки формы страницы входа: страницу рисует React, форм в HTML нет, всё нужное — в kcContext (url.loginAction).
export function loginAction(html) {
  const m = html.match(/"loginAction"\s*:\s*"([^"]+)"/);
  return m ? m[1].replace(/\\u0026/g, '&').replace(/&amp;/g, '&') : null;
}

function step(res, name, ok, phase) {
  return check(res, { [name]: ok }, { step: name, phase });
}

// Вход целиком, как у браузера: /auth/login → страница Keycloak → пароль → /auth/callback (cookie с токенами).
// Печатает true, если человек вошёл. Куки живут в jar виртуального пользователя k6.
// phase: run — вход и есть измеряемая нагрузка; warmup — вход виртуального пользователя перед refresh/проверкой токена (в итоги не идёт).
// jar — свой «браузер» (набор cookie) вместо cookie виртуального пользователя: setup готовит много сессий подряд, и они не должны видеть друг друга.
export function signIn(user, phase = 'run', jar = undefined) {
  const extra = jar ? { jar } : {};
  let res = http.get(`${API}/auth/login?return_to=/me/`, { redirects: 0, headers: HOST, tags: { name: 'GET /auth/login', phase }, ...extra });
  if (!step(res, 'вход: редирект на Keycloak', (r) => r.status === 302, phase)) return false;

  res = http.get(local(res.headers.Location), { redirects: 0, tags: { name: 'GET страница входа Keycloak', phase }, ...extra });
  const action = res.status === 200 ? loginAction(res.body) : null;
  if (!step(res, 'вход: страница входа с формой', () => action !== null, phase)) return false;

  res = http.post(local(action), { username: user, password: PASSWORD }, { redirects: 0, tags: { name: 'POST пароль в Keycloak', phase }, ...extra });
  if (!step(res, 'вход: Keycloak принял пароль', (r) => r.status === 302 && String(r.headers.Location).includes('/auth/callback') && !String(r.headers.Location).includes('error='), phase)) return false;

  res = http.get(local(res.headers.Location), { redirects: 0, headers: HOST, tags: { name: 'GET /auth/callback', phase }, ...extra });
  return step(res, 'вход: callback выдал сессию (302 на return_to)', (r) => r.status === 302 && !String(r.headers.Location).includes('/auth/login'), phase);
}

// Человек для виртуального пользователя: свой на каждого (пока их не больше, чем людей). Два входа одного человека одновременно Keycloak
// считает неудачей, а пять неудач подряд блокируют человека («user_temporarily_disabled», защита от перебора) — это не нагрузка, а ошибка замера.
export function userFor(vu) {
  return USERS[(vu - 1) % USERS.length];
}

// Окно прогона: ступень нагрузки (RATE — итераций в секунду) на DURATION; VUS — запас виртуальных пользователей.
export function arrival(name, rate, duration, maxVUs) {
  return {
    [name]: {
      executor: 'constant-arrival-rate',
      rate,
      timeUnit: '1s',
      duration,
      preAllocatedVUs: Math.min(maxVUs, Math.max(10, rate)),
      maxVUs,
      exec: name,
    },
  };
}
