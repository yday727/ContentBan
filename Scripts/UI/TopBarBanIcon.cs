using ContentBan.Core;
using ContentBan.Localization;
using Godot;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.HoverTips;

namespace ContentBan.UI;

/// <summary>
/// 局内顶栏的“禁用中”指示图标。
///
/// 图标复用游戏自带的“关闭的锁”贴图，保证和原版 UI 风格一致；
/// 屏蔽卡牌开启时把锁染红，关闭时保持白色。
/// 悬浮信息走游戏的 NHoverTipSet，而不是 Godot 默认 tooltip，
/// 这样边框、字体和原版提示一致。
/// </summary>
public static class TopBarBanIcon
{
    private const string IconName = "ContentBan.BanIcon";
    /// <summary>
    /// 关闭状态的锁图标候选。第一个是主菜单里"未解锁条目"用的合上的锁；
    /// 找不到时按顺序回退，最后才退回开启的解锁图标。
    /// </summary>
    private static readonly string[] IconTexturePaths =
    {
        "res://images/packed/main_menu/submenu_lock.png",
        "res://images/packed/statistics_screen/stats_lock_m.png",
        "res://images/packed/common_ui/locked_card.png",
        "res://images/packed/unlock_icon.png",
    };

    /// <summary>
    /// 两种状态都用“关闭的锁”，只用颜色区分：
    /// 屏蔽卡牌开启 = 红色（真正把牌锁住了）；关闭 = 白色（只锁角色）。
    /// </summary>
    private static readonly Color BanColor = new(1f, 0.36f, 0.33f);

    private static Texture2D? _closedLock;
    private const string LocTable = "main_menu_ui";
    private const string TitleKey = "CHARACTERPOOLBAN.TITLE";

    private sealed record EntryNode(MarginContainer Root, TextureRect Icon);

    /// <summary>锁贴图（两种状态共用，颜色在 Refresh 里按开关设置）。</summary>
    private static Texture2D? LockTexture
        => _closedLock ??= LoadFirstAvailable(IconTexturePaths);

    private static readonly Dictionary<NTopBar, EntryNode> Icons = new();

    /// <summary>已经注入到游戏本地化表的语言，切换语言时需要重新注入标题。</summary>
    private static L.Lang? _injectedLang;

    public static void Attach(NTopBar bar)
    {
        try
        {
            if (bar == null || Icons.ContainsKey(bar))
            {
                return;
            }

            // 放在计时器左边：直接插到计时器所在的容器里、计时器之前。
            // 兜底不能用 NTopBar.RightContainer：那是 0.114 才有的属性，0.111 没有；
            // 改用节点名查（不存在时 GetNodeOrNull 返回 null，两版都安全），最后才退回顶栏自身。
            var timer = bar.Timer;
            var host = (Node?)timer?.GetParent()
                       ?? bar.GetNodeOrNull<Container>("RightAlignedStuff")
                       ?? (Node?)bar;
            if (host == null)
            {
                Entry.Logger.Info("[TopBar] No usable top bar container found; skipping the ban icon.");
                return;
            }

            // MarginContainer 负责和右侧计时器之间留出间距；
            // 容器布局会覆盖子节点的 Position，所以只能用 margin，不能直接改坐标。
            var wrapper = new MarginContainer();
            wrapper.AddThemeConstantOverride("margin_right", 27);
            wrapper.AddThemeConstantOverride("margin_left", 0);

            var icon = new TextureRect
            {
                Name = IconName,
                CustomMinimumSize = new Vector2(48f, 48f),
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                MouseFilter = Control.MouseFilterEnum.Stop,
                MouseDefaultCursorShape = Control.CursorShape.PointingHand,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            };

            icon.Texture = LockTexture;
            icon.Modulate = CurrentColor;

            icon.MouseEntered += () =>
            {
                try
                {
                    var tip = NHoverTipSet.CreateAndShow(icon, BuildTip());
                    PlaceTipBelow(icon, tip);
                }
                catch (Exception ex)
                {
                    Entry.Logger.Error($"[TopBar] Hover tip failed: {ex}");
                }
            };
            icon.MouseExited += () =>
            {
                try
                {
                    NHoverTipSet.Remove(icon);
                }
                catch
                {
                    // 提示已经被别的控件清掉时忽略。
                }
            };

            wrapper.AddChildSafely(icon);
            host.AddChildSafely(wrapper);

            // 让图标停在计时器左侧，而不是容器末尾。
            if (timer != null && host == timer.GetParent())
            {
                host.MoveChild(wrapper, timer.GetIndex());
            }

            Icons[bar] = new EntryNode(wrapper, icon);

            Action onChanged = () => Refresh(bar);
            BanState.Changed += onChanged;
            bar.TreeExiting += () =>
            {
                BanState.Changed -= onChanged;
                Icons.Remove(bar);
            };

            Refresh(bar);
            Entry.Logger.Info($"[TopBar] Ban indicator attached (container {host.Name}).");
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[TopBar] Failed to attach the ban icon: {ex}");
        }
    }

