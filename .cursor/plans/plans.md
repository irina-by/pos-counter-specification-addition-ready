# План (факт): POS COUNTER + спецификация по сетке LINE

**Дата:** 2026-05-28  
**Версия:** 4.2.0 (`PosCounter.Net.dll`, палитра «POS COUNTER v4.2.0»)  
**Платформа:** AutoCAD 2026, `net8.0-windows`  
**Развёртывание:** `dll 2026\PosCounter.Net.dll` → **NETLOAD** (палитра открывается **сама**)  
**Инструкция инженеру:** `docs/INSTRUCTION_ENGINEER.md`  
**Разработчик:** `docs/DEVELOPER.md`

Документ описывает **как программа работает сейчас** и **где это в коде**.

---

## 1. Запуск (для инженера)

| Шаг | Действие | Код |
|-----|----------|-----|
| 1 | **NETLOAD** → выбрать `dll 2026\PosCounter.Net.dll` | загрузка сборки |
| 2 | Палитра открывается **автоматически** | `Commands.Initialize` → `Idle` → `PaletteHost.ShowPalette()` |
| 3 | Работа **только кнопками** в палитре | — |
| *(опц.)* | Закрыли палитру — снова **`POSC`** | `[CommandMethod("POSC")]` `Commands.PosCounterCommand` |

**В командной строке инженер вводит только:** `NETLOAD` (и при необходимости `POSC`).  
Служебные команды `POSC2_*_INTERNAL` вызываются **из палитры** через `SendStringToExecute`, вручную не нужны (`CommandFlags.NoHistory`).

---

## 2. Команды AutoCAD (факт)

| Команда | Видимость | Кто вызывает | Метод |
|---------|-----------|--------------|--------|
| **`POSC`** | **Единственная для инженера** | NETLOAD (авто) / пользователь | `Commands.PosCounterCommand` → `PaletteHost.ShowPalette()` |
| `POSC2_RUN_INTERNAL` | Служебная | Палитра «ЗАПУСТИТЬ» | `Commands.PosCounterRunInternal` → `PosCounterEngine.CountWithInfo` |
| `POSC2_SPEC_INTERNAL` | Служебная | Палитра «Выбрать спецификацию» | `Commands.PosCounterSpecInternal` → `SpecGridService.RunSelectSpecification` |
| `POSC2_HIGHLIGHT_INTERNAL` | Служебная | Палитра «Показать на чертеже» | `Commands.PosCounterHighlightInternal` → implied selection |

Удалено (не в коде): `POSC2_EXPORT_SPEC_INTERNAL`, `ETALON_VERIFY`, экспорт спецификации CSV/XLSX.

---

## 3. Два модуля программы

| Модуль | Источник | Результат | Меняет DWG? |
|--------|----------|-----------|-------------|
| **A. Подсчёт выносок** | TEXT/MTEXT/атрибуты блоков | Палитра: Марка, Количество, Слой | **Нет** |
| **B. Спецификация** | LINE-сетка + текст в рамке pick | Палитра: Наименование; DWG: **только «Кол.»** | **Только «Кол.»** |

Связь: **`Key`** (число марки).  
**`PosCounterEngine`** — **не менять** без отдельного ТЗ (PALETTE-COUNT-LOCK).

---

## 4. Состав кода

| Файл | Роль |
|------|------|
| `Commands.cs` | `IExtensionApplication`, **POSC**, служебные `POSC2_*`, подсветка transient (AC2016) |
| `PaletteHost.cs` | Палитра WPF, `RequestRun` / `RequestSelectSpec` / `RequestHighlightByHandles` |
| `UI/PosCounterControl.xaml(.cs)` | Кнопки, фильтры, DataGrid, статус, Ctrl+C |
| `Engine/PosCounterEngine.cs` | Подсчёт выносок |
| `SpecGrid/TableGrid.cs` | `TableGridBuilder`, `ScopeGridResult`, сетка, имена, марки |
| `SpecGrid/SpecGridService.cs` | Pick таблиц, запись «Кол.» |
| `SpecGrid/CellIndex.cs` | Ячейка (row,col), один текст на ячейку |
| `SpecGrid/MTextPlainText.cs` | Марка, очистка MText, `%%D`→° |
| `SpecGrid/SpecGridSession.cs` | `Scopes` после pick |
| `SpecGrid/SpecGridLog.cs` | Подсказки в CMD; диагностика отключена |
| `Services/ExportService.cs` | Excel/CSV из строк палитры (низ палитры) |
| `Models/PosRow.cs` | Строка: `Key`, `Count`, `NameFromSpec`, `Layer`, handles |

