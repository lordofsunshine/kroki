# KROKI

<p align="center">
  <strong>AI agent for Windows 10 and 11 that turns prompts into visual explanations of software projects.</strong>
</p>

<p align="center">
  <a href="https://github.com/lordofsunshine/kroki/releases/latest"><img src="https://img.shields.io/github/v/release/lordofsunshine/kroki?label=release" alt="Latest release" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/lordofsunshine/kroki" alt="License" /></a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-informational" alt="Platform" />
  <img src="https://img.shields.io/badge/.NET-10-512bd4" alt=".NET 10" />
</p>

<p align="center">
  <img src="https://i.postimg.cc/ncXtTgh5/image.png" alt="KROKI interface preview" width="100%" />
</p>

<p align="center">
  <img src="https://i.postimg.cc/qqtZXfxM/image.png" alt="KROKI application preview" width="100%" />
</p>

<p align="center">
  <a href="#english">English</a> | <a href="#русский">Русский</a>
</p>

## English

### Overview

KROKI is an AI agent for Windows 10 and 11 that turns prompts into visual explanations of software projects. It is a native desktop application written in C# with WPF on .NET 10: the model describes a diagram, and KROKI draws it locally.

Instead of relying on long text responses, KROKI presents information through illustrations. This makes project structures and their internal logic easier to understand without requiring knowledge of the programming language used by the project.

KROKI can help you understand a project without having to read lengthy explanations from coding assistants such as Cursor or Codex.

The application interface is built primarily around icons and contains very little text. It is designed for English and Russian. When generating an illustration, the AI model detects the language of your prompt and uses it for short annotations.

### Under the hood

KROKI is a WPF desktop application on .NET 10 with no browser runtime and no embedded web view. The model returns a compact scene description in the KROKI vector format — shapes, labels and connectors — and the local renderer turns it into a diagram.

The code is split by responsibility: `Kroki/Agent` runs prompts and tools, `Kroki/Ai` talks to OpenAI-compatible endpoints, `Kroki/Render` draws scenes, `Kroki/Vision` handles screen capture and OCR, `Kroki/Storage` keeps settings and history, `Kroki/Ui` and `Kroki/Theme` build the interface. `installer/` contains the Inno Setup script.

### Features

- **Two operating modes**
  - **Ask:** Get answers without giving the agent access to local project files.
  - **Work:** Run the agent inside a selected working directory.

- **Visual responses:** The AI model returns a scene description using the constrained KROKI vector format. The application renders the illustration locally. The visual quality and level of detail depend on the selected AI model.

- **File and project operations:** The agent can read, create, and modify files, search through the project, execute commands through `cmd.exe`, run tests, retrieve web pages, and ask follow-up questions.

- **Confirmation and rollback:** KROKI requests confirmation before writing files or executing commands. It creates snapshots of original files and supports rolling back the most recent group of changes.

- **Auto-accept mode:** Available in settings. When enabled, commands and web searches are executed without individual confirmation prompts.

- **Vision module:** Supports screen capture, image opening, OCR, and sending images to the AI model.

- **Update checks:** KROKI checks GitHub Releases for new versions and notifies you when an update is available.

### Requirements

- Windows 10 version 1809 (build 17763) or later.
- 64-bit (x64) system.
- .NET 10 SDK, required only when building from source. The installer includes the required runtime.
- An API key for the selected provider, such as Gemini or an OpenAI-compatible endpoint. Local servers that do not require authentication are also supported.

### Installation

