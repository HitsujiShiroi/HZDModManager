using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using HZDModManager.Models;

namespace HZDModManager.Services
{
    public class ConflictReport
    {
        public string CoreAssetPath { get; set; } = string.Empty;
        public string OverriddenModId { get; set; } = string.Empty;
        public string OverriddenModName { get; set; } = string.Empty;
        public string WinningModId { get; set; } = string.Empty;
        public string WinningModName { get; set; } = string.Empty;
    }

    public class DecimaBinScanner
    {
        private static readonly Regex CorePathRegex = new(@"[a-zA-Z0-9_\-/\\]+\.core", RegexOptions.Compiled);

        public List<string> ExtractCorePaths(string binFilePath)
        {
            var results = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(binFilePath) || !File.Exists(binFilePath))
                return new List<string>();

            const int bufferSize = 1024 * 1024;
            const int overlapSize = 1024;
            byte[] buffer = new byte[bufferSize];
            string carry = string.Empty;
            using var stream = new FileStream(binFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, useAsync: false);
            int bytesRead;
            while ((bytesRead = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                string text = carry + Encoding.ASCII.GetString(buffer, 0, bytesRead);
                foreach (Match match in CorePathRegex.Matches(text))
                {
                    string normalized = match.Value.Replace('\\', '/').TrimStart('/');
                    if (!string.IsNullOrWhiteSpace(normalized))
                        results.Add(normalized);
                }

                carry = text.Length > overlapSize ? text[^overlapSize..] : text;
            }

            return results.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public List<ConflictReport> AnalyzeConflicts(IEnumerable<ModEntry> mods)
        {
            var reports = new List<ConflictReport>();
            var activeMods = mods
                .Where(m => m.IsEnabled)
                .OrderBy(m => m.LoadOrder)
                .ToList();

            var coreOwners = new Dictionary<string, List<ModEntry>>(StringComparer.OrdinalIgnoreCase);

            foreach (var mod in activeMods)
            {
                if (mod.AllCorePaths == null) continue;

                foreach (string rawPath in mod.AllCorePaths)
                {
                    if (string.IsNullOrWhiteSpace(rawPath)) continue;
                    string normalized = rawPath.Replace('\\', '/').Trim();

                    if (!coreOwners.TryGetValue(normalized, out var owners))
                    {
                        owners = new List<ModEntry>();
                        coreOwners[normalized] = owners;
                    }

                    if (!owners.Contains(mod))
                        owners.Add(mod);
                }
            }

            foreach (var kvp in coreOwners)
            {
                if (kvp.Value.Count < 2) continue;

                var winner = kvp.Value.Last();
                for (int i = 0; i < kvp.Value.Count - 1; i++)
                {
                    reports.Add(new ConflictReport
                    {
                        CoreAssetPath = kvp.Key,
                        OverriddenModId = kvp.Value[i].InternalId,
                        OverriddenModName = FormatModPriority(kvp.Value[i]),
                        WinningModId = winner.InternalId,
                        WinningModName = FormatModPriority(winner)
                    });
                }
            }

            var destinationOwners = activeMods
                .SelectMany(mod => mod.Files.Where(file => file.IsSelected && file.Target == InstallTarget.GameRoot)
                    .Select(file => new { Mod = mod, file.RelativeSourcePath }))
                .GroupBy(item => item.RelativeSourcePath.Replace('/', '\\'), StringComparer.OrdinalIgnoreCase);
            foreach (var group in destinationOwners.Where(group => group.Select(item => item.Mod).Distinct().Count() > 1))
            {
                var owners = group.Select(item => item.Mod).Distinct().OrderBy(mod => mod.LoadOrder).ToList();
                ModEntry winner = owners[^1];
                foreach (ModEntry overridden in owners.Take(owners.Count - 1))
                {
                    reports.Add(new ConflictReport
                    {
                        CoreAssetPath = $"Game root: {group.Key}",
                        OverriddenModId = overridden.InternalId,
                        OverriddenModName = FormatModPriority(overridden),
                        WinningModId = winner.InternalId,
                        WinningModName = FormatModPriority(winner)
                    });
                }
            }

            return reports
                .OrderBy(r => r.CoreAssetPath, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string FormatModPriority(ModEntry mod) => $"{mod.DisplayName} (#{mod.LoadOrder:D2})";
    }
}