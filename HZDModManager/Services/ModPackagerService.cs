using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading.Tasks;
using HZDModManager.Models;

namespace HZDModManager.Services
{
    public class ModPackagerService
    {
        public async Task PackageModAsync(
            ModInfoManifest manifest,
            IEnumerable<string> modFiles,
            string? coverImagePath,
            string outputArchivePath)
        {
            FileSystemSafety.DeleteFile(outputArchivePath);

            using var archive = ZipFile.Open(outputArchivePath, ZipArchiveMode.Create);

            string json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
            var manifestEntry = archive.CreateEntry("modinfo.json");
            using (var writer = new StreamWriter(manifestEntry.Open()))
            {
                await writer.WriteAsync(json);
            }

            if (!string.IsNullOrWhiteSpace(coverImagePath) && File.Exists(coverImagePath))
            {
                string ext = Path.GetExtension(coverImagePath);
                archive.CreateEntryFromFile(coverImagePath, $"cover{ext}");
            }

            foreach (string filePath in modFiles)
            {
                if (File.Exists(filePath))
                {
                    archive.CreateEntryFromFile(filePath, Path.GetFileName(filePath));
                }
            }
        }
    }
}