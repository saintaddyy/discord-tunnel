# Privacy policy / Политика конфиденциальности

[English](#english) · [Русский](#русский)

## English

Tunnel does not collect, store or transfer personal data to the author or to any third party. There is no telemetry, no analytics, no crash reporting and no account.

**Network requests Tunnel makes on its own:**

- Discord's servers (`discord.com`, `gateway.discord.gg`, `cdn.discordapp.com`, `updates.discord.com`): to pick a working strategy, and once a minute to `discord.com` while the bypass is on. These requests carry no cookies and are not made on behalf of your Discord account.
- Two control sites (`ya.ru`, `www.gstatic.com`): to tell blocking from a lost internet connection, at the same times. No cookies.
- GitHub (`github.com`, redirected to its file host `*.githubusercontent.com`): during Install, and during Repair when the zapret files are missing or changed, the installer downloads the pinned zapret release zip from Flowseal's release page (`github.com/Flowseal/zapret-discord-youtube`). Tunnel.exe does not contain zapret, so the install needs internet access.
- GitHub (`api.github.com`, `raw.githubusercontent.com`, `github.com`): to check for zapret updates at most once a day and when you press **Check**, and to download an approved update when it is installed.
- All GitHub requests carry only the program name and version (`Tunnel-Updater/1.0.1`).

Every one of these services sees your IP address, as with any website you open. Their own privacy policies apply.

**Data stored on your PC only:** settings and service logs in `C:\ProgramData\Tunnel` (they contain the PC name, the Windows user name, its SID and profile folder paths). Logs are kept for 7 days. Nothing is sent anywhere.

**Diagnostics:** the diagnostics zip is created only when you press the **Diagnostics** button and is saved to your Desktop. Tunnel never sends it. If you choose to share it, it contains the data listed above; please send it privately, not in a public issue.

**The Discord mod** reads the state of your current voice call (connected or not, ping) inside Discord and passes it to the local service for automatic strategy switching. It does not read your token, messages or local storage, and nothing leaves your PC.

**Removal:** **Uninstall** in the Tunnel window deletes all files Tunnel created, including settings and logs.

Questions: open an issue at https://github.com/saintaddyy/discord-tunnel/issues.

## Русский

Tunnel не собирает, не хранит и не передаёт персональные данные ни автору, ни третьим лицам. Нет телеметрии, аналитики, отчётов о сбоях и учётных записей.

**Сетевые запросы, которые Tunnel делает сам:**

- Серверы Discord (`discord.com`, `gateway.discord.gg`, `cdn.discordapp.com`, `updates.discord.com`) — при подборе стратегии и раз в минуту к `discord.com`, пока обход включён. Без cookies и не от имени вашего аккаунта Discord.
- Два контрольных сайта (`ya.ru`, `www.gstatic.com`) — в те же моменты, чтобы отличить блокировку от пропавшего интернета. Без cookies.
- GitHub (`github.com`, с перенаправлением на его файловый сервер `*.githubusercontent.com`) — при установке, а при «Восстановить» — если файлов zapret нет или они изменены, установщик скачивает закреплённый архив zapret со страницы релизов Flowseal (`github.com/Flowseal/zapret-discord-youtube`). zapret не входит в Tunnel.exe, поэтому для установки нужен интернет.
- GitHub (`api.github.com`, `raw.githubusercontent.com`, `github.com`) — проверка обновлений zapret не чаще раза в сутки и по кнопке «Проверить», скачивание одобренного обновления при установке.
- Во всех запросах к GitHub только название и версия программы (`Tunnel-Updater/1.0.1`).

Каждый из этих сервисов видит ваш IP-адрес, как любой сайт. Действуют их собственные политики конфиденциальности.

**Данные только на вашем компьютере:** настройки и логи службы в `C:\ProgramData\Tunnel` (в них есть имя компьютера, имя пользователя Windows, его SID и пути к папкам профиля). Логи хранятся 7 дней. Никуда не отправляются.

**Диагностика:** архив создаётся только по кнопке «Диагностика» и сохраняется на рабочий стол. Tunnel его не отправляет. Если вы решите им поделиться, в нём будут данные, перечисленные выше: отправляйте его лично, а не в публичный issue.

**Мод для Discord** читает состояние текущего звонка (подключён или нет, пинг) внутри Discord и передаёт его локальной службе для автопереключения. Токен, сообщения и локальное хранилище он не читает, с компьютера ничего не уходит.

**Удаление:** кнопка «Удалить» в окне Tunnel удаляет все созданные им файлы, включая настройки и логи.

Вопросы: issue на https://github.com/saintaddyy/discord-tunnel/issues.
