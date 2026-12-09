# История изменений

## Unreleased

- Release the obsolete startup wait after Apply, Clear or Restart without cancelling shared WebView2 initialization.

- Stop pixel diagnostics if the primary monitor changes, and replace stale reports with the current interrupted result.
- Allow the desktop test to wait for both WebView2 startup stages without relaxing either stage's limit.

- Ignore obsolete startup results and errors when newer wallpaper work supersedes them.
- Wait for verified Explorer attachment before sampling the desktop during diagnostics.
- Include separate read-only machine and user WebView2 registration results in diagnostic exports.

- Preserve active wallpapers if the selected display disconnects before a manual assignment, and report the unavailable display.

- Validate standalone and archived image dimensions and animation budgets before adding wallpapers to the library.

- Account for APNG frame dimensions and estimated animation memory in scene imports.

- Bound WebP canvas dimensions and animation resource usage in scene imports.

- Bound JPEG scene image dimensions and estimated decoded canvas usage.

- Validate GIF scene frame bounds and block structure, and limit frame count and estimated animation memory.

- Bound GIF logical canvas dimensions and estimate its resource budget in scene imports, including GIF embedded in TEX.

- Bound PNG canvas dimensions and account estimated decoded canvas size for scene images, including PNG embedded in TEX textures.

- Reuse identical OBJ textures across material groups in the WebGL preview.

- Bound automatic recovery after repeated failures of initialized renderer instances; scheduled wallpaper changes do not clear the failure budget.

- Add experimental WebP and static BMP import and playback, including editor image layers. Animated WebP uses ImageDecoder for controlled pause when available and within the size limit. Expose glTF and GLB in the file picker, and avoid selecting unlabelled BMP/WebP previews as VSTHEMES downloads.

- Add 144, 165 and 240 FPS limits, correct built-in scene scheduling for non-divisible display refresh rates, and apply limits to imported Canvas and WebGL render loops.
- Honor initial volume and pause before imported scene audio starts, prevent native autoplay from bypassing them, and bound scene audio references and tracks.

- Bound preliminary archive project manifest reads by the declared entry size.
- Reject malformed GLB chunk lengths without integer overflow.
- Preserve existing destinations and remove partial files after failed or cancelled bounded copies and update downloads.
- Cancel active editor asset copies when the editor closes and clean up its workspace.
- Bound OBJ triangulation work, material groups and texture memory during import.
- Account exported scene audio against the decoded resource budget.
- Limit scene-node traversal, validate accessor offsets and indices, and reuse image files during glTF import.
- Respect the recovery retry limit when checking desktop windows.
- Reject ambiguously encoded VSTHEMES paths before requesting them.

## Beta 1 – Alpha 3 (выпущена)

- Добавлена первая автоматическая браузерная визуальная приёмка PNG/GIF/MP4/HTML и WebGL-сцен; расширение проверок импорта glTF/GLB и OBJ находится в работе для Alpha 4.

- OBJ: заменена простая триангуляция веером на ear clipping для вогнутых полигонов; вырожденные и неподдерживаемые самопересекающиеся грани отклоняются с понятной ошибкой.
- Добавлены smoke-тесты, проверяющие, что вогнутая грань не порождает вырожденные треугольники.
- OBJ: добавлены отдельные `map_Kd` для нескольких MTL-материалов и раздельные WebGL draw-группы с независимыми текстурами.
- Добавлен начальный импорт glTF 2.0 (`.gltf`) и GLB: статическая треугольная геометрия, float-позиции/нормали/UV, индексы, baseColorFactor и baseColorTexture. Трансформации узлов иерархии поддерживаются; skinning и анимация пока не поддерживаются.
- Добавлены smoke-тесты glTF и GLB, проверяющие геометрию и применение node scale.
- glTF: добавлена обработка активной сцены, иерархии узлов, matrix/TRS-трансформаций и normal matrix для нормалей.


## Beta 1 – Alpha 2 (предварительная сборка)

- OBJ: добавлены UV-координаты и экспериментальная поддержка одной встроенной MTL-карты `map_Kd` (PNG/JPEG/WebP).
- ZIP-архивы с OBJ-моделями теперь могут содержать соседние MTL-файлы и текстуры; опасные пути и ссылки по-прежнему отклоняются.
- Добавлены smoke-тесты для текстур, UV, небезопасных путей и ZIP-проектов OBJ/MTL.
- Ограничены размер текстур и итогового HTML-предпросмотра.

## Исправления применения обоев и визуальной приёмки

- Исправлено бесконечное состояние «Проверяю вывод обоев на экран»: после успешной синхронизации интерфейс показывает завершённое состояние движка, при ошибке — конкретную причину.
- Автоматические повторы не бесконечны: до трёх попыток с увеличивающейся задержкой; после этого движок останавливает цикл и ждёт ручного повторного применения или перезапуска.
- Повторные проверки окна Explorer больше не сбрасывают задержку между попытками. Диагностика показывает число попыток и состояние блокировки.
- Визуальный тест частиц больше не пытается читать пиксели из cross-origin-tainted canvas; вместо этого он проверяет реальные вызовы рисования и увеличение числа кадров в течение 10-секундного прогона.