    private static void Refresh(NTopBar bar)
    {
        if (!Icons.TryGetValue(bar, out var nodes) || !GodotObject.IsInstanceValid(nodes.Icon))
        {
            return;
        }

        var any = BanState.HasAnyBans;
        nodes.Root.Visible = any;

        // 两种状态共用关闭锁贴图：开启屏蔽卡牌染红，关闭为白色。
        nodes.Icon.Texture = LockTexture;
        nodes.Icon.Modulate = CurrentColor;
    }

    /// <summary>开启“局内屏蔽卡牌”时用红色，关闭时保持白色。</summary>
    private static Color CurrentColor
        => BanState.FilterCharacterCards ? BanColor : Colors.White;

    private static HoverTip BuildTip()
    {
        EnsureLocalization();

        var title = new LocString(LocTable, TitleKey);
        var description = BuildDescription();
        return new HoverTip(title, description, LockTexture);
    }

    private static Texture2D? LoadFirstAvailable(IReadOnlyList<string> paths)
    {
        foreach (var path in paths)
        {
            try
            {
                var texture = ResourceLoader.Load<Texture2D>(path);
                if (texture != null)
                {
                    Entry.Logger.Info($"[TopBar] Using icon: {path}");
                    return texture;
                }
            }
            catch
            {
                // 换下一个候选。
            }
        }

        Entry.Logger.Info("[TopBar] All lock icon candidates failed to load.");
        return null;
    }

    /// <summary>
    /// 把提示框放到图标正下方并做屏幕边界收敛。
    /// NHoverTipSet 的对齐枚举只有 None/Left/Right，没有 Below，所以这里手动定位。
    /// </summary>
    private static void PlaceTipBelow(Control icon, NHoverTipSet? tip)
    {
        try
        {
            if (tip == null)
            {
                return;
            }

            var size = tip.Size;
            var x = icon.GlobalPosition.X + (icon.Size.X - size.X) * 0.5f;
            var y = icon.GlobalPosition.Y + icon.Size.Y + 6f;

            var viewport = icon.GetViewport()?.GetVisibleRect() ?? new Rect2(0f, 0f, 1920f, 1080f);
            x = Mathf.Clamp(x, viewport.Position.X + 8f, viewport.End.X - size.X - 8f);
            y = Mathf.Clamp(y, viewport.Position.Y + 8f, viewport.End.Y - size.Y - 8f);

            tip.GlobalPosition = new Vector2(x, y);
        }
        catch (Exception ex)
        {
            Entry.Logger.Info($"[TopBar] Failed to position the hover tip: {ex.Message}");
        }
    }

