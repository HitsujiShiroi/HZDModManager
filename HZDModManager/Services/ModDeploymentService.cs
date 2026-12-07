using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HZDModManager.Models;
using HZDTools.Core;

namespace HZDModManager.Services
{
    public sealed class ModDeploymentService
    {
        private const string ManifestFileName = "hzd_modmanager_manifest.json";
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
        private static readonly Regex ManagedPackedFileName = new(@"^(?:Patch_)?\d{3}_.+\.bin$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private readonly SemaphoreSlim _deploymentLock = new(1, 1);

        public sealed class DeploymentManifest
        {
            public DeploymentManifest() { }

            public int SchemaVersion { get; set; } = 2;
            public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
            public List<DeployedMod> Mods { get; set; } = new();
        }

        public sealed class DeployedMod
        {
            public DeployedMod() { }

            public string ModId { get; set; } = string.Empty;
            public string Name { get; set; } = string.Empty;
            public string Version { get; set; } = string.Empty;
            public string Category { get; set; } = string.Empty;
            public bool Enabled { get; set; }
            public int LoadOrder { get; set; }
            public List<string> DeployedFiles { get; set; } = new();
        }

        private sealed record FileToDeploy(string ModId, string ModName, string Version, string Category,
            int LoadOrder, string SourcePath, string TargetRelativePath);

        public sealed record DeploymentWarning(string ModName, string FileName, string Reason);

        public sealed record DeploymentResult(int DeployedFileCount, IReadOnlyList<DeploymentWarning> Warnings);

        public async Task<DeploymentResult> DeployModsAsync(string gameRootPath, IEnumerable<ModEntry> orderedMods,
            IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(orderedMods);
            List<ModEntry> mods = orderedMods.OrderBy(mod => mod.LoadOrder).ToList();
            await _deploymentLock.WaitAsync(cancellationToken);
            try
            {
                return await Task.Run(() => DeployMods(gameRootPath, mods, progress, cancellationToken), cancellationToken);
            }
            catch (Exception ex)
            {
                ModManagerLogger.LogError("deploy-mods", ex);
                throw;
            }
            finally
            {
                _deploymentLock.Release();
            }
        }

        public async Task RestoreVanillaAsync(string gameRootPath, CancellationToken cancellationToken = default)
        {
            await _deploymentLock.WaitAsync(cancellationToken);
            try
            {
                await Task.Run(() => RestoreVanilla(gameRootPath, cancellationToken), cancellationToken);
            }
            catch (Exception ex)
            {
                ModManagerLogger.LogError("restore-vanilla", ex);
                throw;
            }
            finally
            {
                _deploymentLock.Release();
            }
        }

        public async Task ClearAllManagedModsAsync(string gameRootPath, CancellationToken cancellationToken = default)
        {
            await _deploymentLock.WaitAsync(cancellationToken);
            try
            {
                await Task.Run(() => ClearAllManagedMods(gameRootPath, cancellationToken), cancellationToken);
            }
            catch (Exception ex)
            {
                ModManagerLogger.LogError("clear-all-managed-mods", ex);
                throw;
            }
            finally
            {
                _deploymentLock.Release();
            }
        }

        public async Task ApplySavedDeploymentStateAsync(string gameRootPath, IEnumerable<ModEntry> mods,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(gameRootPath) || !Directory.Exists(gameRootPath))
                return;

            DeploymentManifest manifest = await Task.Run(() => ReadManifest(gameRootPath), cancellationToken);
            if (manifest.Mods.Count == 0)
                return;

            var states = manifest.Mods.ToDictionary(mod => mod.ModId, StringComparer.OrdinalIgnoreCase);
            foreach (ModEntry mod in mods)
            {
                if (states.TryGetValue(mod.InternalId, out DeployedMod? state))
                {
                    mod.IsEnabled = state.Enabled;
                    if (state.LoadOrder > 0)
                        mod.LoadOrder = state.LoadOrder;
                }
            }
        }