## В разработке — Unity WebGL и веб-проекты

- ZIP-проекты Wallpaper Engine типа `web` распознаются по `project.json`, объявленной HTML-точке входа и паре ресурсов `.data`/`.wasm`.
- Разрешено извлечение Unity `.data` только для подтверждённого WebGL-проекта; сопутствующие loader/framework JS и WASM сохраняются рядом с HTML.
- CSP-политика разрешает компиляцию WebAssembly (`wasm-unsafe-eval`), сохраняя ограничения на источники ресурсов.
- Добавлены smoke- и Chromium-визуальные проверки извлечения .data/.wasm, запуска WASM и отрисовки анимированного WebGL-кадра. Это проверяет загрузочный путь на синтетической сборке, а не полную совместимость оригинального аудио/настроек API Wallpaper Engine.

## В разработке — совместимость сцен Wallpaper Engine

- Добавлена первая эмуляция распространённых систем частиц из `scene.pkg`: дождь, туман, листья, молнии, птицы, всплески и световые лучи.
- Добавлены часы сцены с настройками формата времени, экспорт встроенного TTF-шрифта и локальные звуковые дорожки.
- Известные эффекты покачивания листвы, прозрачности, размытия, облаков и движения камеры распознаются; часть из них воспроизводится приближённо, а не через оригинальные HLSL-проходы.
- Исправлено чтение сжатых TEXB0004-текстур с отрицательным форматом, используемых в новых пакетах Wallpaper Engine.
- Добавлены проверки синтетической анимированной сцены и BC-текстуры TEXB0004.
- Добавлено извлечение встроенных PNG-спрайт-листов птиц и применение grayscale opacity masks к слоям сцены.

## В разработке — 3D OBJ

- Добавлен экспериментальный импорт отдельных OBJ-моделей в интерактивные WebGL 2-обои. Поддерживаются вершины, нормали, отрицательные индексы OBJ, триангуляция полигонов, центрирование, масштабирование, вращение мышью и освещение.
- Добавлены UV-координаты `vt`, ссылки `v/vt/vn` и отрицательные индексы UV.
- Добавлена встроенная в HTML текстура `map_Kd` из соседнего MTL: PNG, JPEG и WebP. Поддерживается несколько независимых диффузных карт для MTL-материалов; normal/specular maps, FBX и скелетная анимация OBJ пока не поддерживаются.
- Для MTL и текстур введены ограничения размера, запрет путей за пределами каталога модели и reparse-point ссылок.
- Добавлены проверки UV, embedded-текстур, ZIP-проектов с OBJ/MTL и отклонения небезопасных путей.

## 1.5.0-beta.1

- Редактор расширен до 50 типов слоёв, включая 45 визуальных эффектов. Добавлены 36 анимированных эффектов, дублирование слоёв и проверки соответствия списка эффектов и их отрисовки.
- Импорт Wallpaper Engine `scene.pkg` и `scene.json` сохраняет базовые 2D-слои и ресурсы. Оригинальные скрипты, 3D, таймлайн, часть шейдеров и систем частиц остаются ограничениями совместимости.
- Windows x64 CI проверяет аудит NuGet, тесты библиотеки и медиамоста, синтаксис JavaScript, реестр эффектов и создание установочного пакета.

## 1.5.0-alpha.1

- Проверка живого HWND восстанавливает позицию при неизменной структуре Explorer. Смена структуры запускает повторный выбор безопасной привязки.
- Добавлены публичные инструкции, матрица приёмки, лицензия и сборка для предварительного тестирования.


## 1.4.1-preview.1

- При перекрытии рабочего стола контроллер WebView2 остаётся видимым. Пауза видео, CSS-анимаций и requestAnimationFrame сохраняет последний кадр. Для небольших GIF при наличии ImageDecoder плеер удерживает текущий декодированный кадр. Для остальных GIF доступен штатный показ браузера.
- Смена активного окна и сворачивание запускают проверку покрытия через WinEvent. Блокировка, сон и выключенный дисплей по-прежнему допускают глубокую паузу WebView2. Пауза по аккумулятору, правилам приложений и полноэкранному режиму сохранена.
- Повторный TaskbarCreated с тем же PID Explorer сам по себе не пересоздаёт окно рендеринга. Программа восстанавливает рендерер при смене PID, исчезновении нативного окна или сбое процесса WebView2.
- Учитываются скрытые DWM-окна и неполное перекрытие растянутых обоев на нескольких мониторах.
- Добавлены регрессионные проверки покрытия и паузы и интерактивный сценарий для 100 циклов на Windows. Устранение мерцания, поведение DWM и задержка до первого нового кадра требуют приёмки на Windows 11 25H2.
