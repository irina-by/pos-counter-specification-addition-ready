# TABLE-GRID-LINES v1 — заметки разработчика

## Версия

- Сборка: `4.2.0-table-grid-lines`
- DLL 2016–2024: `dll 2016/PosCounter.Net.dll` (`net46`)
- DLL 2025+: `dll 2026/PosCounter.Net.dll` (`net8.0-windows`)
- План: `.cursor/plans/etalon_verify_v1.md`
- Сборка (подробно): **`docs/BUILD.md`**
- Инженер: `docs/INSTRUCTION_ENGINEER.md`

## Сборка

| AutoCAD | Скрипт | Framework |
|---------|--------|-----------|
| 2016–2024 | `build\build-ac2016.cmd` | `net46` |
| 2025+ | `build\build-ac2026.cmd` | `net8.0-windows` |

Пути к установленному AutoCAD: `build\AutoCAD.props` (из `build\AutoCAD.props.template`), импорт через `Directory.Build.props`.

**net46 (AutoCAD 2016):** NuGet `System.ValueTuple` — кортежи в `CellIndex.cs` и ключи `Dictionary (r,c)` в `TableGrid.cs`; без пакета VS выдаёт CS8179/CS8137.

## Команды AutoCAD


| Команда                    | Назначение                                                          |
| -------------------------- | ------------------------------------------------------------------- |
| `NETLOAD`                  | Загрузка DLL → **палитра открывается сама** (`Commands.Initialize`) |
| `POSC`                     | Единственная команда для пользователя — показать палитру            |
| `POSC2_RUN_INTERNAL`       | Служебная: подсчёт (палитра «ЗАПУСТИТЬ»)                            |
| `POSC2_SPEC_INTERNAL`      | Служебная: pick spec + qty + имена                                  |
| `POSC2_HIGHLIGHT_INTERNAL` | Служебная: подсветка handles                                        |


Служебные: `CommandFlags.NoHistory | NoActionRecording | Session`.

## Сценарий в палитре

1. **ЗАПУСТИТЬ** — `PosCounterEngine` (LOCK).
2. **Выбрать спецификацию** — N рамок, `SpecGridSession.Scopes`, writeback **Кол.** из видимых qty.
3. **Экспорт** (низ палитры) — `ExportService`, не CellText таблицы.

## Логи

Диагностика отключена. В CMD: `[INFO]` при pick таблиц, `[POSC]` при отсутствии qty. Статус — `PosCounterControl.SetStatus`.

## Ключевые классы

- `Commands.cs` — `Initialize` → auto `ShowPalette`; POSC + POSC2_*
- `PaletteHost.cs` — `RequestRun`, `RequestSelectSpec`, `TryBuildQtyByKeyForWriteback`
- `SpecGrid/TableGrid.cs` — сетка, merge имён
- `SpecGrid/SpecGridService.cs` — pick, `WriteQtyScope`, стиль qty per scope
- `SpecGrid/CellIndex.cs` — ячейка eps=2
- `Engine/PosCounterEngine.cs` — **не менять** без ТЗ

## Ограничения

- `PosCounterEngine` — PALETTE-COUNT-LOCK.
- DWG: только колонка «Кол.».
- Имена в палитру — с фильтром слоя.

## Ручная проверка

- NETLOAD → палитра без ввода POSC
- ЗАПУСТИТЬ → строки в таблице
- Выбрать спецификацию → NameFromSpec + «Кол.» в DWG
- Стиль «Кол.» как основной текст таблицы, сноски на месте
- POSC повторно открывает палитру

