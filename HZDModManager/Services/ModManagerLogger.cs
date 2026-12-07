using System;
using System.IO;
using System.Text;

namespace HZDModManager.Services
{
    public static class ModManagerLogger
    {
        private static readonly object SyncRoot = new();
        private static readonly string LogPath = Path.Combine(AppContext.BaseDirectory, "Data", "modmanager.log");

        public static void LogError(string operation, Exception exception)
        {
            ArgumentNullException.ThrowIfNull(exception);
            Write($"ERROR [{operation}]{Environment.NewLine}{exception}");
        }

        public static void LogWarning(string operation, string message) =>
            Write($"WARN [{operation}] {message}");

        private static void Write(string message)
        {
            try
            {
                lock (SyncRoot)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                    File.AppendAllText(LogPath,
                        $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} {message}{Environment.NewLine}",
                        Encoding.UTF8);
                }
            }
            catch (IOException)
            {
                // Logging must not hide the original operation failure.
            }
            catch (UnauthorizedAccessException)
            {
                // Logging must not hide the original operation failure.
            }
        }
    }
}