Download the latest installer from [GitHub Releases](https://github.com/lordofsunshine/kroki/releases).

Run the `KROKI-Setup` installer. By default, the application is installed in:

```text
C:\Program Files\KROKI
```

The installer also creates shortcuts in the Start Menu and on the desktop.

### Building from source

Install the .NET 10 SDK, clone the repository, and run the following commands in PowerShell:

```powershell
git clone https://github.com/lordofsunshine/kroki.git
cd kroki

dotnet build Kroki/Kroki.csproj -c Release
dotnet run --project Kroki/Kroki.csproj
```

### Building the installer

The installer can be built using the included PowerShell script. [Inno Setup 6](https://jrsoftware.org/isinfo.php) is required.

```powershell
.\installer\build.ps1
```

The script publishes a self-contained application to `publish\` and places the installer in `installer\out\`.

To specify a version number, use the `-Version` parameter:

```powershell
.\installer\build.ps1 -Version 1.0.1
```

### First launch

1. Select an AI provider, enter its Base URL and model name, and provide your API key. The key is stored in Windows Credential Manager.
2. To use Work mode, select a working directory. File operations performed by the agent are restricted to this directory.
3. Enter your prompt in the input field and press `Enter` to send it.

### Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| `Ctrl+Alt+K` | Show the window and focus the input field |
| `Enter` | Send a prompt |
| `Shift+Enter` | Insert a new line |
| `Esc` | Close the current window or cancel an action |
| `F1` | Open the icon legend |
| `F2` | Show interface labels |

KROKI also supports the following command-line arguments:

| Argument | Description |
| --- | --- |
| `--demo` | Launch the demo |
| `--tour` | Launch the application tour |
| `--legend` | Open the icon legend |
| `--vision` | Open the Vision module |

### Data locations

KROKI stores application data in the following locations:

| Path | Description |
| --- | --- |
| `%LOCALAPPDATA%\Kroki\settings.json` | Application settings |
| `%LOCALAPPDATA%\Kroki\chats.log` | Chat log |
| `%LOCALAPPDATA%\Kroki\history.json` | Chat history |
| `%LOCALAPPDATA%\Kroki\kroki.log` | Application log |
| `.kroki` inside the working directory | File snapshots used for rollback |

### Feedback and bug reports

KROKI was developed over approximately two weeks. Feedback and bug reports are welcome.

You can contact me through the Telegram account linked to my GitHub profile.

When reporting a bug, please include steps to reproduce the issue and relevant log information.

A dedicated website and user documentation are planned.

### Third-party materials

#### Lucide

The Lucide vector icon library is used in the local source file `Render/Lucide.cs`.

Copyright (c) 2026 Lucide Icons and Contributors.

ISC License

Permission to use, copy, modify, and/or distribute this software for any purpose, with or without fee, is hereby granted, provided that the above copyright notice and this permission notice appear in all copies.

THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.

#### Feather-derived icons

Certain icons included in Lucide are derived from the Feather project and are distributed under the terms of the MIT License.

Copyright (c) 2013-present Cole Bemis.

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

---

## Русский

### О программе

KROKI - это ИИ-агент для Windows 10 и 11, который превращает запросы в визуальные объяснения устройства программных проектов. Это нативное настольное приложение на C# с WPF и .NET 10: модель описывает схему, а KROKI рисует её локально.

Вместо длинных текстовых ответов KROKI представляет информацию в виде иллюстраций. Это позволяет разобраться в структуре проекта и его внутренней логике без необходимости знать язык программирования, на котором он написан.

KROKI позволяет изучать проекты без необходимости читать длинные объяснения, которые выдают такие инструменты для разработки, как Cursor и Codex.

Интерфейс приложения в основном построен на иконках и содержит минимум текста. Приложение рассчитано на английский и русский языки. При создании иллюстрации ИИ-модель определяет язык запроса и использует его для коротких подписей.

### Как это устроено

KROKI - настольное приложение WPF на .NET 10 без браузерного рантайма и без встроенного web view. Модель возвращает компактное описание сцены в векторном формате KROKI - фигуры, подписи и связи, - а локальный отрисовщик превращает его в схему.

Код разделён по назначению: `Kroki/Agent` выполняет запросы и инструменты, `Kroki/Ai` работает с OpenAI-совместимыми endpoint, `Kroki/Render` рисует сцены, `Kroki/Vision` отвечает за захват экрана и OCR, `Kroki/Storage` хранит настройки и историю, `Kroki/Ui` и `Kroki/Theme` строят интерфейс. В `installer/` лежит скрипт Inno Setup.

### Возможности

- **Два режима работы**
  - **Спросить:** получение ответов без предоставления агенту доступа к локальным файлам проекта.
  - **Работа:** запуск агента внутри выбранной рабочей папки.

- **Визуальные ответы:** ИИ-модель возвращает описание сцены в ограниченном векторном формате KROKI. Приложение самостоятельно отрисовывает иллюстрацию. Качество и детализация результата зависят от выбранной ИИ-модели.

- **Работа с файлами и проектом:** агент умеет читать, создавать и изменять файлы, искать информацию по проекту, выполнять команды через `cmd.exe`, запускать тесты, загружать веб-страницы и задавать уточняющие вопросы.

- **Подтверждение действий и откат изменений:** KROKI запрашивает подтверждение перед записью файлов и выполнением команд. Приложение создаёт снимки исходных файлов и позволяет отменить последнюю группу изменений.

- **Режим Auto-accept:** доступен в настройках. При его включении команды и веб-поиск выполняются без отдельного подтверждения.

- **Модуль Vision:** захват экрана, открытие изображений, OCR и передача изображений ИИ-модели.

- **Проверка обновлений:** KROKI проверяет GitHub Releases на наличие новых версий и сообщает, когда обновление становится доступным.

### Системные требования

- Windows 10 версии 1809 (build 17763) или новее.
- 64-разрядная система (x64).
- .NET 10 SDK требуется только для сборки из исходников. Готовый установщик содержит необходимый runtime.
- API-ключ выбранного провайдера, например Gemini или OpenAI-совместимого endpoint. Также поддерживаются локальные серверы, не требующие авторизации.

### Установка

Скачайте последнюю версию установщика из раздела [GitHub Releases](https://github.com/lordofsunshine/kroki/releases).

Запустите установщик `KROKI-Setup`. По умолчанию приложение устанавливается в:

```text
C:\Program Files\KROKI
```

Установщик также создаёт ярлыки в меню «Пуск» и на рабочем столе.

### Сборка из исходников

Установите .NET 10 SDK, клонируйте репозиторий и выполните следующие команды в PowerShell:

```powershell
git clone https://github.com/lordofsunshine/kroki.git
cd kroki

dotnet build Kroki/Kroki.csproj -c Release
dotnet run --project Kroki/Kroki.csproj
```

### Сборка установщика

Для создания установщика используется встроенный PowerShell-скрипт. Требуется [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```powershell
.\installer\build.ps1
```

Скрипт публикует автономную сборку приложения в `publish\` и сохраняет установщик в `installer\out\`.

Для указания версии используйте параметр `-Version`:

```powershell
.\installer\build.ps1 -Version 1.0.1
```

### Первый запуск

1. Выберите ИИ-провайдера, укажите Base URL и название модели, затем введите API-ключ. Ключ сохраняется в Windows Credential Manager.
2. Для работы в режиме «Работа» выберите рабочую папку. Файловые операции агента ограничены этой папкой.
3. Введите запрос в строку ввода и нажмите `Enter` для отправки.

### Горячие клавиши

| Клавиши | Действие |
| --- | --- |
| `Ctrl+Alt+K` | Показать окно и установить курсор в строку ввода |
| `Enter` | Отправить запрос |
| `Shift+Enter` | Перенести текст на новую строку |
| `Esc` | Закрыть текущее окно или отменить действие |
| `F1` | Открыть легенду значков |
| `F2` | Показать подписи элементов интерфейса |

KROKI также поддерживает следующие аргументы командной строки:

| Аргумент | Описание |
| --- | --- |
| `--demo` | Запустить демонстрацию |
| `--tour` | Запустить ознакомительный тур |
| `--legend` | Открыть легенду значков |
| `--vision` | Открыть модуль Vision |

### Расположение данных

KROKI хранит данные приложения в следующих расположениях:

| Путь | Описание |
| --- | --- |
| `%LOCALAPPDATA%\Kroki\settings.json` | Настройки приложения |
| `%LOCALAPPDATA%\Kroki\chats.log` | Журнал чатов |
| `%LOCALAPPDATA%\Kroki\history.json` | История чатов |
| `%LOCALAPPDATA%\Kroki\kroki.log` | Журнал приложения |
| `.kroki` внутри рабочей папки | Снимки файлов для отката изменений |

### Обратная связь и сообщения об ошибках

Разработка KROKI заняла около двух недель. Буду рад отзывам, предложениям и сообщениям об ошибках.

Связаться со мной можно через Telegram, привязанный к моему профилю GitHub.

При сообщении об ошибке желательно указать последовательность действий для её воспроизведения и приложить соответствующую информацию из журналов приложения.

В планах создание отдельного сайта и документации по использованию программы.

### Сторонние материалы

#### Lucide

Набор векторных иконок Lucide используется в локальном исходном файле `Render/Lucide.cs`.

Copyright (c) 2026 Lucide Icons and Contributors.

ISC License

Полный текст лицензии приведён в английском разделе выше.

#### Иконки, происходящие из Feather

Некоторые иконки Lucide происходят из проекта Feather и распространяются на условиях MIT License.

Copyright (c) 2013-present Cole Bemis.

Полный текст лицензии приведён в английском разделе выше.