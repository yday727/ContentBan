using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;
using MegaCrit.Sts2.Core.Models;

namespace ContentBan.Core;

/// <summary>禁用名单的运行时状态、本地持久化与变更通知。</summary>
public static class BanState
{
    private const int FileVersion = 1;

    public const int MinEnabledCharacters = 4;

    private static bool _characterFloorPending;
    private static bool _ancientFloorPending;
    private static bool _mirrored;
    private static Dictionary<BanCategory, IReadOnlyList<string>>? _localSnapshot;
    private static bool _localFilterCards = true;

    private static readonly Dictionary<BanCategory, HashSet<string>> Bans = new();

    private static readonly HashSet<CardPoolModel> BannedCharacterCardPools = new();
    private static readonly HashSet<RelicPoolModel> BannedCharacterRelicPools = new();
    private static readonly HashSet<PotionPoolModel> BannedCharacterPotionPools = new();

    private static int _revision;
    private static int _poolsRevision = -1;

    static BanState()
    {
        foreach (var category in Enum.GetValues<BanCategory>())
        {
            Bans[category] = new HashSet<string>(StringComparer.Ordinal);
        }
    }

    public static int Revision => _revision;

    public static event Action? Changed;

    public static bool FilterCharacterCards { get; private set; } = true;

    public static void SetFilterCharacterCards(bool value)
    {
        if (FilterCharacterCards == value)
        {
            return;
        }

        FilterCharacterCards = value;
        Invalidate();
    }

    public static int Count(BanCategory category) => Bans[category].Count;

    public static bool HasAnyBans
    {
        get
        {
            foreach (var set in Bans.Values)
            {
                if (set.Count > 0)
                {
                    return true;
                }
            }

            return false;
        }
    }

    public static IReadOnlyCollection<string> GetBanned(BanCategory category) => Bans[category];

    public static bool IsBanned(BanCategory category, string? entry)
        => !string.IsNullOrEmpty(entry) && Bans[category].Contains(entry!);

    public static bool IsBannedCharacter(CharacterModel? character)
        => character != null && IsBanned(BanCategory.Character, character.Id.Entry);

    public static bool IsBannedAncient(AncientEventModel? ancient)
        => ancient != null && IsBanned(BanCategory.Ancient, ancient.Id.Entry);

    public static bool AnyAncientBanActive
    {
        get
        {
            if (RunScope.IsDailyRun || !RunScope.IsAuthorityReady)
            {
                return false;
            }

            TryEnforceAncientFloor();
            return Bans[BanCategory.Ancient].Count > 0;
        }
    }

    public static bool AnyCardFilterActive
    {
        get
        {
            if (RunScope.IsDailyRun || !RunScope.IsAuthorityReady)
            {
                return false;
            }

            EnsureCharacterPools();
            return Bans[BanCategory.Card].Count > 0
                   || (FilterCharacterCards && BannedCharacterCardPools.Count > 0);
        }
    }

    public static bool AnyRelicFilterActive
    {
        get
        {
            if (RunScope.IsDailyRun || !RunScope.IsAuthorityReady)
            {
                return false;
            }

            EnsureCharacterPools();
            return Bans[BanCategory.Relic].Count > 0
                   || (FilterCharacterCards && BannedCharacterRelicPools.Count > 0);
        }
    }

    public static bool AnyPotionFilterActive
    {
        get
        {
            if (RunScope.IsDailyRun || !RunScope.IsAuthorityReady)
            {
                return false;
            }

            EnsureCharacterPools();
            return Bans[BanCategory.Potion].Count > 0
                   || (FilterCharacterCards && BannedCharacterPotionPools.Count > 0);
        }
    }

    public static bool AnyRoomFilterActive
        => !RunScope.IsDailyRun && RunScope.IsAuthorityReady && (Bans[BanCategory.Event].Count > 0
           || Bans[BanCategory.Encounter].Count > 0
           || Bans[BanCategory.Monster].Count > 0);

    public static bool SetBanned(BanCategory category, string entry, bool banned)
    {
        if (string.IsNullOrWhiteSpace(entry))
        {
            return false;
        }

        var changed = banned ? Bans[category].Add(entry) : Bans[category].Remove(entry);
        if (!changed)
        {
            return false;
        }

        Invalidate();
        return true;
    }

