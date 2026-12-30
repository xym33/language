# 语脉（LinguaTide）— B 组成员代码详解

> B 组负责范围：**学派玩法（Schools 引擎） + 游戏界面（Index.cshtml） + 对应测试**。
>
> 统计口径：8 个学派引擎文件 5,762 行；游戏页面 3,708 行；共享视图 54 行；3 个测试文件 2,274 行。合计 **14 个文件、约 11,798 行**（物理行数，含注释和空行；不含文档、JSON 配置、第三方前端库）。
>
> 行号以当前仓库为准。源码一共有近 1.2 万行，逐行复述会变成第二份源码，因此本文按 **“文件 → 类 → 方法/代码块 → 起始行号”** 完整覆盖：每个方法都列出起点和作用，未单列的行都落在前后方法的连续行段内；第 4.4 节另有三个关键函数的逐行拆解示例。

---

## 1. 一分钟认识 B 组：玩家看到的，背后都在算什么

《语脉》是一款语言演化模拟器。玩家不是国王，而是**一个学派的宗长**：没有领土和军队，只能通过书院、讲学、经典、游说、论辩等影响语言和政权。

B 组负责的就是“**玩家这一侧**”：

- 引擎里的 `Schools/`：玩家学派能做哪些事、花钱/名望/容量如何变化、AI 学派如何行动、待办事件和年度报告如何生成。
- 页面 `Views/Game/Index.cshtml`：开始菜单、新游戏设置、教程、地图、聚落面板、角色面板、行动抽屉、待办弹窗、事件日志、存档界面。
- 测试：`SchoolSystemTests.cs`、`AiSchoolTests.cs`、`V113HealthTests.cs`。

另外两位同学与 B 的边界：

- A 负责 `WorldState` 的数据模型、世界生成、语言引擎、时间线和随机数；Schools 代码只调用这些接口，不重新定义语言规则。
- C 负责 `GameController`、`GameAppService`、持久化和政治模块；B 的按钮最终通过 C 的 API 与 A 的引擎衔接。

### 一次点击的完整链路

```text
Index.cshtml 点击按钮
  → bindDrawerActions() 拼 command 对象
  → POST /Game/Command
  → GameController.Command()
  → GameAppService.ApplyCommand()
  → SimulationEngine.ApplyPlayerCommand()
       → SchoolActService / SchoolActionService / SchoolReactionService /
         SchoolPendingDecisionService
       → 修改 WorldState
  → App.BuildState() 返回 JSON
  → Index.cshtml 的 state = res.data.state; render()
  → 地图 / 聚落卡 / 角色面板 / 事件 / 世界概览全部重绘
```

### 一年推进的学派流程（`SchoolYearService.cs` 是调度中心）

```text
第 1 步 计时：SchoolYearService.AdvanceTimers() → 行动的退场/队列、经典修订、受任邀请
第 6 步 启动：BeginActions() → 让 Queued 行动进入 Active
第 7 步 语言：AddLanguageModifiers() 先把行动影响写进 LanguageModifiers；语言计算完成后
            ApplyPostLanguage() 再落执行效果（词形采用、档案、传抄、播送等）
第 8 步 支持：SettleAnnualSupport() → 支持人口、容量、名望、边缘化、
            专属行为的持续效果，并生成“上一年度变化”通知
第 9 步 治理：SettleGovernance() → 殉道正统性、委托履约、合宗
之后：AiSchoolService.Process() 处理 AI 学派的年度行为
最后：SchoolPendingDecisionService.Generate() 生成下一年要玩家处理的待办
```

---

## 2. B 组文件总览

| 文件 | 行数 | 身份 | 关键入口 |
|---|---:|---|---|
| `language/src/LinguaTide.Engine/Schools/SchoolService.cs` | 791 | 学派资产/支持/容量/经典/关系的“公共口径” | `CreatePlayerSchool`、`Capacity`、`SupportPopulation`、`GetStartSites` |
| `SchoolActionService.cs` | 987 | 书院、六类行动、年度效果、支持结算 | `BuildHouse`、`StartAction`、`ActivateQueued`、`ApplyPostLanguageEffects` |
| `SchoolReactionService.cs` | 976 | 立说、分裂、游说、受任、镇压应对、合宗、委托 | `ReviseCanon`、`Lobby`、`RespondPressure`、`TryMerge` |
| `SchoolPendingDecisionService.cs` | 1,103 | 待办事件生成、结算、论辩/对抗 | `Generate`、`Resolve`、`RivalChallenge`、`SettleDueDuels` |
| `SchoolActService.cs` | 782 | 发展、专属、争夺三类一次性行为 | `Develop`、`Exclusive`、`Compete` |
| `AiSchoolService.cs` | 815 | AI 学派的动作、关系、受任、抗压和决策日志 | `Process`、`RunMainWindows`、`ComputePressure` |
| `ExclusiveEffectService.cs` | 154 | 专属行为的持续效果读写 | `Add`、`Active`、`ForeignMultiplier`、`TranslateBonusFor` |
| `SchoolYearService.cs` | 154 | 把学派步骤挂到年度 Tick | `AdvanceTimers`、`SettleAnnualSupport`、`SettleGovernance` |
| `language/language/Views/Game/Index.cshtml` | 3,708 | 单页游戏界面：HTML + CSS + 全部前端 JS | `startGame`、`render`、`renderSchool`、`renderMap`、`renderSettlement` |
| `Views/Shared/_Layout.cshtml` | 40 | MVC 默认母版（游戏页面使用 `Layout = null`，不套用它） | 导航栏和脚本打包占位 |
| `Views/Shared/Error.cshtml` | 14 | MVC 默认错误页模板 | 统一错误提示 |
| `SchoolSystemTests.cs` | 1,627 | 学派核心规则的回归测试 | 51 个 `[Fact]` |
| `AiSchoolTests.cs` | 231 | AI 学派、决策日志和可复现性测试 | 9 个 `[Fact]` |
| `V113HealthTests.cs` | 416 | v1.13 跨模块健康/回归测试 | 16 个 `[Fact]` |

