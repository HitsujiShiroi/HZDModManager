using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using HZDModManager.Services;

namespace HZDModManager.Models
{
    public enum InstallTarget
    {
        PackedDx12,
        GameRoot
    }

    public enum ModCategory
    {
        Visual,
        Gameplay,
        Outfit,
        Utility
    }

    public class ModFileEntry
    {
        public string RelativeSourcePath { get; set; } = string.Empty;
        public string OriginalFileName { get; set; } = string.Empty;
        public InstallTarget Target { get; set; }
        public bool IsSelected { get; set; } = true;
        public string? VariationName { get; set; }
        public List<string> ReferencedCorePaths { get; set; } = new();
    }

    public class ModVariation
    {
        public string Name { get; set; } = "Estándar";
        public string? PreviewImagePath { get; set; }
    }

    public class NexusMetadata
    {
        public int ModId { get; set; }
        public int FileId { get; set; }
        public string? LatestVersion { get; set; }
        public string? NexusUrl { get; set; }
    }

    public class ModInfoManifest
    {
        public string SchemaVersion { get; set; } = "1.0";
        public string Name { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public string Version { get; set; } = "1.0.0";
        public string Category { get; set; } = "Visual";
        public string Description { get; set; } = string.Empty;
        public string? CoverImageFile { get; set; }
        public int? NexusModId { get; set; }
        public int? NexusFileId { get; set; }
        public List<string> IncompatibleWith { get; set; } = new();
        public bool IsIncompatible { get; set; }
    }

    public class ModEntry : INotifyPropertyChanged
    {
        private bool _isEnabled = true;
        private bool _isIncompatible;
        private int _loadOrder;
        private string _displayName = string.Empty;
        private string _notes = string.Empty;
        private ModCategory _category = ModCategory.Visual;
        private string? _selectedVariationName;
        private bool _hasConflicts;
        private List<string> _conflictDetails = new();

        public string InternalId { get; set; } = Guid.NewGuid().ToString("N");
        public string Author { get; set; } = "Autor local";
        public string Version { get; set; } = "1.0";
        public string RepositoryFolder { get; set; } = string.Empty;
        public string? CoverImagePath { get; set; }
        public string Source { get; set; } = "Local";
        public NexusMetadata? NexusInfo { get; set; }
        public List<string> IncompatibleWith { get; set; } = new();
        public List<ModFileEntry> Files { get; set; } = new();
        public List<ModVariation> Variations { get; set; } = new();

        public string DisplayName
        {
            get => _displayName;
            set { _displayName = value; OnPropertyChanged(); OnPropertyChanged(nameof(DeployedFileNamePreview)); }
        }

        public bool IsEnabled
        {
            get => _isEnabled;
            set { _isEnabled = value; OnPropertyChanged(); }
        }

        public bool IsIncompatible
        {
            get => _isIncompatible;
            set
            {
                _isIncompatible = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IncompatibilityVisibility));
                OnPropertyChanged(nameof(CompatibilityLabel));
            }
        }

