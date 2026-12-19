using ContentBan.Core;
using ContentBan.Localization;
using ContentBan.Net;
using Godot;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;

namespace ContentBan.UI;

/// <summary>
/// 选人界面上的"禁用池"入口与禁用页面（角色 / 先古之民两个页签），全部用代码构建，
/// 不依赖额外场景/资源（本模组是纯 DLL）。
///
/// 角色列表直接取界面上的 <see cref="NCharacterSelectButton"/>：
/// 这样无论原版角色还是 RitsuLib 等框架注册的模组角色，只要出现在选人栏里就一定在名单上。
/// 先古之民列表从当前 ModelDb 动态读取（见 <see cref="AncientCatalog"/>），
/// 模组往任意一幕追加的先古（含第 4 幕）也会自动列出。
/// </summary>
public static class PoolPageUi
{
    private const string EntryButtonName = "ContentBan.CharacterPool.Entry";
    private const string ModalName = "ContentBan.CharacterPool.Modal";
    private const string ButtonContainerPath = "CharSelectButtons/ButtonContainer";

    /// <summary>
    /// 禁用后必须保留的可用角色数。
    /// 万花筒会从"其他角色"里取 3 个池；可用角色少于 4 时它每次奖励会少一张。
    /// </summary>
    // 与读档时的下限裁剪共用同一个常量，避免界面能点、读档又裁掉的矛盾。
    private const int MinEnabledCharacters = BanState.MinEnabledCharacters;

    private enum Tab
    {
        Characters,
        Ancients,
    }

    private enum CharacterGroup
    {
        All,
        Vanilla,
        Mod,
    }

    private static readonly Color PanelBg = new("16130f");
    private static readonly Color PanelBorder = new("c8a24a");
    private static readonly Color TileBg = new("100e0b");
    private static readonly Color TileBorder = new("3a332a");
    private static readonly Color Danger = new("e06c5a");
    private static readonly Color Muted = new("a89a80");
    private static readonly Color SelectedBg = new("3a2f1a");
    private static readonly Color SelectedText = new("ffe9b0");

    // ------------------------------------------------------------------ 入口按钮

    public static void EnsureEntryButton(NCharacterSelectScreen screen)
    {
        if (screen.GetNodeOrNull<Button>(EntryButtonName) != null)
        {
            return;
        }

        var button = new Button
        {
            Name = EntryButtonName,
            Text = L.T("禁用池", "Ban Pool", "禁止プール", "금지 풀"),
            FocusMode = Control.FocusModeEnum.All,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            // 不写「牌不会再出现」：卡牌是否屏蔽由页面内的开关决定，这句在建按钮时就固定下来，
            // 写了会在开关关闭后变成错的描述。
            TooltipText = L.T("禁用角色与先古之民；可在此页选择是否同时屏蔽被禁角色的卡牌",
                "Ban characters and ancients; choose on this page whether to hide banned characters' cards too",
                "キャラクターと先古の民を禁止します。この画面で禁止キャラのカードも非表示にするか選べます",
                "캐릭터와 선고의 민을 금지합니다. 이 화면에서 금지 캐릭터의 카드도 숨길지 선택할 수 있습니다"),
        };

        button.AddThemeFontSizeOverride("font_size", 20);
        button.AddThemeColorOverride("font_color", new Color("f0e2c0"));
        button.AddThemeStyleboxOverride("normal", MakeBox(new Color("1b1814"), PanelBorder, 2, 8));
        button.AddThemeStyleboxOverride("hover", MakeBox(new Color("2a251c"), new Color("e0bb61"), 2, 8));
        button.AddThemeStyleboxOverride("pressed", MakeBox(new Color("0f0d0a"), new Color("e0bb61"), 2, 8));
        button.AddThemeStyleboxOverride("focus", MakeBox(new Color("0f0d0a"), new Color("e0bb61"), 2, 8));

        // 顶部居中：放在底部会压住原版角色格，所以整体放在最上方。
        // ZIndex 抬高，避免被后绘制的容器盖住导致点击落空。
        button.AnchorLeft = 0.5f;
        button.AnchorRight = 0.5f;
        button.AnchorTop = 0f;
        button.AnchorBottom = 0f;
        button.OffsetLeft = -116f;
        button.OffsetRight = 116f;
        button.OffsetTop = 18f;
        button.OffsetBottom = 70f;
        button.ZIndex = 100;

        button.Pressed += () =>
        {
            Entry.Logger.Info("[PoolPageUi] Ban pool button pressed.");
            Open(screen);
        };
        screen.AddChildSafely(button);
    }