> 说明：`_Layout` 是 ASP.NET MVC 模板的默认母版；`Index.cshtml` 开头有 `@{ Layout = null; }`，所以实际游戏页面**不经过它**。把共享视图列在 B 组里是按“界面文件归属”统计，真正需要讲解的界面是 `Index.cshtml`。

---

## 3. Schools 引擎逐文件说明

以下“起始行”都是方法或代码块的声明行。读代码时建议先看 `SchoolService`，再看 `SchoolActionService`，然后按“事件/反制/待办/AI”顺序看。

### 3.1 `SchoolService.cs`（791 行）— 所有学派规则的公共底座

职责：建学派、院舍阶梯、起始点、地形适配、支持与容量、名望、经典、官方标准、学派关系、边缘化。**它只提供口径，不掷骰子。**

| 起始行 | 方法/代码块 | 做什么 |
|---:|---|---|
| 19 | `SchoolService(GameConfig)` | 注入配置；取出 `balance.school`，配置缺失立即抛错（快速失败）。 |
| 30 | `NextHouseType` | 院舍阶梯：Academy(书院)→Printshop(印坊)→Radio(电台)，后者已到顶。 |
| 42 | `EffectiveHouseType` | 扩建期间按目标类型计槽，避免“扩建又另建”的绕过。 |
| 49, 58, 66 | `LectureSlotCount` / `MediaSlotCount` / `HasMainHouseAt` | 聚落讲舍位/传舍位/同派同聚落主院舍约束；B 的建院舍和扩建都先调用这里。 |
| 74 | `CreatePlayerSchool` | 校验起始聚落、读 `DoctrineDef`、生成初始学派；初始支持 30、名望 30、容量基础 2。 |
| 120 | `CreateAiSchool` | 创建 AI 学派：1 所活跃书院、经典 v1、注册关系并写 `SCHOOL_FOUNDED`；初始支持/名望读 `Balance.AiSchool`（默认 40/30）。 |
| 164 | `CreateInitialAiSchools` | 开局补足到 4 个在册学派（含玩家），按 2 同文 + 1 保育 + 1 通译扣掉玩家主张后补位；初始支持/名望覆盖为 30/30，三种主张都会出现。 |
| 236 | `MakeAiSchoolName` | AI 名称按种子+序号确定性生成，重开同一存档名字不变。 |
| 251 | `TryRebirthHistoricalSchool` | 历史学派消失 40 年后有机会重生（v1.13 周期生成移除后的替代机制）。 |
| 291, 297 | `GetPlayerSchool` / `GetActiveSchools` | 按 `IsPlayer`、`Status=Active` 查询，结果是稳定排序的列表。 |
| 302 | `GetStartSites` | 给开局界面列出候选聚落：过滤不合法地点，按地形适配度从高到低取最多 16 个。 |
| 356 | `DoctrineAffinity` | 主张×地形的适配倍率：有利 1.3；不利因主张而异（同文 0.7，保育/通译 0.8）；其余 1.0；另有自变量（自治、封锁、同派讲坛等）提升。 |
| 382 | `IsFavorable` | 适配倍率大于基准即认为有利。 |
| 412–449 | `Support` / `AddOrSetSupport` / `SupportPopulation` | 支持度按 (SchoolId,SettlementId) 读写并限制 0–100；支持人口 = Σ 聚落人口×支持度/100。 |
| 451 | `EraCapacity` | 容量时代上限：文字前 3、文字后 4、印刷后 5、广播后 6（来自 `capacityEraCaps`）。 |
| 461 | `Capacity` | `max(2, 1+floor(支持人口/150))`，再受时代上限；有效委托额外 +1。 |
| 471 | `UsedCapacity` | 统计 Queued/Active/Withdrawing 行动及待定经典修订；地下院舍不计常规占用；**通译占 2 格、通译派占 1 格**。 |
| 487 | `ActionCapacityCost` | 唯一的容量成本口径；B 的前端预判也必须使用这个规则。 |
| 495 | `RemainingCapacity` | 容量减已用，最低 0。 |
| 500–535 | `HouseCount` / `TotalHouseCount` / `HasActiveDelegation` / `HasActivePermit` / `IsSchoolSuppressed` | 院舍数量、委托、许可、镇压状态查询；后四者都按年份判断是否仍有效。 |
| 537 | `ChangeStanding` | 所有名望增减的入口，统一裁剪到 0–100；所以各子服务不用反复写上下限。 |
| 542 | `IsLocked` | 预留给官方正字法词形锁（当前实现返回 false）。 |
| 550–655 | `GetCanonRecord` / `GetCurrentCanon` / `GetCanonVersion` / `CreateCanonVersion` / `CloneForm` / `GetOfficialStandardForm` / `OfficialStandardSourceId` / `CanonAgreementCount` | 经典版本读写：当前版本、版本创建、深拷贝、官方标准来源与一致率统计。 |
| 656, 676 | `GetOrCreateRelation` / `EnsureRelations` | 两派关系初始化：同派默认 −20；后续由 AI 关系更新/事件改动。玩家合宗与 AI 合宗用同一个值。 |
| 682, 701, 726 | `GetOrCreatePolityRelation` / `ChangePolityRelation` / `PolityRelationValue` | 学派—政权“接纳度”读写；`ChangePolityRelation` 会记录变化原因，前端“政权态度”由此显示。 |
| 737 | `SettleMarginalization` | 连续无院舍的学派会进入边缘化/历史状态，每年结算时调用。 |
| 771 | `AddEvent` | 把事件追加进 `world.Events` 并自动分配 Id；B 的各个服务用它生成事件日志。 |
| 786 | `Clamp` | 静态数值裁剪工具，所有子服务复用。 |

### 3.2 `SchoolActionService.cs`（987 行）— 书院、行动与年度语言效果

