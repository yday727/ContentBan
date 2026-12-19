using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;
using MegaCrit.Sts2.Core.Models;

namespace ContentBan.Core;

/// <summary>
/// 禁用名单的运行时状态 + 本地持久化 + 变更通知。
///
/// 设计边界：
/// - 这里只保存 "类别 -> ModelId.Entry 集合"，不保存任何模型引用，因此可以安全地写盘和上线同步。
/// - 角色被禁后，它的卡池/遗物池/药水池会由 <see cref="EnsureCharacterPools"/> 推导出来；
///   推导依赖 ModelDb，所以延迟到真正过滤时再算，避免在 ModelDb.Init 之前拿到空表。
/// - 所有变更都在主线程（UI 点击或网络 Update）触发。
/// </summary>
public static class BanState
{
    private const int FileVersion = 1;

    /// <summary>
    /// 至少保留的可玩角色数，与选人界面的下限一致。
    ///
    /// 飞溅、万花筒、色彩哲学家都从「其他角色的卡池」取牌，
    /// 可用角色太少时可选张数会变少，候选为空时游戏会走 <c>ReportSoftlock</c> 的兜底。
    /// 界面点击时本来有这道下限，但手改 bans.json 能绕过去，所以读档时再裁一次。
    /// </summary>
    public const int MinEnabledCharacters = 4;

    /// <summary>读档时发现角色下限被破坏：等 ModelDb 就绪后再裁，不在这里硬算。</summary>
    private static bool _characterFloorPending;

    /// <summary>读档时发现某一幕的先古被禁光：等 ModelDb 就绪后再裁。</summary>
    private static bool _ancientFloorPending;

    /// <summary>当前内存里的名单是不是「房主镜像」（联机时客户端收到房主名单后的状态）。</summary>
    private static bool _mirrored;

    /// <summary>进入镜像前保存的本地名单与开关，退房时用它恢复。</summary>
    private static Dictionary<BanCategory, IReadOnlyList<string>>? _localSnapshot;
    private static bool _localFilterCards = true;
    private static bool _mirrorSaveBlockedLogged;

    private static readonly Dictionary<BanCategory, HashSet<string>> Bans = new();

    private static readonly HashSet<CardPoolModel> BannedCharacterCardPools = new();
    private static readonly HashSet<RelicPoolModel> BannedCharacterRelicPools = new();
    private static readonly HashSet<PotionPoolModel> BannedCharacterPotionPools = new();

    private static int _revision;
    private static int _poolsRevision = -1;
    private static bool _loggedPoolFailure;

    static BanState()
    {
        foreach (var category in Enum.GetValues<BanCategory>())
        {
            Bans[category] = new HashSet<string>(StringComparer.Ordinal);
        }
    }

    /// <summary>每次名单变化自增，用于让派生缓存失效。</summary>
    public static int Revision => _revision;

    /// <summary>名单或派生的角色池信息变化时触发。</summary>
    public static event Action? Changed;

    /// <summary>
    /// 是否在局内屏蔽被禁角色的卡牌/遗物/药水。
    /// 关闭后只禁"选角色"，不禁"出牌"——给不想改动奖励池、或想避免跨角色效果空池的玩家使用。
    /// </summary>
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

    /// <summary>本局是否要过滤被禁的先古之民（每日挑战与未完成同步时不生效）。</summary>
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
        => !RunScope.IsDailyRun && RunScope.IsAuthorityReady && ( Bans[BanCategory.Event].Count > 0
           || Bans[BanCategory.Encounter].Count > 0
           || Bans[BanCategory.Monster].Count > 0);

    /// <summary>设置单条禁用状态，返回是否真的发生变化。</summary>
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

    /// <summary>是否是「房主镜像」态（客户端在联机房里显示的是房主的名单）。</summary>
    public static bool IsMirrored => _mirrored;

    /// <summary>
    /// 用房主快照替换内存名单，并进入镜像态（客户端专用于联机同步）。
    ///
    /// 镜像态的两个约束：
    /// 1. 不写盘——否则下次单人开局会用上房主的名单，等于被别人的设置改了配置；
    /// 2. 退出联机（<see cref="RestoreLocal"/>）时整体恢复成本地名单，本次会话内回单人不受影响。
    ///
    /// 网络层仍然要求「拿到快照才过滤」（<see cref="RunScope.IsAuthorityReady"/>），
    /// 这里只管配置隔离，不承担一致性职责。
    /// </summary>
    public static void ApplyRemote(IDictionary<BanCategory, IReadOnlyList<string>> snapshot, bool filterCharacterCards)
    {
        if (!_mirrored)
        {
            // 第一次镜像前把「自己的」名单留一份，退房时靠它还回去。
            CaptureLocal();
            _mirrored = true;
            _mirrorSaveBlockedLogged = false;
        }

        FilterCharacterCards = filterCharacterCards;
        FillFrom(snapshot);

        // 不走 Invalidate：镜像态下它是「本地改动」路径，这里是被动同步，不该算改动。
        _revision++;
        _poolsRevision = -1;
        Changed?.Invoke();
    }