Сборка: `dotnet build -c Release -f net8.0-windows PosCounter.Net\PosCounter.Net.csproj` → копия в `dll 2026\`.

---

## 5. Поток вызовов (схема)

```mermaid
flowchart TB
  NETLOAD[NETLOAD DLL]
  INIT[Commands.Initialize]
  PAL[PaletteHost.ShowPalette]
  NETLOAD --> INIT --> PAL

  subgraph ui [Палитра WPF]
    RUN_BTN[ЗАПУСТИТЬ]
    SPEC_BTN[Выбрать спецификацию]
    HI_BTN[Показать на чертеже]
    EXP[Экспорт всех/видимых/выделенных]
  end

  subgraph cmd [Служебные команды]
    RUN_C[POSC2_RUN_INTERNAL]
    SPEC_C[POSC2_SPEC_INTERNAL]
    HI_C[POSC2_HIGHLIGHT_INTERNAL]
  end

  subgraph logic [Логика]
    ENG[PosCounterEngine]
    GRID[TableGridBuilder]
    QTY[WriteQtyInTransaction]
  end

  PAL --> ui
  RUN_BTN --> RUN_C --> ENG
  SPEC_BTN --> SPEC_C --> GRID --> QTY
  HI_BTN --> HI_C
  EXP --> ExportService
```

---

## 6. Модуль A — подсчёт (код)

| Шаг | Код |
|-----|-----|
| Клик **ЗАПУСТИТЬ** | `PosCounterControl.BtnRun_OnClick` → `PaletteHost.RequestRun(countAllInModel)` |
| Снимок PickFirst | `RequestRun`: `SelectImplied()` **до** `SendStringToExecute` |
| Команда | `_.POSC2_RUN_INTERNAL` |
| Подсчёт | `PosCounterEngine.CountWithInfo` — если есть selection в документе, **только он** |
| В UI | `Idle` → `ApplyRunResult` → `_rowsAll`, фильтры, сортировка Key↑ Layer↑ |

**Не обрабатывается:** MLEADER как отдельный тип.

---

## 7. Модуль B — спецификация (код)

### 7.1 Старт

```
BtnSelectSpec_OnClick
  → TryBuildQtyByKeyForWriteback()   // видимые строки, иначе снимок _lastCountRows
  → RequestSelectSpec()
  → POSC2_SPEC_INTERNAL
  → SpecGridService.RunSelectSpecification
  → BuildCombinedMarkNames()
  → ApplySpecResult → ApplyMarkNamesToPalette
