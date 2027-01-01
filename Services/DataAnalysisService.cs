using System.Collections;
using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Apache.Arrow;
using Apache.Arrow.Ipc;
using Apache.Arrow.Types;
using ExcelDataReader;
using Microsoft.AspNetCore.Http;
using Parquet.Serialization;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace aspnet_postgres_ai.Services
{
    /// <summary>
    /// Port of the reference data-analysis pipeline: parse an uploaded tabular file,
    /// compute statistics and IQR anomalies, aggregate chart-ready series, then ask
    /// the LLM for a narrative (with a deterministic fallback) and return an HTML
    /// report with an embedded ECharts chart.
    /// </summary>
    public class DataAnalysisService
    {
        private const long MaxFileBytes = 50L * 1024 * 1024;

        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        private static readonly HashSet<string> AcceptedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".csv", ".tsv", ".xls", ".xlsx", ".json", ".jsonl", ".ndjson",
            ".parquet", ".feather", ".xml", ".html", ".htm", ".pbix"
        };

        // Includes .sql even though HTTP uploads of .sql are explicitly rejected;
        // matches the Python reference's _DATA_READERS listing in error messages.
        private static readonly string[] ErrorListedExtensions = AcceptedExtensions
            .Append(".sql")
            .OrderBy(extension => extension, StringComparer.Ordinal)
            .ToArray();

        private static readonly string[] MonthOrder =
        {
            "January", "February", "March", "April", "May", "June",
            "July", "August", "September", "October", "November", "December"
        };

        private static readonly string[] PreferredChartColumns =
        {
            "Sales", "Profit", "Revenue", "Amount", "Total", "Units Sold", "Quantity", "Count", "Value"
        };

        private static readonly Regex MonthNameRe = new(@"^(month[_\s]*name|month|月份|月名)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex MonthNumRe = new(@"^(month[_\s]*number|month[_\s]*num|month_no|月份号)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex DateRe = new(@"(date|time|datetime|日期|时间)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex YearRe = new(@"^(year|年份|年)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex QuarterRe = new(@"^(quarter|季度|q[1-4])$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex DayRe = new(@"^(day|day[_\s-]*(name|number|num|of[_\s-]*week)|weekday)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex IdentifierRe = new(@"(^|[_\s-])(id|index|row|record|account|customer|product|postal|zip|code)([_\s-]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex TimeNameRe = new(@"^(month([_\s-]*(number|num|no))?|year|quarter|day([_\s-]*(name|number|num|of[_\s-]*week))?|weekday)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex GeoRe = new(@"(^|[_\s-])(country|countries|nation|city|cities)([_\s-]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex BusinessDimensionRe = new(@"(^|[_\s-])(country|countries|nation|city|cities|category|categories|region|state|province|segment|type)([_\s-]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly LlmService _llm;
        private readonly ILogger<DataAnalysisService> _logger;
        private readonly IConfiguration _configuration;
        private readonly IHostEnvironment _environment;
        private readonly ConcurrentDictionary<string, string> _cache = new();

        public DataAnalysisService(
            LlmService llm,
            ILogger<DataAnalysisService> logger,
            IConfiguration configuration,
            IHostEnvironment environment)
        {
            _llm = llm;
            _logger = logger;
            _configuration = configuration;
            _environment = environment;
        }

        public async Task<string> AnalyzeAsync(IFormFile? file, bool deep, CancellationToken cancellationToken)
        {
            if (file == null || file.Length == 0)
                throw new AiException("Missing multipart field \"file\".", StatusCodes.Status400BadRequest);

            var extension = Path.GetExtension(file.FileName ?? "upload").ToLowerInvariant();
            if (extension == ".sql")
            {
                throw new AiException(
                    deep
                        ? ".sql uploads are not allowed over HTTP"
                        : ".sql uploads are not allowed over HTTP; run SQL files from the console instead",
                    StatusCodes.Status400BadRequest);
            }
            if (!AcceptedExtensions.Contains(extension))
            {
                throw new AiException(
                    $"Unsupported file type '{extension}': use one of {string.Join(", ", ErrorListedExtensions)}",
                    StatusCodes.Status400BadRequest);
            }
            if (file.Length > MaxFileBytes)
                throw new AiException("The uploaded file exceeds the 50 MB limit.", StatusCodes.Status400BadRequest);

            byte[] bytes;
            using (var buffer = new MemoryStream())
            {
                await file.CopyToAsync(buffer, cancellationToken);
                bytes = buffer.ToArray();
            }

            var cacheKey = Convert.ToHexString(SHA256.HashData(bytes)) + (deep ? ":deep" : ":normal");
            if (_cache.TryGetValue(cacheKey, out var cached))
                return cached;

            var rows = await ParseFileAsync(extension, bytes, cancellationToken);
            if (rows.Count == 0)
                throw new AiException("No tabular records were found in the uploaded file.", StatusCodes.Status400BadRequest);

            FillMissing(rows);

            var columns = ColumnsOf(rows);
            var timeInfo = DetectTimeColumns(columns);
            var numericColumns = ChartNumericColumns(rows, columns);
            var categoryColumns = DetectCategoryColumns(rows, columns, timeInfo);
            var language = DetectReportLanguage(rows);

            var stats = ComputeStatistics(rows, numericColumns);
            var anomalies = DetectAnomalies(rows, numericColumns);
            var aggregated = AggregateForCharting(rows, numericColumns, timeInfo, categoryColumns, language);
            var chart = BuildDeterministicChart(aggregated);
            var narrative = await BuildNarrativeAsync(rows, numericColumns, stats, anomalies, aggregated, language, deep, cancellationToken);

            var title = deep ? "Data Analysis Report — Deep Analysis" : "Data Analysis Report";
            var markdown =
                "## Overview\n\n" +
                $"The uploaded dataset contains **{rows.Count} rows** and **{columns.Count} columns**.\n\n" +
                "## Analysis\n\n" + narrative;

            var html = BuildHtmlReport(title, markdown, chart, stats, anomalies);
            _cache[cacheKey] = html;
            return html;
        }

        // ---------------------------------------------------------------- parsing

        private async Task<List<Row>> ParseFileAsync(string extension, byte[] bytes, CancellationToken cancellationToken)
        {
            return extension switch
            {
                ".csv" => ParseDelimited(Encoding.UTF8.GetString(bytes), ','),
                ".tsv" => ParseDelimited(Encoding.UTF8.GetString(bytes), '\t'),
                ".xls" or ".xlsx" => ParseExcel(bytes),
                ".json" => ParseJson(Encoding.UTF8.GetString(bytes)),
                ".jsonl" or ".ndjson" => ParseJsonLines(Encoding.UTF8.GetString(bytes)),
                ".parquet" => await ParseParquetAsync(bytes, cancellationToken),
                ".feather" => await ParseFeatherAsync(bytes, cancellationToken),
                ".xml" => ParseXml(Encoding.UTF8.GetString(bytes)),
                ".html" or ".htm" => ParseHtml(Encoding.UTF8.GetString(bytes)),
                ".pbix" => await ParsePbixAsync(bytes, cancellationToken),
                _ => new List<Row>()
            };
        }

        // ------------------------------------------------- binary/Power BI formats

        private static async Task<List<Row>> ParseParquetAsync(byte[] bytes, CancellationToken cancellationToken)
        {
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var result = await ParquetSerializer.DeserializeUntypedAsync(
                    stream, cancellationToken: cancellationToken);
                var rows = new List<Row>();
                foreach (var item in result.Data)
                {
                    var row = new Row();
                    foreach (var pair in item)
                    {
                        row[pair.Key] = NormalizeLoadedValue(pair.Value);
                    }
                    rows.Add(row);
                }
                return rows;
            }
            catch (AiException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new AiException(
                    $"Failed to read the uploaded file: {ex.Message}",
                    StatusCodes.Status400BadRequest,
                    ex);
            }
        }

        private static async Task<List<Row>> ParseFeatherAsync(byte[] bytes, CancellationToken cancellationToken)
        {
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var codecFactory = new Apache.Arrow.Compression.CompressionCodecFactory();
                var isArrowFile = bytes.Length >= 6 &&
                    Encoding.ASCII.GetString(bytes, 0, 6) == "ARROW1";
                using var readerHandle = isArrowFile
                    ? (IDisposable)new ArrowFileReader(stream, codecFactory)
                    : new ArrowStreamReader(stream, codecFactory);
                var reader = (IArrowReader)readerHandle;

                var rows = new List<Row>();
                while (true)
                {
                    var batch = await reader.ReadNextRecordBatchAsync(cancellationToken);
                    if (batch == null)
                        break;

                    var fieldNames = new List<string>();
                    for (var c = 0; c < batch.ColumnCount; c++)
                    {
                        var name = batch.Schema.GetFieldByIndex(c).Name;
                        if (string.IsNullOrWhiteSpace(name)) name = $"Column {c + 1}";
                        fieldNames.Add(name);
                    }

                    var batchRows = new List<Row>(batch.Length);
                    for (var r = 0; r < batch.Length; r++)
                    {
                        batchRows.Add(new Row());
                    }

                    for (var c = 0; c < batch.ColumnCount; c++)
                    {
                        var field = batch.Schema.GetFieldByIndex(c);
                        var array = batch.Column(c);
                        var name = fieldNames[c];
                        for (var r = 0; r < batch.Length; r++)
                        {
                            batchRows[r][name] = GetArrowValue(array, r, field.DataType);
                        }
                    }
                    rows.AddRange(batchRows);
                }
                return rows;
            }
            catch (Exception ex)
            {
                throw new AiException(
                    $"Failed to read the uploaded file: {ex.Message}",
                    StatusCodes.Status400BadRequest,
                    ex);
            }
        }

        private static object? GetArrowValue(IArrowArray array, int index, IArrowType dataType)
        {
            if (array.IsNull(index))
                return null;

            switch (array)
            {
                case BooleanArray booleanArray:
                    return booleanArray.GetValue(index);
                case Int8Array int8Array:
                    return int8Array.Values[index];
                case Int16Array int16Array:
                    return int16Array.Values[index];
                case Int32Array int32Array:
                    return int32Array.Values[index];
                case Int64Array int64Array:
                    return int64Array.Values[index];
                case UInt8Array uint8Array:
                    return uint8Array.Values[index];
                case UInt16Array uint16Array:
                    return uint16Array.Values[index];
                case UInt32Array uint32Array:
                    return uint32Array.Values[index];
                case UInt64Array uint64Array:
                    return uint64Array.Values[index];
                case HalfFloatArray halfFloatArray:
                    return (double)halfFloatArray.Values[index];
                case FloatArray floatArray:
                    return floatArray.Values[index];
                case DoubleArray doubleArray:
                    return doubleArray.Values[index];
                case StringArray stringArray:
                    return stringArray.GetString(index, Encoding.UTF8);
                case LargeStringArray largeStringArray:
                    return largeStringArray.GetString(index, Encoding.UTF8);
                case StringViewArray stringViewArray:
                    return stringViewArray.GetString(index, Encoding.UTF8);
                case BinaryArray binaryArray:
                    return Convert.ToBase64String(binaryArray.GetBytes(index));
                case LargeBinaryArray largeBinaryArray:
                    return Convert.ToBase64String(largeBinaryArray.GetBytes(index));
                case BinaryViewArray binaryViewArray:
                    return Convert.ToBase64String(binaryViewArray.GetBytes(index));
                case Decimal128Array decimal128Array:
                    return decimal128Array.GetValue(index);
                case Decimal256Array decimal256Array:
                    return decimal256Array.GetString(index);
                case Decimal32Array decimal32Array:
                    return decimal32Array.GetValue(index);
                case Decimal64Array decimal64Array:
                    return decimal64Array.GetValue(index);
                case TimestampArray timestampArray:
                    return FormatArrowTimestamp(timestampArray.Values[index], dataType);
                case TimestampWithOffsetArray timestampWithOffsetArray:
                    return timestampWithOffsetArray.GetValue(index)?.ToString(
                        "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                case Date32Array date32Array:
                    return DateTime.SpecifyKind(
                        DateTime.UnixEpoch.AddDays(date32Array.Values[index]),
                        DateTimeKind.Unspecified).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                case Date64Array date64Array:
                    return DateTime.SpecifyKind(
                        DateTime.UnixEpoch.AddMilliseconds(date64Array.Values[index]),
                        DateTimeKind.Unspecified).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                case Time32Array time32Array:
                    return TimeSpan.FromSeconds(time32Array.Values[index]).ToString();
                case Time64Array time64Array:
                    return TimeSpan.FromMicroseconds(time64Array.Values[index]).ToString();
                case DictionaryArray dictionaryArray:
                    return GetDictionaryValue(dictionaryArray, index, dataType);
                default:
                    return array.ToString();
            }
        }

        private static object? GetDictionaryValue(DictionaryArray array, int index, IArrowType dataType)
        {
            var indices = array.Indices;
            if (indices.IsNull(index))
                return null;

            var physical = indices switch
            {
                Int8Array a => (int)a.Values[index],
                Int16Array a => (int)a.Values[index],
                Int32Array a => a.Values[index],
                Int64Array a => (int)a.Values[index],
                UInt8Array a => (int)a.Values[index],
                UInt16Array a => (int)a.Values[index],
                UInt32Array a => (int)a.Values[index],
                UInt64Array a => (int)a.Values[index],
                _ => -1
            };
            if (physical < 0)
                return null;

            var valueType = (dataType as DictionaryType)?.ValueType
                ?? throw new InvalidOperationException("Missing dictionary value type.");
            return GetArrowValue(array.Dictionary, physical, valueType);
        }

        private static string FormatArrowTimestamp(long value, IArrowType dataType)
        {
            var unit = (dataType as TimestampType)?.Unit ?? TimeUnit.Microsecond;
            long ticks;
            switch (unit)
            {
                case TimeUnit.Second:
                    ticks = checked(value * TimeSpan.TicksPerSecond);
                    break;
                case TimeUnit.Millisecond:
                    ticks = checked(value * TimeSpan.TicksPerMillisecond);
                    break;
                case TimeUnit.Microsecond:
                    ticks = checked(value * 10);
                    break;
                default:
                    ticks = value / 100;
                    break;
            }
            var timestamp = new DateTime(DateTime.UnixEpoch.Ticks + ticks, DateTimeKind.Unspecified);
            return timestamp.Ticks % TimeSpan.TicksPerSecond == 0
                ? timestamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                : timestamp.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture);
        }

        private static object? NormalizeLoadedValue(object? value) => value switch
        {
            null => null,
            string s => s,
            ReadOnlyMemory<char> chars => chars.ToString(),
            ReadOnlyMemory<byte> bytes => Convert.ToBase64String(bytes.Span),
            byte[] bytes => Convert.ToBase64String(bytes),
            DateTime dateTime => dateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            bool => value,
            int or long or short or byte or sbyte or uint or ulong or ushort or float or double or decimal => value,
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)
        };

        private async Task<List<Row>> ParsePbixAsync(byte[] bytes, CancellationToken cancellationToken)
        {
            var script = FindPbixScript();
            if (script == null)
            {
                throw new AiException(
                    $"Failed to read the uploaded file: PBIX bridge script is missing. Expected ai/pbix_extract.py. " +
                    "Ensure Python and pbixray are installed, or set PYTHON_PATH.",
                    StatusCodes.Status400BadRequest);
            }

            var python = _configuration["PYTHON_PATH"];
            if (string.IsNullOrWhiteSpace(python)) python = "python";

            var tempPath = Path.Combine(Path.GetTempPath(), $"analysis-{Guid.NewGuid():N}.pbix");
            try
            {
                await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken);
                var (stdout, stderr, exitCode) = await RunPythonAsync(
                    python,
                    new[] { script, tempPath },
                    120_000,
                    cancellationToken);

                if (exitCode != 0)
                {
                    var detail = stderr.Trim();
                    if (detail.Length == 0) detail = $"PBIX process exited with code {exitCode}";
                    throw new AiException(
                        $"Failed to read the uploaded file: {detail}",
                        StatusCodes.Status400BadRequest);
                }

                return ParseJson(stdout.Trim());
            }
            catch (AiException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new AiException(
                    $"Failed to read the uploaded file: {ex.Message}",
                    StatusCodes.Status400BadRequest,
                    ex);
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private string? FindPbixScript()
        {
            var candidates = new[]
            {
                Path.Combine(_environment.ContentRootPath, "ai", "pbix_extract.py"),
                Path.Combine(AppContext.BaseDirectory, "pbix_extract.py"),
                Path.Combine(AppContext.BaseDirectory, "..", "..", "ai", "pbix_extract.py")
            };
            return candidates.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
        }

        private static async Task<(string Stdout, string Stderr, int ExitCode)> RunPythonAsync(
            string command, string[] args, int timeoutMs, CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = command,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var argument in args)
                startInfo.ArgumentList.Add(argument);

            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
                throw new InvalidOperationException($"Could not start '{command}'.");

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(timeoutMs);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw new TimeoutException($"PBIX extraction timed out after {timeoutMs}ms");
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            return (stdout, stderr, process.ExitCode);
        }

        private static List<Row> ParseDelimited(string text, char delimiter)
        {
            text = text.TrimStart('\uFEFF');
            var records = new List<List<string>>();
            var current = new List<string>();
            var field = new StringBuilder();
            var inQuotes = false;

            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                        else inQuotes = false;
                    }
                    else field.Append(c);
                }
                else if (c == '"') inQuotes = true;
                else if (c == delimiter) { current.Add(field.ToString()); field.Clear(); }
                else if (c == '\r') { /* skip */ }
                else if (c == '\n')
                {
                    current.Add(field.ToString());
                    field.Clear();
                    records.Add(current);
                    current = new List<string>();
                }
                else field.Append(c);
            }

            if (field.Length > 0 || current.Count > 0)
            {
                current.Add(field.ToString());
                records.Add(current);
            }

            if (records.Count == 0)
                return new List<Row>();

            var headers = records[0];
            var rows = new List<Row>();
            for (var r = 1; r < records.Count; r++)
            {
                var record = records[r];
                if (record.Count == 1 && string.IsNullOrWhiteSpace(record[0]))
                    continue;

                var row = new Row();
                for (var c = 0; c < headers.Count; c++)
                {
                    var name = headers[c].Trim();
                    if (name.Length == 0) name = $"Column {c + 1}";
                    var key = name;
                    var suffix = 1;
                    while (row.ContainsKey(key)) key = $"{name}_{suffix++}";
                    row[key] = c < record.Count ? record[c] : null;
                }
                rows.Add(row);
            }
            return rows;
        }

        private static List<Row> ParseExcel(byte[] bytes)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            using var stream = new MemoryStream(bytes);
            using var reader = ExcelReaderFactory.CreateReader(stream);
            var dataSet = reader.AsDataSet(new ExcelDataSetConfiguration
            {
                ConfigureDataTable = _ => new ExcelDataTableConfiguration { UseHeaderRow = true }
            });

            if (dataSet.Tables.Count == 0)
                return new List<Row>();

            var table = dataSet.Tables[0];
            var rows = new List<Row>();
            foreach (DataRow dataRow in table.Rows)
            {
                var row = new Row();
                foreach (DataColumn column in table.Columns)
                {
                    var name = string.IsNullOrWhiteSpace(column.ColumnName)
                        ? $"Column {column.Ordinal + 1}"
                        : column.ColumnName.Trim();
                    var value = dataRow[column];
                    row[name] = value is DBNull ? null : value;
                }
                rows.Add(row);
            }
            return rows;
        }

        private static List<Row> ParseJson(string text)
        {
            using var document = JsonDocument.Parse(text.TrimStart('\uFEFF'));
            var root = document.RootElement;
            var rows = FindLargestRecordArray(root);
            if (rows.Count > 0)
                return rows;
            return root.ValueKind == JsonValueKind.Object ? new List<Row> { ToRow(root) } : new List<Row>();
        }

        private static List<Row> ParseJsonLines(string text)
        {
            var rows = new List<Row>();
            foreach (var line in text.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;
                try
                {
                    using var document = JsonDocument.Parse(trimmed);
                    if (document.RootElement.ValueKind == JsonValueKind.Object)
                        rows.Add(ToRow(document.RootElement));
                }
                catch (JsonException) { /* skip malformed line */ }
            }
            return rows;
        }

        private static List<Row> ParseXml(string xml)
        {
            var document = XDocument.Parse(xml.TrimStart('\uFEFF'));
            var best = new List<Row>();

            foreach (var parent in document.Descendants())
            {
                foreach (var group in parent.Elements().GroupBy(e => e.Name.LocalName))
                {
                    var items = group.ToList();
                    if (items.Count <= best.Count)
                        continue;

                    var rows = new List<Row>();
                    foreach (var item in items)
                    {
                        var row = new Row();
                        foreach (var child in item.Elements())
                            row[child.Name.LocalName] = child.Value;
                        foreach (var attribute in item.Attributes())
                        {
                            var key = "@" + attribute.Name.LocalName;
                            if (!row.ContainsKey(key)) row[key] = attribute.Value;
                        }
                        if (row.Count > 0) rows.Add(row);
                    }
                    if (rows.Count > best.Count) best = rows;
                }
            }
            return best;
        }

        private static List<Row> ParseHtml(string html)
        {
            var parser = new HtmlParser();
            var document = parser.ParseDocument(html.TrimStart('\uFEFF'));
            var best = new List<Row>();

            foreach (var table in document.QuerySelectorAll("table"))
            {
                var tableRows = table.QuerySelectorAll("tr").ToList();
                if (tableRows.Count < 2) continue;

                var headers = tableRows[0].QuerySelectorAll("th,td")
                    .Select(cell => cell.TextContent.Trim()).ToList();

                var rows = new List<Row>();
                foreach (var tr in tableRows.Skip(1))
                {
                    var cells = tr.QuerySelectorAll("td,th").Select(cell => cell.TextContent.Trim()).ToList();
                    if (cells.Count == 0) continue;

                    var row = new Row();
                    for (var i = 0; i < cells.Count; i++)
                    {
                        var key = i < headers.Count && headers[i].Length > 0 ? headers[i] : $"Column {i + 1}";
                        row[key] = cells[i];
                    }
                    rows.Add(row);
                }
                if (rows.Count > best.Count) best = rows;
            }
            return best;
        }

        private static Row ToRow(JsonElement element)
        {
            var row = new Row();
            foreach (var property in element.EnumerateObject())
                row[property.Name] = ToPrimitive(property.Value);
            return row;
        }

        private static object? ToPrimitive(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.TryGetDouble(out var number) ? number : element.GetRawText(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => element.GetRawText()
        };

        private static List<Row> FindLargestRecordArray(JsonElement value, int depth = 0)
        {
            if (depth > 6)
                return new List<Row>();

            var best = new List<Row>();

            if (value.ValueKind == JsonValueKind.Array)
            {
                var rows = value.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.Object)
                    .Select(ToRow).ToList();
                if (rows.Count > best.Count) best = rows;

                foreach (var item in value.EnumerateArray())
                {
                    var nested = FindLargestRecordArray(item, depth + 1);
                    if (nested.Count > best.Count) best = nested;
                }
                return best;
            }

            if (value.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in value.EnumerateObject())
                {
                    var nested = FindLargestRecordArray(property.Value, depth + 1);
                    if (nested.Count > best.Count) best = nested;
                }
            }
            return best;
        }

        // ------------------------------------------------------------- analysis

        private static void FillMissing(List<Row> rows)
        {
            var columns = ColumnsOf(rows);
            foreach (var row in rows)
                foreach (var column in columns)
                    if (row.GetValueOrDefault(column) is null)
                        row[column] = 0;
        }

        private static List<string> ColumnsOf(List<Row> rows)
        {
            var columns = new List<string>();
            var seen = new HashSet<string>();
            foreach (var row in rows)
                foreach (var key in row.Keys)
                    if (seen.Add(key))
                        columns.Add(key);
            return columns;
        }

        private sealed class TimeInfo
        {
            public string? MonthNameCol { get; set; }
            public string? MonthNumCol { get; set; }
            public string? DateCol { get; set; }
            public string? YearCol { get; set; }
            public string? QuarterCol { get; set; }
            public List<string> DayCols { get; } = new();

            public Dictionary<string, object?> ToMap()
            {
                var map = new Dictionary<string, object?>();
                if (MonthNameCol != null) map["month_name_col"] = MonthNameCol;
                if (MonthNumCol != null) map["month_num_col"] = MonthNumCol;
                if (DateCol != null) map["date_col"] = DateCol;
                if (YearCol != null) map["year_col"] = YearCol;
                if (QuarterCol != null) map["quarter_col"] = QuarterCol;
                if (DayCols.Count > 0) map["day_cols"] = DayCols;
                return map;
            }
        }

        private static TimeInfo DetectTimeColumns(List<string> columns)
        {
            var info = new TimeInfo();
            foreach (var column in columns)
            {
                if (MonthNameRe.IsMatch(column)) info.MonthNameCol = column;
                else if (MonthNumRe.IsMatch(column)) info.MonthNumCol = column;
                else if (DateRe.IsMatch(column)) info.DateCol = column;
                else if (YearRe.IsMatch(column)) info.YearCol = column;
                else if (QuarterRe.IsMatch(column)) info.QuarterCol = column;
                else if (DayRe.IsMatch(column)) info.DayCols.Add(column);
            }
            return info;
        }

        private static int UniqueValueCount(List<Row> rows, string column)
        {
            var values = new HashSet<string>();
            foreach (var row in rows)
            {
                var value = row.GetValueOrDefault(column);
                if (value is null) continue;
                var text = Convert.ToString(value, CultureInfo.InvariantCulture);
                if (!string.IsNullOrEmpty(text)) values.Add(text);
            }
            return values.Count;
        }

        private static List<string> ChartNumericColumns(List<Row> rows, List<string> columns)
        {
            var measures = new List<string>();
            foreach (var column in columns)
            {
                var name = column.Trim();
                if (IdentifierRe.IsMatch(name) || TimeNameRe.IsMatch(name)) continue;

                var values = rows.Select(row => ToNumber(row.GetValueOrDefault(column)))
                    .Where(value => value.HasValue)
                    .Select(value => value!.Value)
                    .ToList();

                var threshold = Math.Max(4, (int)Math.Floor(rows.Count * 0.8));
                if (values.Count < threshold) continue;
                if (values.Distinct().Count() <= 1) continue;

                foreach (var row in rows)
                    row[column] = ToNumber(row.GetValueOrDefault(column)) ?? 0;

                measures.Add(column);
            }
            return measures;
        }

        private static List<string> DetectCategoryColumns(List<Row> rows, List<string> columns, TimeInfo timeInfo)
        {
            var timeColumns = new HashSet<string>();
            foreach (var column in new[] { timeInfo.MonthNameCol, timeInfo.MonthNumCol, timeInfo.DateCol, timeInfo.YearCol, timeInfo.QuarterCol })
                if (column != null) timeColumns.Add(column);
            foreach (var column in timeInfo.DayCols) timeColumns.Add(column);

            var categories = new List<string>();
            foreach (var column in columns)
            {
                if (timeColumns.Contains(column)) continue;
                var isString = rows.Any(row => row.GetValueOrDefault(column) is string);
                if (!isString) continue;

                var distinct = UniqueValueCount(rows, column);
                var maxCategories = BusinessDimensionRe.IsMatch(column) ? 1000 : 200;
                if (distinct >= 2 && distinct <= maxCategories)
                    categories.Add(column);
            }

            foreach (var column in timeInfo.DayCols)
            {
                var distinct = UniqueValueCount(rows, column);
                if (distinct >= 2 && distinct <= 31 && !categories.Contains(column))
                    categories.Add(column);
            }
            return categories;
        }

        private static string DetectReportLanguage(List<Row> rows)
        {
            var sample = string.Join(" ", rows.Take(100).SelectMany(row =>
                row.Keys.Concat(row.Values.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""))))
                .ToLowerInvariant();

            if (Regex.IsMatch(sample, @"[\u3040-\u30ff]")) return "Japanese";
            if (Regex.IsMatch(sample, @"[\uac00-\ud7af]")) return "Korean";
            if (Regex.IsMatch(sample, @"[\u4e00-\u9fff]")) return "Chinese";
            if (Regex.IsMatch(sample, @"[\u0600-\u06ff]")) return "Arabic";
            if (Regex.IsMatch(sample, @"[\u0400-\u04ff]")) return "Russian";
            return "English";
        }

        private static Dictionary<string, object?> ComputeStatistics(List<Row> rows, List<string> numericColumns)
        {
            var numericStats = new Dictionary<string, object?>();
            foreach (var column in numericColumns)
            {
                var values = rows.Select(row => ToNumber(row.GetValueOrDefault(column)))
                    .Where(value => value.HasValue).Select(value => value!.Value).ToList();
                if (values.Count == 0) continue;

                numericStats[column] = new Dictionary<string, object?>
                {
                    ["count"] = values.Count,
                    ["mean"] = Round(Mean(values)),
                    ["median"] = Round(Median(values)),
                    ["std"] = Round(Std(values)),
                    ["min"] = Round(values.Min()),
                    ["max"] = Round(values.Max()),
                    ["q25"] = Round(Quantile(values, 0.25)),
                    ["q75"] = Round(Quantile(values, 0.75))
                };
            }

            var categoricalStats = new Dictionary<string, object?>();
            foreach (var column in ColumnsOf(rows))
            {
                if (numericColumns.Contains(column)) continue;

                var counts = new Dictionary<string, int>();
                foreach (var row in rows)
                {
                    var value = row.GetValueOrDefault(column);
                    if (value is null) continue;
                    var key = Convert.ToString(value, CultureInfo.InvariantCulture);
                    if (string.IsNullOrEmpty(key)) continue;
                    counts[key] = counts.GetValueOrDefault(key) + 1;
                }
                if (counts.Count == 0) continue;

                var top = counts.OrderByDescending(pair => pair.Value)
                    .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                    .Take(10)
                    .ToDictionary(pair => pair.Key, pair => pair.Value);

                categoricalStats[column] = new Dictionary<string, object?>
                {
                    ["unique_count"] = counts.Count,
                    ["top_values"] = top
                };
            }

            return new Dictionary<string, object?>
            {
                ["shape"] = $"{rows.Count} rows, {ColumnsOf(rows).Count} columns",
                ["numeric_stats"] = numericStats,
                ["categorical_stats"] = categoricalStats
            };
        }

        private static Dictionary<string, object?> DetectAnomalies(List<Row> rows, List<string> numericColumns)
        {
            var anomalies = new Dictionary<string, object?>();
            var geoColumns = ColumnsOf(rows).Where(column => GeoRe.IsMatch(column)).ToList();
            var totalOutliers = 0;
            var columnsChecked = 0;

            foreach (var column in numericColumns)
            {
                var series = new List<(int Index, double Value)>();
                for (var i = 0; i < rows.Count; i++)
                {
                    var value = ToNumber(rows[i].GetValueOrDefault(column));
                    if (value.HasValue) series.Add((i, value.Value));
                }
                if (series.Count < 4) continue;
                columnsChecked++;

                var values = series.Select(entry => entry.Value).ToList();
                var q1 = Quantile(values, 0.25);
                var q3 = Quantile(values, 0.75);
                var iqr = q3 - q1;
                var lower = q1 - 1.5 * iqr;
                var upper = q3 + 1.5 * iqr;
                var average = Mean(values);
                var deviation = Math.Sqrt(values.Sum(value => Math.Pow(value - average, 2)) / values.Count);

                var flagged = series.Where(entry => entry.Value < lower || entry.Value > upper).ToList();
                if (flagged.Count == 0) continue;

                var examples = new List<Dictionary<string, object?>>();
                foreach (var entry in flagged
                             .OrderByDescending(entry => Math.Abs(deviation != 0 ? (entry.Value - average) / deviation : 0))
                             .Take(10))
                {
                    var example = new Dictionary<string, object?>
                    {
                        ["row"] = entry.Index,
                        ["value"] = Round(entry.Value),
                        ["z_score"] = deviation != 0 ? Round((entry.Value - average) / deviation) : 0
                    };
                    if (geoColumns.Count > 0)
                    {
                        var location = new Dictionary<string, string>();
                        foreach (var geoColumn in geoColumns)
                        {
                            var value = Convert.ToString(rows[entry.Index].GetValueOrDefault(geoColumn), CultureInfo.InvariantCulture);
                            if (!string.IsNullOrEmpty(value)) location[geoColumn] = value;
                        }
                        example["location"] = location;
                    }
                    examples.Add(example);
                }

                totalOutliers += flagged.Count;
                anomalies[column] = new Dictionary<string, object?>
                {
                    ["lower_fence"] = Round(lower),
                    ["upper_fence"] = Round(upper),
                    ["count"] = flagged.Count,
                    ["examples"] = examples
                };
            }

            return new Dictionary<string, object?>
            {
                ["method"] = "IQR (Tukey fences: below Q1 - 1.5*IQR or above Q3 + 1.5*IQR)",
                ["rows_checked"] = rows.Count,
                ["columns_checked"] = columnsChecked,
                ["total_outliers"] = totalOutliers,
                ["anomalies"] = anomalies
            };
        }

        private static Dictionary<string, object?> AggregateForCharting(
            List<Row> rows, List<string> numericColumns, TimeInfo timeInfo,
            List<string> categoryColumns, string language)
        {
            var result = new Dictionary<string, object?>
            {
                ["total_rows"] = rows.Count,
                ["numeric_columns"] = numericColumns,
                ["time_columns_detected"] = timeInfo.ToMap(),
                ["report_language"] = language
            };

            Dictionary<string, object?>? monthly = null;
            List<string>? chartCategories = null;

            if (timeInfo.MonthNameCol != null)
            {
                var monthName = timeInfo.MonthNameCol;
                List<string> ordered;
                if (timeInfo.MonthNumCol != null)
                {
                    var map = new Dictionary<string, double>();
                    foreach (var row in rows)
                    {
                        var name = Convert.ToString(row.GetValueOrDefault(monthName), CultureInfo.InvariantCulture) ?? "";
                        if (name.Length == 0) continue;
                        var number = ToNumber(row.GetValueOrDefault(timeInfo.MonthNumCol));
                        if (!map.ContainsKey(name) || (number.HasValue && number.Value < map[name]))
                            if (number.HasValue) map[name] = number.Value;
                    }
                    ordered = map.Keys.OrderBy(key => map[key]).ToList();
                }
                else
                {
                    var present = new HashSet<string>(rows
                        .Select(row => Convert.ToString(row.GetValueOrDefault(monthName), CultureInfo.InvariantCulture) ?? "")
                        .Where(value => value.Length > 0));
                    ordered = MonthOrder.Where(present.Contains).ToList();
                    if (ordered.Count == 0) ordered = present.OrderBy(value => value, StringComparer.Ordinal).ToList();
                }

                monthly = new Dictionary<string, object?>();
                foreach (var column in numericColumns)
                {
                    if (column == timeInfo.MonthNumCol || column == timeInfo.YearCol) continue;
                    monthly[column] = GroupAggregate(rows, monthName, column, ordered);
                }
                if (monthly.Count > 0) chartCategories = ordered;
            }
            else if (timeInfo.DateCol != null)
            {
                var dateColumn = timeInfo.DateCol;
                var validRows = new List<Row>();
                foreach (var row in rows)
                {
                    var key = ParseMonthKey(row.GetValueOrDefault(dateColumn));
                    if (key == null) continue;
                    var copy = new Row(row) { ["_chart_month"] = key };
                    validRows.Add(copy);
                }

                if (validRows.Count >= Math.Max(2, (int)(rows.Count * 0.8)))
                {
                    var ordered = validRows
                        .Select(row => Convert.ToString(row["_chart_month"], CultureInfo.InvariantCulture) ?? "")
                        .Distinct().OrderBy(value => value, StringComparer.Ordinal).ToList();
                    monthly = new Dictionary<string, object?>();
                    foreach (var column in numericColumns)
                    {
                        if (column == dateColumn) continue;
                        monthly[column] = GroupAggregate(validRows, "_chart_month", column, ordered);
                    }
                    if (monthly.Count > 0) chartCategories = ordered;
                }
            }

            if (monthly != null && monthly.Count > 0 && chartCategories != null)
            {
                result["monthly_aggregation"] = monthly;
                result["chart_categories"] = chartCategories;
                return result;
            }

            if (categoryColumns.Count > 0)
            {
                var preferred = PreferredChartColumns.Where(numericColumns.Contains).ToList();
                var priority = preferred.Concat(numericColumns.Where(column => !preferred.Contains(column))).ToList();
                var categoryAgg = new Dictionary<string, object?>();

                foreach (var categoryColumn in categoryColumns)
                {
                    var perNumeric = new Dictionary<string, object?>();
                    foreach (var numericColumn in priority)
                    {
                        var counts = new Dictionary<string, double>();
                        foreach (var row in rows)
                        {
                            var category = Convert.ToString(row.GetValueOrDefault(categoryColumn), CultureInfo.InvariantCulture) ?? "";
                            if (category.Length == 0) continue;
                            var value = ToNumber(row.GetValueOrDefault(numericColumn));
                            if (!value.HasValue) continue;
                            counts[category] = counts.GetValueOrDefault(category) + value.Value;
                        }
                        if (counts.Count == 0) continue;

                        var sorted = counts.OrderByDescending(pair => pair.Value)
                            .ThenBy(pair => pair.Key, StringComparer.Ordinal).ToList();
                        perNumeric[numericColumn] = new Dictionary<string, object?>
                        {
                            ["categories"] = sorted.Select(pair => pair.Key).ToList(),
                            ["sum"] = sorted.Select(pair => Round(pair.Value)).ToList()
                        };
                    }
                    if (perNumeric.Count > 0) categoryAgg[categoryColumn] = perNumeric;
                }

                if (categoryAgg.Count > 0) result["category_aggregation"] = categoryAgg;
            }

            return result;
        }

        private static Dictionary<string, object?> GroupAggregate(
            List<Row> rows, string groupColumn, string valueColumn, List<string> orderedGroups)
        {
            var groups = orderedGroups.Count > 0
                ? new List<string>(orderedGroups)
                : rows.Select(row => Convert.ToString(row.GetValueOrDefault(groupColumn), CultureInfo.InvariantCulture) ?? "")
                    .Where(value => value.Length > 0).Distinct()
                    .OrderBy(value => value, StringComparer.Ordinal).ToList();

            var sum = groups.ToDictionary(group => group, _ => 0.0);
            var count = groups.ToDictionary(group => group, _ => 0);

            foreach (var row in rows)
            {
                var group = Convert.ToString(row.GetValueOrDefault(groupColumn), CultureInfo.InvariantCulture) ?? "";
                if (group.Length == 0) continue;
                var value = ToNumber(row.GetValueOrDefault(valueColumn));
                if (!value.HasValue) continue;

                if (!sum.ContainsKey(group))
                {
                    sum[group] = 0;
                    count[group] = 0;
                    groups.Add(group);
                }
                sum[group] += value.Value;
                count[group]++;
            }

            return new Dictionary<string, object?>
            {
                ["categories"] = groups,
                ["sum"] = groups.Select(group => Round(sum.GetValueOrDefault(group))).ToList(),
                ["mean"] = groups.Select(group => count.GetValueOrDefault(group) > 0
                    ? Round(sum.GetValueOrDefault(group) / count.GetValueOrDefault(group)) : 0.0).ToList()
            };
        }

        // ------------------------------------------------------------- charting

        private static Dictionary<string, object?>? BuildDeterministicChart(Dictionary<string, object?> aggregated)
        {
            if (aggregated.GetValueOrDefault("monthly_aggregation") is Dictionary<string, object?> monthly && monthly.Count > 0)
            {
                var chartColumn = PickChartColumn(monthly);
                if (chartColumn != null && monthly.GetValueOrDefault(chartColumn) is Dictionary<string, object?> primary)
                {
                    var categories = primary.GetValueOrDefault("categories") as List<string> ?? new List<string>();
                    var sums = primary.GetValueOrDefault("sum") as List<double> ?? new List<double>();
                    if (categories.Count > 0)
                    {
                        var series = new List<object>();
                        foreach (var (column, data) in monthly)
                        {
                            if (data is not Dictionary<string, object?> values) continue;
                            if (values.GetValueOrDefault("sum") is not List<double> dataSum || dataSum.Count != categories.Count) continue;
                            series.Add(new Dictionary<string, object?>
                            {
                                ["name"] = column,
                                ["data"] = dataSum.Select(Round).ToList(),
                                ["type"] = "line",
                                ["smooth"] = true,
                                ["emphasis"] = new Dictionary<string, object?> { ["focus"] = "series" },
                                ["lineStyle"] = new Dictionary<string, object?> { ["width"] = 2 }
                            });
                        }
                        if (series.Count == 0) return null;

                        var average = Mean(sums);
                        var deviation = sums.Count > 0 ? Math.Sqrt(sums.Sum(value => Math.Pow(value - average, 2)) / sums.Count) : 0;
                        var markers = new List<object[]>();
                        for (var i = 0; i < sums.Count; i++)
                        {
                            var z = deviation != 0 ? (sums[i] - average) / deviation : 0;
                            if (Math.Abs(z) > 1.5) markers.Add(new object[] { i, Round(sums[i]) });
                        }
                        if (markers.Count == 0)
                            markers = sums.Select((value, index) => (index, value))
                                .OrderByDescending(pair => pair.value)
                                .Take(Math.Min(2, sums.Count))
                                .Select(pair => new object[] { pair.index, Round(pair.value) }).ToList();
                        if (markers.Count > 0)
                            series.Add(new Dictionary<string, object?>
                            {
                                ["name"] = "Anomalies",
                                ["type"] = "scatter",
                                ["data"] = markers,
                                ["symbolSize"] = 12,
                                ["itemStyle"] = new Dictionary<string, object?> { ["color"] = "#dc3545" }
                            });

                        return new Dictionary<string, object?>
                        {
                            ["title"] = new Dictionary<string, object?> { ["text"] = chartColumn, ["left"] = "center" },
                            ["tooltip"] = new Dictionary<string, object?> { ["trigger"] = "axis" },
                            ["legend"] = new Dictionary<string, object?> { ["bottom"] = 0 },
                            ["grid"] = new Dictionary<string, object?> { ["left"] = "10%", ["right"] = "10%", ["bottom"] = "15%", ["top"] = "15%", ["containLabel"] = true },
                            ["xAxis"] = new Dictionary<string, object?> { ["type"] = "category", ["boundaryGap"] = false, ["data"] = categories },
                            ["yAxis"] = new Dictionary<string, object?> { ["type"] = "value", ["scale"] = true },
                            ["series"] = series
                        };
                    }
                }
            }

            if (aggregated.GetValueOrDefault("category_aggregation") is Dictionary<string, object?> category)
            {
                foreach (var (_, perNumeric) in category)
                {
                    if (perNumeric is not Dictionary<string, object?> numericMap) continue;
                    foreach (var (numericColumn, breakdown) in numericMap)
                    {
                        if (breakdown is not Dictionary<string, object?> values) continue;
                        var categories = values.GetValueOrDefault("categories") as List<string> ?? new List<string>();
                        var sums = values.GetValueOrDefault("sum") as List<double> ?? new List<double>();
                        if (categories.Count == 0 || sums.Count == 0) continue;

                        return new Dictionary<string, object?>
                        {
                            ["title"] = new Dictionary<string, object?> { ["text"] = numericColumn, ["left"] = "center" },
                            ["tooltip"] = new Dictionary<string, object?> { ["trigger"] = "axis" },
                            ["grid"] = new Dictionary<string, object?> { ["left"] = "10%", ["right"] = "10%", ["bottom"] = "15%", ["top"] = "15%", ["containLabel"] = true },
                            ["xAxis"] = new Dictionary<string, object?> { ["type"] = "category", ["data"] = categories },
                            ["yAxis"] = new Dictionary<string, object?> { ["type"] = "value", ["scale"] = true },
                            ["series"] = new List<object>
                            {
                                new Dictionary<string, object?>
                                {
                                    ["name"] = numericColumn,
                                    ["data"] = sums.Select(Round).ToList(),
                                    ["type"] = "bar"
                                }
                            }
                        };
                    }
                }
            }

            return null;
        }

        private static string? PickChartColumn(Dictionary<string, object?> monthly)
        {
            foreach (var preferred in PreferredChartColumns)
                if (monthly.ContainsKey(preferred)) return preferred;
            foreach (var column in monthly.Keys)
                if (column is not ("Month Number" or "Year" or "Quarter")) return column;
            return null;
        }

        // ------------------------------------------------------------ narrative

        private async Task<string> BuildNarrativeAsync(
            List<Row> rows, List<string> numericColumns, Dictionary<string, object?> stats,
            Dictionary<string, object?> anomalies, Dictionary<string, object?> aggregated,
            string language, bool deep, CancellationToken cancellationToken)
        {
            if (!_llm.Configured)
                return BuildDeepNarrative(rows, numericColumns, stats, anomalies, language);

            var sampleRows = rows.Take(20).ToList();
            var system = deep
                ? "You are a senior data analyst writing a deep analysis report. " +
                  "Write the narrative and headings in the same language as the dataset's column names and text values. " +
                  "Use ONLY the supplied figures; never invent numbers. Preserve column names exactly. " +
                  "Return Markdown only (no code fences, no JSON). Include: background, key findings, trends, " +
                  "comparative analysis, anomaly interpretation, data-quality notes and concrete recommendations."
                : "You write restrained, factual data analysis reports. " +
                  "Write the narrative and headings in the same language as the dataset's column names and text values. " +
                  "Use ONLY the supplied figures; never invent, recompute or round them differently. Preserve column names. " +
                  "Return Markdown only (no code fences, no JSON). Do not output a top-level title. Use ### subsections.";

            var user =
                $"Dataset language: {language}\n" +
                $"Rows: {rows.Count}, columns: {ColumnsOf(rows).Count}\n" +
                $"Numeric columns: {(numericColumns.Count > 0 ? string.Join(", ", numericColumns) : "none")}\n\n" +
                $"Statistics:\n{JsonSerializer.Serialize(stats, JsonOptions)}\n\n" +
                $"Anomalies:\n{JsonSerializer.Serialize(anomalies, JsonOptions)}\n\n" +
                $"Aggregated data for charting:\n{JsonSerializer.Serialize(aggregated, JsonOptions)}\n\n" +
                $"Sample rows (first {sampleRows.Count}):\n{JsonSerializer.Serialize(sampleRows, JsonOptions)}";

            try
            {
                return await _llm.ChatAsync(
                    new[] { new ChatMessage("system", system), new ChatMessage("user", user) },
                    0, 2, cancellationToken, 150);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "LLM analysis failed, using deterministic report");
                return BuildDeepNarrative(rows, numericColumns, stats, anomalies, language);
            }
        }

        private static string BuildDeepNarrative(
            List<Row> rows, List<string> numericColumns, Dictionary<string, object?> stats,
            Dictionary<string, object?> anomalies, string language)
        {
            var builder = new StringBuilder();
            builder.Append($"The dataset contains **{rows.Count} rows** and **{ColumnsOf(rows).Count} columns**. ");
            builder.Append("Numeric measures: ")
                .Append(numericColumns.Count > 0
                    ? string.Join(", ", numericColumns.Select(column => $"`{column}`"))
                    : "none detected")
                .AppendLine(".");
            builder.AppendLine();

            if (numericColumns.Count > 0 && stats.GetValueOrDefault("numeric_stats") is Dictionary<string, object?> numericStats)
            {
                builder.AppendLine("### Numeric measures");
                foreach (var column in numericColumns)
                {
                    if (numericStats.GetValueOrDefault(column) is Dictionary<string, object?> value)
                        builder.AppendLine($"- **{column}**: mean {Inv(value["mean"])}, median {Inv(value["median"])}, range {Inv(value["min"])} – {Inv(value["max"])}");
                }
                builder.AppendLine();
            }

            builder.AppendLine("### Outlier review");
            if (anomalies.GetValueOrDefault("anomalies") is Dictionary<string, object?> entries && entries.Count > 0)
            {
                foreach (var (column, value) in entries)
                {
                    if (value is Dictionary<string, object?> detail)
                        builder.AppendLine($"- **{column}**: {detail["count"]} value(s) outside the IQR fences ({Inv(detail["lower_fence"])} … {Inv(detail["upper_fence"])}).");
                }
            }
            else
            {
                builder.AppendLine("No IQR outliers were detected.");
            }
            builder.AppendLine();

            builder.AppendLine("### Data quality");
            builder.AppendLine("Missing values were filled with 0, identifier columns were excluded from chart measures, and the chart uses pre-aggregated values so every plotted number is traceable to the uploaded data.");
            builder.AppendLine();
            builder.AppendLine($"Report language: {language}. All figures above were computed deterministically from the uploaded file.");
            return builder.ToString();
        }

        // ---------------------------------------------------------------- report

        private static string BuildHtmlReport(
            string title, string markdown, Dictionary<string, object?>? chart,
            Dictionary<string, object?> stats, Dictionary<string, object?> anomalies)
        {
            var chartJson = JsonSerializer.Serialize(chart ?? new Dictionary<string, object?>(), JsonOptions)
                .Replace("<", "\\u003c");
            var body = MarkdownToHtml(markdown);

            return "<!doctype html>\n" +
                   "<html lang=\"en\">\n<head>\n" +
                   "<meta charset=\"utf-8\" />\n" +
                   "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" />\n" +
                   $"<title>{EscapeHtml(title)}</title>\n" +
                   "<script src=\"https://cdn.jsdelivr.net/npm/echarts@5.5.0/dist/echarts.min.js\"></script>\n" +
                   "<style>\n" +
                   "  :root { color-scheme: light; }\n" +
                   "  body { margin: 0; padding: 24px; font-family: system-ui, -apple-system, 'Segoe UI', Roboto, sans-serif; color: #212529; background: #fff; }\n" +
                   "  h1 { font-size: 1.7rem; margin: 0 0 1rem; }\n" +
                   "  h2 { font-size: 1.35rem; margin: 1.6rem 0 .6rem; border-bottom: 1px solid #dee2e6; padding-bottom: .25rem; }\n" +
                   "  h3 { font-size: 1.1rem; margin: 1.2rem 0 .5rem; }\n" +
                   "  p, li { line-height: 1.55; }\n" +
                   "  code { background: #f1f3f5; border-radius: 4px; padding: .1rem .3rem; }\n" +
                   "  pre { background: #212529; color: #f8f9fa; padding: .75rem; border-radius: 6px; overflow-x: auto; }\n" +
                   "  pre code { background: transparent; color: inherit; padding: 0; }\n" +
                   "  table { border-collapse: collapse; width: 100%; margin: .75rem 0; font-size: .9rem; }\n" +
                   "  th, td { border: 1px solid #dee2e6; padding: .35rem .5rem; text-align: left; }\n" +
                   "  th { background: #f8f9fa; }\n" +
                   "  blockquote { border-left: 3px solid #adb5bd; margin: .75rem 0; padding: .25rem .75rem; color: #495057; }\n" +
                   "  #chart { width: 100%; height: 430px; margin: 1rem 0 1.5rem; }\n" +
                   "  .muted { color: #6c757d; font-size: .9rem; }\n" +
                   "</style>\n</head>\n<body>\n" +
                   $"<h1>{EscapeHtml(title)}</h1>\n" +
                   (chart != null ? "<div id=\"chart\"></div>\n" : "<p class=\"muted\">No chart could be produced from this dataset.</p>\n") +
                   body + "\n" +
                   "<h2>Numeric summaries</h2>\n" + StatisticRows(stats) + "\n" +
                   "<h2>Anomalies</h2>\n" + AnomalySection(anomalies) + "\n" +
                   "<script>\n" +
                   "  (function () {\n" +
                   $"    var option = {chartJson};\n" +
                   "    if (!option || !option.series || !window.echarts) return;\n" +
                   "    var node = document.getElementById('chart');\n" +
                   "    if (!node) return;\n" +
                   "    var chart = echarts.init(node);\n" +
                   "    chart.setOption(option);\n" +
                   "    window.addEventListener('resize', function () { chart.resize(); });\n" +
                   "  })();\n" +
                   "</script>\n</body>\n</html>";
        }

        private static string StatisticRows(Dictionary<string, object?> stats)
        {
            if (stats.GetValueOrDefault("numeric_stats") is not Dictionary<string, object?> numericStats || numericStats.Count == 0)
                return string.Empty;

            var builder = new StringBuilder("<tr><th>Column</th><th>Count</th><th>Mean</th><th>Median</th><th>Min</th><th>Max</th></tr>");
            foreach (var (column, value) in numericStats)
            {
                if (value is not Dictionary<string, object?> detail) continue;
                builder.Append($"<tr><td>{EscapeHtml(column)}</td><td>{detail["count"]}</td><td>{Inv(detail["mean"])}</td><td>{Inv(detail["median"])}</td><td>{Inv(detail["min"])}</td><td>{Inv(detail["max"])}</td></tr>");
            }
            return $"<table>{builder}</table>";
        }

        private static string AnomalySection(Dictionary<string, object?> anomalies)
        {
            if (anomalies.GetValueOrDefault("anomalies") is not Dictionary<string, object?> entries || entries.Count == 0)
                return "<p>No outliers were detected by the IQR method.</p>";

            var builder = new StringBuilder();
            foreach (var (column, value) in entries)
            {
                if (value is not Dictionary<string, object?> detail) continue;
                builder.Append($"<h3>{EscapeHtml(column)}</h3><p>IQR fences: {Inv(detail["lower_fence"])} … {Inv(detail["upper_fence"])}. Detected {detail["count"]} outlier value(s).</p><ul>");
                if (detail.GetValueOrDefault("examples") is List<Dictionary<string, object?>> examples)
                {
                    foreach (var example in examples)
                    {
                        var location = example.GetValueOrDefault("location") is Dictionary<string, string> map && map.Count > 0
                            ? $", {EscapeHtml(JsonSerializer.Serialize(map))}"
                            : string.Empty;
                        builder.Append($"<li>row {example["row"]}: <strong>{EscapeHtml(Convert.ToString(example["value"], CultureInfo.InvariantCulture) ?? string.Empty)}</strong> (z={example["z_score"]}{location})</li>");
                    }
                }
                builder.Append("</ul>");
            }
            return builder.ToString();
        }

        // ------------------------------------------------------------- utilities

        private static string MarkdownToHtml(string markdown)
        {
            var builder = new StringBuilder();
            var inList = false;

            void CloseList()
            {
                if (!inList) return;
                builder.AppendLine("</ul>");
                inList = false;
            }

            var lines = markdown.Replace("\r\n", "\n").Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index].TrimEnd();

                if (line.TrimStart().StartsWith('|'))
                {
                    CloseList();
                    var table = new List<string> { line.Trim() };
                    while (index + 1 < lines.Length && lines[index + 1].TrimStart().StartsWith('|'))
                    {
                        index++;
                        table.Add(lines[index].Trim());
                    }
                    builder.AppendLine(RenderTable(table));
                    continue;
                }

                if (line.StartsWith("### ")) { CloseList(); builder.Append("<h3>").Append(Inline(line[4..])).AppendLine("</h3>"); }
                else if (line.StartsWith("## ")) { CloseList(); builder.Append("<h2>").Append(Inline(line[3..])).AppendLine("</h2>"); }
                else if (line.StartsWith("# ")) { CloseList(); builder.Append("<h1>").Append(Inline(line[2..])).AppendLine("</h1>"); }
                else if (line.StartsWith("- ") || line.StartsWith("* ") || line.StartsWith("+ "))
                {
                    if (!inList) { builder.AppendLine("<ul>"); inList = true; }
                    builder.Append("<li>").Append(Inline(line[2..])).AppendLine("</li>");
                }
                else if (line.Trim().Length == 0) { CloseList(); builder.AppendLine(); }
                else { CloseList(); builder.Append("<p>").Append(Inline(line)).AppendLine("</p>"); }
            }

            CloseList();
            return builder.ToString();
        }

        /// <summary>
        /// Renders the pipe-table syntax the LLM emits (with an optional
        /// |---|---| separator row) as a real HTML table.
        /// </summary>
        private static string RenderTable(IReadOnlyList<string> lines)
        {
            static List<string> Cells(string row) =>
                row.Trim().Trim('|').Split('|').Select(cell => cell.Trim()).ToList();

            var separatorIndex = -1;
            for (var i = 1; i < lines.Count; i++)
            {
                var cells = Cells(lines[i]);
                if (cells.Count > 0 && cells.All(cell => Regex.IsMatch(cell, @"^:?-{1,}:?$")))
                {
                    separatorIndex = i;
                    break;
                }
            }

            var builder = new StringBuilder("<table>");
            var bodyStart = 0;

            if (separatorIndex > 0)
            {
                builder.Append("<thead><tr>");
                foreach (var cell in Cells(lines[separatorIndex - 1]))
                    builder.Append("<th>").Append(Inline(cell)).Append("</th>");
                builder.Append("</tr></thead>");
                bodyStart = separatorIndex + 1;
            }

            builder.Append("<tbody>");
            for (var i = bodyStart; i < lines.Count; i++)
            {
                if (i == separatorIndex) continue;
                builder.Append("<tr>");
                foreach (var cell in Cells(lines[i]))
                    builder.Append("<td>").Append(Inline(cell)).Append("</td>");
                builder.Append("</tr>");
            }
            builder.Append("</tbody></table>");
            return builder.ToString();
        }

        private static string Inline(string text)
        {
            var escaped = EscapeHtml(text);
            escaped = Regex.Replace(escaped, @"\*\*(.+?)\*\*", "<strong>$1</strong>");
            escaped = Regex.Replace(escaped, @"`(.+?)`", "<code>$1</code>");
            escaped = Regex.Replace(escaped, @"(?<!\*)\*(?!\*)(.+?)(?<!\*)\*(?!\*)", "<em>$1</em>");
            return escaped;
        }

        private static string EscapeHtml(string value) =>
            (value ?? string.Empty)
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;")
                .Replace("\"", "&quot;");

        /// <summary>
        /// Formats numbers for the report using the invariant culture so the
        /// output does not depend on the server's locale (e.g. 681,47 vs 681.47).
        /// </summary>
        private static string Inv(object? value) => value switch
        {
            null => string.Empty,
            double d => d.ToString("0.##", CultureInfo.InvariantCulture),
            float f => f.ToString("0.##", CultureInfo.InvariantCulture),
            decimal m => m.ToString("0.##", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };

        private static double? ToNumber(object? value)
        {
            switch (value)
            {
                case null: return null;
                case double d: return double.IsFinite(d) ? d : null;
                case float f: return double.IsFinite(f) ? f : null;
                case int i: return i;
                case long l: return l;
                case decimal m: return (double)m;
                case bool: return null;
                case DateTime: return null;
                case string s:
                    var text = s.Trim().Replace(",", "");
                    if (text.Length == 0) return null;
                    return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;
                default:
                    return double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed) ? parsed : null;
            }
        }

        private static string? ParseMonthKey(object? value)
        {
            if (value is null) return null;
            if (value is DateTime date) return date.ToString("yyyy-MM", CultureInfo.InvariantCulture);

            var text = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(text)) return null;

            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                return parsed.ToString("yyyy-MM", CultureInfo.InvariantCulture);

            return null;
        }

        private static double Round(double value, int digits = 2)
        {
            if (!double.IsFinite(value)) return 0;
            return Math.Round(value, digits, MidpointRounding.AwayFromZero);
        }

        private static double Mean(double[] values) => values.Length > 0 ? values.Average() : double.NaN;

        private static double Mean(List<double> values) => values.Count > 0 ? values.Average() : double.NaN;

        private static double Median(List<double> values)
        {
            if (values.Count == 0) return double.NaN;
            var sorted = values.OrderBy(value => value).ToList();
            var middle = sorted.Count / 2;
            return sorted.Count % 2 == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
        }

        private static double Std(List<double> values)
        {
            if (values.Count < 2) return double.NaN;
            var average = values.Average();
            return Math.Sqrt(values.Sum(value => Math.Pow(value - average, 2)) / (values.Count - 1));
        }

        private static double Quantile(List<double> values, double q)
        {
            if (values.Count == 0) return double.NaN;
            var sorted = values.OrderBy(value => value).ToList();
            var position = (sorted.Count - 1) * q;
            var baseIndex = (int)Math.Floor(position);
            var rest = position - baseIndex;
            if (baseIndex + 1 < sorted.Count)
                return sorted[baseIndex] + rest * (sorted[baseIndex + 1] - sorted[baseIndex]);
            return sorted[baseIndex];
        }
    }
}
