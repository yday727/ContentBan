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

/// <summary>局内顶栏的“禁用中”指示图标。</summary>
public static class TopBarBanIcon
{
    private const string IconName = "ContentBan.BanIcon";
    private const string LocTable = "main_menu_ui";
    private const string TitleKey = "CHARACTERPOOLBAN.TITLE";

    private static readonly string[] IconTexturePaths =
    {
        "res://images/packed/main_menu/submenu_lock.png",
        "res://images/packed/statistics_screen/stats_lock_m.png",
        "res://images/packed/common_ui/locked_card.png",
        "res://images/packed/unlock_icon.png",
    };

    private static readonly Color BanColor = new(1f, 0.36f, 0.33f);

    private static Texture2D? _closedLock;
    private static readonly Dictionary<NTopBar, EntryNode> Icons = new();
    private static L.Lang? _injectedLang;

    private sealed record EntryNode(MarginContainer Root, TextureRect Icon);

    private static Texture2D? LockTexture => _closedLock ??= LoadFirstAvailable(IconTexturePaths);

    public static void Attach(NTopBar bar)
    {
        try
        {
            if (bar == null || Icons.ContainsKey(bar))
            {
                return;
            }

            var timer = bar.Timer;
            var host = (Node?)timer?.GetParent()
                       ?? bar.GetNodeOrNull<Container>("RightAlignedStuff")
                       ?? (Node?)bar;
            if (host == null)
            {
                return;
            }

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
                    // 提示已被清除。
                }
            };

            wrapper.AddChildSafely(icon);
            host.AddChildSafely(wrapper);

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

        nodes.Root.Visible = BanState.HasAnyBans;
        nodes.Icon.Texture = LockTexture;
        nodes.Icon.Modulate = CurrentColor;
    }

    private static Color CurrentColor
        => BanState.FilterCharacterCards ? BanColor : Colors.White;

    private static HoverTip BuildTip()
    {
        EnsureLocalization();

        var title = new LocString(LocTable, TitleKey);
        return new HoverTip(title, BuildDescription(), LockTexture);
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
                    return texture;
                }
            }
            catch
            {
                // 尝试下一个候选。
            }
        }

        return null;
    }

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
        catch
        {
            // 定位失败不影响提示显示。
        }
    }

    private static string BuildDescription()
    {
        var banned = BanState.GetBanned(BanCategory.Character);
        var names = new List<string>();

        foreach (var entry in banned)
        {
            if (BanFilter.GetPlayableCharacters().FirstOrDefault(c => c.Id.Entry == entry) is { } model)
            {
                names.Add(CharacterName(model));
            }
        }

        var bannedAncients = BanState.GetBanned(BanCategory.Ancient);
        var ancientNames = new List<string>();
        var ancientCatalog = AncientCatalog.GetAncients();
        foreach (var entry in bannedAncients)
        {
            var info = ancientCatalog.FirstOrDefault(a => string.Equals(a.Entry, entry, StringComparison.Ordinal));
            if (info != null)
            {
                ancientNames.Add(AncientName(info.Ancient));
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

        lines.Add(BanState.FilterCharacterCards
            ? L.T("局内屏蔽卡牌：开启", "Card hiding: on", "カード非表示：オン", "카드 숨기기: 켜짐")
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
        catch
        {
            // 注入失败时标题显示为键名。
        }
    }
}
