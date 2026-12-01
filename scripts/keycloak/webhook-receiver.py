#!/usr/bin/env python3
"""Приёмник вебхуков для проверки событий сервиса входа (scripts/keycloak/check-events.sh) — и пример получателя.

Что делает получатель, как его описывает docs/events.md (здесь — по порядку):
  1. читает тело запроса «как есть» (подпись считается от байтов тела, не от переразобранного JSON);
  2. проверяет время X-Auth-Timestamp (не старше 5 минут — иначе записанный запрос не воспроизвести);
  3. проверяет подпись X-Auth-Signature = "v1=" + hex(HMAC-SHA256(ключ подписки, "{timestamp}.{тело}")), сравнение — постоянного времени;
  4. отбрасывает уже обработанный id события (X-Auth-Event-Id: при повторе приходит тот же) и отвечает 200 — повтор не ломает получателя;
  5. отвечает 2xx только когда событие сохранено; иначе 5xx — сервис входа повторит позже.

Запуск: webhook-receiver.py <порт> <файл событий> <файл «сколько первых запросов отвечать 500»> <ключ подписки>
Каждое принятое событие дописывается строкой JSON в файл: {id, type, attempt, keyVersion, duplicate, body}; запрос, на который нарочно
ответили 500, — строкой {id, failed: true}. Сломанные подписи и просроченные запросы отвечают 401 и в файл не попадают.
"""
import hashlib
import hmac
import json
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PORT = int(sys.argv[1])
EVENTS_FILE = sys.argv[2]
FAIL_FILE = sys.argv[3]
SECRET = sys.argv[4].encode()
MAX_AGE_SECONDS = 300

lock = threading.Lock()
seen = set()


def take_failure():
    """Первые N запросов — 500 (N лежит в файле: проверка меняет его на ходу)."""
    with lock:
        try:
            left = int(open(FAIL_FILE).read().strip() or "0")
        except (OSError, ValueError):
            left = 0
        if left > 0:
            open(FAIL_FILE, "w").write(str(left - 1))
            return True
        return False


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):  # тишина: вывод получает проверка
        pass

    def do_POST(self):
        body = self.rfile.read(int(self.headers.get("Content-Length", "0")))
        timestamp = self.headers.get("X-Auth-Timestamp", "")
        signature = self.headers.get("X-Auth-Signature", "")
        expected = "v1=" + hmac.new(SECRET, timestamp.encode() + b"." + body, hashlib.sha256).hexdigest()
        fresh = timestamp.isdigit() and abs(time.time() - int(timestamp)) <= MAX_AGE_SECONDS
        if not (fresh and hmac.compare_digest(signature, expected)):
            self.send_response(401)
            self.end_headers()
            return

        if take_failure():
            with lock, open(EVENTS_FILE, "a") as out:
                out.write(json.dumps({"id": self.headers.get("X-Auth-Event-Id"), "failed": True}) + "\n")
            self.send_response(500)
            self.end_headers()
            return

        event_id = self.headers.get("X-Auth-Event-Id", "")
        with lock:
            duplicate = event_id in seen
            seen.add(event_id)
            with open(EVENTS_FILE, "a") as out:
                out.write(
                    json.dumps(
                        {
                            "id": event_id,
                            "type": self.headers.get("X-Auth-Event-Type"),
                            "attempt": self.headers.get("X-Auth-Delivery-Attempt"),
                            "keyVersion": self.headers.get("X-Auth-Key-Version"),
                            "duplicate": duplicate,
                            "body": json.loads(body),
                        },
                        ensure_ascii=False,
                    )
                    + "\n"
                )
        self.send_response(200)
        self.end_headers()


ThreadingHTTPServer(("0.0.0.0", PORT), Handler).serve_forever()
