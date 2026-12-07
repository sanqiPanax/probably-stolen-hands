# Probably Stolen Hands ｜ 深空当铺 AI 手脚

给《深空当铺：可能是偷的》（Probably Stolen）做一副**能看、能动的手脚**——
让任何大脑（LLM / 脚本 / 你本人）能读取这一局的局面，并且执行游戏内的操作。

> **不做策略、不做模型、不做训练。** 只做两根管子：读状态、执行操作。
>
> *Read-only eyes today, hands next. This is not a bot — it is the interface a bot (or a human) plugs into.*

---

## 现在的状态

| 里程碑 | 内容 | 状态 |
|---|---|---|
| **M0** | 眼睛（只读存档 → 状态 / MCP） | ✅ **已完成，可用** |
| **M1** | 实时眼睛（mod 内存导出） | ✅ **已完成**（12/12 字段与存档交叉校验一致） |
| M2 | 手（动作接口：开门/买卖/搬运/议价/过夜） | ⏳ 下一步 |
| M2.5 | 界面层（伪人面板 + 游戏内高亮框） | ⏳ 依赖 M2 |
| M3 | 一天的闭环（脚本能跑完整一天） | ⏳ |

细节：[路线图](docs/04-路线图.md)  
架构契约：[09-架构契约-分层与赛制](docs/09-架构契约-分层与赛制.md)（四层边界 / 视野防火墙 / 6 个高层 MCP 工具 / 赛制与录像日志）

## 现在能用它干什么

四个只读 MCP 工具，直接对存档说话，**不启动游戏也行**；其中两个可以切到实时源：

| 工具 | 作用 |
|---|---|
| `list_saves` | 列出所有存档（槽位 / 天数 / 现金 / mtime） |
| `day_report` | 一页中文日报：现金、房租倒计时、证据、犯罪、声望、库存估值。`source: "live"` 时读运行中的游戏 |
| `read_state` | 规范化状态 JSON（meta / money / risk / inventory）。`source: "live"` 同上 |
| `list_items` | 按估值排序的物品清单（可按区域过滤） |
| `live_status` | 游戏是否在跑、mod 是否加载、存档是否已进内存 |

真实输出（第 108 天存档）：

```text
【第 108 天 / WED】  难度 challenge  开局 water_merchant
现金 30458   野性好感 164   贷款 200
房租：4 天后交 826（起始 200，已交 15 周 / 欠 0 周）

证据 2/100   当前违法金额合计 0
  历史累计：CONTRABAND_TRAFFICKING=1021、WEAPON_TRAFFICKING=1733、FENCING=8148、…
  追踪量：dirty_water=2160、bad_chem_fraud=140、bad_chem_endangerment=152
  声望：LOWER_LEVEL=103.76、UPPER_LEVEL=160.68、SECURITY=35.9、BLACK_MARKET=185.83

库存 543 堆 / 568 件 / 估值 47539
  main                410 堆  估值    40915
  showcase             13 堆  估值     1638
  …
```

## 快速开始

不需要安装依赖（纯标准库）。Python 3.10+。

```bash
# 1) 看看它有什么、以及一份样例日报
PYTHONPATH=src python -m pshands.mcp_server --demo

# 2) 命令行直接用
PYTHONPATH=src python -m pshands.cli saves
PYTHONPATH=src python -m pshands.cli report
PYTHONPATH=src python -m pshands.cli state --json

# 3) 接进 MCP 客户端
#    command: python
#    args:    ["-m", "pshands.mcp_server"]
#    env:     {"PYTHONPATH": "<repo>/src", "PYTHONIOENCODING": "utf-8"}
```

存档默认位置：`%USERPROFILE%\AppData\LocalLow\Questing Goose Studio\Probably Stolen`，
可用环境变量 `PSHANDS_SAVE_DIR` 覆盖。

## 为什么先做「只读」

1. **零风险**：不装 mod、不碰游戏进程、不写存档，跑飞了最多是读错数。
2. **能立刻验证一个关键假设**：存档里的信息够不够做决策。
3. **成果可复用**：M1 做实时内存导出时，用同一份 schema，
   外部只要换数据源，工具名和字段名都不用改。

## 目录

```
ProbablyStolenHands/
├── src/pshands/
│   ├── es3.py          Easy Save 3 反序列化（裸数字键 / 非法转义 / JSON 套 JSON）
│   ├── state.py        白名单状态提取 + 日报
│   ├── mcp_server.py   最小 MCP server（纯标准库，stdio）
│   └── cli.py          命令行
├── scripts/
│   ├── check_es3.py    本机所有存档解析自检
│   └── smoke_mcp.py    用真实客户端协议跑一遍 MCP
├── tests/test_es3.py   解析器单测（合成数据，不含个人存档）
└── docs/
    ├── 01-调研-玩法拆解与可行性.md
    ├── 02-设计-接口与动作面.md
    ├── 03-存档格式.md          ← 最硬的一篇，全是实测
    ├── 04-路线图.md
    ├── 05-MCP-工具.md
    ├── 06-未解问题.md
    ├── 07-mod开发笔记.md
    ├── 08-动作层协议.md
    └── 09-架构契约-分层与赛制.md
```

## 已验证 / 未验证

**已实测**

- Unity **2021.3.45f2 / Mono**（非 IL2CPP），游戏自带 `0Harmony.dll`
- 官方 mod 加载器 `ModLoader`（79 方法，含信任门禁/指纹/开发者模式），规范 `Mods\<名>\manifest.xml`
- `PlayerStore` 有 208 方法 / 234 字段，含 `OpenShutter / EndDay / BuyItem / SellItem / PlacedItemForSelling / BuyOutStore`
- `BargainUIManager` 有 `OfferDiscount / DemandBuyingDiscount / GetBargainSuccessChance`
- 存档是 UTF-8 的 ES3 JSON，**本机 19 个存档全部解析成功**
- 一个存档里有 **543 堆 / 568 件**物品，分布在 11 个区域

**还没验证**（见 [未解问题](docs/06-未解问题.md)）

- 动作函数是否要求 UI 面板已打开
- 实时顾客/机器状态挂在哪个对象上
- 存档写入时机（决定只读通道的延迟）
- 本地 0.46D 与 Wiki 1.0.13 的数字差异

## 声明

- 非官方项目，与 Questing Goose Studio / tinyBuild 无关。
- 只读优先：所有已发布的工具都**不修改**游戏状态与存档。
- 不读取未公开信息（未来顾客队列、随机种子）；白名单之外的字段不导出。

## License

MIT
