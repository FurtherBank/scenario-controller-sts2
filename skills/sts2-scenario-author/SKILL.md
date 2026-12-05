---
name: sts2-scenario-author
description: >-
  将玩家的《杀戮尖塔 2》单局定制想法（无论是高层套路/爽局/实验意图，还是精细到节点的逐层要求）转化为经校验的独立 JSON 剧本，默认新增保存至游戏 `scenarios/` 剧本库供主菜单「剧本模式」点选开局。
  适用于设计或修改二代剧本、计算种子真实三幕地图、查证卡牌/遗物/药水/事件效果、配置节点改型与随机队列，或检索二代合法模型 ID 时使用。
---

# 《杀戮尖塔 2》剧本编辑指南

## 适用前提与权威来源

本 Skill 服务于 `scenario-controller-sts2` 仓库（路径：`/Users/a1111/Desktop/ai-workspace/scenario-controller-sts2`）。严禁凭一代记忆或中文名臆测二代效果、字段或模型 ID，一律以以下权威来源为准：

- **结构契约**：`/Users/a1111/Desktop/ai-workspace/scenario-controller-sts2/schema/scenario.schema.json`
- **全量模型词表与离线校验脚本**：
  - 词表：`/Users/a1111/Desktop/ai-workspace/scenario-controller-sts2/skills/sts2-scenario-author/references/catalog.json`
  - 查词/校验脚本：`/Users/a1111/Desktop/ai-workspace/scenario-controller-sts2/skills/sts2-scenario-author/scripts/validate_scenario.py`
- **效果查证主源（本机离线导出，覆盖游戏 v0.114.0 全量内容）**：
  - `/Users/a1111/Desktop/ai-workspace/scenario-controller-sts2/skills/sts2-scenario-author/references/effects/cards.md`（718 张卡牌：费用、升级变化、关键词与效果）
  - `/Users/a1111/Desktop/ai-workspace/scenario-controller-sts2/skills/sts2-scenario-author/references/effects/relics.md`（316 个遗物：稀有度、商店参考价与效果）
  - `/Users/a1111/Desktop/ai-workspace/scenario-controller-sts2/skills/sts2-scenario-author/references/effects/potions.md`（69 瓶药水：稀有度、使用时机与效果）
  - `/Users/a1111/Desktop/ai-workspace/scenario-controller-sts2/skills/sts2-scenario-author/references/effects/events.md`（62 个事件：合法幕次与各阶段选项效果）
  - 同目录 `effects.json` 为全量结构化副本（由仓库 `tools/ScenarioModelDumper` + `tools/export_effects.py` 从本机 `sts2.dll` 与 `Slay the Spire 2.pck` 导出）。
