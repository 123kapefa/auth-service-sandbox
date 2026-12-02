"""Заглушка Have I Been Pwned (Pwned Passwords, API range) для песочницы и CI — без интернета.

  GET /range/{префикс}  — 5 hex-символов SHA-1 в любом регистре → строки «ХВОСТ:число» (35 символов хвоста), как у настоящего сервиса.
                          Утёкшим помечен пароль LEAKED_PASSWORD (его хвост — в ответе для его префикса с числом 3730471).
                          Остальные префиксы — «пустой» список: только строки-добивка с нулём (как при заголовке Add-Padding: true).
  GET /requests         — JSON: что спрашивали (префиксы и заголовок Add-Padding), для скрипта проверки: наружу уходит только префикс.
  GET /health           — 200.
В журнал пишется только метод и «/range/ПРЕФИКС» (сам протокол k-анонимности); хвосты и пароли заглушка не печатает.
Только stdlib Python: образ python:3.13-alpine без сборки (compose.yaml → pwned-stub).
"""
import hashlib
import json
import os
import re
import secrets
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PORT = 8191
LEAKED_PASSWORD = os.environ.get("PWNED_STUB_LEAKED_PASSWORD", "Passw0rd-leaked-for-tests!")
LEAKED_COUNT = 3730471
PREFIX = re.compile(r"^[0-9A-Fa-f]{5}$")
KEEP = 200  # сколько запросов помнить

leaked_hash = hashlib.sha1(LEAKED_PASSWORD.encode()).hexdigest().upper()
requests = []  # {"prefix": "ABCDE", "padding": true}


def padding(count=800):
    """Строки-добивка: случайные хвосты с нулём — по размеру ответа префикс не угадать."""
    return [f"{secrets.token_hex(18)[:35].upper()}:0" for _ in range(count)]


class Handler(BaseHTTPRequestHandler):
    def log_message(self, fmt, *args):
        pass

    def reply(self, status, body, content_type="text/plain; charset=utf-8"):
        data = body.encode()
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        path = self.path.split("?")[0]
        if path == "/health":
            return self.reply(200, "ok")
        if path == "/requests":
            return self.reply(200, json.dumps(requests), "application/json")
        match = re.fullmatch(r"/range/([^/]+)", path)
        if not match or not PREFIX.match(match.group(1)):
            return self.reply(404, "not found")
        prefix = match.group(1).upper()
        padded = self.headers.get("Add-Padding", "").lower() == "true"
        requests.append({"prefix": prefix, "padding": padded})
        del requests[:-KEEP]
        print(f"[pwned-stub] GET /range/{prefix}", flush=True)
        lines = []
        if leaked_hash.startswith(prefix):
            lines.append(f"{leaked_hash[5:]}:{LEAKED_COUNT}")
        if padded:
            lines += padding()
        secrets.SystemRandom().shuffle(lines)
        self.reply(200, "\r\n".join(lines))


if __name__ == "__main__":
    print(f"[pwned-stub] Have I Been Pwned (заглушка) на :{PORT}", flush=True)
    ThreadingHTTPServer(("0.0.0.0", PORT), Handler).serve_forever()
