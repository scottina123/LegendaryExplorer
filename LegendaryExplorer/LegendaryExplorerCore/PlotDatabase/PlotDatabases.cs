using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase.Databases;
using LegendaryExplorerCore.PlotDatabase.PlotElements;
using Newtonsoft.Json;

namespace LegendaryExplorerCore.PlotDatabase
{
    /// <summary>
    /// Manages plot element databases for all games. Contains static methods used to lookup plot element info by ID.
    /// </summary>
    public static class PlotDatabases
    {
        /// <summary>Gets the Basegame Plot Database for LE1</summary>
        public static BasegamePlotDatabase Le1PlotDatabase => LazyLe1PlotDatabase.Value;
        private static readonly Lazy<BasegamePlotDatabase> LazyLe1PlotDatabase = new(() => new BasegamePlotDatabase(MEGame.LE1));

        /// <summary>Gets the Basegame Plot Database for LE2</summary>
        public static BasegamePlotDatabase Le2PlotDatabase => LazyLe2PlotDatabase.Value;
        private static readonly Lazy<BasegamePlotDatabase> LazyLe2PlotDatabase = new(() => new BasegamePlotDatabase(MEGame.LE2));

        /// <summary>Gets the Basegame Plot Database for LE3</summary>
        public static BasegamePlotDatabase Le3PlotDatabase => LazyLe3PlotDatabase.Value;
        private static readonly Lazy<BasegamePlotDatabase> LazyLe3PlotDatabase = new(() => new BasegamePlotDatabase(MEGame.LE3));

        /// <summary>Gets the Mod Plot Database container for LE1</summary>
        public static ModPlotContainer Le1ModContainer { get; } = new ModPlotContainer(MEGame.LE1);

        /// <summary>Gets the Mod Plot Database container for LE2</summary>
        public static ModPlotContainer Le2ModContainer { get; } = new ModPlotContainer(MEGame.LE2);

        /// <summary>Gets the Mod Plot Database container for LE3</summary>
        public static ModPlotContainer Le3ModContainer { get; } = new ModPlotContainer(MEGame.LE3);

        private const string UserConditionalLabelsSubfolder = "ConditionalsEditor";
        private const string UserConditionalLabelsFileName = "user_conditional_labels.json";
        private static readonly object UserConditionalLabelsLock = new();
        private static readonly Dictionary<int, Dictionary<int, string>> UserConditionalLabelsByGameNumber = new();
        private static string _userConditionalLabelsAppDataFolder;
        private static bool _userConditionalLabelsLoaded;

        private const string UserTransitionLabelsSubfolder = "PlotEditor";
        private const string UserTransitionLabelsFileName = "user_transition_labels.json";
        private static readonly object UserTransitionLabelsLock = new();
        private static readonly Dictionary<int, Dictionary<int, string>> UserTransitionLabelsByGameNumber = new();
        private static string _userTransitionLabelsAppDataFolder;
        private static bool _userTransitionLabelsLoaded;

        private static readonly UserPlotLabelStore UserBoolLabelsStore = new("PlotDatabase", "user_bool_labels.json", PlotElementType.State);
        private static readonly UserPlotLabelStore UserIntLabelsStore = new("PlotDatabase", "user_int_labels.json", PlotElementType.Integer);
        private static readonly UserPlotLabelStore UserFloatLabelsStore = new("PlotDatabase", "user_float_labels.json", PlotElementType.Float);

        private const string UserPlotFavoritesSubfolder = "PlotDatabase";
        private const string UserPlotFavoritesFileName = "user_plot_favorites.json";
        private static readonly object UserPlotFavoritesLock = new();
        private static readonly Dictionary<int, Dictionary<string, HashSet<int>>> UserPlotFavoritesByGameNumber = new();
        private static string _userPlotFavoritesAppDataFolder;
        private static bool _userPlotFavoritesLoaded;

        private const string UserCustomPlotElementsSubfolder = "PlotDatabase";
        private const string UserCustomPlotElementsFileName = "user_custom_plot_elements.json";
        private static readonly object UserCustomPlotElementsLock = new();
        private static readonly Dictionary<int, Dictionary<string, HashSet<int>>> UserCustomPlotElementsByGameNumber = new();
        private static string _userCustomPlotElementsAppDataFolder;
        private static bool _userCustomPlotElementsLoaded;

        private const string UserPlotCategoriesSubfolder = "PlotDatabase";
        private const string UserPlotCategoriesFileName = "user_plot_categories.json";
        private static readonly object UserPlotCategoriesLock = new();
        private static readonly Dictionary<int, List<UserPlotCategoryData>> UserPlotCategoriesByGameNumber = new();
        private static string _userPlotCategoriesAppDataFolder;
        private static bool _userPlotCategoriesLoaded;

