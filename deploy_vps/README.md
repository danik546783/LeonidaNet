# deploy_vps — бандл деплоя LeonidaNet на Ubuntu 24.04 VPS

Три релея `menyoo-relay` (UDP `27019`, `27020`, `27021`) + read-only монитор
здоровья. Бинарник берётся из официального GitHub Releases
`joeplenty/menyoo-dx12` (`menyoo-relay-linux-x86_64`, static-PIE ELF) либо из
локальной копии в этом бандле.

## Файлы

| Файл | Назначение |
|---|---|
| `setup.sh` | Идемпотентный деплой: пользователь `menyoo`, бинарник, systemd-юниты, sysctl UDP-тюнинг, ufw. |
| `leonidanet-relay@.service` | Шаблонный systemd-юнит инстанса (`%i` = порт), hardened. |
| `leonida-relay-monitor.service` | Юнит монитора (python3, stdlib). |
| `relay_monitor.py` | MYRL PING-пробы 127.0.0.1 раз в 2 с; сводка в лог раз в минуту; 3 фейла подряд → `systemctl restart`. |
| `leonidanet-donate.service` | Юнит вебхука автодоната: `python3 /opt/leonidanet/donate_webhook.py`, tcp `27027`, hardened (`ProtectSystem=strict`, запись только в `/opt/leonidanet/data`). |
| `../tools/donate_webhook.py` | Сам скрипт из репозитория (кладётся в бандл `tools/deploy_vps.ps1`); `setup.sh` копирует его в `/opt/leonidanet/donate_webhook.py` и генерирует `donate_secret.txt` (chmod 640, один раз). |

## Установка

```bash
# с рабочей машины (Windows):
scp -r deploy_vps root@<VPS_IP>:/opt/leonidanet-src
ssh root@<VPS_IP> 'cd /opt/leonidanet-src && bash setup.sh'

# повторный запуск с обновлением бинарника:
ssh root@<VPS_IP> 'cd /opt/leonidanet-src && bash setup.sh --update'
```

## Проверка

```bash
systemctl status 'leonidanet-relay@*' leonida-relay-monitor
tail -f /var/log/leonida-relay-monitor.log
ss -lunp | grep -E '27019|27020|27021'
```

Снаружи (машина с лаунчером): UDP-проба `LNPING`+seq на `<VPS_IP>:27019-27021`
(тот же пакет, что шлёт лаунчер — `RelayProbe.cs`).

## Донат-вебхук (27027/tcp)

`POST /donate` — приём алертов доната (формат, совместимый с DonationAlerts),
`GET /health` — проверка живости.

```bash
# секрет (создаётся setup.sh один раз; 640 root:menyoo)
sudo cat /opt/leonidanet/donate_secret.txt

# ручной тест: подпись = HMAC-SHA256 hex от сырого тела
BODY='{"id":"test-1","nickname":"Tester","amount":100,"currency":"RUB","message":"#vip30"}'
SIG=$(printf '%s' "$BODY" | openssl dgst -sha256 -hmac "$(sudo cat /opt/leonidanet/donate_secret.txt)" -r | cut -d' ' -f1)
curl -sS -X POST http://82.24.145.109:27027/donate \
  -H "Content-Type: application/json" -H "X-Signature: $SIG" -d "$BODY"

systemctl status leonidanet-donate
journalctl -u leonidanet-donate -n 50 --no-pager
```

Ответы: `200 {"ok":true,"action":"vip|event|say|pending|none"}` — выдано/отложено/
принято без выдачи; `duplicate:true` при повторе того же `id`; `400` — плохой
запрос/продукт; `401` — нет/неверная подпись; `413` — тело > 4096 B;
`429` — 5 неверных подписей за минуту с одного IP (блок 600 с).

KV-ключи в `menyoo_server.db`: `leonida_adminq.list` (очередь команд для
`menyoo-server`), `leonida_donate.seen` (идемпотентность), `leonida_donate.pending`
(ники, которых ещё нет в `players`), `leonida_donate.log` (аудит).


## Замечания

- Монитор и статус-пробы НИКОГДА не регистрируют пиров (AGENTS.md §Relay Protocol).
- Релеи не пишут на диск; `ProtectSystem=strict` в юните.
- На VPS 1 vCPU / 1 GB RAM квоты: `CPUQuota=45%`, `MemoryMax=256M` на инстанс.
- Пароли/ключи в этот бандл НЕ кладутся; доступ — через SSH-ключ оператора.