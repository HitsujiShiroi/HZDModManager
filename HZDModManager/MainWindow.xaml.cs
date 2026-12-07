using HZDModManager.Models;
using HZDModManager.Services;
using HZDTools.Core;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static HZDModManager.MergeCandidateItem;
using IOPath = System.IO.Path;

namespace HZDModManager
{
    public class MergeCandidateItem : INotifyPropertyChanged
    {
        public class ModInspectorViewModel
        {
            public ModEntry SelectedMod { get; init; } = null!;
            public string MetaSubtitle { get; init; } = string.Empty;
            public string SourceUrl { get; init; } = string.Empty;
            public Visibility HasSourceUrl { get; init; } = Visibility.Collapsed;
            public string OpenNexusLabel { get; init; } = "Open on Nexus ↗";
            public string AutoSummary { get; init; } = string.Empty;
            public string CategoryAutoHint { get; init; } = string.Empty;
            public List<string> CoreAssetLines { get; init; } = new();
        }

        public static class ModMetadataAnalyzer
        {
            private static readonly Regex NexusFileRegex = new(
                @"^(?<title>.+?)-(?<modid>\d{1,7})-(?<ver>\d+(?:-\d+){0,3})-(?<ts>\d{9,11})$",
                RegexOptions.Compiled);

            public static void EnrichModMetadata(ModEntry mod, bool allowAutoCategory)
            {
                string rawTitle = mod.DisplayName ?? string.Empty;
                string? nexusId = null;

                var match = NexusFileRegex.Match(rawTitle.Trim());
                if (match.Success)
                {
                    mod.DisplayName = match.Groups["title"].Value.Replace('_', ' ').Trim();
                    nexusId = match.Groups["modid"].Value;
                    string parsedVer = match.Groups["ver"].Value.Replace('-', '.');
                    if (string.IsNullOrWhiteSpace(mod.Version) || mod.Version == "1.0" || mod.Version == "1.0.0")
                        mod.Version = parsedVer;
                }

                string? detectedAuthor = null;
                string? detectedDesc = null;
                var internalDecimaRoutes = new List<string>();
                var archiveFiles = new List<string>();

                if (!string.IsNullOrEmpty(mod.RepositoryFolder) && Directory.Exists(mod.RepositoryFolder))
                {
                    var allFiles = Directory.GetFiles(mod.RepositoryFolder, "*.*", SearchOption.AllDirectories);

                    foreach (string file in allFiles)
                    {
                        string fileName = IOPath.GetFileName(file);
                        string ext = IOPath.GetExtension(file).ToLowerInvariant();

                        if (fileName.Equals("modinfo.json", StringComparison.OrdinalIgnoreCase) ||
                            fileName.StartsWith("cover.", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (ext is ".bin" or ".dll" or ".ini" or ".fx")
                        {
                            archiveFiles.Add(fileName);
                            if (ext == ".bin")
                            {
                                try
                                {
                                    var fi = new FileInfo(file);
                                    byte[] sampleBytes = new byte[Math.Min(fi.Length, 1024 * 1024)];
                                    using var fs = File.OpenRead(file);
                                    int read = fs.Read(sampleBytes, 0, sampleBytes.Length);
                                    string ascii = Encoding.ASCII.GetString(sampleBytes, 0, read);
                                    foreach (Match m in Regex.Matches(ascii, @"[a-zA-Z0-9_\-/]{4,}\.(core|stream|wem|bnk|tex|mesh|skel|anim|shader)", RegexOptions.IgnoreCase))
                                    {
                                        string route = m.Value.Replace('\\', '/');
                                        if (!internalDecimaRoutes.Contains(route, StringComparer.OrdinalIgnoreCase))
                                            internalDecimaRoutes.Add(route);
                                        if (internalDecimaRoutes.Count >= 12) break;
                                    }
                                }
                                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                                {
                                    ModManagerLogger.LogError("inspect-mod-bin", ex);
                                }
                            }
                        }
                        else if (ext is ".txt" or ".md" or ".xml" or ".nfo")
                        {
                            try
                            {
                                string content = File.ReadAllText(file);
                                var authorMatch = Regex.Match(content, @"(?:Author|Created by|Autor|<Author>)\s*[:=>]\s*([^\r\n<]+)", RegexOptions.IgnoreCase);
                                if (authorMatch.Success)
                                    detectedAuthor = authorMatch.Groups[1].Value.Trim();

                                if (string.IsNullOrWhiteSpace(detectedDesc))
                                {
                                    var lines = content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                                        .Select(l => Regex.Replace(l, "<.*?>", string.Empty).Trim())
                                        .Where(l => l.Length > 15 && !l.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                                        .Take(2);
                                    string joined = string.Join(" ", lines);
                                    if (!string.IsNullOrWhiteSpace(joined))
                                        detectedDesc = joined.Length > 220 ? joined[..217] + "..." : joined;
                                }
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                ModManagerLogger.LogError("read-mod-documentation", ex);
                            }
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(detectedAuthor) &&
                    (string.IsNullOrWhiteSpace(mod.Author) || mod.Author.Contains("local", StringComparison.OrdinalIgnoreCase)))
                {
                    mod.Author = detectedAuthor;
                }
                else if (nexusId != null && (string.IsNullOrWhiteSpace(mod.Author) || mod.Author.Contains("local", StringComparison.OrdinalIgnoreCase)))
                {
                    mod.Author = $"Nexus Mods (#{nexusId})";
                }

                if (string.IsNullOrWhiteSpace(mod.Notes) && !string.IsNullOrWhiteSpace(detectedDesc))
                    mod.Notes = detectedDesc;

                if (allowAutoCategory)
                {
                    string corpus = $"{mod.DisplayName} {mod.Notes} {string.Join(" ", internalDecimaRoutes)}".ToLowerInvariant();
                    mod.Category = DetectBestCategory(corpus, archiveFiles);
                }
            }

            public static ModCategory DetectBestCategory(string corpus, IEnumerable<string> archiveFiles)
            {
                var values = Enum.GetValues(typeof(ModCategory)).Cast<ModCategory>().ToList();

                ModCategory FindEnum(params string[] candidates)
                {
                    foreach (var c in candidates)
                    {
                        var found = values.FirstOrDefault(v => v.ToString().Equals(c, StringComparison.OrdinalIgnoreCase));
                        if (!found.Equals(default(ModCategory)) || values[0].ToString().Equals(c, StringComparison.OrdinalIgnoreCase))
                            return found;
                    }
                    return values[0];
                }

                if (corpus.Contains("reshade") || corpus.Contains("texture") || corpus.Contains("4k") || corpus.Contains("lighting") || corpus.Contains("color") || corpus.Contains(".tex") || corpus.Contains(".shader"))
                    return FindEnum("Visual", "Graphics", "Textures");

                if (corpus.Contains("outfit") || corpus.Contains("armor") || corpus.Contains("aloy") || corpus.Contains("hair") || corpus.Contains("face") || corpus.Contains("mesh") || corpus.Contains("skel"))
                    return FindEnum("Character", "Appearance", "Armor", "Visual");

                if (corpus.Contains("audio") || corpus.Contains("music") || corpus.Contains("voice") || corpus.Contains("sound") || corpus.Contains(".wem") || corpus.Contains(".bnk"))
                    return FindEnum("Audio", "Sound");

                if (corpus.Contains("hud") || corpus.Contains("ui") || corpus.Contains("icon") || corpus.Contains("menu") || corpus.Contains("intro") || corpus.Contains("launch") || corpus.Contains("skip"))
                    return FindEnum("UI", "Interface", "Utility");

                if (corpus.Contains("loot") || corpus.Contains("coil") || corpus.Contains("stack") || corpus.Contains("inventory") || corpus.Contains("spawn") || corpus.Contains("damage") || corpus.Contains("focus") || corpus.Contains("stat") || corpus.Contains("gameplay"))
                    return FindEnum("Gameplay", "Balance", "Utility");

                return FindEnum("Utility", "Gameplay", "Visual");
            }

            public static ModInspectorViewModel BuildInspectorViewModel(ModEntry mod, string openNexusLabel, string categoryHintLabel)
            {
                string author = string.IsNullOrWhiteSpace(mod.Author) ? LocalizationService.T("LocalAuthor") : mod.Author;
                string ver = string.IsNullOrWhiteSpace(mod.Version) ? "1.0" : mod.Version;

                string? nexusUrl = mod.NexusInfo?.NexusUrl;
                if (string.IsNullOrWhiteSpace(nexusUrl) && mod.NexusInfo?.ModId > 0)
                    nexusUrl = $"https://www.nexusmods.com/horizonzerodawn/mods/{mod.NexusInfo.ModId}";
                var idMatch = Regex.Match(author, @"#(\d{1,7})");
                if (string.IsNullOrWhiteSpace(nexusUrl) && idMatch.Success)
                    nexusUrl = $"https://www.nexusmods.com/horizonzerodawn/mods/{idMatch.Groups[1].Value}";

                if (string.IsNullOrWhiteSpace(nexusUrl) && !string.IsNullOrWhiteSpace(mod.Notes))
                {
                    var urlInNotes = Regex.Match(mod.Notes, @"https?://(?:www\.)?nexusmods\.com/horizonzerodawn/mods/\d+", RegexOptions.IgnoreCase);
                    if (urlInNotes.Success)
                        nexusUrl = urlInNotes.Value;
                }

                var coreLines = new List<string>();
                var routes = new List<string>();

                if (!string.IsNullOrEmpty(mod.RepositoryFolder) && Directory.Exists(mod.RepositoryFolder))
                {
                    foreach (string file in Directory.GetFiles(mod.RepositoryFolder, "*.*", SearchOption.AllDirectories))
                    {
                        string fileName = IOPath.GetFileName(file);
                        string ext = IOPath.GetExtension(file).ToLowerInvariant();
                        if (fileName.Equals("modinfo.json", StringComparison.OrdinalIgnoreCase) ||
                            fileName.StartsWith("cover.", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var fi = new FileInfo(file);
                        string sizeTxt = fi.Length >= 1024 * 1024
                            ? $"{fi.Length / (1024.0 * 1024.0):0.00} MB"
                            : $"{fi.Length / 1024.0:0.0} KB";
                        coreLines.Add($"[FILE] {fileName} ({sizeTxt})");

                        if (ext == ".bin")
                        {
                            try
                            {
                                byte[] sampleBytes = new byte[Math.Min(fi.Length, 1024 * 1024)];
                                using var fs = File.OpenRead(file);
                                int read = fs.Read(sampleBytes, 0, sampleBytes.Length);
                                string ascii = Encoding.ASCII.GetString(sampleBytes, 0, read);
                                foreach (Match m in Regex.Matches(ascii, @"[a-zA-Z0-9_\-/]{4,}\.(core|stream|wem|bnk|tex|mesh|skel|anim|shader)", RegexOptions.IgnoreCase))
                                {
                                    string r = m.Value.Replace('\\', '/');
                                    if (!routes.Contains(r, StringComparer.OrdinalIgnoreCase))
                                    {
                                        routes.Add(r);
                                        coreLines.Add($"  ↳ {r}");
                                    }
                                    if (routes.Count >= 15) break;
                                }
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                ModManagerLogger.LogError("inspect-mod-assets", ex);
                            }
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(mod.DeployedFileNamePreview))
                    coreLines.Insert(0, $"[TARGET] {mod.DeployedFileNamePreview}");

                return new ModInspectorViewModel
                {
                    SelectedMod = mod,
                    MetaSubtitle = $"{author} • v{ver} • [{LocalizationService.T($"Category{mod.Category}")}]",
                    SourceUrl = nexusUrl ?? string.Empty,
                    HasSourceUrl = !string.IsNullOrEmpty(nexusUrl) ? Visibility.Visible : Visibility.Collapsed,
                    OpenNexusLabel = openNexusLabel,
                    AutoSummary = BuildLocalizedSummary(mod, routes, LocalizationService.CurrentLanguage),
                    CategoryAutoHint = categoryHintLabel,
                    CoreAssetLines = coreLines
                };
            }

            private static string BuildLocalizedSummary(ModEntry mod, List<string> routes, string languageCode)
            {
                string name = mod.DisplayName.ToLowerInvariant();
                string notes = (mod.Notes ?? string.Empty).Trim();

                if (!string.IsNullOrWhiteSpace(notes) && notes.Length >= 20 && !notes.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    return notes;

                string? summaryKey = null;
                if (name.Contains("inventory") || name.Contains("space"))
                    summaryKey = "SummaryInventory";
                else if (name.Contains("stack"))
                    summaryKey = "SummaryStack";
                else if (name.Contains("loot") || name.Contains("drop"))
                    summaryKey = "SummaryLoot";
                else if (name.Contains("coil") || name.Contains("weave") || name.Contains("random") || name.Contains("stat"))
                    summaryKey = "SummaryEquipment";
                else if (name.Contains("animal") || name.Contains("spawn"))
                    summaryKey = "SummaryWildlife";
                else if (name.Contains("focus"))
                    summaryKey = "SummaryFocus";
                else if (name.Contains("launch") || name.Contains("intro") || name.Contains("skip"))
                    summaryKey = "SummaryLaunch";
                else if (name.Contains("outfit") || name.Contains("armor") || name.Contains("aloy") || name.Contains("hair") || name.Contains("face"))
                    summaryKey = "SummaryOutfit";
                else if (name.Contains("reshade") || name.Contains("lighting") || name.Contains("4k") || name.Contains("texture"))
                    summaryKey = "SummaryVisual";

                if (summaryKey != null)
                    return LocalizationService.Get(summaryKey, languageCode);

                string routeHint = routes.Count > 0
                    ? string.Format(LocalizationService.Get("SummaryRouteOverrides", languageCode), routes.Count, routes[0])
                    : LocalizationService.Get("SummaryBinaryPatch", languageCode);
                string category = LocalizationService.Get($"Category{mod.Category}", languageCode);
                return string.Format(LocalizationService.Get("SummaryGeneric", languageCode), category, routeHint);
            }
        }
        private bool _isSelected;
        public ModEntry Mod { get; init; } = null!;
        public string Label => $"#{Mod.LoadOrder:D2} • {Mod.DisplayName} (v{Mod.Version})";

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public partial class MainWindow : Window
    {
        private readonly ModRepositoryService _repository = new();
        private readonly ArchiveImporter _importer = new();
        private readonly ModDeploymentService _deployer = new();
        private readonly DecimaBinScanner _conflictScanner = new();
        private readonly EnvironmentManager _envManager = new();
        private readonly ProfileService _profileService = new();
        private readonly ModPackagerService _packagerService = new();
        private readonly NexusApiService _nexusService = new();
        private readonly SoundManager _soundManager = new();
        private static readonly HttpClient UpdateHttpClient = CreateUpdateHttpClient();

        private ManagerConfig _config = new();
        private readonly ICollectionView _modsView;
        private readonly TaskCompletionSource _initializationCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Point _dragStartPoint;
        private bool _isInitializingLanguage;
        private bool _isBatchUpdatingMods;
        private bool _suppressToggleSound;
        private bool _isDeploymentRunning;
        private CancellationTokenSource? _diagnosticCancellation;
        private bool _isDiagnosticsRunning;
        private readonly Dictionary<string, ModStateSnapshot> _deployedModStates = new(StringComparer.OrdinalIgnoreCase);
        private const string ReorderDragFormat = "HZD_ModEntry_Reorder";

        private sealed record ModStateSnapshot(bool IsEnabled, int LoadOrder, string? SelectedVariationName);
        private sealed record ModDiagnosticEntry(string ModName, bool Passed, string Details, bool? IsIncompatible, bool IsGroupConflict = false);
        private sealed record ModProbeResult(bool Passed, string Details, bool IsIncompatible);

        private string? _lastInspectedBinPath;

        private static readonly HashSet<string> AllowedLanguageCodes = new(StringComparer.OrdinalIgnoreCase)
        {
            "es", "en"
        };

        public ObservableCollection<ModEntry> Mods { get; } = new();
        public ObservableCollection<string> PackagerFiles { get; } = new();
        public ObservableCollection<MergeCandidateItem> MergeCandidates { get; } = new();

        public MainWindow()
        {
            InitializeComponent();

            _modsView = CollectionViewSource.GetDefaultView(Mods);
            _modsView.Filter = FilterModPredicate;
            ModListBox.ItemsSource = _modsView;
            ModListBox.SelectionChanged += ModListBox_SelectionChanged;
            LstPkgFiles.ItemsSource = PackagerFiles;
            LstMergeCandidates.ItemsSource = MergeCandidates;

            CmbModCategory.ItemsSource = Enum.GetValues(typeof(ModCategory));
            CmbPkgCategory.ItemsSource = Enum.GetValues(typeof(ModCategory));
            CmbPkgCategory.SelectedIndex = 0;


            CmbLanguage.ItemsSource = GetFilteredLanguages();
            CmbLanguage.SelectionChanged += CmbLanguage_SelectionChanged;

            InitializeLocalization();

            Loaded += MainWindow_Loaded;
            Closed += (s, e) =>
            {
                LocalizationService.LanguageChanged -= OnLanguageChangedEvent;
            };

            // Pestañas superiores
            TabBtnMods.Checked += (s, e) => SwitchTab(ViewMods, TabBtnMods);
            TabBtnProfiles.Checked += (s, e) => { SwitchTab(ViewProfiles, TabBtnProfiles); RefreshProfilesList(); };
            TabBtnConflicts.Checked += (s, e) => { SwitchTab(ViewConflicts, TabBtnConflicts); RefreshConflictsAndOrder(); };
            TabBtnPackager.Checked += (s, e) =>
            {
                SwitchTab(ViewPackager, TabBtnPackager);
                RefreshMergeCandidates();
                UpdatePackageLivePreview();
            };
            TabBtnSettings.Checked += (s, e) => { SwitchTab(ViewSettings, TabBtnSettings); LoadIniControls(); };
            TabBtnAbout.Checked += (s, e) => SwitchTab(ViewAbout, TabBtnAbout);

            // Botones separados de Música y Efectos
            BtnToggleMusic.Click += BtnToggleMusic_Click;
            BtnToggleSfx.Click += BtnToggleSfx_Click;

            // Botones principales y accesos rápidos
            BtnAddMod.Click += BtnAddMod_Click;
            BtnImportFolder.Click += BtnImportFolder_Click;
            BtnDeleteAllMods.Click += BtnDeleteAllMods_Click;
            BtnRemoveMod.Click += BtnRemoveMod_Click;
            BtnClearShaders.Click += BtnClearShaders_Click;
            BtnRestoreVanilla.Click += BtnRestoreVanilla_Click;
            BtnApplyAndPlay.Click += BtnApplyAndPlay_Click;
            BtnToggleTheme.Click += BtnToggleTheme_Click;
            BtnCheckUpdates.Click += BtnCheckUpdates_Click;
            BtnOpenGameFolder.Click += (s, e) => { _soundManager.PlayClick(); OpenDirectoryInExplorer(_config.GameRootPath); };

            BtnCheckAll.Click += async (s, e) => { if (await SetAllModsEnabledAsync(true)) _soundManager.PlayToggle(); };
            BtnUncheckAll.Click += async (s, e) => { if (await SetAllModsEnabledAsync(false)) _soundManager.PlayToggle(); };
            BtnDiagnoseMods.Click += BtnDiagnoseMods_Click;
            BtnCancelModDiagnostics.Click += BtnCancelModDiagnostics_Click;
            BtnMoveUp.Click += async (s, e) => await MoveSelectedModAsync(-1);
            BtnMoveDown.Click += async (s, e) => await MoveSelectedModAsync(1);
            CmbQuickProfile.SelectionChanged += CmbQuickProfile_SelectionChanged;
            LstProfiles.SelectionChanged += LstProfiles_SelectionChanged;
            SliderMusicVolume.ValueChanged += SliderMusicVolume_ValueChanged;
            SliderSfxVolume.ValueChanged += SliderSfxVolume_ValueChanged;

            // Perfiles
            BtnSaveProfile.Click += BtnSaveProfile_Click;
            BtnLoadProfile.Click += BtnLoadProfile_Click;
            BtnDeleteProfile.Click += BtnDeleteProfile_Click;

            // Caldero / Empaquetador y Taller Decima
            BtnPkgSelectCover.Click += BtnPkgSelectCover_Click;
            BtnPkgAddFiles.Click += BtnPkgAddFiles_Click;
            BtnPkgBuildZip.Click += BtnPkgBuildZip_Click;

            TxtPkgName.TextChanged += (s, e) => UpdatePackageLivePreview();
            TxtPkgAuthor.TextChanged += (s, e) => UpdatePackageLivePreview();
            TxtPkgVersion.TextChanged += (s, e) => UpdatePackageLivePreview();
            TxtPkgDescription.TextChanged += (s, e) => UpdatePackageLivePreview();
            CmbPkgCategory.SelectionChanged += (s, e) => UpdatePackageLivePreview();
            PackagerFiles.CollectionChanged += (s, e) => UpdatePackageLivePreview();

            BtnInspectBinFile.Click += BtnInspectBinFile_Click;
            BorderBinInspector.Drop += BorderBinInspector_Drop;
            BtnMergeSelectedMods.Click += BtnMergeSelectedMods_Click;

            BtnOpenModsRepo.Click += (s, e) => { _soundManager.PlayClick(); OpenDirectoryInExplorer(IOPath.Combine(AppContext.BaseDirectory, "Data", "Mods")); };
            BtnOpenPackedFolder.Click += (s, e) =>
            {
                _soundManager.PlayClick();
                if (!string.IsNullOrEmpty(_config.GameRootPath))
                    OpenDirectoryInExplorer(IOPath.Combine(_config.GameRootPath, "Packed_DX12"));
            };
            BtnOpenSavesFolder.Click += BtnOpenSavesFolder_Click;
            BtnCleanWorkshopTemp.Click += BtnCleanWorkshopTemp_Click;

            // Ajustes, Nexus y Crash Helper
            BtnChangeGamePath.Click += async (s, e) =>
            {
                _soundManager.PlayClick();
                await SelectGameFolderManuallyAsync();
                LoadIniControls();
                UpdateGameVersionBanner();
            };
            BtnRegisterNxm.Click += BtnRegisterNxm_Click;
            BtnValidateNexus.Click += BtnValidateNexus_Click;
            SliderFov.ValueChanged += (s, e) => TxtFovValue.Text = ((int)SliderFov.Value).ToString(CultureInfo.InvariantCulture);
            SliderSharpness.ValueChanged += (s, e) => TxtSharpnessValue.Text = SliderSharpness.Value.ToString("0.00", CultureInfo.InvariantCulture);
            ChkMinimizeOnGameLaunch.Checked += MinimizeOnGameLaunch_Changed;
            ChkMinimizeOnGameLaunch.Unchecked += MinimizeOnGameLaunch_Changed;
            BtnSaveIniSettings.Click += BtnSaveIniSettings_Click;

            // Búsqueda y filtros
            PreviewKeyDown += MainWindow_PreviewKeyDown;
            TxtSearch.TextChanged += (s, e) => { _modsView.Refresh(); UpdateMoveButtonState(); };
            CmbFilter.SelectionChanged += (s, e) =>
            {
                _soundManager.PlayClick();
                _modsView.Refresh();
                UpdateMoveButtonState();
            };
            UpdateMoveButtonState();

            // Drag & Drop
            ModListBox.PreviewMouseLeftButtonDown += ModListBox_PreviewMouseLeftButtonDown;
            ModListBox.MouseMove += ModListBox_MouseMove;
        }

        private void ModListBox_PreviewDragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(ReorderDragFormat) is ModEntry || e.Data.GetData(typeof(ModEntry)) is ModEntry)
            {
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
                return;
            }

            if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
                paths.Any(IsSupportedDropItem))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
                return;
            }

            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        private async void ModListBox_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            {
                e.Handled = true;
                await ImportDroppedItemsAsync(paths);
                return;
            }

            ModEntry? droppedData = e.Data.GetData(ReorderDragFormat) as ModEntry ?? e.Data.GetData(typeof(ModEntry)) as ModEntry;
            if (droppedData != null &&
                FindParent<ListBoxItem>((DependencyObject)e.OriginalSource)?.DataContext is ModEntry target &&
                !ReferenceEquals(droppedData, target))
            {
                int oldIndex = Mods.IndexOf(droppedData);
                int newIndex = Mods.IndexOf(target);

                if (oldIndex >= 0 && newIndex >= 0 && oldIndex != newIndex)
                {
                    Mods.Move(oldIndex, newIndex);
                    for (int i = 0; i < Mods.Count; i++)
                        Mods[i].LoadOrder = i + 1;

                    ModListBox.SelectedItem = droppedData;
                    RefreshConflictsAndOrder();
                    _modsView.Refresh();
                    SetInspectorContext(droppedData);
                    await ApplyCurrentModSelectionAsync();
                }
                e.Handled = true;
            }
        }

        private bool IsSupportedDropItem(string path)
        {
            if (Directory.Exists(path))
                return true;
            if (!File.Exists(path))
                return false;

            string extension = IOPath.GetExtension(path);
            return extension.Equals(".bin", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".7z", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".rar", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".hzdmod", StringComparison.OrdinalIgnoreCase);
        }

        private async Task ImportDroppedItemsAsync(IEnumerable<string> droppedPaths)
        {
            if (_isDeploymentRunning)
                return;

            var paths = droppedPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var folders = paths.Where(Directory.Exists).Select(IOPath.GetFullPath).ToList();
            foreach (string folder in folders)
            {
                if (IsUnsafeImportFolder(folder))
                {
                    string language = NormalizeLangCode(_config.Language);
                    MessageBox.Show(this,
                        GetTranslatedText(language, "DropUnsafeFolder"),
                        GetTranslatedText(language, "ImportUnsafeFolderTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            var files = paths.Where(File.Exists).Where(IsSupportedDropItem).Select(IOPath.GetFullPath).ToList();
            foreach (string file in files)
            {
                string fileName = IOPath.GetFileName(file);
                if (IsInsideGameRoot(file) ||
                    (IOPath.GetExtension(file).Equals(".bin", StringComparison.OrdinalIgnoreCase) &&
                     (VanillaGuard.IsProtectedFile(fileName) || VanillaGuard.IsIgnoredByModManager(fileName))))
                {
                    string language = NormalizeLangCode(_config.Language);
                    MessageBox.Show(this,
                        GetTranslatedText(language, "DropProtectedFile"),
                        GetTranslatedText(language, "DropProtectedFileTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            if (files.Count == 0 && folders.Count == 0)
                return;

            int initialCount = Mods.Count;
            if (files.Count > 0)
                await ImportFilesAsync(files.ToArray());
            foreach (string folder in folders)
                await ImportFolderAsync(folder);

            int importedCount = Math.Max(0, Mods.Count - initialCount);
            if (importedCount > 0)
                UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "DropImported"), importedCount));
        }

        private bool IsUnsafeImportFolder(string folderPath)
        {
            string fullPath = IOPath.GetFullPath(folderPath).TrimEnd(IOPath.DirectorySeparatorChar, IOPath.AltDirectorySeparatorChar);
            bool hasGameExecutable = File.Exists(IOPath.Combine(fullPath, "HorizonZeroDawn.exe"));
            bool isPackedDirectory = IOPath.GetFileName(fullPath).Equals("Packed_DX12", StringComparison.OrdinalIgnoreCase);
            return hasGameExecutable || isPackedDirectory || IsInsideGameRoot(fullPath);
        }

        private bool IsInsideGameRoot(string path)
        {
            if (string.IsNullOrWhiteSpace(_config.GameRootPath))
                return false;

            string root = IOPath.GetFullPath(_config.GameRootPath).TrimEnd(IOPath.DirectorySeparatorChar, IOPath.AltDirectorySeparatorChar);
            string fullPath = IOPath.GetFullPath(path).TrimEnd(IOPath.DirectorySeparatorChar, IOPath.AltDirectorySeparatorChar);
            return fullPath.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                   fullPath.StartsWith(root + IOPath.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                   fullPath.StartsWith(root + IOPath.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static List<LanguageOption> GetFilteredLanguages() => LocalizationService.SupportedLanguages
            .Where(language => AllowedLanguageCodes.Contains(language.Code))
            .ToList();

        #region Sistema Completo de Traducción Multi-Idioma

        private static readonly Dictionary<string, Dictionary<string, string>> FullTranslations = new(StringComparer.OrdinalIgnoreCase)
        {
            ["es"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["TabMods"] = "Mods",
                ["TabProfiles"] = "Perfiles",
                ["TabConflicts"] = "Conflictos",
                ["TabPackager"] = "Caldero",
                ["TabSettings"] = "Ajustes",
                ["TabAbout"] = "Info",
                ["Music"] = "Música",
                ["Sfx"] = "Efectos",
                ["OpenGameFolder"] = "Carpeta del juego",
                ["ThemeTribal"] = "Tema: Tribal",
                ["ThemeFocus"] = "Tema: Foco",
                ["ThemeCauldron"] = "Tema: Caldero",
                ["VersionDetected"] = "Versión detectada",
                ["QuickProfile"] = "Perfil rápido...",
                ["FilterAll"] = "Todos",
                ["FilterActive"] = "Activos",
                ["FilterConflicts"] = "Conflictos",
                ["CheckAll"] = "Activar todos",
                ["UncheckAll"] = "Desactivar todos",
                ["MoveUp"] = "Subir",
                ["MoveDown"] = "Bajar",
                ["InspectorSummaryHeader"] = "¿Qué hace / Qué cambia?",
                ["InspectorCategoryLabel"] = "Categoría",
                ["InspectorCategoryAutoHint"] = "(Auto-detectada • editable)",
                ["InspectorOpenNexus"] = "Abrir en Nexus ↗",
                ["CoreListHeader"] = "Archivos del núcleo y rutas Decima",
                ["EmptyModsTitle"] = "Sin mods instalados",
                ["EmptyModsDesc"] = "Arrastra archivos aquí o usa Añadir Mod para comenzar.",
                ["EmptyModsBtn"] = "Añadir Mod",
                ["InspectorHeader"] = "Inspector de Mod",
                ["RemoveMod"] = "Eliminar",
                ["ModVariation"] = "Variación",
                ["ProfCreateHeader"] = "Crear perfil",
                ["ProfCreateDesc"] = "Guarda el estado y orden de tus mods actuales.",
                ["ProfNameLabel"] = "Nombre del perfil",
                ["ProfSaveBtn"] = "Guardar perfil",
                ["ProfSavedHeader"] = "Perfiles guardados",
                ["ProfLoadBtn"] = "Cargar perfil",
                ["ProfDeleteBtn"] = "Eliminar",
                ["ConfHeader"] = "Conflictos detectados",
                ["ConfDesc"] = "El mod con mayor prioridad en la lista sobrescribe los archivos compartidos.",
                ["ConfColAsset"] = "Archivo",
                ["ConfColOverridden"] = "Sobrescrito",
                ["ConfColWinner"] = "Ganador",
                ["PkgHeader"] = "Empaquetador de Mods",
                ["PkgName"] = "Nombre",
                ["PkgAuthor"] = "Autor",
                ["PkgVersion"] = "Versión",
                ["PkgCategory"] = "Categoría",
                ["PkgDesc"] = "Descripción",
                ["PkgCoverBtn"] = "Seleccionar portada",
                ["PkgFilesLabel"] = "Archivos incluidos",
                ["PkgAddFilesBtn"] = "Añadir archivos",
                ["PkgBuildBtn"] = "Crear paquete",
                // Nuevas herramientas del Caldero
                ["PkgPreviewHeader"] = "Vista previa del paquete",
                ["PkgPreviewDefaultTitle"] = "Nuevo Mod",
                ["PkgPreviewDefaultAuthor"] = "Autor",
                ["PkgPreviewNoDesc"] = "Sin descripción.",
                ["PkgPreviewFilesCount"] = "{0} archivos incluidos",
                ["BinInspectorHeader"] = "Inspector y Validador .bin",
                ["BinInspectorBtn"] = "Analizar .bin",
                ["BinInspectorIdle"] = "Selecciona o arrastra un archivo .bin para analizar su cabecera y conflictos.",
                ["BinInspectorEmpty"] = "Sin archivo analizado.",
                ["BinInspectorSize"] = "Tamaño",
                ["BinInspectorHeaderLabel"] = "Formato",
                ["BinInspectorHeaderDecima"] = "Archivo Decima Engine (.bin)",
                ["BinInspectorHeaderGeneric"] = "Archivo externo / auxiliar",
                ["BinInspectorPathsFound"] = "Rutas internas detectadas",
                ["BinInspectorNoConflict"] = "Sin conflictos con los mods instalados.",
                ["BinInspectorConflict"] = "Posible conflicto con: {0}",
                ["MergerHeader"] = "Fusionador de Mods (.hzdmod)",
                ["MergerDesc"] = "Combina 2 o más mods compatibles en un único paquete limpio.",
                ["MergerBtn"] = "Fusionar mods seleccionados",
                ["MergerSelectTwo"] = "SELECCIONA AL MENOS 2 MODS PARA FUSIONAR",
                ["MergerSuccess"] = "MODS FUSIONADOS // {0}",
                ["DecimaHeader"] = "Taller y Carpetas Decima Engine",
                ["DecimaDesc"] = "Acceso directo a carpetas clave y limpieza de respaldos temporales.",
                ["DecimaRepoBtn"] = "Abrir repositorio",
                ["DecimaPackedBtn"] = "Abrir Packed_DX12",
                ["DecimaSavesBtn"] = "Partidas guardadas",
                ["DecimaCleanBtn"] = "Limpiar temporales",
                ["DecimaCleanDone"] = "TALLER LIMPIO // {0} ARCHIVOS TEMPORALES ELIMINADOS",
                // Ajustes e Info
                ["SetGamePathHeader"] = "Ruta del juego",
                ["SetChangeBtn"] = "Cambiar ruta",
                ["SetNexusHeader"] = "Nexus Mods",
                ["SetNxmBtn"] = "Registrar nxm://",
                ["SetIniHeader"] = "Ajustes gráficos (.ini)",
                ["SetFov"] = "FOV",
                ["SetSharpness"] = "Nitidez",
                ["SetSaveBtn"] = "Guardar ajustes",
                ["CrashHeader"] = "Asistente de fallos",
                ["CrashDesc"] = "Aísla mods problemáticos dividiendo la lista activa a la mitad.",
                ["CrashStatusIdle"] = "Inactivo",
                ["CrashStartBtn"] = "Iniciar diagnóstico",
                ["CrashYesBtn"] = "Sí, falló",
                ["CrashNoBtn"] = "No, estable",
                ["CrashCancelBtn"] = "Cancelar",
                ["AboutSubtitle"] = "HZD Mod Manager",
                ["AboutDescription"] = "Gestor de mods para Horizon Zero Dawn Complete Edition.",
                ["AboutSpecsHeader"] = "Información",
                ["AboutAuthorLine"] = "Autor: @Hitsuji Shiroi",
                ["AboutVersionLine"] = "v1.0.11.14 // DECIMA ENGINE",
                ["AboutCompatLine"] = "Compatibilidad: PC DX12 Complete Edition",
                ["AboutNoteLine"] = "Respalda siempre tus partidas antes de probar mods.",
                ["AboutFanDisclaimer"] = "Mod Manager hecho de fans para fans. Todos los derechos pertenecen a Guerrilla Games y Sony Interactive Entertainment.",
                ["AboutConnectHeader"] = "Enlaces",
                ["AboutConnectDesc"] = "Recursos y comunidad",
                ["AddMod"] = "Añadir Mod",
                ["ClearShaders"] = "Limpiar Shaders",
                ["RestoreVanilla"] = "Restaurar Vanilla",
                ["ApplyAndPlay"] = "Aplicar y Jugar",
                ["StatusReady"] = "{0}/{1} mods activos",
            },

            ["en"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["TabMods"] = "Mods",
                ["TabProfiles"] = "Profiles",
                ["TabConflicts"] = "Conflicts",
                ["TabPackager"] = "Cauldron",
                ["TabSettings"] = "Settings",
                ["TabAbout"] = "Info",
                ["Music"] = "Music",
                ["Sfx"] = "SFX",
                ["OpenGameFolder"] = "Game Folder",
                ["ThemeTribal"] = "Theme: Tribal",
                ["ThemeFocus"] = "Theme: Focus",
                ["ThemeCauldron"] = "Theme: Cauldron",
                ["VersionDetected"] = "Detected Version",
                ["QuickProfile"] = "Quick Profile...",
                ["FilterAll"] = "All",
                ["FilterActive"] = "Active",
                ["FilterConflicts"] = "Conflicts",
                ["CheckAll"] = "Enable All",
                ["UncheckAll"] = "Disable All",
                ["InspectorSummaryHeader"] = "What it does / Changes",
                ["InspectorCategoryLabel"] = "Category",
                ["InspectorCategoryAutoHint"] = "(Auto-detected • editable)",
                ["InspectorOpenNexus"] = "Open on Nexus ↗",
                ["CoreListHeader"] = "Core files & Decima routes",
                ["MoveUp"] = "Move Up",
                ["MoveDown"] = "Move Down",
                ["EmptyModsTitle"] = "No mods installed",
                ["EmptyModsDesc"] = "Drag files here or click Add Mod to get started.",
                ["EmptyModsBtn"] = "Add Mod",
                ["InspectorHeader"] = "Mod Inspector",
                ["RemoveMod"] = "Remove",
                ["ModVariation"] = "Variation",
                ["ProfCreateHeader"] = "Create Profile",
                ["ProfCreateDesc"] = "Save your current mod states and load order.",
                ["ProfNameLabel"] = "Profile Name",
                ["ProfSaveBtn"] = "Save Profile",
                ["ProfSavedHeader"] = "Saved Profiles",
                ["ProfLoadBtn"] = "Load Profile",
                ["ProfDeleteBtn"] = "Delete",
                ["ConfHeader"] = "Detected Conflicts",
                ["ConfDesc"] = "Higher-priority mods in the load order override shared files.",
                ["ConfColAsset"] = "Asset",
                ["ConfColOverridden"] = "Overridden",
                ["ConfColWinner"] = "Winner",
                ["PkgHeader"] = "Mod Packager",
                ["PkgName"] = "Name",
                ["PkgAuthor"] = "Author",
                ["PkgVersion"] = "Version",
                ["PkgCategory"] = "Category",
                ["PkgDesc"] = "Description",
                ["PkgCoverBtn"] = "Select Cover",
                ["PkgFilesLabel"] = "Included Files",
                ["PkgAddFilesBtn"] = "Add Files",
                ["PkgBuildBtn"] = "Build Package",
                // Cauldron Workshop Tools
                ["PkgPreviewHeader"] = "Package Live Preview",
                ["PkgPreviewDefaultTitle"] = "New Mod",
                ["PkgPreviewDefaultAuthor"] = "Author",
                ["PkgPreviewNoDesc"] = "No description.",
                ["PkgPreviewFilesCount"] = "{0} files included",
                ["BinInspectorHeader"] = ".bin Inspector & Validator",
                ["BinInspectorBtn"] = "Inspect .bin",
                ["BinInspectorIdle"] = "Select or drop a .bin file to inspect its header and potential conflicts.",
                ["BinInspectorEmpty"] = "No file inspected yet.",
                ["BinInspectorSize"] = "Size",
                ["BinInspectorHeaderLabel"] = "Format",
                ["BinInspectorHeaderDecima"] = "Decima Engine Archive (.bin)",
                ["BinInspectorHeaderGeneric"] = "External / auxiliary file",
                ["BinInspectorPathsFound"] = "Internal paths detected",
                ["BinInspectorNoConflict"] = "No conflicts with installed mods.",
                ["BinInspectorConflict"] = "Potential conflict with: {0}",
                ["MergerHeader"] = "Mod Merger (.hzdmod)",
                ["MergerDesc"] = "Combine 2 or more compatible mods into a single clean package.",
                ["MergerBtn"] = "Merge Selected Mods",
                ["MergerSelectTwo"] = "SELECT AT LEAST 2 MODS TO MERGE",
                ["MergerSuccess"] = "MODS MERGED // {0}",
                ["DecimaHeader"] = "Decima Engine Workshop & Folders",
                ["DecimaDesc"] = "Quick access to key directories and temporary backup cleanup.",
                ["DecimaRepoBtn"] = "Open Repository",
                ["DecimaPackedBtn"] = "Open Packed_DX12",
                ["DecimaSavesBtn"] = "Saved Games",
                ["DecimaCleanBtn"] = "Clean Temp Files",
                ["DecimaCleanDone"] = "WORKSHOP CLEANED // {0} TEMP FILES REMOVED",
                // Settings & About
                ["SetGamePathHeader"] = "Game Path",
                ["SetChangeBtn"] = "Change Path",
                ["SetNexusHeader"] = "Nexus Mods",
                ["SetNxmBtn"] = "Register nxm://",
                ["SetIniHeader"] = "Graphics Settings (.ini)",
                ["SetFov"] = "FOV",
                ["SetSharpness"] = "Sharpness",
                ["SetSaveBtn"] = "Save Settings",
                ["CrashHeader"] = "Crash Helper",
                ["CrashDesc"] = "Isolate crashing mods by testing halves of your active mod list.",
                ["CrashStatusIdle"] = "Idle",
                ["CrashStartBtn"] = "Start Diagnosis",
                ["CrashYesBtn"] = "Yes, Crashed",
                ["CrashNoBtn"] = "No, Stable",
                ["CrashCancelBtn"] = "Cancel",
                ["AboutSubtitle"] = "HZD Mod Manager",
                ["AboutDescription"] = "Mod manager for Horizon Zero Dawn Complete Edition.",
                ["AboutSpecsHeader"] = "Information",
                ["AboutAuthorLine"] = "Author: @Hitsuji Shiroi",
                ["AboutVersionLine"] = "v1.0.11.14 // DECIMA ENGINE",
                ["AboutCompatLine"] = "Compatibility: PC DX12 Complete Edition",
                ["AboutNoteLine"] = "Always back up your saves before testing mods.",
                ["AboutFanDisclaimer"] = "Mod Manager made by fans for fans. All rights belong to Guerrilla Games and Sony Interactive Entertainment.",
                ["AboutConnectHeader"] = "Links",
                ["AboutConnectDesc"] = "Resources and community",
                ["AddMod"] = "Add Mod",
                ["ClearShaders"] = "Clear Shaders",
                ["RestoreVanilla"] = "Restore Vanilla",
                ["ApplyAndPlay"] = "Apply & Play",
                ["StatusReady"] = "{0}/{1} mods active",
            },

            ["pt"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["TabMods"] = "Mods",
                ["TabProfiles"] = "Perfis",
                ["TabConflicts"] = "Conflitos",
                ["TabPackager"] = "Caldeirão",
                ["TabSettings"] = "Ajustes",
                ["TabAbout"] = "Info",
                ["Music"] = "Música",
                ["Sfx"] = "Efeitos",
                ["OpenGameFolder"] = "Pasta do jogo",
                ["ThemeTribal"] = "Tema: Tribal",
                ["ThemeFocus"] = "Tema: Foco",
                ["ThemeCauldron"] = "Tema: Caldeirão",
                ["VersionDetected"] = "Versão detectada",
                ["QuickProfile"] = "Perfil rápido...",
                ["FilterAll"] = "Todos",
                ["FilterActive"] = "Ativos",
                ["FilterConflicts"] = "Conflitos",
                ["CheckAll"] = "Ativar todos",
                ["UncheckAll"] = "Desativar todos",
                ["MoveUp"] = "Subir",
                ["MoveDown"] = "Descer",
                ["InspectorSummaryHeader"] = "O que faz / O que altera",
                ["InspectorCategoryLabel"] = "Categoria",
                ["InspectorCategoryAutoHint"] = "(Auto-detectada • editável)",
                ["InspectorOpenNexus"] = "Abrir no Nexus ↗",
                ["CoreListHeader"] = "Arquivos principais e rotas Decima",
                ["EmptyModsTitle"] = "Nenhum mod instalado",
                ["EmptyModsDesc"] = "Arraste arquivos aqui ou clique em Adicionar Mod.",
                ["EmptyModsBtn"] = "Adicionar Mod",
                ["InspectorHeader"] = "Inspetor de Mod",
                ["RemoveMod"] = "Remover",
                ["ModVariation"] = "Variação",
                ["ProfCreateHeader"] = "Criar perfil",
                ["ProfCreateDesc"] = "Salve o estado e a ordem atual dos seus mods.",
                ["ProfNameLabel"] = "Nome do perfil",
                ["ProfSaveBtn"] = "Salvar perfil",
                ["ProfSavedHeader"] = "Perfis salvos",
                ["ProfLoadBtn"] = "Carregar perfil",
                ["ProfDeleteBtn"] = "Excluir",
                ["ConfHeader"] = "Conflitos detectados",
                ["ConfDesc"] = "O mod com maior prioridade na lista sobrescreve arquivos compartilhados.",
                ["ConfColAsset"] = "Arquivo",
                ["ConfColOverridden"] = "Sobrescrito",
                ["ConfColWinner"] = "Vencedor",
                ["PkgHeader"] = "Empacotador de Mods",
                ["PkgName"] = "Nome",
                ["PkgAuthor"] = "Autor",
                ["PkgVersion"] = "Versão",
                ["PkgCategory"] = "Categoria",
                ["PkgDesc"] = "Descrição",
                ["PkgCoverBtn"] = "Selecionar capa",
                ["PkgFilesLabel"] = "Arquivos incluídos",
                ["PkgAddFilesBtn"] = "Adicionar arquivos",
                ["PkgBuildBtn"] = "Criar pacote",
                ["PkgPreviewHeader"] = "Pré-visualização do pacote",
                ["PkgPreviewDefaultTitle"] = "Novo Mod",
                ["PkgPreviewDefaultAuthor"] = "Autor",
                ["PkgPreviewNoDesc"] = "Sem descrição.",
                ["PkgPreviewFilesCount"] = "{0} arquivos incluídos",
                ["BinInspectorHeader"] = "Inspetor e Validador .bin",
                ["BinInspectorBtn"] = "Analisar .bin",
                ["BinInspectorIdle"] = "Selecione ou arraste um arquivo .bin para verificar cabeçalho e conflitos.",
                ["BinInspectorEmpty"] = "Nenhum arquivo analisado.",
                ["BinInspectorSize"] = "Tamanho",
                ["BinInspectorHeaderLabel"] = "Formato",
                ["BinInspectorHeaderDecima"] = "Arquivo Decima Engine (.bin)",
                ["BinInspectorHeaderGeneric"] = "Arquivo externo / auxiliar",
                ["BinInspectorPathsFound"] = "Caminhos internos detectados",
                ["BinInspectorNoConflict"] = "Sem conflitos com os mods instalados.",
                ["BinInspectorConflict"] = "Possível conflito com: {0}",
                ["MergerHeader"] = "Fusão de Mods (.hzdmod)",
                ["MergerDesc"] = "Combine 2 ou mais mods compatíveis em um único pacote limpo.",
                ["MergerBtn"] = "Fundir mods selecionados",
                ["MergerSelectTwo"] = "SELECIONE PELO MENOS 2 MODS PARA FUNDIR",
                ["MergerSuccess"] = "MODS FUNDIDOS // {0}",
                ["DecimaHeader"] = "Oficina e Pastas Decima Engine",
                ["DecimaDesc"] = "Acesso rápido às pastas principais e limpeza de backups temporários.",
                ["DecimaRepoBtn"] = "Abrir repositório",
                ["DecimaPackedBtn"] = "Abrir Packed_DX12",
                ["DecimaSavesBtn"] = "Jogos salvos",
                ["DecimaCleanBtn"] = "Limpar temporários",
                ["DecimaCleanDone"] = "OFICINA LIMPA // {0} ARQUIVOS TEMPORÁRIOS REMOVIDOS",
                ["SetGamePathHeader"] = "Caminho do jogo",
                ["SetChangeBtn"] = "Alterar caminho",
                ["SetNexusHeader"] = "Nexus Mods",
                ["SetNxmBtn"] = "Registrar nxm://",
                ["SetIniHeader"] = "Configurações gráficas (.ini)",
                ["SetFov"] = "FOV",
                ["SetSharpness"] = "Nitidez",
                ["SetSaveBtn"] = "Salvar ajustes",
                ["CrashHeader"] = "Assistente de falhas",
                ["CrashDesc"] = "Isole mods com problemas testando metades da lista ativa.",
                ["CrashStatusIdle"] = "Inativo",
                ["CrashStartBtn"] = "Iniciar diagnóstico",
                ["CrashYesBtn"] = "Sim, falhou",
                ["CrashNoBtn"] = "Não, estável",
                ["CrashCancelBtn"] = "Cancelar",
                ["AboutSubtitle"] = "HZD Mod Manager",
                ["AboutDescription"] = "Gerenciador de mods para Horizon Zero Dawn Complete Edition.",
                ["AboutSpecsHeader"] = "Informação",
                ["AboutAuthorLine"] = "Autor: @Hitsuji Shiroi",
                ["AboutVersionLine"] = "v1.0.11.14 // DECIMA ENGINE",
                ["AboutCompatLine"] = "Compatibilidade: PC DX12 Complete Edition",
                ["AboutNoteLine"] = "Sempre faça backup dos seus saves antes de testar mods.",
                ["AboutFanDisclaimer"] = "Mod Manager feito de fãs para fãs. Todos os direitos pertencem à Guerrilla Games e Sony Interactive Entertainment.",
                ["AboutConnectHeader"] = "Links",
                ["AboutConnectDesc"] = "Recursos e comunidade",
                ["AddMod"] = "Adicionar Mod",
                ["ClearShaders"] = "Limpar Shaders",
                ["RestoreVanilla"] = "Restaurar Vanilla",
                ["ApplyAndPlay"] = "Aplicar e Jogar",
                ["StatusReady"] = "{0}/{1} mods ativos",
            },

            ["fr"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["TabMods"] = "Mods",
                ["TabProfiles"] = "Profils",
                ["TabConflicts"] = "Conflits",
                ["TabPackager"] = "Creuset",
                ["TabSettings"] = "Paramètres",
                ["TabAbout"] = "Info",
                ["Music"] = "Musique",
                ["Sfx"] = "Effets",
                ["OpenGameFolder"] = "Dossier du jeu",
                ["ThemeTribal"] = "Thème : Tribal",
                ["ThemeFocus"] = "Thème : Focus",
                ["ThemeCauldron"] = "Thème : Creuset",
                ["VersionDetected"] = "Version détectée",
                ["QuickProfile"] = "Profil rapide...",
                ["FilterAll"] = "Tous",
                ["FilterActive"] = "Actifs",
                ["FilterConflicts"] = "Conflits",
                ["CheckAll"] = "Tout activer",
                ["UncheckAll"] = "Tout désactiver",
                ["MoveUp"] = "Monter",
                ["MoveDown"] = "Descendre",
                ["EmptyModsTitle"] = "Aucun mod installé",
                ["EmptyModsDesc"] = "Glissez des fichiers ici ou cliquez sur Ajouter un mod.",
                ["EmptyModsBtn"] = "Ajouter un mod",
                ["InspectorHeader"] = "Inspecteur de mod",
                ["RemoveMod"] = "Supprimer",
                ["ModVariation"] = "Variante",
                ["InspectorSummaryHeader"] = "Ce que fait le mod / Changements",
                ["InspectorCategoryLabel"] = "Catégorie",
                ["InspectorCategoryAutoHint"] = "(Auto-détectée • modifiable)",
                ["InspectorOpenNexus"] = "Ouvrir sur Nexus ↗",
                ["CoreListHeader"] = "Fichiers principaux et routes Decima",
                ["ProfCreateHeader"] = "Créer un profil",
                ["ProfCreateDesc"] = "Enregistrez l'état et l'ordre actuel de vos mods.",
                ["ProfNameLabel"] = "Nom du profil",
                ["ProfSaveBtn"] = "Enregistrer",
                ["ProfSavedHeader"] = "Profils enregistrés",
                ["ProfLoadBtn"] = "Charger",
                ["ProfDeleteBtn"] = "Supprimer",
                ["ConfHeader"] = "Conflits détectés",
                ["ConfDesc"] = "Le mod prioritaire remplace les fichiers partagés.",
                ["ConfColAsset"] = "Fichier",
                ["ConfColOverridden"] = "Remplacé",
                ["ConfColWinner"] = "Gagnant",
                ["PkgHeader"] = "Empaqueteur de mods",
                ["PkgName"] = "Nom",
                ["PkgAuthor"] = "Auteur",
                ["PkgVersion"] = "Version",
                ["PkgCategory"] = "Catégorie",
                ["PkgDesc"] = "Description",
                ["PkgCoverBtn"] = "Choisir une image",
                ["PkgFilesLabel"] = "Fichiers inclus",
                ["PkgAddFilesBtn"] = "Ajouter fichiers",
                ["PkgBuildBtn"] = "Créer le paquet",
                ["PkgPreviewHeader"] = "Aperçu en direct du paquet",
                ["PkgPreviewDefaultTitle"] = "Nouveau Mod",
                ["PkgPreviewDefaultAuthor"] = "Auteur",
                ["PkgPreviewNoDesc"] = "Aucune description.",
                ["PkgPreviewFilesCount"] = "{0} fichiers inclus",
                ["BinInspectorHeader"] = "Inspecteur et Validateur .bin",
                ["BinInspectorBtn"] = "Analyser .bin",
                ["BinInspectorIdle"] = "Sélectionnez ou déposez un fichier .bin pour vérifier son en-tête et ses conflits.",
                ["BinInspectorEmpty"] = "Aucun fichier analysé.",
                ["BinInspectorSize"] = "Taille",
                ["BinInspectorHeaderLabel"] = "Format",
                ["BinInspectorHeaderDecima"] = "Archive Decima Engine (.bin)",
                ["BinInspectorHeaderGeneric"] = "Fichier externe / auxiliaire",
                ["BinInspectorPathsFound"] = "Chemins internes détectés",
                ["BinInspectorNoConflict"] = "Aucun conflit avec les mods installés.",
                ["BinInspectorConflict"] = "Conflit potentiel avec : {0}",
                ["MergerHeader"] = "Fusionneur de Mods (.hzdmod)",
                ["MergerDesc"] = "Combinez 2 mods compatibles ou plus en un seul paquet propre.",
                ["MergerBtn"] = "Fusionner les mods sélectionnés",
                ["MergerSelectTwo"] = "SÉLECTIONNEZ AU MOINS 2 MODS À FUSIONNER",
                ["MergerSuccess"] = "MODS FUSIONNÉS // {0}",
                ["DecimaHeader"] = "Atelier et Dossiers Decima Engine",
                ["DecimaDesc"] = "Accès direct aux dossiers clés et nettoyage des sauvegardes temporaires.",
                ["DecimaRepoBtn"] = "Ouvrir dépôt",
                ["DecimaPackedBtn"] = "Ouvrir Packed_DX12",
                ["DecimaSavesBtn"] = "Sauvegardes",
                ["DecimaCleanBtn"] = "Nettoyer temporaires",
                ["DecimaCleanDone"] = "ATELIER NETTOYÉ // {0} FICHIERS TEMPORAIRES SUPPRIMÉS",
                ["SetGamePathHeader"] = "Chemin du jeu",
                ["SetChangeBtn"] = "Modifier",
                ["SetNexusHeader"] = "Nexus Mods",
                ["SetNxmBtn"] = "Enregistrer nxm://",
                ["SetIniHeader"] = "Paramètres graphiques (.ini)",
                ["SetFov"] = "FOV",
                ["SetSharpness"] = "Netteté",
                ["SetSaveBtn"] = "Enregistrer",
                ["CrashHeader"] = "Assistant de plantage",
                ["CrashDesc"] = "Isolez les mods défectueux par dichotomie.",
                ["CrashStatusIdle"] = "Inactif",
                ["CrashStartBtn"] = "Démarrer",
                ["CrashYesBtn"] = "Oui, planté",
                ["CrashNoBtn"] = "Non, stable",
                ["CrashCancelBtn"] = "Annuler",
                ["AboutSubtitle"] = "HZD Mod Manager",
                ["AboutDescription"] = "Gestionnaire de mods pour Horizon Zero Dawn Complete Edition.",
                ["AboutSpecsHeader"] = "Informations",
                ["AboutAuthorLine"] = "Auteur : @Hitsuji Shiroi",
                ["AboutVersionLine"] = "v1.0.11.14 // DECIMA ENGINE",
                ["AboutCompatLine"] = "Compatibilité : PC DX12 Complete Edition",
                ["AboutNoteLine"] = "Sauvegardez toujours vos parties avant de tester des mods.",
                ["AboutFanDisclaimer"] = "Mod Manager faits par des fans pour des fans. Tous droits réservés à Guerrilla Games et Sony Interactive Entertainment.",
                ["AboutConnectHeader"] = "Liens",
                ["AboutConnectDesc"] = "Ressources et communauté",
                ["AddMod"] = "Ajouter un mod",
                ["ClearShaders"] = "Vider Shaders",
                ["RestoreVanilla"] = "Restaurer Vanilla",
                ["ApplyAndPlay"] = "Appliquer et Jouer",
                ["StatusReady"] = "{0}/{1} mods actifs",
            },

            ["de"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["TabMods"] = "Mods",
                ["TabProfiles"] = "Profile",
                ["TabConflicts"] = "Konflikte",
                ["TabPackager"] = "Brutstätte",
                ["TabSettings"] = "Einstellungen",
                ["TabAbout"] = "Info",
                ["Music"] = "Musik",
                ["Sfx"] = "Effekte",
                ["OpenGameFolder"] = "Spielordner",
                ["ThemeTribal"] = "Design: Stamm",
                ["ThemeFocus"] = "Design: Fokus",
                ["ThemeCauldron"] = "Design: Brutstätte",
                ["VersionDetected"] = "Erkannte Version",
                ["QuickProfile"] = "Schnellprofil...",
                ["FilterAll"] = "Alle",
                ["FilterActive"] = "Aktiv",
                ["FilterConflicts"] = "Konflikte",
                ["CheckAll"] = "Alle aktivieren",
                ["UncheckAll"] = "Alle deaktivieren",
                ["MoveUp"] = "Nach oben",
                ["MoveDown"] = "Nach unten",
                ["InspectorSummaryHeader"] = "Funktion / Änderungen",
                ["InspectorCategoryLabel"] = "Kategorie",
                ["InspectorCategoryAutoHint"] = "(Automatisch • bearbeitbar)",
                ["InspectorOpenNexus"] = "Auf Nexus öffnen ↗",
                ["CoreListHeader"] = "Kerndateien & Decima-Pfade",
                ["EmptyModsTitle"] = "Keine Mods installiert",
                ["EmptyModsDesc"] = "Dateien hierher ziehen oder Mod hinzufügen klicken.",
                ["EmptyModsBtn"] = "Mod hinzufügen",
                ["InspectorHeader"] = "Mod-Inspektor",
                ["RemoveMod"] = "Entfernen",
                ["ModVariation"] = "Variante",
                ["ProfCreateHeader"] = "Profil erstellen",
                ["ProfCreateDesc"] = "Aktuellen Mod-Status und Ladereihenfolge speichern.",
                ["ProfNameLabel"] = "Profilname",
                ["ProfSaveBtn"] = "Speichern",
                ["ProfSavedHeader"] = "Gespeicherte Profile",
                ["ProfLoadBtn"] = "Laden",
                ["ProfDeleteBtn"] = "Löschen",
                ["ConfHeader"] = "Erkannte Konflikte",
                ["ConfDesc"] = "Mods mit höherer Priorität überschreiben gemeinsame Dateien.",
                ["ConfColAsset"] = "Datei",
                ["ConfColOverridden"] = "Überschrieben",
                ["ConfColWinner"] = "Gewinner",
                ["PkgHeader"] = "Mod-Packer",
                ["PkgName"] = "Name",
                ["PkgAuthor"] = "Autor",
                ["PkgVersion"] = "Version",
                ["PkgCategory"] = "Kategorie",
                ["PkgDesc"] = "Beschreibung",
                ["PkgCoverBtn"] = "Cover wählen",
                ["PkgFilesLabel"] = "Enthaltene Dateien",
                ["PkgAddFilesBtn"] = "Dateien hinzufügen",
                ["PkgBuildBtn"] = "Paket erstellen",
                ["PkgPreviewHeader"] = "Live-Paketvorschau",
                ["PkgPreviewDefaultTitle"] = "Neuer Mod",
                ["PkgPreviewDefaultAuthor"] = "Autor",
                ["PkgPreviewNoDesc"] = "Keine Beschreibung.",
                ["PkgPreviewFilesCount"] = "{0} Dateien enthalten",
                ["BinInspectorHeader"] = ".bin-Inspektor & Validator",
                ["BinInspectorBtn"] = ".bin prüfen",
                ["BinInspectorIdle"] = "Wähle oder ziehe eine .bin-Datei hierher, um Header und Konflikte zu prüfen.",
                ["BinInspectorEmpty"] = "Keine Datei analysiert.",
                ["BinInspectorSize"] = "Größe",
                ["BinInspectorHeaderLabel"] = "Format",
                ["BinInspectorHeaderDecima"] = "Decima Engine Archiv (.bin)",
                ["BinInspectorHeaderGeneric"] = "Externe / Hilfsdatei",
                ["BinInspectorPathsFound"] = "Erkannte interne Pfade",
                ["BinInspectorNoConflict"] = "Keine Konflikte mit installierten Mods.",
                ["BinInspectorConflict"] = "Möglicher Konflikt mit: {0}",
                ["MergerHeader"] = "Mod-Merger (.hzdmod)",
                ["MergerDesc"] = "Kombiniere 2 oder mehr kompatible Mods in einem sauberen Paket.",
                ["MergerBtn"] = "Ausgewählte Mods zusammenführen",
                ["MergerSelectTwo"] = "WÄHLE MINDESTENS 2 MODS ZUM ZUSAMMENFÜHREN",
                ["MergerSuccess"] = "MODS ZUSAMMENGEFÜHRT // {0}",
                ["DecimaHeader"] = "Decima Engine Werkstatt & Ordner",
                ["DecimaDesc"] = "Direktzugriff auf wichtige Ordner und Bereinigung temporärer Backups.",
                ["DecimaRepoBtn"] = "Repository öffnen",
                ["DecimaPackedBtn"] = "Packed_DX12 öffnen",
                ["DecimaSavesBtn"] = "Spielstände",
                ["DecimaCleanBtn"] = "Temporäre bereinigen",
                ["DecimaCleanDone"] = "WERKSTATT BEREINIGT // {0} TEMPORÄRE DATEIEN ENTFERNT",
                ["SetGamePathHeader"] = "Spielpfad",
                ["SetChangeBtn"] = "Pfad ändern",
                ["SetNexusHeader"] = "Nexus Mods",
                ["SetNxmBtn"] = "nxm:// registrieren",
                ["SetIniHeader"] = "Grafikeinstellungen (.ini)",
                ["SetFov"] = "FOV",
                ["SetSharpness"] = "Schärfe",
                ["SetSaveBtn"] = "Speichern",
                ["CrashHeader"] = "Absturz-Helfer",
                ["CrashDesc"] = "Fehlerhafte Mods durch Halbieren der aktiven Liste isolieren.",
                ["CrashStatusIdle"] = "Inaktiv",
                ["CrashStartBtn"] = "Diagnose starten",
                ["CrashYesBtn"] = "Ja, abgestürzt",
                ["CrashNoBtn"] = "Nein, stabil",
                ["CrashCancelBtn"] = "Abbrechen",
                ["AboutSubtitle"] = "HZD Mod Manager",
                ["AboutDescription"] = "Mod-Manager für Horizon Zero Dawn Complete Edition.",
                ["AboutSpecsHeader"] = "Informationen",
                ["AboutAuthorLine"] = "Autor: @Hitsuji Shiroi",
                ["AboutVersionLine"] = "v1.0.11.14 // DECIMA ENGINE",
                ["AboutCompatLine"] = "Kompatibilität: PC DX12 Complete Edition",
                ["AboutNoteLine"] = "Sichere immer deine Spielstände, bevor du Mods testest.",
                ["AboutFanDisclaimer"] = "Mod Manager von Fans für Fans. Alle Rechte liegen bei Guerrilla Games und Sony Interactive Entertainment.",
                ["AboutConnectHeader"] = "Links",
                ["AboutConnectDesc"] = "Ressourcen und Community",
                ["AddMod"] = "Mod hinzufügen",
                ["ClearShaders"] = "Shader löschen",
                ["RestoreVanilla"] = "Vanilla wiederherstellen",
                ["ApplyAndPlay"] = "Anwenden & Spielen",
                ["StatusReady"] = "{0}/{1} Mods aktiv",
            },

            ["it"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["TabMods"] = "Mod",
                ["TabProfiles"] = "Profili",
                ["TabConflicts"] = "Conflitti",
                ["TabPackager"] = "Calderone",
                ["TabSettings"] = "Impostazioni",
                ["TabAbout"] = "Info",
                ["Music"] = "Musica",
                ["Sfx"] = "Effetti",
                ["OpenGameFolder"] = "Cartella gioco",
                ["ThemeTribal"] = "Tema: Tribale",
                ["ThemeFocus"] = "Tema: Focus",
                ["ThemeCauldron"] = "Tema: Calderone",
                ["VersionDetected"] = "Versione rilevata",
                ["QuickProfile"] = "Profilo rapido...",
                ["FilterAll"] = "Tutti",
                ["FilterActive"] = "Attivi",
                ["FilterConflicts"] = "Conflitti",
                ["CheckAll"] = "Attiva tutti",
                ["UncheckAll"] = "Disattiva tutti",
                ["MoveUp"] = "Sposta su",
                ["MoveDown"] = "Sposta giù",
                ["InspectorSummaryHeader"] = "Cosa fa / Modifiche",
                ["InspectorCategoryLabel"] = "Categoria",
                ["InspectorCategoryAutoHint"] = "(Auto-rilevata • modificabile)",
                ["InspectorOpenNexus"] = "Apri su Nexus ↗",
                ["CoreListHeader"] = "File principali e percorsi Decima",
                ["EmptyModsTitle"] = "Nessuna mod installata",
                ["EmptyModsDesc"] = "Trascina i file qui o clicca Aggiungi Mod.",
                ["EmptyModsBtn"] = "Aggiungi Mod",
                ["InspectorHeader"] = "Ispettore Mod",
                ["RemoveMod"] = "Rimuovi",
                ["ModVariation"] = "Variante",
                ["ProfCreateHeader"] = "Crea profilo",
                ["ProfCreateDesc"] = "Salva stato e ordine attuale delle mod.",
                ["ProfNameLabel"] = "Nome profilo",
                ["ProfSaveBtn"] = "Salva profilo",
                ["ProfSavedHeader"] = "Profili salvati",
                ["ProfLoadBtn"] = "Carica profilo",
                ["ProfDeleteBtn"] = "Elimina",
                ["ConfHeader"] = "Conflitti rilevati",
                ["ConfDesc"] = "La mod con priorità più alta sovrascrive i file condivisi.",
                ["ConfColAsset"] = "File",
                ["ConfColOverridden"] = "Sovrascritto",
                ["ConfColWinner"] = "Vincitore",
                ["PkgHeader"] = "Creatore pacchetti Mod",
                ["PkgName"] = "Nome",
                ["PkgAuthor"] = "Autore",
                ["PkgVersion"] = "Versione",
                ["PkgCategory"] = "Categoria",
                ["PkgDesc"] = "Descrizione",
                ["PkgCoverBtn"] = "Seleziona copertina",
                ["PkgFilesLabel"] = "File inclusi",
                ["PkgAddFilesBtn"] = "Aggiungi file",
                ["PkgBuildBtn"] = "Crea pacchetto",
                ["PkgPreviewHeader"] = "Anteprima pacchetto",
                ["PkgPreviewDefaultTitle"] = "Nuova Mod",
                ["PkgPreviewDefaultAuthor"] = "Autore",
                ["PkgPreviewNoDesc"] = "Nessuna descrizione.",
                ["PkgPreviewFilesCount"] = "{0} file inclusi",
                ["BinInspectorHeader"] = "Ispettore e Validatore .bin",
                ["BinInspectorBtn"] = "Analizza .bin",
                ["BinInspectorIdle"] = "Seleziona o trascina un file .bin per verificarne intestazione e conflitti.",
                ["BinInspectorEmpty"] = "Nessun file analizzato.",
                ["BinInspectorSize"] = "Dimensione",
                ["BinInspectorHeaderLabel"] = "Formato",
                ["BinInspectorHeaderDecima"] = "Archivio Decima Engine (.bin)",
                ["BinInspectorHeaderGeneric"] = "File esterno / ausiliario",
                ["BinInspectorPathsFound"] = "Percorsi interni rilevati",
                ["BinInspectorNoConflict"] = "Nessun conflitto con le mod installate.",
                ["BinInspectorConflict"] = "Possibile conflitto con: {0}",
                ["MergerHeader"] = "Fusione Mod (.hzdmod)",
                ["MergerDesc"] = "Unisci 2 o più mod compatibili in un unico pacchetto pulito.",
                ["MergerBtn"] = "Unisci mod selezionate",
                ["MergerSelectTwo"] = "SELEZIONA ALMENO 2 MOD DA UNIRE",
                ["MergerSuccess"] = "MOD UNITE // {0}",
                ["DecimaHeader"] = "Officina e Cartelle Decima Engine",
                ["DecimaDesc"] = "Accesso diretto alle cartelle principali e pulizia backup temporanei.",
                ["DecimaRepoBtn"] = "Apri repository",
                ["DecimaPackedBtn"] = "Apri Packed_DX12",
                ["DecimaSavesBtn"] = "Salvataggi",
                ["DecimaCleanBtn"] = "Pulisci temporanei",
                ["DecimaCleanDone"] = "OFFICINA PULITA // {0} FILE TEMPORANEI RIMOSSI",
                ["SetGamePathHeader"] = "Percorso gioco",
                ["SetChangeBtn"] = "Cambia percorso",
                ["SetNexusHeader"] = "Nexus Mods",
                ["SetNxmBtn"] = "Registra nxm://",
                ["SetIniHeader"] = "Impostazioni grafiche (.ini)",
                ["SetFov"] = "FOV",
                ["SetSharpness"] = "Nitidezza",
                ["SetSaveBtn"] = "Salva",
                ["CrashHeader"] = "Assistente crash",
                ["CrashDesc"] = "Isola le mod problematiche dividendo la lista attiva.",
                ["CrashStatusIdle"] = "Inattivo",
                ["CrashStartBtn"] = "Avvia diagnosi",
                ["CrashYesBtn"] = "Sì, crashato",
                ["CrashNoBtn"] = "No, stabile",
                ["CrashCancelBtn"] = "Annulla",
                ["AboutSubtitle"] = "HZD Mod Manager",
                ["AboutDescription"] = "Gestore mod per Horizon Zero Dawn Complete Edition.",
                ["AboutSpecsHeader"] = "Informazioni",
                ["AboutAuthorLine"] = "Autore: @Hitsuji Shiroi",
                ["AboutVersionLine"] = "v1.0.11.14 // DECIMA ENGINE",
                ["AboutCompatLine"] = "Compatibilità: PC DX12 Complete Edition",
                ["AboutNoteLine"] = "Esegui sempre un backup dei salvataggi prima di provare mod.",
                ["AboutFanDisclaimer"] = "Mod Manager creati dai fan per i fan. Tutti i diritti appartengono a Guerrilla Games e Sony Interactive Entertainment.",
                ["AboutConnectHeader"] = "Collegamenti",
                ["AboutConnectDesc"] = "Risorse e community",
                ["AddMod"] = "Aggiungi Mod",
                ["ClearShaders"] = "Pulisci Shader",
                ["RestoreVanilla"] = "Ripristina Vanilla",
                ["ApplyAndPlay"] = "Applica e Gioca",
                ["StatusReady"] = "{0}/{1} mod attive",
            },

            ["ru"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["TabMods"] = "Моды",
                ["TabProfiles"] = "Профили",
                ["TabConflicts"] = "Конфликты",
                ["TabPackager"] = "Котёл",
                ["TabSettings"] = "Настройки",
                ["TabAbout"] = "Инфо",
                ["Music"] = "Музыка",
                ["Sfx"] = "Звуки",
                ["OpenGameFolder"] = "Папка игры",
                ["ThemeTribal"] = "Тема: Племя",
                ["ThemeFocus"] = "Тема: Визер",
                ["ThemeCauldron"] = "Тема: Котёл",
                ["VersionDetected"] = "Версия игры",
                ["QuickProfile"] = "Быстрый профиль...",
                ["FilterAll"] = "Все",
                ["FilterActive"] = "Активные",
                ["FilterConflicts"] = "Конфликты",
                ["CheckAll"] = "Включить все",
                ["UncheckAll"] = "Отключить все",
                ["MoveUp"] = "Вверх",
                ["MoveDown"] = "Вниз",
                ["InspectorSummaryHeader"] = "Что делает / Изменения",
                ["InspectorCategoryLabel"] = "Категория",
                ["InspectorCategoryAutoHint"] = "(Автоопределение • изменяемо)",
                ["InspectorOpenNexus"] = "Открыть на Nexus ↗",
                ["CoreListHeader"] = "Основные файлы и пути Decima",
                ["EmptyModsTitle"] = "Моды не установлены",
                ["EmptyModsDesc"] = "Перетащите файлы сюда или нажмите Добавить мод.",
                ["EmptyModsBtn"] = "Добавить мод",
                ["InspectorHeader"] = "Инспектор мода",
                ["RemoveMod"] = "Удалить",
                ["ModVariation"] = "Вариант",
                ["ProfCreateHeader"] = "Создать профиль",
                ["ProfCreateDesc"] = "Сохранить текущее состояние и порядок модов.",
                ["ProfNameLabel"] = "Имя профиля",
                ["ProfSaveBtn"] = "Сохранить",
                ["ProfSavedHeader"] = "Сохранённые профили",
                ["ProfLoadBtn"] = "Загрузить",
                ["ProfDeleteBtn"] = "Удалить",
                ["ConfHeader"] = "Обнаруженные конфликты",
                ["ConfDesc"] = "Мод с более высоким приоритетом перезаписывает общие файлы.",
                ["ConfColAsset"] = "Файл",
                ["ConfColOverridden"] = "Перезаписан",
                ["ConfColWinner"] = "Победитель",
                ["PkgHeader"] = "Упаковщик модов",
                ["PkgName"] = "Название",
                ["PkgAuthor"] = "Автор",
                ["PkgVersion"] = "Версия",
                ["PkgCategory"] = "Категория",
                ["PkgDesc"] = "Описание",
                ["PkgCoverBtn"] = "Выбрать обложку",
                ["PkgFilesLabel"] = "Включённые файлы",
                ["PkgAddFilesBtn"] = "Добавить файлы",
                ["PkgBuildBtn"] = "Создать пакет",
                ["PkgPreviewHeader"] = "Предпросмотр пакета",
                ["PkgPreviewDefaultTitle"] = "Новый мод",
                ["PkgPreviewDefaultAuthor"] = "Автор",
                ["PkgPreviewNoDesc"] = "Без описания.",
                ["PkgPreviewFilesCount"] = "Файлов в пакете: {0}",
                ["BinInspectorHeader"] = "Инспектор и валидатор .bin",
                ["BinInspectorBtn"] = "Проверить .bin",
                ["BinInspectorIdle"] = "Выберите или перетащите .bin файл для проверки заголовка и конфликтов.",
                ["BinInspectorEmpty"] = "Файл не выбран.",
                ["BinInspectorSize"] = "Размер",
                ["BinInspectorHeaderLabel"] = "Формат",
                ["BinInspectorHeaderDecima"] = "Архив Decima Engine (.bin)",
                ["BinInspectorHeaderGeneric"] = "Внешний / вспомогательный файл",
                ["BinInspectorPathsFound"] = "Найдено внутренних путей",
                ["BinInspectorNoConflict"] = "Конфликтов с установленными модами нет.",
                ["BinInspectorConflict"] = "Возможен конфликт с: {0}",
                ["MergerHeader"] = "Объединение модов (.hzdmod)",
                ["MergerDesc"] = "Объедините 2 или более совместимых мода в один чистый пакет.",
                ["MergerBtn"] = "Объединить выбранные моды",
                ["MergerSelectTwo"] = "ВЫБЕРИТЕ МИНИМУМ 2 МОДА ДЛЯ ОБЪЕДИНЕНИЯ",
                ["MergerSuccess"] = "МОДЫ ОБЪЕДИНЕНЫ // {0}",
                ["DecimaHeader"] = "Мастерская и папки Decima Engine",
                ["DecimaDesc"] = "Быстрый доступ к основным папкам и очистка временных файлов.",
                ["DecimaRepoBtn"] = "Открыть репозиторий",
                ["DecimaPackedBtn"] = "Открыть Packed_DX12",
                ["DecimaSavesBtn"] = "Сохранения игры",
                ["DecimaCleanBtn"] = "Очистить временные",
                ["DecimaCleanDone"] = "МАСТЕРСКАЯ ОЧИЩЕНА // УДАЛЕНО ВРЕМЕННЫХ ФАЙЛОВ: {0}",
                ["SetGamePathHeader"] = "Путь к игре",
                ["SetChangeBtn"] = "Изменить",
                ["SetNexusHeader"] = "Nexus Mods",
                ["SetNxmBtn"] = "Регистрация nxm://",
                ["SetIniHeader"] = "Настройки графики (.ini)",
                ["SetFov"] = "FOV",
                ["SetSharpness"] = "Резкость",
                ["SetSaveBtn"] = "Сохранить",
                ["CrashHeader"] = "Поиск вылетов",
                ["CrashDesc"] = "Найдите проблемный мод методом деления списка пополам.",
                ["CrashStatusIdle"] = "Ожидание",
                ["CrashStartBtn"] = "Начать диагностику",
                ["CrashYesBtn"] = "Да, вылет",
                ["CrashNoBtn"] = "Нет, стабильно",
                ["CrashCancelBtn"] = "Отмена",
                ["AboutSubtitle"] = "HZD Mod Manager",
                ["AboutDescription"] = "Менеджер модов для Horizon Zero Dawn Complete Edition.",
                ["AboutSpecsHeader"] = "Информация",
                ["AboutAuthorLine"] = "Автор: @Hitsuji Shiroi",
                ["AboutVersionLine"] = "v1.0.11.14 // DECIMA ENGINE",
                ["AboutCompatLine"] = "Совместимость: PC DX12 Complete Edition",
                ["AboutNoteLine"] = "Всегда делайте резервную копию сохранений перед установкой модов.",
                ["AboutFanDisclaimer"] = "Mod Manager созданы фанатами для фанатов. Все права принадлежат Guerrilla Games и Sony Interactive Entertainment.",
                ["AboutConnectHeader"] = "Ссылки",
                ["AboutConnectDesc"] = "Ресурсы и сообщество",
                ["AddMod"] = "Добавить мод",
                ["ClearShaders"] = "Очистить шейдеры",
                ["RestoreVanilla"] = "Вернуть оригинал",
                ["ApplyAndPlay"] = "Применить и играть",
                ["StatusReady"] = "Активно модов: {0}/{1}",
            },

            ["ja"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["TabMods"] = "MOD",
                ["TabProfiles"] = "プロファイル",
                ["TabConflicts"] = "競合",
                ["TabPackager"] = "機械炉",
                ["TabSettings"] = "設定",
                ["TabAbout"] = "情報",
                ["Music"] = "BGM",
                ["Sfx"] = "効果音",
                ["OpenGameFolder"] = "ゲームフォルダ",
                ["ThemeTribal"] = "テーマ: 部族",
                ["ThemeFocus"] = "テーマ: フォーカス",
                ["ThemeCauldron"] = "テーマ: 機械炉",
                ["VersionDetected"] = "検出バージョン",
                ["QuickProfile"] = "クイックプロファイル...",
                ["FilterAll"] = "すべて",
                ["FilterActive"] = "有効",
                ["FilterConflicts"] = "競合",
                ["CheckAll"] = "すべて有効化",
                ["UncheckAll"] = "すべて無効化",
                ["MoveUp"] = "上へ",
                ["MoveDown"] = "下へ",
                ["InspectorSummaryHeader"] = "機能・変更内容",
                ["InspectorCategoryLabel"] = "カテゴリ",
                ["InspectorCategoryAutoHint"] = "（自動検出・変更可能）",
                ["InspectorOpenNexus"] = "Nexusで開く ↗",
                ["CoreListHeader"] = "コアファイルとDecimaパス",
                ["EmptyModsTitle"] = "MODがインストールされていません",
                ["EmptyModsDesc"] = "ファイルをドラッグするか「MODを追加」をクリックしてください。",
                ["EmptyModsBtn"] = "MODを追加",
                ["InspectorHeader"] = "MODインスペクター",
                ["RemoveMod"] = "削除",
                ["ModVariation"] = "バリエーション",
                ["ProfCreateHeader"] = "プロファイル作成",
                ["ProfCreateDesc"] = "現在のMOD状態とロード順を保存します。",
                ["ProfNameLabel"] = "プロファイル名",
                ["ProfSaveBtn"] = "保存",
                ["ProfSavedHeader"] = "保存済みプロファイル",
                ["ProfLoadBtn"] = "読み込み",
                ["ProfDeleteBtn"] = "削除",
                ["ConfHeader"] = "検出された競合",
                ["ConfDesc"] = "優先度の高いMODが共有ファイルを上書きします。",
                ["ConfColAsset"] = "アセット",
                ["ConfColOverridden"] = "上書き元",
                ["ConfColWinner"] = "優先MOD",
                ["PkgHeader"] = "MODパッケージャー",
                ["PkgName"] = "名前",
                ["PkgAuthor"] = "作成者",
                ["PkgVersion"] = "バージョン",
                ["PkgCategory"] = "カテゴリ",
                ["PkgDesc"] = "説明",
                ["PkgCoverBtn"] = "カバー選択",
                ["PkgFilesLabel"] = "含まれるファイル",
                ["PkgAddFilesBtn"] = "ファイル追加",
                ["PkgBuildBtn"] = "パッケージ作成",
                ["PkgPreviewHeader"] = "パッケージのライブプレビュー",
                ["PkgPreviewDefaultTitle"] = "新規MOD",
                ["PkgPreviewDefaultAuthor"] = "作成者",
                ["PkgPreviewNoDesc"] = "説明なし。",
                ["PkgPreviewFilesCount"] = "{0} 個のファイルが含まれています",
                ["BinInspectorHeader"] = ".bin インスペクター＆検証ツール",
                ["BinInspectorBtn"] = ".bin を解析",
                ["BinInspectorIdle"] = ".bin ファイルを選択またはドラッグしてヘッダーと競合を確認します。",
                ["BinInspectorEmpty"] = "解析されたファイルはありません。",
                ["BinInspectorSize"] = "サイズ",
                ["BinInspectorHeaderLabel"] = "形式",
                ["BinInspectorHeaderDecima"] = "Decima Engine アーカイブ (.bin)",
                ["BinInspectorHeaderGeneric"] = "外部 / 補助ファイル",
                ["BinInspectorPathsFound"] = "検出された内部パス",
                ["BinInspectorNoConflict"] = "インストール済みMODとの競合はありません。",
                ["BinInspectorConflict"] = "競合の可能性: {0}",
                ["MergerHeader"] = "MODマージャー (.hzdmod)",
                ["MergerDesc"] = "互換性のある2つ以上のMODを1つのパッケージに統合します。",
                ["MergerBtn"] = "選択したMODを統合",
                ["MergerSelectTwo"] = "統合するには2つ以上のMODを選択してください",
                ["MergerSuccess"] = "MOD統合完了 // {0}",
                ["DecimaHeader"] = "Decima Engine ワークショップ＆フォルダ",
                ["DecimaDesc"] = "主要フォルダへのアクセスと一時バックアップの削除。",
                ["DecimaRepoBtn"] = "リポジトリを開く",
                ["DecimaPackedBtn"] = "Packed_DX12を開く",
                ["DecimaSavesBtn"] = "セーブデータ",
                ["DecimaCleanBtn"] = "一時ファイル削除",
                ["DecimaCleanDone"] = "クリーンアップ完了 // {0} 個の一時ファイルを削除",
                ["SetGamePathHeader"] = "ゲームパス",
                ["SetChangeBtn"] = "パス変更",
                ["SetNexusHeader"] = "Nexus Mods",
                ["SetNxmBtn"] = "nxm:// 登録",
                ["SetIniHeader"] = "グラフィック設定 (.ini)",
                ["SetFov"] = "視野角 (FOV)",
                ["SetSharpness"] = "シャープネス",
                ["SetSaveBtn"] = "設定を保存",
                ["CrashHeader"] = "クラッシュ診断ヘルパー",
                ["CrashDesc"] = "有効なMODを半分ずつテストして原因のMODを特定します。",
                ["CrashStatusIdle"] = "待機中",
                ["CrashStartBtn"] = "診断開始",
                ["CrashYesBtn"] = "はい、クラッシュした",
                ["CrashNoBtn"] = "いいえ、安定",
                ["CrashCancelBtn"] = "キャンセル",
                ["AboutSubtitle"] = "HZD Mod Manager",
                ["AboutDescription"] = "Horizon Zero Dawn Complete Edition 用のMODマネージャー。",
                ["AboutSpecsHeader"] = "情報",
                ["AboutAuthorLine"] = "作成者: @Hitsuji Shiroi",
                ["AboutVersionLine"] = "v1.0.11.14 // DECIMA ENGINE",
                ["AboutCompatLine"] = "対応環境: PC DX12 Complete Edition",
                ["AboutNoteLine"] = "MODを試す前に必ずセーブデータをバックアップしてください。",
                ["AboutFanDisclaimer"] = "ファンによるファンのためのMod Managerです。すべての権利はGuerrilla GamesおよびSony Interactive Entertainmentに帰属します。",
                ["AboutConnectHeader"] = "リンク",
                ["AboutConnectDesc"] = "リソースとコミュニティ",
                ["AddMod"] = "MODを追加",
                ["ClearShaders"] = "シェーダー削除",
                ["RestoreVanilla"] = "バニラに戻す",
                ["ApplyAndPlay"] = "適用してプレイ",
                ["StatusReady"] = "{0}/{1} MOD有効",
            },

            ["ko"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["TabMods"] = "모드",
                ["TabProfiles"] = "프로필",
                ["TabConflicts"] = "충돌",
                ["TabPackager"] = "가마솥",
                ["TabSettings"] = "설정",
                ["TabAbout"] = "정보",
                ["Music"] = "음악",
                ["Sfx"] = "효과음",
                ["OpenGameFolder"] = "게임 폴더",
                ["ThemeTribal"] = "테마: 부족",
                ["ThemeFocus"] = "테마: 포커스",
                ["ThemeCauldron"] = "테마: 가마솥",
                ["VersionDetected"] = "감지된 버전",
                ["QuickProfile"] = "빠른 프로필...",
                ["FilterAll"] = "전체",
                ["FilterActive"] = "활성",
                ["FilterConflicts"] = "충돌",
                ["CheckAll"] = "모두 활성화",
                ["UncheckAll"] = "모두 비활성화",
                ["MoveUp"] = "위로",
                ["MoveDown"] = "아래로",
                ["InspectorSummaryHeader"] = "기능 및 변경 사항",
                ["InspectorCategoryLabel"] = "카테고리",
                ["InspectorCategoryAutoHint"] = "(자동 감지됨 • 편집 가능)",
                ["InspectorOpenNexus"] = "Nexus에서 열기 ↗",
                ["CoreListHeader"] = "코어 파일 및 Decima 경로",
                ["EmptyModsTitle"] = "설치된 모드 없음",
                ["EmptyModsDesc"] = "여기에 파일을 끌어다 놓거나 모드 추가를 클릭하세요.",
                ["EmptyModsBtn"] = "모드 추가",
                ["InspectorHeader"] = "모드 검사기",
                ["RemoveMod"] = "제거",
                ["ModVariation"] = "변형",
                ["ProfCreateHeader"] = "프로필 생성",
                ["ProfCreateDesc"] = "현재 모드 상태와 로드 순서를 저장합니다.",
                ["ProfNameLabel"] = "프로필 이름",
                ["ProfSaveBtn"] = "저장",
                ["ProfSavedHeader"] = "저장된 프로필",
                ["ProfLoadBtn"] = "불러오기",
                ["ProfDeleteBtn"] = "삭제",
                ["ConfHeader"] = "감지된 충돌",
                ["ConfDesc"] = "우선순위가 높은 모드가 공유 파일을 덮어씁니다.",
                ["ConfColAsset"] = "에셋",
                ["ConfColOverridden"] = "덮어씌워짐",
                ["ConfColWinner"] = "우선 모드",
                ["PkgHeader"] = "모드 패키저",
                ["PkgName"] = "이름",
                ["PkgAuthor"] = "제작자",
                ["PkgVersion"] = "버전",
                ["PkgCategory"] = "카테고리",
                ["PkgDesc"] = "설명",
                ["PkgCoverBtn"] = "표지 선택",
                ["PkgFilesLabel"] = "포함된 파일",
                ["PkgAddFilesBtn"] = "파일 추가",
                ["PkgBuildBtn"] = "패키지 생성",
                ["PkgPreviewHeader"] = "패키지 실시간 미리보기",
                ["PkgPreviewDefaultTitle"] = "새 모드",
                ["PkgPreviewDefaultAuthor"] = "제작자",
                ["PkgPreviewNoDesc"] = "설명 없음.",
                ["PkgPreviewFilesCount"] = "{0}개 파일 포함됨",
                ["BinInspectorHeader"] = ".bin 검사기 및 유효성 검사",
                ["BinInspectorBtn"] = ".bin 분석",
                ["BinInspectorIdle"] = ".bin 파일을 선택하거나 끌어다 놓아 헤더와 충돌 여부를 확인하세요.",
                ["BinInspectorEmpty"] = "분석된 파일이 없습니다.",
                ["BinInspectorSize"] = "크기",
                ["BinInspectorHeaderLabel"] = "형식",
                ["BinInspectorHeaderDecima"] = "Decima Engine 아카이브 (.bin)",
                ["BinInspectorHeaderGeneric"] = "외부 / 보조 파일",
                ["BinInspectorPathsFound"] = "감지된 내부 경로",
                ["BinInspectorNoConflict"] = "설치된 모드와 충돌이 없습니다.",
                ["BinInspectorConflict"] = "잠재적 충돌: {0}",
                ["MergerHeader"] = "모드 병합기 (.hzdmod)",
                ["MergerDesc"] = "호환되는 2개 이상의 모드를 하나의 깔끔한 패키지로 결합합니다.",
                ["MergerBtn"] = "선택한 모드 병합",
                ["MergerSelectTwo"] = "병합하려면 최소 2개의 모드를 선택하세요",
                ["MergerSuccess"] = "모드 병합 완료 // {0}",
                ["DecimaHeader"] = "Decima Engine 작업실 및 폴더",
                ["DecimaDesc"] = "주요 폴더 바로 가기 및 임시 백업 파일 정리.",
                ["DecimaRepoBtn"] = "저장소 열기",
                ["DecimaPackedBtn"] = "Packed_DX12 열기",
                ["DecimaSavesBtn"] = "저장 데이터",
                ["DecimaCleanBtn"] = "임시 파일 정리",
                ["DecimaCleanDone"] = "작업실 정리 완료 // 임시 파일 {0}개 삭제됨",
                ["SetGamePathHeader"] = "게임 경로",
                ["SetChangeBtn"] = "경로 변경",
                ["SetNexusHeader"] = "Nexus Mods",
                ["SetNxmBtn"] = "nxm:// 등록",
                ["SetIniHeader"] = "그래픽 설정 (.ini)",
                ["SetFov"] = "시야각 (FOV)",
                ["SetSharpness"] = "선명도",
                ["SetSaveBtn"] = "설정 저장",
                ["CrashHeader"] = "충돌 도우미",
                ["CrashDesc"] = "활성 모드를 절반씩 테스트하여 오류 원인을 찾습니다.",
                ["CrashStatusIdle"] = "대기 중",
                ["CrashStartBtn"] = "진단 시작",
                ["CrashYesBtn"] = "예, 충돌함",
                ["CrashNoBtn"] = "아니오, 안정적",
                ["CrashCancelBtn"] = "취소",
                ["AboutSubtitle"] = "HZD Mod Manager",
                ["AboutDescription"] = "Horizon Zero Dawn Complete Edition용 모드 관리자.",
                ["AboutSpecsHeader"] = "정보",
                ["AboutAuthorLine"] = "제작자: @Hitsuji Shiroi",
                ["AboutVersionLine"] = "v1.0.11.14 // DECIMA ENGINE",
                ["AboutCompatLine"] = "호환성: PC DX12 Complete Edition",
                ["AboutNoteLine"] = "모드를 테스트하기 전에 항상 저장 데이터를 백업하세요.",
                ["AboutFanDisclaimer"] = "팬이 팬을 위해 만든 Mod Manager입니다. 모든 권리는 Guerrilla Games 및 Sony Interactive Entertainment에 있습니다.",
                ["AboutConnectHeader"] = "링크",
                ["AboutConnectDesc"] = "리소스 및 커뮤니티",
                ["AddMod"] = "모드 추가",
                ["ClearShaders"] = "셰이더 지우기",
                ["RestoreVanilla"] = "순정 복원",
                ["ApplyAndPlay"] = "적용 및 실행",
                ["StatusReady"] = "{0}/{1} 모드 활성",
            },

            ["zh-Hans"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["TabMods"] = "模组",
                ["TabProfiles"] = "配置文件",
                ["TabConflicts"] = "冲突",
                ["TabPackager"] = "大坩埚",
                ["TabSettings"] = "设置",
                ["TabAbout"] = "信息",
                ["Music"] = "音乐",
                ["Sfx"] = "音效",
                ["OpenGameFolder"] = "游戏目录",
                ["ThemeTribal"] = "主题：部族",
                ["ThemeFocus"] = "主题：全视",
                ["ThemeCauldron"] = "主题：大坩埚",
                ["VersionDetected"] = "检测到版本",
                ["QuickProfile"] = "快速配置...",
                ["FilterAll"] = "全部",
                ["FilterActive"] = "已启用",
                ["FilterConflicts"] = "冲突",
                ["CheckAll"] = "全部启用",
                ["UncheckAll"] = "全部禁用",
                ["MoveUp"] = "上移",
                ["MoveDown"] = "下移",
                ["InspectorSummaryHeader"] = "功能说明 / 修改内容",
                ["InspectorCategoryLabel"] = "分类",
                ["InspectorCategoryAutoHint"] = "（自动识别 • 可手动修改）",
                ["InspectorOpenNexus"] = "在 Nexus 中打开 ↗",
                ["CoreListHeader"] = "核心文件与 Decima 路径",
                ["EmptyModsTitle"] = "未安装任何模组",
                ["EmptyModsDesc"] = "将文件拖到此处或点击“添加模组”开始。",
                ["EmptyModsBtn"] = "添加模组",
                ["InspectorHeader"] = "模组检查器",
                ["RemoveMod"] = "移除",
                ["ModVariation"] = "变体",
                ["ProfCreateHeader"] = "创建配置",
                ["ProfCreateDesc"] = "保存当前的模组状态和加载顺序。",
                ["ProfNameLabel"] = "配置名称",
                ["ProfSaveBtn"] = "保存配置",
                ["ProfSavedHeader"] = "已保存配置",
                ["ProfLoadBtn"] = "加载配置",
                ["ProfDeleteBtn"] = "删除",
                ["ConfHeader"] = "检测到的冲突",
                ["ConfDesc"] = "列表中优先级更高的模组将覆盖共享文件。",
                ["ConfColAsset"] = "资源文件",
                ["ConfColOverridden"] = "被覆盖",
                ["ConfColWinner"] = "生效模组",
                ["PkgHeader"] = "模组打包器",
                ["PkgName"] = "名称",
                ["PkgAuthor"] = "作者",
                ["PkgVersion"] = "版本",
                ["PkgCategory"] = "分类",
                ["PkgDesc"] = "描述",
                ["PkgCoverBtn"] = "选择封面",
                ["PkgFilesLabel"] = "包含文件",
                ["PkgAddFilesBtn"] = "添加文件",
                ["PkgBuildBtn"] = "生成模组包",
                ["PkgPreviewHeader"] = "模组包实时预览",
                ["PkgPreviewDefaultTitle"] = "新模组",
                ["PkgPreviewDefaultAuthor"] = "作者",
                ["PkgPreviewNoDesc"] = "暂无描述。",
                ["PkgPreviewFilesCount"] = "已包含 {0} 个文件",
                ["BinInspectorHeader"] = ".bin 检查器与验证器",
                ["BinInspectorBtn"] = "分析 .bin",
                ["BinInspectorIdle"] = "选择或拖入 .bin 文件以检查其文件头与潜在冲突。",
                ["BinInspectorEmpty"] = "尚未分析任何文件。",
                ["BinInspectorSize"] = "大小",
                ["BinInspectorHeaderLabel"] = "格式",
                ["BinInspectorHeaderDecima"] = "Decima 引擎归档文件 (.bin)",
                ["BinInspectorHeaderGeneric"] = "外部 / 辅助文件",
                ["BinInspectorPathsFound"] = "检测到的内部路径",
                ["BinInspectorNoConflict"] = "与已安装模组无冲突。",
                ["BinInspectorConflict"] = "可能冲突的模组：{0}",
                ["MergerHeader"] = "模组合并器 (.hzdmod)",
                ["MergerDesc"] = "将 2 个或更多兼容的模组合并为一个整洁的模组包。",
                ["MergerBtn"] = "合并选中的模组",
                ["MergerSelectTwo"] = "请至少选择 2 个模组进行合并",
                ["MergerSuccess"] = "模组已合并 // {0}",
                ["DecimaHeader"] = "Decima 引擎工坊与目录",
                ["DecimaDesc"] = "快速访问关键目录并清理临时备份文件。",
                ["DecimaRepoBtn"] = "打开仓库",
                ["DecimaPackedBtn"] = "打开 Packed_DX12",
                ["DecimaSavesBtn"] = "游戏存档",
                ["DecimaCleanBtn"] = "清理临时文件",
                ["DecimaCleanDone"] = "工坊已清理 // 已删除 {0} 个临时文件",
                ["SetGamePathHeader"] = "游戏路径",
                ["SetChangeBtn"] = "更改路径",
                ["SetNexusHeader"] = "Nexus Mods",
                ["SetNxmBtn"] = "注册 nxm://",
                ["SetIniHeader"] = "图形设置 (.ini)",
                ["SetFov"] = "视野 (FOV)",
                ["SetSharpness"] = "锐度",
                ["SetSaveBtn"] = "保存设置",
                ["CrashHeader"] = "崩溃排查助手",
                ["CrashDesc"] = "通过二分法测试已启用的模组以定位崩溃原因。",
                ["CrashStatusIdle"] = "空闲",
                ["CrashStartBtn"] = "开始诊断",
                ["CrashYesBtn"] = "是的，崩溃了",
                ["CrashNoBtn"] = "没有，正常",
                ["CrashCancelBtn"] = "取消",
                ["AboutSubtitle"] = "HZD Mod Manager",
                ["AboutDescription"] = "《地平线：零之曙光 完整版》模组管理器。",
                ["AboutSpecsHeader"] = "信息",
                ["AboutAuthorLine"] = "作者：@Hitsuji Shiroi",
                ["AboutVersionLine"] = "v1.0.11.14 // DECIMA ENGINE",
                ["AboutCompatLine"] = "兼容性：PC DX12 Complete Edition",
                ["AboutNoteLine"] = "测试模组前请务必备份存档。",
                ["AboutFanDisclaimer"] = "由粉丝为粉丝制作的 Mod Manager。所有权利归 Guerrilla Games 和 Sony Interactive Entertainment 所有。",
                ["AboutConnectHeader"] = "链接",
                ["AboutConnectDesc"] = "资源与社区",
                ["AddMod"] = "添加模组",
                ["ClearShaders"] = "清理着色器",
                ["RestoreVanilla"] = "恢复原版",
                ["ApplyAndPlay"] = "应用并启动",
                ["StatusReady"] = "已启用 {0}/{1} 个模组",
            },
            ["zh-Hant"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["AboutFanDisclaimer"] = "由粉絲為粉絲製作的 Mod Manager。所有權利歸 Guerrilla Games 和 Sony Interactive Entertainment 所有。",
                ["BinInspectorBtn"] = "分析 .bin",
                ["BinInspectorConflict"] = "可能衝突的模組：{0}",
                ["BinInspectorEmpty"] = "尚未分析任何檔案。",
                ["BinInspectorHeader"] = ".bin 檢查器與驗證器",
                ["BinInspectorHeaderDecima"] = "Decima 引擎封存檔 (.bin)",
                ["BinInspectorHeaderGeneric"] = "外部 / 輔助檔案",
                ["BinInspectorHeaderLabel"] = "格式",
                ["BinInspectorIdle"] = "選擇或拖入 .bin 檔案以檢查檔頭與潛在衝突。",
                ["BinInspectorNoConflict"] = "與已安裝的模組沒有衝突。",
                ["BinInspectorPathsFound"] = "偵測到的內部路徑",
                ["BinInspectorSize"] = "大小",
                ["DecimaCleanBtn"] = "清理暫存檔",
                ["DecimaCleanDone"] = "工坊已清理 // 已刪除 {0} 個暫存檔",
                ["DecimaSavesBtn"] = "遊戲存檔",
                ["InspectorCategoryAutoHint"] = "（自動偵測 • 可編輯）",
                ["InspectorCategoryLabel"] = "分類",
                ["InspectorOpenNexus"] = "在 Nexus 開啟 ↗",
                ["InspectorSummaryHeader"] = "功能 / 變更內容",
                ["MergerBtn"] = "合併選取的模組",
                ["MergerDesc"] = "將兩個或更多相容模組合併為單一整潔的套件。",
                ["MergerHeader"] = "模組合併器 (.hzdmod)",
                ["MergerSelectTwo"] = "請至少選取兩個模組進行合併",
                ["MergerSuccess"] = "模組已合併 // {0}",
                ["PkgPreviewDefaultAuthor"] = "作者",
                ["PkgPreviewDefaultTitle"] = "新模組",
                ["PkgPreviewFilesCount"] = "已包含 {0} 個檔案",
                ["PkgPreviewHeader"] = "模組套件即時預覽",
                ["PkgPreviewNoDesc"] = "目前沒有描述。"
            }
        };

        private static string NormalizeLangCode(string? code)
        {
            if (string.IsNullOrWhiteSpace(code)) return "es";
            string clean = code.Trim().ToLowerInvariant();
            if (clean.StartsWith("en") || clean.Contains("engl")) return "en";
            return "es";
        }

        private static string GetTranslatedText(string langCode, string key)
        {
            string norm = NormalizeLangCode(langCode);

            if (FullTranslations.TryGetValue(norm, out var dict) && dict.TryGetValue(key, out string? localVal))
                return localVal;

            string? svcVal = LocalizationService.Get(key, norm);
            if (!string.IsNullOrWhiteSpace(svcVal) &&
                !string.Equals(svcVal, key, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(svcVal, norm, StringComparison.OrdinalIgnoreCase))
            {
                return svcVal;
            }

            if (FullTranslations["en"].TryGetValue(key, out string? enFallback))
                return enFallback;

            return key;
        }

        private void InitializeLocalization()
        {
            LocalizationService.LanguageChanged -= OnLanguageChangedEvent;
            LocalizationService.LanguageChanged += OnLanguageChangedEvent;
            SetActiveLanguage(NormalizeLangCode(_config.Language));
        }

        private void OnLanguageChangedEvent()
        {
            if (Dispatcher.CheckAccess())
                ApplyLanguageStrings();
            else
                Dispatcher.Invoke(ApplyLanguageStrings);
        }

        private void SetActiveLanguage(string langCode)
        {
            string normalized = NormalizeLangCode(langCode);
            _config.Language = normalized;
            LocalizationService.CurrentLanguage = normalized;
            ApplyLanguageStrings();
        }

        #endregion

        #region Herramientas del Caldero (Vista Previa, Inspector .bin, Fusionador y Taller)

        private void UpdatePackageLivePreview()
        {
            if (TxtPkgPreviewTitle == null) return;

            string lang = NormalizeLangCode(_config.Language);
            string title = string.IsNullOrWhiteSpace(TxtPkgName.Text)
                ? GetTranslatedText(lang, "PkgPreviewDefaultTitle")
                : TxtPkgName.Text.Trim();

            string author = string.IsNullOrWhiteSpace(TxtPkgAuthor.Text)
                ? GetTranslatedText(lang, "PkgPreviewDefaultAuthor")
                : TxtPkgAuthor.Text.Trim();

            string version = string.IsNullOrWhiteSpace(TxtPkgVersion.Text)
                ? "1.0.0"
                : TxtPkgVersion.Text.Trim();

            string category = CmbPkgCategory.SelectedItem?.ToString() ?? "Visual";

            TxtPkgPreviewTitle.Text = title;
            TxtPkgPreviewMeta.Text = $"{author} • v{version} • [{GetTranslatedText(lang, $"Category{category}")}]";
            TxtPkgPreviewDesc.Text = string.IsNullOrWhiteSpace(TxtPkgDescription.Text)
                ? GetTranslatedText(lang, "PkgPreviewNoDesc")
                : TxtPkgDescription.Text.Trim();
            TxtPkgPreviewFilesCount.Text = string.Format(GetTranslatedText(lang, "PkgPreviewFilesCount"), PackagerFiles.Count);

            string coverPath = TxtPkgCoverPath.Text.Trim();
            if (!string.IsNullOrEmpty(coverPath) && File.Exists(coverPath))
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(coverPath, UriKind.Absolute);
                    bmp.EndInit();
                    ImgPkgPreviewCover.Source = bmp;
                    TxtPkgPreviewNoCover.Visibility = Visibility.Collapsed;
                }
                catch
                {
                    ImgPkgPreviewCover.Source = null;
                    TxtPkgPreviewNoCover.Visibility = Visibility.Visible;
                }
            }
            else
            {
                ImgPkgPreviewCover.Source = null;
                TxtPkgPreviewNoCover.Visibility = Visibility.Visible;
            }
        }

        private void BtnInspectBinFile_Click(object sender, RoutedEventArgs e)
        {
            _soundManager.PlayClick();
            string language = NormalizeLangCode(_config.Language);
            var dialog = new OpenFileDialog
            {
                Title = GetTranslatedText(language, "BinInspectorPickerTitle"),
                Filter = GetTranslatedText(language, "BinInspectorPickerFilter")
            };

            if (dialog.ShowDialog() == true)
            {
                InspectBinArchive(dialog.FileName);
            }
        }

        private void BorderBinInspector_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                _soundManager.PlayClick();
                InspectBinArchive(files[0]);
            }
        }

        private void InspectBinArchive(string filePath)
        {
            if (!File.Exists(filePath)) return;
            _lastInspectedBinPath = filePath;

            string lang = NormalizeLangCode(_config.Language);
            try
            {
                var info = new FileInfo(filePath);
                byte[] allBytes = File.ReadAllBytes(filePath);

                using var sha = SHA256.Create();
                string hashHex = Convert.ToHexString(sha.ComputeHash(allBytes))[..16];

                bool isBinExt = IOPath.GetExtension(filePath).Equals(".bin", StringComparison.OrdinalIgnoreCase);
                string formatText = isBinExt
                    ? GetTranslatedText(lang, "BinInspectorHeaderDecima")
                    : GetTranslatedText(lang, "BinInspectorHeaderGeneric");

                string asciiSample = Encoding.ASCII.GetString(allBytes, 0, Math.Min(allBytes.Length, 2 * 1024 * 1024));
                var matches = Regex.Matches(asciiSample, @"[a-zA-Z0-9_\-/\\]{4,}\.(core|stream|wem|bnk|tex|mesh|skel|anim|shader)", RegexOptions.IgnoreCase);
                var detectedPaths = matches
                    .Select(m => m.Value.Replace('\\', '/'))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(5)
                    .ToList();

                var collidingMods = Mods
                    .Where(m =>
                        (!string.IsNullOrEmpty(m.DeployedFileNamePreview) &&
                         m.DeployedFileNamePreview.Contains(info.Name, StringComparison.OrdinalIgnoreCase)) ||
                        (Directory.Exists(m.RepositoryFolder) &&
                         Directory.GetFiles(m.RepositoryFolder, "*.*", SearchOption.AllDirectories)
                             .Any(f => IOPath.GetFileName(f).Equals(info.Name, StringComparison.OrdinalIgnoreCase))))
                    .Select(m => m.DisplayName)
                    .Distinct()
                    .ToList();

                string sizeFormatted = info.Length >= 1024 * 1024
                    ? $"{info.Length / (1024.0 * 1024.0):0.00} MB"
                    : $"{info.Length / 1024.0:0.0} KB";

                string conflictLine = collidingMods.Count > 0
                    ? string.Format(GetTranslatedText(lang, "BinInspectorConflict"), string.Join(", ", collidingMods))
                    : GetTranslatedText(lang, "BinInspectorNoConflict");

                string pathsSummary = detectedPaths.Count > 0
                    ? $"{GetTranslatedText(lang, "BinInspectorPathsFound")}: {matches.Count}\n • {string.Join("\n • ", detectedPaths)}"
                    : $"{GetTranslatedText(lang, "BinInspectorPathsFound")}: 0";

                TxtBinInspectorStatus.Text = $"{info.Name} // SHA256: {hashHex}...";
                TxtBinInspectorDetails.Text =
                    $"{GetTranslatedText(lang, "BinInspectorSize")}: {sizeFormatted} | {GetTranslatedText(lang, "BinInspectorHeaderLabel")}: {formatText}\n" +
                    $"{conflictLine}\n" +
                    $"{pathsSummary}";
            }
            catch (Exception ex)
            {
                TxtBinInspectorDetails.Text = ex.Message;
            }
        }

        private void RefreshMergeCandidates()
        {
            if (LstMergeCandidates == null) return;

            var previouslySelected = MergeCandidates
                .Where(c => c.IsSelected)
                .Select(c => c.Mod.InternalId)
                .ToHashSet();

            MergeCandidates.Clear();
            foreach (var mod in Mods.OrderBy(m => m.LoadOrder))
            {
                MergeCandidates.Add(new MergeCandidateItem
                {
                    Mod = mod,
                    IsSelected = previouslySelected.Contains(mod.InternalId)
                });
            }
        }

        private async void BtnMergeSelectedMods_Click(object sender, RoutedEventArgs e)
        {
            string lang = NormalizeLangCode(_config.Language);
            var selectedMods = MergeCandidates.Where(c => c.IsSelected).Select(c => c.Mod).ToList();

            if (selectedMods.Count < 2)
            {
                _soundManager.PlayAlert();
                UpdateTelemetry(GetTranslatedText(lang, "MergerSelectTwo"));
                return;
            }

            var filesToMerge = new List<string>();
            foreach (var mod in selectedMods)
            {
                if (!Directory.Exists(mod.RepositoryFolder)) continue;
                var modFiles = Directory.GetFiles(mod.RepositoryFolder, "*.*", SearchOption.AllDirectories)
                    .Where(f => !IOPath.GetFileName(f).Equals("modinfo.json", StringComparison.OrdinalIgnoreCase) &&
                                !IOPath.GetFileName(f).StartsWith("cover.", StringComparison.OrdinalIgnoreCase));
                filesToMerge.AddRange(modFiles);
            }

            if (filesToMerge.Count == 0)
            {
                _soundManager.PlayAlert();
                return;
            }

            string mergedName = $"Merged_{selectedMods[0].DisplayName}_{selectedMods.Count}Mods";
            var saveDialog = new SaveFileDialog
            {
                Title = GetTranslatedText(lang, "MergerHeader"),
                Filter = GetTranslatedText(lang, "MergerSaveFilter"),
                FileName = $"{ModEntry.SanitizeFileName(mergedName)}_v1.0.0.hzdmod"
            };

            if (saveDialog.ShowDialog() != true) return;

            var manifest = new ModInfoManifest
            {
                Name = mergedName,
                Author = "@Hitsuji Shiroi (Merged)",
                Version = "1.0.0",
                Category = selectedMods[0].Category.ToString(),
                Description = $"Merged package: {string.Join(" + ", selectedMods.Select(m => m.DisplayName))}"
            };

            await _packagerService.PackageModAsync(manifest, filesToMerge, string.Empty, saveDialog.FileName);
            _soundManager.PlayClick();
            UpdateTelemetry(string.Format(GetTranslatedText(lang, "MergerSuccess"), IOPath.GetFileName(saveDialog.FileName)));
        }

        private void BtnOpenSavesFolder_Click(object sender, RoutedEventArgs e)
        {
            _soundManager.PlayClick();
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string savesPath = IOPath.Combine(docs, "Horizon Zero Dawn", "Saved Game");
            if (!Directory.Exists(savesPath))
                savesPath = IOPath.Combine(docs, "Horizon Zero Dawn");

            OpenDirectoryInExplorer(savesPath);
        }

        private void BtnCleanWorkshopTemp_Click(object sender, RoutedEventArgs e)
        {
            string lang = NormalizeLangCode(_config.Language);
            int removedCount = 0;

            var foldersToScan = new List<string>
            {
                IOPath.Combine(AppContext.BaseDirectory, "Data", "Temp"),
                IOPath.Combine(AppContext.BaseDirectory, "Data", "Staging")
            };

            foreach (string folder in foldersToScan.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(folder)) continue;
                try
                {
                    var tempFiles = Directory.GetFiles(folder, "*.*", SearchOption.TopDirectoryOnly)
                        .Where(f => f.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ||
                                    f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));

                    foreach (string file in tempFiles)
                    {
                        try
                        {
                            FileSystemSafety.DeleteFile(file);
                            removedCount++;
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            ModManagerLogger.LogError("clean-temporary-file", ex);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    ModManagerLogger.LogError("scan-temporary-directory", ex);
                }
            }

            _soundManager.PlayClick();
            UpdateTelemetry(string.Format(GetTranslatedText(lang, "DecimaCleanDone"), removedCount));
        }

        #endregion

        private void BtnToggleMusic_Click(object sender, RoutedEventArgs e)
        {
            _soundManager.ToggleMusic();
            UpdateAudioButtonsText();
        }

        private void BtnToggleSfx_Click(object sender, RoutedEventArgs e)
        {
            _soundManager.ToggleSfx();
            UpdateAudioButtonsText();
        }

        private void UpdateAudioButtonsText()
        {
            string lang = NormalizeLangCode(_config.Language);
            string musicLabel = GetTranslatedText(lang, "Music");
            string sfxLabel = GetTranslatedText(lang, "Sfx");

            BtnToggleMusic.Content = $"{(_soundManager.IsMusicMuted ? "🔇" : "🎵")} {musicLabel}";
            BtnToggleMusic.SetResourceReference(Control.ForegroundProperty, _soundManager.IsMusicMuted ? "TextSecondaryBrush" : "AccentPrimaryBrush");

            BtnToggleSfx.Content = $"{(_soundManager.IsSfxMuted ? "🔈" : "🔊")} {sfxLabel}";
            BtnToggleSfx.SetResourceReference(Control.ForegroundProperty, _soundManager.IsSfxMuted ? "TextSecondaryBrush" : "AccentPrimaryBrush");
        }

        private void UpdateEmptyStateVisibility()
        {
            if (EmptyModsPanel != null)
            {
                EmptyModsPanel.Visibility = Mods.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void SwitchTab(UIElement activeView, RadioButton activeTab)
        {
            if (ViewMods == null || activeTab == null) return;

            _soundManager.PlayTabSwitch();

            ViewMods.Visibility = Visibility.Collapsed;
            ViewProfiles.Visibility = Visibility.Collapsed;
            ViewConflicts.Visibility = Visibility.Collapsed;
            ViewPackager.Visibility = Visibility.Collapsed;
            ViewSettings.Visibility = Visibility.Collapsed;
            ViewAbout.Visibility = Visibility.Collapsed;
            activeView.Visibility = Visibility.Visible;

            foreach (var tab in new[] { TabBtnMods, TabBtnProfiles, TabBtnConflicts, TabBtnPackager, TabBtnSettings, TabBtnAbout })
            {
                tab.SetResourceReference(Control.ForegroundProperty, "TextSecondaryBrush");
                tab.FontWeight = FontWeights.SemiBold;
            }

            activeTab.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            activeTab.FontWeight = FontWeights.Bold;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                _config = await _repository.LoadConfigAsync();
            string loadedLang = NormalizeLangCode(_config.Language);
            _config.Language = loadedLang;
            LocalizationService.CurrentLanguage = loadedLang;

            _soundManager.SetMusicVolume(Math.Clamp(_config.MusicVolume, 0, 1));
            _soundManager.SetSfxVolume(Math.Clamp(_config.SfxVolume, 0, 1));
            _soundManager.StartMusic();

            var filteredLangs = GetFilteredLanguages();
            CmbLanguage.ItemsSource = filteredLangs;

            _isInitializingLanguage = true;
            var currentLang = filteredLangs
                .FirstOrDefault(l => NormalizeLangCode(l.Code) == loadedLang) ?? filteredLangs[0];
            CmbLanguage.SelectedItem = currentLang;
            _isInitializingLanguage = false;

            ApplyActiveTheme();
            ApplyLanguageStrings();

            if (!string.IsNullOrEmpty(_config.GameRootPath))
            {
                _config.GameRootPath = NormalizeWindowsPath(_config.GameRootPath);
            }

            if (string.IsNullOrEmpty(_config.GameRootPath) || !GameLocator.IsValidGameFolder(_config.GameRootPath))
            {
                string? detectedPath = await Task.Run(GameLocator.FindGameInstallation);
                if (!string.IsNullOrEmpty(detectedPath))
                {
                    _config.GameRootPath = NormalizeWindowsPath(detectedPath);
                    await _repository.SaveConfigAsync(_config);
                }
                else
                {
                    SwitchTab(ViewSettings, TabBtnSettings);
                    UpdateTelemetry(GetTranslatedText(NormalizeLangCode(_config.Language), "GameNotDetected"));
                }
            }

            UpdateGameVersionBanner();

            var savedMods = await _repository.LoadModsAsync();
            try
            {
                await _deployer.ApplySavedDeploymentStateAsync(_config.GameRootPath ?? string.Empty, savedMods);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
            {
                ModManagerLogger.LogError("load-deployment-state", ex);
                UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "ManifestReadError"), ex.Message));
            }

            bool anyMetadataUpdated = false;
            foreach (var mod in savedMods.OrderBy(m => m.LoadOrder))
            {
                if (ArchiveImporter.TryDetectNumberedBinVariations(mod))
                    anyMetadataUpdated = true;

                string prevName = mod.DisplayName;
                string prevAuthor = mod.Author;
                await Task.Run(() => ModMetadataAnalyzer.EnrichModMetadata(
                    mod, allowAutoCategory: mod.Author.Contains("local", StringComparison.OrdinalIgnoreCase)));
                if (prevName != mod.DisplayName || prevAuthor != mod.Author)
                    anyMetadataUpdated = true;

                AttachModEvents(mod);
                Mods.Add(mod);
            }

            if (anyMetadataUpdated)
                await _repository.SaveModsAsync(Mods);

            RefreshDeployedModStateSnapshot();
            if (Mods.Count > 0)
            {
                ModListBox.SelectedIndex = 0;
                SetInspectorContext(Mods[0]);
            }
            }
            finally
            {
                _initializationCompletion.TrySetResult();
            }
        }
        private static string NormalizeWindowsPath(string path)
        {
            try
            {
                return IOPath.GetFullPath(path.Replace('/', '\\').Trim());
            }
            catch
            {
                return path.Replace('/', '\\').Trim();
            }
        }

        private void UpdateGameVersionBanner()
        {
            string lang = NormalizeLangCode(_config.Language);
            string version = GameLocator.GetGameVersion(_config.GameRootPath);
            string versionLabel = GetTranslatedText(lang, "VersionDetected");
            TxtGameVersionBadge.Text = $"{versionLabel}: {version} // DECIMA ENGINE";
            TxtFooterGamePath.Text = !string.IsNullOrEmpty(_config.GameRootPath)
                ? $"📁 {NormalizeWindowsPath(_config.GameRootPath)}"
                : string.Empty;
        }

        private async Task SelectGameFolderManuallyAsync()
        {
            string language = NormalizeLangCode(_config.Language);
            var dialog = new OpenFileDialog
            {
                Title = GetTranslatedText(language, "GameFolderPickerTitle"),
                Filter = GetTranslatedText(language, "GameExeFilter"),
                InitialDirectory = !string.IsNullOrWhiteSpace(_config.GameRootPath) && Directory.Exists(_config.GameRootPath)
                    ? _config.GameRootPath
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyComputer)
            };

            if (dialog.ShowDialog() == true)
            {
                string? selectedDir = IOPath.GetDirectoryName(dialog.FileName);
                if (GameLocator.IsRemasteredFolder(selectedDir))
                {
                    MessageBox.Show(this,
                        GetTranslatedText(language, "UnsupportedRemastered"),
                        GetTranslatedText(language, "UnsupportedRemasteredTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (!string.IsNullOrEmpty(selectedDir))
                {
                    try
                    {
                        string candidate = NormalizeWindowsPath(selectedDir);
                        if (!GameLocator.IsValidGameFolder(candidate))
                            throw new DirectoryNotFoundException(GetTranslatedText(language, "GameFolderRequirement"));
                        _config.GameRootPath = candidate;
                        await _repository.SaveConfigAsync(_config);
                        UpdateGameVersionBanner();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                    {
                        ModManagerLogger.LogError("select-game-folder", ex);
                        UpdateTelemetry(string.Format(GetTranslatedText(language, "GamePathSaveError"), ex.Message));
                    }
                }
            }
        }

        private void OpenDirectoryInExplorer(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                UpdateTelemetry(GetTranslatedText(NormalizeLangCode(_config.Language), "PathNotConfigured"));
                return;
            }

            string cleanPath = NormalizeWindowsPath(path);
            if (Directory.Exists(cleanPath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{cleanPath}\"",
                    UseShellExecute = true
                });
            }
            else
            {
                UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "FolderNotFound"), cleanPath));
            }
        }

        private async void CmbLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializingLanguage || CmbLanguage.SelectedItem is not LanguageOption selectedLang)
                return;

            _soundManager.PlayClick();
            SetActiveLanguage(selectedLang.Code);
            await _repository.SaveConfigAsync(_config);
        }

        private void ApplyLanguageStrings()
        {
            string currentLangCode = NormalizeLangCode(_config.Language);

            // Pestañas y cabecera
            TxtTabMods.Text = GetTranslatedText(currentLangCode, "TabMods");
            TxtTabProfiles.Text = GetTranslatedText(currentLangCode, "TabProfiles");
            TxtTabConflicts.Text = GetTranslatedText(currentLangCode, "TabConflicts");
            TxtTabPackager.Text = GetTranslatedText(currentLangCode, "TabPackager");
            TxtTabSettings.Text = GetTranslatedText(currentLangCode, "TabSettings");
            TxtTabAbout.Text = GetTranslatedText(currentLangCode, "TabAbout");

            UpdateAudioButtonsText();

            BtnOpenGameFolder.Content = GetTranslatedText(currentLangCode, "OpenGameFolder");
            BtnToggleTheme.Content = _config.ActiveTheme switch
            {
                "Focus" => GetTranslatedText(currentLangCode, "ThemeFocus"),
                "Cauldron" => GetTranslatedText(currentLangCode, "ThemeCauldron"),
                _ => GetTranslatedText(currentLangCode, "ThemeTribal")
            };

            // Vista Mods Activos
            CmbFilterAllItem.Content = GetTranslatedText(currentLangCode, "FilterAll");
            CmbFilterActiveItem.Content = GetTranslatedText(currentLangCode, "FilterActive");
            CmbFilterConflictsItem.Content = GetTranslatedText(currentLangCode, "FilterConflicts");

            BtnCheckAll.Content = GetTranslatedText(currentLangCode, "CheckAll");
            BtnUncheckAll.Content = GetTranslatedText(currentLangCode, "UncheckAll");
            BtnImportFolder.Content = GetTranslatedText(currentLangCode, "ImportFolder");
            BtnDeleteAllMods.Content = GetTranslatedText(currentLangCode, "DeleteAllMods");
            BtnMoveUp.Content = GetTranslatedText(currentLangCode, "MoveUp");
            BtnMoveDown.Content = GetTranslatedText(currentLangCode, "MoveDown");

            TxtEmptyModsTitle.Text = GetTranslatedText(currentLangCode, "EmptyModsTitle");
            TxtEmptyModsDesc.Text = GetTranslatedText(currentLangCode, "EmptyModsDesc");
            BtnOpenNexusCatalog.Content = GetTranslatedText(currentLangCode, "EmptyModsBtn");

            LblInspectorHeader.Text = GetTranslatedText(currentLangCode, "InspectorHeader");
            BtnRemoveMod.Content = GetTranslatedText(currentLangCode, "RemoveMod");
            LblModVariation.Text = GetTranslatedText(currentLangCode, "ModVariation");
            LblInspectorSummaryHeader.Text = GetTranslatedText(currentLangCode, "InspectorSummaryHeader");
            LblInspectorCategory.Text = GetTranslatedText(currentLangCode, "InspectorCategoryLabel");
            LblCoreListHeader.Text = GetTranslatedText(currentLangCode, "CoreListHeader");

            if (ModListBox.SelectedItem is ModEntry activeMod)
                SetInspectorContext(activeMod);

            // Vista Perfiles
            TxtProfCreateHeader.Text = GetTranslatedText(currentLangCode, "ProfCreateHeader");
            TxtProfCreateDesc.Text = GetTranslatedText(currentLangCode, "ProfCreateDesc");
            TxtProfNameLabel.Text = GetTranslatedText(currentLangCode, "ProfNameLabel");
            BtnSaveProfile.Content = GetTranslatedText(currentLangCode, "ProfSaveBtn");
            TxtProfSavedHeader.Text = GetTranslatedText(currentLangCode, "ProfSavedHeader");
            BtnLoadProfile.Content = GetTranslatedText(currentLangCode, "ProfLoadBtn");
            BtnDeleteProfile.Content = GetTranslatedText(currentLangCode, "ProfDeleteBtn");

            // Vista Conflictos
            TxtConfHeader.Text = GetTranslatedText(currentLangCode, "ConfHeader");
            TxtConfDesc.Text = GetTranslatedText(currentLangCode, "ConfDesc");
            TxtConflictsEmpty.Text = GetTranslatedText(currentLangCode, "ConflictsEmpty");
            BtnDiagnoseMods.Content = GetTranslatedText(currentLangCode, "DiagnoseMods");
            BtnCancelModDiagnostics.Content = GetTranslatedText(currentLangCode, "Cancel");
            ColConfAsset.Header = GetTranslatedText(currentLangCode, "ConfColAsset");
            ColConfOverridden.Header = GetTranslatedText(currentLangCode, "ConfColOverridden");
            ColConfWinner.Header = GetTranslatedText(currentLangCode, "ConfColWinner");

            // Vista Caldero / Empaquetador y Taller Decima
            TxtPkgHeader.Text = GetTranslatedText(currentLangCode, "PkgHeader");
            TxtPkgNameLabel.Text = GetTranslatedText(currentLangCode, "PkgName");
            TxtPkgAuthorLabel.Text = GetTranslatedText(currentLangCode, "PkgAuthor");
            TxtPkgVersionLabel.Text = GetTranslatedText(currentLangCode, "PkgVersion");
            TxtPkgCategoryLabel.Text = GetTranslatedText(currentLangCode, "PkgCategory");
            TxtPkgDescLabel.Text = GetTranslatedText(currentLangCode, "PkgDesc");
            BtnPkgSelectCover.Content = GetTranslatedText(currentLangCode, "PkgCoverBtn");
            TxtPkgFilesLabel.Text = GetTranslatedText(currentLangCode, "PkgFilesLabel");
            BtnPkgAddFiles.Content = GetTranslatedText(currentLangCode, "PkgAddFilesBtn");
            BtnPkgBuildZip.Content = GetTranslatedText(currentLangCode, "PkgBuildBtn");

            TxtPkgPreviewHeader.Text = GetTranslatedText(currentLangCode, "PkgPreviewHeader");
            UpdatePackageLivePreview();

            TxtBinInspectorHeader.Text = GetTranslatedText(currentLangCode, "BinInspectorHeader");
            BtnInspectBinFile.Content = GetTranslatedText(currentLangCode, "BinInspectorBtn");
            if (!string.IsNullOrEmpty(_lastInspectedBinPath) && File.Exists(_lastInspectedBinPath))
            {
                InspectBinArchive(_lastInspectedBinPath);
            }
            else
            {
                TxtBinInspectorStatus.Text = GetTranslatedText(currentLangCode, "BinInspectorIdle");
                TxtBinInspectorDetails.Text = GetTranslatedText(currentLangCode, "BinInspectorEmpty");
            }

            TxtMergerHeader.Text = GetTranslatedText(currentLangCode, "MergerHeader");
            TxtMergerDesc.Text = GetTranslatedText(currentLangCode, "MergerDesc");
            BtnMergeSelectedMods.Content = GetTranslatedText(currentLangCode, "MergerBtn");

            TxtDecimaHeader.Text = GetTranslatedText(currentLangCode, "DecimaHeader");
            TxtDecimaDesc.Text = GetTranslatedText(currentLangCode, "DecimaDesc");
            BtnOpenModsRepo.Content = GetTranslatedText(currentLangCode, "DecimaRepoBtn");
            BtnOpenPackedFolder.Content = GetTranslatedText(currentLangCode, "DecimaPackedBtn");
            BtnOpenSavesFolder.Content = GetTranslatedText(currentLangCode, "DecimaSavesBtn");
            BtnCleanWorkshopTemp.Content = GetTranslatedText(currentLangCode, "DecimaCleanBtn");


            // Vista Ajustes / Shaders
            TxtSetGamePathHeader.Text = GetTranslatedText(currentLangCode, "SetGamePathHeader");
            BtnChangeGamePath.Content = GetTranslatedText(currentLangCode, "SetChangeBtn");
            TxtSetNexusHeader.Text = GetTranslatedText(currentLangCode, "SetNexusHeader");
            BtnRegisterNxm.Content = GetTranslatedText(currentLangCode, "SetNxmBtn");
            BtnValidateNexus.Content = GetTranslatedText(currentLangCode, "ValidateNexus");
            LinkGetNexusApiKey.Inlines.Clear();
            LinkGetNexusApiKey.Inlines.Add(GetTranslatedText(currentLangCode, "GetNexusApiKey"));
            BtnPasteNexusApiKey.Content = GetTranslatedText(currentLangCode, "Paste");
            LinkNexusHorizonZeroDawn.Inlines.Clear();
            LinkNexusHorizonZeroDawn.Inlines.Add(GetTranslatedText(currentLangCode, "OpenNexusHzd"));
            TxtSetIniHeader.Text = GetTranslatedText(currentLangCode, "SetIniHeader");
            TxtSetFovLabel.Text = GetTranslatedText(currentLangCode, "FovLabel");
            TxtSetSharpnessLabel.Text = GetTranslatedText(currentLangCode, "SharpnessLabel");
            TxtAudioBehaviorHeader.Text = GetTranslatedText(currentLangCode, "AudioBehavior");
            TxtMusicVolumeLabel.Text = GetTranslatedText(currentLangCode, "MusicVolume");
            TxtSfxVolumeLabel.Text = GetTranslatedText(currentLangCode, "SfxVolume");
            ChkMinimizeOnGameLaunch.Content = GetTranslatedText(currentLangCode, "MinimizeOnGameLaunch");
            TxtProfilePreviewHeader.Text = GetTranslatedText(currentLangCode, "ProfilePreview");
            TxtQuickShortcutsHeader.Text = GetTranslatedText(currentLangCode, "QuickShortcuts");
            TxtQuickShortcuts.Text = GetTranslatedText(currentLangCode, "QuickShortcutsBody");
            BtnSaveIniSettings.Content = GetTranslatedText(currentLangCode, "SaveSettings");



            // Vista Info
            TxtAboutSubtitle.Text = GetTranslatedText(currentLangCode, "AboutSubtitle");
            TxtAboutDescription.Text = GetTranslatedText(currentLangCode, "AboutDescription");
            TxtAboutSpecsHeader.Text = GetTranslatedText(currentLangCode, "AboutSpecsHeader");
            TxtAboutAuthorLine.Text = GetTranslatedText(currentLangCode, "AboutAuthorLine");
            TxtAboutVersionLine.Text = GetTranslatedText(currentLangCode, "AboutVersionLine");
            BtnCheckUpdates.Content = GetTranslatedText(currentLangCode, "CheckUpdates");
            TxtAboutCompatLine.Text = GetTranslatedText(currentLangCode, "AboutCompatLine");
            TxtAboutNoteLine.Text =
                $"{GetTranslatedText(currentLangCode, "AboutNoteLine")}\n\n" +
                $"{GetTranslatedText(currentLangCode, "AboutFanDisclaimer")}";
            TxtAboutConnectHeader.Text = GetTranslatedText(currentLangCode, "AboutConnectHeader");
            TxtAboutConnectDesc.Text = GetTranslatedText(currentLangCode, "AboutConnectDesc");

            // Barra inferior
            foreach (ModEntry mod in Mods)
                mod.RefreshLocalizedText();
            CmbModCategory.Items.Refresh();
            CmbPkgCategory.Items.Refresh();
            BtnAddMod.Content = GetTranslatedText(currentLangCode, "AddMod");
            BtnClearShaders.Content = GetTranslatedText(currentLangCode, "ClearShaders");
            BtnRestoreVanilla.Content = GetTranslatedText(currentLangCode, "RestoreVanilla");
            BtnApplyAndPlay.Content = GetTranslatedText(currentLangCode, "ApplyAndPlay");

            UpdateGameVersionBanner();
            RefreshProfilesList();
            RefreshConflictsAndOrder();
            UpdateReadyTelemetry();
        }

        private void UpdateReadyTelemetry()
        {
            string lang = NormalizeLangCode(_config.Language);
            string template = GetTranslatedText(lang, "StatusReady");
            UpdateTelemetry(string.Format(template, Mods.Count(m => m.IsEnabled), Mods.Count));
        }

        public async Task ProcessExternalArgumentAsync(string arg)
        {
            await _initializationCompletion.Task;
            if (arg.StartsWith("nxm://", StringComparison.OrdinalIgnoreCase))
                await HandleIncomingNxmUrlAsync(arg);
            else if (File.Exists(arg))
                await ImportFilesAsync(new[] { arg });
        }

        public async Task HandleIncomingNxmUrlAsync(string nxmUrl)
        {
            try
            {
                if (string.IsNullOrEmpty(_config.NexusApiKey))
                    _config = await _repository.LoadConfigAsync();

                UpdateTelemetry(GetTranslatedText(NormalizeLangCode(_config.Language), "NexusDownloadStart"));
                DeployProgressBar.Value = 0;
                DeployProgressBar.IsIndeterminate = true;
                var downloadProgress = new Progress<NexusDownloadProgress>(progress =>
                {
                    if (progress.TotalBytes is > 0)
                    {
                        DeployProgressBar.IsIndeterminate = false;
                        DeployProgressBar.Value = Math.Clamp(progress.BytesReceived * 100.0 / progress.TotalBytes.Value, 0, 100);
                        UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "NexusDownloadPercent"), DeployProgressBar.Value.ToString("0", CultureInfo.CurrentCulture)));
                    }
                    else
                    {
                        string downloadedKilobytes = (progress.BytesReceived / 1024).ToString("N0", CultureInfo.CurrentCulture);
                        UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "NexusDownloadKb"), downloadedKilobytes));
                    }
                });

                NexusDownloadResult download = await _nexusService.DownloadFromNxmAsync(
                    nxmUrl, _config.NexusApiKey ?? string.Empty, downloadProgress);
                try
                {
                    DeployProgressBar.IsIndeterminate = true;
                    UpdateTelemetry(GetTranslatedText(NormalizeLangCode(_config.Language), "NexusDownloadComplete"));
                    await ImportFilesAsync(new[] { download.ArchivePath }, download.ModId, download.FileId);
                }
                finally
                {
                    FileSystemSafety.DeleteFile(download.ArchivePath);
                    string? temporaryDownloadDirectory = IOPath.GetDirectoryName(download.ArchivePath);
                    if (temporaryDownloadDirectory != null &&
                        temporaryDownloadDirectory.StartsWith(IOPath.Combine(IOPath.GetTempPath(), "HZDModManager_NXM"), StringComparison.OrdinalIgnoreCase))
                    {
                        try { Directory.Delete(temporaryDownloadDirectory, recursive: false); }
                        catch (Exception cleanupException) when (cleanupException is IOException or UnauthorizedAccessException)
                        {
                            ModManagerLogger.LogError("cleanup-nexus-download", cleanupException);
                        }
                    }
                }
            }
            catch (InvalidOperationException ex) when (ex.Message == "MISSING_API_KEY")
            {
                DeployProgressBar.IsIndeterminate = false;
                DeployProgressBar.Value = 100;

                string language = NormalizeLangCode(_config.Language);
                var result = MessageBox.Show(
                    GetTranslatedText(language, "NexusAuthorizationPrompt"),
                    GetTranslatedText(language, "SetNexusHeader"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    try
                    {
                        UpdateTelemetry(GetTranslatedText(language, "NexusAuthWait"));
                        string obtainedKey = await _nexusService.ConnectWithSsoAsync();
                        _config.NexusApiKey = obtainedKey;
                        PwdNexusApiKey.Password = obtainedKey;
                        await _repository.SaveConfigAsync(_config);

                        await HandleIncomingNxmUrlAsync(nxmUrl);
                    }
                    catch (Exception ssoEx)
                    {
                        MessageBox.Show(string.Format(GetTranslatedText(language, "NexusSsoError"), ssoEx.Message),
                            GetTranslatedText(language, "NexusSsoTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        UpdateTelemetry(GetTranslatedText(language, "NexusAuthCancelled"));
                    }
                }
            }
            catch (Exception ex)
            {
                DeployProgressBar.IsIndeterminate = false;
                DeployProgressBar.Value = 100;
                string language = NormalizeLangCode(_config.Language);
                MessageBox.Show(ex.Message, GetTranslatedText(language, "NexusLinkDialogTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
                UpdateTelemetry(GetTranslatedText(language, "NexusLinkError"));
            }
        }

        private void NexusLink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
                e.Handled = true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UriFormatException or System.Security.SecurityException)
            {
                ModManagerLogger.LogError("open-nexus-link", ex);
                TxtNexusStatus.Text = string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "NexusOpenError"), ex.Message);
                _soundManager.PlayAlert();
            }
        }

        private async void BtnPasteNexusApiKey_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string pastedApiKey = System.Windows.Clipboard.GetText()?.Trim() ?? string.Empty;
                PwdNexusApiKey.Password = pastedApiKey;
                _config.NexusApiKey = pastedApiKey;
                await _repository.SaveConfigAsync(_config);
                if (!string.IsNullOrWhiteSpace(pastedApiKey))
                    await ValidateNexusApiKeyAsync(pastedApiKey);
                else
                    TxtNexusStatus.Text = GetTranslatedText(NormalizeLangCode(_config.Language), "NexusClipboardEmpty");
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException or IOException or UnauthorizedAccessException)
            {
                ModManagerLogger.LogError("paste-nexus-api-key", ex);
                TxtNexusStatus.Text = string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "NexusPasteError"), ex.Message);
                _soundManager.PlayAlert();
            }
        }

        private void BtnRegisterNxm_Click(object sender, RoutedEventArgs e)
        {
            NxmProtocolService.RegistrationResult registration = NxmProtocolService.RegisterProtocolInCurrentUser();
            string language = NormalizeLangCode(_config.Language);
            string statusKey = !registration.Success
                ? "NexusRegisterError"
                : registration.WasUpdated ? "NexusRegisterUpdate" : "NexusRegistered";
            TxtNexusStatus.Text = GetTranslatedText(language, statusKey);
            UpdateTelemetry(TxtNexusStatus.Text.ToUpperInvariant());
            if (registration.Success)
                _soundManager.PlayClick();
            else
                _soundManager.PlayAlert();
        }

        private async void BtnValidateNexus_Click(object sender, RoutedEventArgs e)
        {
            await ValidateNexusApiKeyAsync(PwdNexusApiKey.Password.Trim());
        }

        private async Task ValidateNexusApiKeyAsync(string apiKey)
        {
            string language = NormalizeLangCode(_config.Language);
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                TxtNexusStatus.Text = GetTranslatedText(language, "NexusEnterApiKey");
                _soundManager.PlayAlert();
                return;
            }

            BtnValidateNexus.IsEnabled = false;
            TxtNexusStatus.Text = GetTranslatedText(language, "NexusValidating");
            try
            {
                _config.NexusApiKey = apiKey;
                await _repository.SaveConfigAsync(_config);
                string username = await _nexusService.ValidateApiKeyAsync(apiKey);
                TxtNexusStatus.Text = string.Format(GetTranslatedText(language, "NexusConnected"), username);
                UpdateTelemetry(TxtNexusStatus.Text.ToUpperInvariant());
                _soundManager.PlayClick();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
            {
                ModManagerLogger.LogError("validate-nexus-api-key", ex);
                TxtNexusStatus.Text = string.Format(GetTranslatedText(language, "NexusValidationFailed"), ex.Message);
                UpdateTelemetry(GetTranslatedText(language, "NexusValidationError"));
                _soundManager.PlayAlert();
            }
            finally
            {
                BtnValidateNexus.IsEnabled = true;
            }
        }


        private async Task<bool> SetAllModsEnabledAsync(bool enabled)
        {
            int incompatibleSkipped = 0;
            _isBatchUpdatingMods = true;
            _suppressToggleSound = true;
            try
            {
                foreach (var mod in Mods)
                {
                    if (enabled && mod.IsIncompatible)
                    {
                        incompatibleSkipped++;
                        mod.IsEnabled = false;
                        continue;
                    }

                    mod.IsEnabled = enabled;
                }
            }
            finally
            {
                _suppressToggleSound = false;
                _isBatchUpdatingMods = false;
            }

            RefreshConflictsAndOrder();
            _modsView.Refresh();
            if (!await ApplyCurrentModSelectionAsync())
                return false;
            if (incompatibleSkipped > 0)
                UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "BatchIncompatibleSkipped"), incompatibleSkipped));
            else
                UpdateReadyTelemetry();
            return true;
        }

        private async void BtnDiagnoseMods_Click(object sender, RoutedEventArgs e) => await DiagnoseModsAsync();

        private void BtnCancelModDiagnostics_Click(object sender, RoutedEventArgs e) => _diagnosticCancellation?.Cancel();

        private async Task DiagnoseModsAsync()
        {
            if (_isDiagnosticsRunning)
                return;

            if (string.IsNullOrWhiteSpace(_config.GameRootPath) || !GameLocator.IsValidGameFolder(_config.GameRootPath))
            {
                string dialogLanguage = NormalizeLangCode(_config.Language);
                MessageBox.Show(this, GetTranslatedText(dialogLanguage, "SelectGameForDiagnostic"),
                    GetTranslatedText(dialogLanguage, "DiagnoseMods"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            List<ModEntry> selectedMods = MergeCandidates.Where(candidate => candidate.IsSelected)
                .Select(candidate => candidate.Mod).Distinct().ToList();
            List<ModEntry> activeMods = Mods.Where(mod => mod.IsEnabled).OrderBy(mod => mod.LoadOrder).ToList();
            if (selectedMods.Count == 0)
            {
                if (activeMods.Count > 1)
                    selectedMods = activeMods;
                else if (ModListBox.SelectedItem is ModEntry selectedMod)
                    selectedMods = new List<ModEntry> { selectedMod };
                else
                    selectedMods = activeMods;
            }

            selectedMods = selectedMods
                .Where(mod => Mods.Contains(mod) && mod.Files.Any(file => file.Target == InstallTarget.PackedDx12 &&
                    file.IsSelected && IOPath.GetExtension(file.RelativeSourcePath).Equals(".bin", StringComparison.OrdinalIgnoreCase)))
                .Distinct()
                .OrderBy(mod => mod.LoadOrder)
                .ToList();
            if (selectedMods.Count == 0)
            {
                string dialogLanguage = NormalizeLangCode(_config.Language);
                MessageBox.Show(this, GetTranslatedText(dialogLanguage, "SelectModsForDiagnostic"),
                    GetTranslatedText(dialogLanguage, "DiagnoseMods"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (GameProcessMonitor.GetRunningGameProcesses().Count > 0)
            {
                string dialogLanguage = NormalizeLangCode(_config.Language);
                MessageBox.Show(this, GetTranslatedText(dialogLanguage, "CloseGameForDiagnostic"),
                    GetTranslatedText(dialogLanguage, "DiagnoseMods"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string gameRoot = NormalizeWindowsPath(_config.GameRootPath);
            string gameExe = IOPath.Combine(gameRoot, "HorizonZeroDawn.exe");
            var initialStates = Mods.ToDictionary(mod => mod.InternalId,
                mod => new ModStateSnapshot(mod.IsEnabled, mod.LoadOrder, mod.SelectedVariationName), StringComparer.OrdinalIgnoreCase);
            var originalFileSelections = Mods.ToDictionary(mod => mod.InternalId,
                mod => mod.Files.Select(file => file.IsSelected).ToArray(), StringComparer.OrdinalIgnoreCase);
            var approvedMods = new List<ModEntry>();
            var conflictivosGrupo = new List<ModEntry>();
            var testedMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var results = new List<ModDiagnosticEntry>();
            var cancellation = new CancellationTokenSource();
            _diagnosticCancellation = cancellation;
            _isDiagnosticsRunning = true;
            Control[] controls = GetDeploymentControls();
            bool[] previousControlStates = SetControlsEnabled(controls, false);
            BtnCancelModDiagnostics.IsEnabled = true;
            TxtDiagnosticStatus.Text = GetTranslatedText(NormalizeLangCode(_config.Language), "DiagPreparing");
            bool cancelled = false;
            string? diagnosticError = null;

            try
            {
                await _deployer.ClearAllManagedModsAsync(gameRoot);
                for (int index = 0; index < selectedMods.Count; index++)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    ModEntry mod = selectedMods[index];
                    string statusLanguage = NormalizeLangCode(_config.Language);
                    TxtDiagnosticStatus.Text = string.Format(GetTranslatedText(statusLanguage, "DiagProgress"), index + 1, selectedMods.Count, mod.DisplayName);
                    UpdateTelemetry(TxtDiagnosticStatus.Text);

                    ConfigureDiagnosticModSet(approvedMods.Append(mod).ToList(), originalFileSelections);

                    ModDiagnosticEntry result;
                    try
                    {
                        ModDeploymentService.DeploymentResult deployment = await _deployer.DeployModsAsync(
                            gameRoot, Mods, cancellationToken: cancellation.Token);
                        ShowDeploymentWarnings(deployment.Warnings);
                        if (deployment.DeployedFileCount == 0)
                        {
                            result = new ModDiagnosticEntry(mod.DisplayName, false, GetTranslatedText(NormalizeLangCode(_config.Language), "DiagNoValidBin"), null);
                        }
                        else
                        {
                            ModProbeResult probe = await ProbeModStartupAsync(gameExe, cancellation.Token);
                            result = new ModDiagnosticEntry(mod.DisplayName, probe.Passed, probe.Details, probe.IsIncompatible);
                        }
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                                               InvalidDataException or System.ComponentModel.Win32Exception or TimeoutException)
                    {
                        ModManagerLogger.LogError("diagnose-mod", ex);
                        result = new ModDiagnosticEntry(mod.DisplayName, false, ex.Message, null);
                    }
                    testedMods.Add(mod.InternalId);
                    if (result.Passed)
                    {
                        approvedMods.Add(mod);
                        results.Add(result);
                        await TerminateGameProcessesAsync();
                        await Task.Delay(TimeSpan.FromSeconds(4), cancellation.Token);
                    }
                    else
                    {
                        await TerminateDiagnosticProcessesAsync();
                        await Task.Delay(TimeSpan.FromSeconds(4), cancellation.Token);
                        _isBatchUpdatingMods = true;
                        try
                        {
                            mod.IsEnabled = false;
                            mod.LoadOrder = initialStates[mod.InternalId].LoadOrder;
                        }
                        finally
                        {
                            _isBatchUpdatingMods = false;
                        }
                        ConfigureDiagnosticModSet(approvedMods, originalFileSelections);
                        await _deployer.DeployModsAsync(gameRoot, Mods, cancellationToken: cancellation.Token);

                        if (approvedMods.Count == 0 && result.IsIncompatible == true)
                        {
                            mod.IsIncompatible = true;
                            result = new ModDiagnosticEntry(mod.DisplayName, false,
                                GetTranslatedText(NormalizeLangCode(_config.Language), "DiagIncompatibleAlone"), true);
                        }
                        else if (approvedMods.Count > 0 && result.IsIncompatible == true)
                        {
                            TxtDiagnosticStatus.Text = string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "DiagCheckingSolo"), mod.DisplayName);
                            ConfigureDiagnosticModSet(new List<ModEntry> { mod }, originalFileSelections);
                            ModDeploymentService.DeploymentResult soloDeployment = await _deployer.DeployModsAsync(
                                gameRoot, Mods, cancellationToken: cancellation.Token);
                            if (soloDeployment.DeployedFileCount == 0)
                            {
                                result = new ModDiagnosticEntry(mod.DisplayName, false,
                                    GetTranslatedText(NormalizeLangCode(_config.Language), "DiagNoValidBin"), null);
                            }
                            else
                            {
                                ModProbeResult soloProbe = await ProbeModStartupAsync(gameExe, cancellation.Token);
                                if (soloProbe.Passed)
                                {
                                    mod.IsIncompatible = false;
                                    await TerminateDiagnosticProcessesAsync();
                                    await Task.Delay(TimeSpan.FromSeconds(4), cancellation.Token);
                                    TxtDiagnosticStatus.Text = string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "DiagTryLoadOrder"), mod.DisplayName);
                                    UpdateTelemetry(TxtDiagnosticStatus.Text);
                                    ConfigureDiagnosticModSet(new[] { mod }.Concat(approvedMods).ToList(), originalFileSelections);
                                    ModDeploymentService.DeploymentResult reorderedDeployment = await _deployer.DeployModsAsync(
                                        gameRoot, Mods, cancellationToken: cancellation.Token);
                                    ModProbeResult reorderedProbe = reorderedDeployment.DeployedFileCount > 0
                                        ? await ProbeModStartupAsync(gameExe, cancellation.Token)
                                        : new ModProbeResult(false, GetTranslatedText(NormalizeLangCode(_config.Language), "DiagNoValidBin"), false);
                                    if (reorderedProbe.Passed)
                                    {
                                        approvedMods.Insert(0, mod);
                                        result = new ModDiagnosticEntry(mod.DisplayName, true,
                                            GetTranslatedText(NormalizeLangCode(_config.Language), "DiagOrderAdjusted"), false);
                                    }
                                    else
                                    {
                                        await TerminateDiagnosticProcessesAsync();
                                        await Task.Delay(TimeSpan.FromSeconds(4), cancellation.Token);
                                        conflictivosGrupo.Add(mod);
                                        result = new ModDiagnosticEntry(mod.DisplayName, false,
                                            GetTranslatedText(NormalizeLangCode(_config.Language), "DiagGroupConflictAlone"), false, true);
                                        ConfigureDiagnosticModSet(approvedMods, originalFileSelections);
                                        await _deployer.DeployModsAsync(gameRoot, Mods, cancellationToken: cancellation.Token);
                                    }
                                }
                                else
                                {
                                    mod.IsIncompatible = true;
                                    result = new ModDiagnosticEntry(mod.DisplayName, false,
                                        GetTranslatedText(NormalizeLangCode(_config.Language), "DiagIncompatibleAlone"), true);
                                }
                            }

                            await TerminateDiagnosticProcessesAsync();
                            await Task.Delay(TimeSpan.FromSeconds(4), cancellation.Token);
                        }

                        ConfigureDiagnosticModSet(approvedMods, originalFileSelections);
                        await _deployer.DeployModsAsync(gameRoot, Mods, cancellationToken: cancellation.Token);
                        results.Add(result);
                    }

                    await _repository.SaveModMetadataAsync(mod);
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                cancelled = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                                       InvalidDataException or System.ComponentModel.Win32Exception or TimeoutException)
            {
                diagnosticError = ex.Message;
                ModManagerLogger.LogError("diagnose-mods", ex);
            }
            finally
            {
                try
                {
                    await TerminateGameProcessesAsync();
                    _isBatchUpdatingMods = true;
                    try
                    {
                        foreach (ModEntry mod in Mods)
                        {
                            if (initialStates.TryGetValue(mod.InternalId, out ModStateSnapshot? state))
                                mod.LoadOrder = state.LoadOrder;
                            bool[] savedSelections = originalFileSelections[mod.InternalId];
                            for (int fileIndex = 0; fileIndex < mod.Files.Count; fileIndex++)
                                mod.Files[fileIndex].IsSelected = savedSelections[fileIndex];
                            mod.IsEnabled = approvedMods.Any(approved => approved.InternalId.Equals(mod.InternalId, StringComparison.OrdinalIgnoreCase));
                        }
                    }
                    finally
                    {
                        _isBatchUpdatingMods = false;
                    }

                    foreach (ModEntry mod in Mods.Where(mod => testedMods.Contains(mod.InternalId)))
                        await _repository.SaveModMetadataAsync(mod);
                    List<ModEntry> finalOrder = approvedMods
                        .Concat(Mods.Where(mod => !approvedMods.Contains(mod))
                            .OrderBy(mod => initialStates[mod.InternalId].LoadOrder))
                        .ToList();
                    for (int index = 0; index < finalOrder.Count; index++)
                        finalOrder[index].LoadOrder = index + 1;
                    Mods.Clear();
                    foreach (ModEntry mod in finalOrder)
                        Mods.Add(mod);

                    await _repository.SaveModsAsync(Mods);
                    await _deployer.DeployModsAsync(gameRoot, Mods);
                    if (!cancelled)
                    {
                        if (approvedMods.Count > 0)
                            await SaveDiagnosticProfileAsync("Diagnostico - Estables", approvedMods);
                        if (conflictivosGrupo.Count > 0)
                            await SaveDiagnosticProfileAsync("Diagnostico - Alternativos", conflictivosGrupo);
                        if (approvedMods.Count > 0 || conflictivosGrupo.Count > 0)
                            RefreshProfilesList();
                    }
                    RefreshConflictsAndOrder();
                    _modsView.Refresh();
                    RefreshDeployedModStateSnapshot();
                    if (ModListBox.SelectedItem is ModEntry selected)
                        SetInspectorContext(selected);
                    UpdateReadyTelemetry();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                                           InvalidDataException or System.ComponentModel.Win32Exception or TimeoutException)
                {
                    diagnosticError = string.IsNullOrWhiteSpace(diagnosticError) ? ex.Message : $"{diagnosticError}{Environment.NewLine}{ex.Message}";
                    ModManagerLogger.LogError("finalize-mod-diagnostics", ex);
                }
                finally
                {
                    _diagnosticCancellation = null;
                    cancellation.Dispose();
                    _isDiagnosticsRunning = false;
                    string statusLanguage = NormalizeLangCode(_config.Language);
                    TxtDiagnosticStatus.Text = GetTranslatedText(statusLanguage, cancelled ? "DiagCancelled" : "DiagFinished");
                    RestoreControlStates(controls, previousControlStates);
                    BtnCancelModDiagnostics.IsEnabled = false;
                    UpdateMoveButtonState();
                }
            }

            string language = NormalizeLangCode(_config.Language);
            string passedList = FormatDiagnosticResults(results.Where(result => result.Passed), language);
            string conflictList = FormatDiagnosticResults(results.Where(result => result.IsGroupConflict), language);
            string incompatibleList = FormatDiagnosticResults(results.Where(result => !result.Passed && !result.IsGroupConflict && result.IsIncompatible == true), language);
            string otherFailureList = FormatDiagnosticResults(results.Where(result => !result.Passed && !result.IsGroupConflict && result.IsIncompatible != true), language);
            string summary = $"{GetTranslatedText(language, "DiagApproved")}{Environment.NewLine}{passedList}{Environment.NewLine}{Environment.NewLine}" +
                $"{GetTranslatedText(language, "DiagGroupConflicts")}{Environment.NewLine}{conflictList}{Environment.NewLine}{Environment.NewLine}" +
                $"{GetTranslatedText(language, "DiagIncompatible")}{Environment.NewLine}{incompatibleList}";
            if (otherFailureList != "• " + GetTranslatedText(language, "None"))
                summary += $"{Environment.NewLine}{Environment.NewLine}{GetTranslatedText(language, "DiagOtherFailures")}{Environment.NewLine}{otherFailureList}";
            if (cancelled)
                summary += $"{Environment.NewLine}{Environment.NewLine}{GetTranslatedText(language, "DiagCancelledDetails")}";
            if (!string.IsNullOrWhiteSpace(diagnosticError))
                summary += $"{Environment.NewLine}{Environment.NewLine}{string.Format(GetTranslatedText(language, "DiagOperationError"), diagnosticError)}";

            MessageBox.Show(this, summary, GetTranslatedText(language, "DiagSummaryTitle"), MessageBoxButton.OK,
                results.Any(result => !result.Passed) || diagnosticError != null ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }

        private Task SaveDiagnosticProfileAsync(string profileName, IReadOnlyList<ModEntry> enabledMods)
        {
            var orderById = enabledMods.Select((mod, index) => (mod.InternalId, Order: index + 1))
                .ToDictionary(item => item.InternalId, item => item.Order, StringComparer.OrdinalIgnoreCase);
            List<ProfileModState> states = Mods.Select(mod => new ProfileModState
            {
                InternalId = mod.InternalId,
                IsEnabled = orderById.ContainsKey(mod.InternalId),
                LoadOrder = orderById.TryGetValue(mod.InternalId, out int order) ? order : mod.LoadOrder,
                SelectedVariationName = mod.SelectedVariationName
            }).ToList();
            return _profileService.SaveProfileAsync(profileName, states);
        }

        private void ConfigureDiagnosticModSet(IReadOnlyList<ModEntry> enabledMods,
            IReadOnlyDictionary<string, bool[]> originalFileSelections)
        {
            var enabledIds = enabledMods.Select(mod => mod.InternalId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _isBatchUpdatingMods = true;
            try
            {
                foreach (ModEntry mod in Mods)
                {
                    mod.IsEnabled = enabledIds.Contains(mod.InternalId);
                    int loadOrder = enabledMods.ToList().FindIndex(candidate =>
                        candidate.InternalId.Equals(mod.InternalId, StringComparison.OrdinalIgnoreCase));
                    if (loadOrder >= 0)
                        mod.LoadOrder = loadOrder + 1;

                    bool[] savedSelections = originalFileSelections[mod.InternalId];
                    for (int fileIndex = 0; fileIndex < mod.Files.Count; fileIndex++)
                    {
                        ModFileEntry file = mod.Files[fileIndex];
                        file.IsSelected = savedSelections[fileIndex] && file.Target == InstallTarget.PackedDx12 &&
                            IOPath.GetExtension(file.RelativeSourcePath).Equals(".bin", StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            finally
            {
                _isBatchUpdatingMods = false;
            }
        }

        private static string FormatDiagnosticResults(IEnumerable<ModDiagnosticEntry> diagnosticResults, string language)
        {
            string[] lines = diagnosticResults.Select(result => string.IsNullOrWhiteSpace(result.Details)
                ? $"• {result.ModName}"
                : $"• {result.ModName}: {result.Details}").ToArray();
            return lines.Length == 0 ? $"• {GetTranslatedText(language, "None")}" : string.Join(Environment.NewLine, lines);
        }

        private delegate bool EnumWindowsProc(IntPtr windowHandle, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr windowHandle);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetWindowText(IntPtr windowHandle, StringBuilder text, int maxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetWindowTextLength(IntPtr windowHandle);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr windowHandle, out uint processId);

        private async Task<ModProbeResult> ProbeModStartupAsync(string gameExe, CancellationToken cancellationToken)
        {
            Process launcher = Process.Start(new ProcessStartInfo(gameExe) { WorkingDirectory = IOPath.GetDirectoryName(gameExe)! })
                ?? throw new InvalidOperationException(GetTranslatedText(NormalizeLangCode(_config.Language), "GameProcessStartFailed"));
            launcher.Dispose();

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                Stopwatch detectionTimeout = Stopwatch.StartNew();
                IReadOnlyList<GameProcessSnapshot> gameProcesses = GameProcessMonitor.GetRunningGameProcesses();
                while (gameProcesses.Count == 0 && detectionTimeout.Elapsed < TimeSpan.FromSeconds(20))
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                    gameProcesses = GameProcessMonitor.GetRunningGameProcesses();
                }

                if (gameProcesses.Count == 0)
                    return new ModProbeResult(false, GetTranslatedText(NormalizeLangCode(_config.Language), "DiagNoGameProcess"), true);

                Stopwatch observation = Stopwatch.StartNew();
                while (observation.Elapsed < TimeSpan.FromSeconds(18))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    gameProcesses = GameProcessMonitor.GetRunningGameProcesses();
                    if (gameProcesses.Count == 0)
                    {
                        TimeSpan exitObservedAt = observation.Elapsed;
                        await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                        if (GameProcessMonitor.GetRunningGameProcesses().Count == 0 &&
                            exitObservedAt < TimeSpan.FromSeconds(18))
                            return new ModProbeResult(false, GetTranslatedText(NormalizeLangCode(_config.Language), "DiagCrashReason"), true);
                    }
                    else if (HasVisibleGameErrorWindow(gameProcesses))
                    {
                        await TerminateGameProcessesAsync();
                        return new ModProbeResult(false, GetTranslatedText(NormalizeLangCode(_config.Language), "DiagCrashReason"), true);
                    }

                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                }

                gameProcesses = GameProcessMonitor.GetRunningGameProcesses();
                if (gameProcesses.Count == 0)
                {
                    TimeSpan exitObservedAt = observation.Elapsed;
                    await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                    gameProcesses = GameProcessMonitor.GetRunningGameProcesses();
                    if (gameProcesses.Count == 0 && exitObservedAt < TimeSpan.FromSeconds(18))
                        return new ModProbeResult(false, GetTranslatedText(NormalizeLangCode(_config.Language), "DiagCrashReason"), true);
                }

                if (HasVisibleGameErrorWindow(gameProcesses))
                {
                    await TerminateGameProcessesAsync();
                    return new ModProbeResult(false, GetTranslatedText(NormalizeLangCode(_config.Language), "DiagCrashReason"), true);
                }

                return new ModProbeResult(true, GetTranslatedText(NormalizeLangCode(_config.Language), "DiagStable"), false);
            }
            finally
            {
                await TerminateGameProcessesAsync();
            }
        }

        private static bool HasVisibleGameErrorWindow(IReadOnlyList<GameProcessSnapshot> gameProcesses)
        {
            var mainWindowHandles = new Dictionary<int, IntPtr>();
            foreach (GameProcessSnapshot gameProcess in gameProcesses)
            {
                try
                {
                    using Process process = Process.GetProcessById(gameProcess.Id);
                    mainWindowHandles[gameProcess.Id] = process.MainWindowHandle;
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                }
            }

            bool foundErrorWindow = false;
            EnumWindowsProc callback = (windowHandle, _) =>
            {
                if (!IsWindowVisible(windowHandle))
                    return true;

                GetWindowThreadProcessId(windowHandle, out uint processId);
                int processIdValue = unchecked((int)processId);
                if (!mainWindowHandles.TryGetValue(processIdValue, out IntPtr mainWindowHandle) || windowHandle == mainWindowHandle)
                    return true;

                int titleLength = GetWindowTextLength(windowHandle);
                if (titleLength <= 0)
                    return true;

                var title = new StringBuilder(titleLength + 1);
                GetWindowText(windowHandle, title, title.Capacity);
                foundErrorWindow = string.Equals(title.ToString(), "Error", StringComparison.Ordinal);
                return !foundErrorWindow;
            };

            EnumWindows(callback, IntPtr.Zero);
            GC.KeepAlive(callback);
            return foundErrorWindow;
        }

        private async Task TerminateDiagnosticProcessesAsync()
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                Process[] gameProcesses = Process.GetProcessesByName("HorizonZeroDawn");
                Process[] crashProcesses = Process.GetProcessesByName("WerFault");
                if (gameProcesses.Length == 0 && crashProcesses.Length == 0)
                    return;

                foreach (Process process in gameProcesses.Concat(crashProcesses))
                {
                    try
                    {
                        if (!process.HasExited)
                            process.Kill(entireProcessTree: true);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500));
            }

            Process[] remainingGameProcesses = Process.GetProcessesByName("HorizonZeroDawn");
            Process[] remainingCrashProcesses = Process.GetProcessesByName("WerFault");
            bool processesStillRunning = remainingGameProcesses.Length > 0 || remainingCrashProcesses.Length > 0;
            foreach (Process process in remainingGameProcesses.Concat(remainingCrashProcesses))
                process.Dispose();
            if (processesStillRunning)
                throw new TimeoutException(GetTranslatedText(NormalizeLangCode(_config.Language), "DiagnosticProcessCleanupError"));
        }

        private async Task TerminateGameProcessesAsync()
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                Process[] processes = Process.GetProcessesByName("HorizonZeroDawn");
                if (processes.Length == 0)
                    return;

                foreach (Process process in processes)
                {
                    try
                    {
                        if (!process.HasExited)
                            process.Kill(entireProcessTree: true);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500));
            }

            Process[] remainingProcesses = Process.GetProcessesByName("HorizonZeroDawn");
            bool gameStillRunning = remainingProcesses.Length > 0;
            foreach (Process process in remainingProcesses)
                process.Dispose();
            if (gameStillRunning)
                throw new TimeoutException(GetTranslatedText(NormalizeLangCode(_config.Language), "DiagnosticGameCleanupError"));
        }

        private async Task MoveSelectedModAsync(int direction)
        {
            if (ModListBox.SelectedItem is not ModEntry selected) return;
            if (!string.IsNullOrWhiteSpace(TxtSearch.Text) || CmbFilter.SelectedIndex != 0)
            {
                UpdateTelemetry(GetTranslatedText(NormalizeLangCode(_config.Language), "ClearOrderSearch"));
                UpdateMoveButtonState();
                return;
            }

            int oldIndex = Mods.IndexOf(selected);
            int newIndex = oldIndex + direction;
            if (newIndex < 0 || newIndex >= Mods.Count) return;

            Mods.Move(oldIndex, newIndex);
            for (int i = 0; i < Mods.Count; i++)
                Mods[i].LoadOrder = i + 1;
            ModListBox.SelectedItem = selected;
            RefreshConflictsAndOrder();
            RefreshMergeCandidates();
            SetInspectorContext(selected);
            UpdateMoveButtonState();
            if (!await ApplyCurrentModSelectionAsync())
                return;
            _soundManager.PlayClick();
            UpdateTelemetry($"#{newIndex + 1:D2} // {selected.DisplayName}");
        }

        private void UpdateMoveButtonState()
        {
            if (BtnMoveUp == null || BtnMoveDown == null)
                return;

            bool canReorder = !_isDeploymentRunning &&
                              string.IsNullOrWhiteSpace(TxtSearch.Text) &&
                              CmbFilter.SelectedIndex == 0;
            int selectedIndex = ModListBox.SelectedItem is ModEntry selected ? Mods.IndexOf(selected) : -1;
            BtnMoveUp.IsEnabled = canReorder && selectedIndex > 0;
            BtnMoveDown.IsEnabled = canReorder && selectedIndex >= 0 && selectedIndex < Mods.Count - 1;
        }

        private void BtnPkgSelectCover_Click(object sender, RoutedEventArgs e)
        {
            _soundManager.PlayClick();
            var dialog = new OpenFileDialog
            {
                Filter = GetTranslatedText(NormalizeLangCode(_config.Language), "ImageFilesFilter")
            };
            if (dialog.ShowDialog() == true)
            {
                TxtPkgCoverPath.Text = dialog.FileName;
                UpdatePackageLivePreview();
            }
        }

        private void BtnPkgAddFiles_Click(object sender, RoutedEventArgs e)
        {
            _soundManager.PlayClick();
            string language = NormalizeLangCode(_config.Language);
            var dialog = new OpenFileDialog
            {
                Title = GetTranslatedText(language, "PackagerSelectFilesTitle"),
                Filter = GetTranslatedText(language, "PackagerSelectFilesFilter"),
                Multiselect = true
            };

            if (dialog.ShowDialog() == true)
            {
                foreach (string f in dialog.FileNames)
                {
                    if (!PackagerFiles.Contains(f))
                        PackagerFiles.Add(f);
                }
            }
        }

        private async void BtnPkgBuildZip_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TxtPkgName.Text) || PackagerFiles.Count == 0)
            {
                _soundManager.PlayAlert();
                UpdateTelemetry(GetTranslatedText(NormalizeLangCode(_config.Language), "PackagerMissingInfo"));
                return;
            }

            string language = NormalizeLangCode(_config.Language);
            var saveDialog = new SaveFileDialog
            {
                Title = GetTranslatedText(language, "PackagerSaveTitle"),
                Filter = GetTranslatedText(language, "PackagerSaveFilter"),
                FileName = $"{ModEntry.SanitizeFileName(TxtPkgName.Text)}_v{TxtPkgVersion.Text}.hzdmod"
            };

            if (saveDialog.ShowDialog() != true) return;

            var manifest = new ModInfoManifest
            {
                Name = TxtPkgName.Text.Trim(),
                Author = string.IsNullOrWhiteSpace(TxtPkgAuthor.Text) ? LocalizationService.T("LocalAuthor") : TxtPkgAuthor.Text.Trim(),
                Version = TxtPkgVersion.Text.Trim(),
                Category = CmbPkgCategory.SelectedItem?.ToString() ?? "Visual",
                Description = TxtPkgDescription.Text.Trim()
            };

            await _packagerService.PackageModAsync(manifest, PackagerFiles, TxtPkgCoverPath.Text, saveDialog.FileName);
            _soundManager.PlayClick();
            UpdateTelemetry(string.Format(GetTranslatedText(language, "PackageGenerated"), IOPath.GetFileName(saveDialog.FileName)));
        }

        private void AttachModEvents(ModEntry mod)
        {
            _deployedModStates.TryAdd(mod.InternalId,
                new ModStateSnapshot(mod.IsEnabled, mod.LoadOrder, mod.SelectedVariationName));

            mod.PropertyChanged += async (_, e) =>
            {
                if (e.PropertyName == nameof(ModEntry.IsEnabled) && mod.IsEnabled &&
                    !_isBatchUpdatingMods && mod.IsIncompatible)
                    mod.IsIncompatible = false;

                if (e.PropertyName is not (nameof(ModEntry.IsEnabled) or nameof(ModEntry.IsIncompatible) or nameof(ModEntry.DisplayName)
                    or nameof(ModEntry.Category) or nameof(ModEntry.Notes) or nameof(ModEntry.SelectedVariationName)))
                    return;

                bool deploymentChanged = e.PropertyName is nameof(ModEntry.IsEnabled) or nameof(ModEntry.SelectedVariationName);
                if (deploymentChanged)
                {
                    RefreshConflictsAndOrder();
                    _modsView.Refresh();
                    UpdateReadyTelemetry();
                }

                if (ModListBox.SelectedItem is ModEntry selected && ReferenceEquals(selected, mod))
                    SetInspectorContext(selected);

                if (_isBatchUpdatingMods || _isDeploymentRunning || !Mods.Contains(mod))
                    return;

                if (deploymentChanged)
                {
                    if (await ApplyCurrentModSelectionAsync() && !_suppressToggleSound)
                        _soundManager.PlayToggle();
                    return;
                }

                try
                {
                    if (e.PropertyName is nameof(ModEntry.Category) or nameof(ModEntry.IsIncompatible))
                        await _repository.SaveModMetadataAsync(mod);
                    await _repository.SaveModsAsync(Mods);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    ModManagerLogger.LogError("save-mod-library", ex);
                    UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "LibrarySaveFailed"), ex.Message));
                }
            };
        }

        private void RefreshDeployedModStateSnapshot()
        {
            _deployedModStates.Clear();
            foreach (ModEntry mod in Mods)
                _deployedModStates[mod.InternalId] = new ModStateSnapshot(mod.IsEnabled, mod.LoadOrder, mod.SelectedVariationName);
        }

        private Control[] GetDeploymentControls() => new Control[]
        {
            ModListBox, BtnApplyAndPlay, BtnRestoreVanilla, BtnCheckAll, BtnUncheckAll,
            BtnDeleteAllMods, BtnAddMod, BtnImportFolder, BtnRemoveMod, BtnMoveUp, BtnMoveDown,
            BtnLoadProfile, BtnDeleteProfile, BtnDiagnoseMods, BtnCancelModDiagnostics
        };

        private static bool[] SetControlsEnabled(Control[] controls, bool enabled)
        {
            bool[] previousStates = controls.Select(control => control.IsEnabled).ToArray();
            foreach (Control control in controls)
                control.IsEnabled = enabled;
            return previousStates;
        }

        private static void RestoreControlStates(Control[] controls, bool[] previousStates)
        {
            for (int i = 0; i < controls.Length; i++)
                controls[i].IsEnabled = previousStates[i];
        }

        private async Task<bool> ApplyCurrentModSelectionAsync()
        {
            if (_isDeploymentRunning)
                return false;

            _isDeploymentRunning = true;
            Control[] deploymentControls = GetDeploymentControls();
            bool[] previousControlStates = SetControlsEnabled(deploymentControls, false);
            DeployProgressBar.IsIndeterminate = false;
            DeployProgressBar.Value = 0;

            try
            {
                if (string.IsNullOrWhiteSpace(_config.GameRootPath))
                    throw new DirectoryNotFoundException(GetTranslatedText(NormalizeLangCode(_config.Language), "SetGamePathBeforeClean"));

                RefreshConflictsAndOrder();
                await _repository.SaveModsAsync(Mods);
                ModDeploymentService.DeploymentResult deploymentResult = await _deployer.DeployModsAsync(
                    _config.GameRootPath,
                    Mods,
                    new Progress<double>(value => DeployProgressBar.Value = value));
                RefreshDeployedModStateSnapshot();
                ShowDeploymentWarnings(deploymentResult.Warnings);
                UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "DeploymentSynced"), deploymentResult.DeployedFileCount));
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or ArgumentException or NotSupportedException or System.Text.Json.JsonException)
            {
                ModManagerLogger.LogError("apply-mod-selection", ex);
                _isBatchUpdatingMods = true;
                foreach (ModEntry mod in Mods)
                {
                    if (_deployedModStates.TryGetValue(mod.InternalId, out ModStateSnapshot? state))
                    {
                        mod.IsEnabled = state.IsEnabled;
                        mod.LoadOrder = state.LoadOrder;
                        mod.SelectedVariationName = state.SelectedVariationName;
                    }
                }
                _isBatchUpdatingMods = false;
                var restoredOrder = Mods.OrderBy(mod => mod.LoadOrder).ToList();
                for (int index = 0; index < restoredOrder.Count; index++)
                {
                    int currentIndex = Mods.IndexOf(restoredOrder[index]);
                    if (currentIndex != index)
                        Mods.Move(currentIndex, index);
                }
                RefreshConflictsAndOrder();
                _modsView.Refresh();
                if (ModListBox.SelectedItem is ModEntry selectedMod)
                    SetInspectorContext(selectedMod);
                try
                {
                    await _repository.SaveModsAsync(Mods);
                }
                catch (Exception saveException) when (saveException is IOException or UnauthorizedAccessException)
                {
                    ModManagerLogger.LogError("rollback-mod-library", saveException);
                }
                _soundManager.PlayAlert();
                UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "ChangesNotApplied"), ex.Message));
                return false;
            }
            finally
            {
                _isDeploymentRunning = false;
                RestoreControlStates(deploymentControls, previousControlStates);
                UpdateMoveButtonState();
                DeployProgressBar.IsIndeterminate = false;
                DeployProgressBar.Value = 100;
            }
        }

        private void ShowDeploymentWarnings(IReadOnlyList<ModDeploymentService.DeploymentWarning> warnings)
        {
            if (warnings.Count == 0)
                return;

            string language = NormalizeLangCode(_config.Language);
            string details = string.Join(Environment.NewLine, warnings.Select(warning =>
                $"• {warning.ModName} ({warning.FileName}): {LocalizeBinValidationReason(language, warning.Reason)}"));
            MessageBox.Show(this,
                $"{GetTranslatedText(language, "DeploymentWarningIntro")}{Environment.NewLine}{details}",
                GetTranslatedText(language, "DeploymentWarningTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void ReportImportProgress(string message)
        {
            string language = NormalizeLangCode(_config.Language);
            if (message.StartsWith("ADVERTENCIA .bin:", StringComparison.Ordinal))
            {
                string reason = message["ADVERTENCIA .bin:".Length..].Trim();
                string localizedReason = LocalizeBinValidationReason(language, reason);
                string localizedMessage = string.Format(GetTranslatedText(language, "BinRejectedProgress"), localizedReason);
                UpdateTelemetry(localizedMessage);
                MessageBox.Show(this, localizedMessage, GetTranslatedText(language, "BinRejectedTitle"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (message.StartsWith("Importando ", StringComparison.Ordinal))
            {
                UpdateTelemetry(string.Format(GetTranslatedText(language, "ImportProgress"), message["Importando ".Length..].TrimEnd('.')));
                return;
            }

            UpdateTelemetry(message);
        }

        private static string LocalizeBinValidationReason(string language, string reason)
        {
            if (reason == "El archivo no existe.")
                return GetTranslatedText(language, "BinReasonNotFound");
            if (reason == "No se pudo leer una cabecera binaria completa de 64 bytes.")
                return GetTranslatedText(language, "BinReasonHeader");
            if (reason == "El archivo comienza con una firma de archivo comprimido, no con un paquete binario Decima.")
                return GetTranslatedText(language, "BinReasonCompressed");
            if (reason == "El archivo comienza con una firma de texto, no con un paquete binario Decima.")
                return GetTranslatedText(language, "BinReasonText");
            if (reason == "La cabecera no presenta campos binarios válidos compatibles con un paquete Decima.")
                return GetTranslatedText(language, "BinReasonInvalidHeader");

            Match sizeMatch = Regex.Match(reason, @"^El archivo tiene (\d+) bytes; se requieren más de 64 bytes\.$");
            if (sizeMatch.Success)
                return string.Format(GetTranslatedText(language, "BinReasonTooSmall"), sizeMatch.Groups[1].Value);

            const string readErrorPrefix = "No se pudo leer el archivo: ";
            if (reason.StartsWith(readErrorPrefix, StringComparison.Ordinal))
                return string.Format(GetTranslatedText(language, "BinReasonReadError"), reason[readErrorPrefix.Length..]);

            return reason;
        }

        private bool FilterModPredicate(object obj)
        {
            if (obj is not ModEntry mod) return false;
            int filterIndex = CmbFilter.SelectedIndex;
            if (filterIndex == 1 && !mod.IsEnabled) return false;
            if (filterIndex == 2 && !mod.HasConflicts) return false;

            string query = TxtSearch.Text.Trim();
            if (string.IsNullOrEmpty(query)) return true;

            return mod.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                   mod.Author.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                   mod.DeployedFileNamePreview.Contains(query, StringComparison.OrdinalIgnoreCase);
        }

        private void ModListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
            _dragStartPoint = e.GetPosition(null);

        private void ModRow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement row || FindParent<ListBoxItem>(row) is not ListBoxItem item ||
                item.DataContext is not ModEntry mod)
                return;

            bool alreadySelected = ReferenceEquals(ModListBox.SelectedItem, mod);
            ModListBox.SelectedItem = mod;
            if (alreadySelected)
                SetInspectorContext(mod);
        }

        private void ModListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ModListBox.SelectedItem is ModEntry selected)
                SetInspectorContext(selected);
            UpdateMoveButtonState();
        }

        private void ModListBox_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            if (e.OriginalSource is DependencyObject dep && FindParent<CheckBox>(dep) != null) return;

            Vector diff = _dragStartPoint - e.GetPosition(null);
            if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                if (ModListBox.SelectedItem is ModEntry draggedMod)
                {
                    if (!string.IsNullOrWhiteSpace(TxtSearch.Text) || CmbFilter.SelectedIndex != 0)
                    {
                        UpdateTelemetry(GetTranslatedText(NormalizeLangCode(_config.Language), "ClearOrderSearch"));
                        return;
                    }
                    DragDrop.DoDragDrop(ModListBox, new DataObject(ReorderDragFormat, draggedMod), DragDropEffects.Move);
                }
            }
        }


        private static T? FindParent<T>(DependencyObject? child) where T : DependencyObject
        {
            while (child != null)
            {
                if (child is T parent) return parent;
                child = VisualTreeHelper.GetParent(child);
            }
            return null;
        }
        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBoxBase or PasswordBox)
                return;

            if (e.Key == Key.F5)
            {
                _modsView.Refresh();
                RefreshConflictsAndOrder();
                UpdateReadyTelemetry();
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && ModListBox.SelectedItem is ModEntry)
            {
                BtnRemoveMod_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
        }

        private void SetInspectorContext(ModEntry mod)
        {
            string lang = NormalizeLangCode(_config.Language);
            var vm = ModMetadataAnalyzer.BuildInspectorViewModel(
                mod,
                GetTranslatedText(lang, "InspectorOpenNexus"),
                GetTranslatedText(lang, "InspectorCategoryAutoHint"));

            if (FindName("InspectorPanel") is FrameworkElement panel)
            {
                panel.DataContext = vm;
            }
            else if (FindParent<Border>(LblInspectorHeader) is Border inspectorBorder)
            {
                inspectorBorder.DataContext = vm;
            }
        }

        private void RefreshProfilesList()
        {
            var profiles = _profileService.GetAvailableProfiles();
            LstProfiles.ItemsSource = profiles;
            TxtProfilePreview.Text = GetTranslatedText(NormalizeLangCode(_config.Language), "SelectProfilePreview");

            string lang = NormalizeLangCode(_config.Language);
            string quickLabel = GetTranslatedText(lang, "QuickProfile");
            var quickItems = new List<string> { quickLabel };
            quickItems.AddRange(profiles);
            CmbQuickProfile.ItemsSource = quickItems;
            CmbQuickProfile.SelectedIndex = 0;
        }

        private async void LstProfiles_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LstProfiles.SelectedItem is not string profileName)
            {
                TxtProfilePreview.Text = GetTranslatedText(NormalizeLangCode(_config.Language), "SelectProfilePreview");
                return;
            }

            try
            {
                ModProfileData? profile = await _profileService.LoadProfileAsync(profileName);
                if (profile == null)
                {
                    TxtProfilePreview.Text = GetTranslatedText(NormalizeLangCode(_config.Language), "ProfilePreviewLoadFailed");
                    return;
                }

                var includedIds = profile.ModStates.Where(state => state.IsEnabled)
                    .OrderBy(state => state.LoadOrder)
                    .Select(state => state.InternalId)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                string[] names = Mods.Where(mod => includedIds.Contains(mod.InternalId))
                    .OrderBy(mod => profile.ModStates.First(state => state.InternalId.Equals(mod.InternalId, StringComparison.OrdinalIgnoreCase)).LoadOrder)
                    .Select(mod => mod.DisplayName)
                    .ToArray();
                TxtProfilePreview.Text = names.Length == 0
                    ? GetTranslatedText(NormalizeLangCode(_config.Language), "ProfilePreviewEmpty")
                    : string.Join(Environment.NewLine, names.Select(name => $"• {name}"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                ModManagerLogger.LogError("preview-profile", ex);
                TxtProfilePreview.Text = string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "ProfilePreviewReadFailed"), ex.Message);
            }
        }

        private async void CmbQuickProfile_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbQuickProfile.SelectedIndex <= 0 || CmbQuickProfile.SelectedItem is not string profileName)
                return;

            if (await ApplyProfileByNameAsync(profileName))
                _soundManager.PlayClick();
            CmbQuickProfile.SelectedIndex = 0;
        }

        private async void BtnSaveProfile_Click(object sender, RoutedEventArgs e)
        {
            string name = TxtNewProfileName.Text.Trim();
            if (string.IsNullOrEmpty(name)) return;

            await _profileService.SaveProfileAsync(name, Mods);
            TxtNewProfileName.Clear();
            RefreshProfilesList();
            _soundManager.PlayClick();
            UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "ProfileSaved"), name));
        }

        private async void BtnLoadProfile_Click(object sender, RoutedEventArgs e)
        {
            if (LstProfiles.SelectedItem is not string selectedName) return;
            if (await ApplyProfileByNameAsync(selectedName))
                TabBtnMods.IsChecked = true;
        }

        private async Task<bool> ApplyProfileByNameAsync(string profileName)
        {
            var profile = await _profileService.LoadProfileAsync(profileName);
            if (profile == null) return false;

            var stateMap = profile.ModStates.ToDictionary(s => s.InternalId);
            _isBatchUpdatingMods = true;
            try
            {
                foreach (var mod in Mods)
                {
                    if (stateMap.TryGetValue(mod.InternalId, out var state))
                    {
                        mod.IsEnabled = state.IsEnabled;
                        mod.LoadOrder = state.LoadOrder;
                        if (state.SelectedVariationName != null &&
                            mod.Variations.Any(variation => string.Equals(
                                variation.Name, state.SelectedVariationName, StringComparison.OrdinalIgnoreCase)))
                        {
                            mod.SelectedVariationName = state.SelectedVariationName;
                        }
                    }
                    else
                    {
                        mod.IsEnabled = false;
                    }
                }
            }
            finally
            {
                _isBatchUpdatingMods = false;
            }

            string? selectedModId = (ModListBox.SelectedItem as ModEntry)?.InternalId;
            var reordered = Mods.OrderBy(m => m.LoadOrder).ToList();
            Mods.Clear();
            foreach (var m in reordered) Mods.Add(m);
            ModListBox.SelectedItem = reordered.FirstOrDefault(mod => mod.InternalId == selectedModId)
                                      ?? reordered.FirstOrDefault();

            RefreshConflictsAndOrder();
            RefreshMergeCandidates();
            if (!await ApplyCurrentModSelectionAsync())
                return false;
            UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "ProfileLoaded"), profileName));
            return true;
        }

        private void BtnDeleteProfile_Click(object sender, RoutedEventArgs e)
        {
            if (LstProfiles.SelectedItem is not string selectedName) return;
            _profileService.DeleteProfile(selectedName);
            RefreshProfilesList();
            _soundManager.PlayClick();
            UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "ProfileDeleted"), selectedName));
        }

        private void LoadIniControls()
        {
            TxtGamePathDisplay.Text = !string.IsNullOrEmpty(_config.GameRootPath)
                ? NormalizeWindowsPath(_config.GameRootPath)
                : "No configurado";
            PwdNexusApiKey.Password = _config.NexusApiKey ?? string.Empty;
            SliderMusicVolume.Value = Math.Clamp(_config.MusicVolume, 0, 1) * 100;
            SliderSfxVolume.Value = Math.Clamp(_config.SfxVolume, 0, 1) * 100;
            ChkMinimizeOnGameLaunch.IsChecked = _config.MinimizeOnGameLaunch;

            if (double.TryParse(_envManager.ReadIniSetting("FOV"), NumberStyles.Any, CultureInfo.InvariantCulture, out double fov))
                SliderFov.Value = Math.Clamp(fov, 50, 110);

            if (double.TryParse(_envManager.ReadIniSetting("Sharpness"), NumberStyles.Any, CultureInfo.InvariantCulture, out double sharp))
                SliderSharpness.Value = Math.Clamp(sharp, 0, 1);
        }

        private void SliderMusicVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtMusicVolumeValue == null) return;
            TxtMusicVolumeValue.Text = $"{SliderMusicVolume.Value:0}%";
            _soundManager.SetMusicVolume(SliderMusicVolume.Value / 100.0);
        }

        private void SliderSfxVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtSfxVolumeValue == null) return;
            TxtSfxVolumeValue.Text = $"{SliderSfxVolume.Value:0}%";
            _soundManager.SetSfxVolume(SliderSfxVolume.Value / 100.0);
        }

        private async void MinimizeOnGameLaunch_Changed(object sender, RoutedEventArgs e)
        {
            if (ChkMinimizeOnGameLaunch.IsChecked.HasValue)
            {
                _config.MinimizeOnGameLaunch = ChkMinimizeOnGameLaunch.IsChecked.Value;
                try
                {
                    await _repository.SaveConfigAsync(_config);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    ModManagerLogger.LogError("save-minimize-on-launch", ex);
                    UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "PreferenceSaveError"), ex.Message));
                }
            }
        }

        private async void BtnSaveIniSettings_Click(object sender, RoutedEventArgs e)
        {
            _config.NexusApiKey = PwdNexusApiKey.Password.Trim();
            _config.MusicVolume = SliderMusicVolume.Value / 100.0;
            _config.SfxVolume = SliderSfxVolume.Value / 100.0;
            _config.MinimizeOnGameLaunch = ChkMinimizeOnGameLaunch.IsChecked == true;
            await _repository.SaveConfigAsync(_config);

            _envManager.WriteIniSetting("FOV", ((int)SliderFov.Value).ToString());
            _envManager.WriteIniSetting("Sharpness", SliderSharpness.Value.ToString("0.00", CultureInfo.InvariantCulture));
            _soundManager.PlayClick();
            UpdateTelemetry(GetTranslatedText(NormalizeLangCode(_config.Language), "SettingsSaved"));
        }

        private async void BtnAddMod_Click(object sender, RoutedEventArgs e)
        {
            string language = NormalizeLangCode(_config.Language);
            var dialog = new OpenFileDialog
            {
                Title = GetTranslatedText(language, "ImportPackagesTitle"),
                Filter = GetTranslatedText(language, "ImportPackagesFilter"),
                Multiselect = true
            };

            if (dialog.ShowDialog() == true)
                await ImportFilesAsync(dialog.FileNames);
        }

        private async void BtnImportFolder_Click(object sender, RoutedEventArgs e)
        {
            string language = NormalizeLangCode(_config.Language);
            var dialog = new OpenFolderDialog
            {
                Title = GetTranslatedText(language, "ImportFolderPickerTitle"),
                Multiselect = false
            };

            if (dialog.ShowDialog(this) != true)
                return;

            string selectedFolder = IOPath.GetFullPath(dialog.FolderName)
                .TrimEnd(IOPath.DirectorySeparatorChar, IOPath.AltDirectorySeparatorChar);
            if (IsUnsafeImportFolder(selectedFolder))
            {
                MessageBox.Show(this,
                    GetTranslatedText(language, "UnsafeImportFolderMessage"),
                    GetTranslatedText(language, "InvalidFolderTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await ImportFolderAsync(selectedFolder);
        }

        private async Task<int> ImportFolderAsync(string folderPath)
        {
            if (_isDeploymentRunning)
                return 0;

            int importedCount = 0;
            _isDeploymentRunning = true;
            Control[] controls = GetDeploymentControls();
            bool[] previousStates = SetControlsEnabled(controls, false);
            DeployProgressBar.IsIndeterminate = true;
            try
            {
                var progress = new Progress<string>(ReportImportProgress);
                List<ModEntry> importedMods = await _importer.ImportFolderFilesAsync(folderPath, Mods.Count + 1, progress);
                importedCount = importedMods.Count;
                foreach (ModEntry mod in importedMods)
                {
                    AttachModEvents(mod);
                    Mods.Add(mod);
                }

                await _repository.SaveModsAsync(Mods);
                RefreshConflictsAndOrder();
                RefreshMergeCandidates();
                RefreshDeployedModStateSnapshot();
                if (importedMods.Count > 0)
                    ModListBox.SelectedItem = importedMods[^1];
                UpdateEmptyStateVisibility();
                if (importedMods.Count > 0)
                    _soundManager.PlayClick();
                int variationCount = importedMods.Sum(mod => mod.Variations.Count);
                UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "ModsAdded"), importedMods.Count, variationCount));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
            {
                ModManagerLogger.LogError("import-mod-folder", ex);
                UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "ImportFolderFailed"), ex.Message));
                _soundManager.PlayAlert();
            }
            finally
            {
                _isDeploymentRunning = false;
                RestoreControlStates(controls, previousStates);
                UpdateMoveButtonState();
                DeployProgressBar.IsIndeterminate = false;
                DeployProgressBar.Value = 100;
            }

            return importedCount;
        }

        private async void BtnDeleteAllMods_Click(object sender, RoutedEventArgs e)
        {
            if (_isDeploymentRunning)
                return;

            string language = NormalizeLangCode(_config.Language);
            MessageBoxResult confirmation = MessageBox.Show(this,
                GetTranslatedText(language, "DeleteAllDetailedConfirm"),
                GetTranslatedText(language, "DeleteAllModsTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirmation != MessageBoxResult.Yes)
                return;

            if (string.IsNullOrWhiteSpace(_config.GameRootPath))
            {
                UpdateTelemetry(GetTranslatedText(NormalizeLangCode(_config.Language), "SetGamePathBeforeClean"));
                return;
            }

            _isDeploymentRunning = true;
            Control[] controls = GetDeploymentControls();
            bool[] previousStates = SetControlsEnabled(controls, false);
            DeployProgressBar.IsIndeterminate = true;
            try
            {
                await _deployer.ClearAllManagedModsAsync(_config.GameRootPath);
                string[] repositoryFolders = Mods.Select(mod => mod.RepositoryFolder).ToArray();
                List<string> failedFolders = await Task.Run(() => DeleteManagedRepositoryFolders(repositoryFolders));

                Mods.Clear();
                _deployedModStates.Clear();
                await _repository.SaveModsAsync(Mods);
                RefreshConflictsAndOrder();
                RefreshMergeCandidates();
                UpdateEmptyStateVisibility();
                DataContext = null;

                if (failedFolders.Count == 0)
                {
                    _soundManager.PlayClick();
                    UpdateTelemetry(GetTranslatedText(NormalizeLangCode(_config.Language), "AllModsRemoved"));
                }
                else
                {
                    _soundManager.PlayAlert();
                    UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "PartialRepositoryRemoval"), failedFolders.Count));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or ArgumentException or NotSupportedException or System.Text.Json.JsonException)
            {
                ModManagerLogger.LogError("delete-all-mods", ex);
                UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "CleanupFailed"), ex.Message));
                _soundManager.PlayAlert();
            }
            finally
            {
                _isDeploymentRunning = false;
                RestoreControlStates(controls, previousStates);
                DeployProgressBar.IsIndeterminate = false;
                DeployProgressBar.Value = 100;
            }
        }

        private static List<string> DeleteManagedRepositoryFolders(IEnumerable<string> repositoryFolders)
        {
            string storageRoot = IOPath.GetFullPath(IOPath.Combine(AppContext.BaseDirectory, "Data", "Mods"))
                .TrimEnd(IOPath.DirectorySeparatorChar) + IOPath.DirectorySeparatorChar;
            var failures = new List<string>();
            foreach (string repositoryFolder in repositoryFolders.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    string fullPath = IOPath.GetFullPath(repositoryFolder);
                    if (!fullPath.StartsWith(storageRoot, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(fullPath))
                        continue;
                    FileSystemSafety.DeleteDirectory(fullPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    ModManagerLogger.LogError("delete-mod-repository", ex);
                    failures.Add(repositoryFolder);
                }
            }
            return failures;
        }

        private async void BtnRemoveMod_Click(object sender, RoutedEventArgs e)
        {
            if (ModListBox.SelectedItem is not ModEntry selected || _isDeploymentRunning) return;

            string language = NormalizeLangCode(_config.Language);
            var confirm = MessageBox.Show(this,
                string.Format(GetTranslatedText(language, "ConfirmDeleteMod"), selected.DisplayName),
                GetTranslatedText(language, "ConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            int oldIndex = Mods.IndexOf(selected);
            Mods.Remove(selected);
            RefreshConflictsAndOrder();
            RefreshMergeCandidates();
            if (!await ApplyCurrentModSelectionAsync())
            {
                Mods.Insert(Math.Clamp(oldIndex, 0, Mods.Count), selected);
                RefreshConflictsAndOrder();
                RefreshMergeCandidates();
                return;
            }

            _deployedModStates.Remove(selected.InternalId);
            string modsRoot = IOPath.GetFullPath(IOPath.Combine(AppContext.BaseDirectory, "Data", "Mods"))
                .TrimEnd(IOPath.DirectorySeparatorChar) + IOPath.DirectorySeparatorChar;
            string repositoryFolder = IOPath.GetFullPath(selected.RepositoryFolder);
            if (repositoryFolder.StartsWith(modsRoot, StringComparison.OrdinalIgnoreCase) && Directory.Exists(repositoryFolder))
            {
                try
                {
                    FileSystemSafety.DeleteDirectory(repositoryFolder);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    ModManagerLogger.LogError("remove-mod-repository", ex);
                    UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "ModCacheCleanupWarning"), ex.Message));
                }
            }

            UpdateEmptyStateVisibility();
            DataContext = Mods.Count > 0 ? new { SelectedMod = Mods[0] } : null;
            _soundManager.PlayClick();
            UpdateReadyTelemetry();
        }

        private async Task<int> ImportFilesAsync(string[] filePaths, int? nexusModId = null, int? nexusFileId = null)
        {
            if (_isDeploymentRunning)
                return 0;

            int importedCount = 0;
            _isDeploymentRunning = true;
            Control[] controls = GetDeploymentControls();
            bool[] previousStates = SetControlsEnabled(controls, false);
            DeployProgressBar.IsIndeterminate = true;
            try
            {
                var progress = new Progress<string>(ReportImportProgress);
                List<ModEntry> importedMods = await _importer.ImportSelectedFilesAsync(filePaths, Mods.Count + 1, progress);
                foreach (ModEntry mod in importedMods)
                {
                    if (nexusModId is > 0 && nexusFileId is > 0)
                    {
                        mod.NexusInfo = new NexusMetadata
                        {
                            ModId = nexusModId.Value,
                            FileId = nexusFileId.Value,
                            NexusUrl = $"https://www.nexusmods.com/horizonzerodawn/mods/{nexusModId.Value}"
                        };
                    }
                    AttachModEvents(mod);
                    Mods.Add(mod);
                }

                importedCount = importedMods.Count;
                if (importedMods.Count > 0)
                    ModListBox.SelectedItem = importedMods[^1];
                RefreshConflictsAndOrder();
                RefreshMergeCandidates();
                RefreshDeployedModStateSnapshot();
                await _repository.SaveModsAsync(Mods);
                if (nexusModId is > 0 && nexusFileId is > 0)
                {
                    foreach (ModEntry mod in importedMods)
                        await _repository.SaveModMetadataAsync(mod);
                }
                if (importedMods.Count > 0)
                    _soundManager.PlayClick();
                UpdateEmptyStateVisibility();
                int variationCount = importedMods.Sum(mod => mod.Variations.Count);
                UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "ModsAdded"), importedMods.Count, variationCount));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
            {
                ModManagerLogger.LogError("import-mods", ex);
                await _repository.SaveModsAsync(Mods);
                UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "ImportModFailed"), ex.Message));
                _soundManager.PlayAlert();
            }
            finally
            {
                _isDeploymentRunning = false;
                RestoreControlStates(controls, previousStates);
                UpdateMoveButtonState();
                DeployProgressBar.IsIndeterminate = false;
                DeployProgressBar.Value = 100;
            }

            return importedCount;
        }

        private void RefreshConflictsAndOrder()
        {
            for (int i = 0; i < Mods.Count; i++)
            {
                Mods[i].LoadOrder = i + 1;
                Mods[i].HasConflicts = false;
                Mods[i].ConflictDetails.Clear();
            }

            var reports = _conflictScanner.AnalyzeConflicts(Mods);
            GridConflicts.ItemsSource = reports;
            TxtConflictsEmpty.Visibility = reports.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            string lang = NormalizeLangCode(_config.Language);
            string baseText = GetTranslatedText(lang, "TabConflicts");
            TxtTabConflicts.Text = reports.Count > 0 ? $"{baseText} ({reports.Count})" : baseText;

            foreach (var report in reports)
            {
                var affectedMods = Mods.Where(m => m.InternalId == report.OverriddenModId || m.InternalId == report.WinningModId);
                foreach (var mod in affectedMods)
                {
                    mod.HasConflicts = true;
                    mod.ConflictDetails.Add($"[{report.CoreAssetPath}] -> {report.WinningModName}");
                }
            }
        }

        private void BtnClearShaders_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_config.GameRootPath)) return;

            try
            {
                bool cleared = _envManager.ClearShaderCache(_config.GameRootPath, createBackup: true);
                _soundManager.PlayClick();
                string language = NormalizeLangCode(_config.Language);
                UpdateTelemetry(GetTranslatedText(language, cleared ? "ShaderCacheCleared" : "ShaderCacheAlreadyClean"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ModManagerLogger.LogError("clear-shader-cache", ex);
                _soundManager.PlayAlert();
                UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "ShaderCacheError"), ex.Message));
            }
        }

        private async void BtnRestoreVanilla_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_config.GameRootPath) || _isDeploymentRunning) return;

            _isDeploymentRunning = true;
            Control[] deploymentControls = GetDeploymentControls();
            bool[] previousControlStates = SetControlsEnabled(deploymentControls, false);
            try
            {
                await _deployer.RestoreVanillaAsync(_config.GameRootPath);
                _isBatchUpdatingMods = true;
                foreach (ModEntry mod in Mods)
                    mod.IsEnabled = false;
                _isBatchUpdatingMods = false;
                await _repository.SaveModsAsync(Mods);
                RefreshDeployedModStateSnapshot();
                RefreshConflictsAndOrder();
                _modsView.Refresh();
                _soundManager.PlayClick();
                UpdateTelemetry(GetTranslatedText(NormalizeLangCode(_config.Language), "VanillaRestored"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or ArgumentException or NotSupportedException or System.Text.Json.JsonException)
            {
                _isBatchUpdatingMods = false;
                ModManagerLogger.LogError("restore-vanilla-ui", ex);
                _soundManager.PlayAlert();
                UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "VanillaRestoreError"), ex.Message));
            }
            finally
            {
                _isDeploymentRunning = false;
                RestoreControlStates(deploymentControls, previousControlStates);
            }
        }

        private async void BtnApplyAndPlay_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_config.GameRootPath))
            {
                await SelectGameFolderManuallyAsync();
                if (string.IsNullOrEmpty(_config.GameRootPath)) return;
            }

            try
            {
                RefreshConflictsAndOrder();
                await _envManager.BackupActiveSaveProfileAsync();
                if (!await ApplyCurrentModSelectionAsync())
                    return;

                string gameRoot = NormalizeWindowsPath(_config.GameRootPath);
                string exePath = IOPath.Combine(gameRoot, "HorizonZeroDawn.exe");
                string[] activeModsAtLaunch = Mods.Where(mod => mod.IsEnabled)
                    .Select(mod => mod.DisplayName)
                    .ToArray();
                Process launchedProcess = Process.Start(new ProcessStartInfo(exePath) { WorkingDirectory = gameRoot })
                    ?? throw new InvalidOperationException(GetTranslatedText(NormalizeLangCode(_config.Language), "GameProcessStartFailed"));
                launchedProcess.Dispose();
                if (_config.MinimizeOnGameLaunch)
                    WindowState = WindowState.Minimized;
                if (activeModsAtLaunch.Length > 0)
                    _ = MonitorGameStartupAsync(activeModsAtLaunch);
                _soundManager.PlayLaunch();
                UpdateTelemetry(GetTranslatedText(NormalizeLangCode(_config.Language), "GameLaunchStarted"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                ModManagerLogger.LogError("apply-and-launch", ex);
                _soundManager.PlayAlert();
                UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "GameLaunchError"), ex.Message));
            }
        }

        private async Task MonitorGameStartupAsync(IReadOnlyList<string> activeModsAtLaunch)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                Stopwatch processDetectionTimeout = Stopwatch.StartNew();
                DateTime? earliestProcessStartTime = null;

                while (true)
                {
                    DateTime? observedStartTime = GetEarliestGameProcessStartTime(out bool gameIsRunning);
                    if (gameIsRunning)
                    {
                        if (observedStartTime.HasValue &&
                            (!earliestProcessStartTime.HasValue || observedStartTime.Value < earliestProcessStartTime.Value))
                            earliestProcessStartTime = observedStartTime;
                        break;
                    }

                    if (processDetectionTimeout.Elapsed >= TimeSpan.FromSeconds(20))
                        return;

                    await Task.Delay(TimeSpan.FromSeconds(1));
                }

                while (true)
                {
                    DateTime? observedStartTime = GetEarliestGameProcessStartTime(out bool gameIsRunning);
                    if (gameIsRunning)
                    {
                        if (observedStartTime.HasValue &&
                            (!earliestProcessStartTime.HasValue || observedStartTime.Value < earliestProcessStartTime.Value))
                            earliestProcessStartTime = observedStartTime;
                        await Task.Delay(TimeSpan.FromSeconds(1));
                        continue;
                    }

                    DateTime allProcessesExitedAt = DateTime.Now;
                    await Task.Delay(TimeSpan.FromSeconds(3));
                    observedStartTime = GetEarliestGameProcessStartTime(out gameIsRunning);
                    if (gameIsRunning)
                    {
                        if (observedStartTime.HasValue &&
                            (!earliestProcessStartTime.HasValue || observedStartTime.Value < earliestProcessStartTime.Value))
                            earliestProcessStartTime = observedStartTime;
                        continue;
                    }

                    if (earliestProcessStartTime.HasValue &&
                        allProcessesExitedAt - earliestProcessStartTime.Value < TimeSpan.FromSeconds(15) &&
                        activeModsAtLaunch.Count > 0)
                    {
                        string language = NormalizeLangCode(_config.Language);
                        bool wasTopmost = Topmost;
                        if (WindowState == WindowState.Minimized)
                            WindowState = WindowState.Normal;
                        Topmost = true;
                        Activate();
                        Topmost = wasTopmost;
                        _soundManager.PlayAlert();

                        MessageBoxResult disableMods = MessageBox.Show(this,
                            $"{GetTranslatedText(language, "StartupCrashBody")}{Environment.NewLine}{Environment.NewLine}" +
                            $"{GetTranslatedText(language, "ActiveModsAtLaunchLabel")} {string.Join(", ", activeModsAtLaunch)}{Environment.NewLine}{Environment.NewLine}" +
                            GetTranslatedText(language, "StartupCrashPrompt"),
                            GetTranslatedText(language, "StartupCrashTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning);

                        if (disableMods == MessageBoxResult.Yes && await SetAllModsEnabledAsync(false))
                            _soundManager.PlayToggle();
                    }

                    return;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                ModManagerLogger.LogError("startup-crash-guard", ex);
            }
        }

        private static DateTime? GetEarliestGameProcessStartTime(out bool gameIsRunning)
        {
            Process[] gameProcesses = Process.GetProcessesByName("HorizonZeroDawn");
            gameIsRunning = gameProcesses.Length > 0;
            DateTime? earliestStartTime = null;

            foreach (Process process in gameProcesses)
            {
                try
                {
                    DateTime processStartTime = process.StartTime;
                    if (!earliestStartTime.HasValue || processStartTime < earliestStartTime.Value)
                        earliestStartTime = processStartTime;
                }
                catch (InvalidOperationException)
                {
                    // The process may exit while its start time is being read.
                }
                finally
                {
                    process.Dispose();
                }
            }

            return earliestStartTime;
        }

        private async void BtnToggleTheme_Click(object sender, RoutedEventArgs e)
        {
            _soundManager.PlayClick();
            _config.ActiveTheme = _config.ActiveTheme switch
            {
                "TribalMenu" => "Focus",
                "Focus" => "Cauldron",
                _ => "TribalMenu"
            };

            ApplyActiveTheme();
            try
            {
                await _repository.SaveConfigAsync(_config);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ModManagerLogger.LogError("save-theme", ex);
                UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "ThemeSaveError"), ex.Message));
            }
        }

        private void ApplyActiveTheme()
        {
            string themePath = _config.ActiveTheme switch
            {
                "Focus" => "Themes/FocusTheme.xaml",
                "Cauldron" => "Themes/CauldronTheme.xaml",
                _ => "Themes/TribalMenuTheme.xaml"
            };

            Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary
            {
                Source = new Uri(themePath, UriKind.Relative)
            };

            string lang = NormalizeLangCode(_config.Language);
            BtnToggleTheme.Content = _config.ActiveTheme switch
            {
                "Focus" => GetTranslatedText(lang, "ThemeFocus"),
                "Cauldron" => GetTranslatedText(lang, "ThemeCauldron"),
                _ => GetTranslatedText(lang, "ThemeTribal")
            };
        }

        private static HttpClient CreateUpdateHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("HZDModManager/1.0.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }

        private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            _soundManager.PlayClick();
            BtnCheckUpdates.IsEnabled = false;
            try
            {
                using HttpResponseMessage response = await UpdateHttpClient.GetAsync(
                    "https://api.github.com/repos/HitsujiShiroi/HZDModManager/releases/latest");
                string language = NormalizeLangCode(_config.Language);
                string updatesTitle = GetTranslatedText(language, "CheckUpdates");
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    MessageBox.Show(this,
                        GetTranslatedText(language, "AboutNoPublicRelease"),
                        updatesTitle, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                if (!response.IsSuccessStatusCode)
                {
                    MessageBox.Show(this,
                        string.Format(GetTranslatedText(language, "AboutHttpFailure"), (int)response.StatusCode),
                        updatesTitle, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                using JsonDocument release = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                string tagName = release.RootElement.TryGetProperty("tag_name", out JsonElement tagElement)
                    ? tagElement.GetString() ?? string.Empty
                    : string.Empty;
                string releaseUrl = release.RootElement.TryGetProperty("html_url", out JsonElement urlElement)
                    ? urlElement.GetString() ?? string.Empty
                    : string.Empty;
                Version? latestVersion = ParseReleaseVersion(tagName);
                if (latestVersion == null || !Uri.TryCreate(releaseUrl, UriKind.Absolute, out Uri? releaseUri) ||
                    releaseUri.Scheme != Uri.UriSchemeHttps || !releaseUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this,
                        GetTranslatedText(language, "AboutInvalidRelease"),
                        updatesTitle, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                Version? assemblyVersion = typeof(MainWindow).Assembly.GetName().Version;
                var currentVersion = new Version(assemblyVersion?.Major ?? 1, assemblyVersion?.Minor ?? 0,
                    Math.Max(assemblyVersion?.Build ?? 0, 0));
                if (latestVersion > currentVersion)
                {
                    MessageBoxResult openRelease = MessageBox.Show(this,
                        string.Format(GetTranslatedText(language, "AboutVersionAvailable"), tagName),
                        GetTranslatedText(language, "AboutVersionAvailable"), MessageBoxButton.YesNo, MessageBoxImage.Information);
                    if (openRelease == MessageBoxResult.Yes)
                        Process.Start(new ProcessStartInfo(releaseUri.AbsoluteUri) { UseShellExecute = true });
                }
                else
                {
                    MessageBox.Show(this,
                        string.Format(GetTranslatedText(language, "AboutCurrentVersion"), currentVersion),
                        updatesTitle, MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
            {
                ModManagerLogger.LogWarning("check-github-updates", ex.Message);
                string language = NormalizeLangCode(_config.Language);
                MessageBox.Show(this,
                    GetTranslatedText(language, "AboutConnectionError"),
                    GetTranslatedText(language, "CheckUpdates"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            finally
            {
                BtnCheckUpdates.IsEnabled = true;
            }
        }

        private static Version? ParseReleaseVersion(string tagName)
        {
            Match match = Regex.Match(tagName, @"\d+(?:\.\d+){0,3}");
            if (!match.Success)
                return null;

            string[] components = match.Value.Split('.');
            if (!int.TryParse(components[0], out int major)) return null;
            int minor = components.Length > 1 && int.TryParse(components[1], out int parsedMinor) ? parsedMinor : 0;
            int build = components.Length > 2 && int.TryParse(components[2], out int parsedBuild) ? parsedBuild : 0;
            return new Version(major, minor, build);
        }

        private void OpenExternalLink_Click(object sender, RoutedEventArgs e)
        {
            _soundManager.PlayClick();
            if (sender is Button btn && btn.Tag is string url && !string.IsNullOrWhiteSpace(url))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    ModManagerLogger.LogError("open-external-link", ex);
                    UpdateTelemetry(string.Format(GetTranslatedText(NormalizeLangCode(_config.Language), "OpenExternalLinkError"), ex.Message));
                }
            }
        }

        private void UpdateTelemetry(string text) => TxtStatusTelemetry.Text = text;
    }
}