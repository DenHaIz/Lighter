<p align="center"><img src="docs/logo.png" width="96" alt="Lighter"></p>

<h1 align="center">Lighter</h1>

<p align="center">Decide what starts together with Windows.<br><b><a href="../../releases/latest">Download</a></b> · Windows 10 and 11 · free · nothing to install<br><a href="#по-русски">По-русски</a></p>

<p align="center"><img src="docs/list-en.png" width="860" alt="The list of programs that start with Windows, each with a switch"></p>

Many programs start by themselves when you turn the PC on, and it takes longer to get going. Lighter shows all of them in one list. Turn off the ones you do not need: the program stays on the PC and opens as usual, it just no longer starts on its own. Changed your mind? Flip the switch back.

**How to start**

1. [Download](../../releases/latest) `Lighter.exe` and open it.
2. Windows asks for permission: choose Yes. If it shows a blue "Windows protected your PC" window, choose *More info → Run anyway*: Lighter has no paid certificate.
3. Click the switch next to a program.

**What it helps with**

- **Slow startup.** The Impact column shows which programs slow it down most, as measured by Windows.
- **Unknown programs.** Double-click an entry to see who made the program and where it is. Files without a digital signature are marked with an amber dot.
- **Something new appeared.** Lighter points out entries that were not there last time.
- **Deleted by mistake.** A copy is kept: open Backups and double-click it to put the entry back.
- **A PC shared by several people.** You see what starts for each of them.

Lighter sends nothing to the internet by itself. Parts of Windows are hidden from the list, so it is hard to turn off something important by accident.

<p align="center"><img src="docs/details-en.png" width="640" alt="Details of one program: who made it, its impact on startup, where it is"></p>

<details>
<summary>For specialists</summary>

- Sources: Run/RunOnce and policies, Startup folders, Microsoft Store (MSIX) apps, Task Scheduler, services, Winlogon, IFEO, Active Setup, BootExecute, AppInit_DLLs, for every user profile of the PC
- Switches work the way Task Manager's do, so both show the same state
- Signature, version, SHA-256, VirusTotal lookup by hash; report in CSV or HTML; delayed start for services
- Running processes: list and end
- Also runs on Windows Server 2016 and later
- Build: run `build.cmd`, no SDK needed. Developer notes (in Russian): [HANDOFF.md](HANDOFF.md)

</details>

---

<h1 align="center" id="по-русски">Lighter по-русски</h1>

<p align="center">Решайте сами, что запускается вместе с Windows.<br><b><a href="../../releases/latest">Скачать</a></b> · Windows 10 и 11 · бесплатно · без установки</p>

<p align="center"><img src="docs/list-ru.png" width="860" alt="Список программ, которые запускаются вместе с Windows, у каждой выключатель"></p>

Многие программы сами запускаются при включении компьютера, и он дольше приходит в готовность. Lighter показывает их все в одном списке. Отключите лишние: программа останется на компьютере и будет открываться как обычно, просто перестанет запускаться сама. Передумали — щёлкните выключатель ещё раз.

**Как начать**

1. [Скачайте](../../releases/latest) `Lighter.exe` и откройте.
2. Windows спросит разрешение: нажмите «Да». Если появится синее окно «Система Windows защитила ваш компьютер», нажмите «Подробнее» → «Выполнить в любом случае»: у Lighter нет платного сертификата.
3. Щёлкните выключатель рядом с программой.

**Чем поможет**

- **Компьютер долго включается.** Столбец «Влияние» показывает, какие программы тормозят запуск сильнее всего, по замерам самой Windows.
- **Незнакомая программа.** Двойной щелчок покажет, кто её сделал и где она лежит. Файлы без цифровой подписи отмечены жёлтой точкой.
- **Появилось что-то новое.** Lighter подскажет, каких записей не было в прошлый раз.
- **Удалили по ошибке.** Копия сохраняется: откройте «Копии» и щёлкните по ней дважды, запись вернётся.
- **За компьютером работают несколько человек.** Видно, что запускается у каждого.

Сам Lighter ничего не отправляет в интернет. Части Windows в списке скрыты, поэтому случайно отключить важное трудно.

<p align="center"><img src="docs/details-ru.png" width="640" alt="Подробности о программе: кто сделал, как влияет на запуск, где лежит"></p>

<details>
<summary>Для специалистов</summary>

- Источники: Run/RunOnce и политики, папки «Автозагрузка», приложения Microsoft Store (MSIX), планировщик, службы, Winlogon, IFEO, Active Setup, BootExecute, AppInit_DLLs, у всех пользователей компьютера
- Выключатели работают так же, как в Диспетчере задач: оба показывают одно и то же
- Подпись, версия, SHA-256, проверка на VirusTotal по хешу; отчёт в CSV или HTML; отложенный запуск служб
- Запущенные процессы: список и завершение
- Работает и на Windows Server 2016 и новее
- Сборка: запустите `build.cmd`, SDK не нужен. Заметки для разработчиков: [HANDOFF.md](HANDOFF.md)

</details>

---

[MIT License](LICENSE)