职责：玩家最常做的“**建舍 → 启动行动 → 停止行动 → 推进一年**”全在这里；行动会向语言层写入修饰器，之后修改词形、生成档案或传抄波。

| 起始行 | 方法 | 做什么 |
|---:|---|---|
| 31 | `BuildHouse` | 只能新建书院；校验人口≥30、支持≥20（或许可/委托/自治/封锁）、同派主院舍唯一、讲舍位<2、院舍数软上限、容量。写入 `HouseState.Building`，3 年建成并删除同聚落讲坛。 |
| 92 | `UpgradeHouse` | 书院→印坊→电台：需 Active、空闲、无扩建中；印刷/广播时代门槛（150/240 年）；校验传舍位/容量，写入 `UpgradeToType` 并进入 2 年施工。 |
| 141 | `StartAction` | 六种行动的启动总入口：校验学派/院舍/忙碌/讲坛限制/传译终点/讲学许可/镇压/容量；创建 Queued 行动。传抄需印坊或电台，播送仅电台；讲坛只能顺化/逆化讲学。 |
| 212 | `StopAction` | Queued：直接取消；Active：进入退场期（3 年，效果减半，仍占容量/院舍）；Withdrawing：拒绝重复停止。 |
| 240 | `AdvanceDurations` | 推进工期、扩建、退场计时；到年把 Active 行动置为结束并写事件。 |
| 299 | `ActivateQueued` | 年初把上一年排队的行动激活，并设置首波年份（如传抄/播送/档案）。 |
| 344 | `AddLanguageModifiers` | 把行动效果写入 `LanguageModifiers`：顺化提高官方标准采用、压低本地创新；逆化提高本地创新、认同 +0.5；保育外来采纳 ×0.4、创新 ×1.5、认同 +1.0；传抄/播送登记标准化聚落；立说推广期的院舍所在聚落认同 +0.4/年。 |
| 405 | `ApplyPostLanguageEffects` | 语言演化之后结算：顺化教学改词、逆化加声望、保育每 5 年生成语言档案、传抄/播送按 NextWaveYear 触发传播波；输出继承事件。 |
| 448 | `ApplyTongWenTeaching` | 顺化教学核心：拿本派当前经典与本地词库比对，对未一致词按概率改写，写 FormHistory；概率/数量受“已一致比例、适配、时代、战争/封锁”等影响。 |
| 511 | `ApplyPrintWave` | 传抄/播送：从本派范本向其他聚落按概率传播差异词；传抄单波最多 5 词、约 35%，播送每年 1 词、约 25%；每采用一次增加名望。 |
| 571 | `CreateLanguageArchive` | 保育每 5 年生成一份语言档案（写入 `LanguageArchives`）。 |
| 593 | `AdoptForm` | 改动 `Lexicon` 并写 `FormHistory` 的公共落点，保证每次改词都可追溯。 |
| 629 | `SettleAnnualSupport` | 年度支持核心：对每个学派算支持基线：运行行动加权（讲学 1.5、保育 1.2、通译 0.8）、闲置院舍 +0.3（≤80）、无院舍 −0.8、受镇压 −3；再按地形适配、时代、战争/封锁、年度上下限等结算。 |
| 775 | `EffectiveIntelligibilityBonus` | 统计两聚落间来自通译/方言行政/专属效果的最高有效互通加成。 |
| 808 | `HasLecturePermission` | 讲学许可：本地支持≥20、讲坛、许可/受任、自治、封锁；前端“讲学按钮灰掉”的理由对应这里。 |
| 823, 829 | `IsSuppressedAt` / `RouteReachable` | 学派在聚落是否被镇压；通译两端是否可通（B 语言版 BFS，过滤断/不可通行路线）。 |
| 862, 868, 884 | `ActiveActions` / `EffectScale` / `ActionName` | 进行中行动列表、战争/封锁/退场期的效果系数、中文动作名。 |
| 898–982 | 私有辅助 | `SupportGain`、`ActionAffectsSettlement`、乘数/认同写入、路线邻接、稳定键等；不对外暴露。 |

### 3.3 `SchoolReactionService.cs`（976 行）— 学派对政治与社会的反应

| 起始行 | 方法 | 做什么 |
|---:|---|---|
| 28 | `ReviseCanon` | 立说：名望需≥30；一次最多 3 个词；只采用已有本地词/候选词；扣 10 名望，生成 3 年后生效的 CanonRevision，并要求 1 格容量。 |
| 173 | `AdvanceCanonRevisions` | 年度检查到期立说：生成新经典版本、触发词形传播/同门分裂判定。 |
| 269 | `TriggerSchism` | 立说冲突导致分裂：满足条件时把院舍/支持/经典拆出，生成新学派；不足两所只扣支持表示“分裂尝试”。 |
| 369 | `Lobby` | 游说政权：接触（院舍或支持人口）、5 年冷却、对手国教/战争/文化特征/接纳度修正；成功加接纳度+5、倾向+0.08（3 年），并可能进入执政候选。 |
| 447 | `SupportPopulationInPolity` | 某政权境内支持人口汇总，游说和受任门槛共用。 |
| 463 | `OfferAppointment` | 生成受任邀请（由政治/复盘流程调用）；记录邀请、到期年。 |
| 509 | `RespondAppointment` | 接受/拒绝邀请：接受后临时容量+1、委托/许可生效并扣期限；拒绝只移除邀请。 |
| 561 | `WarnSuppression` | 生成查封预警及其响应窗口，前端“抗压”抽屉的数据来源。 |
| 585 | `RespondPressure` | 四种应对：顺从（保住院舍但境内支持×0.7、名望−10、受约束）、转地下（×0.5、不占容量、不被查封）、殉道（失院舍、名望+20、政权正统性每年−0.5 持续10年）、流亡（迁移院舍/撤退）。 |
| 668, 677 | `AdvanceOffers` / `AdvanceMerges` | 年到期的邀请失效；关系连续 3 年≥0 且名望条件满足时自动尝试合宗。 |
| 710 | `TryMerge` | 执行合宗：合并院舍/支持/经典并结束消耗行动，低方变历史；玩家或 AI 同用。 |
| 805 | `AdvanceCommissions` | 5 年语言委托的履约/违约检查与惩罚。 |
| 844–968 | 私有辅助 | `HasDelegationFulfillment`、`PenalizeCommission`、`FindExileSettlement`、`SettlementDistances`、`FeatureMatches` 等。流亡用 BFS 找境外安全聚落；路线距离也用于 UI/规则。 |

