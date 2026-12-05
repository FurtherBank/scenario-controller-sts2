---
name: sts2-scenario-author
description: WHAT：根据用户的局内定制需求（指定开局种子地图路线、敌人遭遇、三选一卡牌、药水、遗物、商店 13 格货架、问号房间结果、事件、先古之民与祝福、首领等），结合完整 JSON Schema 与全量游戏名单，生成并通过校验的《杀戮尖塔 2》剧本配置 `active.json`。WHEN：用户要求为《杀戮尖塔 2》（STS2）定制剧本、编写或修改 `scenario-controller-sts2` 的 `active.json`、查询二代卡牌/遗物/药水/事件/先古/遭遇的模型 ID，或校验已有剧本文件时使用。
---

# 杀戮尖塔 2 剧本定制

用于把用户的自然语言剧本需求，转化为合法、可直接热加载到 `scenario-controller-sts2` Mod 的 `active.json`。

## 内置参考资产与脚本

本 Skill 目录包含完整 Schema、全量模型名单与查词/校验脚本（下文以 `<SKILL_DIR>` 代指本目录）：

- `references/scenario.schema.json`：完整带中文注释的 JSON Schema（Draft 2020-12），包含全部字段约束与 13 步全场景覆盖示例（`examples[0]`）。不确定字段名或结构时先读它。
- `references/catalog.json`：全量机器可读目录（642 张卡牌、266 件遗物、63 瓶药水、62 个事件、8 位先古、80 组遭遇与中英文名映射），供脚本查词与校验使用。
- `references/encounters.md`：80 组敌人遭遇，按 4 章节主题 × 小怪/精英/首领分组。
- `references/events-and-ancients.md`：62 个事件（含章节专属与通用事件合法幕次）及 8 位先古之民与专属祝福池。
- `references/cards.md`：642 张卡牌，按角色池/无色/诅咒/状态分组，标注稀有度、类型与 43 张联机专属标记。
- `references/relics.md`：266 件遗物，含稀有度与官方商店参考价（±15% 区间）。
- `references/potions.md`：63 瓶药水，含稀有度与官方商店参考价（±5% 区间）。
- `scripts/validate_scenario.py`：查词（`search`）与全规则校验（`validate`）脚本。

## 定制工作流

```mermaid
flowchart LR
    A[确认需求与定位方式] --> B[获取地图坐标或步序]
    B --> C[查证真实英文 ID]
    C --> D[编写剧本 JSON]
    D --> E[运行 validate 校验]
    E -->|有错误| C
    E -->|0 错误| F[落盘 active.json]
```

### 确认需求与定位方式

先判断用户是「基于固定种子定制某条路径」还是「不限种子的通用剧本」：

- **给了种子（seed）**：需要精确到 `(act, row, column)` 坐标与原生 `roomType`。先请求本地地图编辑器接口读取种子地图（默认进阶等级 `10`，除非用户另行指定）：
  ```bash
  curl -s "http://127.0.0.1:5179/api/map?seed=<种子>&ascension=10"
  ```
  如果 `127.0.0.1:5179` 未响应，可在仓库根目录下的 `tools/map-editor` 中启动 `dotnet run`，或直接改用 `floor` / `visitIndex` 定位并在交付时说明。
- **未给种子**：使用 `when.act` + `when.floor`（幕内层数）或 `when.visitIndex`（本局第 N 次进入**同类房间**，从 1 开始计数）或 `when.roomType` 组合匹配。

### 查证真实英文 ID

**严禁凭记忆编造或沿用《杀戮尖塔 1》的英文 ID**（例如一代的 `APOTHEOSIS`、`TIME_EATER_BOSS` 在二代均不存在）。所有写入 JSON 的卡牌、遗物、药水、事件、先古、遭遇 ID 必须通过以下任一方式查实：

```bash
SCRIPT=<SKILL_DIR>/scripts/validate_scenario.py

# 按中文名或 ID 关键词查任意类别（默认排除联机专属卡）
python3 "$SCRIPT" search cards 炼制
python3 "$SCRIPT" search cards "" --pool ironclad --rarity rare --limit 20
python3 "$SCRIPT" search cards "" --pool colorless --include-multiplayer

# 查遗物、药水、事件（可按合法幕次过滤）、先古、遭遇（可按主题与级别过滤）
python3 "$SCRIPT" search relics 佛珠
python3 "$SCRIPT" search potions 火焰
python3 "$SCRIPT" search events "" --act 1
python3 "$SCRIPT" search ancients "" --act 2
python3 "$SCRIPT" search encounters "" --pool overgrowth --rarity elite
```

