using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using HZDModManager.Models;
using HZDTools.Core;
using SharpCompress.Archives;

namespace HZDModManager.Services
{
    public class ArchiveImporter
    {
        private readonly string _modsStorageRoot;
        private readonly DecimaBinScanner _scanner = new();

        public ArchiveImporter()
        {
            _modsStorageRoot = Path.Combine(AppContext.BaseDirectory, "Data", "Mods");
            Directory.CreateDirectory(_modsStorageRoot);
        }

        public static bool TryDetectNumberedBinVariations(ModEntry mod)
        {
            if (mod.Variations.Count > 1 || mod.Files.Any(file => !string.IsNullOrWhiteSpace(file.VariationName)) ||
                string.IsNullOrWhiteSpace(mod.RepositoryFolder) || !Directory.Exists(mod.RepositoryFolder))
                return false;

            var sourcePaths = mod.Files
                .Where(file => file.Target == InstallTarget.PackedDx12)
                .Select(file => Path.GetFullPath(Path.Combine(mod.RepositoryFolder, file.RelativeSourcePath)))
                .ToList();
            Dictionary<string, string> variationByPath = DetectNumberedBinVariations(sourcePaths);
            List<string> variationNames = variationByPath.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (variationNames.Count < 2)
                return false;

            foreach (ModFileEntry file in mod.Files)
            {
                string sourcePath = Path.GetFullPath(Path.Combine(mod.RepositoryFolder, file.RelativeSourcePath));
                if (variationByPath.TryGetValue(sourcePath, out string? variationName))
                    file.VariationName = variationName;
            }

            mod.Variations = variationNames.Select(name => new ModVariation
            {
                Name = name,
                PreviewImagePath = mod.CoverImagePath
            }).ToList();
            mod.Variations = mod.Variations
                .OrderBy(GetVariationSortOrder)
                .ThenBy(variation => variation.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            mod.SelectedVariationName = mod.Variations[0].Name;
            return true;
        }

        public async Task<List<ModEntry>> ImportFolderFilesAsync(string folderPath, int nextLoadOrder,
            IProgress<string>? progress = null)
        {
            if (!Directory.Exists(folderPath))
                throw new DirectoryNotFoundException($"No se encontró la carpeta seleccionada: {folderPath}");

            string[] candidateFiles = await Task.Run(() => Directory.GetFiles(folderPath, "*", SearchOption.AllDirectories)
                .Where(IsSupportedFolderImportFile)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray());
            string[] looseBins = candidateFiles
                .Where(path => Path.GetExtension(path).Equals(".bin", StringComparison.OrdinalIgnoreCase))
                .Where(path => ValidateImportBin(path, Path.GetFileNameWithoutExtension(path), progress))
                .ToArray();
            string[] archives = candidateFiles
                .Where(path => !Path.GetExtension(path).Equals(".bin", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            var importedMods = new List<ModEntry>();
            try
            {
                foreach (BinImportGroup group in GroupLooseBinFiles(folderPath, looseBins))
                {
                    string? temporaryArchive = null;
                    try
                    {
                        string temporaryDirectory = Path.Combine(Path.GetTempPath(), "HZDModManager_Imports");
                        Directory.CreateDirectory(temporaryDirectory);
                        temporaryArchive = Path.Combine(temporaryDirectory, $"{Guid.NewGuid():N}.zip");
                        await Task.Run(() =>
                        {
                            using var archive = ZipFile.Open(temporaryArchive, ZipArchiveMode.Create);
                            foreach (string binPath in group.Files)
                            {
                                string entryName = Path.GetRelativePath(folderPath, binPath);
                                archive.CreateEntryFromFile(binPath, entryName, CompressionLevel.Fastest);
                            }
                        });

                        progress?.Report($"Importando {group.DisplayName}...");
                        ModEntry importedMod = await ImportModFileAsync(temporaryArchive, nextLoadOrder + importedMods.Count, progress);
                        importedMod.DisplayName = group.DisplayName;
                        importedMods.Add(importedMod);
                    }
                    finally
                    {
                        FileSystemSafety.DeleteFile(temporaryArchive ?? string.Empty);
                    }
                }

                foreach (string archivePath in archives)
                {
                    progress?.Report($"Importando {Path.GetFileName(archivePath)}...");
                    importedMods.Add(await ImportModFileAsync(archivePath, nextLoadOrder + importedMods.Count, progress));
                }

                if (importedMods.Count == 0)
                    throw new InvalidDataException("La carpeta no contiene archivos .bin ni paquetes de mods compatibles.");

                return importedMods;
            }
            catch
            {
                foreach (ModEntry mod in importedMods)
                    DeleteRepositoryFolder(mod.RepositoryFolder);
                throw;
            }
        }

        public async Task<List<ModEntry>> ImportSelectedFilesAsync(IEnumerable<string> sourcePaths, int nextLoadOrder,
            IProgress<string>? progress = null)
        {
            string[] paths = sourcePaths
                .Where(File.Exists)
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            string[] looseBins = paths
                .Where(path => Path.GetExtension(path).Equals(".bin", StringComparison.OrdinalIgnoreCase) &&
                               !VanillaGuard.IsProtectedFile(Path.GetFileName(path)) &&
                               !VanillaGuard.IsIgnoredByModManager(Path.GetFileName(path)))
                .Where(path => ValidateImportBin(path, Path.GetFileNameWithoutExtension(path), progress))
                .ToArray();
            string[] archives = paths
                .Where(path => Path.GetExtension(path) is string extension &&
                               (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
                                extension.Equals(".7z", StringComparison.OrdinalIgnoreCase) ||
                                extension.Equals(".rar", StringComparison.OrdinalIgnoreCase) ||
                                extension.Equals(".hzdmod", StringComparison.OrdinalIgnoreCase)))
                .ToArray();

            var importedMods = new List<ModEntry>();
            try
            {
                foreach (IGrouping<string, string> directoryGroup in looseBins.GroupBy(
                             path => Path.GetDirectoryName(path)!, StringComparer.OrdinalIgnoreCase))
                {
                    foreach (BinImportGroup group in GroupLooseBinFiles(directoryGroup.Key, directoryGroup))
                    {
                        progress?.Report($"Importando {group.DisplayName}...");
                        ModEntry mod;
                        if (group.Files.Count == 1)
                        {
                            mod = await ImportModFileAsync(group.Files[0], nextLoadOrder + importedMods.Count, progress);
                        }
                        else
                        {
                            string temporaryDirectory = Path.Combine(Path.GetTempPath(), "HZDModManager_Imports");
                            Directory.CreateDirectory(temporaryDirectory);
                            string temporaryArchive = Path.Combine(temporaryDirectory, $"{Guid.NewGuid():N}.zip");
                            try
                            {
                                await Task.Run(() =>
                                {
                                    using var archive = ZipFile.Open(temporaryArchive, ZipArchiveMode.Create);
                                    foreach (string binPath in group.Files)
                                        archive.CreateEntryFromFile(binPath, Path.GetFileName(binPath), CompressionLevel.Fastest);
                                });
                                mod = await ImportModFileAsync(temporaryArchive, nextLoadOrder + importedMods.Count, progress);
                            }
                            finally
                            {
                                FileSystemSafety.DeleteFile(temporaryArchive);
                            }
                        }

                        mod.DisplayName = group.DisplayName;
                        importedMods.Add(mod);
                    }
                }

                foreach (string archivePath in archives)
                {
                    progress?.Report($"Importando {Path.GetFileName(archivePath)}...");
                    importedMods.Add(await ImportModFileAsync(archivePath, nextLoadOrder + importedMods.Count, progress));
                }

                if (importedMods.Count == 0)
                    throw new InvalidDataException("No se encontraron archivos de mod compatibles y seguros para importar.");

                return importedMods;
            }
            catch
            {
                foreach (ModEntry mod in importedMods)
                    DeleteRepositoryFolder(mod.RepositoryFolder);
                throw;
            }
        }

        private sealed record BinImportGroup(string DisplayName, List<string> Files);

        private static List<BinImportGroup> GroupLooseBinFiles(string folderPath, IEnumerable<string> binFiles)
        {
            var files = binFiles.ToList();
            var families = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var stemsByFamily = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                string stem = Path.GetFileNameWithoutExtension(file);
                int separatorIndex = stem.LastIndexOf('_');
                bool numbered = separatorIndex > 0 && int.TryParse(stem.AsSpan(separatorIndex + 1), out int number) && number > 0;
                string familyStem = numbered ? stem[..separatorIndex] : stem;
                string relativeDirectory = Path.GetDirectoryName(Path.GetRelativePath(folderPath, file)) ?? string.Empty;
                string familyKey = Path.Combine(relativeDirectory, familyStem);
                if (!families.TryGetValue(familyKey, out List<string>? familyFiles))
                {
                    familyFiles = new List<string>();
                    families.Add(familyKey, familyFiles);
                    stemsByFamily.Add(familyKey, familyStem);
                }
                familyFiles.Add(file);
            }

            var grouped = new List<BinImportGroup>();
            var consumed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach ((string familyKey, List<string> familyFiles) in families)
            {
                string familyStem = stemsByFamily[familyKey];
                string relativeDirectory = Path.GetDirectoryName(Path.GetRelativePath(folderPath, familyFiles[0])) ?? string.Empty;
                string expectedBase = Path.Combine(folderPath, relativeDirectory, familyStem + ".bin");
                bool hasBaseVariant = familyFiles.Contains(expectedBase, StringComparer.OrdinalIgnoreCase);
                List<string> numberedVariants = familyFiles
                    .Where(file => !file.Equals(expectedBase, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if ((hasBaseVariant && numberedVariants.Count > 0) || (!hasBaseVariant && numberedVariants.Count > 1))
                {
                    grouped.Add(new BinImportGroup(familyStem.Replace('_', ' '), familyFiles));
                    consumed.UnionWith(familyFiles);
                }
            }

            foreach (string file in files.Where(file => !consumed.Contains(file)))
                grouped.Add(new BinImportGroup(Path.GetFileNameWithoutExtension(file).Replace('_', ' '), new List<string> { file }));

            return grouped.OrderBy(group => group.Files[0], StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static bool IsSupportedFolderImportFile(string path)
        {
            string extension = Path.GetExtension(path);
            if (extension.Equals(".bin", StringComparison.OrdinalIgnoreCase))
            {
                string fileName = Path.GetFileName(path);
                return !VanillaGuard.IsProtectedFile(fileName) && !VanillaGuard.IsIgnoredByModManager(fileName);
            }

            return extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".7z", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".rar", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".hzdmod", StringComparison.OrdinalIgnoreCase);
        }

        private static bool ValidateImportBin(string filePath, string modName, IProgress<string>? progress)
        {
            if (DecimaBinIntegrityValidator.TryValidate(filePath, out string reason))
                return true;

            string warning = $"Mod '{modName}' — archivo '{Path.GetFileName(filePath)}': {reason}";
            ModManagerLogger.LogWarning("bin-integrity-import", warning);
            progress?.Report($"ADVERTENCIA .bin: {warning}");
            return false;
        }

        private void DeleteRepositoryFolder(string repositoryFolder)
        {
            string repositoryRoot = Path.GetFullPath(_modsStorageRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullPath = Path.GetFullPath(repositoryFolder);
            if (!fullPath.StartsWith(repositoryRoot, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(fullPath))
                return;

            try
            {
                FileSystemSafety.DeleteDirectory(fullPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ModManagerLogger.LogError("cleanup-folder-import", ex);
            }
        }

        public async Task<ModEntry> ImportModFileAsync(string sourceFilePath, int nextLoadOrder,
            IProgress<string>? progress = null)
        {
            string modId = Guid.NewGuid().ToString("N");
            string extractFolder = Path.Combine(_modsStorageRoot, modId);
            Directory.CreateDirectory(extractFolder);
            try
            {
                return await ImportIntoRepositoryAsync(sourceFilePath, nextLoadOrder, modId, extractFolder, progress);
            }
            catch (Exception ex)
            {
                ModManagerLogger.LogError("import-mod", ex);
                if (Directory.Exists(extractFolder))
                {
                    try { FileSystemSafety.DeleteDirectory(extractFolder); }
                    catch (Exception cleanupException) when (cleanupException is IOException or UnauthorizedAccessException)
                    {
                        ModManagerLogger.LogError("cleanup-failed-import", cleanupException);
                    }
                }
                throw;
            }
        }

        private async Task<ModEntry> ImportIntoRepositoryAsync(string sourceFilePath, int nextLoadOrder, string modId,
            string extractFolder, IProgress<string>? progress)
        {
            if (!File.Exists(sourceFilePath))
                throw new FileNotFoundException("No se encontró el archivo de mod seleccionado.", sourceFilePath);

            string ext = Path.GetExtension(sourceFilePath).ToLowerInvariant();
            string cleanName = Path.GetFileNameWithoutExtension(sourceFilePath);

            if (ext is ".bin" or ".dll" or ".ini" or ".fx")
            {
                if (ext == ".bin" && !ValidateImportBin(sourceFilePath, cleanName, progress))
                    throw new InvalidDataException($"BIN INVÁLIDO: El mod '{cleanName}' no se importó porque su archivo .bin no superó la validación.");

                string importedFilePath = Path.Combine(extractFolder, Path.GetFileName(sourceFilePath));
                File.Copy(sourceFilePath, importedFilePath, overwrite: true);
                FileSystemSafety.ClearReadOnlyAttribute(importedFilePath);
            }
            else if (ext is ".zip" or ".7z" or ".rar" or ".hzdmod")
            {
                await Task.Run(() =>
                {
                    using var archive = ArchiveFactory.OpenArchive(sourceFilePath);
                    var extractedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in archive.Entries.Where(entry => !entry.IsDirectory))
                    {
                        string archiveKey = entry.Key ?? throw new InvalidDataException("El archivo comprimido contiene una entrada sin nombre.");
                        string normalizedEntryPath = archiveKey.Replace('\\', '/');
                        if (!Path.GetExtension(normalizedEntryPath).Equals(".bin", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (Path.IsPathRooted(normalizedEntryPath) || normalizedEntryPath.Split('/').Any(segment => segment is "." or ".."))
                            throw new InvalidDataException($"El archivo contiene una ruta no segura: {archiveKey}");

                        string fileName = Path.GetFileName(normalizedEntryPath);
                        if (VanillaGuard.IsProtectedFile(fileName) || VanillaGuard.IsIgnoredByModManager(fileName))
                            continue;
                        if (!extractedNames.Add(fileName))
                            throw new InvalidDataException($"El archivo comprimido contiene nombres .bin duplicados al aplanar: {fileName}");

                        string destinationPath = Path.Combine(extractFolder, fileName);
                        using (Stream input = entry.OpenEntryStream())
                        using (var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            input.CopyTo(output);

                        if (!ValidateImportBin(destinationPath, cleanName, progress))
                        {
                            FileSystemSafety.DeleteFile(destinationPath);
                            continue;
                        }

                        FileSystemSafety.ClearReadOnlyAttribute(destinationPath);
                    }
                });
            }
            else
            {
                throw new NotSupportedException($"Formato de mod no compatible: {ext}");
            }

            var mod = new ModEntry
            {
                InternalId = modId,
                DisplayName = cleanName.Replace('_', ' '),
                LoadOrder = nextLoadOrder,
                RepositoryFolder = extractFolder,
                Source = ext == ".hzdmod" ? "HZDMod" : "Local"
            };

            string? manifestPath = Directory.GetFiles(extractFolder, "modinfo.json", SearchOption.AllDirectories).FirstOrDefault();
            if (manifestPath != null)
            {
                string json = await File.ReadAllTextAsync(manifestPath);
                var manifest = JsonSerializer.Deserialize<ModInfoManifest>(json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? throw new InvalidDataException("modinfo.json no contiene metadatos de mod válidos.");
                if (!string.IsNullOrWhiteSpace(manifest.Name)) mod.DisplayName = manifest.Name;
                if (!string.IsNullOrWhiteSpace(manifest.Author)) mod.Author = manifest.Author;
                if (!string.IsNullOrWhiteSpace(manifest.Version)) mod.Version = manifest.Version;
                if (!string.IsNullOrWhiteSpace(manifest.Description)) mod.Notes = manifest.Description;
                mod.IncompatibleWith = manifest.IncompatibleWith?.ToList() ?? new List<string>();
                mod.IsIncompatible = manifest.IsIncompatible;
                if (Enum.TryParse<ModCategory>(manifest.Category, true, out var cat)) mod.Category = cat;
                if (manifest.NexusModId.HasValue)
                    mod.NexusInfo = new NexusMetadata
                    {
                        ModId = manifest.NexusModId.Value,
                        FileId = manifest.NexusFileId ?? 0,
                        NexusUrl = $"https://www.nexusmods.com/horizonzerodawn/mods/{manifest.NexusModId.Value}"
                    };
            }

            // Buscar portada general
            var allImages = Directory.GetFiles(extractFolder, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                            f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                            f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))
                .ToList();

            mod.CoverImagePath = allImages.FirstOrDefault();

            // Detectar archivos y posibles carpetas de variaciones
            var payloadFiles = Directory.GetFiles(extractFolder, "*.*", SearchOption.AllDirectories)
                .Where(f => (f.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) &&
                             !VanillaGuard.IsProtectedFile(Path.GetFileName(f)) &&
                             !VanillaGuard.IsIgnoredByModManager(Path.GetFileName(f))) ||
                            f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                            f.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) ||
                            f.EndsWith(".fx", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (payloadFiles.Count == 0)
                throw new InvalidDataException("El paquete no contiene archivos de mod seguros para importar.");

            var variationFolders = payloadFiles
                .Select(f => Path.GetDirectoryName(f)!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(dir => !string.Equals(dir, extractFolder, StringComparison.OrdinalIgnoreCase))
                .ToList();

            bool hasMultipleVariations = variationFolders.Count > 1;
            Dictionary<string, string> numberedVariationMap = hasMultipleVariations
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : DetectNumberedBinVariations(payloadFiles);
            var variationMap = new Dictionary<string, ModVariation>(StringComparer.OrdinalIgnoreCase);

            if (!hasMultipleVariations)
            {
                foreach (string variationName in numberedVariationMap.Values.Distinct(StringComparer.OrdinalIgnoreCase))
                    variationMap[variationName] = new ModVariation { Name = variationName, PreviewImagePath = mod.CoverImagePath };
            }

            foreach (string file in payloadFiles)
            {
                string fileExt = Path.GetExtension(file).ToLowerInvariant();
                var target = fileExt == ".bin" ? InstallTarget.PackedDx12 : InstallTarget.GameRoot;
                string? varName = null;

                if (hasMultipleVariations)
                {
                    string dir = Path.GetDirectoryName(file)!;
                    varName = new DirectoryInfo(dir).Name;

                    if (!variationMap.ContainsKey(varName))
                    {
                        string? varImg = Directory.GetFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
                            .FirstOrDefault(i => i.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                                                 i.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase));

                        variationMap[varName] = new ModVariation
                        {
                            Name = varName,
                            PreviewImagePath = varImg ?? mod.CoverImagePath
                        };
                    }
                }
                else if (numberedVariationMap.TryGetValue(file, out string? numberedVariation))
                {
                    varName = numberedVariation;
                }

                var fileEntry = new ModFileEntry
                {
                    RelativeSourcePath = Path.GetRelativePath(extractFolder, file),
                    OriginalFileName = Path.GetFileName(file),
                    Target = target,
                    VariationName = varName,
                    IsSelected = true
                };

                if (target == InstallTarget.PackedDx12)
                {
                    fileEntry.ReferencedCorePaths = await Task.Run(() => _scanner.ExtractCorePaths(file));
                }

                mod.Files.Add(fileEntry);
            }

            if (variationMap.Count > 1)
            {
                mod.Variations = variationMap.Values
                    .OrderBy(GetVariationSortOrder)
                    .ThenBy(variation => variation.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                mod.SelectedVariationName = mod.Variations[0].Name;
            }

            if (mod.Category == ModCategory.Visual && !hasMultipleVariations)
            {
                var allCores = mod.AllCorePaths;
                if (allCores.Any(p => p.Contains("outfit", StringComparison.OrdinalIgnoreCase) || p.Contains("armor", StringComparison.OrdinalIgnoreCase)))
                    mod.Category = ModCategory.Outfit;
                else if (allCores.Any(p => p.Contains("weapon", StringComparison.OrdinalIgnoreCase) || p.Contains("combat", StringComparison.OrdinalIgnoreCase)))
                    mod.Category = ModCategory.Gameplay;
            }

            return mod;
        }

        private static int GetVariationSortOrder(ModVariation variation)
        {
            if (variation.Name.Equals("Original", StringComparison.OrdinalIgnoreCase))
                return 0;
            if (variation.Name.StartsWith("Variant ", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(variation.Name.AsSpan("Variant ".Length), out int number))
                return number;
            return int.MaxValue;
        }

        private static Dictionary<string, string> DetectNumberedBinVariations(IEnumerable<string> payloadFiles)
        {
            var binFiles = payloadFiles
                .Where(file => Path.GetExtension(file).Equals(".bin", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var binFileSet = new HashSet<string>(binFiles, StringComparer.OrdinalIgnoreCase);
            var numberedGroups = new Dictionary<string, List<(string Path, int Number, string Stem, string Directory)>>(
                StringComparer.OrdinalIgnoreCase);

            foreach (string file in binFiles)
            {
                string fileName = Path.GetFileNameWithoutExtension(file);
                int separatorIndex = fileName.LastIndexOf('_');
                if (separatorIndex <= 0 || !int.TryParse(fileName.AsSpan(separatorIndex + 1), out int number) || number < 1)
                    continue;

                string stem = fileName[..separatorIndex];
                string directory = Path.GetDirectoryName(file)!;
                string key = Path.Combine(directory, stem);
                if (!numberedGroups.TryGetValue(key, out List<(string Path, int Number, string Stem, string Directory)>? group))
                {
                    group = new List<(string Path, int Number, string Stem, string Directory)>();
                    numberedGroups.Add(key, group);
                }

                group.Add((file, number, stem, directory));
            }

            var variations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (List<(string Path, int Number, string Stem, string Directory)> group in numberedGroups.Values)
            {
                var first = group[0];
                string baseFile = Path.Combine(first.Directory, first.Stem + ".bin");
                bool hasBaseVariant = binFileSet.Contains(baseFile);
                if (!hasBaseVariant && group.Count < 2)
                    continue;

                if (hasBaseVariant)
                    variations[baseFile] = "Original";

                foreach (var numberedFile in group)
                    variations[numberedFile.Path] = $"Variant {numberedFile.Number}";
            }

            return variations;
        }
    }
}