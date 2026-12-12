# Testing / Тестирование

## Автоматическая визуальная приёмка (Windows CI)

Для отдельного прогона в GitHub Actions запустите workflow `LiveDesk Windows preview` с флагом `obj_basic` на проверяемой ветке. Задание `obj-basic` генерирует фикстуру на Windows и сохраняет HTML, снимки и отчёт в артефакте `obj-basic-replay`. Полный CI запускается на push и PR, а также при ручном запуске без этого флага.

Ручной флаг `obj_boundary` сравнивает две последовательности на одном Windows-раннере с одной фикстурой. Обе проходят начало полного сценария до конца Workshop, затем проверяют три разрешения `obj-basic`. Первая сохраняет процесс Chromium, вторая закрывает и заново запускает Chromium перед OBJ. Отчёты обеих последовательностей сохраняются отдельно в `obj-basic-replay`, даже если одна из них завершилась ошибкой.

Чтобы взять код из проверочного merge-коммита PR, передайте `obj_pr` вместе с `obj_boundary`. Это ручной запуск на merge-ref. Журнал показывает фактический SHA и Git tree. Перед и после `obj-basic` отчёт перечисляет PID, накопленное процессорное время и память процессов Chromium. CPU сравнивайте по разности показаний для совпадающих PID. Ошибка чтения показаний записывается отдельно от результата визуального теста.

Ручной флаг `obj_fresh_full` запускает полный набор через `node tests/render.mjs --fresh-after-workshop`. Chromium перезапускается после Workshop, затем выполняются вся модельная группа и оставшиеся проверки. В отчёте указаны перезапуск и длительность модельной группы и полного сценария. Следующий шаг проверяет отрицательный контроль: загруженный HTML без холста должен завершиться ошибкой на прежнем таймауте готовности. Артефакт `obj-basic-replay` содержит оба отчёта. Для проверки на merge-ref используйте также `obj_pr`.

Для отдельного прогона `obj-basic` на Windows используйте команды из корня репозитория. Если HTML уже извлечён из артефакта исходного CI, укажите его каталог в `LIVEDESK_VISUAL_FIXTURES` и пропустите генерацию.

```powershell
$env:LIVEDESK_VISUAL_FIXTURES = Join-Path $PWD 'TestResults/visual-fixtures'
dotnet run --project tests/LibrarySmoke -c Release
npm install --no-save --no-package-lock playwright
npx playwright install chromium
node tests/render.mjs --obj-basic
```

По умолчанию отчёт и кадры отдельного прогона попадают в `TestResults/visual-obj-basic`. Отчёт содержит версию Chromium и SHA-256 HTML. Сценарий проверяет те же три разрешения, WebGL, видимые пиксели, движение и 10 секунд воспроизведения, что и обычный запуск без аргументов. Для сравнения с полным прогоном используйте тот же HTML, версию Chromium и параметры запуска.