    // ------------------------------------------------------------------ 选人按钮状态

    /// <summary>
    /// 只记录“本模组主动禁用”的按钮。
    /// 这样刷新只会把被我们自己关掉的按钮重新打开，不会误恢复游戏因其它原因（开局中、未解锁）关闭的控件。
    /// </summary>
    private static readonly HashSet<NCharacterSelectButton> BlockedByMod = new();

    /// <summary>
    /// 把禁用状态投影到选人栏：被禁角色按钮不可聚焦（Disable 会把 FocusMode 设为 None，
    /// 鼠标和手柄都无法选中），并用锁图标 + 红色调表示不可用。
    /// 注意 OnSubmenuOpened 会重新启用所有已解锁按钮，所以这个刷新要在其之后反复执行。
    /// </summary>
    public static void RefreshCharacterButtons(NCharacterSelectScreen screen)
    {
        var container = screen.GetNodeOrNull<Control>(ButtonContainerPath);
        if (container == null)
        {
            return;
        }

        PruneBlockedButtons();

        var anySelectable = BanFilter.HasSelectableCharacter();
        NCharacterSelectButton? firstAllowed = null;
        NCharacterSelectButton? blockedSelection = null;

        foreach (var button in container.GetChildren().OfType<NCharacterSelectButton>())
        {
            var character = button.Character;
            if (character == null)
            {
                continue;
            }

            var banned = !button.IsRandom && BanState.IsBannedCharacter(character);
            var randomBlocked = button.IsRandom && !anySelectable;
            var blocked = banned || randomBlocked;

            var lockNode = button.GetNodeOrNull<TextureRect>("%Lock");

            if (blocked)
            {
                button.Disable();
                button.Modulate = new Color(1f, 0.45f, 0.45f, 0.85f);
                BlockedByMod.Add(button);

                if (lockNode != null)
                {
                    lockNode.Visible = true;
                }

                if (button.IsSelected)
                {
                    blockedSelection = button;
                }
            }
            else
            {
                if (BlockedByMod.Remove(button))
                {
                    // 只恢复被本模组关掉的按钮。
                    if (!button.IsLocked)
                    {
                        button.Enable();
                    }

                    button.Modulate = Colors.White;
                    if (lockNode != null)
                    {
                        lockNode.Visible = button.IsLocked;
                    }
                }

                firstAllowed ??= button;
            }
        }

        // 当前选中项被禁（例如房主刚禁掉自己选的角色）时，自动切换到第一个可用角色。
        if (blockedSelection != null)
        {
            blockedSelection.Deselect();
            firstAllowed?.Select();
        }
    }

    private static void PruneBlockedButtons()
    {
        if (BlockedByMod.Count == 0)
        {
            return;
        }

        BlockedByMod.RemoveWhere(static b => !GodotObject.IsInstanceValid(b));
    }

    // ------------------------------------------------------------------ 禁用页面

    public static void Open(NCharacterSelectScreen screen)
    {
        // 注意：不能用 NModalContainer.Add()。
        // 它内部会执行 (IScreenContext)modalToCreate，普通 Control 会抛 InvalidCastException，
        // 表现为"点按钮完全没反应"。这里直接把面板挂到选人界面上，并用高 ZIndex + 半透明遮罩隔离输入。
        try
        {
            OpenCore(screen);
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[PoolPageUi] Failed to open the ban pool page: {ex}");
        }
    }

