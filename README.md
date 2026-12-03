# Scenario Controller

`Scenario Controller` 是《杀戮尖塔 2》的当前局剧本 Mod。它不搜索种子，也不要求重新开局。载入 JSON 剧本后，Mod 在当前局生成事件、敌人遭遇、卡牌奖励和商店内容时应用覆盖规则。

## 已实现

- 运行时读取 `active.json`，游戏运行中替换文件会自动重新加载。
- `ModifyNextEvent` 替换问号事件。
- `BeforeRoomEntered` 替换战斗房间的 `Encounter`。
- `TryModifyCardRewardOptions` 替换卡牌奖励候选。
- `ModifyMerchantCardPool` 和 `ModifyMerchantCardCreationResults` 替换商店卡牌。
- `ModifyMerchantPrice` 按剧本设置匹配商店条目的价格。
- 剧本游标、房间访问次数和变量写入原子状态文件。
- JSON schema、示例剧本、导入目录和离线校验脚本。

当前版本按本机游戏 `v0.114.0` 的 `sts2.dll` 编译，构建没有警告或错误。游戏启动日志已确认 Mod 被加载，运行中的 `active.json` 改名测试已确认热加载生效。

## 文件位置

Mod 读取：

- macOS：`~/Library/Application Support/SlayTheSpire2/ScenarioController/scenarios/active.json`
- Windows：`%APPDATA%/SlayTheSpire2/ScenarioController/scenarios/active.json`

状态文件位于同目录的 `state.json`。导入剧本的动作就是把 JSON 写入 `active.json`，导出可以复制当前剧本文件以及 `state.json`。

## 构建

```bash
export STS2_DATA_DIR="$HOME/Library/Application Support/Steam/steamapps/common/Slay the Spire 2/SlayTheSpire2.app/Contents/Resources/data_sts2_macos_arm64"
./scripts_build.sh
```

将 `dist/ScenarioController/ScenarioController.dll` 和 `ScenarioController.json` 复制到游戏 Mod 目录。当前 macOS 安装使用：

```text
~/Library/Application Support/SlayTheSpire2/mods/ScenarioController/
```

## 校验和测试

```bash
python3 tools/validate_scenario.py scenarios/example.json
python3 tests/test_engine.py
python3 tests/test_static_contract.py
```


## 地图编辑器

启动地图编辑器：

```bash
dotnet run --project tools/map-editor/map-editor.csproj --urls http://127.0.0.1:5179
```

浏览器打开 `http://127.0.0.1:5179`，输入种子和进阶等级后生成地图。点击节点并写入事件、敌人、卡牌奖励或商店内容，再下载 `active.json`。地图由 [sts2-sim](https://github.com/iRyougi/sts2-sim) 的 `398078538d5c8120e99582a1384e2cc32d2df097` 提交生成。
## 版本边界

STS2 的 Mod 接口是随游戏程序集变化的逆向接口。更新游戏后必须用新的 `sts2.dll` 重新编译并完成加载日志检查。多人模式暂未开放剧本同步，当前实现面向单人测试。