### 3.4 `SchoolPendingDecisionService.cs`（1,103 行）— 玩家每年必须面对的选择

这是 v1.13 的核心新增：把“查封、受任、论辩、随机事件”等做成**待办决策列表**。

| 起始行 | 方法 | 做什么 |
|---:|---|---|
| 35–48 | `Blockers` / `HasBlockers` / `CurrentBlocker` | 只把 `RequiresYield && Kind=="BLOCKER"` 作为硬阻塞；NOTICE 可收起、不阻止推进。 |
| 55 | `Generate` | 年度调度：先结算去年已定域论辩 → 生成查封 → 受任 → 学派挑战 → 信众请愿 → 随机 NOTICE（玩家+AI）。 |
| 88, 238 | `GenerateRandomEvents` / `GenerateAiRandomEvents` | 玩家随机事件模板池（学者来投、流言、士绅捐资、文风之争、民间口述、疫病）；AI 用同模板和同一结算规则，公平性。 |
| 305–363 | `RandomEventTitle` / `PickAiOption` / `RandomNotice` 等 | 随机事件标题、AI 选最优选项、构造 `PendingDecision`。 |
| 384 | `GenerateSeizures` | 对已有 `PendingSeizureYear` 的院舍、或政权镇压预警，生成“查封”BLOCKER。 |
| 440 | `GenerateAppointments` | 临近到期、仍 Pending 的受任邀请转待办。 |
| 494 | `GenerateRivalChallenges` | 按两派名望/支持差距、同派或相邻条件生成竞争挑战，5 年冷却；选择对手进攻域 `Azimuth`。 |
| 549, 570 | `PickRivalField` / `FieldBeats` | 三域克制：词形胜经典、经典胜仪式、仪式胜词形；平局同域。 |
| 579 | `GenerateFaithfulWaves` | 支持低于阈值的挽留请愿（NOTICE，10 年冷却）。 |
| 615 | `Resolve` | 唯一解待办入口：按 `decisionId` 找到待办，按 Type 分发，成功后从 `PendingDecisions` 删除；论辩“定域”保留到次年。 |
| 673, 701, 717, 736, 815, 892 | `ResolveSeizure` / `ResolveAppointment` / `ResolveRivalChallengeField` / 旧论辩兼容 / `ResolveRandomNotice` / `ResolveFaithfulWave` | 各类型选项的具体结算；新挑战的 `Field:*` 只定域不改结果，旧 `Debate/CiteCanon` 兼容路径仍会立即结算（历史兼容）。 |
| 912–963 | `FindChallengeSettlement` / `RivalSettlementIds` / `IsSamePolityOrAdjacent` | 找双方可交战的聚落：共同支持优先，其次同国或相邻；UI 论辩按钮的“无交集”提示对应这里。 |
| 964 | `RivalChallenge` | 玩家发起论辩：检查待处理挑战、5 年冷却、可交战范围；写入 `RIVAL_CHALLENGE_OUT` 待办（次年结算）。 |
| 1005 | `PairKey` | 两个学派 Id 排序后生成稳定的冷却键，双向共用。 |
| 1013 | `SettleDueDuels` | 次年到期的论辩：AI 选择对决域，比较 `FieldBeats`，给双方加减支持/名望并写 `DUEL_RESULT` 通知，最后移除待办。 |
| 1080, 1092 | `AddDuelNotice` / `FieldName` | 生成“上一年度变化”里的论辩结果通知；域代码转中文。 |

### 3.5 `SchoolActService.cs`（782 行）— 一次性“发展 / 专属 / 争夺”行为

| 起始行 | 方法 | 做什么 |
|---:|---|---|
| 63 | `Develop` | 7 种发展行为：`rally` 凝聚信众（支持+1、名望+0.3，5年冷却）；`book` 著书立说（名望+2，耗支持10，5年冷却）；`notes` 收录讲义（支持+0.5、名望+0.5，3年冷却）；`pulpit` 设讲坛（名望−4、2年建成、不占讲舍位、只能讲学）；`tour` 巡回讲学（相邻各+1支持，全局5年冷却）；`liaison` 设联络处（名望净−1、提供接触）；`organize` 组织信众（支持+2、3年冷却、提高镇压力度）。 |
| 273 | `Exclusive` | 按主张分支：同文 7 种（官话推广/开科取士/正字整理/统一译名/官方词典/请立国教/固本），通译 5 种（对照词典/译经堂/双语学堂/通商译馆/广播译音），保育 5 种（方言采录/口述史/刻石立碑/守师制/口音广播）。会校验名望、支持、时代、冷却和目标政权；效果多数写入 `ExclusiveEffects`。 |
| 658 | `Compete` | 五种争夺：夺经（消耗对手经典优势设倾向）、挖人（支持−3/+2）、举报（镇压倾向）、裁赃（对手支持−4，失败代价高）、抢许可（成功率 50%）；与对方共享 5 年冷却。 |
| 31–60 | `CooldownKey` / `OnCooldown` / `MarkCooldown` / `EraMul` | 冷却键、检查、落库、时代倍率（口传1.0/文字1.2/印刷1.4/广播1.6）。 |
| 218–350 附近 | 私有辅助 | `HasHouseAt`、`NeighborSettlements`、`OnCooldown` 各类效果、`AddEvent` 等。 |

> 所有 `Develop/Exclusive/Compete` 都依赖 `SimulationEngine.ApplyPlayerCommand` 的通用部分扣行动点；子服务只负责具体可执行性、效果和冷却。