    private static string BuildDescription()
    {
        var banned = BanState.GetBanned(BanCategory.Character);
        var names = new List<string>();
        var unresolved = new List<string>();

        // 只显示"当前确实存在"的角色：名字从本局已加载的角色里查，查不到说明该角色所属的模组
        // 已被移除或未安装，这条禁用实际上不会生效，必须单独提示，否则玩家会以为它还在起作用。
        foreach (var entry in banned)
        {
            if (BanFilter.GetPlayableCharacters().FirstOrDefault(c => c.Id.Entry == entry) is { } model)
            {
                names.Add(CharacterName(model));
            }
            else
            {
                unresolved.Add(entry);
            }
        }

        var bannedAncients = BanState.GetBanned(BanCategory.Ancient);
        var ancientNames = new List<string>();
        var unresolvedAncients = new List<string>();
        var ancientCatalog = AncientCatalog.GetAncients();
        foreach (var entry in bannedAncients)
        {
            var info = ancientCatalog.FirstOrDefault(a => string.Equals(a.Entry, entry, StringComparison.Ordinal));
            if (info != null)
            {
                ancientNames.Add(AncientName(info.Ancient));
            }
            else
            {
                unresolvedAncients.Add(entry);
            }
        }

        var lines = new List<string>();

        if (names.Count > 0)
        {
            lines.Add(L.T($"已禁用角色（{names.Count}）：{string.Join(L.ListSeparator, names)}",
                $"Banned characters ({names.Count}): {string.Join(L.ListSeparator, names)}",
                $"禁止キャラクター（{names.Count}）：{string.Join(L.ListSeparator, names)}",
                $"금지된 캐릭터 ({names.Count}): {string.Join(L.ListSeparator, names)}"));
        }

        if (ancientNames.Count > 0)
        {
            lines.Add(L.T($"已禁用先古之民（{ancientNames.Count}）：{string.Join(L.ListSeparator, ancientNames)}",
                $"Banned ancients ({ancientNames.Count}): {string.Join(L.ListSeparator, ancientNames)}",
                $"禁止した先古の民（{ancientNames.Count}）：{string.Join(L.ListSeparator, ancientNames)}",
                $"금지된 선고의 민 ({ancientNames.Count}): {string.Join(L.ListSeparator, ancientNames)}"));
        }

        if (banned.Count == 0 && bannedAncients.Count == 0)
        {
            lines.Add(L.T("没有禁用角色或先古之民。", "No banned characters or ancients.",
                "禁止したキャラクターや先古の民はありません。", "금지된 캐릭터나 선고의 민이 없습니다."));
        }

        if (unresolved.Count > 0)
        {
            var list = string.Join(L.ListSeparator, unresolved);
            lines.Add(banned.Count == 0
                ? L.T($"名单里有 {unresolved.Count} 个角色当前不存在，禁用不生效：{list}",
                    $"{unresolved.Count} banned entries no longer exist, bans have no effect: {list}",
                    $"禁止リストの{unresolved.Count}件のキャラクターが存在しないため、禁止は無効です：{list}",
                    $"금지 목록의 {unresolved.Count}개 캐릭터가 존재하지 않아 금지가 적용되지 않습니다: {list}")
                : L.T($"另有 {unresolved.Count} 个角色当前不存在（所属模组已移除或未安装），这部分禁用不生效：{list}",
                    $"{unresolved.Count} more entries no longer exist (mod removed or not installed), those bans have no effect: {list}",
                    $"他に{unresolved.Count}件のキャラクターが存在しません（MOD削除または未インストール）ため、その禁止は無効です：{list}",
                    $"추가로 {unresolved.Count}개 캐릭터가 존재하지 않아(모드 제거 또는 미설치) 해당 금지는 적용되지 않습니다: {list}"));
        }

        if (unresolvedAncients.Count > 0)
        {
            var list = string.Join(L.ListSeparator, unresolvedAncients);
            lines.Add(L.T($"{unresolvedAncients.Count} 个先古之民当前不存在（所属模组已移除或未安装），这部分禁用不生效：{list}",
                $"{unresolvedAncients.Count} ancients no longer exist (mod removed or not installed), those bans have no effect: {list}",
                $"{unresolvedAncients.Count}件の先古の民が存在しません（MOD削除または未インストール）ため、その禁止は無効です：{list}",
                $"{unresolvedAncients.Count}개 선고의 민이 존재하지 않아(모드 제거 또는 미설치) 해당 금지는 적용되지 않습니다: {list}"));
        }

        lines.Add(BanState.FilterCharacterCards
            ? L.T("局内屏蔽卡牌：开启（不会出现在奖励、商店、事件中）",
                "Card hiding: on (cards will not appear in rewards, shops or events)",
                "カード非表示：オン（報酬・ショップ・イベントに出現しません）",
                "카드 숨기기: 켜짐 (보상, 상점, 이벤트에 나오지 않습니다)")
            : L.T("局内屏蔽卡牌：关闭（只禁止选择这些角色）",
                "Card hiding: off (only character selection is blocked)",
                "カード非表示：オフ（これらのキャラクターの選択のみ禁止）",
                "카드 숨기기: 꺼짐 (이 캐릭터들의 선택만 금지)"));

        return string.Join("\n\n", lines);
    }

    private static string CharacterName(CharacterModel character)
    {
        try
        {
            return new LocString("characters", character.CharacterSelectTitle).GetFormattedText();
        }
        catch
        {
            return character.Id.Entry;
        }
    }

    private static string AncientName(AncientEventModel ancient)
    {
        try
        {
            var text = ancient.Title.GetFormattedText();
            return string.IsNullOrWhiteSpace(text) ? ancient.Id.Entry : text;
        }
        catch
        {
            return ancient.Id.Entry;
        }
    }

    /// <summary>
    /// 纯 DLL 模组没有本地化表，只能把提示标题临时并入一个已存在的表里。
    /// 失败不影响功能，只是标题会退化成键名。
    /// </summary>
    private static void EnsureLocalization()
    {
        var lang = L.Current;
        if (_injectedLang == lang)
        {
            return;
        }

        try
        {
            var tables = LocManager.Instance;
            var table = tables?.GetTable(LocTable);
            if (table == null)
            {
                return;
            }

            table.MergeWith(new Dictionary<string, string>
            {
                [TitleKey] = L.T("内容禁用中", "Content bans active",
                    "コンテンツ禁止中", "콘텐츠 금지 적용 중"),
            });

            _injectedLang = lang;
        }
        catch (Exception ex)
        {
            Entry.Logger.Info($"[TopBar] Localization injection failed (keys will be shown): {ex.Message}");
        }
    }
}