    /// <summary>退出联机、回到本地名单。返回是否真的从镜像态恢复。</summary>
    public static bool RestoreLocal()
    {
        if (!_mirrored)
        {
            return false;
        }

        _mirrored = false;
        _mirrorSaveBlockedLogged = false;

        if (_localSnapshot != null)
        {
            FillFrom(_localSnapshot);
        }

        FilterCharacterCards = _localFilterCards;
        Invalidate();

        Entry.Logger.Info(
            $"[BanState] Left host-list mirror, restored local list ({Count(BanCategory.Character)} character(s)," +
            $" {Count(BanCategory.Ancient)} ancient(s), card filter={FilterCharacterCards}).");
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
        // 镜像态下的改动不落盘、退房时被丢弃，所以不能覆盖本地快照。
        if (!_mirrored)
        {
            CaptureLocal();
        }

        _revision++;
        _poolsRevision = -1;
        Changed?.Invoke();
    }

    /// <summary>
    /// 读档后补一次角色下限裁剪：可用角色少于 <see cref="MinEnabledCharacters"/> 时，
    /// 按 Entry 顺序逐个解除禁用，直到满足下限。
    ///
    /// 手改 bans.json（或第三方模组写入）能绕开界面上的点击校验，而不满足下限时
    /// 飞溅/万花筒这类「从其他角色池取牌」的效果会取不满甚至取空（空时走 ReportSoftlock）。
    /// 只在 ModelDb 就绪后执行；未就绪则保留待办，等首次过滤时再裁。
    /// </summary>
    public static bool TryEnforceCharacterFloor()
    {
        if (!_characterFloorPending || _mirrored)
        {
            // 镜像态不擅自改：房主的名单由房主负责，本地名单等退房恢复后再裁。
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
            // ModelDb 还没初始化好，留着下次再试。
            return false;
        }

        _characterFloorPending = false;

        if (playable.Count <= MinEnabledCharacters)
        {
            // 可玩角色本身就不够 4 个（例如只装了少量角色模组的极端环境）：
            // 下限无法满足，这时不能为了凑数把名单清空——那等于禁用功能直接失效。
            Entry.Logger.Info(
                $"[BanState] Only {playable.Count} playable character(s), below the {MinEnabledCharacters} minimum; load-time trimming skipped.");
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
            $"[BanState] Fewer than {MinEnabledCharacters} characters left enabled; restored {string.Join(", ", restored)}" +
            $" (now {enabled}/{playable.Count} enabled). Splash and Kaleidoscope draw from other characters' pools and may run short with too few characters.");

        // 修好的名单要落盘，否则下次启动还要再修一遍；镜像态由 Save 自己拦。
        Save();
        return true;
    }