### 3.6 `AiSchoolService.cs`（815 行）— 不是“脚本路人”，是会做决策的对手

| 起始行 | 方法 | 做什么 |
|---:|---|---|
| 47 | `Process` | AI 年度入口：每 10 年更新关系；处理受任/抗压；让历史学派重生；按主窗口间隔跑决策。 |
| 65 | `UpdateRelations` | 学派间关系：共同竞争、共同受压、名望差、历史冲突等加权；关系达到条件且共享镇压时进入 TACIT。 |
| 99, 134 | `ProcessAppointments` / `ProcessPressure` | AI 根据自己的院舍/支持、近期镇压，选择接受或拒绝邀请、顺从/地下/殉道/流亡；用同一 `DecisionEngine` 做可复现抽样。 |
| 198 | `ComputePressure` | 计算同文/保育/通译三类“压力场”，为 AI 的未来走向提供依据（人口、整合、冲突、认同等）。 |
| 279 | `RunMainWindows` | 每 N 年一次的主决策窗口；按学派遍历。 |
| 299 | `BuildCandidates` | 构造候选：建舍、扩建、讲学、保育、通译、传抄/播送、立说、论辩、发展、专属、争夺、游说等；计算合法性、成本、得分。 |
| 571, 588, 606, 619, 627 | `AddActionCandidate` / `AddMediaCandidate` / `CandidateScore` / `ActionPreference` / `ExecuteCandidate` | 把候选转成行动并执行；与玩家共用同一批 School 服务，不另写“AI 特例规则”。 |
| 722–810 | `ExpansionScore`、`ResolveAiVsAiDuel`、`PickFieldForAi`、`Clamp` | 扩张评分、AI 之间的论辩即时结算、AI 随机选域等。 |

### 3.7 `ExclusiveEffectService.cs`（154 行）— 专属行为的“持续效果账本”

| 起始行 | 内容 | 说明 |
|---:|---|---|
| 15–23 | 9 个 Kind 常量 | `CONSERVE_GUARD`（外来采纳倍率）、`TRANSLATE_BONUS`（聚落对互通）、`HUB_TRANSLATE`（枢纽互通）、`STANDARD_GUARD`（标准锁定）、`IDENTITY_BONUS/DRAIN`、`SUPPORT_BONUS`、`STANDING_BONUS`、`LEGITIMACY_DRAIN`。 |
| 26, 55, 62 | `Add` / `Active` / `Prune` | 幂等添加（同键刷新有效期）、按年取有效效果、清理过期。 |
| 69, 78, 84 | `ForeignMultiplier` / `IsStandardGuarded` / `IdentityDelta` | 供语言层读取的聚落级修正：外来采纳倍率取最低、标准锁定、认同增减求和。 |
| 98 | `TranslateEffectValid` | 通译类效果在两端聚落被封锁、失效或主办学派被镇压时失效。 |
| 129 | `TranslateBonusFor` | 两聚落间取最高的互通加成（专属行为），与普通通译、双语行政等取最高。 |
| 149 | `LegitimacyDrain` | 政权级正统性年扣减求和（如刻石立碑）。 |

### 3.8 `SchoolYearService.cs`（154 行）— 学派年度步骤的“外观模式”

| 起始行 | 方法 | 做什么 |
|---:|---|---|
| 14 | 构造函数 | 建立 `SchoolService/Actions/Reactions/DecisionEngine/AiSchoolService` 的服务图。 |
| 31 | `AdvanceTimers` | 年度第 1 步：工期/退场、立说、邀请计时。 |
| 39 | `BeginActions` | 第 6 步：Queued → Active。 |
| 45, 51 | `AddLanguageModifiers` / `ApplyPostLanguage` | 第 7 步：语言修正与语言计算后的效果。 |
| 58 | `SettleExclusiveEffects` | 结算专属效果的每年支持/名望/正统性，并清理过期。 |
| 80 | `SettleAnnualSupport` | 第 8 步：支持结算、专属效果、边缘化、生成 `LastChangeNotices`（支持/名望前后差）。 |
| 128, 142 | `SettleMartyrLegitimacy` / `SettleGovernance` | 第 9 步：殉道惩罚、委托、合宗。 |
| 149 | `ProcessAiSchools` | 只有 `AiSchoolsEnabled` 时才运行 AI。 |

---

## 4. `Index.cshtml`（3,708 行）逐段说明

### 4.1 文件分区

| 行号 | 内容 |
|---|---|
| 1–9 | Razor 头：`Layout = null`，整个页面独立渲染。 |
| 10–239 | 第 1 个 `<style>`：基础布局、地图、面板、行动抽屉、弹窗等。 |
| 240–429 | 第 2 个 `<style>`：主菜单、新游戏/读档界面、存档列表。 |
| 430–509 | 第 3 个 `<style>`：教程高亮/卡片、待办 chip 的 z-index、行动点提示等。 |
| 511–768 | HTML：开始菜单 → 新游戏面板 → 读档面板 → 游戏主界面 → 教程卡 → 行动抽屉 → 各弹窗 → 两条提示。 |
| 769–3706 | 唯一一段前端 `<script>`。 |

### 4.2 HTML 结构（行号）

| 行号 | 元素 | 作用 |
|---:|---|---|
| 520 | `#start-screen` | 全屏开始界面。 |
| 534 | `#new-game-panel` | 存档名、模式选择（普通/教程）、主张、起始聚落。 |
| 586 | `#load-game-panel` | 存档列表与载入按钮。 |
| 623 | `#game-screen` | 游戏主屏幕：顶栏、地图、当前聚落、世界概览、角色面板、教程卡。 |
| 666 | `#tutorial-card` | 教程步骤卡（9 步流程的显示容器）。 |
| 683 | `#action-drawer` | 右侧行动抽屉：标题、当前选中聚落、按钮区、结果条、说明区。 |
| 695 / 725 / 740 | `#events-modal` / `#pending-modal` / `#archive-modal` | 事件日志、待办事件、语言史档案三个弹窗。 |
| 758/759 | `#status` / `#ap-empty-toast` | 右下角操作结果 toast；顶部居中的行动点用完提醒（两者独立，互不覆盖）。 |

