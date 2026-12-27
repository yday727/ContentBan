# ContentBan 内容禁用

给《杀戮尖塔 2》（Slay the Spire 2）的角色选择界面加一个「禁用池」页面：房主可以禁用一名或多名角色与先古之民，被禁角色不能被选中，随机角色也不会落到它身上，它的卡牌不再出现在商店、卡牌奖励、事件与遗物/药水效果里；被禁先古之民不会再出现在对应幕。

- 模组类型：纯 C# 模组（只有 DLL，无 PCK，不需要前置框架）
- 支持游戏版本：`0.111.1` / `0.114.0` / `0.115.0`
- 依赖：无

## 更新记录

### v1.1.1（2026-12-27）

- 修复：随机/轮换角色抽到被禁角色时的替换此前只看角色 ID 和玩家 ID，同一玩家每局都会落到同一个替换角色；现改为按「种子 + 被禁角色 + 玩家 ID」确定性替换，不同种子会换到不同可用角色，联机两端结果仍一致。

### v1.1.0（2026-12-19）

- 新增「先古之民」禁用：原「角色池」改为「禁用池」，顶部为「角色 / 先古之民」页签，左侧为分组筛选。
- 先古按幕保底：每一幕的专属先古至少保留 1 名可用；共享先古（如达弗）可单独禁用，不计入任何一幕的保底名额，归入「其他」；模组追加的先古与第4幕及以后的先古自动归入对应幕或「其他」，同样按所在幕保底。
- 先古被禁时自动替换：该幕随机到被禁先古时，从该幕剩余可用先古中按「种子 + 被禁先古 + 幕」确定性选一位替换，同一局联机两端结果一致，不破坏原版随机数序列。
- 名单同步协议升级到 v3，同步与确认报文包含先古名单；存档新增 `ancients` 字段，读档时会裁剪违反每幕保底的手改存档。
- 界面与文案：禁用池UI美化；精简先古相关提示；顶栏禁用名单不再提示已不存在的角色/先古。

## 功能

| 功能 | 说明 |
|---|---|
| 禁选角色 | 选人界面里被禁角色按钮变红、带锁图标、不可点击；当前选中的角色被禁时自动切到首个可用角色 |
| 禁选先古之民 | 禁用池「先古之民」页签按幕禁用；每一幕至少保留 1 名专属先古可用，共享先古（如达弗）可单独禁用且不计入保底；模组追加先古自动按所属幕分组 |
| 先古替换 | 该幕随机到被禁先古时，从同幕可用先古中按种子确定性替换，单机与联机两端一致 |
| 随机角色 | 随机/轮换角色落到被禁角色时，按 `(种子, 角色ID, 玩家ID)` 确定性替换为可用角色，主机与客户端结果一致 |
| 局内屏蔽卡牌 | 开关控制：开启后被禁角色的卡牌不再进入卡池；关闭则只禁选角色，奖励池与跨角色效果回到原版 |
| 跨角色取牌 | 万花筒、海玻璃、色彩哲学家不会拿到被禁角色的牌池或选项 |
| 角色下限 | 界面与读档都会保证至少 4 名可用角色，避免「从其他角色池取牌」的效果取空 |
| 顶栏指示 | 局内顶栏显示「禁用中」图标，悬浮可看禁用名单与卡牌屏蔽状态 |
| 多人 | 仅房主可设置，其他玩家只读；名单随房间同步 |

## 安装

1. 关闭游戏。
2. 把仓库里的 `ContentBan.dll` 与 `ContentBan.json` 放进 `<游戏目录>\mods\ContentBan\`。
3. 启动游戏，在模组列表中确认 `ContentBan` 已启用。

Steam 版游戏目录通常是 `...\steamapps\common\Slay the Spire 2`。仓库不含编译产物，请自行构建（见下文）。

## 使用

- 在角色选择界面点顶部的「禁用池」按钮打开页面；顶部切换「角色 / 先古之民」页签，点卡片切换禁用状态。
- 页面内的「局内屏蔽被禁角色的卡牌」开关决定是否同时过滤卡牌与跨角色效果。
- 单人随时可改；多人只有房主能改，客户端看到的是房主的名单。

## 多人联机

- 双方必须安装**同一版本**的本模组。自定义网络消息的 ID 由两端模组集合决定，集合不一致时同步会被拒绝。
- 为防止 checksum 分叉，只有「房主与所有已连接客户端确认使用同一份名单」后禁用才会生效；任一侧没对齐就两端都不生效。房主等待超过 20 秒只会在日志告警一次，本局禁用仍不生效。
- 建议房主在开房前设置好名单。客户端在房间内看到的名单属于房主，不会写入自己的存档，退出联机后恢复本地名单。

## 存档位置

| 游戏版本 | 位置 |
|---|---|
| 0.115.0 及以上 | 官方 `ModStorage`：`user://<平台>/<账号ID>/mod_data/contentban/data/bans.json` |
| 0.111.1 / 0.114.0 | `user://mods/ContentBan/bans.json`（`%AppData%\SlayTheSpire2\mods\ContentBan\bans.json`） |

首次在 0.115.0 启动时，若官方位置还没有名单而旧文件存在，会自动迁移一次。官方位置已有可读名单后，旧文件会在下次启动时删除，空出来的旧目录一并清掉；官方那份缺失或解析不出来则保留旧文件，下次启动重试。

## 构建

需要 .NET SDK 9.0，以及游戏自带的 `sts2.dll`、`0Harmony.dll`、`GodotSharp.dll`。

```powershell
dotnet build ContentBan.csproj -c Release -p:Sts2Dir="<游戏目录>"
```

