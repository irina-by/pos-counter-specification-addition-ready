using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace PosCounter.Net.SpecGrid
{
    internal sealed class GridLineSeg
    {
        public double Y;
        public double X1;
        public double X2;
        public string Layer;
        public bool IsHorizontal;
    }

    internal sealed class TextSample
    {
        public int Row;
        public int Col;
        public string Layer;
        public string Plain;
        public double X;
        public double Y;
        public string Raw;
        /// <summary>§19.6: true для MText, false для DBText.</summary>
        public bool IsMText;
    }

    internal sealed class ScopeGridResult
    {
        public int ScopeIndex;
        public bool Valid;
        public string GridLayer;
        public List<double> GridXs = new List<double>();
        public List<double> GridYs = new List<double>();
        public int ColMark = -1;
        public int ColName = -1;
        public int ColQty = -1;
        public int RowDataStart;
        public int RowDataEnd;
        public string[,] CellText;
        public Dictionary<int, string> MarkNamePairs = new Dictionary<int, string>();
        public Dictionary<int, int> KeyToRowMark = new Dictionary<int, int>();
        public Dictionary<int, int> KeyToRowTopSub = new Dictionary<int, int>();
        /// <summary>Нижняя граница блока объединённой марки (exclusive), по следующей цифре в ColMark.</summary>
        public Dictionary<int, int> KeyToMarkBlockEnd = new Dictionary<int, int>();
        /// <summary>Слои штатного содержимого таблицы (§1.6.1 TableContentLayers).</summary>
        public HashSet<string> AllowedTableTextLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Слои пометок специалистов — не в CellText (§1.6.1).</summary>
        public HashSet<string> ExcludedAnnotationLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Доминирующий слой колонки NAME per scope (§1.6.2).</summary>
        public string PrimaryNameLayer;

        /// <summary>Доп. слои NAME с текстом наименования (§17.9.4).</summary>
        public HashSet<string> ExtraNameLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public List<GridLineSeg> HorizontalLines = new List<GridLineSeg>();
        public List<GridLineSeg> VerticalLines = new List<GridLineSeg>();
        public Extents3d? PickBounds;
        public int LineCount;
        public int TextCount;
        public ObjectId OwnerBlockId = ObjectId.Null;
        public List<ObjectId> PickedObjectIds = new List<ObjectId>();
        public List<TextSample> AllTexts = new List<TextSample>();
    }

    internal static class TableGridBuilder
    {
        public const double EpsLine = 1.0;
        public const double EpsAxis = 1.5;
        public const double MinGridLineLen = 5000.0;
        public const int MaxLines = 20000;
        public const int MaxTexts = 20000;
        public const int MaxCells = 5000;

        public static ScopeGridResult Build(
            int scopeIndex,
            IReadOnlyList<ObjectId> objectIds,
            Transaction tr,
            string sharedGridLayer,
            SpecGridLog log)
        {
            var result = new ScopeGridResult { ScopeIndex = scopeIndex };
            if (objectIds == null || objectIds.Count == 0)
            {
                log.Warn($"TABLE-GRID: scope={scopeIndex} empty pick");
                return result;
            }

            var horiz = new List<GridLineSeg>();
            var vert = new List<GridLineSeg>();
            var texts = new List<TextSample>();
            Extents3d? bounds = null;
            var lineCount = 0;

            foreach (var id in objectIds)
            {
                if (id.IsNull || !id.IsValid)
                {
                    continue;
                }

                Entity ent;
                try
                {
                    ent = tr.GetObject(id, OpenMode.ForRead, false) as Entity;
                }
                catch
                {
                    continue;
                }

                if (ent == null)
                {
                    continue;
                }

                try
                {
                    var ex = ent.GeometricExtents;
                    bounds = bounds.HasValue ? Union(bounds.Value, ex) : ex;
                }
                catch
                {
                    // ignore
                }

                if (ent is Line line)
                {
                    lineCount++;
                    if (lineCount > MaxLines)
                    {
                        log.Warn($"TABLE-GRID: scope={scopeIndex} lines>{MaxLines} → fallback");
                        return result;
                    }

                    AddLine(line, horiz, vert);
                    continue;
                }

                if (ent is DBText db)
                {
                    if (texts.Count >= MaxTexts)
                    {
                        log.Warn($"TABLE-GRID: scope={scopeIndex} texts>{MaxTexts} → fallback");
                        return result;
                    }

                    texts.Add(CreateTextSample(db, db.TextString, GetDbTextPoint(db)));
                    continue;
                }

                if (ent is MText mt)
                {
                    if (texts.Count >= MaxTexts)
                    {
                        log.Warn($"TABLE-GRID: scope={scopeIndex} texts>{MaxTexts} → fallback");
                        return result;
                    }

                    texts.Add(CreateTextSampleFromMText(mt, scopeIndex, log));
                }
            }

            _mtextAssignLogCount = 0;
            result.PickBounds = bounds;
            result.LineCount = lineCount;
            result.TextCount = texts.Count;
            result.HorizontalLines = horiz;
            result.VerticalLines = vert;
            result.AllTexts = texts;
            result.PickedObjectIds = objectIds.Where(id => !id.IsNull && id.IsValid).Distinct().ToList();
            try
            {
                if (objectIds.Count > 0)
                {
                    var first = tr.GetObject(objectIds[0], OpenMode.ForRead, false) as Entity;
                    if (first != null && !first.OwnerId.IsNull)
                    {
                        result.OwnerBlockId = first.OwnerId;
                    }
                }
            }
            catch
            {
                // ignore
            }

            var gridLayer = sharedGridLayer;
            if (string.IsNullOrWhiteSpace(gridLayer))
            {
                gridLayer = AutoDetectGridLayer(horiz, vert, log, scopeIndex);
            }

            result.GridLayer = gridLayer;

            var filteredH = FilterLines(horiz, gridLayer);
            var filteredV = FilterLines(vert, gridLayer);
            var xs = ClusterAxis(filteredV.Where(l => !l.IsHorizontal).Select(l => l.X1), true);
            var ys = ClusterAxis(filteredH.Where(l => l.IsHorizontal).Select(l => l.Y), false);
            result.GridXs = xs;
            result.GridYs = ys;

            log.Info($"TABLE-GRID: scope={scopeIndex} lines(h/v)={filteredH.Count}/{filteredV.Count} layer={gridLayer ?? "*"}");
            if (xs.Count > 0)
            {
                log.Debug($"TABLE-GRID: scope={scopeIndex} Xs: {string.Join(", ", xs.Select(v => v.ToString("F2", CultureInfo.InvariantCulture)))}");
            }

            if (ys.Count > 0)
            {
                log.Debug($"TABLE-GRID: scope={scopeIndex} Ys: {string.Join(", ", ys.Select(v => v.ToString("F2", CultureInfo.InvariantCulture)))}");
            }

            result.Valid = xs.Count >= 4 && ys.Count >= 4;
            if (!result.Valid)
            {
                log.Warn($"TABLE-GRID: scope={scopeIndex} invalid grid (Xs={xs.Count}, Ys={ys.Count}) → fallback");
                return result;
            }

            var rows = ys.Count - 1;
            var cols = xs.Count - 1;
            if (rows * cols > MaxCells)
            {
                log.Warn($"TABLE-GRID: scope={scopeIndex} cells>{MaxCells} → fallback");
                result.Valid = false;
                return result;
            }

            result.RowDataEnd = rows - 1;
            var xsArr = xs.ToArray();
            var ysArr = ys.ToArray();
            AssignCells(texts, xsArr, ysArr, scopeIndex, log);
            // Pass 1: all layers → header + layer statistics.
            result.CellText = BuildCellMatrix(texts, rows, cols, result, log, filterTableLayers: false);
            DetectHeader(result, log);
            ComputeRowDataStart(result, null, log);
            SplitNameColumnRows(texts, ysArr, result, log);
            BuildPrimaryNameLayer(texts, result, log);
            BuildTableContentLayers(texts, result, log);
            // Pass 2: PrimaryNameLayer for ColName; TableContentLayers for MARK/QTY.
            result.CellText = BuildCellMatrix(texts, rows, cols, result, log, filterTableLayers: true);
            ComputeRowDataStart(result, filteredH, log);
            BindKeys(result, filteredH, log);
            AlignRowDataStartToFirstMark(result, log);
            FillMarkNamesFromMergeGroups(result, log);
            log.Grid($"scope={scopeIndex} lines={lineCount} h={filteredH.Count} v={filteredV.Count} layer=\"{gridLayer}\" Xs={xs.Count} Ys={ys.Count} valid=YES");
            return result;
        }

        private static string[,] BuildCellMatrix(
            List<TextSample> texts,
            int rows,
            int cols,
            ScopeGridResult result,
            SpecGridLog log,
            bool filterTableLayers)
        {
            var cells = new string[rows, cols];
            var buckets = new Dictionary<(int r, int c), List<TextSample>>();
            foreach (var t in texts)
            {
                if (t.Row < 0 || t.Col < 0 || t.Row >= rows || t.Col >= cols)
                {
                    continue;
                }

                if (filterTableLayers && !PassesCellLayerFilter(t, result))
                {
                    continue;
                }

                var key = (t.Row, t.Col);
                if (!buckets.TryGetValue(key, out var list))
                {
                    list = new List<TextSample>();
                    buckets[key] = list;
                }

                list.Add(t);
            }

            foreach (var kv in buckets)
            {
                cells[kv.Key.r, kv.Key.c] = CellIndex.GetCellText(kv.Value, log, result.ScopeIndex, kv.Key.r, kv.Key.c);
            }

            return cells;
        }

        private static bool PassesTableTextLayer(TextSample t, ScopeGridResult result)
        {
            if (result.AllowedTableTextLayers.Count == 0)
            {
                return true;
            }

            return result.AllowedTableTextLayers.Contains(t.Layer ?? string.Empty);
        }

        private static bool PassesCellLayerFilter(TextSample t, ScopeGridResult result)
        {
            if (result.ColName >= 0 && t.Col == result.ColName)
            {
                var layer = t.Layer ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(result.PrimaryNameLayer)
                    && string.Equals(layer, result.PrimaryNameLayer, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (result.ExtraNameLayers.Count > 0 && result.ExtraNameLayers.Contains(layer))
                {
                    return true;
                }

                if (!string.IsNullOrWhiteSpace(result.PrimaryNameLayer))
                {
                    return false;
                }
            }

            return PassesTableTextLayer(t, result);
        }

        private static void BuildPrimaryNameLayer(List<TextSample> texts, ScopeGridResult result, SpecGridLog log)
        {
            result.PrimaryNameLayer = null;
            if (result.ColName < 0)
            {
                return;
            }

            var layerCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in texts)
            {
                if (t.Row < result.RowDataStart || t.Col != result.ColName || string.IsNullOrWhiteSpace(t.Plain))
                {
                    continue;
                }

                var layer = t.Layer ?? string.Empty;
                if (!layerCounts.ContainsKey(layer))
                {
                    layerCounts[layer] = 0;
                }

                layerCounts[layer]++;
            }

            if (layerCounts.Count == 0)
            {
                return;
            }

            var ordered = layerCounts.OrderByDescending(kv => kv.Value).ToList();
            result.PrimaryNameLayer = ordered[0].Key;

            var total = ordered.Sum(x => x.Value);
            foreach (var kv in ordered.Skip(1))
            {
                var allowExtra = false;
                if (total > 0 && (double)kv.Value / total >= 0.05)
                {
                    allowExtra = texts.Any(t =>
                        t.Row >= result.RowDataStart
                        && t.Col == result.ColName
                        && string.Equals(t.Layer ?? string.Empty, kv.Key, StringComparison.OrdinalIgnoreCase)
                        && MTextPlainText.NameScore(t.Plain ?? string.Empty) >= 3);
                }

                if (allowExtra)
                {
                    result.ExtraNameLayers.Add(kv.Key);
                    log.Info($"[NAME-LAYER-EXTRA] scope={result.ScopeIndex} layer=\"{kv.Key}\" count={kv.Value} reason=continuation");
                }
                else if (!result.ExcludedAnnotationLayers.Contains(kv.Key))
                {
                    result.ExcludedAnnotationLayers.Add(kv.Key);
                }
            }

            var top = string.Join(", ", ordered.Take(5).Select(x => $"{x.Key}:{x.Value}"));
            log.Info($"[PRIMARY-NAME-LAYER] scope={result.ScopeIndex} layer=\"{result.PrimaryNameLayer}\" count={ordered[0].Value} top=\"{top}\" extra=\"{string.Join(",", result.ExtraNameLayers)}\"");
        }

        private static void BuildTableContentLayers(List<TextSample> texts, ScopeGridResult result, SpecGridLog log)
        {
            result.AllowedTableTextLayers.Clear();
            result.ExcludedAnnotationLayers.Clear();

            var layerCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var allLayersInCells = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var t in texts)
            {
                if (t.Row < 0 || string.IsNullOrWhiteSpace(t.Plain))
                {
                    continue;
                }

                var layer = t.Layer ?? string.Empty;
                allLayersInCells.Add(layer);

                if (t.Row < result.RowDataStart)
                {
                    result.AllowedTableTextLayers.Add(layer);
                    continue;
                }

                if (!IsSpecDataColumn(t.Col, result))
                {
                    continue;
                }

                if (!layerCounts.ContainsKey(layer))
                {
                    layerCounts[layer] = 0;
                }

                layerCounts[layer]++;
            }

            var total = layerCounts.Values.Sum();
            if (total > 0)
            {
                var covered = 0;
                foreach (var kv in layerCounts.OrderByDescending(x => x.Value).Take(5))
                {
                    result.AllowedTableTextLayers.Add(kv.Key);
                    covered += kv.Value;
                    if (covered >= total * 0.9)
                    {
                        break;
                    }
                }
            }

            foreach (var layer in allLayersInCells)
            {
                if (!result.AllowedTableTextLayers.Contains(layer))
                {
                    result.ExcludedAnnotationLayers.Add(layer);
                }
            }

            var top = layerCounts.OrderByDescending(kv => kv.Value).Take(5).ToList();
            var topStr = string.Join(", ", top.Select(x => $"{x.Key}:{x.Value}"));
            var dropped = texts.Count(t => t.Row >= 0
                && !string.IsNullOrWhiteSpace(t.Plain)
                && !PassesTableTextLayer(t, result));
            var content = string.Join(",", result.AllowedTableTextLayers);
            var excluded = string.Join(",", result.ExcludedAnnotationLayers);
            log.Info($"[TXT-LAYER] scope={result.ScopeIndex} content=\"{content}\" excluded=\"{excluded}\" top=\"{topStr}\" dropped={dropped}");
        }

        private static bool IsSpecDataColumn(int col, ScopeGridResult result)
        {
            if (col < 0)
            {
                return false;
            }

            return col == result.ColMark || col == result.ColName || col == result.ColQty;
        }

        private static void DetectHeader(ScopeGridResult result, SpecGridLog log)
        {
            var cols = result.GridXs.Count - 1;
            var bestMark = -1;
            var bestName = -1;
            var bestQty = -1;
            var markScore = -1;
            var nameScore = -1;
            var qtyScore = -1;

            for (var c = 0; c < cols; c++)
            {
                var header = string.Empty;
                for (var r = 0; r <= 1 && r < result.CellText.GetLength(0); r++)
                {
                    var cell = result.CellText[r, c] ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(cell))
                    {
                        header = (header + " " + cell).Trim();
                    }
                }

                header = MTextPlainText.SanitizeRawContents(header).ToLowerInvariant();
                var ms = ScoreHeader(header, "марка", "поз", "mark");
                var ns = ScoreHeader(header, "наимен", "name");
                var qs = ScoreHeader(header, "кол", "qty", "quantity");
                if (ms > markScore)
                {
                    markScore = ms;
                    bestMark = c;
                }

                if (ns > nameScore)
                {
                    nameScore = ns;
                    bestName = c;
                }

                if (qs > qtyScore)
                {
                    qtyScore = qs;
                    bestQty = c;
                }
            }

            result.ColMark = bestMark;
            result.ColName = bestName;
            result.ColQty = bestQty;
            log.Info($"TABLE-GRID: scope={result.ScopeIndex} header cols: MARK={bestMark} NAME={bestName} QTY={bestQty}");
            if (bestName >= 0 && bestName + 1 < result.GridXs.Count)
            {
                log.Info($"TABLE-GRID: scope={result.ScopeIndex} NAME X=[{result.GridXs[bestName]:F2}, {result.GridXs[bestName + 1]:F2}] QTY X=[{(bestQty >= 0 ? result.GridXs[bestQty].ToString("F2", CultureInfo.InvariantCulture) : "?")}, {(bestQty >= 0 && bestQty + 1 < result.GridXs.Count ? result.GridXs[bestQty + 1].ToString("F2", CultureInfo.InvariantCulture) : "?")}]");
            }
        }

        /// <summary>
        /// Первая строка данных: первая цифра марки в ColMark **после** границы шапки (LINE под строками 0–1).
        /// Не жёсткая строка 2 — ищем по сетке и по марке.
        /// </summary>
        private static void ComputeRowDataStart(ScopeGridResult result, List<GridLineSeg> horiz, SpecGridLog log)
        {
            var rows = result.CellText?.GetLength(0) ?? 0;
            var passLabel = horiz != null && horiz.Count > 0 ? "pass2(filtered CellText+lines)" : "pass1(raw CellText)";
            var rowDataStartBefore = result.RowDataStart;

            if (result.ColMark < 0 || rows == 0)
            {
                result.RowDataStart = 0;
                log?.RowDataDiag($"[ROW-DATA] scope={result.ScopeIndex} {passLabel}: ColMark<0 or no rows → RowDataStart=0");
                return;
            }

            var isPass2 = horiz != null && horiz.Count > 0;
            var searchFrom = FindFirstDataRowAfterHeaderBoundary(result, horiz);
            log?.RowDataDiag(
                $"[ROW-DATA] scope={result.ScopeIndex} {passLabel}: searchFrom={searchFrom} horiz={(horiz == null ? "null" : horiz.Count.ToString(CultureInfo.InvariantCulture))} RowDataStart_before={rowDataStartBefore}");
            LogMarkRowsAfterHeader(result, searchFrom, rows, passLabel, log);

            for (var r = searchFrom; r < rows; r++)
            {
                var mark = result.CellText[r, result.ColMark] ?? string.Empty;
                if (MTextPlainText.TryParseMarkKey(mark, out var key))
                {
                    result.RowDataStart = r;
                    log?.RowDataDiag(
                        $"[ROW-DATA] scope={result.ScopeIndex} {passLabel}: HIT CellText row={r} key={key} → RowDataStart={r}");
                    RejectBadPass2RowDataStart(result, rowDataStartBefore, isPass2, searchFrom, passLabel, log);
                    LogRowDataStartChange(result, rowDataStartBefore, passLabel, log);
                    return;
                }
            }

            log?.RowDataDiag($"[ROW-DATA] scope={result.ScopeIndex} {passLabel}: CellText — нет TryParseMarkKey с row>={searchFrom}, смотрим AllTexts…");

            var textRow = FindFirstMarkRowFromAllTexts(result, searchFrom);
            if (textRow >= 0)
            {
                result.RowDataStart = textRow;
                LogAllTextsMarkOnRow(result, textRow, passLabel, log);
                log?.RowDataDiag(
                    $"[ROW-DATA] scope={result.ScopeIndex} {passLabel}: HIT AllTexts row={textRow} → RowDataStart={textRow}");
                RejectBadPass2RowDataStart(result, rowDataStartBefore, isPass2, searchFrom, passLabel, log);
                LogRowDataStartChange(result, rowDataStartBefore, passLabel, log);
                return;
            }

            log?.RowDataDiag($"[ROW-DATA] scope={result.ScopeIndex} {passLabel}: AllTexts — нет марки, пробуем любой непустой ColMark…");

            for (var r = searchFrom; r < rows; r++)
            {
                var mark = (result.CellText[r, result.ColMark] ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(mark) || IsHeaderLabelInMarkCell(mark))
                {
                    continue;
                }

                result.RowDataStart = r;
                log?.RowDataDiag(
                    $"[ROW-DATA] scope={result.ScopeIndex} {passLabel}: HIT non-header text row={r} mark={DescribeMarkCellForLog(mark)} → RowDataStart={r}");
                RejectBadPass2RowDataStart(result, rowDataStartBefore, isPass2, searchFrom, passLabel, log);
                LogRowDataStartChange(result, rowDataStartBefore, passLabel, log);
                return;
            }

            result.RowDataStart = Math.Min(searchFrom, rows - 1);
            log?.RowDataDiag(
                $"[ROW-DATA] scope={result.ScopeIndex} {passLabel}: FALLBACK RowDataStart={result.RowDataStart} (searchFrom={searchFrom}, марка не найдена)");
            RejectBadPass2RowDataStart(result, rowDataStartBefore, isPass2, searchFrom, passLabel, log);
            LogRowDataStartChange(result, rowDataStartBefore, passLabel, log);
        }

        /// <summary>Pass2 не должен уводить RowDataStart в середину таблицы из-за внутренней LINE (searchFrom=9 и т.п.).</summary>
        private static void RejectBadPass2RowDataStart(
            ScopeGridResult result,
            int rowDataStartBefore,
            bool isPass2,
            int searchFrom,
            string passLabel,
            SpecGridLog log)
        {
            if (!isPass2 || rowDataStartBefore <= 0)
            {
                return;
            }

            if (result.RowDataStart <= rowDataStartBefore + 1)
            {
                return;
            }

            var firstMark = FindFirstMarkRowFromAllTexts(result, Math.Min(rowDataStartBefore, searchFrom));
            if (firstMark >= 0 && firstMark < result.RowDataStart)
            {
                log?.RowDataDiag(
                    $"[ROW-DATA] scope={result.ScopeIndex} {passLabel}: ОТКАТ RowDataStart {result.RowDataStart} → {rowDataStartBefore} (ошибочный searchFrom={searchFrom}, первая марка row={firstMark})");
                result.RowDataStart = rowDataStartBefore;
            }
        }

        private static void LogRowDataStartChange(ScopeGridResult result, int before, string passLabel, SpecGridLog log)
        {
            // Диагностика [ROW-DATA] отключена.
        }

        private static void LogMarkRowsAfterHeader(ScopeGridResult result, int searchFrom, int rows, string passLabel, SpecGridLog log)
        {
            // Диагностика [ROW-DATA] отключена.
        }

        private static void LogAllTextsMarkOnRow(ScopeGridResult result, int row, string passLabel, SpecGridLog log)
        {
            // Диагностика [ROW-DATA] отключена.
        }

        private static string DescribeMarkCellForLog(string mark)
        {
            if (string.IsNullOrWhiteSpace(mark))
            {
                return "(empty)";
            }

            if (MTextPlainText.TryParseMarkKey(mark, out var key))
            {
                return $"key={key} len={mark.Length} «{TrimForLog(mark, 36)}»";
            }

            if (IsHeaderLabelInMarkCell(mark))
            {
                return $"header len={mark.Length} «{TrimForLog(mark, 36)}»";
            }

            return $"text len={mark.Length} «{TrimForLog(mark, 36)}» no-key";
        }

        private static string DescribeShortCell(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return "(empty)";
            }

            return $"len={text.Length} «{TrimForLog(text.Trim(), 28)}»";
        }

        private static string TrimForLog(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            var t = text.Replace("\r", " ").Replace("\n", " ");
            return t.Length <= maxLen ? t : t.Substring(0, maxLen) + "…";
        }

        private static string DescribeAllTextsMarkOnRow(ScopeGridResult result, int row)
        {
            if (result.ColMark < 0 || result.GridXs.Count < result.ColMark + 2)
            {
                return "n/a";
            }

            var xL = result.GridXs[result.ColMark];
            var xR = result.GridXs[result.ColMark + 1];
            const double eps = 2.0;
            var parts = new List<string>();
            foreach (var t in result.AllTexts)
            {
                if (t.Row != row)
                {
                    continue;
                }

                var inMarkCol = t.Col == result.ColMark
                    || (t.X >= xL - eps && t.X <= xR + eps);
                if (!inMarkCol || string.IsNullOrWhiteSpace(t.Plain))
                {
                    continue;
                }

                var layer = t.Layer ?? "?";
                var keyPart = MTextPlainText.TryParseMarkKey(t.Plain, out var k)
                    ? $"key={k}"
                    : "no-key";
                parts.Add($"{keyPart} layer={layer} «{TrimForLog(t.Plain, 24)}»");
            }

            return parts.Count == 0 ? "(none)" : string.Join("; ", parts);
        }

        /// <summary>
        /// Строка, с которой начинается поиск данных: сразу под первой H-линией шапки в ColMark
        /// (типично: строки 0–1 — подписи, LINE, с r=2 — позиции). Без привязки к номеру марки.
        /// </summary>
        private static int FindFirstDataRowAfterHeaderBoundary(ScopeGridResult result, List<GridLineSeg> horiz)
        {
            var rows = result.CellText?.GetLength(0) ?? 0;
            if (rows <= 0)
            {
                return 0;
            }

            var searchFrom = Math.Min(2, rows - 1);
            if (result.ColMark < 0 || result.GridXs.Count <= result.ColMark + 1 || result.GridYs.Count < 3)
            {
                return searchFrom;
            }

            if (horiz == null || horiz.Count == 0)
            {
                return searchFrom;
            }

            var xL = result.GridXs[result.ColMark];
            var xR = result.GridXs[result.ColMark + 1];
            // Только полоса шапки (строки 1–4), не вся таблица — иначе lastBorderRow=9 и данные с r=10.
            const int headerBandMaxRow = 4;
            var lastBorderRow = -1;
            for (var r = 1; r <= Math.Min(rows - 1, headerBandMaxRow); r++)
            {
                if (r >= result.GridYs.Count)
                {
                    break;
                }

                var y = result.GridYs[r];
                if (HasHBorderAt(y, xL, xR, horiz, borderEps: EpsAxis * 3.0))
                {
                    lastBorderRow = r;
                }
            }

            if (lastBorderRow >= 0)
            {
                searchFrom = lastBorderRow;
            }

            if (rows >= 4 && searchFrom < 2)
            {
                searchFrom = 2;
            }

            return Math.Min(searchFrom, rows - 1);
        }

        private static bool IsHeaderLabelInMarkCell(string mark)
        {
            if (MTextPlainText.TryParseMarkKey(mark, out _))
            {
                return false;
            }

            var header = MTextPlainText.SanitizeRawContents(mark).ToLowerInvariant();
            return ScoreHeader(header, "марка", "поз", "mark", "№", "п/п", "наимен", "кол") > 0;
        }

        private static int FindFirstMarkRowFromAllTexts(ScopeGridResult result, int minRow = 0)
        {
            if (result.ColMark < 0 || result.GridXs.Count < 2)
            {
                return -1;
            }

            var xL = result.GridXs[result.ColMark];
            var xR = result.GridXs[result.ColMark + 1];
            const double eps = 2.0;
            var minRowFound = int.MaxValue;
            foreach (var t in result.AllTexts)
            {
                if (t.Row < minRow)
                {
                    continue;
                }

                if (t.Row < 0)
                {
                    continue;
                }

                var inMarkCol = t.Col == result.ColMark
                    || (t.X >= xL - eps && t.X <= xR + eps);
                if (!inMarkCol)
                {
                    continue;
                }

                if (!MTextPlainText.TryParseMarkKey(t.Plain ?? string.Empty, out _))
                {
                    continue;
                }

                if (t.Row < minRowFound)
                {
                    minRowFound = t.Row;
                }
            }

            return minRowFound == int.MaxValue ? -1 : minRowFound;
        }

        private static void AlignRowDataStartToFirstMark(ScopeGridResult result, SpecGridLog log)
        {
            if (result.KeyToRowMark.Count == 0)
            {
                return;
            }

            var firstKeyRow = result.KeyToRowMark.Values.Min();
            if (firstKeyRow < result.RowDataStart)
            {
                log?.RowDataDiag(
                    $"[ROW-DATA] scope={result.ScopeIndex} AlignRowDataStartToFirstMark: {result.RowDataStart} → {firstKeyRow} (min KeyToRowMark)");
                log.Info($"TABLE-GRID: scope={result.ScopeIndex} RowDataStart {result.RowDataStart} -> {firstKeyRow} (first bound key)");
                result.RowDataStart = firstKeyRow;
            }
            else
            {
                log?.RowDataDiag(
                    $"[ROW-DATA] scope={result.ScopeIndex} AlignRowDataStartToFirstMark: RowDataStart={result.RowDataStart} firstKeyRow={firstKeyRow} (без сдвига)");
            }
        }

        private static int ScoreHeader(string header, params string[] tokens)
        {
            if (string.IsNullOrWhiteSpace(header))
            {
                return 0;
            }

            var score = 0;
            foreach (var t in tokens)
            {
                if (header.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    score += 10;
                }
            }

            return score;
        }

        private static void FillMarkNamesFromMergeGroups(ScopeGridResult result, SpecGridLog log)
        {
            result.MarkNamePairs.Clear();
            if (result.ColMark < 0)
            {
                return;
            }

            log.Info($"TABLE-ROWS: scope={result.ScopeIndex} startRow={result.RowDataStart} endRow={result.RowDataEnd} colMark={result.ColMark} colName={result.ColName}");
            var missing = 0;
            foreach (var kv in result.KeyToRowMark.OrderBy(x => x.Key))
            {
                var name = ResolveNameFromMergeGroup(result, kv.Key, log, out var joinMeta);
                result.MarkNamePairs[kv.Key] = name;
                if (string.IsNullOrWhiteSpace(name))
                {
                    missing++;
                    log.Info($"TABLE-ROWS: key={kv.Key} mark row={kv.Value} → name=\"\" MISSING_NAME");
                    LogNameLayerDiagnostics(result, kv.Key, kv.Value, log);
                    LogNameDebugKeys(result, kv.Key, kv.Value, log, joinMeta.BoundaryReason, joinMeta.RowEndExclusive);
                }
                else
                {
                    log.Info($"TABLE-ROWS: key={kv.Key} → name=\"{name}\" (merge-join)");
                    if (joinMeta.Parts > 0)
                    {
                        log.Info($"[NAME-JOIN] scope={result.ScopeIndex} key={kv.Key} parts={joinMeta.Parts} rows={joinMeta.RowTop}..{joinMeta.RowEnd}");
                    }
                }
            }

            log.Success($"TABLE-ROWS: scope={result.ScopeIndex} pairs={result.MarkNamePairs.Count} missingName={missing} duplicates=0");
        }

        private static void LogNameDebugKeys(
            ScopeGridResult result,
            int key,
            int rowMark,
            SpecGridLog log,
            string boundaryReason,
            int rowEndExclusive)
        {
            // Диагностика [NAME-DBG] отключена.
        }

        private readonly struct NameJoinMeta
        {
            public NameJoinMeta(int rowTop, int rowEnd, int parts, int rowEndExclusive, string boundaryReason)
            {
                RowTop = rowTop;
                RowEnd = rowEnd;
                Parts = parts;
                RowEndExclusive = rowEndExclusive;
                BoundaryReason = boundaryReason ?? string.Empty;
            }

            public int RowTop { get; }
            public int RowEnd { get; }
            public int Parts { get; }
            public int RowEndExclusive { get; }
            public string BoundaryReason { get; }
        }

        private static string GetCellNameAtRow(ScopeGridResult result, int row)
        {
            if (result.ColName < 0 || row < 0 || row >= result.CellText.GetLength(0))
            {
                return string.Empty;
            }

            return result.CellText[row, result.ColName] ?? string.Empty;
        }

        private static void LogNameLayerDiagnostics(ScopeGridResult result, int key, int rowMark, SpecGridLog log)
        {
            // Диагностика [NAME-LAYER] отключена.
        }

        private static void BindKeyToRow(ScopeGridResult result, int key, int row)
        {
            if (!result.KeyToRowMark.ContainsKey(key))
            {
                result.KeyToRowMark[key] = row;
                return;
            }

            var existing = result.KeyToRowMark[key];
            var existingName = result.ColName >= 0 ? result.CellText[existing, result.ColName] : string.Empty;
            var newName = result.ColName >= 0 ? result.CellText[row, result.ColName] : string.Empty;
            if (string.IsNullOrWhiteSpace(existingName) && !string.IsNullOrWhiteSpace(newName))
            {
                result.KeyToRowMark[key] = row;
            }
            else if (row < existing)
            {
                result.KeyToRowMark[key] = row;
            }
        }

        /// <summary>Марка в CellText могла оказаться на строке ниже — привязка по AllTexts в ColMark.</summary>
        private static void BindKeysFromMarkColumnTexts(ScopeGridResult result, SpecGridLog log)
        {
            if (result.ColMark < 0 || result.GridXs.Count < 2)
            {
                return;
            }

            var xL = result.GridXs[result.ColMark];
            var xR = result.GridXs[result.ColMark + 1];
            const double eps = 2.0;
            foreach (var t in result.AllTexts)
            {
                if (t.Row < 0)
                {
                    continue;
                }

                if (IsSectionHeaderRow(result, t.Row))
                {
                    continue;
                }

                var inMarkCol = t.Col == result.ColMark
                    || (t.X >= xL - eps && t.X <= xR + eps);
                if (!inMarkCol)
                {
                    continue;
                }

                if (!MTextPlainText.TryParseMarkKey(t.Plain ?? string.Empty, out var key))
                {
                    continue;
                }

                var prev = result.KeyToRowMark.TryGetValue(key, out var existing) ? existing : -1;
                BindKeyToRow(result, key, t.Row);
                if (!result.KeyToRowMark.TryGetValue(key, out var now) || now != prev)
                {
                    if (key <= 3)
                    {
                        log?.RowDataDiag(
                            $"[ROW-DATA] scope={result.ScopeIndex} BindKeys AllTexts: key={key} row={t.Row} layer={t.Layer} «{TrimForLog(t.Plain ?? string.Empty, 24)}»");
                    }

                    log.Debug($"TABLE-GRID: scope={result.ScopeIndex} bind key={key} row={t.Row} source=AllTexts");
                }
            }
        }

        private static void RefineBindRowsForEmptyMarkName(ScopeGridResult result, SpecGridLog log)
        {
            if (result.ColMark < 0 || result.ColName < 0)
            {
                return;
            }

            var rows = result.CellText.GetLength(0);
            foreach (var kv in result.KeyToRowMark.OrderBy(x => x.Key).ToList())
            {
                var r = kv.Value;
                if (r < 0 || r >= rows)
                {
                    continue;
                }

                var nameAtMark = GetTrimmedNameAtRow(result, r);
                if (!string.IsNullOrWhiteSpace(nameAtMark))
                {
                    continue;
                }

                if (r + 1 >= rows)
                {
                    continue;
                }

                var markNext = result.CellText[r + 1, result.ColMark] ?? string.Empty;
                if (MTextPlainText.TryParseMarkKey(markNext, out var otherKey) && otherKey != kv.Key)
                {
                    continue;
                }

                var nameBelow = GetTrimmedNameAtRow(result, r + 1);
                if (!string.IsNullOrWhiteSpace(nameBelow) && MTextPlainText.NameScore(nameBelow) > 0)
                {
                    log.Debug($"BIND-REFINE: scope={result.ScopeIndex} key={kv.Key} keep row={r} (name below row={r + 1})");
                }
            }
        }

        private static void BindKeys(ScopeGridResult result, List<GridLineSeg> horiz, SpecGridLog log)
        {
            result.KeyToRowMark.Clear();
            result.KeyToRowTopSub.Clear();
            if (result.ColMark < 0)
            {
                return;
            }

            var rows = result.CellText.GetLength(0);
            // Скан с row 0: первая марка может быть в первой строке данных, даже если RowDataStart ещё неточен.
            for (var r = 0; r < rows; r++)
            {
                var mark = result.CellText[r, result.ColMark] ?? string.Empty;
                if (IsSectionHeaderRow(result, r))
                {
                    continue;
                }

                if (!MTextPlainText.TryParseMarkKey(mark, out var key))
                {
                    continue;
                }

                BindKeyToRow(result, key, r);
                if (key <= 3)
                {
                    log?.RowDataDiag(
                        $"[ROW-DATA] scope={result.ScopeIndex} BindKeys CellText: key={key} row={r} MARK={DescribeMarkCellForLog(mark)}");
                }

                log.Debug($"TABLE-GRID: scope={result.ScopeIndex} bind key={key} row={r} source=CellText");
            }

            BindKeysFromMarkColumnTexts(result, log);
            RefineBindRowsForEmptyMarkName(result, log);

            foreach (var kv in result.KeyToRowMark)
            {
                var rowMark = kv.Value;
                var rowTop = FindRowTopSub(result, horiz, rowMark);
                result.KeyToRowTopSub[kv.Key] = rowTop;
                var blockEnd = GetMarkBlockEndExclusive(result, rowTop, kv.Key);
                result.KeyToMarkBlockEnd[kv.Key] = blockEnd;
                var span = blockEnd - rowTop;
                if (kv.Key <= 3)
                {
                    log?.RowDataDiag(
                        $"[ROW-DATA] scope={result.ScopeIndex} key={kv.Key} rowMark={rowMark} rowTop={rowTop} blockEnd={blockEnd} RowDataStart={result.RowDataStart}");
                }

                log.Debug($"MERGE-BLOCK: key={kv.Key} rowMark={rowMark} rowTop={rowTop} blockEndEx={blockEnd} span={span}");
            }
        }

        public static string ResolveNameFromMergeGroup(ScopeGridResult grid, int key)
        {
            return ResolveNameFromMergeGroup(grid, key, null, out _);
        }

        private static string ResolveNameFromMergeGroup(
            ScopeGridResult grid,
            int key,
            SpecGridLog log,
            out NameJoinMeta meta)
        {
            meta = new NameJoinMeta(0, 0, 0, 0, string.Empty);
            if (!grid.KeyToRowMark.TryGetValue(key, out var rowMark) || grid.ColName < 0)
            {
                return string.Empty;
            }

            var rowTop = grid.KeyToRowTopSub.TryGetValue(key, out var rt) ? rt : rowMark;
            var markBlockEnd = grid.KeyToMarkBlockEnd.TryGetValue(key, out var be)
                ? be
                : GetMarkBlockEndExclusive(grid, rowTop, key);
            var isMerged = markBlockEnd > rowTop + 1 || rowTop < rowMark;
            // Имя: все строки от верха блока марки до верха следующей непустой марки (3–5+ строк NAME).
            var rowEndExclusive = GetNextKeyRowExclusive(grid, key);
            var boundaryReason = $"nameRows {rowTop}..{rowEndExclusive - 1} markBlockEnd={markBlockEnd} merged={isMerged}";

            rowEndExclusive = Math.Min(Math.Max(rowEndExclusive, rowTop + 1), grid.GridYs.Count);

            var parts = new List<string>();
            CollectNamePartsForPositionRange(grid, key, rowTop, rowEndExclusive, parts, log);
            SupplementNamePartsInVerticalBand(grid, key, rowTop, rowEndExclusive, parts);

            var rowEndInclusive = rowEndExclusive > rowTop ? rowEndExclusive - 1 : rowTop;
            meta = new NameJoinMeta(rowTop, rowEndInclusive, parts.Count, rowEndExclusive, boundaryReason);

            var shouldLogBoundary = parts.Count == 0 || key <= 10 || key == 51 || key == 52 || key == 57 || key == 70
                || key == 104 || key == 105 || key >= 53 && key <= 56 || key >= 106 && key <= 109;
            if (log != null && shouldLogBoundary)
            {
                log.Info($"[NAME-BOUNDARY] scope={grid.ScopeIndex} key={key} rowTop={rowTop} rowMark={rowMark} merged={isMerged} rowEndEx={rowEndExclusive} reason={boundaryReason} parts={parts.Count}");
            }

            return MTextPlainText.FormatForPaletteDisplay(string.Join(" ", parts).Trim());
        }

        /// <summary>Верхняя граница следующей позиции (rowTopSub), чтобы не захватывать её имя.</summary>
        private static int GetNextKeyRowExclusive(ScopeGridResult grid, int key)
        {
            var rows = grid.CellText.GetLength(0);
            foreach (var kv in grid.KeyToRowMark.OrderBy(x => x.Key))
            {
                if (kv.Key <= key)
                {
                    continue;
                }

                if (grid.KeyToRowTopSub.TryGetValue(kv.Key, out var nextTop))
                {
                    return Math.Min(nextTop, rows);
                }

                return Math.Min(kv.Value, rows);
            }

            return rows;
        }

        /// <summary>
        /// Нижняя граница блока марки: до следующей цифры в ColMark.
        /// Линии сетки в «Наименовании» не режут блок (иначе merge только на 2 строки).
        /// </summary>
        private static int GetMarkBlockEndExclusive(ScopeGridResult grid, int rowTop, int key)
        {
            var rows = grid.CellText.GetLength(0);
            if (grid.ColMark < 0 || rowTop < 0 || rowTop >= rows)
            {
                return Math.Min(rowTop + 1, rows);
            }

            var r = rowTop + 1;
            while (r < rows)
            {
                var mark = (grid.CellText[r, grid.ColMark] ?? string.Empty).Trim();
                if (MTextPlainText.TryParseMarkKey(mark, out var otherKey) && otherKey != key)
                {
                    return r;
                }

                r++;
            }

            var end = rows;
            end = Math.Max(end, ExtendMarkBlockEndByMarkTextY(grid, rowTop, key, end));
            return Math.Min(end, rows);
        }

        private static int ExtendMarkBlockEndByMarkTextY(ScopeGridResult grid, int rowTop, int key, int currentEnd)
        {
            if (grid.ColMark < 0 || grid.GridYs.Count < 2)
            {
                return currentEnd;
            }

            var xL = grid.GridXs[grid.ColMark];
            var xR = grid.GridXs[grid.ColMark + 1];
            const double eps = 2.0;
            var maxRow = rowTop;
            foreach (var t in grid.AllTexts)
            {
                if (t.Col != grid.ColMark && (t.X < xL - eps || t.X > xR + eps))
                {
                    continue;
                }

                if (!MTextPlainText.TryParseMarkKey(t.Plain ?? string.Empty, out var tk) || tk != key)
                {
                    continue;
                }

                if (!CellIndex.TryGetCellIndex(t.X, t.Y, grid.GridXs, grid.GridYs, out var row, out _))
                {
                    continue;
                }

                if (row > maxRow)
                {
                    maxRow = row;
                }
            }

            return Math.Max(currentEnd, maxRow + 1);
        }

        /// <summary>Добор имён по вертикали блока (если Row съехал после SplitNameColumnRows).</summary>
        private static void SupplementNamePartsInVerticalBand(
            ScopeGridResult grid,
            int key,
            int rowTop,
            int rowEndExclusive,
            List<string> parts)
        {
            if (grid.ColName < 0 || rowEndExclusive <= rowTop || grid.GridYs.Count == 0)
            {
                return;
            }

            var yTop = grid.GridYs[rowTop];
            var yBottom = rowEndExclusive < grid.GridYs.Count
                ? grid.GridYs[rowEndExclusive]
                : grid.GridYs[grid.GridYs.Count - 1] - 1.0;
            var xLeft = grid.GridXs[grid.ColName];
            var xRight = grid.GridXs[grid.ColName + 1];
            const double eps = 2.0;

            var hits = grid.AllTexts
                .Where(t => PassesCellLayerFilter(t, grid))
                .Where(t => t.Col == grid.ColName || (t.X >= xLeft - eps && t.X <= xRight + eps))
                .Where(t => t.Y <= yTop + eps && t.Y > yBottom - eps)
                .OrderByDescending(t => t.Y)
                .ThenBy(t => t.X);

            foreach (var t in hits)
            {
                foreach (var line in MTextPlainText.EnumerateDisplayNameLines(t.Plain ?? t.Raw))
                {
                    if (!MTextPlainText.IsAcceptableNameContinuation(line))
                    {
                        continue;
                    }

                    TryAddNamePartExact(parts, MTextPlainText.DecodeAutocadPercentCodes(line));
                }
            }
        }

        /// <summary>Сбор имени: от rowTop (верх блока марки), все строки до rowEndExclusive; DBText+MText, перекрытие по Y.</summary>
        private static void CollectNamePartsForPositionRange(
            ScopeGridResult grid,
            int key,
            int rowTop,
            int rowEndExclusive,
            List<string> parts,
            SpecGridLog log)
        {
            if (grid.ColName < 0 || grid.GridXs.Count <= grid.ColName + 1 || grid.GridYs.Count == 0)
            {
                return;
            }

            if (rowTop < 0 || rowTop >= grid.GridYs.Count)
            {
                return;
            }

            rowEndExclusive = Math.Min(rowEndExclusive, grid.GridYs.Count);
            if (rowEndExclusive <= rowTop)
            {
                rowEndExclusive = Math.Min(rowTop + 1, grid.GridYs.Count);
            }

            var rows = grid.CellText.GetLength(0);
            var hitCount = 0;

            for (var r = rowTop; r < rowEndExclusive; r++)
            {
                if (grid.ColMark >= 0
                    && r < rows
                    && MTextPlainText.TryParseMarkKey(grid.CellText[r, grid.ColMark] ?? string.Empty, out var rowKey)
                    && rowKey != key)
                {
                    continue;
                }

                if (IsSectionHeaderRow(grid, r))
                {
                    continue;
                }

                hitCount += CollectNamePartsFromNameCell(grid, r, parts);
            }

            // log [NAME-MERGE-ROWS] отключён
        }

        private static int CollectNamePartsFromNameCell(ScopeGridResult grid, int row, List<string> parts)
        {
            if (grid.ColName < 0 || row < 0 || row >= grid.GridYs.Count)
            {
                return 0;
            }

            var yTop = grid.GridYs[row];
            var yBottom = row + 1 < grid.GridYs.Count ? grid.GridYs[row + 1] : yTop - 1.0;
            var xLeft = grid.GridXs[grid.ColName];
            var xRight = grid.GridXs[grid.ColName + 1];
            const double eps = 2.0;

            var rowHits = grid.AllTexts
                .Where(t => PassesCellLayerFilter(t, grid))
                .Where(t => t.Col == grid.ColName || (t.X >= xLeft - eps && t.X <= xRight + eps))
                .Where(t => TextOverlapsRowBand(t, yTop, yBottom))
                .OrderByDescending(t => t.Y)
                .ThenBy(t => t.X)
                .ToList();

            var hitCount = 0;
            foreach (var t in rowHits)
            {
                hitCount++;
                foreach (var line in MTextPlainText.EnumerateDisplayNameLines(t.Plain ?? t.Raw))
                {
                    if (!MTextPlainText.IsAcceptableNameContinuation(line))
                    {
                        continue;
                    }

                    TryAddNamePartExact(parts, MTextPlainText.DecodeAutocadPercentCodes(line));
                }
            }

            return hitCount;
        }

        private static bool TextOverlapsRowBand(TextSample t, double yTop, double yBottom, double minOverlapFraction = 0.42)
        {
            const double eps = 2.0;
            if (t.Y <= yTop + eps && t.Y > yBottom - eps)
            {
                return true;
            }

            var bandH = Math.Abs(yTop - yBottom);
            if (bandH < 1.0)
            {
                bandH = 1.0;
            }

            var textHalfH = bandH * 0.38;
            var textBottom = t.Y - textHalfH;
            var textTop = t.Y + textHalfH * 0.25;
            var overlap = Math.Min(textTop, yTop) - Math.Max(textBottom, yBottom);
            return overlap > 0 && overlap / bandH >= minOverlapFraction;
        }

        private static void TryAddNamePartExact(List<string> parts, string part)
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                return;
            }

            if (parts.Any(p => string.Equals(p, part, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            parts.Add(part);
        }

        private static string GetTrimmedNameAtRow(ScopeGridResult grid, int row)
        {
            if (grid.ColName < 0 || row < 0 || row >= grid.CellText.GetLength(0))
            {
                return string.Empty;
            }

            return (grid.CellText[row, grid.ColName] ?? string.Empty).Trim();
        }

        private static bool IsSectionHeaderRow(ScopeGridResult grid, int row)
        {
            if (grid.ColMark < 0 || grid.ColName < 0)
            {
                return false;
            }

            var mark = grid.CellText[row, grid.ColMark] ?? string.Empty;
            if (MTextPlainText.TryParseMarkKey(mark, out _))
            {
                return false;
            }

            var name = GetTrimmedNameAtRow(grid, row);
            if (string.IsNullOrWhiteSpace(name) || name.Length < 25 || !MTextPlainText.HasLetter(name))
            {
                return false;
            }

            if (grid.ColQty >= 0)
            {
                var qty = (grid.CellText[row, grid.ColQty] ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(qty))
                {
                    return false;
                }
            }

            return true;
        }

        private static int FindRowTopSub(ScopeGridResult grid, List<GridLineSeg> horiz, int rowMark)
        {
            if (grid.ColMark < 0 || grid.GridXs.Count < 2 || horiz == null || horiz.Count == 0)
            {
                return rowMark;
            }

            var xL = grid.GridXs[grid.ColMark];
            var xR = grid.GridXs[grid.ColMark + 1];
            var row = rowMark;
            var guard = 0;
            while (row > 0 && guard++ < 500)
            {
                var yTop = grid.GridYs[row];
                if (HasHBorderAt(yTop, xL, xR, horiz, borderEps: EpsAxis * 3.0))
                {
                    break;
                }

                row--;
            }

            return row < 0 ? rowMark : row;
        }

        public static bool HasHBorderAt(double y, double xL, double xR, List<GridLineSeg> horiz, double borderEps = -1)
        {
            if (borderEps < 0)
            {
                borderEps = EpsAxis;
            }

            return HasHBorderAtCore(y, xL, xR, horiz, borderEps);
        }

        private static bool HasHBorderAtCore(double y, double xL, double xR, List<GridLineSeg> horiz, double borderEps)
        {
            foreach (var l in horiz)
            {
                if (!l.IsHorizontal)
                {
                    continue;
                }

                if (Math.Abs(l.Y - y) > borderEps)
                {
                    continue;
                }

                var minX = Math.Min(l.X1, l.X2);
                var maxX = Math.Max(l.X1, l.X2);
                if (minX <= xL + borderEps && maxX >= xR - borderEps)
                {
                    return true;
                }
            }

            return false;
        }

        private static int _mtextAssignLogCount;

        private static void AssignCells(List<TextSample> texts, double[] xs, double[] ys, int scopeIndex, SpecGridLog log)
        {
            foreach (var t in texts)
            {
                if (CellIndex.TryGetCellIndex(t.X, t.Y, xs, ys, out var row, out var col))
                {
                    t.Row = row;
                    t.Col = col;
                }
                else
                {
                    t.Row = -1;
                    t.Col = -1;
                }
            }
        }

        private static void SplitNameColumnRows(
            List<TextSample> texts,
            double[] ys,
            ScopeGridResult result,
            SpecGridLog log)
        {
            if (result.ColName < 0 || ys == null || ys.Length < 3)
            {
                return;
            }

            var rowStep = EstimateRowStep(ys, result.RowDataStart);
            if (rowStep <= 0)
            {
                return;
            }

            var halfStep = rowStep * 0.45;
            var xs = result.GridXs.ToArray();
            var byRow = texts
                .Where(t => t.Col == result.ColName && t.Row >= result.RowDataStart && !string.IsNullOrWhiteSpace(t.Plain))
                .GroupBy(t => t.Row)
                .ToList();

            foreach (var group in byRow)
            {
                var ordered = group.OrderByDescending(t => t.Y).ToList();
                if (ordered.Count < 2)
                {
                    continue;
                }

                for (var i = 1; i < ordered.Count; i++)
                {
                    var upper = ordered[i - 1];
                    var lower = ordered[i];
                    if (Math.Abs(upper.Y - lower.Y) < halfStep)
                    {
                        continue;
                    }

                    if (!CellIndex.TryGetCellIndex(lower.X, lower.Y, xs, ys, out var newRow, out var newCol)
                        || newCol != result.ColName
                        || newRow == lower.Row)
                    {
                        continue;
                    }

                    log.Debug($"[CELL-SPLIT] scope={result.ScopeIndex} row {lower.Row}->{newRow} dy={Math.Abs(upper.Y - lower.Y):0}");
                    lower.Row = newRow;
                }
            }
        }

        private static double EstimateRowStep(double[] ys, int rowDataStart)
        {
            if (ys.Length < 3)
            {
                return 0;
            }

            var steps = new List<double>();
            for (var j = Math.Max(0, rowDataStart); j < ys.Length - 1 && steps.Count < 20; j++)
            {
                var d = Math.Abs(ys[j] - ys[j + 1]);
                if (d > 10)
                {
                    steps.Add(d);
                }
            }

            return steps.Count == 0 ? 0 : steps.OrderBy(x => x).ElementAt(steps.Count / 2);
        }

        private static TextSample CreateTextSampleFromMText(MText mt, int scopeIndex, SpecGridLog log)
        {
            var pt = mt.Location;
            var method = "Location";
            try
            {
                var ex = mt.GeometricExtents;
                pt = new Point3d(mt.Location.X, ex.MaxPoint.Y, mt.Location.Z);
                method = "ExtentsTop";
            }
            catch
            {
                // fallback Location
            }

            var sample = CreateTextSample(mt, mt.Contents, pt);
            if (log != null && _mtextAssignLogCount < 20)
            {
                log.Info($"[CELL-ASSIGN] scope={scopeIndex} method={method} y={pt.Y:0.##} plainLen={(sample.Plain ?? string.Empty).Length}");
                _mtextAssignLogCount++;
            }

            return sample;
        }

        private static TextSample CreateTextSample(Entity ent, string raw, Point3d pt)
        {
            var plain = MTextPlainText.SanitizeRawContents(raw);
            return new TextSample
            {
                Layer = MTextPlainText.NormalizeLayer(ent.Layer),
                Plain = plain,
                Raw = raw ?? string.Empty,
                X = pt.X,
                Y = pt.Y,
                IsMText = ent is MText
            };
        }

        private static Point3d GetDbTextPoint(DBText db)
        {
            try
            {
                var ap = db.AlignmentPoint;
                if (ap != Point3d.Origin || db.HorizontalMode != TextHorizontalMode.TextLeft)
                {
                    return ap;
                }
            }
            catch
            {
                // ignore
            }

            return db.Position;
        }

        private static List<GridLineSeg> FilterLines(List<GridLineSeg> lines, string gridLayer)
        {
            if (string.IsNullOrWhiteSpace(gridLayer))
            {
                return lines;
            }

            return lines.Where(l => string.Equals(l.Layer, gridLayer, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        private static string AutoDetectGridLayer(List<GridLineSeg> horiz, List<GridLineSeg> vert, SpecGridLog log, int scope)
        {
            var candidates = horiz.Concat(vert).Where(IsGridCandidate).ToList();
            if (candidates.Count == 0)
            {
                log.Warn($"TABLE-GRID: scope={scope} auto grid layer ambiguous → no-layer-filter");
                return null;
            }

            var groups = candidates.GroupBy(c => c.Layer ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .Select(g => new { Layer = g.Key, Count = g.Count(), Len = g.Sum(l => Math.Abs(l.X2 - l.X1) + Math.Abs(l.Y)) })
                .OrderByDescending(x => x.Count)
                .ToList();
            var top = groups[0];
            var share = (double)top.Count / candidates.Count;
            if (share < 0.3)
            {
                log.Warn($"TABLE-GRID: scope={scope} auto grid layer ambiguous → no-layer-filter");
                return null;
            }

            log.Info($"TABLE-GRID: auto grid layer={top.Layer} candidates={candidates.Count} share={share:0.00}");
            return top.Layer;
        }

        private static bool IsGridCandidate(GridLineSeg l)
        {
            var len = Math.Abs(l.X2 - l.X1) + Math.Abs(l.Y);
            return len >= MinGridLineLen;
        }

        private static void AddLine(Line line, List<GridLineSeg> horiz, List<GridLineSeg> vert)
        {
            var p1 = line.StartPoint;
            var p2 = line.EndPoint;
            var seg = new GridLineSeg
            {
                Layer = line.Layer ?? string.Empty,
                X1 = p1.X,
                X2 = p2.X,
                Y = p1.Y
            };

            if (Math.Abs(p1.Y - p2.Y) <= EpsLine)
            {
                seg.IsHorizontal = true;
                seg.Y = (p1.Y + p2.Y) * 0.5;
                seg.X1 = Math.Min(p1.X, p2.X);
                seg.X2 = Math.Max(p1.X, p2.X);
                horiz.Add(seg);
                return;
            }

            if (Math.Abs(p1.X - p2.X) <= EpsLine)
            {
                var x = (p1.X + p2.X) * 0.5;
                vert.Add(new GridLineSeg
                {
                    IsHorizontal = false,
                    Layer = seg.Layer,
                    X1 = x,
                    X2 = x,
                    Y = 0
                });
            }
        }

        private static List<double> ClusterAxis(IEnumerable<double> values, bool sortAsc)
        {
            var list = values.Where(v => !double.IsNaN(v) && !double.IsInfinity(v)).OrderBy(v => v).ToList();
            if (list.Count == 0)
            {
                return new List<double>();
            }

            var clusters = new List<double> { list[0] };
            for (var i = 1; i < list.Count; i++)
            {
                if (Math.Abs(list[i] - clusters[clusters.Count - 1]) <= EpsAxis)
                {
                    continue;
                }

                clusters.Add(list[i]);
            }

            return sortAsc ? clusters : clusters.OrderByDescending(v => v).ToList();
        }

        private static Extents3d Union(Extents3d a, Extents3d b)
        {
            return new Extents3d(
                new Point3d(Math.Min(a.MinPoint.X, b.MinPoint.X), Math.Min(a.MinPoint.Y, b.MinPoint.Y), 0),
                new Point3d(Math.Max(a.MaxPoint.X, b.MaxPoint.X), Math.Max(a.MaxPoint.Y, b.MaxPoint.Y), 0));
        }
    }
}