### 4.3 JavaScript 函数地图

| 行段 | 主题 | 关键函数 |
|---|---|---|
| 790–844 | 工具 & 异步请求 | `$`、`esc`、`show`、`showApEmptyToast`、`zhError`、`beginBusy/endBusy/withBusy/post/get` |
| 846–995 | 主菜单 & 存档列表 | `openMainMenu`、`openNewGamePanel`、`openLoadPanel`、`renderSavedWorldList`、`selectSavedWorld`、`loadSavedWorld` |
| 997–1457 | 教程关（9 步） | `tutorialSteps`、`tutorialResolveTargets`、`tutorialApplyHighlight`、`tutorialTick`、`beginTutorial`、`tutorialAfterRender` |
| 1459–1615 | 开局 / 推进 | `loadSites`、`startGame`、`loadState`、`pendingBlockers`、`skipYear` |
| 1617–1711 | 页面会话 / 另存为 / 恢复 | `rememberSession`、`restoreRememberedSelection`、`openSaveAsModal`、`doSaveAs`、`resumeRememberedSession` |
| 1712–1833 | 档案 / 命令 / 状态 | `renderArchive`、`saveGame`、`command` |
| 1834–1916 | 全局渲染 / 年度后处理 | `render`、`afterAdvance`、`renderChangeNotices`、`showChangeNotices` |
| 1917–2024 | 待办事件队列 | `pendingList`、`pendingQueue`、`openPendingModal`、`collapsePending`、`renderPending`、`ensurePendingModal` |
| 2025–2106 | 枚举表 / 通用查询 | `DOCTRINE_*`、`HOUSE_NAME`、`ACTION_NAME`、`player`、`polityName`、`settlementName` |
| 2108–2258 | 地图视图与选择 | `applyMapView`、`zoomMapBy`、`clientToViewBox`、`installMapControls`、`focusNode`、`selectSettlement` |
| 2259–2505 | SVG 地图渲染 | `renderMap`（政权色块/边界/路线/聚落圆/支持度/名称/人口/悬停、图例） |
| 2506–2649 | 行动抽屉 | `actBtn`、`drawerHint`、`openDrawer`、`closeDrawer`、`renderDrawer`、`applyPendingBlockerGating`、`bindDrawerActions` |
| 2650–3325 | 角色面板 | `renderSchool`：统计、资产、13 个行动分组、前端合法性预判 |
| 3326–3396 | 当前聚落 | `renderSettlement`：聚落属性、学派列表、词库 |
| 3397–3600 | 事件日志 / 弹窗 | `eventTitle`、`eventDesc`、`renderEvents`、`renderEventList`、`openEventPopup` |
| 3601–3705 | 世界概览 / 启动初始化 | `renderWorld`、绑定事件监听器、页面初始化 |

### 4.4 关键函数详解

#### 4.4.1 `selectSettlement(sid, fromPanel)`（2232 起）

1. 把 `selectedNodeId` / `selectedSettlementId` 设为新聚落。
2. `clearAllNodeSelection()` 清除旧聚落 class、选择环，并把旧名称字体恢复 11。
3. 若来自“查看聚落”按钮，`focusNode(node)` 把该聚落移到地图中心（2209–2217）。
4. 给新节点加 `selected`、两道选择环、加粗名称（`node.querySelector('text')` 现在是名称文本，不是支持度文本，因为支持度文本在节点末尾）。
5. `renderSettlement()` 重画聚落卡片（并保留词库展开状态，3326–3396），`renderSchool(me())` 重画行动面板，`rememberSession()` 记住选中。

#### 4.4.2 `focusNode`（2210–2217）逐行

```js
2210 function focusNode(node) {
2211   const x = parseFloat(node.dataset.x), y = parseFloat(node.dataset.y);
2212   if (!isFinite(x) || !isFinite(y)) return;
2213   // translate(-x,-y) scale(k)：世界点映射到 k*world - mapView.x
2214   mapView.x = mapView.k * x - 500;
2215   mapView.y = mapView.k * y - 500;
2216   applyMapView();
2217 }
```

- 2210：函数定义；只接收地图节点。
- 2211：从 `data-x/data-y` 读取世界坐标（0–1000 的 viewBox 坐标）。
- 2212：非法值直接返回，避免把视图移坏。
- 2213：注释说明当前 transform 的实际映射公式——这是修缩放定位 bug 的关键。
- 2214–2215：把目标放在 `viewBox(500,500)`。旧公式 `x - 1000/k/2` 把平移量和世界坐标混在一起，所以放大后会偏。
- 2216：写回 SVG 的 `transform`；其余缩放/拖动/标注不变。

#### 4.4.3 `pendingQueue`（1922–1926）逐行

```js
1922 function pendingQueue() {
1923   return pendingList().filter(function (d) {
1924     return !((d.Type === 'RIVAL_CHALLENGE' || d.Type === 'RIVAL_CHALLENGE_OUT') && d.PlayerField);
1925   });
1926 }
```

- 1922：定义“还轮到玩家处理”的待办队列。
- 1923：从 `PendingDecisions` 原始数组开始过滤。
- 1924：玩家已经选定对决域（`PlayerField` 有值）的论辩，会留到次年结算，但不再提示；剔除掉它，否则它会永远占队首。
- 1925–1926：返回新数组，不修改原始状态；`renderPending`、`ensurePendingModal`、`collapsePending`、`openPendingModal` 均使用该队列，所以用户选完域后，下一条待办才会继续弹出。

#### 4.4.4 `showApEmptyToast`（792–799）逐行

- 792：定义独立的顶部 toast 函数，而不是复用右下角 `show`。
- 793–794：取 `#ap-empty-toast`；不存在就返回（防旧 HTML）。
- 795：写入提醒文案。
- 796：移除 `hidden` 显示。
- 797–798：清除旧计时器后重新设 3.6 秒自动消失，连续触发不会立即消失。
- 799：结束。原来的操作结果仍在 `#status` 由 `show` 显示，所以互不覆盖。

