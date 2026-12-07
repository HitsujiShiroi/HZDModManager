using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace HZDModManager.ReferenceOnly
{
    public record SpawnEntityItem(string Name, string Category, string CorePath, string Guid);

    public class DecimaOverrideService
    {
        private readonly string _configPath;
        private string _rawContent = string.Empty;

        // Grupos atómicos obligatorios para evitar softlocks en Decima
        public static readonly Dictionary<string, string[]> AtomicPatchGroups = new()
        {
            ["InstantPickup"] = new[]
            {
                "PickUpAnimationName",
                "PickUpAnimationTag",
                "PickUpEventTimeout"
            },
            ["NoMapBoundaries"] = new[]
            {
                "{40DA43CC-1953-6E4D-8D5C-017DB5353968}",
                "{F5F801CF-5F14-F34F-8695-E701F7BF3728}"
            }
        };

        public DecimaOverrideService(string gameDirectory)
        {
            _configPath = Path.Combine(gameDirectory, "mod_config.toml");
            if (File.Exists(_configPath))
                _rawContent = File.ReadAllText(_configPath);
        }

        /// <summary>
        /// Activa o desactiva un bloque [[AssetOverrides]] o [[AssetOverrides.Disabled]] por UUID o Path.
        /// </summary>
        public void SetOverrideState(string identifier, bool enabled)
        {
            if (string.IsNullOrEmpty(_rawContent)) return;

            string targetHeader = enabled ? "[[AssetOverrides]]" : "[[AssetOverrides.Disabled]]";
            string sourceHeader = enabled ? "[[AssetOverrides.Disabled]]" : "[[AssetOverrides]]";

            // Divide por bloques manteniendo encabezados
            var blocks = Regex.Split(_rawContent, @"(?=\[\[AssetOverrides(?:\.Disabled)?\]\])");
            for (int i = 0; i < blocks.Length; i++)
            {
                if (blocks[i].Contains(identifier, StringComparison.OrdinalIgnoreCase) &&
                    blocks[i].StartsWith(sourceHeader))
                {
                    blocks[i] = targetHeader + blocks[i].Substring(sourceHeader.Length);
                }
            }

            _rawContent = string.Concat(blocks);
        }

        /// <summary>
        /// Activa o desactiva grupos dependientes en una sola operación atómica.
        /// </summary>
        public void SetAtomicGroupState(string groupKey, bool enabled)
        {
            if (!AtomicPatchGroups.TryGetValue(groupKey, out var identifiers)) return;
            foreach (var id in identifiers)
                SetOverrideState(id, enabled);
        }

        /// <summary>
        /// Actualiza un valor numérico (ej. multiplicador de daño, capacidad de bolsa, escala de tiempo).
        /// </summary>
        public void UpdateOverrideValue(string identifier, string newValue)
        {
            var blocks = Regex.Split(_rawContent, @"(?=\[\[AssetOverrides(?:\.Disabled)?\]\])");
            for (int i = 0; i < blocks.Length; i++)
            {
                if (blocks[i].Contains(identifier, StringComparison.OrdinalIgnoreCase))
                {
                    blocks[i] = Regex.Replace(
                        blocks[i],
                        @"(Value\s*=\s*)([^\r\n]+)",
                        $"$1{newValue}");
                }
            }
            _rawContent = string.Concat(blocks);
        }

        /// <summary>
        /// Extrae y categoriza los SpawnSetups de [CoreObjectCache] para el buscador del overlay.
        /// </summary>
        public List<SpawnEntityItem> LoadSpawnCatalog()
        {
            var list = new List<SpawnEntityItem>();
            if (string.IsNullOrEmpty(_rawContent)) return list;

            var cacheSection = Regex.Match(_rawContent, @"\[CoreObjectCache\]([\s\S]*?)(?=\n\[|\z)");
            if (!cacheSection.Success) return list;

            var entryRegex = new Regex(@"\{([0-9A-Fa-f\-]{36})\}\s*=\s*""([^""]+)""");
            foreach (Match match in entryRegex.Matches(cacheSection.Groups[1].Value))
            {
                string guid = match.Groups[1].Value;
                string path = match.Groups[2].Value;

                // Filtra setups de cinemáticas/misiones para evitar cierres del juego
                if (path.Contains("cinematic", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains("quest_script", StringComparison.OrdinalIgnoreCase))
                    continue;

                string name = Path.GetFileNameWithoutExtension(path);
                string category = ClassifyEntity(path);
                list.Add(new SpawnEntityItem(name, category, path, guid));
            }

            return list.OrderBy(x => x.Category).ThenBy(x => x.Name).ToList();
        }

        private static string ClassifyEntity(string path)
        {
            if (path.Contains("machines", StringComparison.OrdinalIgnoreCase)) return "Máquinas";
            if (path.Contains("dlc1", StringComparison.OrdinalIgnoreCase)) return "The Frozen Wilds";
            if (path.Contains("wildlife", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("animals", StringComparison.OrdinalIgnoreCase)) return "Fauna";
            if (path.Contains("boss", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("redmaw", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("helis", StringComparison.OrdinalIgnoreCase)) return "Jefes";
            return "NPCs y Otros";
        }

        public void SaveChanges() => File.WriteAllText(_configPath, _rawContent);
    }
}