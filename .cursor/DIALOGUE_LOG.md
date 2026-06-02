# Диалог и история правок

> [2026-05-28] Задача: подробная техническая документация в `docs/DEVELOPER.md`.
> Правка: классы/методы, §6 — распознавание `NameFromSpec`, условия слоёв, merge, `ApplyMarkNamesToPalette`.
> Результат: ДОКУМЕНТАЦИЯ — справочник для разработчика без изменения кода.

> [2026-05-28] Задача: настройка и инструкция сборки для AutoCAD 2016 (net46).
> Правка: `build\build-ac2016.cmd`, `dll 2016\`, `docs\BUILD.md`, обновлены README, DEVELOPER, template props.
> Результат: ДОКУМЕНТАЦИЯ — сборка: props → build-ac2016.cmd → dll 2016\PosCounter.Net.dll.

> [2026-05-28] Задача: VS — ошибка AutoCADSdkDir is not set, props в PosCounter.Net\build.
> Правка: `Directory.Build.props` + импорт в `.csproj` для `PosCounter.Net\build\AutoCAD.props`; уточнён текст ошибки и `docs\BUILD.md`.
> Результат: props в папке проекта теперь подхватывается; рекомендуется также `build\` в корне репозитория.

> [2026-05-28] Задача: props в `Pos_counter addition\build\`, ошибка остаётся.
> Правка: в `.csproj` импорт `..\build\AutoCAD.props`; подсказка по поиску AcMgd.dll; props читается — часто вторая ошибка «AcMgd.dll not found».
> Результат: СБОРКА — пользователю: перезагрузить проект в VS, найти реальный путь к AcMgd через PowerShell.

> [2026-05-28] Задача: ошибки сборки net46 в VS — CS8179/CS8137 (кортежи в `CellIndex.cs`), MSB4011 (двойной импорт `AutoCAD.props`).
> Правка: NuGet `System.ValueTuple` для net46; убран дублирующий `<Import>` из `PosCounter.Net.csproj`; в `CellIndex.cs`/`MTextPlainText.cs` — API совместимые с .NET 4.6 (`IndexOf` вместо `Contains(..., StringComparison)`, `Replace` без StringComparison).
> Результат: на машине без AC 2016 сборка доходит до проверки AcMgd (кортежи не падают); на ПК пользователя — нужна проверка в VS после Restore.