批量浏览同类候选池（例如想给某一幕挑 3 个合适的精英或商店货架）时，直接查阅对应的 `references/*.md`。

### 遵循核心定制规则

生成 JSON 前先核对以下硬性规则，其余字段细节查阅 `references/scenario.schema.json`：

- **顶层字段**：必填 `schemaVersion: 1`、`id`（非空字符串）、`policy`（`unmatched: "vanilla" | "error"`、`conflict: "error" | "first"`、`strictIds: true`）与 `steps` 数组；可选仅允许 `$schema`、`gameVersion`、`relicRandomization`（严禁写未定义顶层字段）。每个 `step` 必须有唯一 `id`、`when` 和非空 `set`。
- **节点改型边界**：
  - 仅常规 6 类节点（`monster`、`elite`、`restsite`、`unknown`、`shop`、`treasure`）可互相改型（通过 `set.roomType`）。改型时，`when.roomType` 仍应填写地图种子**原生**节点类型。
  - `ancient`（先古）与 `boss`（首领）**禁止改型**，也不能作为 `set.roomType` 的目标。
- **遭遇严格分池**：
  - `monster` 只能填小怪池、`elite` 只能填精英池、`boss` 只能填首领池；不可跨池填写（想把小怪房改成精英战，必须同时写 `set.roomType: "elite"`）。
  - 允许跨章节主题选怪（例如第 1 幕放巢穴小怪），默认优先选当前章节主题。
- **战斗奖励（小怪 / 精英 / 第 1、2 幕首领）**：
  - `set.cards`：最多 3 槽位的数组；任意槽位填 `null` 表示沿用种子默认，至少需有 1 个非空卡牌 ID。精英与一二幕首领同样适用。
  - `set.potion` 与 `set.clearPotion: true` **互斥**：省略两者表示沿用种子，设 `clearPotion: true` 表示强制不掉药水，设 `potion` 表示必掉指定药水。
  - `set.relic`：精英战与宝箱节点可指定掉落遗物。
- **第 3 幕首领限制**：
  - 替换主首领时，建议同时填写 `set.boss` 与 `set.encounter` 为同一个首领 ID 以保证运行时兼容；进阶 10 第 3 幕双首领另可填写 `set.secondBoss`。
  - 第 3 幕首领（`when.act == 3` 且 `roomType == "boss"`）**禁止**设置 `cards`、`potion` 或 `clearPotion: true`。
- **问号节点（`unknown`）的 5 种子类型**：
  - 省略 `set.unknownOutcome`：沿用种子默认结果。
  - `event`：纯事件，配 `set.event`（注意核对通用事件合法幕次；详见 `references/events-and-ancients.md`）。
  - `monster`：普通小怪遭遇，可配小怪 `set.encounter`、战斗奖励，并可额外配 `set.event` 作为持有「佛珠手链」时的兜底事件。
  - `shop` / `treasure`：分别对应商店（配 `set.shop`）与宝箱（配 `set.relic`）。
- **商店 13 格固定货架（`set.shop`）**：
  - `cards` 最多 7 格（索引 0~4 角色卡、5~6 无色卡），`relics` 最多 3 格，`potions` 最多 3 格。
  - 留空某格填 `null`；每个非空条目格式为 `{"id": "<ID>"}`（省略 `price` 表示使用官方随机价格区间，如需固定价格再加 `"price": <非负整数>`，参考价见 `references/relics.md` 与 `references/potions.md`）。
  - 单人剧本默认不要选带联机标记的卡牌，除非用户明确说明要联机卡。
- **先古之民（`ancient`）**：
  - 按幕分布：第 1 幕涅奥（`NEOW`）；第 2 幕达尔夫（`DARV`）/ 奥罗巴斯（`OROBAS`）/ 佩尔（`PAEL`）/ 特兹卡塔拉（`TEZCATARA`）；第 3 幕达尔夫（`DARV`）/ 诺奴佩普（`NONUPEIPE`）/ 坦克斯（`TANX`）/ 瓦库（`VAKUU`）。
  - `set.ancientSlots` 为长度 1~3 的祝福遗物 ID 数组（允许 `null` 留空），优先从该先古专属祝福池选取（见 `references/events-and-ancients.md`）。

### 最小可运行骨架