        private static DeploymentResult DeployMods(string gameRootPath, IReadOnlyList<ModEntry> mods,
            IProgress<double>? progress, CancellationToken cancellationToken)
        {
            string normalizedRoot = ValidateGameDirectory(gameRootPath);
            EnsureGameIsNotRunning();

            string packedDirectory = Path.Combine(normalizedRoot, "Packed_DX12");
            string manifestPath = Path.Combine(normalizedRoot, ManifestFileName);
            DeploymentManifest previousManifest = ReadManifest(normalizedRoot);
            HashSet<string> previouslyManaged = GetManagedPaths(previousManifest, normalizedRoot);
            var warnings = new List<DeploymentWarning>();
            List<FileToDeploy> deploymentFiles = BuildDeploymentFiles(mods, warnings);
            EnsureUniqueTargets(deploymentFiles);

            foreach (FileToDeploy file in deploymentFiles)
            {
                string targetPath = ResolveSafeTarget(normalizedRoot, file.TargetRelativePath);
                VanillaGuard.EnsureSafeOperation(targetPath);
                if (File.Exists(targetPath) && !previouslyManaged.Contains(file.TargetRelativePath))
                    throw new IOException($"El archivo de destino ya existe y no pertenece a este gestor: {targetPath}");
            }

            string transactionDirectory = Path.Combine(packedDirectory, $".hzdmodmanager-txn-{Guid.NewGuid():N}");
            string stagingDirectory = Path.Combine(transactionDirectory, "stage");
            string backupDirectory = Path.Combine(transactionDirectory, "backup");
            Directory.CreateDirectory(stagingDirectory);
            Directory.CreateDirectory(backupDirectory);

            try
            {
                int total = deploymentFiles.Count;
                for (int i = 0; i < total; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    FileToDeploy file = deploymentFiles[i];
                    string source = ResolveSafeSource(file.SourcePath, mods.First(mod => mod.InternalId == file.ModId).RepositoryFolder);
                    if (!File.Exists(source))
                        throw new FileNotFoundException($"No se encontró un archivo seleccionado del mod '{file.ModName}'.", source);

                    string stagePath = Path.Combine(stagingDirectory, file.TargetRelativePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(stagePath)!);
                    File.Copy(source, stagePath, overwrite: true);
                    progress?.Report(total == 0 ? 50 : (i + 1) * 45.0 / total);
                }

                foreach (string relativePath in previouslyManaged)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string existing = ResolveSafeTarget(normalizedRoot, relativePath);
                    if (!File.Exists(existing))
                        continue;
                    string backup = Path.Combine(backupDirectory, relativePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Copy(existing, backup, overwrite: true);
                }

                var newPathSet = deploymentFiles.Select(file => file.TargetRelativePath)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var touchedPaths = new HashSet<string>(previouslyManaged, StringComparer.OrdinalIgnoreCase);
                touchedPaths.UnionWith(newPathSet);

                try
                {
                    foreach (FileToDeploy file in deploymentFiles)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string target = ResolveSafeTarget(normalizedRoot, file.TargetRelativePath);
                        string stage = Path.Combine(stagingDirectory, file.TargetRelativePath);
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        FileSystemSafety.ClearReadOnlyAttribute(target);
                        File.Copy(stage, target, overwrite: true);
                    }

                    foreach (string staleRelativePath in previouslyManaged.Except(newPathSet, StringComparer.OrdinalIgnoreCase))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string stalePath = ResolveSafeTarget(normalizedRoot, staleRelativePath);
                        FileSystemSafety.DeleteFile(stalePath);
                    }

                    DeploymentManifest manifest = BuildManifest(mods, deploymentFiles);
                    WriteManifestAtomically(manifestPath, manifest);
                }
                catch
                {
                    RollBackDeployment(normalizedRoot, transactionDirectory, touchedPaths, previouslyManaged);
                    throw;
                }