```

### 7.2 Pick таблиц (`SpecGridService.TryPickAllSpecificationTables`)

- Сообщения в **запросе рамки**: «Выделите рамкой… Enter без выделения».
- После каждой рамки: `[INFO] Выбрана таблица N` (`SpecGridLog.WriteCommandLine`).
- Завершение: **Enter без объектов** → `SpecGridSession.SetScopes`.

### 7.3 Сетка (`TableGridBuilder.Build`)

| Этап | Метод / поле |
|------|----------------|
| LINE → оси | `GridXs`, `GridYs` |
| Текст в ячейки | `AssignCells`, `CellIndex.TryGetCellIndex` (eps=2) |
| Шапка | `DetectHeader` → `ColMark`, `ColName`, `ColQty` |
| Начало данных | `FindFirstDataRowAfterHeaderBoundary`, `ComputeRowDataStart`, `RejectBadPass2RowDataStart` |
| Слои | `PrimaryNameLayer`, `ExtraNameLayers`, `ExcludedAnnotationLayers` |
| Марки | `BindKeys`, `KeyToRowMark`, `KeyToRowTopSub`, `KeyToMarkBlockEnd` |
| Имена | `FillMarkNamesFromMergeGroups` → `ResolveNameFromMergeGroup` → `MarkNamePairs` |

### 7.4 Запись «Кол.» (`SpecGridService`)

| Параметр | Факт |
|----------|------|
| Источник числа | `qtyByKey` из **видимых** строк палитры (`TryBuildQtyByKeyForWriteback`) |
| Строка/колонка | `KeyToRowTopSub[key]`, `ColQty` |
| Высота | **250** (`QtyTextHeight`) |
| Стиль | `ResolveQtyTableTextAppearanceForScope` — образцы из **ColName/ColMark** (`PrimaryNameLayer`), не сноски в «Кол.» |
| Примечание в ячейке | Не удаляется; `FindQtyTextInCell` + `IsLikelyQtyCellText` |
| Per scope | Таблица 1 и таблица 2 — **разный** цвет/линия |
| Нет qty в палитре | `[POSC] Количество не найдено в палитре для марок: …` |

После commit — `Regen`.

### 7.5 Имена в палитре

`ApplyMarkNamesToPalette`: `NameFromSpec` только если **слой строки** проходит фильтр «Слой».

---

## 8. Палитра UI (факт)

### 8.1 Верх

| Элемент | Код |
|---------|-----|
| ЗАПУСТИТЬ | `BtnRun` |
| Выбрать спецификацию | `BtnSelectSpec` |
| Все объекты в модели | `ChkAllInModel` |

**Нет:** «Экспорт спецификации».

### 8.2 Низ

| Элемент | Код |
|---------|-----|
| Показать на чертеже | `BtnShowOnDrawing` → handles → `POSC2_HIGHLIGHT_INTERNAL` |
| Экспорт всех/выделенных/видимых | `ExportService` (строки подсчёта, не CellText таблицы) |

### 8.3 Кнопки не блокируются

`IsEnabled = false` для основных кнопок **нигде не ставится**.

---

## 9. Логи и сообщения

| Канал | Статус |
|-------|--------|
| `SpecGridLog.Info/Debug/RowDataDiag/...` | **Отключены** |
| `WriteCommandLine` | `[INFO]` выбор таблиц, `[POSC]` нет qty |
| `SetStatus` в палитре | `[OK]`, `[ERROR]`, подсказки |
| Файлы `spec-grid.log`, `qty-writeback.log` | **Не создаются** |

---

## 10. Ограничения

- Не пишем в DWG: «Марка», «Наименование».
- Не меняем `PosCounterEngine` без ТЗ.
- Нет `ETALON_VERIFY`, нет экспорта CellText в CSV.
- Git commit/push — только по просьбе пользователя.

---

## 11. Ручная проверка

1. **NETLOAD** → палитра **сама** открылась.
2. **ЗАПУСТИТЬ** → марки/количества в таблице.
3. **Выбрать спецификацию** → 1+ рамок, Enter в конце → наименования, «Кол.» на чертеже.
4. Фильтр **Слой** → пересчёт видимых имён и qty для writeback.
5. **Экспорт видимых** (низ) — файл из палитры.
6. В CMD **нет** `[ROW-DATA]`; есть только `[INFO]` / `[POSC]` при spec.

### Типовые марки (имена)

| Марка | Ожидание |
|-------|----------|
| 4 | Две строки имени, без хвоста марки 5 |
| 5 | Все строки блока с верхней строки |
| 51–57 | «Труба…», не пусто |
| «Кол.» со сноской | Цифра как у наименования, сноска на месте |

---

## 12. Карта методов (якоря)

| Задача | Файл :: метод |
|--------|----------------|
| Авто-палитра после NETLOAD | `Commands.Initialize` / `AutoOpenPaletteAfterNetLoad` |
| Открыть палитру | `PaletteHost.ShowPalette` |
| Подсчёт | `PosCounterEngine.CountWithInfo` |
| Pick таблиц | `SpecGridService.TryPickAllSpecificationTables` |
| Сетка | `TableGridBuilder.Build` |
| Имя позиции | `TableGridBuilder.ResolveNameFromMergeGroup` |
| Qty в DWG | `SpecGridService.WriteQtyScope`, `UpsertQtyText` |
| Стиль qty | `ResolveQtyTableTextAppearanceForScope` |
| Qty из палитры | `PaletteHost.TryBuildQtyByKeyForWriteback` |
| Экспорт Excel | `ExportService.ExportRows*` |

---

## Приложение A) История (не возвращать без ТЗ)

| Убрано | Причина |
|--------|---------|
| Экспорт спецификации CSV/XLSX | По ТЗ пользователя |
| ETALON_VERIFY | Удалён 2026-05-29 |
| Merge-up / DataRowScanStart / FindQtyTextInMarkBlock | Ломали распознавание |
| Диагностика `[ROW-DATA]` в CMD | Отключена — только подсказки инженеру |

---

*При расхождении плана и кода — сначала обновить этот файл, затем код после «готов» пользователя.*