```json
{
  "schemaVersion": 1,
  "id": "custom-run-01",
  "gameVersion": "0.114.0",
  "policy": {
    "unmatched": "vanilla",
    "conflict": "error",
    "strictIds": true
  },
  "steps": [
    {
      "id": "act1-r1-c2-monster",
      "when": { "act": 1, "row": 1, "column": 2, "roomType": "monster" },
      "set": {
        "cards": ["BASH", null, null],
        "potion": "FIRE_POTION"
      }
    }
  ]
}
```

### 校验与落盘

每次生成或修改剧本后，**必须**运行校验脚本直到退出码为 `0`（0 个错误）；若出现 `WARN`（如事件或先古跨幕），向用户显式说明或按规则修正：

```bash
python3 <SKILL_DIR>/scripts/validate_scenario.py validate <剧本路径.json>
```

校验通过后：

- 默认写入仓库工作区剧本文件：`scenarios/active.json`（除非用户指定了其他路径）。
- 若用户希望立即在游戏内热加载生效，同步复制到 Mod 监听的热加载路径（macOS：`~/Library/Application Support/SlayTheSpire2/ScenarioController/scenarios/active.json`；Windows：`%APPDATA%\SlayTheSpire2\ScenarioController\scenarios\active.json`，由 `ScenarioStore` 监听），并告知可在本地编辑器 `http://127.0.0.1:5179` 中可视化查看与微调。

### 事件与特殊遗物随机化（`set.eventRandomization` / `relicRandomization`）

事件替换通过 `set.event` 完成，事件内部随机结果通过同一步的 `set.eventRandomization` 完成；特殊遗物（如 `TOY_BOX`、`NEOWS_BONES`、`SMALL_CAPSULE`、`LARGE_CAPSULE`）获取时的无状态随机产物通过文档顶层 `relicRandomization`（全局默认）或步骤级 `set.relicRandomization`（局部覆盖）按遗物 ID 配置。省略字段或留空时保留原版随机。

- `relics`：事件选项或特殊遗物产生的随机遗物候选池（按顺序消费）。
- `cards`：随机卡牌候选池（按顺序消费）。
- `potions`：随机药水候选池（按顺序消费）。
- `curses`：随机诅咒牌候选池，仅限 10 张合法随机诅咒（`CLUMSY`、`DEBT`、`DECAY`、`DOUBT`、`GUILTY`、`INJURY`、`NORMALITY`、`REGRET`、`SHAME`、`WRITHE`）。
- `dolls`：玩偶室候选玩偶遗物，长度 1~3，枚举为 `DAUGHTER_OF_THE_WIND`、`MR_STRUGGLES`、`BING_BONG`（顺序对应随机/二选一/三选一，不足项由剩余玩偶补齐）。
- `tinkerTimeCardTypes`：打造时间（`TINKER_TIME`）牌型选项列表，长度 1~2，枚举为 `ATTACK`、`SKILL`、`POWER`（兼容旧字段 `tinkerTimeType` 单值）。
- `tinkerTimeRiders`：打造时间 rider 候选池，长度 1~6，枚举为 `SAPPING`、`VIOLENCE`、`CHOKING`（攻击）、`ENERGIZED`、`WISDOM`、`CHAOS`（技能）、`EXPERTISE`、`CURIOUS`、`IMPROVEMENT`（能力）。运行时按玩家所选牌型过滤对应合法集合取前 2 个。
- `trialCase`：审判对象，取 `MERCHANT`、`NOBLE` 或 `NONDESCRIPT`。
- `museumExhibit`：酷刑博物馆展品遗物，枚举为 `OBSIDIAN_VICE`、`THUMBSCREW`、`TORMENTOUS_COLLAR`。

Wiki 中可观察到的随机产物来源还包括 This or That、Ranwid、Relic Trader、Punch Off、Luminous Choir、圆桌茶会、无休之处、旺购百货、脑蛭、满屋芝士、被寄生的自动机械、药水快递员、传说是真的、水泉、低语空谷、战痕累累的训练假人、垃圾堆、战争史学家等。它们按产物类别读取 `relics`、`cards` 或 `potions`。配置只覆盖与玩家当前状态无关的候选池，依赖金币、生命、已有遗物或牌组可用性的选项仍由游戏原版判定。

示例：

```json
{
  "event": "doll_room",
  "eventRandomization": {
    "dolls": ["DAUGHTER_OF_THE_WIND", "BING_BONG", "MR_STRUGGLES"]
  }
}
```
