# Accessibility / Доступность

[English](#english) · [Русский](#русский)

## English

Tunnel should be usable by everyone, including people who use a keyboard only, a screen reader, high contrast or large text scaling.

**Supported environments:** Windows 10 and 11 (x64), Discord desktop (Stable, PTB, Canary). The Tunnel window is a WPF app; the call panel is part of Discord's own interface.

**What we do:**

- Russian and English interface. The call panel follows Discord's dark or light theme; the Tunnel window is always dark.
- Visible focus rings on the controls of the Discord panel.
- Technical error details in the installer can be selected and copied.

**Known limitations:** the app has not been tested with screen readers (Narrator, NVDA), Windows high-contrast themes or text scaling above 150%. Keyboard-only use of the call panel has not been checked systematically. We have not done a formal accessibility audit.

**Report a barrier:** open an issue and describe what you tried, what assistive technology you use and what went wrong. Accessibility bugs are treated like any other bug.

## Русский

Tunnel должен быть удобен всем, включая тех, кто пользуется только клавиатурой, экранным диктором, высококонтрастной темой или крупным масштабом текста.

**Где работает:** Windows 10 и 11 (x64), Discord для ПК (Stable, PTB, Canary). Окно Tunnel — приложение WPF; панель в звонке — часть интерфейса самого Discord.

**Что сделано:**

- Интерфейс на русском и английском. Панель в звонке следует тёмной или светлой теме Discord; окно Tunnel всегда тёмное.
- Видимая рамка фокуса у элементов панели в Discord.
- Технические подробности ошибок установщика можно выделить и скопировать.

**Известные ограничения:** программа не проверялась с экранными дикторами (Экранный диктор, NVDA), высококонтрастными темами Windows и масштабом текста больше 150%. Управление панелью звонка только с клавиатуры систематически не проверялось. Формального аудита доступности не было.

**Сообщить о проблеме:** создайте issue: что пытались сделать, какой вспомогательной технологией пользуетесь и что пошло не так. Проблемы доступности исправляются как обычные баги.
