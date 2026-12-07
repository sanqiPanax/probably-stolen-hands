# MCP 工具说明（M0 · 只读）

服务名：`pshands` ｜ 版本 `0.1.0` ｜ 传输：stdio（换行分隔 JSON-RPC 2.0）
依赖：无（不需要 `mcp` SDK，纯标准库实现，方便内网/离线环境跑）

## 启动

```bash
# 直接跑（自己就是一个 MCP server）
PYTHONPATH=F:/DoGame/ProbablyStolenHands/src python -m pshands.mcp_server

# 先看看它有什么、以及一份样例日报
PYTHONPATH=F:/DoGame/ProbablyStolenHands/src python -m pshands.mcp_server --demo
```

接进客户端（示例，路径按自己的改）：

```json
{
  "mcpServers": {
    "pshands": {
      "command": "python",
      "args": ["-m", "pshands.mcp_server"],
      "env": {
        "PYTHONPATH": "F:/DoGame/ProbablyStolenHands/src",
        "PYTHONIOENCODING": "utf-8"
      }
    }
  }
}
```

> 存档目录默认是 `%USERPROFILE%\AppData\LocalLow\Questing Goose Studio\Probably Stolen`；
> 不想用默认位置就设 `PSHANDS_SAVE_DIR`。

## 工具一览

| 工具 | 用途 | 参数 |
|---|---|---|
| `list_saves` | 列出所有存档（槽位/天数/现金/修改时间） | 无 |
| `day_report` | 一页中文日报（钱、房租、证据、声望、库存） | `save?`, `source?` |
| `read_state` | 规范化状态 JSON | `save?`, `source?`, `include_items?` |
| `list_items` | 按估值排序的物品清单 | `save?`, `area?`, `min_unit_value?`, `limit?` |
| `live_status` | 游戏是否在跑 / mod 是否加载 / 存档是否进内存 | 无 |

`save` 省略时取**最新修改**的存档；`source` 取 `"save"`（默认）或 `"live"`。

`source: "live"` 会连 `127.0.0.1:47311`（游戏内的 mod），拿到的是**实时内存**。
游戏没开或 mod 未启用时返回可读的错误，不会崩。

> 注意：`live` 目前没有库存明细（`list_items` 只支持存档源），
> 也不含 `perks` 等存档里才有的字段——M1 的 dump 只覆盖经营/风险/顾客在场状态。

## 输出样例

### `day_report`

```text
【第 108 天 / WED】  难度 challenge  开局 water_merchant
现金 30458   野性好感 164   贷款 200
房租：4 天后交 826（起始 200，已交 15 周 / 欠 0 周）

证据 2/100   当前违法金额合计 0
  历史累计：CONTRABAND_TRAFFICKING=1021、WEAPON_TRAFFICKING=1733、…
  追踪量：dirty_water=2160、bad_chem_fraud=140、bad_chem_endangerment=152
  声望：LOWER_LEVEL=103.76、UPPER_LEVEL=160.68、SECURITY=35.9、…

库存 543 堆 / 568 件 / 估值 47539
  main                410 堆  估值    40915
  back                 31 堆  估值     1779
  showcase             13 堆  估值     1638
  …
```

### `read_state`（裁剪后）

```json
{
 "meta":  {"day":108,"weekday":"WED","difficulty":"challenge",
           "start_scenario":"water_merchant","perks":[{"id":"working_pipes","cost":2}]},
 "money": {"cash":30458,"wild_favor":164,"loan":200,
           "rent":{"due_in_days":4,"amount":826,"starting":200}},
 "risk":  {"evidence":2,
           "crime_now":{"CONTRABAND_TRAFFICKING":0,…},
           "crime_historical":{"FENCING":8148,…},
           "trackers":{"dirty_water":2160,…},
           "reputation":{"FACTION_LOWER_LEVEL":103.76,…}},
 "inventory_summary":{"total_stacks":543,"total_units":568,"total_value":47539,"areas":{…}}
}
```

### `list_items`

```text
area      name                            x / unit / total   tags
showcase  赛纳普斯注射器                     1     350      350   MEDICAL,LUXURY_ITEM,IS_OWNED_TAG
showcase  电流转换器                         1     300      300   IMPORTANT_TAG,TOOL,CURRENT_CONVERTER_TAG
```

## 现在还不能做什么

- ❌ **不能操作游戏**（没有 `act` 系列工具）—— 那是 M2，需要 mod；
- ❌ **读不到实时状态**（正在接待的顾客、机器进度、当前界面）—— 那是 M1；
- ❌ 不改任何东西：所有工具都是纯读。

## 版本兼容

- 针对游戏 **0.46D**（Unity 2021.3.45f2）实测；
- 字段缺失时不会崩（缺就返回 `null`），但游戏大改后需要更新 `docs/03-存档格式.md`。
