#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Ссылки в документации (README.md и docs/**/*.md): файл существует, якорь заголовка есть (по правилам GitHub: пунктуация убирается,
каждый пробел — дефис). Внешние адреса не проверяются. Код выхода 1, если есть битая ссылка. Запуск из корня: scripts/ci/check-docs-links.py"""
import re, sys, pathlib
root = pathlib.Path('.')
def slug(h):
    h = h.strip().lower()
    h = re.sub(r'[`*_\[\]()«».,:;!?/\\|"\'<>+=&%$#@^~{}—–]', '', h)  # GitHub убирает пунктуацию
    h = h.replace('—','').replace('–','')
    h = h.replace(' ', '-')  # GitHub заменяет каждый пробел: «a — b» даёт «a--b»
    return h
def anchors(path):
    out=set(); inside=False
    for line in path.read_text(encoding='utf-8').splitlines():
        if line.startswith('```'): inside = not inside
        if inside: continue
        m = re.match(r'^(#{1,6})\s+(.*)$', line)
        if m:
            t = re.sub(r'\[([^\]]*)\]\([^)]*\)', r'\1', m.group(2))
            out.add(slug(t))
    return out
bad = 0
files = [p for p in list(root.glob('docs/**/*.md')) + [root/'README.md']]
cache = {}
for f in files:
    text = f.read_text(encoding='utf-8')
    text_nocode = re.sub(r'```.*?```', '', text, flags=re.S)
    for m in re.finditer(r'\[[^\]]*\]\(([^)\s]+)\)', text_nocode):
        link = m.group(1)
        if re.match(r'^(https?:|mailto:)', link): continue
        path, _, frag = link.partition('#')
        target = f if path == '' else (f.parent / path).resolve()
        if path and not target.exists():
            print(f"{f}: нет файла {link}"); bad += 1; continue
        if frag and str(target).endswith('.md'):
            a = cache.setdefault(target, anchors(pathlib.Path(target)))
            if slug(frag) not in a and frag.lower() not in a:
                print(f"{f}: нет якоря #{frag} в {pathlib.Path(target).name}"); bad += 1
print("ссылок с ошибками:", bad)
sys.exit(1 if bad else 0)
