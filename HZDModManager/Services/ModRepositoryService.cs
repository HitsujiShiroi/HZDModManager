using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using HZDModManager.Models;

namespace HZDModManager.Services
{
    public class ManagerConfig
    {
        public string? GameRootPath { get; set; }
        public string ActiveTheme { get; set; } = "Focus"; // "Focus" o "Cauldron"
        public string Language { get; set; } = "es";
        public string? NexusApiKey { get; set; }
        public double MusicVolume { get; set; } = 0.30;
        public double SfxVolume { get; set; } = 0.55;
        public bool MinimizeOnGameLaunch { get; set; }
    }

    public class ModRepositoryService
    {
        private readonly string _dataDir = Path.Combine(AppContext.BaseDirectory, "Data");
        private string ModsDbPath => Path.Combine(_dataDir, "mods.json");
        private string ConfigPath => Path.Combine(_dataDir, "config.json");

        public async Task<ManagerConfig> LoadConfigAsync()
        {
            Directory.CreateDirectory(_dataDir);
            if (!File.Exists(ConfigPath))
            {
                var defaultConfig = new ManagerConfig { GameRootPath = await Task.Run(GameLocator.FindGameInstallation) };
                await SaveConfigAsync(defaultConfig);
                return defaultConfig;
            }

            string json = await File.ReadAllTextAsync(ConfigPath);
            return JsonSerializer.Deserialize<ManagerConfig>(json) ?? new ManagerConfig();
        }

        public async Task SaveConfigAsync(ManagerConfig config)
        {
            Directory.CreateDirectory(_dataDir);
            string json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
            await WriteAtomicallyAsync(ConfigPath, json);
        }

        public async Task<List<ModEntry>> LoadModsAsync()
        {
            Directory.CreateDirectory(_dataDir);
            if (!File.Exists(ModsDbPath)) return new List<ModEntry>();

            string json = await File.ReadAllTextAsync(ModsDbPath);
            return JsonSerializer.Deserialize<List<ModEntry>>(json) ?? new List<ModEntry>();
        }

        public async Task SaveModsAsync(IEnumerable<ModEntry> mods)
        {
            Directory.CreateDirectory(_dataDir);
            string json = JsonSerializer.Serialize(mods, new JsonSerializerOptions { WriteIndented = true });
            await WriteAtomicallyAsync(ModsDbPath, json);
        }

        public async Task SaveModMetadataAsync(ModEntry mod)
        {
            string modsRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Data", "Mods"))
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string repositoryFolder = Path.GetFullPath(mod.RepositoryFolder);
            if (!repositoryFolder.StartsWith(modsRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("La carpeta del mod está fuera de la biblioteca interna.");

            var manifest = new ModInfoManifest
            {
                Name = mod.DisplayName,
                Author = mod.Author,
                Version = mod.Version,
                Category = mod.Category.ToString(),
                Description = mod.Notes,
                NexusModId = mod.NexusInfo?.ModId,
                NexusFileId = mod.NexusInfo?.FileId > 0 ? mod.NexusInfo.FileId : null,
                IncompatibleWith = mod.IncompatibleWith,
                IsIncompatible = mod.IsIncompatible
            };
            string json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
            await WriteAtomicallyAsync(Path.Combine(repositoryFolder, "modinfo.json"), json);
        }

        private static async Task WriteAtomicallyAsync(string path, string content)
        {
            string temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllTextAsync(temporaryPath, content);
                File.Move(temporaryPath, path, overwrite: true);
            }
            finally
            {
                FileSystemSafety.DeleteFile(temporaryPath);
            }
        }

        public bool IsMusicMuted { get; set; } = false;
        public bool IsSfxMuted { get; set; } = false;
    }
}