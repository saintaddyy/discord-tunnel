# Политика безопасности / Security Policy

[Русский](#русский) · [English](#english)

---

## Русский

### Поддерживаемые версии

Tunnel — небольшой проект, который ведёт один человек. Исправления безопасности выходят только для последней версии.

| Версия | Поддержка |
| ------ | --------- |
| 1.0.x  | :white_check_mark: |
| < 1.0  | :x: |

Если у вас старая версия, скачайте последний `Tunnel.exe` из [Releases](../../releases/latest) и запустите его поверх, выбрав «Восстановить».

### Как сообщить об уязвимости

**Не публикуйте уязвимость в открытом issue, обсуждении или pull request.**

Сообщите о ней закрыто через GitHub: вкладка **Security** → **Report a vulnerability** ([прямая ссылка](../../security/advisories/new)). Сообщение увидит только владелец репозитория.

Что указать:

- версию Tunnel (щит у микрофона в Discord → внизу панели «Служба x.y.z») и версию Windows;
- что именно уязвимо и чем это грозит (например, повышение прав до SYSTEM, подмена zapret, выполнение кода в Discord);
- шаги воспроизведения или proof of concept;
- если нужен архив диагностики — приложите его **только к закрытому сообщению**: в нём имя компьютера, имя пользователя Windows, SID и пути профиля.

### Чего ожидать

Это хобби-проект без команды и SLA, поэтому сроки ориентировочные:

| Этап | Срок |
| ---- | ---- |
| Подтверждение, что сообщение получено | до 7 дней |
| Первая оценка: принято или нет, насколько серьёзно | до 14 дней |
| Исправление серьёзной уязвимости | как можно быстрее, обычно до 30 дней |

- **Если уязвимость подтверждена**, вы получите исправленный релиз и публичный GitHub Security Advisory с благодарностью (если хотите, чтобы вас указали).
- **Если отклонена**, вы получите объяснение почему.
- Пожалуйста, не раскрывайте детали публично, пока не вышло исправление или не прошло 90 дней с вашего сообщения — смотря что наступит раньше.

### Что входит в область

Код этого репозитория:

- служба `TunnelService` (работает от имени SYSTEM) и её управляющий канал `\\.\pipe\Tunnel`;
- установщик и окно `Tunnel.exe`, папка `%ProgramData%\Tunnel` и её права доступа;
- обновление zapret: проверка списка `approved-versions.json`, SHA-256, подписи `WinDivert64.sys`;
- мод для Discord (`%LOCALAPPDATA%\Tunnel\mod`) и его встраивание в `index.js`;
- сборка и релизы в GitHub Actions.

Особенно интересны: повышение прав через службу, канал или папки; подмена файлов zapret или мода; обход проверки одобренных версий; утечка данных пользователя.

### Что не входит

- Уязвимости в [zapret](https://github.com/bol-van/zapret), [сборке Flowseal](https://github.com/Flowseal/zapret-discord-youtube) или [WinDivert](https://github.com/basil00/WinDivert) — сообщайте их авторам. Если такая уязвимость задевает Tunnel (например, нужно отозвать одобренную версию), напишите и нам.
- Уязвимости самого Discord.
- То, что обход перестал работать у вашего провайдера, — это не уязвимость, создайте обычный issue.
- Атаки, которые уже требуют прав администратора на компьютере.
- Предупреждения SmartScreen, Smart App Control или антивирусов о неподписанном файле.

---

## English

### Supported versions

Tunnel is a small project maintained by one person. Security fixes are released for the latest version only.

| Version | Supported |
| ------- | --------- |
| 1.0.x   | :white_check_mark: |
| < 1.0   | :x: |

If you run an older version, download the latest `Tunnel.exe` from [Releases](../../releases/latest) and run it over the installed one, choosing **Repair**.

### Reporting a vulnerability

**Do not report vulnerabilities in public issues, discussions or pull requests.**

Report privately through GitHub: **Security** tab → **Report a vulnerability** ([direct link](../../security/advisories/new)). Only the repository owner can see the report.

Please include:

- the Tunnel version (shield next to the mic in Discord → "Service x.y.z" at the bottom of the panel) and your Windows version;
- what is vulnerable and the impact (e.g. elevation to SYSTEM, zapret substitution, code execution inside Discord);
- steps to reproduce or a proof of concept;
- if a diagnostics zip helps, attach it **to the private report only**: it contains the PC name, the Windows user name, the SID and profile paths.

### What to expect

This is a hobby project with no team and no SLA, so the timelines are best effort:

| Stage | Time |
| ----- | ---- |
| Acknowledgement that the report was received | within 7 days |
| First assessment: accepted or not, severity | within 14 days |
| Fix for a serious vulnerability | as soon as possible, usually within 30 days |

- **If the vulnerability is confirmed**, a fixed release is published together with a public GitHub Security Advisory crediting you (if you want to be credited).
- **If it is declined**, you get an explanation why.
- Please keep the details private until a fix is released or 90 days have passed since your report, whichever comes first.

### In scope

The code in this repository:

- the `TunnelService` service (runs as SYSTEM) and its control channel `\\.\pipe\Tunnel`;
- the `Tunnel.exe` installer and window, the `%ProgramData%\Tunnel` folder and its ACL;
- zapret updates: the `approved-versions.json` check, SHA-256, the `WinDivert64.sys` signature check;
- the Discord mod (`%LOCALAPPDATA%\Tunnel\mod`) and how it is injected into `index.js`;
- builds and releases in GitHub Actions.

Of particular interest: privilege escalation through the service, the pipe or the folders; tampering with zapret or mod files; bypassing the approved-versions check; leaking user data.

### Out of scope

- Vulnerabilities in [zapret](https://github.com/bol-van/zapret), [Flowseal's build](https://github.com/Flowseal/zapret-discord-youtube) or [WinDivert](https://github.com/basil00/WinDivert) — report them upstream. If one affects Tunnel (for example, an approved version must be withdrawn), let us know too.
- Vulnerabilities in Discord itself.
- The bypass no longer working with your ISP — that is not a vulnerability; open a regular issue.
- Attacks that already require administrator rights on the machine.
- SmartScreen, Smart App Control or antivirus warnings about the unsigned file.