                progress?.Report(100);
                return new DeploymentResult(deploymentFiles.Count, warnings);
            }
            finally
            {
                if (Directory.Exists(transactionDirectory))
                {
                    try
                    {
                        FileSystemSafety.DeleteDirectory(transactionDirectory);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        ModManagerLogger.LogError("cleanup-deployment-transaction", ex);
                    }
                }
            }
        }

        private static void ClearAllManagedMods(string gameRootPath, CancellationToken cancellationToken)
        {
            string normalizedRoot = ValidateGameDirectory(gameRootPath);
            EnsureGameIsNotRunning();

            foreach (string relativePath in GetManagedPaths(ReadManifest(normalizedRoot), normalizedRoot))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string targetPath = ResolveSafeTarget(normalizedRoot, relativePath);
                FileSystemSafety.DeleteFile(targetPath);
            }

            WriteManifestAtomically(Path.Combine(normalizedRoot, ManifestFileName), new DeploymentManifest());
        }

        private static void RestoreVanilla(string gameRootPath, CancellationToken cancellationToken)
        {
            string normalizedRoot = ValidateGameDirectory(gameRootPath);
            EnsureGameIsNotRunning();
            string manifestPath = Path.Combine(normalizedRoot, ManifestFileName);
            if (!File.Exists(manifestPath))
                return;

            DeploymentManifest manifest = ReadManifest(normalizedRoot);
            foreach (string relativePath in GetManagedPaths(manifest, normalizedRoot))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string fullPath = ResolveSafeTarget(normalizedRoot, relativePath);
                FileSystemSafety.DeleteFile(fullPath);
            }

            FileSystemSafety.DeleteFile(manifestPath);
        }

        private static string ValidateGameDirectory(string gameRootPath)
        {
            if (!GameLocator.IsValidGameFolder(gameRootPath))
                throw new DirectoryNotFoundException("La ruta debe contener HorizonZeroDawn.exe y la carpeta Packed_DX12.");

            string root = Path.GetFullPath(gameRootPath);
            string packed = Path.Combine(root, "Packed_DX12");
            var packedInfo = new DirectoryInfo(packed);
            if ((packedInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("Packed_DX12 no puede ser un enlace o punto de reanálisis.");

            EnsureWritableDirectory(root);
            EnsureWritableDirectory(packed);
            return root;
        }

        private static void EnsureWritableDirectory(string directory)
        {
            string probePath = Path.Combine(directory, $".hzd-write-test-{Guid.NewGuid():N}.tmp");
            try
            {
                using (new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
                FileSystemSafety.DeleteFile(probePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ModManagerLogger.LogError("validate-write-permission", ex);
                throw new UnauthorizedAccessException($"No hay permisos de escritura en '{directory}'.", ex);
            }
            finally
            {
                if (File.Exists(probePath))
                {
                    try { FileSystemSafety.DeleteFile(probePath); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        ModManagerLogger.LogError("remove-write-test", ex);
                    }
                }
            }
        }

        private static void EnsureGameIsNotRunning()
        {
            Process[] processes = Process.GetProcessesByName("HorizonZeroDawn");
            try
            {
                if (processes.Length > 0)
                    throw new InvalidOperationException("Cierra HorizonZeroDawn.exe antes de modificar los archivos del juego.");
            }
            finally
            {
                foreach (Process process in processes)
                    process.Dispose();
            }
        }

        private static List<FileToDeploy> BuildDeploymentFiles(IReadOnlyList<ModEntry> mods,
            ICollection<DeploymentWarning> warnings)
        {
            var result = new List<FileToDeploy>();
            foreach (ModEntry mod in mods.Where(mod => mod.IsEnabled).OrderBy(mod => mod.LoadOrder))
            {
                string safeName = ModEntry.GetSanitizedDeploymentName(mod.DisplayName);
                int fileIndex = 0;
                foreach (ModFileEntry file in mod.Files.Where(file => file.IsSelected))
                {
                    if (VanillaGuard.IsIgnoredByModManager(file.RelativeSourcePath))
                        continue;

                    string extension = Path.GetExtension(file.RelativeSourcePath);
                    string targetRelativePath;
                    if (file.Target == InstallTarget.PackedDx12)
                    {
                        if (!extension.Equals(".bin", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"Packed_DX12 solo admite archivos .bin: {file.RelativeSourcePath}");

                        string sourcePath = ResolveSafeSource(file.RelativeSourcePath, mod.RepositoryFolder);
                        if (!DecimaBinIntegrityValidator.TryValidate(sourcePath, out string reason))
                        {
                            var warning = new DeploymentWarning(mod.DisplayName, Path.GetFileName(file.RelativeSourcePath), reason);
                            warnings.Add(warning);
                            ModManagerLogger.LogWarning("bin-integrity-deploy",
                                $"Mod '{warning.ModName}' — archivo '{warning.FileName}' omitido: {warning.Reason}");
                            continue;
                        }

                        string suffix = fileIndex == 0 ? string.Empty : $"_{fileIndex}";
                        targetRelativePath = Path.Combine("Packed_DX12", $"Patch_{mod.LoadOrder:D3}_{safeName}{suffix}.bin");
                        fileIndex++;
                    }
                    else
                    {
                        if (extension is not (".dll" or ".ini" or ".fx"))
                            throw new InvalidDataException($"Tipo de archivo no admitido para la carpeta raíz: {file.RelativeSourcePath}");
                        targetRelativePath = file.RelativeSourcePath;
                    }

                    ValidateRelativePath(targetRelativePath);
                    result.Add(new FileToDeploy(mod.InternalId, mod.DisplayName, mod.Version,
                        mod.Category.ToString(), mod.LoadOrder, file.RelativeSourcePath, targetRelativePath));
                }
            }

            return result;
        }

        private static void EnsureUniqueTargets(IEnumerable<FileToDeploy> files)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FileToDeploy file in files)
            {
                if (!seen.Add(file.TargetRelativePath))
                    throw new InvalidOperationException($"Dos archivos seleccionados intentan ocupar el mismo destino: {file.TargetRelativePath}");
            }
        }

        private static DeploymentManifest BuildManifest(IReadOnlyList<ModEntry> mods, IReadOnlyList<FileToDeploy> files)
        {
            var deployedByMod = files.GroupBy(file => file.ModId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Select(file => file.TargetRelativePath).ToList(), StringComparer.OrdinalIgnoreCase);

            return new DeploymentManifest
            {
                UpdatedAtUtc = DateTimeOffset.UtcNow,
                Mods = mods.OrderBy(mod => mod.LoadOrder).Select(mod => new DeployedMod
                {
                    ModId = mod.InternalId,
                    Name = mod.DisplayName,
                    Version = mod.Version,
                    Category = mod.Category.ToString(),
                    Enabled = mod.IsEnabled,
                    LoadOrder = mod.LoadOrder,
                    DeployedFiles = deployedByMod.TryGetValue(mod.InternalId, out List<string>? paths) ? paths : new List<string>()
                }).ToList()
            };
        }

        private static DeploymentManifest ReadManifest(string gameRootPath)
        {
            string manifestPath = Path.Combine(gameRootPath, ManifestFileName);
            if (!File.Exists(manifestPath))
                return new DeploymentManifest();

            string json = File.ReadAllText(manifestPath);
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                var legacyFiles = JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
                legacyFiles = legacyFiles
                    .Where(path => !VanillaGuard.IsIgnoredByModManager(path))
                    .ToList();
                return new DeploymentManifest
                {
                    SchemaVersion = 1,
                    Mods = new List<DeployedMod>
                    {
                        new() { ModId = "legacy", Name = "Legacy deployment", Enabled = true, DeployedFiles = legacyFiles }
                    }
                };
            }

            DeploymentManifest? manifest = JsonSerializer.Deserialize<DeploymentManifest>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (manifest == null || manifest.Mods == null)
                throw new InvalidDataException("El manifiesto de despliegue no tiene una estructura válida.");

            foreach (DeployedMod mod in manifest.Mods)
            {
                mod.DeployedFiles ??= new List<string>();
                mod.DeployedFiles = mod.DeployedFiles
                    .Where(path => !VanillaGuard.IsIgnoredByModManager(path))
                    .ToList();
            }
            return manifest;
        }

        private static HashSet<string> GetManagedPaths(DeploymentManifest manifest, string gameRootPath)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DeployedMod mod in manifest.Mods)
            {
                foreach (string relativePath in mod.DeployedFiles)
                {
                    if (VanillaGuard.IsIgnoredByModManager(relativePath) || VanillaGuard.IsProtectedFile(relativePath))
                    {
                        ModManagerLogger.LogWarning("skip-protected-manifest-path", relativePath);
                        continue;
                    }

                    string normalized = ValidateManagedRelativePath(relativePath);
                    string fullPath = ResolveSafeTarget(gameRootPath, normalized);
                    VanillaGuard.EnsureSafeOperation(fullPath);
                    paths.Add(normalized);
                }
            }
            return paths;
        }

        private static string ValidateManagedRelativePath(string relativePath)
        {
            ValidateRelativePath(relativePath);
            string normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            string[] segments = normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            string fileName = segments[^1];

            if (segments.Length == 2 && segments[0].Equals("Packed_DX12", StringComparison.OrdinalIgnoreCase))
            {
                if (!ManagedPackedFileName.IsMatch(fileName))
                    throw new InvalidDataException($"El manifiesto incluye una ruta .bin que no pertenece al gestor: {relativePath}");
            }
            else
            {
                if (segments.Any(segment => segment.Equals("Packed_DX12", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException($"El manifiesto incluye una ruta no administrable en Packed_DX12: {relativePath}");
                if (segments.Length != 1)
                    throw new InvalidDataException($"El manifiesto incluye una ruta raíz no administrable: {relativePath}");
                string extension = Path.GetExtension(fileName);
                if (extension is not (".dll" or ".ini" or ".fx"))
                    throw new InvalidDataException($"El manifiesto incluye un archivo raíz no administrable: {relativePath}");
            }

            return normalized;
        }

        private static void ValidateRelativePath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
                throw new InvalidDataException($"Ruta relativa no válida: '{relativePath}'.");

            string[] segments = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || segments.Any(segment => segment is "." or ".."))
                throw new InvalidDataException($"Ruta relativa no válida: '{relativePath}'.");
        }

        private static string ResolveSafeTarget(string root, string relativePath)
        {
            ValidateRelativePath(relativePath);
            string fullPath = Path.GetFullPath(Path.Combine(root, relativePath));
            string rootPrefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException($"La ruta queda fuera de la carpeta del juego: {relativePath}");
            return fullPath;
        }

        private static string ResolveSafeSource(string relativePath, string repositoryFolder)
        {
            ValidateRelativePath(relativePath);
            string repositoryRoot = Path.GetFullPath(repositoryFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string source = Path.GetFullPath(Path.Combine(repositoryFolder, relativePath));
            if (!source.StartsWith(repositoryRoot, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException($"La ruta de origen queda fuera del repositorio del mod: {relativePath}");
            return source;
        }

        private static void WriteManifestAtomically(string manifestPath, DeploymentManifest manifest)
        {
            string temporaryPath = manifestPath + $".{Guid.NewGuid():N}.tmp";
            try
            {
                string json = JsonSerializer.Serialize(manifest, JsonOptions);
                File.WriteAllText(temporaryPath, json);
                string backupPath = manifestPath + ".bak";
                if (File.Exists(manifestPath))
                {
                    FileSystemSafety.ClearReadOnlyAttribute(backupPath);
                    File.Copy(manifestPath, backupPath, overwrite: true);
                }
                FileSystemSafety.ClearReadOnlyAttribute(manifestPath);
                File.Move(temporaryPath, manifestPath, overwrite: true);
            }
            finally
            {
                FileSystemSafety.DeleteFile(temporaryPath);
            }
        }

        private static void RollBackDeployment(string gameRootPath, string transactionDirectory,
            IEnumerable<string> touchedPaths, HashSet<string> previouslyManaged)
        {
            string backupDirectory = Path.Combine(transactionDirectory, "backup");
            foreach (string relativePath in touchedPaths)
            {
                string target = ResolveSafeTarget(gameRootPath, relativePath);
                string backup = Path.Combine(backupDirectory, relativePath);
                if (File.Exists(backup))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    FileSystemSafety.ClearReadOnlyAttribute(target);
                    File.Copy(backup, target, overwrite: true);
                }
                else if (!previouslyManaged.Contains(relativePath))
                {
                    FileSystemSafety.DeleteFile(target);
                }
            }
        }
    }
}