#### 4.4.5 `renderSchool`（2650–3325）行号地图

`renderSchool(p)` 是页面最大的函数：它把“当前选中的聚落 + 本派学派状态”翻译成角色面板和 13 组行动。下面这些行段覆盖了它的全部代码。

| 起始行 | 代码块 | 做什么 |
|---:|---|---|
| 2650 | `renderSchool(p)` | 入口：取 `world/p/houses/actions/canon/supports/standing/ap/cap/blockers`，拼角色头、行动点、名望/容量/支持人口、资产与行动分组。 |
| 2712–2774 | 公共预判与辅助 | `cdLeft/cdUsed`（冷却）、`hasRouteBetween/isRouteReachable`（BFS 通路）、`isSuppressedAtSettlement`、`translationPartners`（通译另一端筛选）；这些函数把引擎条件前置到界面。 |
| 2775–2836 | ① 发展 | 7 个 `data-act2="Develop:..."` 按钮；`devOpt` 统一检查条件+AP，并附加“不可用原因”。 |
| 2837–2914 | ② 专属 | 按 `p.Doctrine` 生成同文/通译/保育各自专属列表；检查名望、支持、时代、冷却，写 `data-excl`。 |
| 2915–2954 | ③ 争夺 | 对每个对手生成夺经/挖人/举报/裁赃/抢许可；共享 5 年冷却 `DUEL_PAIR`/`COMPETE` 键。 |
| 2955–3032 | ④ 建院舍·扩建 | 新建书院与书院→印坊→电台升级；带时代、槽位、容量、行动占用等检查。 |
| 3033–3105 | ⑤ 启动行动 | 对每座本派院舍生成顺化/逆化/保育/通译/传抄/播送按钮；`opt(kind)` 检查 AP、容量、讲学许可；通译用 `select[data-translate-for]` 选另一端。 |
| 3106–3124 | ⑥ 进行中 | 列出 Queued/Active/Withdrawing 行动；`data-stop` 按钮检查 AP，并说明“停止消耗 1 行动点”。 |
| 3125–3145 | ⑦ 立说 | `revisionSuggestion` 存在时生成立说按钮；检查 AP、名望、容量。 |
| 3146–3193 | ⑧ 游说 | 计算每个政权的游说成功率（含接纳度 ±15 个百分点修正）、冷却、接触条件；`data-lobby`。 |
| 3194–3206 | ⑨ 受任邀请 | `data-offer` 接受/拒绝当前待答复邀请。 |
| 3207–3229 | ⑩ 抗压 | `PendingSeizureYear` 到期的院舍处理：顺从、转地下、殉道、流亡。 |
| 3230–3277 | ⑪ 合宗 / ⑫ 竞争论辩 | 合宗检查名望、当前关系、AP、待办；论辩检查已有挑战、冷却、blocker、AP，写 `data-merge/data-challenge`。 |
| 3278–3325 | ⑬ 政权态度 | 展示各政权接纳度、正统性、国策、立国家学派差距；无操作按钮。 |

这些行段就是 `renderSchool` 的全部范围：**它既是 UI 生成器，也是“按钮为什么灰掉”的说明器**。实际合法性仍由服务器/引擎最终裁决；前端的 `opt/why` 只是提前把已知条件显示出来。

#### 4.4.6 `renderMap`（2259–2505）行号地图

| 行段 | 内容 |
|---|---|
| 2259–2264 | 入口：取活跃政权/聚落，开始拼 `<g id="map-view">`。 |
| 2265–2300 附近 | 无地形底色 + 政权领土染色（最近聚落 + 连通性修正）。 |
| 2300–2430 附近 | 政权边界、地形线、道路、战争路线、首都标记；`activePolities` 与 `atWar` 判断。 |
| 2430–2482 | 聚落节点：`supportAt`（当前玩家支持度）、半径公式 `5+min(7,sqrt(pop+1)*0.45)`、节点 class/坐标、选中环、白色外圈、地形填充、首都/院舍标记。 |
| 2455–2470 附近 | 聚落文字、人口、**支持度数字**：支持度 >=10 取整，<10 保留 1 位；字号按圆半径和位数自动缩小；在节点最后插入 `node-support`，确保 `node.querySelector('text')` 仍是名称。 |
| 2473–2482 | 悬停提示：聚落名、所属政权、人口、本派支持（精确到 1 位小数）。 |
| 2483–2505 | 图例（政权色、地形、支持度说明、道路/首都/选中）。 |

### 4.5 界面里几个重要状态

- `state`：服务器 `/Game/State` 或 `/Game/Command` 返回的完整视图状态，是页面的单一数据来源。
- `sessionId`：进程内会话标识；刷新时放在 `sessionStorage` 的 `linguatide.current` 里。
- `selectedSettlementId`：全页唯一的“当前聚落”；地图、聚落卡、行动抽屉、行动命令都靠它。
- `drawerGroup`：当前打开的行动分组（`develop`、`startaction`、`lobby` 等）；“查看全部”生成 `all`。
- `pendingCollapsed`：待办弹窗是否被用户收起；收起后右下角出现“展开”chip。
- `tutorialRuntime`：教程进度（步骤、起始年、起始聚落），持久化在 `localStorage["linguatide.tutorial.v1."+worldId]`。
- `mapView = {k,x,y}`：当前缩放倍数与 viewBox 平移量；世界坐标 → viewBox 的映射为 `k*world - x/y`。

---

## 5. B 组测试代码说明

### 5.1 `SchoolSystemTests.cs`（1,627 行，51 个 Fact）