    public static bool Toggle(BanCategory category, string entry)
        => SetBanned(category, entry, !IsBanned(category, entry));

    public static bool IsMirrored => _mirrored;

    public static void ApplyRemote(IDictionary<BanCategory, IReadOnlyList<string>> snapshot, bool filterCharacterCards)
    {
        if (!_mirrored)
        {
            CaptureLocal();
            _mirrored = true;
        }

        FilterCharacterCards = filterCharacterCards;
        FillFrom(snapshot);

        _revision++;
        _poolsRevision = -1;
        Changed?.Invoke();
    }

    public static bool RestoreLocal()
    {
        if (!_mirrored)
        {
            return false;
        }

        _mirrored = false;

        if (_localSnapshot != null)
        {
            FillFrom(_localSnapshot);
        }

        FilterCharacterCards = _localFilterCards;
        Invalidate();
        return true;
    }

    private static void FillFrom(IDictionary<BanCategory, IReadOnlyList<string>> snapshot)
    {
        foreach (var category in Enum.GetValues<BanCategory>())
        {
            var target = Bans[category];
            target.Clear();
            if (snapshot.TryGetValue(category, out var entries) && entries != null)
            {
                foreach (var entry in entries)
                {
                    if (!string.IsNullOrWhiteSpace(entry))
                    {
                        target.Add(entry);
                    }
                }
            }
        }
    }

    private static void CaptureLocal()
    {
        _localSnapshot = Snapshot();
        _localFilterCards = FilterCharacterCards;
    }

    public static Dictionary<BanCategory, IReadOnlyList<string>> Snapshot()
    {
        var result = new Dictionary<BanCategory, IReadOnlyList<string>>();
        foreach (var pair in Bans)
        {
            result[pair.Key] = pair.Value.ToArray();
        }

        return result;
    }

    private static void Invalidate()
    {
        if (!_mirrored)
        {
            CaptureLocal();
        }

        _revision++;
        _poolsRevision = -1;
        Changed?.Invoke();
    }

    /// <summary>读档后保证至少保留 MinEnabledCharacters 名可用角色。</summary>
    public static bool TryEnforceCharacterFloor()
    {
        if (!_characterFloorPending || _mirrored)
        {
            return false;
        }

        List<CharacterModel> playable;
        try
        {
            playable = BanFilter.GetPlayableCharacters();
        }
        catch
        {
            return false;
        }

        if (playable.Count == 0)
        {
            return false;
        }

        _characterFloorPending = false;

        if (playable.Count <= MinEnabledCharacters)
        {
            return false;
        }

        var banned = Bans[BanCategory.Character];
        if (banned.Count == 0)
        {
            return false;
        }

        var enabled = playable.Count(c => !banned.Contains(c.Id.Entry));
        if (enabled >= MinEnabledCharacters)
        {
            return false;
        }

        var restored = new List<string>();
        foreach (var character in playable
                     .Where(c => banned.Contains(c.Id.Entry))
                     .OrderBy(static c => c.Id.Entry, StringComparer.Ordinal))
        {
            if (enabled >= MinEnabledCharacters)
            {
                break;
            }

            if (banned.Remove(character.Id.Entry))
            {
                restored.Add(character.Id.Entry);
                enabled++;
            }
        }

        if (restored.Count == 0)
        {
            return false;
        }

        Invalidate();
        Entry.Logger.Warn(
            $"[BanState] Restored {string.Join(", ", restored)} to keep at least {MinEnabledCharacters} characters enabled.");
        Save();
        return true;
    }

    /// <summary>读档后保证每一幕至少留一名可用专属先古。</summary>
    public static bool TryEnforceAncientFloor()
    {
        if (!_ancientFloorPending || _mirrored)
        {
            return false;
        }

        var groups = AncientCatalog.GetActFloorGroups();
        if (groups.Count == 0)
        {
            return false;
        }

        _ancientFloorPending = false;

        var banned = Bans[BanCategory.Ancient];
        if (banned.Count == 0)
        {
            return false;
        }

        var restored = new List<string>();
        foreach (var group in groups)
        {
            if (group.ExclusiveEntries.Any(entry => !banned.Contains(entry)))
            {
                continue;
            }

            var pick = group.ExclusiveEntries[0];
            if (banned.Remove(pick))
            {
                restored.Add($"{pick} ({group.ActEntry})");
            }
        }

        if (restored.Count == 0)
        {
            return false;
        }

        Invalidate();
        Entry.Logger.Warn($"[BanState] Restored {string.Join(", ", restored)} to keep every act's ancient floor.");
        Save();
        return true;
    }