        public int LoadOrder
        {
            get => _loadOrder;
            set
            {
                _loadOrder = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FormattedOrder));
                OnPropertyChanged(nameof(DeployedFileNamePreview));
            }
        }

        public ModCategory Category
        {
            get => _category;
            set
            {
                _category = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(RarityBrush));
                OnPropertyChanged(nameof(CategoryIcon));
            }
        }

        public string Notes
        {
            get => _notes;
            set { _notes = value; OnPropertyChanged(); }
        }

        public string? SelectedVariationName
        {
            get => _selectedVariationName;
            set
            {
                _selectedVariationName = value;
                ApplyVariationSelection();
                OnPropertyChanged();
                OnPropertyChanged(nameof(ActiveCoverImagePath));
                OnPropertyChanged(nameof(DeployedFileNamePreview));
                OnPropertyChanged(nameof(AllCorePaths));
            }
        }

        private void ApplyVariationSelection()
        {
            if (Variations.Count == 0 || string.IsNullOrEmpty(_selectedVariationName)) return;

            foreach (var f in Files)
            {
                f.IsSelected = string.IsNullOrEmpty(f.VariationName) ||
                               string.Equals(f.VariationName, _selectedVariationName, StringComparison.OrdinalIgnoreCase);
            }
        }

        [JsonIgnore]
        public bool HasVariations => Variations.Count > 1;

        [JsonIgnore]
        public Visibility IncompatibilityVisibility => IsIncompatible ? Visibility.Visible : Visibility.Collapsed;

        [JsonIgnore]
        public string CompatibilityLabel => IsIncompatible ? LocalizationService.T("IncompatibleBadge") : string.Empty;

        public void RefreshLocalizedText() => OnPropertyChanged(nameof(CompatibilityLabel));

        [JsonIgnore]
        public Visibility VariationsVisibility => HasVariations ? Visibility.Visible : Visibility.Collapsed;

        [JsonIgnore]
        public List<string> VariationNames => Variations.Select(v => v.Name).ToList();

        [JsonIgnore]
        public string? ActiveCoverImagePath
        {
            get
            {
                if (!string.IsNullOrEmpty(SelectedVariationName))
                {
                    var v = Variations.FirstOrDefault(x => x.Name == SelectedVariationName);
                    if (!string.IsNullOrEmpty(v?.PreviewImagePath))
                        return v.PreviewImagePath;
                }
                return CoverImagePath;
            }
        }

        [JsonIgnore]
        public bool HasConflicts
        {
            get => _hasConflicts;
            set
            {
                _hasConflicts = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ConflictVisibility));
            }
        }

        [JsonIgnore]
        public List<string> ConflictDetails
        {
            get => _conflictDetails;
            set
            {
                _conflictDetails = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ConflictSummary));
            }
        }

        [JsonIgnore]
        public string FormattedOrder => $"#{LoadOrder:D2}";

        [JsonIgnore]
        public string AuthorAndVersion => $"Por {Author}  •  v{Version}  •  [{Source}]";

        [JsonIgnore]
        public string DeployedFileNamePreview
        {
            get
            {
                var binFile = Files.FirstOrDefault(f => f.IsSelected && f.Target == InstallTarget.PackedDx12);
                if (binFile != null)
                {
                    string safeName = GetSanitizedDeploymentName(DisplayName);
                    string varTag = HasVariations && !string.IsNullOrEmpty(SelectedVariationName)
                        ? $" [{SelectedVariationName}]"
                        : string.Empty;
                    return $"Packed_DX12\\Patch_{LoadOrder:D3}_{safeName}.bin{varTag}";
                }
                var rootFile = Files.FirstOrDefault(f => f.IsSelected && f.Target == InstallTarget.GameRoot);
                return rootFile != null ? $"Raíz\\{rootFile.OriginalFileName}" : "Sin archivos activos";
            }
        }

        [JsonIgnore]
        public Brush RarityBrush => Category switch
        {
            ModCategory.Visual => new SolidColorBrush((Color)ColorConverter.ConvertFromString("#00D8FF")),
            ModCategory.Gameplay => new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF7A00")),
            ModCategory.Outfit => new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B84DFF")),
            ModCategory.Utility => new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2ECC71")),
            _ => Brushes.Cyan
        };

        [JsonIgnore]
        public Geometry? CategoryIcon
        {
            get
            {
                string key = Category switch
                {
                    ModCategory.Visual => "IconWatcherEye",
                    ModCategory.Gameplay => "IconBow",
                    ModCategory.Outfit => "IconShieldWeaver",
                    ModCategory.Utility => "IconMetalShard",
                    _ => "IconFocus"
                };
                return Application.Current?.TryFindResource(key) as Geometry;
            }
        }

        [JsonIgnore]
        public Visibility ConflictVisibility => HasConflicts ? Visibility.Visible : Visibility.Collapsed;

        [JsonIgnore]
        public string ConflictSummary => ConflictDetails.Count > 0
            ? string.Join(Environment.NewLine, ConflictDetails)
            : LocalizationService.T("ConflictsEmpty");

        [JsonIgnore]
        public List<string> AllCorePaths => Files
            .Where(f => f.IsSelected)
            .SelectMany(f => f.ReferencedCorePaths)
            .Distinct()
            .ToList();

        public static string SanitizeFileName(string name)
        {
            foreach (char c in System.IO.Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name.Replace(' ', '_');
        }

        public static string GetSanitizedDeploymentName(string name)
        {
            string safeName = SanitizeFileName(name);
            if (safeName.Length > 4 &&
                char.IsDigit(safeName[0]) && char.IsDigit(safeName[1]) && char.IsDigit(safeName[2]) &&
                safeName[3] == '_')
            {
                safeName = safeName[4..];
            }

            return string.IsNullOrWhiteSpace(safeName) ? "Mod" : safeName;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
    }
}