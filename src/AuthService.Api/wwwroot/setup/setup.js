// Первичная настройка: форма отправляет код и данные первого админа на POST /auth/first-setup (ADR 0035).
// Страницу отдаёт сервис только пока настройка открыта; здесь — лишь отправка и показ ответа. Пароль и код никуда не пишутся, кроме запроса.
(function () {
  "use strict";

  var FIELDS = { code: "code", email: "email", phone: "phone", password: "password" };

  // Переход на другой адрес; тест подменяет window.setupNavigate (в jsdom переход не выполняется).
  function navigate(url) {
    if (typeof window.setupNavigate === "function") { window.setupNavigate(url); } else { window.location.replace(url); }
  }

  var form = document.getElementById("form");
  var submit = document.getElementById("submit");
  var formView = document.getElementById("form-view");
  var doneView = document.getElementById("done-view");

  function showError(id, text, focus) {
    var box = document.getElementById("error-" + id);
    if (!box) { return; }
    box.textContent = text || "";
    box.hidden = !text;
    var input = document.getElementById(id);
    if (input) {
      input.setAttribute("aria-invalid", text ? "true" : "false");
      if (text && focus && typeof input.focus === "function") { input.focus(); }
    }
  }

  function clearErrors() {
    ["code", "email", "phone", "password", "repeat", "form"].forEach(function (id) { showError(id, ""); });
  }

  function readJson(response) {
    return response.text().then(function (text) {
      try { return text ? JSON.parse(text) : null; } catch (e) { return null; }
    });
  }

  // Ответ сервиса: { error: { messages: [{ code, message, invalidField }] } }.
  function firstMessage(body) {
    var messages = body && body.error && body.error.messages;
    return messages && messages.length ? messages[0] : null;
  }

  function showFailure(response, body) {
    if (response.status === 429) {
      var wait = parseInt(response.headers.get("Retry-After") || "", 10);
      showError("form", "Слишком много попыток. Повторите" + (wait ? " через " + Math.ceil(wait / 60) + " мин." : " позже."));
      return;
    }
    var message = firstMessage(body);
    if (!message) {
      showError("form", "Не удалось создать администратора. Проверьте, что сервис работает, и повторите.");
      return;
    }
    if (message.code === "first_setup.code_rejected") { showError("code", message.message, true); return; }
    if (message.code === "first_setup.password_rejected") { showError("password", message.message, true); return; }
    if (message.code === "first_setup.contact_taken") { showError("email", message.message, true); return; }
    if (message.code === "first_setup.closed") {
      // Настройка закрыта (админ уже создан или код устарел): обычный вход.
      navigate("/auth/login");
      return;
    }
    var field = message.invalidField && FIELDS[String(message.invalidField).toLowerCase()];
    showError(field || "form", message.message, true);
  }

  // Настройка закрыта — странице здесь делать нечего.
  fetch("/auth/first-setup", { headers: { "X-Requested-With": "XMLHttpRequest" }, cache: "no-store" })
    .then(function (response) {
      if (response.status === 404) { navigate("/auth/login"); return null; }
      return readJson(response);
    })
    .then(function (state) {
      // Вход сотрудников: создаётся главный админ, «защиты владельца» нет — поле не показываем.
      if (state && state.result && state.result.staff) { document.getElementById("protect").closest(".field").hidden = true; }
    })
    .catch(function () { /* сервис недоступен: форма всё равно покажет ошибку при отправке */ });

  form.addEventListener("submit", function (event) {
    event.preventDefault();
    clearErrors();

    var password = document.getElementById("password").value;
    if (password !== document.getElementById("repeat").value) {
      showError("repeat", "Пароли не совпадают.", true);
      return;
    }

    var body = {
      code: document.getElementById("code").value,
      email: document.getElementById("email").value,
      phone: document.getElementById("phone").value || null,
      password: password,
      protectOwner: document.getElementById("protect").closest(".field").hidden ? null : document.getElementById("protect").checked,
    };

    submit.disabled = true;
    fetch("/auth/first-setup", {
      method: "POST",
      headers: { "Content-Type": "application/json", "X-Requested-With": "XMLHttpRequest" },
      body: JSON.stringify(body),
      cache: "no-store",
    })
      .then(function (response) {
        return readJson(response).then(function (json) {
          if (response.ok) {
            formView.hidden = true;
            doneView.hidden = false;
            document.getElementById("go").focus();
            return;
          }
          showFailure(response, json);
        });
      })
      .catch(function () { showError("form", "Нет связи с сервисом. Повторите попытку."); })
      .then(function () { submit.disabled = false; });
  });
}());