    public static void EnsureCharacterPools()
    {
        TryEnforceCharacterFloor();

        if (_poolsRevision == _revision)
        {
            return;
        }

        var bannedCharacters = Bans[BanCategory.Character];
        if (bannedCharacters.Count == 0)
        {
            BannedCharacterCardPools.Clear();
            BannedCharacterRelicPools.Clear();
            BannedCharacterPotionPools.Clear();
            _poolsRevision = _revision;
            return;
        }

        try
        {
            var characters = ModelDb.AllCharacters.ToList();
            if (characters.Count == 0)
            {
                return;
            }

            BannedCharacterCardPools.Clear();
            BannedCharacterRelicPools.Clear();
            BannedCharacterPotionPools.Clear();

            foreach (var character in characters)
            {
                if (character == null || !bannedCharacters.Contains(character.Id.Entry))
                {
                    continue;
                }

                TryAddPool(BannedCharacterCardPools, character.CardPool);
                TryAddPool(BannedCharacterRelicPools, character.RelicPool);
                TryAddPool(BannedCharacterPotionPools, character.PotionPool);
            }

            _poolsRevision = _revision;
        }
        catch
        {
            // ModelDb 尚未就绪，下次重试。
        }
    }

    private static void TryAddPool<T>(HashSet<T> target, T? pool) where T : class
    {
        if (pool != null)
        {
            target.Add(pool);
        }
    }

    public static bool IsBannedCardPool(CardPoolModel? pool)
    {
        if (pool == null || !FilterCharacterCards)
        {
            return false;
        }

        EnsureCharacterPools();
        return BannedCharacterCardPools.Contains(pool);
    }

    public static bool IsBannedRelicPool(RelicPoolModel? pool)
    {
        if (pool == null || !FilterCharacterCards)
        {
            return false;
        }

        EnsureCharacterPools();
        return BannedCharacterRelicPools.Contains(pool);
    }

    public static bool IsBannedPotionPool(PotionPoolModel? pool)
    {
        if (pool == null || !FilterCharacterCards)
        {
            return false;
        }

        EnsureCharacterPools();
        return BannedCharacterPotionPools.Contains(pool);
    }

    public static string LegacyFilePath
    {
        get
        {
            var userDir = ProjectSettings.GlobalizePath("user://");
            return Path.Combine(userDir, "mods", Entry.ModId, ModStorageBridge.DataName);
        }
    }