`Sts2DataDir` 默认取 `<游戏目录>\data_sts2_windows_x86_64`；程序集放在别处时可直接指定：

```powershell
dotnet build ContentBan.csproj -c Release -p:Sts2DataDir="<含 sts2.dll 的目录>"
```

产物为 `bin\Release\net9.0\ContentBan.dll`，连同 `ContentBan.json` 一起放进 `<游戏目录>\mods\ContentBan\` 即可。

## 兼容性

| 游戏版本 | 状态        |
|---|-----------|
| 0.111.1 | 编译通过，实机验证通过 |
| 0.114.0 | 编译通过，实机验证通过 |
| 0.115.0 | 编译通过，实机验证通过 |

同一份源码按不同版本的参照程序集分别编译。补丁挂点凡是两版签名不同的，一律在运行时按参数/名称定位，不会因版本差异静默失效。

## 已知限制

- 当前只开放「角色」与「先古之民」类别。卡牌、遗物、药水、事件、遭遇的过滤层已接好，但还没有对应页面；怪物类别仅有枚举值。
- Blitz 模式使用独立的选人界面，那里没有禁用入口，也不拦截选人；卡池过滤与随机替换仍然生效。
- 每日挑战与 Boss 不应用禁用；先古之民按幕禁用，每幕至少保留 1 名可用先古。
- 被禁角色如果没安装，卡池无法推导，过滤会跳过。
- 色彩哲学家只支持内置职业池，模组角色不会成为它的选项；可用内置职业过少时该事件不出现，避免 0 选项的死界面。
- 读档不回溯已经生成的事件/遭遇列表。
- UI 用 Godot 基础控件按代码搭建，风格接近原生但不完全一致。

## TODO

- [ ] 卡牌类别页面：按角色池、稀有度分组并支持搜索
- [ ] 遗物、药水类别页面
- [ ] 事件、遭遇类别页面，并保证每个 Act 事件数量够用、精英节点至少留一场遭遇
- [ ] 怪物类别接线

## 项目结构

```
ContentBan.csproj        工程文件（引用游戏程序集，无第三方依赖）
ContentBan.json          模组清单
Scripts/Entry.cs         入口：读配置、打补丁
Scripts/Core/            名单状态、过滤、对外 API、运行作用域、官方存储接入
Scripts/Net/             名单快照 / 请求 / 确认报文与同步逻辑
Scripts/Patches/         Harmony 补丁（选人、角色落定、卡池、事件、顶栏）
Scripts/UI/              选人界面内嵌页面、局内顶栏图标
Scripts/Localization/    中/日/韩/英文案
```

## 反馈

遇到问题请开 Issue，描述问题并附上游戏日志（`%AppData%\SlayTheSpire2\logs\godot.log` 中搜 `[ContentBan]`、`[BanSync]`）与游戏版本号。日志开头 `Important Environment Variables` 一段由游戏本体输出，含本机 `PATH`、盘符和用户名，贴之前请先删掉。

## License

[MIT](LICENSE)

---

## English

ContentBan adds a ban page to the character select screen. The host can ban characters and ancients: banned characters cannot be picked or rolled at random, and their cards no longer show up in shops, card rewards, events, or relic and potion effects; banned ancients no longer appear in their acts. In multiplayer only the host can edit the list; other players see it read-only.

## Changelog

### v1.1.1 (2026-12-27)

- Fix: when a random/rotating roll landed on a banned character, the replacement was chosen from character ID + player ID only, so the same player always ended on the same replacement character; it now hashes run seed + banned character + player ID, so different seeds can pick different allowed characters while both ends in multiplayer still agree.

### v1.1.0 (2026-12-19)

- Ancient banning: the pool page is now a "Ban Pool" with Characters / Ancients tabs and left-side group filters.
- Per-act floor: every act keeps at least 1 available act-specific ancient. Shared ancients (e.g. Darv) can be banned individually without counting toward any act's floor and are grouped under Other; modded or act-4+ ancients are grouped by their act (or Other) and still keep their own act's floor.
- Banned ancient replacement: if an act rolls a banned ancient, it is swapped for a deterministic choice among that act's remaining allowed ancients based on run seed + banned ancient + act, so both ends agree in multiplayer without disturbing vanilla RNG order.
- Ban-list sync protocol bumped to v3 (characters + ancients); saves add an `ancients` field and enforce per-act floors on load.
- UI: ban pool UI polish; shorter ancient hints; the top-bar list no longer reports missing entries.

**Install:** put `ContentBan.dll` and `ContentBan.json` into `<game dir>\mods\ContentBan\` and enable the mod in game.

**Build:** `dotnet build ContentBan.csproj -c Release -p:Sts2Dir="<game dir>"` (needs .NET SDK 9.0).

**Supported game versions:** 0.111.1, 0.114.0, 0.115.0. Multiplayer requires the same mod version on both ends; bans only take effect once the host and every connected client agree on the same list.

**Limitations:** only the character and ancient categories have a UI so far; cards, relics, potions, events and encounters are wired up but hidden. Daily runs and bosses are never affected; ancients are banned per act with at least 1 available ancient kept per act. The Blitz character screen has no ban entry point.

**Roadmap:** UI pages for cards (grouped by character pool and rarity, with search), relics and potions, and events and encounters (keeping enough events per act and at least one elite encounter); monster banning.

**Issues:** please describe the problem and attach your game log (`%AppData%\SlayTheSpire2\logs\godot.log`, search `[ContentBan]` and `[BanSync]`) plus your game version. The `Important Environment Variables` block at the top is printed by the game and contains local paths — remove it before posting.

Licensed under the [MIT License](LICENSE).
