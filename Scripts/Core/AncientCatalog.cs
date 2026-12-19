using MegaCrit.Sts2.Core.Models;

namespace ContentBan.Core;

/// <summary>先古之民在禁用页里的分组（按它所属的幕划分，共享先古与第 4 幕及以后归入 Other）。</summary>
public enum AncientGroup
{
    Act1 = 0,
    Act2 = 1,
    Act3 = 2,
    Other = 3,
}

/// <summary>一位先古之民的展示与归属信息。</summary>
public sealed record AncientInfo(
    AncientEventModel Ancient,
    string Entry,
    AncientGroup Group,
    bool IsShared,
    IReadOnlyList<int> ActIndices);

/// <summary>一幕的「至少保留一位」约束：只统计该幕自己的先古，不含共享先古。</summary>
public sealed record AncientActFloor(string ActEntry, int ActIndex, IReadOnlyList<string> ExclusiveEntries);

/// <summary>
/// 从当前 <see cref="ModelDb"/> 动态读取先古之民与所属幕：
/// 原版有「第 1~3 幕专属 + 共享（达弗）」，模组可以往任意幕（包括第 4 幕及以后）
/// 追加先古，所以这里不写死任何 ID，全部按 <c>ActModel.AllAncients</c> 与
/// <c>ModelDb.AllSharedAncients</c> 现算。
///
/// 约束规则：
/// - 每一幕的**专属**先古（所有幕都算，含模组新增的第 4 幕）至少保留 1 个可用；
/// - 共享先古（达弗等）不计入任何一幕的名额，可以被单独禁用。
/// </summary>
public static class AncientCatalog
{
    /// <summary>列出当前加载的全部先古之民（含原版、共享与模组新增）。</summary>
    public static List<AncientInfo> GetAncients()
    {
        try
        {
            var acts = GetActs();
            var sharedIds = GetSharedEntries();
            var sharedModels = new List<AncientEventModel>();

            try
            {
                foreach (var ancient in ModelDb.AllSharedAncients ?? [])
                {
                    if (ancient != null)
                    {
                        sharedModels.Add(ancient);
                    }
                }
            }
            catch
            {
                // ModelDb 尚未就绪时按无共享先古继续，调用方会拿到空表或在就绪后再取。
            }

            var models = new Dictionary<string, AncientEventModel>(StringComparer.Ordinal);
            var actIndices = new Dictionary<string, SortedSet<int>>(StringComparer.Ordinal);

            void Register(AncientEventModel? ancient)
            {
                if (ancient != null && !string.IsNullOrEmpty(ancient.Id.Entry))
                {
                    models.TryAdd(ancient.Id.Entry, ancient);
                }
            }

            foreach (var act in acts)
            {
                IEnumerable<AncientEventModel> list;
                try
                {
                    list = act.AllAncients ?? [];
                }
                catch
                {
                    continue;
                }

                foreach (var ancient in list)
                {
                    if (ancient == null || string.IsNullOrEmpty(ancient.Id.Entry))
                    {
                        continue;
                    }

                    Register(ancient);
                    if (!actIndices.TryGetValue(ancient.Id.Entry, out var indices))
                    {
                        indices = new SortedSet<int>();
                        actIndices[ancient.Id.Entry] = indices;
                    }

                    indices.Add(act.Index);
                }
            }

            foreach (var ancient in sharedModels)
            {
                Register(ancient);
            }

            // 兜底：未挂到任何幕里、但被 ModelDb 认定为先古的条目也列出来，方便模组作者看见。
            try
            {
                foreach (var ancient in ModelDb.AllAncients ?? [])
                {
                    Register(ancient);
                }
            }
            catch
            {
                // 忽略：上面的幕列表已经覆盖了正常情况。
            }

            var result = new List<AncientInfo>(models.Count);
            foreach (var pair in models)
            {
                var entry = pair.Key;
                var isShared = sharedIds.Contains(entry);
                var indices = actIndices.TryGetValue(entry, out var set) ? set.ToList() : [];
                var group = Classify(isShared, indices);
                result.Add(new AncientInfo(pair.Value, entry, group, isShared, indices));
            }

            return result
                .OrderBy(static a => a.Group)
                .ThenBy(static a => a.Entry, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex)
        {
            Entry.Logger.Info($"[Ancients] Failed to read the ancient list: {ex.Message}");
            return [];
        }
    }

    /// <summary>每一幕的专属先古名单（用于「每幕至少留一个」校验与读档裁剪）。</summary>
    public static List<AncientActFloor> GetActFloorGroups()
    {
        var result = new List<AncientActFloor>();
        try
        {
            var sharedIds = GetSharedEntries();
            foreach (var act in GetActs())
            {
                IEnumerable<AncientEventModel> list;
                try
                {
                    list = act.AllAncients ?? [];
                }
                catch
                {
                    continue;
                }

                var entries = list
                    .Where(static a => a != null && !string.IsNullOrEmpty(a.Id.Entry))
                    .Select(static a => a.Id.Entry)
                    .Where(e => !sharedIds.Contains(e))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(static e => e, StringComparer.Ordinal)
                    .ToList();

                if (entries.Count > 0)
                {
                    result.Add(new AncientActFloor(act.Id.Entry, act.Index, entries));
                }
            }
        }
        catch (Exception ex)
        {
            result.Clear();
            Entry.Logger.Info($"[Ancients] Failed to read act ancient groups: {ex.Message}");
        }

        return result;
    }

    /// <summary>在现有名单基础上再禁掉 <paramref name="entry"/> 是否会清空某一幕的专属先古。</summary>
    public static bool CanBan(string entry, IEnumerable<string>? currentlyBanned = null)
    {
        var banned = currentlyBanned as IReadOnlySet<string>
                     ?? new HashSet<string>(currentlyBanned ?? [], StringComparer.Ordinal);

        foreach (var group in GetActFloorGroups())
        {
            var anyAllowed = false;
            foreach (var candidate in group.ExclusiveEntries)
            {
                if (string.Equals(candidate, entry, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!banned.Contains(candidate))
                {
                    anyAllowed = true;
                    break;
                }
            }

            if (!anyAllowed)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsShared(string entry) => GetSharedEntries().Contains(entry);

    private static AncientGroup Classify(bool isShared, IReadOnlyList<int> indices)
    {
        if (isShared || indices.Count != 1)
        {
            return AncientGroup.Other;
        }

        return indices[0] switch
        {
            0 => AncientGroup.Act1,
            1 => AncientGroup.Act2,
            2 => AncientGroup.Act3,
            _ => AncientGroup.Other,
        };
    }

    private static List<ActModel> GetActs()
    {
        try
        {
            return (ModelDb.Acts ?? [])
                .Where(static a => a != null && a.Index >= 0)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private static HashSet<string> GetSharedEntries()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var ancient in ModelDb.AllSharedAncients ?? [])
            {
                if (ancient != null && !string.IsNullOrEmpty(ancient.Id.Entry))
                {
                    set.Add(ancient.Id.Entry);
                }
            }
        }
        catch
        {
            // ModelDb 未就绪：按空集合继续。
        }

        return set;
    }
}
