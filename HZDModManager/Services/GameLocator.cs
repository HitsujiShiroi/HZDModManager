using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace HZDModManager.Services
{
    public static class GameLocator
    {
        private const string ExeName = "HorizonZeroDawn.exe";
        private const string DataFolder = "Packed_DX12";

        public static bool IsValidGameFolder(string? folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return false;

            return File.Exists(Path.Combine(folderPath, ExeName)) &&
                   Directory.Exists(Path.Combine(folderPath, DataFolder));
        }

        public static bool IsRemasteredFolder(string? folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return false;

            return File.Exists(Path.Combine(folderPath, "HorizonZeroDawnRemastered.exe"));
        }

        public static string GetGameVersion(string? folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath)) return "No detectada";
            string exePath = Path.Combine(folderPath, ExeName);
            if (!File.Exists(exePath)) return "No detectada";

            try
            {
                var info = FileVersionInfo.GetVersionInfo(exePath);
                return !string.IsNullOrWhiteSpace(info.FileVersion)
                    ? $"v{info.FileVersion}"
                    : "v1.11.2.0 (Complete Edition)";
            }
            catch
            {
                return "Complete Edition";
            }
        }

        public static string? FindGameInstallation()
        {
            var candidateFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            AddSteamRegistryCandidates(candidateFolders);
            AddUninstallRegistryCandidates(candidateFolders);
            AddEpicManifestCandidates(candidateFolders);

            string[] commonSubPaths =
            {
                @"SteamLibrary\steamapps\common\Horizon Zero Dawn",
                @"Steam\steamapps\common\Horizon Zero Dawn",
                @"Program Files (x86)\Steam\steamapps\common\Horizon Zero Dawn",
                @"Program Files\Steam\steamapps\common\Horizon Zero Dawn",
                @"Program Files\Epic Games\HorizonZeroDawn",
                @"Program Files (x86)\Epic Games\HorizonZeroDawn",
                @"Epic Games\HorizonZeroDawn",
                @"GOG Games\Horizon Zero Dawn Complete Edition",
                @"GOG Galaxy\Games\Horizon Zero Dawn",
                @"Games\Horizon Zero Dawn",
                @"Games\Horizon Zero Dawn Complete Edition",
                @"Juegos\Horizon Zero Dawn",
                @"Juegos\Horizon Zero Dawn Complete Edition",
                @"Horizon Zero Dawn",
                @"Horizon Zero Dawn Complete Edition"
            };

            try
            {
                foreach (DriveInfo drive in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!drive.IsReady || drive.DriveType == DriveType.Network)
                            continue;

                        string root = drive.RootDirectory.FullName;
                        string driveSteam = Path.Combine(root, "SteamLibrary");
                        if (Directory.Exists(driveSteam))
                            AddSteamLibraryCandidates(driveSteam, candidateFolders);

                        foreach (string subPath in commonSubPaths)
                            candidateFolders.Add(Path.Combine(root, subPath));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
                    {
                        ModManagerLogger.LogWarning("game-detection-drive", ex.Message);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                ModManagerLogger.LogWarning("game-detection-drives", ex.Message);
            }

            foreach (string folder in candidateFolders)
            {
                try
                {
                    if (IsValidGameFolder(folder))
                        return folder;
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or SecurityException)
                {
                    ModManagerLogger.LogWarning("game-detection-candidate", ex.Message);
                }
            }

            return null;
        }

        private static void AddSteamRegistryCandidates(HashSet<string> candidates)
        {
            string[] registryLocations =
            {
                @"HKEY_CURRENT_USER\Software\Valve\Steam",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam"
            };

            foreach (string registryLocation in registryLocations)
            {
                try
                {
                    string? steamPath = Registry.GetValue(registryLocation, "SteamPath", null) as string
                                       ?? Registry.GetValue(registryLocation, "InstallPath", null) as string;
                    if (!string.IsNullOrWhiteSpace(steamPath))
                        AddSteamLibraryCandidates(steamPath.Replace('/', '\\'), candidates);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
                {
                    ModManagerLogger.LogWarning("game-detection-steam-registry", ex.Message);
                }
            }
        }

        private static void AddUninstallRegistryCandidates(HashSet<string> candidates)
        {
            string[] uninstallKeys =
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };

            foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            {
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
                        foreach (string keyPath in uninstallKeys)
                        {
                            using RegistryKey? uninstallKey = baseKey.OpenSubKey(keyPath);
                            if (uninstallKey == null) continue;

                            foreach (string subKeyName in uninstallKey.GetSubKeyNames())
                            {
                                using RegistryKey? subKey = uninstallKey.OpenSubKey(subKeyName);
                                string? displayName = subKey?.GetValue("DisplayName") as string;
                                string? installLocation = subKey?.GetValue("InstallLocation") as string;
                                if (!string.IsNullOrWhiteSpace(displayName) &&
                                    displayName.Contains("Horizon Zero Dawn", StringComparison.OrdinalIgnoreCase) &&
                                    !displayName.Contains("Remastered", StringComparison.OrdinalIgnoreCase) &&
                                    !string.IsNullOrWhiteSpace(installLocation))
                                {
                                    candidates.Add(installLocation.Trim('"'));
                                }
                            }
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or PlatformNotSupportedException)
                    {
                        ModManagerLogger.LogWarning("game-detection-uninstall-registry", ex.Message);
                    }
                }
            }
        }

        private static void AddEpicManifestCandidates(HashSet<string> candidates)
        {
            string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string manifestDirectory = Path.Combine(programData, "Epic", "EpicGamesLauncher", "Data", "Manifests");
            if (!Directory.Exists(manifestDirectory)) return;

            try
            {
                foreach (string manifestPath in Directory.EnumerateFiles(manifestDirectory, "*.item"))
                {
                    try
                    {
                        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifestPath));
                        if (document.RootElement.TryGetProperty("InstallLocation", out JsonElement location) &&
                            location.ValueKind == JsonValueKind.String &&
                            location.GetString() is string installLocation)
                        {
                            candidates.Add(installLocation);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                    {
                        ModManagerLogger.LogWarning("game-detection-epic-manifest", ex.Message);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ModManagerLogger.LogWarning("game-detection-epic-directory", ex.Message);
            }
        }

        private static void AddSteamLibraryCandidates(string steamBaseDir, HashSet<string> candidates)
        {
            candidates.Add(Path.Combine(steamBaseDir, "steamapps", "common", "Horizon Zero Dawn"));

            string vdfPath = Path.Combine(steamBaseDir, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath)) return;

            try
            {
                string content = File.ReadAllText(vdfPath);
                IEnumerable<Match> matches = Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\"")
                    .Cast<Match>()
                    .Concat(Regex.Matches(content, "\"\\d+\"\\s+\"([^\"]+)\"").Cast<Match>());
                foreach (Match match in matches)
                {
                    string libPath = match.Groups[1].Value.Replace(@"\\", @"\");
                    candidates.Add(Path.Combine(libPath, "steamapps", "common", "Horizon Zero Dawn"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                ModManagerLogger.LogWarning("game-detection-steam-vdf", ex.Message);
            }
        }
    }
}