    private static void OpenCore(NCharacterSelectScreen screen)
    {
        // 同一时间只保留一个禁用池页面。
        foreach (var child in screen.GetChildren())
        {
            if (child is Control control && control.Name == ModalName)
            {
                control.QueueFreeSafely();
            }
        }

        var isOwner = IsOwner(screen);
        var characters = GetCharacters(screen);
        BanState.TryEnforceAncientFloor();
        var ancients = AncientCatalog.GetAncients();

        var root = new Control { Name = ModalName, MouseFilter = Control.MouseFilterEnum.Stop };
        FillParent(root);

        var dim = new ColorRect
        {
            Color = new Color(0f, 0f, 0f, 0.78f),
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        FillParent(dim);
        root.AddChild(dim);

        var center = new CenterContainer();
        FillParent(center);
        root.AddChild(center);

        var panel = new PanelContainer { CustomMinimumSize = new Vector2(1240f, 750f) };
        panel.AddThemeStyleboxOverride("panel", MakeBox(PanelBg, PanelBorder, 2, 12));
        center.AddChild(panel);

        var margin = new MarginContainer();
        margin.AddThemeConstantOverride("margin_left", 26);
        margin.AddThemeConstantOverride("margin_right", 26);
        margin.AddThemeConstantOverride("margin_top", 22);
        margin.AddThemeConstantOverride("margin_bottom", 20);
        panel.AddChild(margin);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 10);
        margin.AddChild(column);

        var title = new Label
        {
            Text = L.T("禁用池", "Ban Pool", "禁止プール", "금지 풀"),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        title.AddThemeFontSizeOverride("font_size", 34);
        title.AddThemeColorOverride("font_color", new Color("f0e2c0"));
        column.AddChild(title);

        var currentTab = Tab.Characters;
        var charGroup = CharacterGroup.All;
        AncientGroup? ancientGroup = null;

        var tabRow = new HBoxContainer();
        tabRow.AddThemeConstantOverride("separation", 10);
        column.AddChild(tabRow);

        var charTab = MakeTabButton(L.T("角色", "Characters", "キャラクター", "캐릭터"));
        var ancientTab = MakeTabButton(L.T("先古之民", "Ancients", "先古の民", "선고의 민"));
        tabRow.AddChild(charTab);
        tabRow.AddChild(ancientTab);

        var hint = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        hint.AddThemeFontSizeOverride("font_size", 18);
        hint.AddThemeColorOverride("font_color", Muted);
        column.AddChild(hint);

        // 状态提示先建出来，后面的开关处理器要立刻能写它。
        var status = new Label
        {
            Text = string.Empty,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        status.AddThemeFontSizeOverride("font_size", 17);
        status.AddThemeColorOverride("font_color", Danger);

        var body = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 16);
        column.AddChild(body);

        var sidebar = new VBoxContainer { CustomMinimumSize = new Vector2(150f, 0f) };
        sidebar.AddThemeConstantOverride("separation", 8);
        body.AddChild(sidebar);

        var right = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        right.AddThemeConstantOverride("separation", 8);
        body.AddChild(right);

        // 是否在局内屏蔽被禁角色的卡牌。关闭后只禁选角色，卡牌照常出现在奖励/商店/跨角色效果里。
        var toggle = new CheckBox
        {
            Text = L.T("局内屏蔽被禁用角色的卡牌", "Hide banned characters' cards during runs",
                "ゲーム中に禁止キャラのカードを非表示", "게임 중 금지 캐릭터의 카드 숨기기"),
            ButtonPressed = BanState.FilterCharacterCards,
            Disabled = !isOwner,
            FocusMode = Control.FocusModeEnum.All,
        };
        toggle.AddThemeFontSizeOverride("font_size", 19);
        toggle.AddThemeColorOverride("font_color", new Color("e8dcc0"));
        right.AddChild(toggle);

        toggle.Toggled += pressed =>
        {
            if (!isOwner)
            {
                return;
            }

            BanState.SetFilterCharacterCards(pressed);
            BanState.Save();
            BanSync.Broadcast(screen.Lobby);
            status.Text = pressed
                ? L.T("已开启：被禁角色的卡牌不会出现在局内。", "Enabled: banned characters' cards no longer appear.",
                    "オン：禁止キャラのカードはゲーム中に出現しません。",
                    "켜짐: 금지된 캐릭터의 카드는 게임 중 나오지 않습니다.")
                : L.T("已关闭：只禁止选角色，卡牌仍会正常出现。", "Disabled: only character selection is blocked.",
                    "オフ：キャラ選択のみ禁止され、カードは通常どおり出現します。",
                    "꺼짐: 캐릭터 선택만 금지되며 카드는 정상적으로 나옵니다.");
            Entry.Logger.Info($"[Pool] In-run card filtering -> {pressed}");
        };

        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0f, 410f),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            // 横向不滚动也不显示滚动条；5 列固定宽度已经保证不会超宽。
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            // 纵向仅在模组角色/先古多到超出可视区时才出现。
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
        };
        right.AddChild(scroll);

        // ScrollContainer 会把直接子节点撑满宽度；外面套一层 HBox 居中，
        // 这样列数不足 5 个（或窗口更宽）时网格仍然居中而不是贴左。
        var scrollContent = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scroll.AddChild(scrollContent);

