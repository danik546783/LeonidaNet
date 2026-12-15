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

## Замечания

- Монитор и статус-пробы НИКОГДА не регистрируют пиров (AGENTS.md §Relay Protocol).
- Релеи не пишут на диск; `ProtectSystem=strict` в юните.
- На VPS 1 vCPU / 1 GB RAM квоты: `CPUQuota=45%`, `MemoryMax=256M` на инстанс.
- Пароли/ключи в этот бандл НЕ кладутся; доступ — через SSH-ключ оператора.