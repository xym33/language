# 语脉 LinguaTide

语言演化模拟器。玩家是语言思潮（学派）的宗长，通过院舍、讲学、保育、传抄、通译与经典修订影响语言；政权、战争、文化同化与官方语言行政由模拟系统自动运行。

## 环境

- .NET Framework 4.7.2
- Visual Studio / MSBuild
- SQL Server（本机 `Data Source=.`，Windows 集成认证）
- 测试：xUnit
- 页面：ASP.NET MVC 5 + 原生 JavaScript/SVG

## 目录

- `language/src/LinguaTide.Engine`：确定性引擎（仅 `HashRng`/`RandStream` 随机）
- `language/src/LinguaTide.Data`：SQL Server 仓储与建库脚本执行
- `language/src/LinguaTide.Batch`：A0/B0/对照/档案批处理
- `language/language`：MVC 页面、API 与进程内会话
- `language/tests/LinguaTide.Engine.Tests`：引擎、SQL 集成与档案测试
- `language/database`：`01_schema.sql`、`02_seed.sql`、`03_indexes.sql`
- `docs/语脉_游戏规则设计文档_v1.11.md`：规则（最新；v1.0–v1.10 保留为历史版本）
- `docs/语脉_开发实施手册_v1.0.md`：实施状态与验证记录

## 构建与测试

```powershell
$msbuild = 'D:\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe'
& $msbuild .\language\language.slnx /t:Build /p:Configuration=Debug /m
dotnet test .\language\tests\LinguaTide.Engine.Tests\LinguaTide.Engine.Tests.csproj
```

## 启动页面

```powershell
& 'C:\Program Files\IIS Express\iisexpress.exe' `
  '/path:C:\Users\Ushop\Desktop\数字化系统开发工具实训\大作业\language\language' `
  /port:56322 /systray:false
```

打开 `http://localhost:56322/Game/Index`。

首次访问会自动创建连接串 `LinguaTide` 指定的数据库，并执行 schema、seed 与索引脚本。当前连接串在 `language/language/Web.config`。Web 会话缓存位于进程内；重启后可在页面读档，SQL Server 会从最新快照创建一条新世界线和新 Seed。

## 基线命令

```powershell
$exe = '.\language\src\LinguaTide.Batch\bin\Debug\net472\LinguaTide.Batch.exe'
& $exe a0 --seeds 500 --years 300
& $exe b0politics --seeds 100 --years 200
& $exe b0compare --seeds 100 --years 200
```

批处理直接运行生成的 `.exe`；net472 控制台项目不要用 `dotnet run`。

## 当前状态

P0–P6 核心、P7 的大部分语言/文化耦合、P8 的 SQL 快照/世界线、P9 的可玩 Web 界面/存读档、P10 的摘要/结业/档案已落地。P7 仍缺难民词形；P8 仍缺全量投影、并发与损坏恢复；P11 仍需参数校准、500 种子 B0/S0、发布收尾与 §10.2 全 43 条逐项对照。详见 `docs/语脉_开发实施手册_v1.0.md`。
