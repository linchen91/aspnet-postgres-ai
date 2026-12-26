using System.Globalization;
using System.Text;

namespace aspnet_postgres_ai.Services
{
    /// <summary>
    /// Writes ILogger output to <c>logs/&lt;YYYY-MM-DD&gt;.log</c> in the same line
    /// shapes the Python reference app produces:
    ///
    ///   API I/O : 2026-12-20 10:00:00,123 | GET /api/users - 200 (12 ms) | reqCT=... | ...
    ///   logging : 2026-12-20 10:00:00,123 | INFO Category: message
    ///
    /// The <c>api-io</c> category writes the already-formatted API I/O line, every
    /// other category is prefixed with its level and category name.
    /// </summary>
    public sealed class DailyFileLoggerProvider : ILoggerProvider
    {
        private const string ApiIoCategory = "api-io";
        private readonly LogFileStore _store;
        private readonly object _gate = new();
        private StreamWriter? _writer;
        private DateTime _day;

        public DailyFileLoggerProvider(LogFileStore store)
        {
            _store = store;
        }

        public ILogger CreateLogger(string categoryName) => new DailyFileLogger(this, categoryName);

        internal void WriteLine(string line)
        {
            lock (_gate)
            {
                var today = DateTime.Today;
                if (_writer is null || today != _day)
                {
                    OpenForDay(today);
                }

                try
                {
                    _writer!.WriteLine(line);
                }
                catch (IOException)
                {
                    // Never let a logging failure take down the request pipeline.
                }
            }
        }

        internal static string Timestamp(DateTime value) =>
            value.ToString("yyyy-MM-dd HH:mm:ss,fff", CultureInfo.InvariantCulture);

        internal static string LevelName(LogLevel level) => level switch
        {
            LogLevel.Trace => "DEBUG",
            LogLevel.Debug => "DEBUG",
            LogLevel.Information => "INFO",
            LogLevel.Warning => "WARNING",
            LogLevel.Error => "ERROR",
            LogLevel.Critical => "CRITICAL",
            _ => "INFO",
        };

        private void OpenForDay(DateTime day)
        {
            try
            {
                _writer?.Dispose();
            }
            catch (IOException)
            {
                // ignore
            }

            Directory.CreateDirectory(_store.LogDirectory);
            var path = Path.Combine(_store.LogDirectory, $"{day:yyyy-MM-dd}.log");
            var stream = new FileStream(
                path,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete);
            _writer = new StreamWriter(stream, new UTF8Encoding(false))
            {
                AutoFlush = true,
                NewLine = "\n",
            };
            _day = day;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                try
                {
                    _writer?.Dispose();
                }
                catch (IOException)
                {
                    // ignore
                }
                _writer = null;
            }
        }

        private sealed class DailyFileLogger : ILogger
        {
            private readonly DailyFileLoggerProvider _provider;
            private readonly string _category;

            public DailyFileLogger(DailyFileLoggerProvider provider, string category)
            {
                _provider = provider;
                _category = category;
            }

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) =>
                logLevel != LogLevel.None && logLevel != LogLevel.Trace;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel))
                {
                    return;
                }

                // EF Core command logs are console-only noise (the Python app excludes
                // sqlalchemy.engine for the same reason).
                if (_category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal))
                {
                    return;
                }

                var message = formatter(state, exception);
                var time = Timestamp(DateTime.Now);
                string line;
                if (_category == ApiIoCategory)
                {
                    line = $"{time} | {message}";
                }
                else
                {
                    line = $"{time} | {LevelName(logLevel)} {_category}: {message}";
                }

                if (exception is not null)
                {
                    line += $"\n{exception}";
                }

                _provider.WriteLine(line);
            }
        }
    }
}