- **效果查证补充源（按需联网）**：仅当本地原始文案不足以判断复杂隐藏交互、事件隐藏后果或 Boss 行动模式时，再调用 `$agent-browser` 打开 [杀戮尖塔 2 灰机 Wiki](https://sts2.huijiwiki.com/wiki/%E9%A6%96%E9%A1%B5) 定向核实具体 1~2 个词条（站点有 Cloudflare 质询，不可用普通爬虫批量抓）。
- **种子真实三幕地图计算**：
  - **单命令离线计算（Agent 优先使用）**：在仓库根目录执行（与游戏内 `sts2-sim` 引擎 100% 一致；勿使用旧版 `tools/ScenarioMapExporter`）：
    ```bash
    dotnet run --project tools/map-editor/map-editor.csproj -- --dump-map <SEED> <ASCENSION:0-10> --output /tmp/sts2-map.json
    ```
    若环境中 `dotnet` 不在默认 PATH，可先检查 `$HOME/.dotnet-arm64/dotnet`。
  - **可视化编排台（供人类微调）**：`dotnet run --project tools/map-editor/map-editor.csproj --urls http://127.0.0.1:5179`（同时暴露 `/api/map?seed=<SEED>&ascension=<0-10>` 与 `/api/catalog`）。
- **游戏运行时路径**：
  - macOS 剧本库目录（默认落盘位置）：`~/Library/Application Support/SlayTheSpire2/ScenarioController/scenarios/`
  - macOS Mod 内部激活副本：`~/Library/Application Support/SlayTheSpire2/ScenarioController/scenarios/active.json`
  - macOS 运行状态文件：`~/Library/Application Support/SlayTheSpire2/ScenarioController/state.json`
  - Windows 对应目录：`%APPDATA%/SlayTheSpire2/ScenarioController/scenarios/`（激活副本为 `scenarios/active.json`，状态文件为上一级 `ScenarioController/state.json`）

## 认知推进总览

编写剧本不是机械填满字段表，而是沿着五步不可跳过的状态转换，把玩家的游玩期待收敛为游戏内按预期演进的对局：

```mermaid
flowchart LR
  N1[收敛定制意图与开局锚点] --> N2[计算种子地图并形成设计蓝图与随机骨架]
  N2 --> N3[核实权威 ID 并装配完整槽位]
  N3 --> N4[静态校验与运行时保真审校]
  N4 --> N5[写入独立剧本并完成实局验收]
  N2 -. 种子路线不满足 .-> N1
  N3 -. 分池或幕次冲突 .-> N2
  N4 -. 校验报错或保真缺口 .-> N3
  N5 -. 实局偏离预期 .-> N2
```

核心原则：**只覆写玩家真正关心的节点与槽位**；未填写的节点、数组中的 `null` 占位、或超出队列长度的后续触发，都会在运行时自动回退为当前种子的原版随机生成。

## 收敛定制意图与开局锚点

在算地图或写 JSON 之前，先把玩家的想法过三道筛子，避免把不可控机制写进剧本导致静默落空。

### 区分可控与不可控边界

- **直接可控**：地图常规节点改型（小怪/精英/火堆/问号/商店/宝箱互转）、问号房结果子类型、先古之民与 3 槽遗物祝福、三类战斗遭遇、战利品（卡牌奖励槽位、药水三态、精英遗物）、宝箱遗物、商店 13 格固定货架与自定义售价、问号事件替换、事件内部随机抽取（`set.eventRandomization`，指不依赖血量/金币等动态条件、按预设列表依次消费的随机点）、特殊遗物获取时的随机产物（`relicRandomization`，按预设列表依次消费）、全局卡牌变化顺序队列（`transformQueues`）。
- **由游戏原版接管（Mod 不干预）**：事件前置条件（当前血量、金币、已有遗物或牌组构成）、战斗内抽牌与敌人意图随机、局内金币与生命数值修改。若玩家依赖某事件选项（例如需要足够金币或特定遗物），应在路线前面用商店、奖励或宝箱铺垫好条件。
- **Schema 已声明但当前运行时尚未接线（禁止作为承重方案依赖）**：`steps[].branches`（事件选项分支）、`set.secondBoss`（A10 第三幕第二首领覆写）、`set.bossRelics`（旧版兼容字段）。当前 `src/ScenarioEngine.cs` 与 `src/ScenarioHooks.cs` 尚未消费这些字段；遇到此类需求时必须如实说明，并改用主干步骤或其他可运行方案替代。

### 选定寻址模式与开局参数

- **坐标锁定模式**（在 `when` 中按 `act + row + column + roomType` 定位具体地图格）：适合编排完整路线或做**节点改型**（`set.roomType`）的剧本。必须在 JSON 顶层记录 `seed` 与 `ascension`（0~10），使游戏内「剧本模式」与地图编辑器自动回填同一张地图。
- **顺序通配模式**（在 `when` 中按 `act + roomType + visitIndex` 定位本局第 N 次进入同类房间）：适合不锁种子、只想快速测试前几次遭遇/事件/奖励的轻量剧本。注意此模式**不支持**节点改型（`set.roomType`）；凡需改型必须使用坐标锁定模式。

同步确认仅在游戏内「剧本模式」界面选择、**不写入 JSON** 的两项开局参数：目标角色，以及是否开启 **进阶 10 恐惧模式（Dread）**（仅当进阶选为 `10` 时在游戏内勾选生效）。

### 锁定执行策略与验收观察点

默认推荐使用稳健策略：

```json
"policy": {
  "unmatched": "vanilla",
  "conflict": "error",
  "strictIds": true
}
```

- `policy.unmatched: "vanilla"`：未写步骤的房间走原版随机（仅做全图回归测试时才改为 `"error"`）。
- `policy.conflict: "error"`：防止同一节点意外命中多条步骤导致静默覆盖。
- `policy.strictIds: true`：拼错模型 ID 时立刻报错，防止静默失效。

同时列出玩家最关心的 3~5 个**实局验收观察点**（例如“1 幕先古第 2 格给某遗物”“1 幕第 3 行小怪改精英掉某遗物”“第 2 次局外变牌出某卡”），作为交付与验收准绳。

## 计算种子地图并形成设计蓝图与随机骨架

### 上层意图到微观剧本的设计翻译（当玩家未指定逐格配置时）

当玩家只给出高层游玩意图（例如“想玩一把 1 幕就能成型的高爆发消耗防战爽局”或“想测某几个新遗物的上限”）而未指定每一层具体配什么时，**严禁凭空臆测卡牌/遗物效果**，按以下三步完成设计翻译：

1. **拆解 4 个玩法维度并查证本地效果源**：
   - **核心引擎**：先用 `rg` 检索 `references/effects/cards.md` 与 `references/effects/relics.md`，基于真实二代效果挑出 2~4 个最关键的启动件与质变件。
   - **节奏曲线**：判断玩家要“开局即胡爽局”（核心件集中在 1 幕前 5 层）、“渐进成型局”（按 1/2/3 幕分阶段投放）还是“高压检验局”（挑针对性精英/首领，配合进阶 10 恐惧模式）。
   - **标志性名场面**：检索 `references/effects/events.md`，挑出与套路高度契合的事件、特殊遗物或变牌连携。
   - **惊喜感留白**：明确哪些槽位必须锁定才能保住核心体验，哪些战斗与卡牌槽位刻意留 `null` 或不写步骤，保留爬塔原本的随机感。
2. **按「最小承重投放」映射到工具机制**：
   - **开局定调**：用 1 幕先古（`set.ancientSlots`）定基调，前 2~3 层战斗卡牌只锁 1~2 格核心启动卡（其余格填 `null`）；若涉及初始牌转化体验，用顶层 `transformQueues` 承接。
   - **成型与经济闭环**：核心遗物放精英或宝箱；若核心件在商店或后续事件需要金币/血量前置，在路线前段保证对应经济或用商店 `price` 控价；**只在原地图路径缺关键节点（缺商店/问号/火堆）时才使用 `set.roomType` 改型**。
   - **连携补齐（防体验断层）**：只要投放了触发二次随机的遗物（如 `TOY_BOX`、`NEOWS_BONES`）或事件（如 `DOLL_ROOM`、`TINKER_TIME`），主动联动配置 `relicRandomization` / `set.eventRandomization`。
   - **强度检验点**：遭遇战不必每场都改，只挑 1~2 个能检验该套路特色或弱点的代表性精英/首领做定向指定。
3. **设计蓝图确认门**：
   - 查好真实地图与真实效果后，先向玩家输出一份 **10~15 行的「剧本设计蓝图」**（按幕次列出：核心启动件放哪、关键改型/事件/商店如何排布、哪些部分刻意留给原版随机），请玩家快速拍板或微调后再生成完整 JSON。
   - 若玩家明确表示“你全权设计直接给我文件”，则跳过等待确认直接落地，并在交付时附简短蓝图说明设计用意。

### 地图路线平面（坐标锁定模式）

1. 使用单命令 `--dump-map <SEED> <ASCENSION> --output /tmp/sts2-map.json` 计算该种子与进阶下三幕的真实节点坐标 `(act, row, column)`、原始 `roomType`、连线关系 `next` 与第 1 幕主题（密林 `overgrowth` / 暗港 `underdocks`，便于筛选贴合主题的遭遇或事件）。
2. 沿 `next` 真实连线选出玩家将走的路径。若某层节点类型不合心意，使用 `set.roomType` 改型为 `monster` / `elite` / `restsite` / `unknown` / `shop` / `treasure` 之一。
   - **硬约束**：原生 `ancient`（先古）与 `boss`（首领）严禁改型，也禁止把其他节点改为 `ancient` 或 `boss`。
   - **改型坐标规则**：只要步骤使用了 `set.roomType`，`when` **必须**包含 `act + row + column`，且 `when.roomType` **必须保留种子原本的节点类型**（Mod 在进入地图格前按原类型执行改型，进房后再按坐标二次匹配战利品与内容）。
3. 问号节点（原生 `unknown` 或改型为 `unknown`）需决定 `set.unknownOutcome`：
   - 省略：沿用原版问号掷骰，若配了 `set.event`，掷到事件时生效。
   - `"event"` / `"shop"` / `"treasure"`：强制进入对应子类型并配相应内容。
   - `"monster"`：强制小怪战；若玩家可能持有「佛珠手链」，游戏会把它转为普通事件，建议同时配一个 `set.event` 兜底。

### 跨房间与事件内随机平面

- **特殊遗物随机产物（顶层 `relicRandomization` 或步骤级 `set.relicRandomization`）**：按遗物 ID 映射获取时的随机产物（`relics`、`cards`、`potions`、`curses`），按数组顺序依次消费，不足部分回退原版。顶层配置全局生效，步骤级 `set.relicRandomization` 仅在当前房间生效且优先级更高。
- **全局卡牌变化队列（文档顶层 `transformQueues`）**：按原版变牌目标池分为 `character`（角色牌）、`colorless`（无色及 Event/Ancient/Token/Quest 牌）、`curse`（诅咒牌）、`status`（状态牌）四条队列。支持重复 ID 与 `null` 占位跳过；队列用尽自动回退原版。`transformQueues.includeCombat` 默认 `false`（仅拦截局外永久变牌），避免战斗内变牌意外消耗局外队列。
- **事件内部随机（步骤级 `set.eventRandomization`）**：与 `set.event` 放在同一步骤的 `set` 中，平铺覆盖该事件内部的随机遗物/卡牌/药水/诅咒（`relics`/`cards`/`potions`/`curses`）及专属随机选项：
  - 玩偶室 `DOLL_ROOM`：`set.eventRandomization.dolls`（1~3 项不重复，限 `DAUGHTER_OF_THE_WIND`、`MR_STRUGGLES`、`BING_BONG`）。
  - 打造时间 `TINKER_TIME`：`set.eventRandomization.tinkerTimeCardTypes`（1~2 项，限 `ATTACK`/`SKILL`/`POWER`）与 `set.eventRandomization.tinkerTimeRiders`（必须属于已选牌型：`ATTACK` 对应 `SAPPING`/`VIOLENCE`/`CHOKING`；`SKILL` 对应 `ENERGIZED`/`WISDOM`/`CHAOS`；`POWER` 对应 `EXPERTISE`/`CURIOUS`/`IMPROVEMENT`）。
  - 审判 `TRIAL`：`set.eventRandomization.trialCase`（`MERCHANT`/`NOBLE`/`NONDESCRIPT`）。
  - 酷刑博物馆 `MUSEUM_OF_TORTURE`：`set.eventRandomization.museumExhibit`（`OBSIDIAN_VICE`/`THUMBSCREW`/`TORMENTOUS_COLLAR`）。
  - 色彩哲学家 `COLORFUL_PHILOSOPHERS`：`set.eventRandomization.philosopherColors`（1~3 项不重复，限 `IRONCLAD`/`SILENT`/`DEFECT`/`NECROBINDER`/`REGENT`/`FOOL`，不含当前角色）与 `set.eventRandomization.philosopherCards.<COLOR>`（按 `{ common, uncommon, rare }` 分别指定该颜色 3 选 1 卡牌奖励的 1~3 个槽位，`null` 表示该槽保持原版随机）。

## 核实权威 ID 并装配完整槽位

### 用查词脚本锁定权威 ID

写入 JSON 的每一个模型 ID 都必须通过查词脚本核实（运行时大小写不敏感，推荐统一大写 `SNAKE_CASE`）：

```bash
python3 /Users/a1111/Desktop/ai-workspace/scenario-controller-sts2/skills/sts2-scenario-author/scripts/validate_scenario.py search <category> "<中文或ID关键词>" [--pool <池>] [--rarity <稀有度/遭遇级别>] [--act <1|2|3>]
```

- `<category>` 可选：`all`、`cards`、`relics`、`potions`、`events`、`ancients`、`encounters`。
- 搜索卡牌默认排除联机专属卡（除非加 `--include-multiplayer`）。
- 遇到通用事件或先古时，留意返回的 `acts` 列表；跨幕填写虽然可能只触发警告，但需确认是否符合玩家本意。

### 按生效房间类型装配 `set` 槽位

按节点**生效后的类型**（改型则看 `set.roomType`，否则看 `when.roomType`）对照装配，确保互斥与分池规则不被违反：

- **小怪（`monster`）**：`set.encounter`（仅限小怪池 `rarity=monster`）、`set.cards`（常规 3 槽数组，允许 `null` 保留原版，至少 1 个非空 ID）、`set.potion` 或 `set.clearPotion: true`（两者互斥；都不填则走原版概率）。
- **精英（`elite`）**：在以上小怪项基础上，`set.encounter` 仅限精英池（`rarity=elite`），并可增加 `set.relic` 覆写精英遗物。
- **首领（`boss`）**：`set.boss` 与 `set.encounter` 建议同时填同一首领池 ID（`rarity=boss`）。
  - 第 1/2 幕首领：可配 `set.cards`（稀有牌池）与 `set.potion` / `set.clearPotion`。
  - 第 3 幕首领：**禁止**配 `set.cards`、`set.potion`、`set.clearPotion`。
- **商店（`shop`）**：必须包裹在 `set.shop` 对象内，含 13 格固定货架，任意格可填 `null` 或省略末尾以保留原版；每件商品为 `{ "id": "..." }`（走官方定价）或 `{ "id": "...", "price": 120 }`（非负整数覆写售价）：
  - `set.shop.cards`（最多 7 格）：0~1 攻击、2~3 技能、4 能力、5 罕见无色、6 稀有无色（允许跨类别摆放）。
  - `set.shop.relics`（最多 3 格）：0~1 普通货架遗物、2 商店专属遗物位。
  - `set.shop.potions`（最多 3 格）：药水 1~3。
- **宝箱（`treasure`）**：配 `set.relic`。
- **先古（`ancient`）**：配 `set.ancient`（如 1 幕 `NEOW`）与 `set.ancientSlots`（长度 1~3 的遗物 ID 数组，留空填 `null`）。
- **火堆（`restsite`）**：无掉落覆写项，仅由其他节点改型为火堆时写 `set: { "roomType": "restsite" }`。
- **随机诅咒约束**：凡涉及 `curses`（在 `set.eventRandomization.curses` 或 `relicRandomization.<ID>.curses` 中），仅限合法随机诅咒池 10 张：`CLUMSY`、`DEBT`、`DECAY`、`DOUBT`、`GUILTY`、`INJURY`、`NORMALITY`、`REGRET`、`SHAME`、`WRITHE`。

### 顶层必填字段与最小结构示例

文档顶层必填：`schemaVersion`（固定为 `1`）、`id`（剧本唯一逻辑名，显示在游戏内「剧本模式」快捷列表与顶部）、`policy`、`steps`。坐标锁定剧本推荐同时填写 `seed`、`ascension`（0~10）和 `gameVersion`（当前编译基准 `"0.114.0"`）。步骤 `id` 全文档唯一，推荐坐标命名如 `act1-r2-c4`。

```json
{
  "schemaVersion": 1,
  "id": "demo-ironclad-route",
  "gameVersion": "0.114.0",
  "seed": "EXAMPLE",
  "ascension": 10,
  "policy": { "unmatched": "vanilla", "conflict": "error", "strictIds": true },
  "relicRandomization": {
    "TOY_BOX": { "relics": ["AKABEKO", "ANCHOR"] }
  },
  "transformQueues": {
    "includeCombat": false,
    "character": ["FEEL_NO_PAIN", null, "BARRICADE"]
  },
  "steps": [
    {
      "id": "act1-r3-c2",
      "when": { "act": 1, "row": 3, "column": 2, "roomType": "monster" },
      "set": {
        "roomType": "elite",
        "encounter": "BYGONE_EFFIGY_ELITE",
        "cards": ["POMMEL_STRIKE", null, "SHRUG_IT_OFF"],
        "potion": "FIRE_POTION",
        "relic": "AKABEKO"
      }
    },
    {
      "id": "act1-r8-c4",
      "when": { "act": 1, "row": 8, "column": 4, "roomType": "shop" },
      "set": {
        "shop": {
          "cards": [{ "id": "INFLAME", "price": 60 }, null],
          "relics": [null, null, { "id": "MEMBERSHIP_CARD", "price": 180 }],
          "potions": [{ "id": "FIRE_POTION" }]
        }
      }
    }
  ]
}
```

## 静态校验与运行时保真审校

写出 JSON 后必须连续过两道门，才能交付玩家运行：

### 离线静态校验

```bash
python3 /Users/a1111/Desktop/ai-workspace/scenario-controller-sts2/skills/sts2-scenario-author/scripts/validate_scenario.py validate <剧本JSON路径>
```

- 必须达到 **0 个 `ERROR`**。
- 逐条检查 `WARN`（如跨幕事件、非池内词条），向玩家说明影响或立即修正。

### 运行时保真审校

校验脚本只保证格式与词表合法，还需核对以下 5 项运行时真相：

1. **未接线字段检查**：确认没有依赖 `branches`、`secondBoss`、`bossRelics` 承载核心剧情。
2. **改型坐标检查**：所有含 `set.roomType` 的步骤均带有 `act`、`row`、`column`，且 `when.roomType` 是改型前的原节点类型。
3. **单次消费与冲突检查**：每条步骤命中后会记入 `state.json` 的已触发列表（`AppliedStepIds`）不再重复触发；确认同一节点没有拆成多条同坐标步骤（应把同节点的遭遇、卡牌、药水、遗物、事件随机化全部合并写在同一条 `step` 的 `set` 内）。
4. **队列消费顺序检查**：核对 `transformQueues` 与 `relicRandomization` 的数组顺序是否与玩家实际触发次序一致，且 `transformQueues.includeCombat` 符合预期。
5. **开局回填检查**：若依赖特定地图，顶层 `seed` 与 `ascension` 已填写且与规划所用地图完全一致。

## 写入独立剧本并完成实局验收

### 默认新增独立剧本（多剧本库工作流）

- **默认交付方式**：在游戏剧本库目录 `~/Library/Application Support/SlayTheSpire2/ScenarioController/scenarios/`（Windows 为 `%APPDATA%/SlayTheSpire2/ScenarioController/scenarios/`）下**新增一个语义化命名的独立 `.json` 文件**（例如 `ironclad-exhaust-block-a10.json`）。落盘前先检查目录避免覆盖已有同名剧本；仅当玩家明确要求“修改某个已有剧本”时才原地更新该文件。
- **关于 `active.json`**：`scenarios/active.json` 视为 Mod 内部激活副本。玩家在游戏主菜单点击 **「剧本模式」**，直接在 `scenarios/` 快捷列表中点选新保存的剧本，Mod 会自动将其同步到 `scenarios/active.json`、重置 `state.json` 并自动回填种子与进阶。**除非玩家明确要求“热覆盖当前正在进行的对局”**，否则不要直接覆盖 `active.json`（运行中覆盖会触发热加载并清空 `state.json` 中的已触发步骤与变牌计数）。
- **可视化微调入口**：若玩家想在浏览器中微调节点或随机池，可提示其在仓库根目录启动地图编辑器（`http://127.0.0.1:5179`），点击「导入剧本」载入该文件修改后再导出保存回 `scenarios/`。

### 开局核对与偏离回改

在游戏内「剧本模式」确认以下 4 项后开局：

1. 在 `scenarios/` 快捷列表中点选刚新增的剧本（确认顶部显示对应的顶层 `id` 与步骤数）。
2. 选定目标角色，核对自动回填的 `seed` 与 `ascension`（0~10）。
3. 若玩进阶 10 恐惧模式，确认进阶为 `10` 且勾选 **恐惧模式 (Dread)**。
4. 若存在旧单人存档，确认覆盖后开始新局（开局会自动重置剧本游标与变牌计数）。

若实局演进与观察点不符，按偏离原因直接回到对应环节，不要盲改 JSON：

- **节点未触发或报错**：查看游戏运行日志中 `ScenarioController` 相关记录（macOS 位于 `~/Library/Application Support/SlayTheSpire2/logs/`，Windows 位于 `%APPDATA%/SlayTheSpire2/logs/`），核对坐标 `(row, column)`、原节点类型与 `strictIds` 报错 → 回到「核实权威 ID 并装配完整槽位」或「计算种子地图并形成设计蓝图与随机骨架」。
- **事件选项不可选或问号变事件**：多为金币/血量前置条件未满足，或持有佛珠手链将小怪问号转为事件 → 回到「计算种子地图并形成设计蓝图与随机骨架」补充前置铺垫或兜底 `set.event`。
- **变牌或遗物产物顺序错位**：检查战斗内是否意外消耗队列（`transformQueues.includeCombat`）或中途是否覆盖 `active.json` 触发了 `state.json` 重置 → 回到「计算种子地图并形成设计蓝图与随机骨架」。
