// Полный вход фронтенда education-platform (Next.js, NextAuth) в настоящем Chrome: страница входа → страницы сервиса входа (телефон, пароль) →
// кабинет → выход. Запускает check-education-platform.sh (bun: на машине разработки node не запускается).
// Печатает одну строку JSON — результаты шагов; проверяет их скрипт-обёртка.
// Настройки: FRONT (адрес фронтенда), LOGIN, PASSWORD, CHROME (путь к Chrome).
import puppeteer from "puppeteer-core";

// Вход людей в education-platform — через nginx (http://localhost): он же отдаёт фронтенд и API с одного адреса (CSP фронтенда допускает только его).
const FRONT = process.env.FRONT ?? "http://localhost";
const LOGIN = process.env.LOGIN ?? "79990000001";
const PASSWORD = process.env.PASSWORD ?? "Test1234!";
const CHROME = process.env.CHROME ?? "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
const SLOW = 180_000; // первый заход в dev-режиме Next.js собирает страницы долго

const result = {};
const browser = await puppeteer.launch({ executablePath: CHROME, headless: true, args: ["--no-sandbox"] });
try {
  const page = await browser.newPage();
  await page.setViewport({ width: 1280, height: 900 });
  // Ответы API проекта (через nginx) на запросы кабинета: токен человека должен приниматься всеми сервисами, ни одного 401.
  const api = {};
  page.on("response", (response) => {
    const url = new URL(response.url());
    if (url.pathname.startsWith("/api/") && !url.pathname.startsWith("/api/auth/")) api[url.pathname] = response.status();
  });
  const settle = (action) => Promise.all([page.waitForNavigation({ waitUntil: "networkidle2", timeout: SLOW }), action]);

  // 1. Страница входа проекта
  await page.goto(`${FRONT}/login`, { waitUntil: "networkidle2", timeout: SLOW });
  result.loginPage = (await page.title()).includes("Войти") && (await page.$("button")) !== null;

  // 2. «Войти» → страница сервиса входа проекта (Authorization Code + PKCE, клиент education-web)
  await settle(page.click("button"));
  const auth = new URL(page.url());
  result.redirectedToAuth = auth.port === "8180" && auth.pathname === "/realms/education/protocol/openid-connect/auth";
  result.pkce = auth.searchParams.get("code_challenge_method") === "S256" && auth.searchParams.get("client_id") === "education-web";

  // 3. Телефон → пароль
  await page.type("input#username", LOGIN);
  await settle(page.click("button[name=next]"));
  result.passwordStep = (await page.$("input#password")) !== null;
  await page.type("input#password", PASSWORD);
  await settle(page.click("button#kc-login"));

  // 4. Кабинет: вернулись во фронтенд, сессия NextAuth есть, роли и токен — из токена сервиса входа
  result.cabinetUrl = new URL(page.url()).pathname;
  const session = await page.evaluate(async () => (await fetch("/api/auth/session")).json());
  result.sessionUser = Boolean(session?.user?.id) && Boolean(session?.accessToken) && !session?.error;
  result.sessionRoles = session?.user?.roles ?? [];
  const claims = JSON.parse(Buffer.from(session.accessToken.split(".")[1], "base64url").toString());
  result.tokenSub = claims.sub; // session.user.id в NextAuth — случайный (Auth.js без адаптера), поэтому сравниваем sub токена
  result.tokenAudience = [claims.aud].flat().includes("education");
  result.tokenIssuer = claims.iss;

  await new Promise((resolve) => setTimeout(resolve, 6000)); // кабинет догружает данные после первого показа
  result.api200 = Object.values(api).filter((status) => status === 200).length;
  result.api401 = Object.values(api).filter((status) => status === 401).length;
  result.apiOther = Object.entries(api).filter(([, status]) => status !== 200).map(([path, status]) => `${status} ${path}`);

  // 5. Токен сессии отдаём скрипту-обёртке: она проверяет, что его принимает настоящий сервис проекта (из страницы запрос к другому
  // порту упёрся бы в CORS — это не вход, а настройка сервисов проекта).
  result.accessToken = session.accessToken;

  // 6. Меню пользователя → «Выйти» → страница входа; сессии нет
  const menu = await page.waitForSelector("header button.cursor-pointer, button:has(svg.lucide-chevron-down)", { timeout: 60_000 });
  await menu.click();
  const logout = await page.waitForFunction(
    () => [...document.querySelectorAll('[role="menuitem"]')].find((item) => item.textContent.includes("Выйти")) ?? false, { timeout: 15_000 });
  result.logoutItem = logout !== null;
  await Promise.all([page.waitForFunction((origin) => location.pathname === "/login" && location.origin === origin, { timeout: SLOW }, new URL(FRONT).origin), logout.evaluate((element) => element.click())]);
  result.afterLogoutUrl = new URL(page.url()).pathname;
  const after = await page.evaluate(async () => (await fetch("/api/auth/session")).json());
  result.sessionGone = !after?.user;

  // 7. Сеанс на сервере входа тоже завершён: новый вход снова просит телефон (а не входит без вопросов)
  await page.goto(`${FRONT}/login`, { waitUntil: "networkidle2", timeout: SLOW });
  await settle(page.click("button"));
  result.askedAgain = (await page.$("input#username")) !== null;
} catch (error) {
  result.error = String(error?.message ?? error).slice(0, 300);
} finally {
  await browser.close();
}
console.log(JSON.stringify(result));
