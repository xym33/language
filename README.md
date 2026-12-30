# 语脉 LinguaTide

语言演化模拟器。玩家是语言思潮（学派）的宗长，通过院舍、讲学、保育、通译、传抄、播送与经典修订影响语言；政权、战争、文化同化与官方语言行政由模拟系统自动运行。

## 目录

- [界面预览](#界面预览)
- [功能特性](#功能特性)
- [技术栈](#技术栈)
- [环境要求](#环境要求)
- [仓库结构](#仓库结构)
- [快速开始](#快速开始)
- [数据库说明](#数据库说明)
- [测试](#测试)
- [批处理工具](#批处理工具)
- [核心设计约定](#核心设计约定)
- [文档](#文档)
- [常见问题](#常见问题)

## 界面预览

![游戏界面](docs/语脉_界面截图.png)

![档案界面](docs/语脉_档案截图.png)

## 功能特性

- **确定性模拟**：同一世界线种子与操作序列，结果完全可复现；全部随机来自 `HashRng` / `RandStream`，不使用系统随机源
- **三派主张**：同文（标准化）、通译（互通）、保育（词形存续），各有专属行动与共享行动，玩家在行动点与名望/支持之间取舍
- **院舍渐进**：书院 → 印坊 → 电台，随时代解锁新行动（传抄、播送）
- **自动政治层**：聚落生成、政权与文化圈划分、外交关系、条约、战争、停战、占领、分裂与复兴
- **语言演化**：音变规则、词汇扩散、借词、构词、互通度、语言认同与复兴
- **持久化**：完整世界快照为权威数据，支持 SQL Server 存档、读档与多世界线
- **三种入口**：Web 可玩界面、无界面批处理、xUnit 回归测试，共用同一确定性引擎

## 技术栈

| 项 | 说明 |
|---|---|
| 运行时 | .NET Framework 4.7.2（Windows） |
| 引擎 | 类库 `LinguaTide.Engine`，不引用 `System.Web` |
| Web | ASP.NET MVC 5.2.9 + Razor + 原生 JavaScript / SVG + Bootstrap 5 / jQuery 3.7 |
| 数据库 | SQL Server（Windows 集成认证） |
| 测试 | xUnit（20 个测试文件；SDK-style 项目，可用 `dotnet test`） |
| 解决方案 | `language/language.slnx`（需支持 `.slnx` 的 Visual Studio） |

## 环境要求

- Windows 10 / 11
- Visual Studio（含「ASP.NET 和 Web 开发」工作负载、.NET Framework 4.7.2 目标包、IIS Express）
- 可连接的 SQL Server 实例（默认使用本机默认实例，Windows 身份验证；详见[数据库说明](#数据库说明)）
- 可选：.NET SDK（仅用于命令行运行测试）

## 仓库结构

```text
.
├─ README.md
├─ docs/
│  ├─ 语脉_游戏规则设计文档_v1.12.md   # 规则与数值基线（v1.0–v1.11 保留为历史版本）
│  ├─ 语脉_开发实施手册_v1.0.md        # P0–P11 实施状态与验证记录
│  ├─ 语脉_人口系统设计草案_v0.1.md
│  └─ 语脉_界面截图.png / 语脉_档案截图.png
└─ language/                            # 代码根目录
   ├─ language.slnx                     # 解决方案（5 个项目）
   ├─ language/                         # ASP.NET MVC 网站项目（Controllers / Views / Services / Web.config）
   ├─ src/
   │  ├─ LinguaTide.Engine/             # 确定性引擎（世界生成、语言、学派、政治、快照、档案）
   │  ├─ LinguaTide.Data/               # SQL Server 仓储与内嵌建库脚本执行
   │  └─ LinguaTide.Batch/              # 控制台批处理
   ├─ tests/LinguaTide.Engine.Tests/    # 引擎、SQL 集成、档案测试
   ├─ database/                         # 01_schema / 02_seed / 03_indexes / 04_migrate_v112
   └─ packages/                         # NuGet 包目录（按 packages.config 还原）
```

## 快速开始

### 1. 获取代码并构建

```powershell
git clone <仓库地址>
cd <仓库目录>
```

用 Visual Studio 打开 `language/language.slnx`（不要单独打开某个 `.csproj`，否则会丢失启动项目、IIS Express 配置与 `packages/` 还原上下文），等待 NuGet 还原完成后生成解决方案（默认 `Debug | Any CPU`）。

命令行构建（在 Developer PowerShell for Visual Studio 中执行）：

```powershell
msbuild .\language\language.slnx /t:Build /p:Configuration=Debug /m
```

### 2. 启动网页

方式一（推荐）：在 Visual Studio 中将 `language`（MVC 网站项目）设为启动项目，按 F5。

方式二：在仓库根目录用 IIS Express 启动：

```powershell
& "${env:ProgramFiles}\IIS Express\iisexpress.exe" `
  "/path:$((Get-Location).Path)\language\language" /port:56322 /systray:false
```

打开 `http://localhost:56322/Game/Index`（端口以实际启动输出为准）。

进入页面后：选择起始聚落与主张 → 建书院 / 扩建院舍 → 启动行动（讲学、保育、通译、传抄、播送）→ 推进年份 → 保存 / 读档 → 查看档案与结局。

### 3. 数据库初始化

连接串位于 `language/language/Web.config`：

```xml
<add name="LinguaTide" providerName="System.Data.SqlClient"
     connectionString="Data Source=.;Initial Catalog=LinguaTide;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=30" />
```

首次访问时，网站会自动创建 `LinguaTide` 数据库并依次执行内嵌脚本：`01_schema.sql`（41 张表）→ `02_seed.sql` → `03_indexes.sql`；若库已存在，则只执行幂等的 `04_migrate_v112.sql`。SQL 脚本作为嵌入资源编译进 `LinguaTide.Data.dll`，运行时不依赖工作目录。

## 数据库说明

### 修改连接

按本机 SQL Server 实例调整 `language/language/Web.config` 中 `LinguaTide` 连接串即可，需保留 `Initial Catalog`（初始化代码依赖连接串指定库名）：

| 场景 | 示例连接串 |
|---|---|
| 本机默认实例 + Windows 认证（默认） | `Data Source=.;Initial Catalog=LinguaTide;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=30` |
| 命名实例（如 SQLEXPRESS） | `Data Source=.\SQLEXPRESS;Initial Catalog=LinguaTide;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=30` |
| SQL Server 登录 | `Data Source=.;Initial Catalog=LinguaTide;User ID=<用户>;Password=<密码>;TrustServerCertificate=True;Connect Timeout=30` |

连接失败时页面不会崩溃：`GameAppService` 会记录错误并置空存档仓库，界面显示持久化不可用，游戏仍可游玩但无法存档。

### 存储模型

数据库采用三层混合结构，并非每张表都存实时状态：

| 层次 | 表 | 写入方式 |
|---|---|---|
| 权威状态 | `Snapshots.SnapshotJson` | 保存时覆盖当前活动世界线的最新快照 |
| 追加日志 | `Events`、`AIDecisionLogs` | 仅追加，不随快照覆盖重写 |
| 查询投影 | `Settlements`、`Polities`、`Civilizations`、`Wars`、`Schools`、`Houses`、`PolityRelations`、`PolityIntel` | 保存时按当前状态全删全插 |
| 静态配置种子 | `TerrainTypes`、`RouteTypes`、`Meanings`、`SoundRules` | 建库时一次性灌入 |

脚本共建 41 张表，其中其余表为早期全关系型方案的预留结构，当前数据只保存在 `SnapshotJson` 中。

### 手工建库（可选）

也可先创建空数据库，再按顺序执行 `language/database/` 下的脚本：新库执行 `01_schema.sql`、`02_seed.sql`、`03_indexes.sql`；从 v1.11 升级执行 `04_migrate_v112.sql`（脚本不含 `USE`，需在目标库上下文执行）。

## 测试

```powershell
dotnet test .\language\tests\LinguaTide.Engine.Tests\LinguaTide.Engine.Tests.csproj
```

仅运行不依赖 SQL Server 的测试：

```powershell
dotnet test .\language\tests\LinguaTide.Engine.Tests\LinguaTide.Engine.Tests.csproj `
  --filter "FullyQualifiedName!~SqlGameStoreTests"
```

说明：`SqlGameStoreTests` 会在连接串 `Data Source=.`（Windows 集成认证）上创建并清理临时数据库 `LinguaTide_Test_*`，仅适用于默认实例可连的环境；使用其他实例或未安装 SQL Server 时请用上面的过滤命令跳过。

## 批处理工具

`LinguaTide.Batch` 是 net472 控制台程序，**直接运行生成的 `.exe`，不要用 `dotnet run`**：

```powershell
$exe = '.\language\src\LinguaTide.Batch\bin\Debug\net472\LinguaTide.Batch.exe'

& $exe --help                              # 子命令与参数说明
& $exe gen --seed demo                     # 生成单个世界并打印摘要
& $exe stats --seeds 100                   # 批量生成，统计初始分布与不变量
& $exe a0 --seeds 500 --years 300          # A0 纯语言基线
& $exe run --seed demo --years 200 --save-at 100 --out .\out   # 推进并中途存快照
& $exe b0politics --seeds 100 --years 200  # B0 政治基线
& $exe b0compare --seeds 100 --years 200   # Sampled / Argmax 决策对照
```

全部子命令：

| 子命令 | 用途 |
|---|---|
| `gen` | 生成一个世界并打印摘要（`--json` 输出完整 JSON，`--hash` 输出 SHA-256） |
| `stats` | 批量生成并统计初始世界分布与不变量 |
| `run` | 按年度管线推进 N 年，可中途保存快照并继续 |
| `a0` | A0 纯语言基线批量推进与统计 |
| `inspect` | 读取快照并显示元数据、年份、谱系与摘要 |
| `continue` | 从快照继续推进 |
| `replay` | 重放并校验快照哈希一致性 |
| `bot` | 自动玩家/学派闭环验证 |
| `b0school` | B0 学派基线 |
| `b0compare` | Sampled / Argmax 决策策略对照 |
| `b0politics` | B0 政治基线 |

## 核心设计约定

- **单一命令入口**：玩家操作统一经 `SimulationEngine.ApplyPlayerCommand`；Web 与批处理共用同一引擎。
- **年度管线顺序固定**：`TickPipeline` 的 12 步顺序是共享契约，不得调整。
- **随机可复现**：禁止 `new Random()`、`DateTime.Now`、`Guid.NewGuid()`、`string.GetHashCode()`；遍历按 ID 排序，不依赖字典枚举顺序。
- **生成即校验**：世界生成末尾调用 `WorldInvariants.Validate`，任一条不满足即抛出异常。
- **快照完整性**：快照记录规范化 `WorldState` JSON 的 SHA-256（`StateHash`），读档时重新计算比对。
- **配置为嵌入资源**：`Configuration/Data/*.json` 编译进引擎 DLL，修改后必须重新编译。

## 文档

| 文档 | 用途 |
|---|---|
| `docs/语脉_游戏规则设计文档_v1.12.md` | 规则、数值与验收口径的现行基线 |
| `docs/语脉_开发实施手册_v1.0.md` | 阶段划分 P0–P11、验收方式与完成记录 |
| `docs/语脉_人口系统设计草案_v0.1.md` | 人口系统设计草案（历史参考） |

## 常见问题

**没有安装 SQL Server 能运行吗？**
可以打开页面和游玩，但无法保存/读档；界面会提示持久化不可用。

**为什么不能 `dotnet run` 启动网页？**
网站项目是 .NET Framework 4.7.2 的非 SDK 格式 ASP.NET MVC 项目，需由 Visual Studio 或 IIS Express 托管运行。

**为什么修改 JSON 配置后没有生效？**
`Configuration/Data/*.json` 是编译嵌入资源，修改后需重新编译引擎（并重新同步网站引用的 DLL）。

**Web 进程重启后存档还在吗？**
在。会话缓存位于进程内，重启后可在页面读档；SQL Server 会从最新快照创建一条新世界线和新 Seed。年自动保存与手动保存会覆盖当前活动世界线的最新快照。