    /// <summary>
    /// 读档后补一次先古下限裁剪：某一幕的专属先古被全部禁用时，按 Entry 顺序解除一个。
    ///
    /// 与角色下限同理，手改 bans.json 能绕开界面校验；而某幕候选集为空时会退回原始列表，
    /// 或让该幕没有可用的先古。共享先古（达弗等）不计入任何一幕的名额，不参与这里的裁剪。
    /// </summary>
    public static bool TryEnforceAncientFloor()
    {
        if (!_ancientFloorPending || _mirrored)
        {
            return false;
        }

        var groups = AncientCatalog.GetActFloorGroups();
        if (groups.Count == 0)
        {
            // ModelDb 还没初始化好，留着下次再试。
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
        Entry.Logger.Warn(
            $"[BanState] An act lost all of its available ancients; restored {string.Join(", ", restored)}.");
        Save();
        return true;
    }

    /// <summary>
    /// 把被禁角色推导成具体的卡池/遗物池/药水池。
    /// 只有在 ModelDb 可用时才缓存结果；失败或空表时留待下次重试。
    /// </summary>
    public static void EnsureCharacterPools()
    {
        // 下限裁剪可能改动名单（Invalidate 会推进 _revision），必须放在缓存判断之前。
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
        catch (Exception ex)
        {
            if (!_loggedPoolFailure)
            {
                _loggedPoolFailure = true;
                Entry.Logger.Info($"[BanState] Character pools not derivable yet; will retry later: {ex.Message}");
            }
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

    // ---------------------------------------------------------------- 持久化

    /// <summary>
    /// 旧版存档位置：%AppData%/SlayTheSpire2/mods/ContentBan/bans.json。
    ///
    /// 0.115.0 起改名文件读写走官方 <c>ModStorage</c>（Steam 更新说明要求，否则可能审核不通过），
    /// 新位置由官方管理；这个路径只在两种情况下还用：
    /// ① 游戏版本还没有 ModStorage（0.111.1 / 0.114.0）；
    /// ② 首次升级到 0.115.0 时，用旧文件内容做一次迁移。
    /// </summary>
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

            // 旧存档没有这个键时保持默认开启。
            FilterCharacterCards = dto.filterCharacterCards ?? true;

            // 启动读进来的是「自己的」名单，不是任何人的镜像。
            _mirrored = false;
            _mirrorSaveBlockedLogged = false;
            CaptureLocal();

            _revision++;
            _poolsRevision = -1;

            // 手改 bans.json 可能绕开界面下限；ModelDb 没就绪时留待首次过滤时再裁。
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

    /// <summary>
    /// 读当前应使用的存档文本：官方存储可用时优先读官方位置，读不到再拿旧路径内容迁移一次。
    /// 官方 API 不可用（0.115.0 之前的版本）时直接读旧路径。
    /// </summary>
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

        // 官方已有名单：顺手清掉上次迁移后没能删掉的旧文件。
        TryDeleteLegacyFile(LegacyFilePath);
        return official;
    }

    /// <summary>
    /// 0.114.0 及更早版本把名单写在 user://mods/&lt;id&gt;/bans.json；升级到 0.115.0 后
    /// 官方存储里还是空的，这里读一次旧文件并写进官方位置，避免老用户看到"名单被清空"。
    /// 写入成功且读回校验一致后删除旧文件；任何一步失败都保留旧文件，下次启动重试。
    /// </summary>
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
                Entry.Logger.Info(
                    $"[BanState] Migrated legacy save user://mods/{Entry.ModId}/{ModStorageBridge.DataName} to official ModStorage.");
                TryDeleteLegacyFile(legacy);
            }
            else
            {
                Entry.Logger.Warn("[BanState] Legacy migration failed; loading the legacy file this time, future changes go to official storage.");
            }

            return text;
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanState] Legacy migration failed: {ex}");
            return null;
        }
    }

    /// <summary>
    /// 官方存储里已经有可用名单时删除旧文件。
    ///
    /// 判断依据是「官方那份能不能解析成名单」，不是「两份内容是否一模一样」：
    /// 旧文件只是升级那一刻的快照，之后的每次改动（包括迁移完成当天的）都只写官方位置，
    /// 两份内容必然越走越远，字节比对会让旧文件永远删不掉。
    ///
    /// 只要官方那份解析成功，就说明迁移已落地、且官方是更新的版本，旧文件可以丢弃；
    /// 官方为空或解析不出来（写入被拒、文件被外部改坏）才保留，下次启动继续重试。
    /// 删除失败只告警，不影响本次加载。
    /// </summary>
    private static void TryDeleteLegacyFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                // 文件先前已删掉、只剩空目录的情况也要收掉。
                RemoveLegacyFolderIfEmpty(Path.GetDirectoryName(path));
                return;
            }

            var official = ModStorageBridge.ReadText();
            if (official == null || !LooksLikeBanFile(official))
            {
                Entry.Logger.Warn(
                    $"[BanState] Legacy save kept: the official copy is missing or unreadable. Will retry on next launch. ({path})");
                return;
            }

            var sameContent = string.Equals(
                official.Trim(),
                File.ReadAllText(path).Trim(),
                StringComparison.Ordinal);

            File.Delete(path);
            Entry.Logger.Info(sameContent
                ? $"[BanState] Deleted legacy save file after confirming the official copy: {path}"
                : $"[BanState] Deleted superseded legacy save file (the official copy is newer): {path}");

            RemoveLegacyFolderIfEmpty(Path.GetDirectoryName(path));
        }
        catch (Exception ex)
        {
            Entry.Logger.Warn($"[BanState] Could not delete the legacy save file {path}: {ex.Message}");
        }
    }

    /// <summary>
    /// 旧文件删掉后，旧目录空了就连目录一起收掉，避免 AppData 下留一个空的 mods/&lt;ModId&gt; 空壳。
    ///
    /// 三条限制：只处理上一层目录（<c>user://mods/&lt;ModId&gt;</c>）、目录名必须正好是模组 id、
    /// 且必须确认里面一个条目都没有；有别的文件（用户手动放的备份、旧版本残留）就原样保留。
    /// <c>user://mods</c> 本身不动——那里还有其它模组的目录。
    /// </summary>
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
            Entry.Logger.Info($"[BanState] Removed empty legacy save folder: {folder}");
        }
        catch (Exception ex)
        {
            Entry.Logger.Warn($"[BanState] Could not remove the legacy save folder {folder}: {ex.Message}");
        }
    }

    /// <summary>官方存储里的文本能否当成一份名单读出来（迁移成功的最低证据）。</summary>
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
            // 镜像态写盘等于把房主的名单变成自己的配置，下一次单人开局会莫名其妙少角色。
            if (!_mirrorSaveBlockedLogged)
            {
                _mirrorSaveBlockedLogged = true;
                Entry.Logger.Info("[BanState] Host list mirror active: this change applies to the current run only and is not written to disk (the local list is restored after leaving multiplayer).");
            }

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

            // 0.115.0 起走官方 ModStorage（Steam 更新说明要求）；旧版本没有这个 API，写旧路径。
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

        /// <summary>局内是否屏蔽被禁角色的卡牌；旧存档无此键时按 true 处理。</summary>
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