На `b438608` ручной Windows-прогон прошёл, а полный Windows-прогон ветки получил таймаут опроса холста после Workshop. Оба использовали Chromium 159.0.8154.6 и HTML с SHA-256 `110a5d31c3ff126948b6b16fd640213821a9df871069844bc09f09543a2d8ca0`. Этот хеш совпал с хешем Linux-фикстуры после преобразования LF в CRLF. Диагностика полного прогона сразу после таймаута показала готовый документ и холст 640×360. Тест теперь читает размеры холста после навигации через локатор с пределом поиска 15 секунд. Проверки пикселей, движения, WebGL и выдержки сохранены. [Отдельный прогон](https://github.com/Vkobblet/LiveDesk-Engine/actions/runs/47742209339) · [Полный прогон](https://github.com/Vkobblet/LiveDesk-Engine/actions/runs/47742188595)

На первой попытке `fa443fa` навигация того же HTML в Chromium 159.0.8154.6 вернула HTTP 200 за 661 мс. Playwright нашёл видимый холст 640×360, но вызов `locator.evaluate` истёк через 15 секунд. Следующее диагностическое чтение страницы тоже истекло, ошибок запросов или страницы в журнале нет. Проверка пикселей ещё не началась. На `318bcf2` полный прогон прошёл, как и повтор `fa443fa` и отдельный OBJ. Это подтверждает повторяемость симптома в полном сценарии, а причина задержки Chromium пока неизвестна. [Таймаут fa443fa](https://github.com/Vkobblet/LiveDesk-Engine/actions/runs/47771251715/attempts/1) · [Повтор](https://github.com/Vkobblet/LiveDesk-Engine/actions/runs/47771251715/attempts/2) · [Изолированный OBJ](https://github.com/Vkobblet/LiveDesk-Engine/actions/runs/47772094774)

Полный Windows CI устанавливает Playwright Chromium и запускает `tests/render.mjs` после `tests/LibrarySmoke`. В шаге визуальных проверок `LIVEDESK_RESTART_CHROMIUM_AFTER_WORKSHOP=1` включает один перезапуск перед модельной группой. Smoke-тесты экспортируют реальные HTML-документы, созданные импортёрами OBJ, glTF и GLB, в `TestResults/visual-fixtures`. Браузер открывает эти документы, проверяет WebGL 2, ошибки JavaScript/WebGL, наличие нарисованной геометрии и изменение кадров камеры. Также проверяются встроенные сцены редактора и медиатесты PNG/GIF/MP4/HTML при нескольких размерах окна. Скриншоты и `visual-report.txt` сохраняются как CI artifact даже при падении теста.

Эта проверка использует headless Chromium и SwiftShader: она подтверждает декодирование и программный рендеринг, но не реальное ускорение GPU, встраивание окна за значками Explorer, HDR, физические мониторы или поведение WebView2 в пользовательском рабочем столе. Для этого нужна ручная приёмка на Windows 11 25H2 и реальном оборудовании.

## История списка слоёв

На Linux прошли сборка Windows x64 без предупреждений и 188 проверок LibrarySmoke. Пять новых проверок покрывают снимки порядка и выделения, независимость списков, предел истории, сброс повтора после новой операции и очистку при смене проекта.

Для интерактивной проверки добавьте изображение, дублируйте его слой, переставьте и удалите один слой. Пройдите цепочку назад и вперёд кнопками отмены и повтора. Проверьте порядок, выделение и сохранность изображения. После отмены выполните новую операцию со списком и проверьте сброс повтора. Откройте другой ZIP-проект и проверьте, что обе кнопки недоступны. Свойства слоя редактируются отдельно от истории списка.

Для перетаскивания сбросьте слой выше и ниже соседнего элемента и в пустую часть списка после строк. Проверьте, что каждое изменение отменяется за один шаг и возвращает выделение. Самосброс, сброс между соседями в ту же позицию и сброс за пределами списка должны сохранять порядок и возможность повтора предыдущей операции. Отдельно проверьте редактирование текстового поля мышью. На Linux пройдены Windows-targeted сборка и 194 проверки LibrarySmoke, включая шесть новых проверок расчёта индекса, отмены и повтора. Интерактивное перетаскивание WPF ожидает Windows.

## Unity WebGL archives

`tests/LibrarySmoke/WebGlWallpaperSmoke.cs` builds a project ZIP with `project.json`, `index.html`, `Build/*.data`, `Build/*.wasm`, loader/framework JavaScript and a preview. The smoke test confirms project selection, safe extraction, byte-for-byte resource preservation and the WebAssembly CSP permission. `tests/render.mjs` then loads that exact importer output in Chromium, fetches the `.data` and `.wasm` resources, instantiates a valid WebAssembly module, and checks animated WebGL pixels. This synthetic fixture verifies the Unity WebGL loading pipeline; it does not claim that every third-party Unity build or every Wallpaper Engine audio/settings API is fully compatible.

The Linux build verifies compilation, logic and packaging. Behind-icons presentation, DWM latency and hardware acceleration require a real Windows desktop.

1. Run DesktopDiagnostic.exe on Windows 11 Pro x64 25H2 build 26200.7462 and on Windows 10. Close other wallpaper applications via the tray first. Record which Direct3D attachment method visibly changes colors behind clickable icons.
2. Apply the bundled MP4, GIF and HTML examples. In Task Manager restart Windows Explorer and confirm the same wallpaper returns. Check Win+D, Win+M, Alt+Tab, fullscreen and virtual desktops. Run TestFlicker.ps1 for 100 minimize/reveal cycles.
3. Repeat with two displays and mixed DPI. Validate autostart, reboot, upgrade, rollback and uninstall. Record OS build, GPU vendor and driver, and report CPU/RAM/GPU/VRAM under the same test conditions.
4. Test Mei Mei locally and report unsupported original effects. Omit third-party wallpaper files from reports. Verify VSTHEMES with an allowed download and a browser-assisted download.

Приложите экспорт диагностики и журнал из %TEMP% после удаления личных путей. Признак успешной приёмки — анимация за значками на реальном рабочем столе.

## 2026-12-05 Linux checkpoint

.NET SDK 10.0.404: Windows-targeted application build succeeded with zero warnings and errors. `dotnet run --project tests/LibrarySmoke/LibrarySmoke.csproj` passed. LibrarySmoke additionally verifies exact, truncated and oversized manifest streams and rejects a ZIP with a forged manifest size. Browser, visual and real Windows desktop tests were not run in this session.

LibrarySmoke also rejects GLB chunk lengths of 2147483647 and 4294967295. `node tests/scene-runtime.mjs`, `node tests/editor-effects.mjs` and `node tests/playback-bridge.mjs` passed on Linux.

`tests/render.mjs` passed on Linux using Playwright Chromium 151 and SwiftShader, with importer-generated fixtures. The system Chromium initially blocked file URLs; the project-compatible Playwright browser completed the full run. This does not verify Windows desktop integration or hardware acceleration.

LibrarySmoke verifies that an update download cannot delete a pre-existing destination and still cleans up a corrupted installer it created.

LibrarySmoke also checks the OBJ triangulation work limit with a synthetic 6000-corner face and retains the concave polygon regression.

LibrarySmoke verifies that repeated scene audio exports consume the shared resource budget and stop before writing beyond it.

LibrarySmoke verifies that repeated glTF root hierarchies stop at the traversal budget.

A second complete `tests/render.mjs` run passed after the OBJ and scene audio changes with regenerated importer fixtures.

Windows regression pending: cause desktop-window restoration to fail until the retry limit is reached, verify no further automatic repair attempts, verify resuming from memory pause does not bypass the block, then use Apply or Restart and verify recovery resumes. Record the Explorer and WebView2 state and confirm a visible wallpaper frame. This was not executed on Linux.

На отдельном рабочем столе Windows дождитесь паузы по лимиту памяти. Назначьте последовательно два локальных фона и нажмите «Перезапустить движок». Статус должен указывать лимит памяти, а экспорт должен показывать последнее сохранённое назначение. Пока пауза действует, завершите тест PNG, MP4, HTML и GIF. В отдельном прогоне отмените диагностику штатным выходом. Диагностические окна должны закрыться, сохранённые назначения должны остаться прежними. Для проверки Resume на запущенном экземпляре поднимите лимит выше фактического расхода, выберите «Продолжить» в трее и проверьте последнее назначение по видимому фону и журналу. Интерактивный сценарий остаётся открытым.

LibrarySmoke verifies rejection of excessive aggregate OBJ texture bytes and oversized previews with repeated textures.

LibrarySmoke also checks the cumulative MTL read limit using repeated references to a synthetic material library.

LibrarySmoke also rejects excessive MTL references, including references to missing files, while allowing repeated use of one texture within the unique-texture budget.

A complete Playwright visual run passed again after OBJ texture allocation changes using regenerated fixtures.

LibrarySmoke covers overflowing glTF index and vertex accessor offsets, invalid accessor indices and a uint32 index beyond the supported range. Debug and Release Windows-targeted builds passed on Linux.

LibrarySmoke verifies that an oversized OBJ material line is rejected before resolving material paths.

LibrarySmoke checks that ambiguously double-encoded VSTHEMES paths are rejected. Live VSTHEMES requests and its embedded browser were not tested in this session.

LibrarySmoke rejects OBJ previews with 4,097 and 4,098 material groups. Hardware GPU usage has not been measured.

LibrarySmoke checks the standard CRC-32 vector, rejects a ZIP entry with a forged CRC and confirms failed-import cleanup.

LibrarySmoke verifies bounded-copy cleanup on size errors and cancellation after a partial write, and preserves a pre-existing destination. Closing the editor during a successful copy remains untested on Windows.

Windows regression pending: start copying a large editor asset, close the editor before it completes, and verify that the copy is cancelled, the workspace is removed, and reopening the editor works. Reconcile EditorView with PR #21 and #22.

LibrarySmoke checks that two glTF materials sharing an image retain both textured groups. Disk I/O and timing were not benchmarked.

`node tests/fps-scheduling.mjs` simulates display callbacks at 60, 144, 165 and 240 Hz and checks frame limits, a runtime limit change and resumption after a callback gap. These results do not measure physical display refresh, GPU load or power use.

After the frame scheduling change, the full `tests/render.mjs` run passed in headless Chromium with SwiftShader on Linux, including the shared-image glTF fixture. Physical display refresh and the Windows desktop were not tested.

Playwright drives generated scene and glTF renderers with simulated timestamps to check 120 FPS at 144 Hz, and 30 and 15 FPS at 60 Hz. `node tests/scene-runtime.mjs` checks scene audio volume before playback. Real display refresh and Windows audio were not measured.

LibrarySmoke checks scene audio track and reference limits and accounts for invalid audio reads. The JavaScript scene runtime test checks initial mute, volume bounds and paused-start/resume behavior.

The published `beta-1-alpha-4` ZIP was downloaded on 2026-12-05. SHA-256 was `63b8d45903fa77f0b3f1c186306ce8b4e34f0da529750e78c4d79afec9738653`, matching GitHub release metadata and PR #40. `unzip -t` passed. Windows installation and desktop acceptance were not run.

NuGet audit restore with `NuGetAuditMode=all` and NU1903/NU1904 as errors passed for win-x64 on 2026-12-05 with no warnings reported.

A focused Playwright test on the regenerated scene confirmed that the audio element has no autoplay, remains paused and starts once at volume zero after resume. This does not replace Windows audio acceptance.

LibrarySmoke checks standalone and ZIP WebP imports. Focused Playwright checks verified visible synthetic lossless and lossy WebP through the wallpaper player and an editor image layer. Animated WebP, WPF thumbnails and WebView2 on Windows remain untested on the target desktop.

The separately published Alpha 4 DesktopDiagnostic.exe was downloaded and its SHA-256 `47d3b8b659dcffc830e6282e3d2bf6e0ee95d289094dd19b9a315005519c6dca` matched GitHub release metadata. The executable was not run on Windows.

The full Playwright visual suite passed with the static WebP player and editor fixtures. Windows file-picker, WebView2 and WPF thumbnail behavior remain pending.

LibrarySmoke checks standalone and ZIP BMP imports. Focused Playwright checks showed a visible synthetic 24-bit BMP through the wallpaper player and an editor image layer; other BMP variants were not separately tested. Windows file-picker, WPF and WebView2 acceptance is pending.

LibrarySmoke also verifies that unlabelled BMP and WebP thumbnails are not selected as VSTHEMES downloads. Real VSTHEMES pages were not tested in this session.

The full Playwright visual suite passed with static BMP and WebP player/editor fixtures, FPS scheduling and paused scene audio. No real Windows desktop or hardware GPU was involved.

A focused Playwright check in secure Chromium context verified changing frames, pause, resume and pagehide for synthetic animated WebP and GIF via ImageDecoder. WebView2 on Windows, animated editor layers, files over 32 MiB and fallback pause behavior remain untested.

## 2026-12-06 · восстановление рендерера

Linux: LibrarySmoke проверяет повторное обнаружение одного экземпляра, блокировку после трёх разных отказов и сброс бюджета; Windows-targeted Release сборка прошла без ошибок и предупреждений. Windows desktop и настоящий отказ WebView2 не проверены. На Windows нужно вызвать три отказа после готовности разных экземпляров, проверить прекращение перезапусков, уведомление, отсутствие сброса расписанием и ручное восстановление. Дополнительно проверить обычный перезапуск Explorer и мультимониторный сценарий.

## 2026-12-06 · общие текстуры OBJ

Linux: Release-сборка и LibrarySmoke прошли. Полный `tests/render.mjs` в Chromium со SwiftShader прошёл, включая три размера окна для синтетической OBJ с двумя группами одной текстуры и группой без текстуры; тест проверяет видимые пиксели, отсутствие ошибок WebGL, два созданных объекта текстур и один перенос изображения. Физический GPU и Windows WebView2 не проверялись. Первоначальный запуск Chromium в ограниченной песочнице завершился ошибкой sandbox; повторный запуск с разрешением прошёл.

## 2026-12-06 · PNG в импортируемых сценах

Linux: LibrarySmoke проверяет оценку бюджета по размеру PNG-холста, исчерпание совокупного бюджета, большие значения без переполнения, обрезанный IHDR и отказ до записи PNG, вложенного в TEX. Windows-targeted Release сборка прошла без ошибок и предупреждений. Визуальные и Windows-проверки в этом цикле не запускались. Оценка не ограничивает память всех кадров APNG или внутренние буферы декодера.

## 2026-12-06 · GIF в импортируемых сценах

Linux: LibrarySmoke проверяет бюджет логического холста GIF, исчерпание бюджета, нулевые и чрезмерные размеры, обрезанный заголовок, отклонение большого и сохранение корректного GIF внутри TEX. Windows-targeted Release сборка прошла без ошибок и предупреждений. Браузерная и Windows-приёмка не выполнялись; кадры GIF и память анимации остаются вне этого ограничения.

## 2026-12-06 · кадры GIF в сценах

Linux: LibrarySmoke проверяет двухкадровую GIF-структуру, оценку полного холста на кадр, выход рамки за пределы, обрезанные блоки, предел 1024 кадров и оценочный предел 256 МиБ. Windows-targeted Release сборка прошла без ошибок и предупреждений. Тест не проверяет декодирование LZW; браузерная и Windows-приёмка в этом цикле не выполнялись.

## 2026-12-06 · ошибка фоновой операции

LibrarySmoke на Linux проверяет завершение ожидания и однократную очистку после исключения активной операции. Windows-targeted Release сборка прошла без предупреждений. Интеграционные сценарии WPF и рабочего стола Windows не запускались.

## 2026-12-06 · демонстрационная сборка

Linux: self-contained publish win-x64, LibrarySmoke, четыре JavaScript-набора, полный Playwright Chromium/SwiftShader и аудит NuGet прошли. ZIP проверен на целостность. Физический рабочий стол Windows, видеокарты, установщик и реальные метрики производительности не проверялись.

## 2026-12-06 · повтор Windows CI

Windows Actions run 47643862360 attempt 2 на SHA 83149b9 прошёл, включая оба Workshop viewport. Runs 47647100857 и 47647093614 на SHA 294a401 прошли с диагностикой таймаута. Реальный рабочий стол и GPU не проверялись. Исходный таймаут не воспроизведён, причина неизвестна.

## 2026-12-06 · JPEG в сценах

LibrarySmoke на Linux проверил ограничения и учёт baseline и progressive JPEG, повреждённые размеры и имеющийся JPEG. Windows-targeted Release сборка прошла. Windows WebView2 не проверялся.

## 2026-12-06 · WebP в сценах

LibrarySmoke на Linux прошёл на настоящих lossy, lossless и анимированных WebP. Проверены усечённый контейнер, слишком большой холст, выход кадра за его границу и оценка полного холста на кадр. Windows-targeted Release сборка прошла. Интерактивный Windows не проверялся.

## 2026-12-06 · APNG в сценах

LibrarySmoke проверяет бюджет двухкадрового APNG, чрезмерное количество кадров, кадр вне холста и усечённый контейнер. Ограничение относится к ресурсам сцен и оценивает размер холстов, без учёта внутренних буферов декодера.

## 2026-12-06 · прямой импорт изображений

LibrarySmoke подтверждает сохранение корректных BMP и WebP, отказ при чрезмерных размерах и несовпадении формата с расширением и отсутствие записей и папок отклонённого импорта. Windows-targeted Release сборка на Linux прошла. Интерактивный Windows не проверялся.

## Windows preview с идентификацией

На вкладке Actions соответствующего коммита найдите `LiveDeskEngine-preview` с онлайн-загрузчиком и `LiveDeskEngine-preview-offline` с вложенным Runtime. Для автономной приёмки заранее скачайте второй артефакт. Сверьте SHA-256 вложенного ZIP по файлу контрольной суммы, SHA-256 распакованного `Setup.exe` по полю `installerSha256` и поля `gitSha`, `runUrl`, `installerKind` в `BUILD-INFO.json`. Для автономного пакета ожидается `offline-runtime`. После запуска сверьте строку «Сборка LiveDesk Engine» в экспорте диагностики с `gitSha`.

### Два сценария автономной приёмки

В артефакте preview запустите из PowerShell `.\DesktopDiagnostic.exe --webview2-registration` до и после установки. Команда возвращает JSON с общим `status` и отдельными полями `machine` и `user`. `Alive` означает, что в реестре есть версия Evergreen Runtime, `Absent` означает отсутствие регистрации, а `Unknown` сообщает об ошибке чтения или некорректном значении. Для проверки вложенного Runtime исходный общий статус должен быть `Absent`. Запуск LiveDesk Engine и видимый фон проверяйте отдельно.

Для ручной сверки используйте команды ниже. Они читают те же записи в 32-битном представлении реестра, что и `Setup.exe`. Выполняйте команды из учётной записи, из которой запускаете установщик. [Документация Microsoft](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution?tabs=dotnetcsharp#detect-if-a-webview2-runtime-is-already-installed)

```powershell
reg.exe query 'HKLM\Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}' /v pv /reg:32
reg.exe query 'HKCU\Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}' /v pv /reg:32
```

| Среда | Действия и критерий |
| --- | --- |
| Стандартная Windows 11 25H2 x64 с установленным WebView2 | Зафиксируйте исходную версию, отключите сеть и проверьте отсутствие доступа в Интернет. Запустите автономный `Setup.exe`, затем LiveDesk Engine и выполните проверку обоев ниже. Запишите версию Runtime после установки. Этот сценарий проверяет установку и работу приложения с уже доступным Runtime. |
| Одноразовая Windows x64, например Windows 10 версии 2004 или новее, с подтверждённым отсутствием WebView2 в обеих областях | Отключите сеть и проверьте отсутствие доступа в Интернет до запуска автономного `Setup.exe`. После установки подтвердите появление версии Runtime, запустите LiveDesk Engine и выполните проверку обоев ниже, сохраняя сеть отключённой. Если исходное отсутствие Runtime подтвердить нельзя, отметьте проверку вложенного Runtime как невыполненную. |

Используйте одноразовую машину или снимок для сценария без Runtime. Оставьте WebView2 на компьютере владельца в исходном состоянии.

### Проверка обоев без сети

1. На основном мониторе откройте «Диагностика → Проверить PNG, MP4, HTML и GIF» и освободите рабочий стол от перекрывающих окон. Сохраните `Logs/desktop-test.txt` из каталога данных и результат каждого формата. Тест проверяет пиксели основного монитора.
2. На втором мониторе выберите его явно и примените через обычную кнопку назначения сначала локальный PNG из «Мои обои», затем встроенную сцену Orbital Drift. Для каждого запишите выбранный монитор, сохранённое назначение, этап WebView2 и видимость обоев за значками. Предпросмотр фиксируйте отдельно. Если второго монитора нет, отметьте этот шаг как невыполненный.
3. Проверьте восстановление после перезапуска Explorer и штатный выход из LiveDesk Engine. Запишите, восстановился ли видимый фон на выбранных мониторах и завершился ли процесс приложения.

Для каждого сценария сохраните `winver` (редакцию, версию и номер сборки), версии Runtime до и после, способ отключения сети и результат проверки доступа, точный `gitSha`, ссылку Actions, SHA-256 ZIP и установщика, список мониторов и результат каждого шага. Приложите экспорт диагностики, предварительно убрав личные пути. Интерактивная приёмка на Windows 11 25H2 и Windows 10 остаётся открытой.

Linux, `f4e5f65`. Сборка Release для Windows x64 прошла с 0 предупреждений и ошибок. LibrarySmoke прошёл 180 проверок, включая сохранение общего назначения при отказе, ручное переключение режима и назначение по расписанию на отключённый экран. Playback bridge, FPS, editor effects и scene runtime прошли. Интерактивное отключение дисплея на Windows 11 25H2 и Windows 10 остаётся открытым.

Windows CI для `320c9eb` в первых попытках [push](https://github.com/Vkobblet/LiveDesk-Engine/actions/runs/47697896890/attempts/1) и [PR](https://github.com/Vkobblet/LiveDesk-Engine/actions/runs/47697903417) прошёл проверки PNG, встроенных сцен и Workshop. Затем `obj-basic` 640×360 получил таймаут ожидания холста без ошибок страницы. Локальная фикстура совпала побайтно с ранее проверенной, локальный Chromium отрисовал OBJ при всех трёх разрешениях. Доступ к архиву неудачного Windows прогона через CLI вернул HTTP 403.

Коммит `2534a93` записывает хеш фикстуры, версию Chromium, время навигации, состояние холста и ошибки загрузки при таймауте. Диагностический путь проверен на синтетическом HTML без холста в Chromium 159.0.8154.6. Тест завершился отказом через прежние 15 секунд и записал отчёт.

Повтор запуска `320c9eb` и оба запуска `5262e35` прошли визуальные тесты и упаковку. В следующем preview проверка упаковки сверяет ProductVersion приложения с версией и SHA сборки. На Linux Windows-targeted Release прошёл без ошибок и предупреждений, LibrarySmoke прошёл 180 проверок. ProductVersion DLL содержит SHA текущего checkout. Для ручной приёмки экспортируйте отчёт приложения и сопоставьте его строку «Сборка LiveDesk Engine» с манифестом. Отдельно проверьте назначение, этап WebView2 и наличие пикселей на рабочем столе.

На Linux сборка Windows x64 прошла с 0 предупреждений и ошибок, LibrarySmoke прошёл 183 проверки. Новые проверки покрывают отсутствующие файлы журнала, чтение двух поколений при открытом дескрипторе записи и сохранение остального отчёта при ошибке чтения. Интерактивный экспорт на Windows 11 25H2 и Windows 10 остаётся открытым.

После добавления журнала предпросмотра на Linux прошли сборка Windows x64 без предупреждений, 183 проверки LibrarySmoke и тест моста воспроизведения. На Windows нужно открыть предпросмотр PNG и Orbital Drift, назначить те же обои и сопоставить этапы по ID в экспортированном журнале. Визуальная проверка Chromium не проверяет WPF-предпросмотр.

### Проверка устаревших назначений и диагностики

Проверять отдельно на Windows 11 25H2, более ранней Windows 11 и Windows 10.
1. Во время загрузки обоев A применить B к тому же монитору. В журнале сверить ID и экран, убедиться, что устаревшая ошибка A не расходует попытки B и что за значками виден B.
2. Во время ожидания WebView2 снять назначение либо перезапустить движок. Снятые обои не должны появиться после старого ответа. При перезапуске Explorer или изменении разрешения убедиться, что прежние окна не используются как подтверждение новых.
3. Встроенный тест ждёт проверки привязки окна перед чтением пикселей. Снять журнал после теста; первая часть отчёта рабочего стола описывает состояние **до** сброса повторных попыток, строки форматов относятся к временному тесту.
4. Экспорт журнала содержит отдельные результаты регистрации WebView2 для компьютера и пользователя. Сопоставить с `reg.exe query` из раздела автономной приёмки. Не считать наличие регистрации подтверждением запуска или видимых обоев.

В тесте рабочего стола во время ожидания и во время замера смените основной монитор или разрешение. Текущий запуск должен остановиться с объяснением, уже записанные результаты должны остаться в новом журнале, непроверенные форматы не считаются пройденными. Запустите тест ещё раз с неизменной конфигурацией. Отдельно отмените его выходом из приложения и проверьте, что при следующем запуске экспорт содержит новое сообщение об отмене, а не только предыдущий отчёт. На холодном запуске WebView2 оба этапа по-прежнему ограничены 20 и 32 секундами; общий срок ожидания диагностического теста покрывает оба этапа плюс 3 секунды для опроса.

При проверке A → B начните с медленного открытия A и готовой среды WebView2: новая загрузка B должна начаться до завершения или таймаута A. Отдельно повторите со снятием назначения. После поздней ошибки A проверьте, что виден B либо восстановлен обычный фон после снятия, а бюджет попыток нового назначения не расходуется. Холодный запуск может ждать ту же незавершённую инициализацию среды. Управляемые задачи в LibrarySmoke проверяют отмену ожидания; закрытие окна Explorer и контроллера проверяйте на реальной Windows.