| 行段 | 覆盖内容 |
|---|---|
| 61–152 | 三种主张加载、玩家初始资产与候选聚落、建舍条件（槽位/人口/工期）。 |
| 154–287 | 顺化讲学涨支持 + 改词、保育 5 年档案、印坊升级与传抄、通译 +15 互通、通译派 1 格容量。 |
| 288–367 | 立说 3 年版本、同门分裂（2 所院舍 → 分裂；不足 2 所 → 只扣支持）。 |
| 369–585 | 游说冷却/接触；流亡；受任接受；镇压预警/殉道/顺从/地下；保育派预警更早。 |
| 598–745 | 合宗 3 年关系、委托履约/违约、边缘化/历史化、学派状态可快照。 |
| 746–1033 | 行动点、待办阻塞时 skip 被拒、5 年论辩冷却、相邻挑战、三域克制、定域次年结算、受任/论辩待办生成与处理。 |
| 1034–1153 | 发展 rally/notes、专属扣名望与时代门槛、争夺 5 年共享冷却、失败不耗行动点/冷却。 |
| 1154–1470 | 院舍自动支持/名望、治理台账、镇压到期解除、同文专属影响采纳、游说成功进入候选、国家学派建立/失效/续期。 |
| 1470–1627 | 升级链（书院→印坊→电台）工期/容量/旧功能保留/条件失败。 |

### 5.2 `AiSchoolTests.cs`（231 行，9 个 Fact）

- 24–65：B0 学派生成、决策日志合法。
- 66–131：同种子世界完全可复现、不同种子不同；玩家两所院舍触发 AI 在第 30/60 年出现“异见者”。
- 132–190：压力场有界；AI 接受受邀；AI 按“高后果抽样”响应查封。
- 191–230：关系更新、共享镇压的 TACIT 关系；ArgmaxPolicy 只能显式注入，世界状态不保存策略模式。

### 5.3 `V113HealthTests.cs`（416 行，16 个 Fact）

v1.13 新功能的跨模块回归：AI 能把词形传出自身聚落、AI 成长/论辩/续经典、玩家停滞后仍能成长、AI 不越容量、AI 间论辩、国家学派在 300 年内建立、镇压/讲学门禁、官方一致率计算、初始学派组合、讲学许可、翻译效果在封锁/镇压时失效、闲置院舍支持止于 80/名望自动增益递减、已是国家学派时不能游说等。

### 5.4 测试怎么读

1. 用 `GameConfig.Load()` 和 `SimulationEngine.NewWorld(...)` 或测试辅助构造一个小世界。
2. `[Fact]` 方法先 `Arrange`（建学派/院舍/关系/冷却），再调用某个 School 服务，最后 `Assert` 状态字段和返回值。
3. 测试同时是规则文档：例如 `Translation_TongYiCostsOneCapacitySlot` 直接对应“B 组界面为什么通译派容量成本显示 1、其他派显示 2”。
4. 共 76 个 B 组 Fact（51+9+16），都是普通 xUnit、内存世界，不需要 SQL Server；SQL 集成测试归 C 组。

---

## 6. 常见改动应该改哪里

| 想做的改动 | 引擎入口 | 界面/测试入口 |
|---|---|---|
| 增加/调整一种持续行动（讲学、保育等） | `SchoolActionService.StartAction`、`AddLanguageModifiers`、`ApplyPostLanguageEffects`；开关权限在 `HasLecturePermission` | `renderSchool` 的“启动行动”按钮组；`SchoolSystemTests` 加一个 Fact |
| 增加一次性“发展/专属/争夺” | `SchoolActService.Develop/Exclusive/Compete`，配置门槛在 `ConfigModels/balance`（A 组） | `renderSchool` 对应分组与按钮；`DEVELOP_ACTION_NAME` 等中文标签；测试加在 `SchoolSystemTests` |
| 增加待办事件类型 | `SchoolPendingDecisionService.Generate` + `Resolve` 的 switch 分支 + 新 `PendingDecision` | 待办弹窗无需写死选项（按 `first.Options` 循环），但若新增“需过滤掉已选”的持久状态，要同步 `pendingQueue` |
| 增加 AI 行为 | `AiSchoolService.BuildCandidates` / `ExecuteCandidate`；尽量复用现有服务 | 无需改 UI；`AiSchoolTests` 和 `V113HealthTests` 回归 |
| 改学派名望/支持/容量规则 | `SchoolService` 的 `Capacity`、`SupportPopulation`、`ChangeStanding`；年度支持在 `SchoolActionService.SettleAnnualSupport` | 前端 `renderSchool` 的预判需同步，否则“按钮可点但后端拒绝”；必须有测试 |
| 改界面展示 | `Index.cshtml` 对应 `render*` 函数；状态只改服务器返回值，不在前端永久缓存派生值 | 浏览器验证：教程、待办、AP、地图、词库展开状态 |
| 改存档/接口 | 不归 B；由 C 的 `GameController`/`GameAppService` 做，B 只按接口发包 | 不要在 `Index.cshtml` 里修改 `WorldState` 的字段定义 |

---

## 7. 代码讲解时的建议顺序

1. `SchoolService`：解释“学派是什么、支持/容量/名望怎么算、院舍阶梯”。
2. `SchoolActionService`：解释“为什么每年只有 2 个行动点，行动如何先排队再在次年生效”。
3. `SchoolReactionService` + `SchoolPendingDecisionService`：解释“政治压力和玩家选择如何变成待办/论辩”。
4. `SchoolActService` + `AiSchoolService`：解释“一次性经营行为”和“AI 与玩家同规则”。
5. `SchoolYearService`：把上面所有服务按年度 Tick 串起来。
6. `Index.cshtml`：按“菜单 → 地图 → 聚落 → 角色 → 行动抽屉 → 待办 → 存档/事件”的顺序讲状态如何变成 DOM。
7. 测试：用 2 个最有代表性的 Fact 说明“规则有可执行验证”。

> 小提示：逐行讲解时不要真的逐行念。每个函数选“输入是什么、改了哪些 State 字段、输入非法时怎么返回、哪些行是与其它模块的边界”四点即可；本文各表的行号能帮助你随时跳回源码。