        private sealed class UserPlotCategoryData
        {
            public string Name { get; set; }
            public Dictionary<string, HashSet<int>> Plots { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class SerializedUserPlotCategory
        {
            public string Name { get; set; }
            public Dictionary<string, List<int>> Plots { get; set; } = new();
        }

        private sealed class UserPlotLabelStore
        {
            private readonly string _subfolder;
            private readonly string _fileName;
            private readonly PlotElementType _elementType;
            private readonly object _lock = new();
            private readonly Dictionary<int, Dictionary<int, string>> _labelsByGameNumber = new();
            private string _appDataFolder;
            private bool _loaded;

            public UserPlotLabelStore(string subfolder, string fileName, PlotElementType elementType)
            {
                _subfolder = subfolder;
                _fileName = fileName;
                _elementType = elementType;
            }

            private string GetFilePath(string appDataFolder) =>
                string.IsNullOrWhiteSpace(appDataFolder) ? null : Path.Combine(appDataFolder, _subfolder, _fileName);

            public void Load(string appDataFolder)
            {
                lock (_lock)
                {
                    _appDataFolder = appDataFolder;
                    _loaded = true;
                    _labelsByGameNumber.Clear();

                    string filePath = GetFilePath(appDataFolder);
                    if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                    {
                        return;
                    }

                    try
                    {
                        string json = File.ReadAllText(filePath);
                        var raw = JsonConvert.DeserializeObject<Dictionary<int, Dictionary<int, string>>>(json);
                        if (raw == null)
                        {
                            return;
                        }

                        foreach (var (gameNumber, labels) in raw)
                        {
                            if (gameNumber is < 1 or > 3 || labels == null)
                            {
                                continue;
                            }

                            var clean = new Dictionary<int, string>();
                            foreach (var (id, label) in labels)
                            {
                                string trimmed = label?.Trim();
                                if (!string.IsNullOrEmpty(trimmed))
                                {
                                    clean[id] = trimmed;
                                }
                            }

                            if (clean.Count > 0)
                            {
                                _labelsByGameNumber[gameNumber] = clean;
                            }
                        }
                    }
                    catch
                    {
                        // Ignore malformed or inaccessible user label files.
                    }
                }
            }

            public bool TryGet(int id, MEGame game, out string label)
            {
                int gameNumber = GetConditionalLabelGameNumber(game);
                if (gameNumber == 0)
                {
                    label = null;
                    return false;
                }

                lock (_lock)
                {
                    if (_labelsByGameNumber.TryGetValue(gameNumber, out var labels)
                        && labels.TryGetValue(id, out string found)
                        && !string.IsNullOrWhiteSpace(found))
                    {
                        label = found;
                        return true;
                    }
                }

                label = null;
                return false;
            }

            public IReadOnlyList<int> GetIDs(MEGame game)
            {
                int gameNumber = GetConditionalLabelGameNumber(game);
                if (gameNumber == 0)
                {
                    return Array.Empty<int>();
                }

                lock (_lock)
                {
                    return _labelsByGameNumber.TryGetValue(gameNumber, out var labels)
                        ? labels.Keys.ToList()
                        : Array.Empty<int>();
                }
            }

            public void Set(int id, MEGame game, string label, string appDataFolder = null)
            {
                int gameNumber = GetConditionalLabelGameNumber(game);
                if (gameNumber == 0)
                {
                    return;
                }

                string trimmed = label?.Trim();
                lock (_lock)
                {
                    if (!string.IsNullOrWhiteSpace(appDataFolder))
                    {
                        if (!_loaded || !string.Equals(_appDataFolder, appDataFolder, StringComparison.OrdinalIgnoreCase))
                        {
                            Load(appDataFolder);
                        }
                    }

                    if (string.IsNullOrEmpty(trimmed))
                    {
                        if (_labelsByGameNumber.TryGetValue(gameNumber, out var labels))
                        {
                            labels.Remove(id);
                            if (labels.Count == 0)
                            {
                                _labelsByGameNumber.Remove(gameNumber);
                            }
                        }
                    }
                    else
                    {
                        if (!_labelsByGameNumber.TryGetValue(gameNumber, out var labels))
                        {
                            labels = new Dictionary<int, string>();
                            _labelsByGameNumber[gameNumber] = labels;
                        }
                        labels[id] = trimmed;
                    }

                    string filePath = GetFilePath(_appDataFolder);
                    if (!string.IsNullOrEmpty(filePath))
                    {
                        string dir = Path.GetDirectoryName(filePath);
                        if (!string.IsNullOrEmpty(dir))
                        {
                            Directory.CreateDirectory(dir);
                        }
                        File.WriteAllText(filePath, JsonConvert.SerializeObject(_labelsByGameNumber, Formatting.Indented));
                    }
                }

                UserPlotLabelChanged?.Invoke(game, _elementType, id);
            }

            public void Reset()
            {
                lock (_lock)
                {
                    _labelsByGameNumber.Clear();
                    _appDataFolder = null;
                    _loaded = false;
                }
            }
        }

        /// <summary>
        /// Fired after a user semantic label for a plot element is updated or cleared.
        /// </summary>
        public static event Action<MEGame, PlotElementType, int> UserPlotLabelChanged;

        /// <summary>
        /// Fired after a user favorite flag for a plot element is added or removed.
        /// </summary>
        public static event Action<MEGame, PlotElementType, int, bool> UserPlotFavoriteChanged;

        /// <summary>
        /// Fired after a user-added custom plot element ID is added or removed.
        /// </summary>
        public static event Action<MEGame, PlotElementType, int, bool> UserCustomPlotElementChanged;

        /// <summary>
        /// Fired after custom plot categories or their plot memberships change for a game.
        /// </summary>
        public static event Action<MEGame> UserPlotCategoriesChanged;

        private static int GetConditionalLabelGameNumber(MEGame game)
        {
            if (game.IsGame1()) return 1;
            if (game.IsGame2()) return 2;
            if (game.IsGame3()) return 3;
            return 0;
        }

        private static string GetUserConditionalLabelsFilePath(string appDataFolder)
        {
            if (string.IsNullOrWhiteSpace(appDataFolder))
            {
                return null;
            }

            return Path.Combine(appDataFolder, UserConditionalLabelsSubfolder, UserConditionalLabelsFileName);
        }

        private static string GetUserTransitionLabelsFilePath(string appDataFolder)
        {
            if (string.IsNullOrWhiteSpace(appDataFolder))
            {
                return null;
            }

            return Path.Combine(appDataFolder, UserTransitionLabelsSubfolder, UserTransitionLabelsFileName);
        }

        /// <summary>
        /// Loads user-defined semantic conditional labels from disk.
        /// </summary>
        public static void LoadUserConditionalLabels(string appDataFolder)
        {
            lock (UserConditionalLabelsLock)
            {
                _userConditionalLabelsAppDataFolder = appDataFolder;
                _userConditionalLabelsLoaded = true;
                UserConditionalLabelsByGameNumber.Clear();

                string filePath = GetUserConditionalLabelsFilePath(appDataFolder);
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                {
                    return;
                }

                try
                {
                    string json = File.ReadAllText(filePath);
                    var loaded = JsonConvert.DeserializeObject<Dictionary<int, Dictionary<int, string>>>(json);
                    if (loaded == null)
                    {
                        return;
                    }

                    foreach ((int gameNumber, Dictionary<int, string> labels) in loaded)
                    {
                        if (labels == null)
                        {
                            continue;
                        }

                        var clean = new Dictionary<int, string>();
                        foreach ((int id, string label) in labels)
                        {
                            if (!string.IsNullOrWhiteSpace(label))
                            {
                                clean[id] = label.Trim();
                            }
                        }

                        if (clean.Count > 0)
                        {
                            UserConditionalLabelsByGameNumber[gameNumber] = clean;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Unable to load user conditional labels from {filePath}: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Looks up a user-defined semantic label for a conditional ID.
        /// </summary>
        public static bool TryGetUserConditionalLabel(int id, MEGame game, out string label)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            if (gameNumber == 0)
            {
                label = null;
                return false;
            }

            lock (UserConditionalLabelsLock)
            {
                if (UserConditionalLabelsByGameNumber.TryGetValue(gameNumber, out var labels) &&
                    labels.TryGetValue(id, out string found) &&
                    !string.IsNullOrWhiteSpace(found))
                {
                    label = found;
                    return true;
                }
            }

            label = null;
            return false;
        }

        public static IReadOnlyList<int> GetUserConditionalLabelIDs(MEGame game)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            if (gameNumber == 0)
            {
                return Array.Empty<int>();
            }

            lock (UserConditionalLabelsLock)
            {
                return UserConditionalLabelsByGameNumber.TryGetValue(gameNumber, out var labels)
                    ? labels.Keys.ToList()
                    : Array.Empty<int>();
            }
        }

        /// <summary>
        /// Sets or clears a user-defined semantic label for a conditional ID and persists it to disk.
        /// </summary>
        public static void SetUserConditionalLabel(int id, MEGame game, string label, string appDataFolder = null)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            if (gameNumber == 0)
            {
                return;
            }

            string trimmed = label?.Trim();

            lock (UserConditionalLabelsLock)
            {
                if (!string.IsNullOrWhiteSpace(appDataFolder))
                {
                    if (!_userConditionalLabelsLoaded ||
                        !string.Equals(_userConditionalLabelsAppDataFolder, appDataFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        LoadUserConditionalLabels(appDataFolder);
                    }
                }

                if (string.IsNullOrEmpty(trimmed))
                {
                    if (UserConditionalLabelsByGameNumber.TryGetValue(gameNumber, out var labels))
                    {
                        labels.Remove(id);
                        if (labels.Count == 0)
                        {
                            UserConditionalLabelsByGameNumber.Remove(gameNumber);
                        }
                    }
                }
                else
                {
                    if (!UserConditionalLabelsByGameNumber.TryGetValue(gameNumber, out var labels))
                    {
                        labels = new Dictionary<int, string>();
                        UserConditionalLabelsByGameNumber[gameNumber] = labels;
                    }
                    labels[id] = trimmed;
                }

                SaveUserConditionalLabelsLocked();
            }

            UserPlotLabelChanged?.Invoke(game, PlotElementType.Conditional, id);
        }

        /// <summary>
        /// Clears all in-memory user conditional labels (primarily for tests).
        /// </summary>
        public static void ResetUserConditionalLabels()
        {
            lock (UserConditionalLabelsLock)
            {
                UserConditionalLabelsByGameNumber.Clear();
                _userConditionalLabelsAppDataFolder = null;
                _userConditionalLabelsLoaded = false;
            }
        }

        private static void SaveUserConditionalLabelsLocked()
        {
            string filePath = GetUserConditionalLabelsFilePath(_userConditionalLabelsAppDataFolder);
            if (string.IsNullOrEmpty(filePath))
            {
                return;
            }

            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonConvert.SerializeObject(UserConditionalLabelsByGameNumber, Formatting.Indented);
            File.WriteAllText(filePath, json);
        }

        /// <summary>
        /// Resolves the display name/path for a conditional ID:
        /// checks user-defined semantic names first, then falls back to BioWare and Mod Plot Databases.
        /// </summary>
        public static string FindPlotConditionalPathByID(int id, MEGame game)
        {
            if (TryGetUserConditionalLabel(id, game, out string userLabel))
            {
                return userLabel;
            }

            return FindPlotConditionalByID(id, game)?.Path;
        }

        /// <summary>
        /// Loads user-defined semantic plot transition / state event labels from disk.
        /// </summary>
        public static void LoadUserTransitionLabels(string appDataFolder)
        {
            lock (UserTransitionLabelsLock)
            {
                _userTransitionLabelsAppDataFolder = appDataFolder;
                _userTransitionLabelsLoaded = true;
                UserTransitionLabelsByGameNumber.Clear();

                string filePath = GetUserTransitionLabelsFilePath(appDataFolder);
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                {
                    return;
                }

                try
                {
                    string json = File.ReadAllText(filePath);
                    var loaded = JsonConvert.DeserializeObject<Dictionary<int, Dictionary<int, string>>>(json);
                    if (loaded == null)
                    {
                        return;
                    }

                    foreach ((int gameNumber, Dictionary<int, string> labels) in loaded)
                    {
                        if (labels == null)
                        {
                            continue;
                        }

                        var clean = new Dictionary<int, string>();
                        foreach ((int id, string label) in labels)
                        {
                            if (!string.IsNullOrWhiteSpace(label))
                            {
                                clean[id] = label.Trim();
                            }
                        }

                        if (clean.Count > 0)
                        {
                            UserTransitionLabelsByGameNumber[gameNumber] = clean;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Unable to load user transition labels from {filePath}: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Looks up a user-defined semantic label for a plot transition / state event ID.
        /// </summary>
        public static bool TryGetUserTransitionLabel(int id, MEGame game, out string label)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            if (gameNumber == 0)
            {
                label = null;
                return false;
            }

            lock (UserTransitionLabelsLock)
            {
                if (UserTransitionLabelsByGameNumber.TryGetValue(gameNumber, out var labels) &&
                    labels.TryGetValue(id, out string found) &&
                    !string.IsNullOrWhiteSpace(found))
                {
                    label = found;
                    return true;
                }
            }

            label = null;
            return false;
        }

        public static IReadOnlyList<int> GetUserTransitionLabelIDs(MEGame game)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            if (gameNumber == 0)
            {
                return Array.Empty<int>();
            }

            lock (UserTransitionLabelsLock)
            {
                return UserTransitionLabelsByGameNumber.TryGetValue(gameNumber, out var labels)
                    ? labels.Keys.ToList()
                    : Array.Empty<int>();
            }
        }

        /// <summary>
        /// Sets or clears a user-defined semantic label for a plot transition / state event ID and persists it to disk.
        /// </summary>
        public static void SetUserTransitionLabel(int id, MEGame game, string label, string appDataFolder = null)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            if (gameNumber == 0)
            {
                return;
            }

            string trimmed = label?.Trim();

            lock (UserTransitionLabelsLock)
            {
                if (!string.IsNullOrWhiteSpace(appDataFolder))
                {
                    if (!_userTransitionLabelsLoaded ||
                        !string.Equals(_userTransitionLabelsAppDataFolder, appDataFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        LoadUserTransitionLabels(appDataFolder);
                    }
                }

                if (string.IsNullOrEmpty(trimmed))
                {
                    if (UserTransitionLabelsByGameNumber.TryGetValue(gameNumber, out var labels))
                    {
                        labels.Remove(id);
                        if (labels.Count == 0)
                        {
                            UserTransitionLabelsByGameNumber.Remove(gameNumber);
                        }
                    }
                }
                else
                {
                    if (!UserTransitionLabelsByGameNumber.TryGetValue(gameNumber, out var labels))
                    {
                        labels = new Dictionary<int, string>();
                        UserTransitionLabelsByGameNumber[gameNumber] = labels;
                    }
                    labels[id] = trimmed;
                }

                SaveUserTransitionLabelsLocked();
            }

            UserPlotLabelChanged?.Invoke(game, PlotElementType.Transition, id);
        }

        /// <summary>
        /// Clears all in-memory user transition labels (primarily for tests).
        /// </summary>
        public static void ResetUserTransitionLabels()
        {
            lock (UserTransitionLabelsLock)
            {
                UserTransitionLabelsByGameNumber.Clear();
                _userTransitionLabelsAppDataFolder = null;
                _userTransitionLabelsLoaded = false;
            }
        }

        private static void SaveUserTransitionLabelsLocked()
        {
            string filePath = GetUserTransitionLabelsFilePath(_userTransitionLabelsAppDataFolder);
            if (string.IsNullOrEmpty(filePath))
            {
                return;
            }

            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonConvert.SerializeObject(UserTransitionLabelsByGameNumber, Formatting.Indented);
            File.WriteAllText(filePath, json);
        }

        /// <summary>
        /// Resolves the display name/path for a plot transition / state event ID:
        /// checks user-defined semantic names first, then falls back to BioWare and Mod Plot Databases.
        /// </summary>
        public static string FindPlotTransitionPathByID(int id, MEGame game)
        {
            if (TryGetUserTransitionLabel(id, game, out string userLabel))
            {
                return userLabel;
            }

            return FindPlotTransitionByID(id, game)?.Path;
        }

        public static void LoadUserBoolLabels(string appDataFolder) => UserBoolLabelsStore.Load(appDataFolder);
        public static bool TryGetUserBoolLabel(int id, MEGame game, out string label) => UserBoolLabelsStore.TryGet(id, game, out label);
        public static IReadOnlyList<int> GetUserBoolLabelIDs(MEGame game) => UserBoolLabelsStore.GetIDs(game);
        public static void SetUserBoolLabel(int id, MEGame game, string label, string appDataFolder = null) => UserBoolLabelsStore.Set(id, game, label, appDataFolder);
        public static void ResetUserBoolLabels() => UserBoolLabelsStore.Reset();

        public static string FindPlotBoolPathByID(int id, MEGame game)
        {
            if (TryGetUserBoolLabel(id, game, out string userLabel))
            {
                return userLabel;
            }

            return FindPlotBoolByID(id, game)?.Path;
        }

        public static void LoadUserIntLabels(string appDataFolder) => UserIntLabelsStore.Load(appDataFolder);
        public static bool TryGetUserIntLabel(int id, MEGame game, out string label) => UserIntLabelsStore.TryGet(id, game, out label);
        public static IReadOnlyList<int> GetUserIntLabelIDs(MEGame game) => UserIntLabelsStore.GetIDs(game);
        public static void SetUserIntLabel(int id, MEGame game, string label, string appDataFolder = null) => UserIntLabelsStore.Set(id, game, label, appDataFolder);
        public static void ResetUserIntLabels() => UserIntLabelsStore.Reset();

        public static string FindPlotIntPathByID(int id, MEGame game)
        {
            if (TryGetUserIntLabel(id, game, out string userLabel))
            {
                return userLabel;
            }

            return FindPlotIntByID(id, game)?.Path;
        }

        public static void LoadUserFloatLabels(string appDataFolder) => UserFloatLabelsStore.Load(appDataFolder);
        public static bool TryGetUserFloatLabel(int id, MEGame game, out string label) => UserFloatLabelsStore.TryGet(id, game, out label);
        public static IReadOnlyList<int> GetUserFloatLabelIDs(MEGame game) => UserFloatLabelsStore.GetIDs(game);
        public static void SetUserFloatLabel(int id, MEGame game, string label, string appDataFolder = null) => UserFloatLabelsStore.Set(id, game, label, appDataFolder);
        public static void ResetUserFloatLabels() => UserFloatLabelsStore.Reset();

        public static string FindPlotFloatPathByID(int id, MEGame game)
        {
            if (TryGetUserFloatLabel(id, game, out string userLabel))
            {
                return userLabel;
            }

            return FindPlotFloatByID(id, game)?.Path;
        }

        public static void LoadAllUserPlotLabels(string appDataFolder)
        {
            LoadUserConditionalLabels(appDataFolder);
            LoadUserTransitionLabels(appDataFolder);
            LoadUserBoolLabels(appDataFolder);
            LoadUserIntLabels(appDataFolder);
            LoadUserFloatLabels(appDataFolder);
            LoadUserPlotFavorites(appDataFolder);
            LoadUserCustomPlotElements(appDataFolder);
            LoadUserPlotCategories(appDataFolder);
        }

        public static void ResetAllUserPlotLabels()
        {
            ResetUserConditionalLabels();
            ResetUserTransitionLabels();
            ResetUserBoolLabels();
            ResetUserIntLabels();
            ResetUserFloatLabels();
            ResetUserPlotFavorites();
            ResetUserCustomPlotElements();
            ResetUserPlotCategories();
        }

        private static string GetCanonicalFavoriteTypeKey(PlotElementType type, out PlotElementType canonicalType)
        {
            switch (type)
            {
                case PlotElementType.Flag:
                case PlotElementType.State:
                case PlotElementType.SubState:
                    canonicalType = PlotElementType.State;
                    return "Bool";
                case PlotElementType.Integer:
                    canonicalType = PlotElementType.Integer;
                    return "Int";
                case PlotElementType.Float:
                    canonicalType = PlotElementType.Float;
                    return "Float";
                case PlotElementType.Conditional:
                    canonicalType = PlotElementType.Conditional;
                    return "Conditional";
                case PlotElementType.Transition:
                case PlotElementType.Consequence:
                    canonicalType = PlotElementType.Transition;
                    return "Transition";
                default:
                    canonicalType = PlotElementType.None;
                    return null;
            }
        }

        private static string GetUserPlotFavoritesFilePath(string appDataFolder) =>
            string.IsNullOrWhiteSpace(appDataFolder)
                ? null
                : Path.Combine(appDataFolder, UserPlotFavoritesSubfolder, UserPlotFavoritesFileName);

        /// <summary>
        /// Loads user-favorited plot element IDs from disk.
        /// </summary>
        public static void LoadUserPlotFavorites(string appDataFolder)
        {
            lock (UserPlotFavoritesLock)
            {
                _userPlotFavoritesAppDataFolder = appDataFolder;
                _userPlotFavoritesLoaded = true;
                UserPlotFavoritesByGameNumber.Clear();

                string filePath = GetUserPlotFavoritesFilePath(appDataFolder);
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                {
                    return;
                }

                try
                {
                    string json = File.ReadAllText(filePath);
                    var raw = JsonConvert.DeserializeObject<Dictionary<int, Dictionary<string, List<int>>>>(json);
                    if (raw == null)
                    {
                        return;
                    }

                    foreach (var (gameNumber, types) in raw)
                    {
                        if (gameNumber is < 1 or > 3 || types == null)
                        {
                            continue;
                        }

                        var cleanTypes = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
                        foreach (var (typeKey, ids) in types)
                        {
                            if (string.IsNullOrWhiteSpace(typeKey) || ids == null)
                            {
                                continue;
                            }

                            var cleanIds = new HashSet<int>();
                            foreach (int id in ids)
                            {
                                if (id >= 0)
                                {
                                    cleanIds.Add(id);
                                }
                            }

                            if (cleanIds.Count > 0)
                            {
                                cleanTypes[typeKey.Trim()] = cleanIds;
                            }
                        }

                        if (cleanTypes.Count > 0)
                        {
                            UserPlotFavoritesByGameNumber[gameNumber] = cleanTypes;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Unable to load user plot favorites from {filePath}: {ex.Message}");
                }
            }
        }

        public static bool IsPlotFavorite(int id, PlotElementType type, MEGame game)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string typeKey = GetCanonicalFavoriteTypeKey(type, out _);
            if (gameNumber == 0 || typeKey == null || id < 0)
            {
                return false;
            }

            lock (UserPlotFavoritesLock)
            {
                return UserPlotFavoritesByGameNumber.TryGetValue(gameNumber, out var byType)
                    && byType.TryGetValue(typeKey, out var ids)
                    && ids.Contains(id);
            }
        }

        public static IReadOnlyList<int> GetFavoritePlotIDs(PlotElementType type, MEGame game)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string typeKey = GetCanonicalFavoriteTypeKey(type, out _);
            if (gameNumber == 0 || typeKey == null)
            {
                return Array.Empty<int>();
            }

            lock (UserPlotFavoritesLock)
            {
                if (UserPlotFavoritesByGameNumber.TryGetValue(gameNumber, out var byType)
                    && byType.TryGetValue(typeKey, out var ids)
                    && ids.Count > 0)
                {
                    return ids.OrderBy(i => i).ToList();
                }

                return Array.Empty<int>();
            }
        }

        public static void SetPlotFavorite(int id, PlotElementType type, MEGame game, bool isFavorite, string appDataFolder = null)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string typeKey = GetCanonicalFavoriteTypeKey(type, out PlotElementType canonicalType);
            if (gameNumber == 0 || typeKey == null || id < 0)
            {
                return;
            }

            bool changed = false;
            lock (UserPlotFavoritesLock)
            {
                if (!string.IsNullOrWhiteSpace(appDataFolder))
                {
                    if (!_userPlotFavoritesLoaded
                        || !string.Equals(_userPlotFavoritesAppDataFolder, appDataFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        LoadUserPlotFavorites(appDataFolder);
                    }
                }

                if (isFavorite)
                {
                    if (!UserPlotFavoritesByGameNumber.TryGetValue(gameNumber, out var byType))
                    {
                        byType = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
                        UserPlotFavoritesByGameNumber[gameNumber] = byType;
                    }

                    if (!byType.TryGetValue(typeKey, out var ids))
                    {
                        ids = new HashSet<int>();
                        byType[typeKey] = ids;
                    }

                    changed = ids.Add(id);
                }
                else
                {
                    if (UserPlotFavoritesByGameNumber.TryGetValue(gameNumber, out var byType)
                        && byType.TryGetValue(typeKey, out var ids)
                        && ids.Remove(id))
                    {
                        changed = true;
                        if (ids.Count == 0)
                        {
                            byType.Remove(typeKey);
                        }
                        if (byType.Count == 0)
                        {
                            UserPlotFavoritesByGameNumber.Remove(gameNumber);
                        }
                    }
                }

                if (changed)
                {
                    SaveUserPlotFavoritesLocked();
                }
            }

            if (changed)
            {
                UserPlotFavoriteChanged?.Invoke(game, canonicalType, id, isFavorite);
            }
        }

        public static int SetPlotFavorites(IEnumerable<int> ids, PlotElementType type, MEGame game, bool isFavorite, string appDataFolder = null)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string typeKey = GetCanonicalFavoriteTypeKey(type, out PlotElementType canonicalType);
            if (gameNumber == 0 || typeKey == null || ids == null)
            {
                return 0;
            }

            var changedIds = new List<int>();
            lock (UserPlotFavoritesLock)
            {
                if (!string.IsNullOrWhiteSpace(appDataFolder))
                {
                    if (!_userPlotFavoritesLoaded
                        || !string.Equals(_userPlotFavoritesAppDataFolder, appDataFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        LoadUserPlotFavorites(appDataFolder);
                    }
                }

                if (isFavorite)
                {
                    if (!UserPlotFavoritesByGameNumber.TryGetValue(gameNumber, out var byType))
                    {
                        byType = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
                        UserPlotFavoritesByGameNumber[gameNumber] = byType;
                    }

                    if (!byType.TryGetValue(typeKey, out var set))
                    {
                        set = new HashSet<int>();
                        byType[typeKey] = set;
                    }

                    foreach (int id in ids)
                    {
                        if (id >= 0 && set.Add(id))
                        {
                            changedIds.Add(id);
                        }
                    }
                }
                else
                {
                    if (UserPlotFavoritesByGameNumber.TryGetValue(gameNumber, out var byType)
                        && byType.TryGetValue(typeKey, out var set))
                    {
                        foreach (int id in ids)
                        {
                            if (id >= 0 && set.Remove(id))
                            {
                                changedIds.Add(id);
                            }
                        }

                        if (set.Count == 0)
                        {
                            byType.Remove(typeKey);
                        }
                        if (byType.Count == 0)
                        {
                            UserPlotFavoritesByGameNumber.Remove(gameNumber);
                        }
                    }
                }

                if (changedIds.Count > 0)
                {
                    SaveUserPlotFavoritesLocked();
                }
            }

            if (changedIds.Count > 0)
            {
                // Notify once using the first changed ID so listeners sync cleanly without per-item churn.
                UserPlotFavoriteChanged?.Invoke(game, canonicalType, changedIds[0], isFavorite);
            }

            return changedIds.Count;
        }

        public static bool TogglePlotFavorite(int id, PlotElementType type, MEGame game, string appDataFolder = null)
        {
            bool nextState = !IsPlotFavorite(id, type, game);
            SetPlotFavorite(id, type, game, nextState, appDataFolder);
            return nextState;
        }

        public static void ResetUserPlotFavorites()
        {
            lock (UserPlotFavoritesLock)
            {
                UserPlotFavoritesByGameNumber.Clear();
                _userPlotFavoritesAppDataFolder = null;
                _userPlotFavoritesLoaded = false;
            }
        }

        private static void SaveUserPlotFavoritesLocked()
        {
            string filePath = GetUserPlotFavoritesFilePath(_userPlotFavoritesAppDataFolder);
            if (string.IsNullOrEmpty(filePath))
            {
                return;
            }

            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var ordered = new Dictionary<int, Dictionary<string, List<int>>>();
            foreach (var (gameNumber, byType) in UserPlotFavoritesByGameNumber.OrderBy(kv => kv.Key))
            {
                var orderedTypes = new Dictionary<string, List<int>>();
                foreach (var (typeKey, ids) in byType.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                {
                    orderedTypes[typeKey] = ids.OrderBy(i => i).ToList();
                }
                ordered[gameNumber] = orderedTypes;
            }

            string json = JsonConvert.SerializeObject(ordered, Formatting.Indented);
            File.WriteAllText(filePath, json);
        }

        private static string GetUserCustomPlotElementsFilePath(string appDataFolder) =>
            string.IsNullOrWhiteSpace(appDataFolder)
                ? null
                : Path.Combine(appDataFolder, UserCustomPlotElementsSubfolder, UserCustomPlotElementsFileName);

        /// <summary>
        /// Loads user-added custom plot element IDs from disk.
        /// </summary>
        public static void LoadUserCustomPlotElements(string appDataFolder)
        {
            lock (UserCustomPlotElementsLock)
            {
                _userCustomPlotElementsAppDataFolder = appDataFolder;
                _userCustomPlotElementsLoaded = true;
                UserCustomPlotElementsByGameNumber.Clear();

                string filePath = GetUserCustomPlotElementsFilePath(appDataFolder);
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                {
                    return;
                }

                try
                {
                    string json = File.ReadAllText(filePath);
                    var raw = JsonConvert.DeserializeObject<Dictionary<int, Dictionary<string, List<int>>>>(json);
                    if (raw == null)
                    {
                        return;
                    }

                    foreach (var (gameNumber, types) in raw)
                    {
                        if (gameNumber is < 1 or > 3 || types == null)
                        {
                            continue;
                        }

                        var cleanTypes = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
                        foreach (var (typeKey, ids) in types)
                        {
                            if (string.IsNullOrWhiteSpace(typeKey) || ids == null)
                            {
                                continue;
                            }

                            var cleanIds = new HashSet<int>();
                            foreach (int id in ids)
                            {
                                if (id >= 0)
                                {
                                    cleanIds.Add(id);
                                }
                            }

                            if (cleanIds.Count > 0)
                            {
                                cleanTypes[typeKey.Trim()] = cleanIds;
                            }
                        }

                        if (cleanTypes.Count > 0)
                        {
                            UserCustomPlotElementsByGameNumber[gameNumber] = cleanTypes;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Unable to load user custom plot elements from {filePath}: {ex.Message}");
                }
            }
        }

        public static bool IsUserCustomPlotElement(int id, PlotElementType type, MEGame game)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string typeKey = GetCanonicalFavoriteTypeKey(type, out _);
            if (gameNumber == 0 || typeKey == null || id < 0)
            {
                return false;
            }

            lock (UserCustomPlotElementsLock)
            {
                return UserCustomPlotElementsByGameNumber.TryGetValue(gameNumber, out var byType)
                    && byType.TryGetValue(typeKey, out var ids)
                    && ids.Contains(id);
            }
        }

        public static IReadOnlyList<int> GetUserCustomPlotElementIDs(PlotElementType type, MEGame game)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string typeKey = GetCanonicalFavoriteTypeKey(type, out _);
            if (gameNumber == 0 || typeKey == null)
            {
                return Array.Empty<int>();
            }

            lock (UserCustomPlotElementsLock)
            {
                if (UserCustomPlotElementsByGameNumber.TryGetValue(gameNumber, out var byType)
                    && byType.TryGetValue(typeKey, out var ids)
                    && ids.Count > 0)
                {
                    return ids.OrderBy(i => i).ToList();
                }

                return Array.Empty<int>();
            }
        }

        public static bool AddUserCustomPlotElement(int id, PlotElementType type, MEGame game, string appDataFolder = null)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string typeKey = GetCanonicalFavoriteTypeKey(type, out PlotElementType canonicalType);
            if (gameNumber == 0 || typeKey == null || id < 0)
            {
                return false;
            }

            bool added;
            lock (UserCustomPlotElementsLock)
            {
                if (!string.IsNullOrWhiteSpace(appDataFolder))
                {
                    if (!_userCustomPlotElementsLoaded
                        || !string.Equals(_userCustomPlotElementsAppDataFolder, appDataFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        LoadUserCustomPlotElements(appDataFolder);
                    }
                }

                if (!UserCustomPlotElementsByGameNumber.TryGetValue(gameNumber, out var byType))
                {
                    byType = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
                    UserCustomPlotElementsByGameNumber[gameNumber] = byType;
                }

                if (!byType.TryGetValue(typeKey, out var ids))
                {
                    ids = new HashSet<int>();
                    byType[typeKey] = ids;
                }

                added = ids.Add(id);
                if (added)
                {
                    SaveUserCustomPlotElementsLocked();
                }
            }

            if (added)
            {
                UserCustomPlotElementChanged?.Invoke(game, canonicalType, id, true);
            }

            return added;
        }

        public static int AddUserCustomPlotElements(IEnumerable<int> ids, PlotElementType type, MEGame game, string appDataFolder = null)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string typeKey = GetCanonicalFavoriteTypeKey(type, out PlotElementType canonicalType);
            if (gameNumber == 0 || typeKey == null || ids == null)
            {
                return 0;
            }

            var addedIds = new List<int>();
            lock (UserCustomPlotElementsLock)
            {
                if (!string.IsNullOrWhiteSpace(appDataFolder))
                {
                    if (!_userCustomPlotElementsLoaded
                        || !string.Equals(_userCustomPlotElementsAppDataFolder, appDataFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        LoadUserCustomPlotElements(appDataFolder);
                    }
                }

                if (!UserCustomPlotElementsByGameNumber.TryGetValue(gameNumber, out var byType))
                {
                    byType = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
                    UserCustomPlotElementsByGameNumber[gameNumber] = byType;
                }

                if (!byType.TryGetValue(typeKey, out var set))
                {
                    set = new HashSet<int>();
                    byType[typeKey] = set;
                }

                foreach (int id in ids)
                {
                    if (id >= 0 && set.Add(id))
                    {
                        addedIds.Add(id);
                    }
                }

                if (addedIds.Count > 0)
                {
                    SaveUserCustomPlotElementsLocked();
                }
            }

            if (addedIds.Count > 0)
            {
                UserCustomPlotElementChanged?.Invoke(game, canonicalType, addedIds[0], true);
            }

            return addedIds.Count;
        }

        public static bool RemoveUserCustomPlotElement(int id, PlotElementType type, MEGame game, string appDataFolder = null)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string typeKey = GetCanonicalFavoriteTypeKey(type, out PlotElementType canonicalType);
            if (gameNumber == 0 || typeKey == null || id < 0)
            {
                return false;
            }

            bool removed = false;
            lock (UserCustomPlotElementsLock)
            {
                if (!string.IsNullOrWhiteSpace(appDataFolder))
                {
                    if (!_userCustomPlotElementsLoaded
                        || !string.Equals(_userCustomPlotElementsAppDataFolder, appDataFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        LoadUserCustomPlotElements(appDataFolder);
                    }
                }

                if (UserCustomPlotElementsByGameNumber.TryGetValue(gameNumber, out var byType)
                    && byType.TryGetValue(typeKey, out var ids)
                    && ids.Remove(id))
                {
                    removed = true;
                    if (ids.Count == 0)
                    {
                        byType.Remove(typeKey);
                    }
                    if (byType.Count == 0)
                    {
                        UserCustomPlotElementsByGameNumber.Remove(gameNumber);
                    }

                    SaveUserCustomPlotElementsLocked();
                }
            }

            if (removed)
            {
                UserCustomPlotElementChanged?.Invoke(game, canonicalType, id, false);
            }

            return removed;
        }

        public static void ResetUserCustomPlotElements()
        {
            lock (UserCustomPlotElementsLock)
            {
                UserCustomPlotElementsByGameNumber.Clear();
                _userCustomPlotElementsAppDataFolder = null;
                _userCustomPlotElementsLoaded = false;
            }
        }

        private static void SaveUserCustomPlotElementsLocked()
        {
            string filePath = GetUserCustomPlotElementsFilePath(_userCustomPlotElementsAppDataFolder);
            if (string.IsNullOrEmpty(filePath))
            {
                return;
            }

            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var ordered = new Dictionary<int, Dictionary<string, List<int>>>();
            foreach (var (gameNumber, byType) in UserCustomPlotElementsByGameNumber.OrderBy(kv => kv.Key))
            {
                var orderedTypes = new Dictionary<string, List<int>>();
                foreach (var (typeKey, ids) in byType.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                {
                    orderedTypes[typeKey] = ids.OrderBy(i => i).ToList();
                }
                ordered[gameNumber] = orderedTypes;
            }

            string json = JsonConvert.SerializeObject(ordered, Formatting.Indented);
            File.WriteAllText(filePath, json);
        }

        private static string GetUserPlotCategoriesFilePath(string appDataFolder) =>
            string.IsNullOrWhiteSpace(appDataFolder)
                ? null
                : Path.Combine(appDataFolder, UserPlotCategoriesSubfolder, UserPlotCategoriesFileName);

        private static bool IsReservedCategoryName(string name) =>
            string.IsNullOrWhiteSpace(name)
            || string.Equals(name, "Favorites", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "★ Favorites", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Loads user-defined plot categories from disk.
        /// </summary>
        public static void LoadUserPlotCategories(string appDataFolder)
        {
            lock (UserPlotCategoriesLock)
            {
                _userPlotCategoriesAppDataFolder = appDataFolder;
                _userPlotCategoriesLoaded = true;
                UserPlotCategoriesByGameNumber.Clear();

                string filePath = GetUserPlotCategoriesFilePath(appDataFolder);
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                {
                    return;
                }

                try
                {
                    string json = File.ReadAllText(filePath);
                    var raw = JsonConvert.DeserializeObject<Dictionary<int, List<SerializedUserPlotCategory>>>(json);
                    if (raw == null)
                    {
                        return;
                    }

                    foreach (var (gameNumber, categories) in raw)
                    {
                        if (gameNumber is < 1 or > 3 || categories == null)
                        {
                            continue;
                        }

                        var cleanList = new List<UserPlotCategoryData>();
                        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (SerializedUserPlotCategory rawCat in categories)
                        {
                            string trimmedName = rawCat?.Name?.Trim();
                            if (IsReservedCategoryName(trimmedName) || !seenNames.Add(trimmedName))
                            {
                                continue;
                            }

                            var plots = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
                            if (rawCat.Plots != null)
                            {
                                foreach (var (typeKey, ids) in rawCat.Plots)
                                {
                                    if (string.IsNullOrWhiteSpace(typeKey) || ids == null)
                                    {
                                        continue;
                                    }

                                    var cleanIds = new HashSet<int>();
                                    foreach (int id in ids)
                                    {
                                        if (id >= 0)
                                        {
                                            cleanIds.Add(id);
                                        }
                                    }

                                    if (cleanIds.Count > 0)
                                    {
                                        plots[typeKey.Trim()] = cleanIds;
                                    }
                                }
                            }

                            cleanList.Add(new UserPlotCategoryData { Name = trimmedName, Plots = plots });
                        }

                        if (cleanList.Count > 0)
                        {
                            UserPlotCategoriesByGameNumber[gameNumber] = cleanList;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Unable to load user plot categories from {filePath}: {ex.Message}");
                }
            }
        }

        public static IReadOnlyList<string> GetPlotCategoryNames(MEGame game)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            if (gameNumber == 0)
            {
                return Array.Empty<string>();
            }

            lock (UserPlotCategoriesLock)
            {
                if (UserPlotCategoriesByGameNumber.TryGetValue(gameNumber, out var list) && list.Count > 0)
                {
                    return list.Select(c => c.Name).ToList();
                }

                return Array.Empty<string>();
            }
        }

        public static bool CreatePlotCategory(string categoryName, MEGame game, string appDataFolder = null)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string trimmed = categoryName?.Trim();
            if (gameNumber == 0 || IsReservedCategoryName(trimmed))
            {
                return false;
            }

            lock (UserPlotCategoriesLock)
            {
                EnsurePlotCategoriesLoadedLocked(appDataFolder);
                if (!UserPlotCategoriesByGameNumber.TryGetValue(gameNumber, out var list))
                {
                    list = new List<UserPlotCategoryData>();
                    UserPlotCategoriesByGameNumber[gameNumber] = list;
                }

                if (list.Any(c => string.Equals(c.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }

                list.Add(new UserPlotCategoryData { Name = trimmed });
                SaveUserPlotCategoriesLocked();
            }

            UserPlotCategoriesChanged?.Invoke(game);
            return true;
        }

        public static bool RenamePlotCategory(string oldName, string newName, MEGame game, string appDataFolder = null)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string trimmedOld = oldName?.Trim();
            string trimmedNew = newName?.Trim();
            if (gameNumber == 0 || string.IsNullOrEmpty(trimmedOld) || IsReservedCategoryName(trimmedNew))
            {
                return false;
            }

            lock (UserPlotCategoriesLock)
            {
                EnsurePlotCategoriesLoadedLocked(appDataFolder);
                if (!UserPlotCategoriesByGameNumber.TryGetValue(gameNumber, out var list))
                {
                    return false;
                }

                UserPlotCategoryData existing = list.FirstOrDefault(c => string.Equals(c.Name, trimmedOld, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    return false;
                }

                if (!string.Equals(existing.Name, trimmedNew, StringComparison.OrdinalIgnoreCase)
                    && list.Any(c => string.Equals(c.Name, trimmedNew, StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }

                if (string.Equals(existing.Name, trimmedNew, StringComparison.Ordinal))
                {
                    return false;
                }

                existing.Name = trimmedNew;
                SaveUserPlotCategoriesLocked();
            }

            UserPlotCategoriesChanged?.Invoke(game);
            return true;
        }

        public static bool DeletePlotCategory(string categoryName, MEGame game, string appDataFolder = null)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string trimmed = categoryName?.Trim();
            if (gameNumber == 0 || string.IsNullOrEmpty(trimmed))
            {
                return false;
            }

            bool removed = false;
            lock (UserPlotCategoriesLock)
            {
                EnsurePlotCategoriesLoadedLocked(appDataFolder);
                if (UserPlotCategoriesByGameNumber.TryGetValue(gameNumber, out var list))
                {
                    int idx = list.FindIndex(c => string.Equals(c.Name, trimmed, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0)
                    {
                        list.RemoveAt(idx);
                        removed = true;
                        if (list.Count == 0)
                        {
                            UserPlotCategoriesByGameNumber.Remove(gameNumber);
                        }
                        SaveUserPlotCategoriesLocked();
                    }
                }
            }

            if (removed)
            {
                UserPlotCategoriesChanged?.Invoke(game);
            }

            return removed;
        }

        public static bool IsPlotInCategory(string categoryName, int id, PlotElementType type, MEGame game)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string typeKey = GetCanonicalFavoriteTypeKey(type, out _);
            string trimmed = categoryName?.Trim();
            if (gameNumber == 0 || typeKey == null || id < 0 || string.IsNullOrEmpty(trimmed))
            {
                return false;
            }

            lock (UserPlotCategoriesLock)
            {
                if (!UserPlotCategoriesByGameNumber.TryGetValue(gameNumber, out var list))
                {
                    return false;
                }

                UserPlotCategoryData cat = list.FirstOrDefault(c => string.Equals(c.Name, trimmed, StringComparison.OrdinalIgnoreCase));
                return cat != null
                    && cat.Plots.TryGetValue(typeKey, out var ids)
                    && ids.Contains(id);
            }
        }

        public static IReadOnlyList<int> GetPlotCategoryIDs(string categoryName, PlotElementType type, MEGame game)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string typeKey = GetCanonicalFavoriteTypeKey(type, out _);
            string trimmed = categoryName?.Trim();
            if (gameNumber == 0 || typeKey == null || string.IsNullOrEmpty(trimmed))
            {
                return Array.Empty<int>();
            }

            lock (UserPlotCategoriesLock)
            {
                if (!UserPlotCategoriesByGameNumber.TryGetValue(gameNumber, out var list))
                {
                    return Array.Empty<int>();
                }

                UserPlotCategoryData cat = list.FirstOrDefault(c => string.Equals(c.Name, trimmed, StringComparison.OrdinalIgnoreCase));
                if (cat != null && cat.Plots.TryGetValue(typeKey, out var ids) && ids.Count > 0)
                {
                    return ids.OrderBy(i => i).ToList();
                }

                return Array.Empty<int>();
            }
        }

        public static IReadOnlyList<int> GetAllCategorizedPlotIDs(PlotElementType type, MEGame game)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string typeKey = GetCanonicalFavoriteTypeKey(type, out _);
            if (gameNumber == 0 || typeKey == null)
            {
                return Array.Empty<int>();
            }

            lock (UserPlotCategoriesLock)
            {
                if (!UserPlotCategoriesByGameNumber.TryGetValue(gameNumber, out var list) || list.Count == 0)
                {
                    return Array.Empty<int>();
                }

                var combined = new HashSet<int>();
                foreach (UserPlotCategoryData cat in list)
                {
                    if (cat.Plots.TryGetValue(typeKey, out var ids))
                    {
                        combined.UnionWith(ids);
                    }
                }

                return combined.Count > 0 ? combined.OrderBy(i => i).ToList() : Array.Empty<int>();
            }
        }

        public static IReadOnlyList<string> GetCategoriesForPlot(int id, PlotElementType type, MEGame game)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string typeKey = GetCanonicalFavoriteTypeKey(type, out _);
            if (gameNumber == 0 || typeKey == null || id < 0)
            {
                return Array.Empty<string>();
            }

            lock (UserPlotCategoriesLock)
            {
                if (!UserPlotCategoriesByGameNumber.TryGetValue(gameNumber, out var list) || list.Count == 0)
                {
                    return Array.Empty<string>();
                }

                var matches = new List<string>();
                foreach (UserPlotCategoryData cat in list)
                {
                    if (cat.Plots.TryGetValue(typeKey, out var ids) && ids.Contains(id))
                    {
                        matches.Add(cat.Name);
                    }
                }

                return matches;
            }
        }

        public static bool SetPlotInCategory(string categoryName, int id, PlotElementType type, MEGame game, bool included, string appDataFolder = null)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string typeKey = GetCanonicalFavoriteTypeKey(type, out _);
            string trimmed = categoryName?.Trim();
            if (gameNumber == 0 || typeKey == null || id < 0 || IsReservedCategoryName(trimmed))
            {
                return false;
            }

            bool changed = false;
            lock (UserPlotCategoriesLock)
            {
                EnsurePlotCategoriesLoadedLocked(appDataFolder);
                if (!UserPlotCategoriesByGameNumber.TryGetValue(gameNumber, out var list))
                {
                    if (!included)
                    {
                        return false;
                    }
                    list = new List<UserPlotCategoryData>();
                    UserPlotCategoriesByGameNumber[gameNumber] = list;
                }

                UserPlotCategoryData cat = list.FirstOrDefault(c => string.Equals(c.Name, trimmed, StringComparison.OrdinalIgnoreCase));
                if (cat == null)
                {
                    if (!included)
                    {
                        return false;
                    }
                    cat = new UserPlotCategoryData { Name = trimmed };
                    list.Add(cat);
                }

                if (included)
                {
                    if (!cat.Plots.TryGetValue(typeKey, out var ids))
                    {
                        ids = new HashSet<int>();
                        cat.Plots[typeKey] = ids;
                    }
                    changed = ids.Add(id);
                }
                else
                {
                    if (cat.Plots.TryGetValue(typeKey, out var ids) && ids.Remove(id))
                    {
                        changed = true;
                        if (ids.Count == 0)
                        {
                            cat.Plots.Remove(typeKey);
                        }
                    }
                }

                if (changed)
                {
                    SaveUserPlotCategoriesLocked();
                }
            }

            if (changed)
            {
                UserPlotCategoriesChanged?.Invoke(game);
            }

            return changed;
        }

        public static int SetPlotsInCategory(string categoryName, IEnumerable<int> ids, PlotElementType type, MEGame game, bool included, string appDataFolder = null)
        {
            int gameNumber = GetConditionalLabelGameNumber(game);
            string typeKey = GetCanonicalFavoriteTypeKey(type, out _);
            string trimmed = categoryName?.Trim();
            if (gameNumber == 0 || typeKey == null || ids == null || IsReservedCategoryName(trimmed))
            {
                return 0;
            }

            int changedCount = 0;
            lock (UserPlotCategoriesLock)
            {
                EnsurePlotCategoriesLoadedLocked(appDataFolder);
                if (!UserPlotCategoriesByGameNumber.TryGetValue(gameNumber, out var list))
                {
                    if (!included)
                    {
                        return 0;
                    }
                    list = new List<UserPlotCategoryData>();
                    UserPlotCategoriesByGameNumber[gameNumber] = list;
                }

                UserPlotCategoryData cat = list.FirstOrDefault(c => string.Equals(c.Name, trimmed, StringComparison.OrdinalIgnoreCase));
                if (cat == null)
                {
                    if (!included)
                    {
                        return 0;
                    }
                    cat = new UserPlotCategoryData { Name = trimmed };
                    list.Add(cat);
                }

                if (included)
                {
                    if (!cat.Plots.TryGetValue(typeKey, out var set))
                    {
                        set = new HashSet<int>();
                        cat.Plots[typeKey] = set;
                    }

                    foreach (int id in ids)
                    {
                        if (id >= 0 && set.Add(id))
                        {
                            changedCount++;
                        }
                    }
                }
                else
                {
                    if (cat.Plots.TryGetValue(typeKey, out var set))
                    {
                        foreach (int id in ids)
                        {
                            if (id >= 0 && set.Remove(id))
                            {
                                changedCount++;
                            }
                        }

                        if (set.Count == 0)
                        {
                            cat.Plots.Remove(typeKey);
                        }
                    }
                }

                if (changedCount > 0)
                {
                    SaveUserPlotCategoriesLocked();
                }
            }

            if (changedCount > 0)
            {
                UserPlotCategoriesChanged?.Invoke(game);
            }

            return changedCount;
        }

        public static bool TogglePlotInCategory(string categoryName, int id, PlotElementType type, MEGame game, string appDataFolder = null)
        {
            bool nextState = !IsPlotInCategory(categoryName, id, type, game);
            SetPlotInCategory(categoryName, id, type, game, nextState, appDataFolder);
            return nextState;
        }

        public static void ResetUserPlotCategories()
        {
            lock (UserPlotCategoriesLock)
            {
                UserPlotCategoriesByGameNumber.Clear();
                _userPlotCategoriesAppDataFolder = null;
                _userPlotCategoriesLoaded = false;
            }
        }

        private static void EnsurePlotCategoriesLoadedLocked(string appDataFolder)
        {
            if (!string.IsNullOrWhiteSpace(appDataFolder)
                && (!_userPlotCategoriesLoaded
                    || !string.Equals(_userPlotCategoriesAppDataFolder, appDataFolder, StringComparison.OrdinalIgnoreCase)))
            {
                LoadUserPlotCategories(appDataFolder);
            }
        }

        private static void SaveUserPlotCategoriesLocked()
        {
            string filePath = GetUserPlotCategoriesFilePath(_userPlotCategoriesAppDataFolder);
            if (string.IsNullOrEmpty(filePath))
            {
                return;
            }

            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var ordered = new Dictionary<int, List<SerializedUserPlotCategory>>();
            foreach (var (gameNumber, list) in UserPlotCategoriesByGameNumber.OrderBy(kv => kv.Key))
            {
                var serializedList = new List<SerializedUserPlotCategory>(list.Count);
                foreach (UserPlotCategoryData cat in list)
                {
                    var orderedPlots = new Dictionary<string, List<int>>();
                    foreach (var (typeKey, ids) in cat.Plots.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                    {
                        if (ids.Count > 0)
                        {
                            orderedPlots[typeKey] = ids.OrderBy(i => i).ToList();
                        }
                    }
                    serializedList.Add(new SerializedUserPlotCategory
                    {
                        Name = cat.Name,
                        Plots = orderedPlots
                    });
                }
                ordered[gameNumber] = serializedList;
            }

            string json = JsonConvert.SerializeObject(ordered, Formatting.Indented);
            File.WriteAllText(filePath, json);
        }

        public static bool TryGetUserPlotLabel(int id, PlotElementType type, MEGame game, out string label)
        {
            switch (type)
            {
                case PlotElementType.Flag:
                case PlotElementType.State:
                case PlotElementType.SubState:
                    return TryGetUserBoolLabel(id, game, out label);
                case PlotElementType.Integer:
                    return TryGetUserIntLabel(id, game, out label);
                case PlotElementType.Float:
                    return TryGetUserFloatLabel(id, game, out label);
                case PlotElementType.Conditional:
                    return TryGetUserConditionalLabel(id, game, out label);
                case PlotElementType.Transition:
                case PlotElementType.Consequence:
                    return TryGetUserTransitionLabel(id, game, out label);
                default:
                    label = null;
                    return false;
            }
        }

        public static void SetUserPlotLabel(int id, PlotElementType type, MEGame game, string label, string appDataFolder = null)
        {
            switch (type)
            {
                case PlotElementType.Flag:
                case PlotElementType.State:
                case PlotElementType.SubState:
                    SetUserBoolLabel(id, game, label, appDataFolder);
                    break;
                case PlotElementType.Integer:
                    SetUserIntLabel(id, game, label, appDataFolder);
                    break;
                case PlotElementType.Float:
                    SetUserFloatLabel(id, game, label, appDataFolder);
                    break;
                case PlotElementType.Conditional:
                    SetUserConditionalLabel(id, game, label, appDataFolder);
                    break;
                case PlotElementType.Transition:
                case PlotElementType.Consequence:
                    SetUserTransitionLabel(id, game, label, appDataFolder);
                    break;
            }
        }

        /// <summary>
        /// Gets the <see cref="BasegamePlotDatabase"/> associated with the input game
        /// </summary>
        /// <param name="game">Game</param>
        /// <returns>Basegame plot database for game</returns>
        /// <exception cref="ArgumentException">Game has no plot database</exception>
        public static BasegamePlotDatabase GetBasegamePlotDatabaseForGame(MEGame game)
        {
            if (game.IsGame1()) return Le1PlotDatabase;
            else if (game.IsGame2()) return Le2PlotDatabase;
            else if (game.IsGame3()) return Le3PlotDatabase;
            throw new ArgumentException($"Game {game} has basegame plot database", nameof(game));
        }

        /// <summary>
        /// Gets the <see cref="ModPlotContainer"/> associated with the input game
        /// </summary>
        /// <param name="game">Game</param>
        /// <returns>Mod plot container for game</returns>
        /// <exception cref="ArgumentException">Game has no mod plot container</exception>
        public static ModPlotContainer GetModPlotContainerForGame(MEGame game)
        {
            return game switch
            {
                MEGame.LE1 => Le1ModContainer,
                MEGame.LE2 => Le2ModContainer,
                MEGame.LE3 => Le3ModContainer,
                _ => throw new ArgumentException($"Game {game} has no mod plot database", nameof(game))
            };
        }

        /// <summary>
        /// Whether the given game has a mod plot database container. LMP does not use plot databases.
        /// </summary>
        /// <param name="game">Game</param>
        /// <returns>True if the game has a mod plot container, false otherwise</returns>
        public static bool HasModPlotDatabase(MEGame game) => game is MEGame.LE1 or MEGame.LE2 or MEGame.LE3;

        /// <summary>
        /// Finds a boolean plot element in any loaded database that matches the given ID
        /// </summary>
        /// <param name="id">Plot bool id</param>
        /// <param name="game">Game to search in</param>
        /// <returns>PlotBool that matches ID, <c>null</c> if not found</returns>
        public static PlotBool FindPlotBoolByID(int id, MEGame game)
        {
            var db = GetBasegamePlotDatabaseForGame(game);
            if (db.Bools.ContainsKey(id))
            {
                return db.Bools[id];
            }

            if (HasModPlotDatabase(game))
            {
                foreach (var mdb in GetModPlotContainerForGame(game).Mods)
                {
                    if (mdb.Bools.ContainsKey(id))
                    {
                        return mdb.Bools[id];
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// Finds an integer plot element in any loaded database that matches the given ID
        /// </summary>
        /// <param name="id">Plot int id</param>
        /// <param name="game">Game to search in</param>
        /// <returns>PlotElement that matches ID, <c>null</c> if not found</returns>
        public static PlotElement FindPlotIntByID(int id, MEGame game)
        {
            var db = GetBasegamePlotDatabaseForGame(game);
            if (db.Ints.ContainsKey(id))
            {
                return db.Ints[id];
            }

            if (HasModPlotDatabase(game))
            {
                foreach (var mdb in GetModPlotContainerForGame(game).Mods)
                {
                    if (mdb.Ints.ContainsKey(id))
                    {
                        return mdb.Ints[id];
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// Finds a float plot element in any loaded database that matches the given ID
        /// </summary>
        /// <param name="id">Plot float id</param>
        /// <param name="game">Game to search in</param>
        /// <returns>PlotElement that matches ID, <c>null</c> if not found</returns>
        public static PlotElement FindPlotFloatByID(int id, MEGame game)
        {
            var db = GetBasegamePlotDatabaseForGame(game);
            if (db.Floats.ContainsKey(id))
            {
                return db.Floats[id];
            }

            if (HasModPlotDatabase(game))
            {
                foreach (var mdb in GetModPlotContainerForGame(game).Mods)
                {
                    if (mdb.Floats.ContainsKey(id))
                    {
                        return mdb.Floats[id];
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// Finds a conditional plot element in any loaded database that matches the given ID
        /// </summary>
        /// <param name="id">Plot conditional id</param>
        /// <param name="game">Game to search in</param>
        /// <returns>PlotConditional that matches ID, <c>null</c> if not found</returns>
        public static PlotConditional FindPlotConditionalByID(int id, MEGame game)
        {
            var db = GetBasegamePlotDatabaseForGame(game);
            if (db.Conditionals.ContainsKey(id))
            {
                return db.Conditionals[id];
            }

            if (HasModPlotDatabase(game))
            {
                foreach (var mdb in GetModPlotContainerForGame(game).Mods)
                {
                    if (mdb.Conditionals.ContainsKey(id))
                    {
                        return mdb.Conditionals[id];
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// Finds a transition plot element in any loaded database that matches the given ID
        /// </summary>
        /// <param name="id">Plot transition id</param>
        /// <param name="game">Game to search in</param>
        /// <returns>PlotTransition that matches ID, <c>null</c> if not found</returns>
        public static PlotTransition FindPlotTransitionByID(int id, MEGame game)
        {
            var db = GetBasegamePlotDatabaseForGame(game);
            if (db.Transitions.ContainsKey(id))
            {
                return db.Transitions[id];
            }

            if (HasModPlotDatabase(game))
            {
                foreach (var mdb in GetModPlotContainerForGame(game).Mods)
                {
                    if (mdb.Transitions.ContainsKey(id))
                    {
                        return mdb.Transitions[id];
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// Finds the first plot element of the given type with the given plot id in any loaded database
        /// </summary>
        /// <remarks>This does not search for Organizational plot elements (non-game states)</remarks>
        /// <param name="id">PlotID of desired element</param>
        /// <param name="type">Type of element</param>
        /// <param name="game">Game to search in</param>
        /// <returns>PlotElement that matches ID and type, <c>null</c> if not found</returns>
        public static PlotElement FindPlotElementFromID(int id, PlotElementType type, MEGame game)
        {
            switch (type)
            {
                case PlotElementType.Flag:
                case PlotElementType.State:
                case PlotElementType.SubState:
                    return FindPlotBoolByID(id, game);
                case PlotElementType.Integer:
                    return FindPlotIntByID(id, game);
                case PlotElementType.Float:
                    return FindPlotFloatByID(id, game);
                case PlotElementType.Conditional:
                    return FindPlotConditionalByID(id, game);
                case PlotElementType.Transition:
                case PlotElementType.Consequence:
                    return FindPlotTransitionByID(id, game);
                default:
                    return null;
            }
        }

        /// <summary>
        /// Finds the path of the first plot element of the given type with the given plot id in any loaded database
        /// </summary>
        /// <remarks>This does not search for Organizational plot elements (non-game states)</remarks>
        /// <param name="id">PlotID of desired element</param>
        /// <param name="type">Type of element</param>
        /// <param name="game">Game to search in</param>
        /// <returns>Path of plot element matching ID and type, empty string if not found</returns>
        public static string FindPlotPathFromID(int id, PlotElementType type, MEGame game)
        {
            return type switch
            {
                PlotElementType.Flag or PlotElementType.State or PlotElementType.SubState => FindPlotBoolPathByID(id, game) ?? "",
                PlotElementType.Integer => FindPlotIntPathByID(id, game) ?? "",
                PlotElementType.Float => FindPlotFloatPathByID(id, game) ?? "",
                PlotElementType.Conditional => FindPlotConditionalPathByID(id, game) ?? "",
                PlotElementType.Transition or PlotElementType.Consequence => FindPlotTransitionPathByID(id, game) ?? "",
                _ => FindPlotElementFromID(id, type, game)?.Path ?? ""
            };
        }

        /// <summary>
        /// Returns the <see cref="PlotDatabasebase"/> that contains a given PlotElement
        /// </summary>
        /// <param name="el">Element to locate database for</param>
        /// <param name="game">Game to search in</param>
        /// <returns>Database containing the given plot element. Defaults to basegame database</returns>
        public static PlotDatabaseBase GetDatabaseContainingElement(PlotElement el, MEGame game)
        {
            PlotElement e = el;
            while (e != null && e.Parent != null)
            {
                if (e is PlotModElement pme)
                {
                    return GetModPlotContainerForGame(game).Mods.FirstOrDefault(m => m.ModRoot == pme);
                }
                e = e.Parent;
            }
            return GetBasegamePlotDatabaseForGame(game);
        }

        /// <summary>
        /// Gets or creates a plot element that is the parent of all PlotElements for a single game, basegame and mod-added
        /// </summary>
        /// <remarks>This element is used as the root for the plot TreeView in the PlotDatabase tool</remarks>
        /// <param name="game">Game to get root element for</param>
        /// <param name="appdataFolder">Application AppData folder to load mod databases from</param>
        /// <returns>Root plot element</returns>
        public static PlotElement BridgeBasegameAndModDatabases(MEGame game, string appdataFolder)
        {
            var mpc = GetModPlotContainerForGame(game);
            if(mpc.Mods.IsEmpty()) mpc.LoadModsFromDisk(appdataFolder);

            var roots = new List<PlotElement> { GetBasegamePlotDatabaseForGame(game).Root, mpc.GameHeader };

            // Do we already have a bridge?
            if (roots.Count > 0 && roots.TrueForAll(r => r.Parent != null && r.Parent == roots[0].Parent))
            {
                return roots[0].Parent;
            }
            else
            {
                var gameRootPlot = GetNewRootPlotElement(game, roots, true);
                return gameRootPlot;
            }
        }

        /// <summary>
        /// Creates a new "root" plot element to contain all basegame and mod elements for a single game
        /// </summary>
        /// <param name="game">Game to create root element for</param>
        /// <param name="children">List of children for the new root element</param>
        /// <param name="assignParents">If <c>true</c>, all children will have their parents assigned to new root</param>
        /// <returns>New root element</returns>
        /// <exception cref="ArgumentException">Game is not LegendaryEdition</exception>
        public static PlotElement GetNewRootPlotElement(MEGame game, List<PlotElement> children, bool assignParents = false)
        {
            var gameNumber = game switch
            {
                MEGame.LE3 => 3,
                MEGame.LE2 => 2,
                MEGame.LE1 => 1,
                _ => throw new ArgumentException("Cannot create root plot element for non-LE game", nameof(game))
            };
            var plotParent = new PlotElement(0, 0, $"Legendary Edition - Mass Effect {gameNumber} Plots",
                PlotElementType.None, null, children);

            if (assignParents)
            {
                foreach (var el in children) el.AssignParent(plotParent);
            }

            return plotParent;
        }
    }
}
