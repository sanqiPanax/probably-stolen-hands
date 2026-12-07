# Mod 开发笔记（踩坑记录）

写给以后的我，也写给想改这个 mod 的人。全部是本地实测。

## 1. 清单格式是 XML，不是 JSON

`Mods\<模组名>\manifest.xml`：

```xml
<Manifest>
  <ID>spirehands</ID>
  <Name>SpireHands / 店主是伪人</Name>
  <Author>sanqiPanax</Author>
  <ModVersion>0.1.0</ModVersion>
  <Description>…</Description>
  <GameVersions><Version>0.46</Version></GameVersions>
  <Prerequisites />
  <Assemblies><Assembly>SpireHands.dll</Assembly></Assemblies>
  <Capabilities>
    <Capability>network</Capability>
    <Capability>reflection-external</Capability>
    <Capability>threads</Capability>
  </Capabilities>
</Manifest>
```

`<Assemblies>` 列出要加载的 DLL（相对模组目录）。

## 2. 权限（Capabilities）必须声明，否则直接拒绝激活

游戏有一个 **mod 扫描器**（`ModScanner`，`Assembly-CSharp` 里 2,787 个类型之一），
它会静态扫描 DLL 并检查你有没有用到未声明的能力。实测第一次装上去就弹了：

> 无法激活此模组。
> SpireHands 使用了清单文件中未声明的权限：访问互联网、通过反射访问系统和引擎的内部实现

合法取值（`ModCapability` 的常量，读 DLL 元数据得到）：

| 常量 | 字符串值 | 含义 |
|---|---|---|
| `Files` | `files` | 读写文件 |
| `Network` | `network` | 网络（本地 TCP 监听也算） |
| `Process` | `process` | 起进程 |
| `DynamicCode` | `dynamic-code` | 动态生成代码 |
| `Native` | `native` | 原生库 |
| `ReflectionExternal` | `reflection-external` | 反射访问游戏/引擎内部 |
| `Steam` | `steam` | Steam API |
| `SteamAuth` | `steam-auth` | Steam 身份 |
| `Threads` | `threads` | 后台线程 |

本项目的 mod 三个都要：`network`（47311 监听）、`reflection-external`（读 `PlayerStore`）、
`threads`（socket 线程）。日志确认生效：

```
[ModLoader] audit: spirehands v0.1.0 source=Local running=False
            trust=NotChecked caps=declared network, reflection-external, threads hash=-
```

## 3. 本地 mod 仍需人工授权（这是对的）

声明完权限后状态变成 `trust=NotChecked`：本地 mod 不会自动启用，
必须在 **设置 → Mods** 里手动勾选一次（会展示权限清单）。

`SaveFile.es3` 里 `modOrder` 是启用顺序数组，`modTrust` 是带 `modTrustMac` HMAC 签名的
信任记录 —— **签名不可伪造，也不要去伪造**。人工授权一次是唯一正道。

> 迭代提示：改 DLL 会改哈希，可能需要重新授权。开发期可以在 Mods 面板给这个 mod 开
> 开发者模式（`ModLoader.SetDeveloperMode`），减少反复确认。

## 4. 目标框架与引用

- 游戏是 **Mono + netstandard2.1**，用 `netstandard2.1` 编；
- 编译时引用 `Assembly-CSharp.dll` / `UnityEngine.dll` / `UnityEngine.CoreModule.dll`，
  但 **`Private=false`**：绝不把游戏 DLL 打进输出（版权 + 体积）；
- 运行时通过 `typeof(IMod).Assembly` 拿游戏程序集，再用反射读字段，
  避免依赖 internal 类型（`PlayerStore` 之类不必在编译期可见）。

## 5. 入口点

```csharp
public sealed class SpireHandsEntry : IMod
{
    public void Init(ModManifest manifest) { … }
    public void OnEnable()  { … }
    public void OnDisable() { … }
}
```

加载器按 `IMod` 实现来发现 mod（`IMod` / `ModManifest` 都在**全局命名空间**）。

## 6. 线程约束

Unity API 只能在主线程调用。做法：

- socket 在后台线程收请求；
- 请求塞进 `ConcurrentQueue<Job>`；
- 一个 `MonoBehaviour.Update()` 每帧最多处理 8 个 Job；
- 后台线程 `ManualResetEventSlim.Wait(3000)` 等结果，超时返回 `main thread busy`。

## 7. 静态入口（读局面用得到）

| 类型 | 静态字段 | 说明 |
|---|---|---|
| `PlayerStore` | `instance` | 经营状态（208 方法 / 234 字段） |
| `StoreStation` | `instance` | 天数、事件、店铺运营 |

`PlayerStore` 上还有 `HasInstance` / `Instance` 属性可以直接判空。

## 8. 自测流程

```bash
# 1. 编译
dotnet build mod/SpireHands.csproj -c Release
# 2. 拷到游戏
copy mod/bin/Release/SpireHands.dll  "<GameDir>\Mods\SpireHands\"
# 3. 启动游戏，在 设置→Mods 里启用一次
# 4. 探活
python scripts/probe_mod.py
```

看到 `ping: ok=True ready=True` 就说明内存通道通了。

## 9. M1 实测记录（2026-12-07）

环境：游戏 0.46D，载入 `save_7`（第 108 天），mod 已授权、开发者模式开。

```
[ModLoader] Loading: SpireHands.dll
[SpireHands] init
[SpireHands] listening on tcp://127.0.0.1:47311
[ModLoader]   Initialized: SpireHands / 店主是伪人 v0.1.0
[ModLoader] audit: spirehands v0.1.0 source=Local running=True trust=Match
            caps=network, reflection-external hash=834baa52…
```

交叉校验（`scripts/verify_m1.py`，内存 vs `save_7.es3`）：

| 字段 | 内存 | 存档 |
|---|---:|---:|
| day | 108 | 108 |
| cash | 30458 | 30458 |
| wild_favor | 164 | 164 |
| rent_due_in | 4 | 4 |
| rent_amount | 826 | 826 |
| evidence | 2 | 2 |
| crime_now_total | 0 | 0 |
| rep:LOWER_LEVEL | 103.76 | 103.76 |
| rep:UPPER_LEVEL | 160.68 | 160.68 |
| rep:SECURITY | 35.9 | 35.9 |
| rep:BLACK_MARKET | 185.83 | 185.83 |
| rep:REVOLUTION | 32.83 | 32.83 |

**12/12 一致**，M1 验收通过。

顺带确认：`PlayerStore.instance` 在**主菜单为 null**，只有载入存档后才被创建——
所以 `dump` 在 `ready` 为 false 时要给可读的提示，别让调用方以为拿到了 0。

## 10. 下一步（M2）要验证的第一件事

`PlayerStore.SellItem(GameItem)` 这类函数是否要求对应 UI 面板已打开。
如果要求，就得退化成「Harmony 拦截按钮 OnClick」；`Can*` 系列可以先用来自查前置条件。

