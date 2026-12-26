using System.Text;
using System.Text.RegularExpressions;

namespace aspnet_postgres_ai.Services
{
    /// <summary>
    /// Shared access to the dated backend log files under <c>logs/</c>
    /// (<c>&lt;YYYY-MM-DD&gt;.log</c>). Used by the file logger, the API I/O
    /// middleware and the Logs controller.
    /// </summary>
    public sealed class LogFileStore
    {
        private static readonly Regex LogNameRegex = new(@"^\d{4}-\d{2}-\d{2}\.log$", RegexOptions.Compiled);

        public string LogDirectory { get; }

        public LogFileStore(IHostEnvironment environment)
            : this(environment.ContentRootPath)
        {
        }

        public LogFileStore(string rootPath)
        {
            LogDirectory = Path.GetFullPath(Path.Combine(rootPath, "logs"));
            Directory.CreateDirectory(LogDirectory);
        }

        public string CurrentLogName() => $"{DateTime.Today:yyyy-MM-dd}.log";

        public static bool IsValidLogName(string name) => LogNameRegex.IsMatch(name);

        /// <summary>
        /// Map a client-supplied log name to a path inside <see cref="LogDirectory"/>.
        /// Only <c>YYYY-MM-DD.log</c> names are accepted so the parameter can never
        /// escape the log directory.
        /// </summary>
        public string ResolveLogPath(string? name)
        {
            var value = (name ?? string.Empty).Trim();
            if (value.Length == 0 || value == "current")
            {
                value = CurrentLogName();
            }

            if (!LogNameRegex.IsMatch(value))
            {
                throw new ArgumentException("Invalid log file name");
            }

            var path = Path.GetFullPath(Path.Combine(LogDirectory, value));
            var parent = Path.GetDirectoryName(path);
            if (!string.Equals(parent, LogDirectory, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Invalid log file name");
            }

            return path;
        }

        /// <summary>
        /// Return the last <paramref name="count"/> lines of a file without reading
        /// the whole file into memory.
        /// </summary>
        public static List<string> TailLines(string path, int count)
        {
            var result = new List<string>();
            if (count <= 0 || !File.Exists(path))
            {
                return result;
            }

            const int blockSize = 8192;
            var blocks = new List<byte[]>();
            long position;
            int newlines = 0;

            try
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);

                position = stream.Length;
                while (position > 0 && newlines <= count)
                {
                    var step = (int)Math.Min(blockSize, position);
                    position -= step;
                    stream.Seek(position, SeekOrigin.Begin);
                    var buffer = new byte[step];
                    var read = 0;
                    while (read < step)
                    {
                        var n = stream.Read(buffer, read, step - read);
                        if (n == 0)
                        {
                            break;
                        }
                        read += n;
                    }

                    foreach (var b in buffer)
                    {
                        if (b == (byte)'\n')
                        {
                            newlines++;
                        }
                    }

                    blocks.Add(buffer);
                }
            }
            catch (IOException)
            {
                return result;
            }
            catch (UnauthorizedAccessException)
            {
                return result;
            }

            var total = blocks.Sum(b => b.Length);
            var data = new byte[total];
            var offset = 0;
            for (var i = blocks.Count - 1; i >= 0; i--)
            {
                Buffer.BlockCopy(blocks[i], 0, data, offset, blocks[i].Length);
                offset += blocks[i].Length;
            }

            var text = Encoding.UTF8.GetString(data);
            if (text.Length == 0)
            {
                return result;
            }

            var lines = text.Split('\n')
                .Select(line => line.EndsWith('\r') ? line[..^1] : line)
                .ToList();
            if (lines.Count > 0 && lines[^1].Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }

            if (lines.Count > count)
            {
                lines = lines.GetRange(lines.Count - count, count);
            }

            return lines;
        }
    }
}