    public static void Load()
    {
        try
        {
            var text = ReadStoredText();
            if (text == null)
            {
                return;
            }

            var dto = JsonSerializer.Deserialize<BanFileDto>(text);
            if (dto == null)
            {
                return;
            }

            foreach (var category in Enum.GetValues<BanCategory>())
            {
                Bans[category].Clear();
                foreach (var entry in dto.Get(category))
                {
                    if (!string.IsNullOrWhiteSpace(entry))
                    {
                        Bans[category].Add(entry);
                    }
                }
            }

            FilterCharacterCards = dto.filterCharacterCards ?? true;

            _mirrored = false;
            CaptureLocal();

            _revision++;
            _poolsRevision = -1;

            _characterFloorPending = true;
            TryEnforceCharacterFloor();

            _ancientFloorPending = true;
            TryEnforceAncientFloor();
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanState] Failed to read ban list: {ex}");
        }
    }

    private static string? ReadStoredText()
    {
        if (!ModStorageBridge.IsOfficial)
        {
            var legacy = LegacyFilePath;
            return File.Exists(legacy) ? File.ReadAllText(legacy) : null;
        }

        var official = ModStorageBridge.ReadText();
        if (official == null)
        {
            return MigrateLegacyFile();
        }

        TryDeleteLegacyFile(LegacyFilePath);
        return official;
    }

    private static string? MigrateLegacyFile()
    {
        try
        {
            var legacy = LegacyFilePath;
            if (!File.Exists(legacy))
            {
                RemoveLegacyFolderIfEmpty(Path.GetDirectoryName(legacy));
                return null;
            }

            var text = File.ReadAllText(legacy);
            if (ModStorageBridge.WriteText(text))
            {
                TryDeleteLegacyFile(legacy);
            }
            else
            {
                Entry.Logger.Warn("[BanState] Legacy migration failed; loading the legacy file this time.");
            }

            return text;
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanState] Legacy migration failed: {ex}");
            return null;
        }
    }

    private static void TryDeleteLegacyFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                RemoveLegacyFolderIfEmpty(Path.GetDirectoryName(path));
                return;
            }

            var official = ModStorageBridge.ReadText();
            if (official == null || !LooksLikeBanFile(official))
            {
                Entry.Logger.Warn($"[BanState] Legacy save kept: the official copy is missing or unreadable. ({path})");
                return;
            }

            File.Delete(path);
            RemoveLegacyFolderIfEmpty(Path.GetDirectoryName(path));
        }
        catch (Exception ex)
        {
            Entry.Logger.Warn($"[BanState] Could not delete the legacy save file {path}: {ex.Message}");
        }
    }

    private static void RemoveLegacyFolderIfEmpty(string? folder)
    {
        if (string.IsNullOrEmpty(folder)
            || !Directory.Exists(folder)
            || !string.Equals(Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), Entry.ModId, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            if (Directory.EnumerateFileSystemEntries(folder).Any())
            {
                return;
            }

            Directory.Delete(folder);
        }
        catch (Exception ex)
        {
            Entry.Logger.Warn($"[BanState] Could not remove the legacy save folder {folder}: {ex.Message}");
        }
    }

    private static bool LooksLikeBanFile(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            return JsonSerializer.Deserialize<BanFileDto>(text) != null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static void Save()
    {
        if (_mirrored)
        {
            return;
        }

        try
        {
            var dto = new BanFileDto { version = FileVersion, filterCharacterCards = FilterCharacterCards };
            foreach (var pair in Bans)
            {
                dto.Set(pair.Key, pair.Value.OrderBy(static s => s, StringComparer.Ordinal).ToList());
            }

            var json = JsonSerializer.Serialize(dto, BanFileDto.JsonOptions);

            if (ModStorageBridge.IsOfficial)
            {
                if (!ModStorageBridge.WriteText(json))
                {
                    Entry.Logger.Error("[BanState] Failed to save ban list: official ModStorage rejected the write.");
                }

                return;
            }

            var path = LegacyFilePath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(path, json);
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanState] Failed to save ban list: {ex}");
        }
    }

    private sealed class BanFileDto
    {
        public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        [JsonPropertyName("version")]
        public int version { get; set; } = FileVersion;

        [JsonPropertyName("filterCharacterCards")]
        public bool? filterCharacterCards { get; set; }

        [JsonPropertyName("characters")]
        public List<string>? characters { get; set; }

        [JsonPropertyName("cards")]
        public List<string>? cards { get; set; }

        [JsonPropertyName("relics")]
        public List<string>? relics { get; set; }

        [JsonPropertyName("potions")]
        public List<string>? potions { get; set; }

        [JsonPropertyName("events")]
        public List<string>? events { get; set; }

        [JsonPropertyName("encounters")]
        public List<string>? encounters { get; set; }

        [JsonPropertyName("monsters")]
        public List<string>? monsters { get; set; }

        [JsonPropertyName("ancients")]
        public List<string>? ancients { get; set; }

        public IEnumerable<string> Get(BanCategory category) => category switch
        {
            BanCategory.Character => characters ?? [],
            BanCategory.Card => cards ?? [],
            BanCategory.Relic => relics ?? [],
            BanCategory.Potion => potions ?? [],
            BanCategory.Event => events ?? [],
            BanCategory.Encounter => encounters ?? [],
            BanCategory.Monster => monsters ?? [],
            BanCategory.Ancient => ancients ?? [],
            _ => [],
        };

        public void Set(BanCategory category, List<string> values)
        {
            switch (category)
            {
                case BanCategory.Character:
                    characters = values;
                    break;
                case BanCategory.Card:
                    cards = values;
                    break;
                case BanCategory.Relic:
                    relics = values;
                    break;
                case BanCategory.Potion:
                    potions = values;
                    break;
                case BanCategory.Event:
                    events = values;
                    break;
                case BanCategory.Encounter:
                    encounters = values;
                    break;
                case BanCategory.Monster:
                    monsters = values;
                    break;
                case BanCategory.Ancient:
                    ancients = values;
                    break;
            }
        }
    }
}
