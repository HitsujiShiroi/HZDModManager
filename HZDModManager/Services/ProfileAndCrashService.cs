using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using HZDModManager.Models;

namespace HZDModManager.Services
{
    public class ModProfileData
    {
        public string ProfileName { get; set; } = "Default";
        public DateTime SavedAt { get; set; } = DateTime.Now;
        public List<ProfileModState> ModStates { get; set; } = new();
    }

    public class ProfileModState
    {
        public string InternalId { get; set; } = string.Empty;
        public bool IsEnabled { get; set; }
        public int LoadOrder { get; set; }
        public string? SelectedVariationName { get; set; }
    }

    public class ProfileService
    {
        private readonly string _profilesDir = Path.Combine(AppContext.BaseDirectory, "Data", "Profiles");

        public List<string> GetAvailableProfiles()
        {
            Directory.CreateDirectory(_profilesDir);
            return Directory.GetFiles(_profilesDir, "*.json")
                .Select(Path.GetFileNameWithoutExtension)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .OrderBy(n => n)
                .ToList()!;
        }

        public async Task SaveProfileAsync(string profileName, IEnumerable<ModEntry> currentMods)
        {
            Directory.CreateDirectory(_profilesDir);
            string safeName = ModEntry.SanitizeFileName(profileName.Trim());
            if (string.IsNullOrEmpty(safeName)) safeName = "Perfil_Sin_Nombre";

            var profile = new ModProfileData
            {
                ProfileName = safeName,
                SavedAt = DateTime.Now,
                ModStates = currentMods.Select(m => new ProfileModState
                {
                    InternalId = m.InternalId,
                    IsEnabled = m.IsEnabled,
                    LoadOrder = m.LoadOrder,
                    SelectedVariationName = m.SelectedVariationName
                }).ToList()
            };

            string path = Path.Combine(_profilesDir, $"{safeName}.json");
            string json = JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(path, json);
        }

        public async Task SaveProfileAsync(string profileName, IEnumerable<ProfileModState> modStates)
        {
            Directory.CreateDirectory(_profilesDir);
            string displayName = profileName.Trim();
            string safeName = displayName;
            foreach (char invalidCharacter in Path.GetInvalidFileNameChars())
                safeName = safeName.Replace(invalidCharacter, '_');
            if (string.IsNullOrEmpty(safeName))
                safeName = "Perfil_Sin_Nombre";
            if (string.IsNullOrEmpty(displayName))
                displayName = safeName;

            var profile = new ModProfileData
            {
                ProfileName = displayName,
                SavedAt = DateTime.Now,
                ModStates = modStates.ToList()
            };

            string path = Path.Combine(_profilesDir, $"{safeName}.json");
            string json = JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(path, json);
        }

        public async Task<ModProfileData?> LoadProfileAsync(string profileName)
        {
            string path = Path.Combine(_profilesDir, $"{profileName}.json");
            if (!File.Exists(path)) return null;

            string json = await File.ReadAllTextAsync(path);
            return JsonSerializer.Deserialize<ModProfileData>(json);
        }

        public void DeleteProfile(string profileName)
        {
            string path = Path.Combine(_profilesDir, $"{profileName}.json");
            if (File.Exists(path)) File.Delete(path);
        }
    }

    public class CrashHelperSession
    {
        private List<string> _suspectModIds;
        private List<string> _currentDisabledHalf = new();
        private readonly HashSet<string> _originalEnabledIds;

        public int StepCount { get; private set; }
        public int RemainingSuspects => _suspectModIds.Count;
        public bool IsFinished => _suspectModIds.Count <= 1;
        public string? CulpritModId => _suspectModIds.Count == 1 ? _suspectModIds[0] : null;

        public CrashHelperSession(IEnumerable<string> currentlyEnabledModIds)
        {
            _originalEnabledIds = new HashSet<string>(currentlyEnabledModIds);
            _suspectModIds = _originalEnabledIds.ToList();
        }

        public HashSet<string> GetNextTestActiveSet()
        {
            if (IsFinished) return _originalEnabledIds;

            StepCount++;
            int halfCount = _suspectModIds.Count / 2;
            _currentDisabledHalf = _suspectModIds.Take(halfCount).ToList();

            var testSet = new HashSet<string>(_originalEnabledIds);
            foreach (string id in _currentDisabledHalf)
                testSet.Remove(id);

            return testSet;
        }

        public void ReportTestResult(bool didGameStillCrash)
        {
            if (IsFinished) return;

            if (didGameStillCrash)
                _suspectModIds = _suspectModIds.Except(_currentDisabledHalf).ToList();
            else
                _suspectModIds = new List<string>(_currentDisabledHalf);
        }

        public HashSet<string> RestoreOriginalState() => _originalEnabledIds;
    }
}