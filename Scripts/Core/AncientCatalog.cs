using MegaCrit.Sts2.Core.Models;

namespace ContentBan.Core;

public enum AncientGroup
{
    Act1 = 0,
    Act2 = 1,
    Act3 = 2,
    Other = 3,
}

public sealed record AncientInfo(
    AncientEventModel Ancient,
    string Entry,
    AncientGroup Group,
    bool IsShared,
    IReadOnlyList<int> ActIndices);

/// <summary>一幕至少保留一名专属先古的约束；共享先古不计入。</summary>
public sealed record AncientActFloor(string ActEntry, int ActIndex, IReadOnlyList<string> ExclusiveEntries);

/// <summary>从当前 ModelDb 动态读取先古之民及其所属幕。</summary>
public static class AncientCatalog
{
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
                // ModelDb 尚未就绪。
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

            try
            {
                foreach (var ancient in ModelDb.AllAncients ?? [])
                {
                    Register(ancient);
                }
            }
            catch
            {
                // 忽略。
            }

            var result = new List<AncientInfo>(models.Count);
            foreach (var pair in models)
            {
                var entry = pair.Key;
                var isShared = sharedIds.Contains(entry);
                var indices = actIndices.TryGetValue(entry, out var set) ? set.ToList() : [];
                result.Add(new AncientInfo(pair.Value, entry, Classify(isShared, indices), isShared, indices));
            }

            return result
                .OrderBy(static a => a.Group)
                .ThenBy(static a => a.Entry, StringComparer.Ordinal)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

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
        catch
        {
            result.Clear();
        }

        return result;
    }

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
            // ModelDb 未就绪。
        }

        return set;
    }
}
