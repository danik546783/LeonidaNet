# server-local — локальный запуск menyoo-server (LeonidaNet)

Быстрый старт (Windows, из папки `server-local\`):

```powershell
# 1. Положите официальный menyoo-server.exe рядом (или укажите путь).
.\menyoo-server.exe --config server.toml
```

Конфиг поднимает сервер на `127.0.0.1:27025` и подключает ресурс
`../resources/leonida-core` (HWID-античит, роли, скины, комфорт-команды).

- Лаунчер в режиме `dev.txt` (§3.6 ROADMAP) тоже смотрит на `127.0.0.1:27025`.
- SQLite-база: `server-local\data\menyoo_server.db` (создаётся автоматически, WAL).
- Консоль: `status`, `players`, `say <msg>`, `reload` (live-reload Lua без рестарта),
  `kick <id>`, `ban <uid> <reason>`, `stop`.
- Юнит-тесты Lua-логики: `python -m pytest tests/test_leonida_core.py`
  (нужен `lupa` — ставится в `.pytest_deps`, см. AGENTS.md).