        var gridRow = new HBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.Center,
        };
        scrollContent.AddChild(gridRow);

        var grid = new GridContainer
        {
            Columns = 5,
        };
        grid.AddThemeConstantOverride("h_separation", 10);
        grid.AddThemeConstantOverride("v_separation", 10);
        gridRow.AddChild(grid);

        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", 12);
        column.AddChild(footer);

        footer.AddChild(status);

        var close = new Button { Text = L.T("关闭", "Close", "閉じる", "닫기"), CustomMinimumSize = new Vector2(160f, 46f) };
        close.AddThemeFontSizeOverride("font_size", 20);
        close.AddThemeStyleboxOverride("normal", MakeBox(new Color("1b1814"), PanelBorder, 2, 8));
        close.AddThemeStyleboxOverride("hover", MakeBox(new Color("2a251c"), new Color("e0bb61"), 2, 8));
        close.AddThemeStyleboxOverride("pressed", MakeBox(new Color("0f0d0a"), new Color("e0bb61"), 2, 8));
        close.Pressed += () => root.QueueFreeSafely();
        footer.AddChild(close);

        var refreshers = new List<Action>();
        var characterTiles = new List<(Control Tile, bool IsVanilla, Action Refresh)>();
        var ancientTiles = new List<(Control Tile, AncientGroup Group, Action Refresh)>();

        // 左侧分组按钮：角色页用前 3 个（全部/原版/Mod），先古页用 5 个（全部/第1幕/第2幕/第3幕/其他）。
        var groupButtons = new List<Button>();
        for (var i = 0; i < 5; i++)
        {
            var index = i;
            var groupButton = new Button
            {
                CustomMinimumSize = new Vector2(150f, 42f),
                FocusMode = Control.FocusModeEnum.All,
                MouseDefaultCursorShape = Control.CursorShape.PointingHand,
                Alignment = HorizontalAlignment.Left,
            };
            groupButton.AddThemeFontSizeOverride("font_size", 19);
            groupButton.Pressed += () =>
            {
                if (currentTab == Tab.Characters)
                {
                    charGroup = (CharacterGroup)index;
                }
                else
                {
                    ancientGroup = index == 0 ? null : (AncientGroup?)(index - 1);
                }

                RefreshView();
            };
            sidebar.AddChild(groupButton);
            groupButtons.Add(groupButton);
        }

        foreach (var character in characters)
        {
            var (tile, refresh) = BuildTile(screen, character, isOwner, status);
            grid.AddChild(tile);
            var isVanilla = IsVanillaCharacter(character);
            characterTiles.Add((tile, isVanilla, refresh));
            refreshers.Add(refresh);
        }

        foreach (var info in ancients)
        {
            var (tile, refresh) = BuildAncientTile(screen, info.Ancient, isOwner, status);
            grid.AddChild(tile);
            ancientTiles.Add((tile, info.Group, refresh));
            refreshers.Add(refresh);
        }

        void UpdateHint()
        {
            if (!isOwner)
            {
                hint.Text = L.T("仅房主可以修改禁用池，这里显示房主当前的设置。",
                    "Only the host can edit the ban pool. This shows the host's current settings.",
                    "禁止プールを変更できるのはホストのみです。ここにはホストの現在の設定が表示されます。",
                    "호스트만 금지 풀을 수정할 수 있습니다. 여기에는 호스트의 현재 설정이 표시됩니다.");
                return;
            }

            if (currentTab == Tab.Ancients)
            {
                hint.Text = L.T("点击先古之民图标切换禁用状态。每一幕至少要保留 1 名可用先古之民（达弗等共享先古不计入）；每日挑战不应用禁用。",
                    "Click an ancient to toggle. Every act must keep at least 1 available ancient (shared ones like Darv do not count). Daily runs ignore bans.",
                    "先古の民アイコンをクリックして禁止を切り替えます。各幕には利用可能な先古の民が最低 1 名必要です（ダーヴなど共有の先古は含みません）。デイリーチャレンジでは適用されません。",
                    "선고의 민 아이콘을 클릭해 금지를 전환합니다. 각 막에는 사용 가능한 선고의 민이 최소 1명 남아야 합니다(다르브 등 공유 선고는 제외). 일일 도전에는 적용되지 않습니다.");
                return;
            }

            hint.Text = BanState.FilterCharacterCards
                ? L.T($"点击角色图标切换禁用状态。被禁用角色的卡牌不会出现在卡牌奖励、商店、事件与遗物效果中；至少要保留 {MinEnabledCharacters} 名可用角色。",
                    $"Click a character to toggle. Banned characters' cards will not appear in rewards, shops, events or relic effects. At least {MinEnabledCharacters} characters must stay enabled.",
                    $"キャラクターアイコンをクリックして禁止を切り替えます。禁止したキャラのカードはカード報酬・ショップ・イベント・レリック効果に出現しません。最低 {MinEnabledCharacters} 名のキャラクターを有効にしておく必要があります。",
                    $"캐릭터 아이콘을 클릭해 금지를 전환합니다. 금지된 캐릭터의 카드는 카드 보상, 상점, 이벤트, 유물 효과에 나오지 않습니다. 최소 {MinEnabledCharacters}명의 캐릭터를 활성 상태로 유지해야 합니다.")
                : L.T($"点击角色图标切换禁用状态。当前已关闭“局内屏蔽卡牌”：只禁止选这些角色，他们的卡牌仍会出现；至少要保留 {MinEnabledCharacters} 名可用角色。",
                    $"Click a character to toggle. Card hiding is off: these characters cannot be picked, but their cards still appear. At least {MinEnabledCharacters} characters must stay enabled.",
                    $"キャラクターアイコンをクリックして禁止を切り替えます。現在「カード非表示」はオフです。これらのキャラクターは選択できませんが、カードは出現します。最低 {MinEnabledCharacters} 名のキャラクターを有効にしておく必要があります。",
                    $"캐릭터 아이콘을 클릭해 금지를 전환합니다. 현재 '카드 숨기기'가 꺼져 있습니다. 이 캐릭터들은 선택할 수 없지만 카드는 나옵니다. 최소 {MinEnabledCharacters}명의 캐릭터를 활성 상태로 유지해야 합니다.");
        }

        void RefreshSidebar()
        {
            var charTab = currentTab == Tab.Characters;
            var labels = charTab
                ? new[]
                {
                    L.T("全部", "All", "すべて", "전체"),
                    L.T("原版", "Vanilla", "オリジナル", "오리지널"),
                    "Mod",
                }
                : new[]
                {
                    L.T("全部", "All", "すべて", "전체"),
                    L.T("第1幕", "Act 1", "第1幕", "1막"),
                    L.T("第2幕", "Act 2", "第2幕", "2막"),
                    L.T("第3幕", "Act 3", "第3幕", "3막"),
                    L.T("其他", "Other", "その他", "기타"),
                };

            for (var i = 0; i < groupButtons.Count; i++)
            {
                var button = groupButtons[i];
                button.Visible = i < labels.Length;
                if (!button.Visible)
                {
                    continue;
                }

                button.Text = labels[i];
                var selected = charTab
                    ? (int)charGroup == i
                    : (ancientGroup.HasValue ? (int)ancientGroup.Value + 1 == i : i == 0);
                ApplySidebarStyle(button, selected);
            }
        }

        void RefreshView()
        {
            RefreshSidebar();
            UpdateHint();
            StyleTab(charTab, currentTab == Tab.Characters);
            StyleTab(ancientTab, currentTab == Tab.Ancients);
            toggle.Visible = currentTab == Tab.Characters;

            foreach (var item in characterTiles)
            {
                var inTab = currentTab == Tab.Characters;
                var inGroup = charGroup switch
                {
                    CharacterGroup.Vanilla => item.IsVanilla,
                    CharacterGroup.Mod => !item.IsVanilla,
                    _ => true,
                };
                item.Tile.Visible = inTab && inGroup;
            }

            foreach (var item in ancientTiles)
            {
                var inTab = currentTab == Tab.Ancients;
                var inGroup = !ancientGroup.HasValue || item.Group == ancientGroup.Value;
                item.Tile.Visible = inTab && inGroup;
            }
        }

        void RefreshAll()
        {
            RefreshView();
            foreach (var refresh in refreshers)
            {
                refresh();
            }

            // 客户端收到房主同步时，勾选框跟着变，但不触发本地的写盘/广播。
            if (toggle.ButtonPressed != BanState.FilterCharacterCards)
            {
                toggle.SetPressedNoSignal(BanState.FilterCharacterCards);
            }
        }

        charTab.Pressed += () =>
        {
            if (currentTab == Tab.Characters)
            {
                return;
            }

            currentTab = Tab.Characters;
            RefreshView();
        };

        ancientTab.Pressed += () =>
        {
            if (currentTab == Tab.Ancients)
            {
                return;
            }

            currentTab = Tab.Ancients;
            RefreshView();
        };

        RefreshAll();

        // 客户端收到房主同步、或任意一端名单变化时，页内状态跟着刷新。
        BanState.Changed += RefreshAll;
        root.TreeExiting += () => BanState.Changed -= RefreshAll;

        // 点到遮罩（面板之外）也能关闭。
        dim.GuiInput += (InputEvent e) =>
        {
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
            {
                root.QueueFreeSafely();
            }
        };

        // 直接挂在选人界面上，压过所有同级 UI。
        root.ZIndex = 1000;
        screen.AddChildSafely(root);
        close.GrabFocus();
        Entry.Logger.Info(
            $"[PoolPageUi] Ban pool page opened: {characters.Count} character(s), {ancients.Count} ancient(s), owner={isOwner}.");
    }

    private static (Control Tile, Action Refresh) BuildTile(
        NCharacterSelectScreen screen,
        CharacterModel character,
        bool isOwner,
        Label status)
    {
        var title = SafeTitle(character);
        var tile = new PanelContainer { CustomMinimumSize = new Vector2(168f, 200f) };
        tile.AddThemeStyleboxOverride("panel", MakeBox(TileBg, TileBorder, 1, 8));

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 4);
        tile.AddChild(column);

        Texture2D? texture = null;
        try
        {
            texture = character.CharacterSelectIcon;
        }
        catch (Exception ex)
        {
            Entry.Logger.Info($"[PoolPageUi] Failed to load character icon {character.Id.Entry}: {ex.Message}");
        }

        var icon = MakeIconButton(texture, isOwner, title, new Vector2(152f, 124f));
        column.AddChild(icon);

        var name = new Label
        {
            Text = title,
            HorizontalAlignment = HorizontalAlignment.Center,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        name.AddThemeFontSizeOverride("font_size", 18);
        name.AddThemeColorOverride("font_color", new Color("e8dcc0"));
        column.AddChild(name);

        var state = new Label
        {
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        state.AddThemeFontSizeOverride("font_size", 17);
        state.AddThemeColorOverride("font_color", Danger);
        column.AddChild(state);

        void Refresh()
        {
            var banned = BanState.IsBannedCharacter(character);
            state.Text = banned ? L.T("已禁用", "BANNED", "禁止", "금지") : " ";
            icon.Modulate = banned ? new Color(1f, 0.45f, 0.45f, 0.75f) : Colors.White;
            tile.Modulate = banned ? new Color(1f, 1f, 1f, 0.85f) : Colors.White;
        }

        icon.Pressed += () =>
        {
            if (!isOwner)
            {
                return;
            }

            Toggle(screen, character, status);
        };

        Refresh();
        return (tile, Refresh);
    }

    private static (Control Tile, Action Refresh) BuildAncientTile(
        NCharacterSelectScreen screen,
        AncientEventModel ancient,
        bool isOwner,
        Label status)
    {
        var title = SafeAncientTitle(ancient);

        var tile = new PanelContainer { CustomMinimumSize = new Vector2(168f, 200f) };
        tile.AddThemeStyleboxOverride("panel", MakeBox(TileBg, TileBorder, 1, 8));

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 4);
        tile.AddChild(column);

        Texture2D? texture = null;
        try
        {
            texture = ancient.MapIcon;
        }
        catch (Exception ex)
        {
            Entry.Logger.Info($"[PoolPageUi] Failed to load ancient icon {ancient.Id.Entry}: {ex.Message}");
        }

        var icon = MakeIconButton(texture, isOwner, title, new Vector2(152f, 124f));
        column.AddChild(icon);

        var name = new Label
        {
            Text = title,
            HorizontalAlignment = HorizontalAlignment.Center,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        name.AddThemeFontSizeOverride("font_size", 18);
        name.AddThemeColorOverride("font_color", new Color("e8dcc0"));
        column.AddChild(name);

        var state = new Label
        {
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        state.AddThemeFontSizeOverride("font_size", 17);
        state.AddThemeColorOverride("font_color", Danger);
        column.AddChild(state);

        void Refresh()
        {
            var banned = BanState.IsBannedAncient(ancient);
            state.Text = banned ? L.T("已禁用", "BANNED", "禁止", "금지") : " ";
            icon.Modulate = banned ? new Color(1f, 0.45f, 0.45f, 0.75f) : Colors.White;
            tile.Modulate = banned ? new Color(1f, 1f, 1f, 0.85f) : Colors.White;
        }

        icon.Pressed += () =>
        {
            if (!isOwner)
            {
                return;
            }

            ToggleAncient(screen, ancient, title, status);
        };

        Refresh();
        return (tile, Refresh);
    }

    private static void Toggle(NCharacterSelectScreen screen, CharacterModel character, Label status)
    {
        var title = SafeTitle(character);
        var nowBanned = !BanState.IsBannedCharacter(character);

        if (nowBanned)
        {
            // 万花筒取"其他角色"的池，其他角色少于三名时每次奖励的可选张数会变少。
            var remaining = BanFilter.GetPlayableCharacters()
                .Count(c => c.Id.Entry != character.Id.Entry && !BanState.IsBannedCharacter(c));
            if (remaining < MinEnabledCharacters)
            {
                status.Text = L.T($"至少要保留 {MinEnabledCharacters} 名可用角色（万花筒会从其他三名角色取牌）。",
                    $"At least {MinEnabledCharacters} characters must stay enabled (Kaleidoscope draws from the other three).",
                    $"最低 {MinEnabledCharacters} 名のキャラクターを有効にしておく必要があります（万華鏡は他の 3 名のキャラからカードを取ります）。",
                    $"최소 {MinEnabledCharacters}명의 캐릭터를 활성 상태로 유지해야 합니다 (만화경은 다른 세 캐릭터의 카드를 가져옵니다).");
                return;
            }
        }

        if (!BanState.SetBanned(BanCategory.Character, character.Id.Entry, nowBanned))
        {
            return;
        }

        // 只有房主/单人能进到这里（客户端按钮是 Disabled 的），所以可以安全落盘。
        BanState.Save();
        BanSync.Broadcast(screen.Lobby);

        // 文案必须跟着「局内屏蔽卡牌」开关走：开关关闭时只禁选角色，不能再承诺"牌不会出现"。
        status.Text = nowBanned
            ? BanState.FilterCharacterCards
                ? L.T($"已禁用 {title}：它的牌不会再出现在局内。", $"{title} is banned; its cards will no longer appear.",
                    $"{title} を禁止しました。カードはゲーム中に出現しなくなります。",
                    $"{title} 금지됨: 카드가 게임 중 더 이상 나오지 않습니다.")
                : L.T($"已禁用 {title}：它不能被选择，但牌仍会出现。",
                    $"{title} is banned: it can't be picked, but its cards still appear.",
                    $"{title} を禁止しました。選択はできませんが、カードは出現します。",
                    $"{title} 금지됨: 선택할 수 없지만 카드는 계속 나옵니다.")
            : L.T($"已解除禁用 {title}。", $"{title} is enabled again.",
                $"{title} の禁止を解除しました。",
                $"{title} 금지가 해제되었습니다.");

        Entry.Logger.Info($"[Pool] Character {character.Id.Entry} -> {(nowBanned ? "banned" : "allowed")}");
    }

    private static void ToggleAncient(
        NCharacterSelectScreen screen,
        AncientEventModel ancient,
        string title,
        Label status)
    {
        var entry = ancient.Id.Entry;
        var nowBanned = !BanState.IsBanned(BanCategory.Ancient, entry);

        if (nowBanned && !AncientCatalog.CanBan(entry, BanState.GetBanned(BanCategory.Ancient)))
        {
            status.Text = L.T("每一幕至少要保留 1 名可用先古之民（达弗等共享先古不计入）。",
                "Every act must keep at least 1 available ancient (shared ones like Darv do not count).",
                "各幕には利用可能な先古の民が最低 1 名必要です（ダーヴなど共有の先古は含みません）。",
                "각 막에는 사용 가능한 선고의 민이 최소 1명 남아야 합니다(다르브 등 공유 선고는 제외).");
            return;
        }

        if (!BanState.SetBanned(BanCategory.Ancient, entry, nowBanned))
        {
            return;
        }

        BanState.Save();
        BanSync.Broadcast(screen.Lobby);

        status.Text = nowBanned
            ? L.T($"已禁用先古之民 {title}：对应幕不会再出现这位先古。", $"{title} is banned; that ancient will no longer appear.",
                $"先古の民 {title} を禁止しました。この先古は出現しなくなります。",
                $"선고의 민 {title} 금지됨: 해당 선고는 더 이상 나타나지 않습니다.")
            : L.T($"已解除禁用先古之民 {title}。", $"{title} is enabled again.",
                $"先古の民 {title} の禁止を解除しました。",
                $"선고의 민 {title} 금지가 해제되었습니다.");

        Entry.Logger.Info($"[Pool] Ancient {entry} -> {(nowBanned ? "banned" : "allowed")}");
    }

    // ------------------------------------------------------------------ 工具

    public static bool IsOwner(NCharacterSelectScreen screen)
    {
        var service = screen.Lobby?.NetService;
        return service == null || service.Type != NetGameType.Client;
    }

    private static List<CharacterModel> GetCharacters(NCharacterSelectScreen screen)
    {
        var container = screen.GetNodeOrNull<Control>(ButtonContainerPath);
        if (container == null)
        {
            return [];
        }

        return container.GetChildren()
            .OfType<NCharacterSelectButton>()
            .Where(static b => !b.IsRandom && b.Character != null)
            .Select(static b => b.Character)
            .ToList();
    }

    /// <summary>原版角色都在游戏主程序集 sts2 里，模组角色在各自模组程序集里。</summary>
    private static bool IsVanillaCharacter(CharacterModel character)
    {
        try
        {
            return character.GetType().Assembly == typeof(CharacterModel).Assembly;
        }
        catch
        {
            return false;
        }
    }

    private static string SafeTitle(CharacterModel character)
    {
        try
        {
            return new MegaCrit.Sts2.Core.Localization.LocString("characters", character.CharacterSelectTitle).GetFormattedText();
        }
        catch
        {
            return character.Id.Entry;
        }
    }

    private static string SafeAncientTitle(AncientEventModel ancient)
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
    /// 生成图标按钮：图像放在按钮内部的 TextureRect 里做 KeepAspectCentered，
    /// 不依赖 Button 自带的图标排版（默认贴左，竖版头像会明显偏在一边）。
    /// </summary>
    private static Button MakeIconButton(Texture2D? texture, bool isOwner, string tooltip, Vector2 size)
    {
        var button = new Button
        {
            CustomMinimumSize = size,
            Disabled = !isOwner,
            MouseDefaultCursorShape = isOwner ? Control.CursorShape.PointingHand : Control.CursorShape.Arrow,
            TooltipText = tooltip,
        };
        button.AddThemeStyleboxOverride("normal", MakeBox(new Color("0b0a08"), new Color("2a251c"), 1, 6));
        button.AddThemeStyleboxOverride("hover", MakeBox(new Color("171310"), new Color("c8a24a"), 1, 6));
        button.AddThemeStyleboxOverride("pressed", MakeBox(new Color("0b0a08"), new Color("e0bb61"), 2, 6));

        if (texture != null)
        {
            var image = new TextureRect
            {
                Texture = texture,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                // 鼠标事件穿透给按钮，点击仍然触发 Pressed。
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            image.AnchorLeft = 0f;
            image.AnchorTop = 0f;
            image.AnchorRight = 1f;
            image.AnchorBottom = 1f;
            image.OffsetLeft = 2f;
            image.OffsetTop = 2f;
            image.OffsetRight = -2f;
            image.OffsetBottom = -2f;
            button.AddChild(image);
        }

        return button;
    }

    private static Button MakeTabButton(string text)
    {
        var button = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(150f, 42f),
            FocusMode = Control.FocusModeEnum.All,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        button.AddThemeFontSizeOverride("font_size", 21);
        return button;
    }

    private static void StyleTab(Button button, bool selected)
    {
        var bg = selected ? SelectedBg : new Color("1b1814");
        var border = selected ? new Color("e0bb61") : PanelBorder;
        button.AddThemeColorOverride("font_color", selected ? SelectedText : new Color("d8ccb2"));
        button.AddThemeStyleboxOverride("normal", MakeBox(bg, border, selected ? 2 : 1, 8));
        button.AddThemeStyleboxOverride("hover", MakeBox(new Color("2a251c"), new Color("e0bb61"), 2, 8));
        button.AddThemeStyleboxOverride("pressed", MakeBox(new Color("0f0d0a"), new Color("e0bb61"), 2, 8));
        button.AddThemeStyleboxOverride("focus", MakeBox(bg, new Color("e0bb61"), 2, 8));
    }

    private static void ApplySidebarStyle(Button button, bool selected)
    {
        var bg = selected ? SelectedBg : new Color("1b1814");
        var border = selected ? new Color("e0bb61") : TileBorder;
        button.AddThemeColorOverride("font_color", selected ? SelectedText : new Color("d8ccb2"));
        button.AddThemeStyleboxOverride("normal", MakeBox(bg, border, selected ? 2 : 1, 6));
        button.AddThemeStyleboxOverride("hover", MakeBox(new Color("2a251c"), new Color("c8a24a"), 1, 6));
        button.AddThemeStyleboxOverride("pressed", MakeBox(new Color("0f0d0a"), new Color("e0bb61"), 2, 6));
        button.AddThemeStyleboxOverride("focus", MakeBox(bg, new Color("e0bb61"), 2, 6));
    }

    private static void FillParent(Control control)
    {
        control.AnchorLeft = 0f;
        control.AnchorTop = 0f;
        control.AnchorRight = 1f;
        control.AnchorBottom = 1f;
        control.OffsetLeft = 0f;
        control.OffsetTop = 0f;
        control.OffsetRight = 0f;
        control.OffsetBottom = 0f;
    }

    private static StyleBoxFlat MakeBox(Color background, Color border, int borderWidth, int radius)
    {
        var box = new StyleBoxFlat
        {
            BgColor = background,
            BorderColor = border,
        };
        box.SetBorderWidthAll(borderWidth);
        box.SetCornerRadiusAll(radius);
        box.SetContentMarginAll(8f);
        return box;
    }
}
