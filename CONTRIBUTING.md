# Contributing / Как помочь проекту

[English](#english) · [Русский](#русский)

## English

Thanks for helping! Please read the [code of conduct](CODE_OF_CONDUCT.md) first.

### Reporting bugs

Open an issue with the **Bug report** template. Fill in the template (Tunnel and Windows versions, Discord build, antivirus, other bypass tools) and add your ISP and region. Issues are public: before attaching the diagnostics archive, open it and check what is inside (your PC name, Windows user name and SID). If you would rather not share that publicly, say so in the issue and send it privately when asked. Security problems: [SECURITY.md](SECURITY.md).

### Pull requests

1. Open an issue first for anything bigger than a small fix, so we agree on the approach.
2. Fork, create a branch, keep commits small. Commit messages: `type(scope): summary` (for example `fix(mod): hide ping when the panel is narrow`).
3. Build and test (Windows x64, .NET SDK 10.0.404 from `global.json`, Node.js 26):

   ```powershell
   npm --prefix mod ci
   $env:DOTNET_CLI_UI_LANGUAGE = 'en'
   dotnet build Tunnel.slnx -c Debug
   dotnet test Tunnel.slnx --filter "Category!=Manual&Category!=Package"
   npm --prefix mod test
   ```

   CI runs these checks on every pull request (`Category=Desktop` tests only warn there).
4. Add or update tests for behaviour changes. Code in `Tunnel.Core` is tested with fakes; anything that touches the system (services, drivers, Defender, `netsh`) stays behind an interface.
5. Describe what you changed and how you checked it in the pull request.

### Ground rules

- **Do not run the built `Tunnel.exe`, `TunnelService.exe` or `winws.exe` on your development machine.** They install a service and a driver. Test real installs in a virtual machine or on a spare PC.
- Tests must not touch the real `%LOCALAPPDATA%\Discord*` folders, the real pipe name or system settings.
- **zapret versions are approved only by the maintainer.** Pull requests that change `approved-versions.json`, `build/zapret.version` or `TunnelConstants.ApprovedVersionsUrl` will not be merged; open an issue instead.
- Tunnel runs only Discord rules from Flowseal's strategies. Changes that widen it to other sites or all traffic are out of scope.
- No telemetry, analytics or network requests beyond those listed in [PRIVACY.md](PRIVACY.md).

By contributing you agree that your contribution is licensed under the [MIT License](LICENSE).

## Русский

Спасибо за помощь! Сначала прочитайте [правила поведения](CODE_OF_CONDUCT.md).

### Сообщить о баге

Создайте issue по шаблону **Bug report**. Заполните шаблон (версии Tunnel и Windows, сборка Discord, антивирус, другие средства обхода) и добавьте провайдера и регион. Issue видят все: перед тем как приложить архив диагностики, откройте его и посмотрите, что внутри (имя компьютера, имя пользователя Windows и SID). Если не хотите выкладывать это публично, напишите об этом в issue и отправьте архив лично, когда попросят. Уязвимости: [SECURITY.md](SECURITY.md).

### Pull request

1. Для всего, что больше мелкой правки, сначала создайте issue, чтобы договориться о подходе.
2. Сделайте форк и ветку, коммитьте небольшими шагами. Сообщения коммитов: `type(scope): summary` (например, `fix(mod): hide ping when the panel is narrow`).
3. Соберите и прогоните тесты (Windows x64, .NET SDK 10.0.404 из `global.json`, Node.js 26) — команды выше, в английском разделе. CI запускает эти проверки на каждый pull request (тесты `Category=Desktop` там только предупреждают).
4. Добавьте или обновите тесты, если меняется поведение. Код `Tunnel.Core` тестируется с подделками; всё, что трогает систему (службы, драйверы, Защитник, `netsh`), остаётся за интерфейсом.
5. В описании pull request напишите, что изменили и как проверили.

### Основные правила

- **Не запускайте собранные `Tunnel.exe`, `TunnelService.exe` и `winws.exe` на компьютере разработчика.** Они ставят службу и драйвер. Настоящую установку проверяйте на виртуальной машине или отдельном ПК.
- Тесты не должны трогать настоящие папки `%LOCALAPPDATA%\Discord*`, настоящее имя канала и системные настройки.
- **Версии zapret одобряет только владелец.** Pull request с изменениями `approved-versions.json`, `build/zapret.version` или `TunnelConstants.ApprovedVersionsUrl` не принимаются — создайте issue.
- Tunnel запускает из стратегий Flowseal только правила для Discord. Изменения, которые расширяют его на другие сайты или весь трафик, вне рамок проекта.
- Никакой телеметрии, аналитики и сетевых запросов сверх перечисленных в [PRIVACY.md](PRIVACY.md).

Отправляя изменения, вы соглашаетесь, что они распространяются по [лицензии MIT](LICENSE).
