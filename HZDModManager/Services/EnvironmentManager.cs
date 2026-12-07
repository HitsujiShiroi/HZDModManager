using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using HZDTools.Core;

namespace HZDModManager.Services
{
    public class EnvironmentManager
    {
        public string DocumentsBasePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Horizon Zero Dawn");

        public string SavedGameRoot => Path.Combine(DocumentsBasePath, "Saved Game");
        public string GraphicsIniPath => Path.Combine(SavedGameRoot, "profile", "GraphicsOptions.ini");

        public bool ClearShaderCache(string gameRootPath, bool createBackup = true)
        {
            string cacheDirectory = Path.Combine(gameRootPath, "LocalCacheDX12");
            if (!Directory.Exists(cacheDirectory)) return false;

            string[] cacheFiles = Directory.GetFiles(cacheDirectory, "*", SearchOption.AllDirectories)
                .Where(path => IsShaderCacheFile(Path.GetFileName(path)))
                .Where(path => !VanillaGuard.IsProtectedFile(path) ||
                               Path.GetFileName(path).Equals("PSOCache.bin", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (cacheFiles.Length == 0) return false;

            string? backupDirectory = null;
            if (createBackup)
            {
                backupDirectory = Path.Combine(AppContext.BaseDirectory, "Data", "Backups_Shaders",
                    DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
                Directory.CreateDirectory(backupDirectory);
            }

            foreach (string cacheFile in cacheFiles)
            {
                if (backupDirectory != null)
                {
                    string relativePath = Path.GetRelativePath(cacheDirectory, cacheFile);
                    string backupFile = Path.Combine(backupDirectory, relativePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(backupFile)!);
                    File.Copy(cacheFile, backupFile, overwrite: false);
                }

                FileSystemSafety.DeleteFile(cacheFile);
            }

            return true;
        }

        private static bool IsShaderCacheFile(string fileName) =>
            fileName.Equals("PSOCache.bin", StringComparison.OrdinalIgnoreCase) ||
            (fileName.StartsWith("PSOCache", StringComparison.OrdinalIgnoreCase) &&
             fileName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)) ||
            fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

        public async Task<string?> BackupActiveSaveProfileAsync()
        {
            if (!Directory.Exists(SavedGameRoot)) return null;

            var activeProfileDir = Directory.GetDirectories(SavedGameRoot)
                .OrderByDescending(Directory.GetLastWriteTime)
                .FirstOrDefault();

            if (activeProfileDir == null) return null;

            string backupFolder = Path.Combine(AppContext.BaseDirectory, "Data", "Backups_Saves");
            Directory.CreateDirectory(backupFolder);

            string folderName = Path.GetFileName(activeProfileDir);
            string zipPath = Path.Combine(backupFolder, $"SaveBackup_{folderName}_{DateTime.Now:yyyyMMdd_HHmmss}.zip");

            await Task.Run(() => ZipFile.CreateFromDirectory(activeProfileDir, zipPath, CompressionLevel.Fastest, true));
            return zipPath;
        }

        public string? ReadIniSetting(string key)
        {
            if (!File.Exists(GraphicsIniPath)) return null;
            string content = File.ReadAllText(GraphicsIniPath);
            var match = Regex.Match(content, $@"^{Regex.Escape(key)}\s*=\s*(.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value.Trim() : null;
        }

        public void WriteIniSetting(string key, string value)
        {
            if (!File.Exists(GraphicsIniPath)) return;
            string content = File.ReadAllText(GraphicsIniPath);
            string pattern = $@"^{Regex.Escape(key)}\s*=\s*.+$";

            if (Regex.IsMatch(content, pattern, RegexOptions.Multiline | RegexOptions.IgnoreCase))
            {
                content = Regex.Replace(content, pattern, $"{key} = {value}", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            }
            else
            {
                content += $"{Environment.NewLine}{key} = {value}";
            }

            File.WriteAllText(GraphicsIniPath, content);
        }
    }
}