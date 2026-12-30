using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Politics;
using LinguaTide.Engine.Random;

namespace LinguaTide.Engine.Schools
{
    /// <summary>
    /// v1.13：学派待处理事件（必须立刻处理，未处理不得推进）。
    /// 来源：① 政权查封（已有 PendingSeizureYear 到期）② 受任邀请（Pending 且未过期）
    ///      ③ 新造：学派竞争（名望/支持差距带来的挑战）、查封预警（政权镇压前奏）、时代转折提示（可收起）。
    /// 处理方式：ResolvePending 按选项结算；未在当年处理，可在同一年继续处理，但推进会被阻止。
    /// </summary>
    public sealed class SchoolPendingDecisionService
    {
        private readonly GameConfig _config;
        private readonly SchoolService _schools;
        private readonly SchoolReactionService _reactions;
        private readonly PoliticsYearService _politics;

        public SchoolPendingDecisionService(GameConfig config, SchoolService schools,
            SchoolReactionService reactions = null, PoliticsYearService politics = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _schools = schools ?? throw new ArgumentNullException(nameof(schools));
            _reactions = reactions ?? new SchoolReactionService(config, schools);
            _politics = politics ?? new PoliticsYearService(config);
        }

        // ---------- 查询 ----------

        public List<PendingDecision> Blockers(WorldState world)
        {
            if (world == null || world.PendingDecisions == null) return new List<PendingDecision>();
            return world.PendingDecisions
                .Where(d => d.RequiresYield && string.Equals(d.Kind, "BLOCKER", StringComparison.OrdinalIgnoreCase))
                .OrderBy(d => d.Id).ToList();
        }

        public bool HasBlockers(WorldState world)
        {
            return Blockers(world).Count > 0;
        }

        public PendingDecision CurrentBlocker(WorldState world)
        {
            return Blockers(world).FirstOrDefault();
        }

        // ---------- 生成（每年在年度结算后调用） ----------

        public void Generate(WorldState world, int year)
        {
            if (world == null) return;
            if (world.PendingDecisions == null) world.PendingDecisions = new List<PendingDecision>();
            School player = _schools.GetPlayerSchool(world);
            if (player == null || player.Status != SchoolStatus.Active)
            {
                // v1.13：无玩家学派的 B0 子集里也驱动 AI 随机事件（两者同规则，不因缺玩家而跳过）。
                GenerateAiRandomEvents(world, year);
                return;
            }

            // 0) 去年定域的挑战次年结算（石头剪刀布）。
            SettleDueDuels(world, year);
            // 1) 查封到期：有待查封院舍且执行年已到，或政权镇压行动正在针对本派且当年预警。
            GenerateSeizures(world, player, year);
            // 2) 受任邀请：Pending 且未过期（政权复盘后发出）。
            GenerateAppointments(world, player, year);
            // 3) 新造：学派竞争挑战（与对手名望/支持差距、或被对手压制）——一年一次，冷却 5 年。
            GenerateRivalChallenges(world, player, year);
            // 4) 信众请愿——一年一次，冷却 10 年。
            GenerateFaithfulWaves(world, player, year);
            // 5) 额外随机事件（NOTICE，不阻断）：学者投奔、流言、迁徙、资助、疫病等（玩家）。
            GenerateRandomEvents(world, player, year);
            // 6) v1.13：AI 学派也吃同一套随机事件（同模板、同规则、同间隔，不做玩家专属作弊）。
            GenerateAiRandomEvents(world, year);
        }

        /// <summary>
        /// v1.13 额外随机事件：每年 12% 概率从模板池抽 1 条 NOTICE（不阻断推进；可收起）。
        /// 模板池与条件（合理触发）：学者投奔（支持≥20）、流言（有支持≥10）、义学资助（有书院）、
        /// 文风之争（本聚落有其他学派）、方言歌谣/民间口述（本地认同≥60）、疫病（有活跃书院）。
        /// </summary>
        private void GenerateRandomEvents(WorldState world, School player, int year)
        {
            if (world.PendingDecisions.Count(d => !d.RequiresYield && d.Kind == "NOTICE") >= MaxNoticesPerYear) return;
            // v1.13：每 5–10 年触发一次（按确定性哈希决定下一次年份，不足间隔则跳过）。
            if (world.Cooldowns == null) world.Cooldowns = new Dictionary<string, int>();
            int nextYear;
            string nextKey = RandomEventNextKey + player.Id;
            if (world.Cooldowns.TryGetValue(nextKey, out nextYear) && year < nextYear) return;

            var supports = world.SchoolSupports.Where(s => s.SchoolId == player.Id && s.Value > 0).ToList();
            if (supports.Count == 0) return;
            var active = world.SchoolSupports.Where(s => s.SchoolId == player.Id && s.Value >= 10)
                .OrderByDescending(s => s.Value).ToList();
            var strong = supports.Where(s => s.Value >= 20).OrderByDescending(s => s.Value).ToList();
            bool hasHouse = world.Houses.Any(h => h.SchoolId == player.Id && h.State == HouseState.Active);
            bool localRival = supports.Any(s => world.Schools.Any(o => o.Id != player.Id
                && o.Status == SchoolStatus.Active && _schools.Support(world, o.Id, s.SettlementId) > 0));
            // 按条件构造候选池（顺序固定，确定性）
            var pool = new List<string>();
            if (strong.Count > 0) pool.Add("SCHOLAR_DEFECTION");
            if (active.Count > 0) pool.Add("RUMOR");
            if (hasHouse && supports.Count > 0) pool.Add("PATRON");
            if (localRival) pool.Add("STYLE_DISPUTE");
            if (active.Count > 0) pool.Add("FOLK_ORAL");
            if (hasHouse) pool.Add("PLAGUE");
            if (pool.Count == 0) return;

            int pick = (int)Math.Floor(HashRng.Uniform01(world.Seed, year, "SCHOOL_RANDOM_EVENT", "pick", player.Id, 0) * pool.Count);
            pick = Math.Max(0, Math.Min(pool.Count - 1, pick));
            string kind = pool[pick];
            // 记录下一次允许发生的年份（5–10 年间隔，确定性）。
            int gap = RandomEventMinGapYears + (int)Math.Floor(
                HashRng.Uniform01(world.Seed, year, "SCHOOL_RANDOM_EVENT", "gap", player.Id, 0)
                * (RandomEventMaxGapYears - RandomEventMinGapYears + 1));
            gap = Math.Max(RandomEventMinGapYears, Math.Min(RandomEventMaxGapYears, gap));
            world.Cooldowns[nextKey] = year + gap;

            // v1.13：文风之争/方言歌谣/疫病 改为“任意有本派支持的聚落”（按确定性哈希挑一个），不再固定取支持最高的。
            var anySupported = supports.OrderBy(x => x.SettlementId).ToList();
            Func<string, SchoolSupport> pickAny = tag =>
            {
                if (anySupported.Count == 0) return null;
                double u = HashRng.Uniform01(world.Seed, year, "SCHOOL_RANDOM_EVENT_ANY", tag, player.Id, 0);
                int idx = (int)Math.Floor(u * anySupported.Count);
                idx = Math.Max(0, Math.Min(anySupported.Count - 1, idx));
                return anySupported[idx];
            };

            switch (kind)
            {
                case "SCHOLAR_DEFECTION":
                    {
                        var s = strong[0];
                        Settlement st = world.Settlements.FirstOrDefault(x => x.Id == s.SettlementId);
                        if (st == null) break;
                        world.PendingDecisions.Add(RandomNotice(world, year, "SCHOLAR_DEFECTION",
                            "他邦学者来投 " + player.Name, st,
                            st.Name + " 有一位游学之士前来投奔，愿为本派讲授经典，但所求束脩不菲。",
                            new List<PendingOption>
                            {
                                new PendingOption { Code = "Compile", Label = "收留并整理讲义", Hint = "名望 +1；须付束脩，该聚落支持 −1" },
                                new PendingOption { Code = "Decline", Label = "婉拒", Hint = "不花束脩，但失去其讲学之利（无变化）" }
                            }));
                        break;
                    }
                case "RUMOR":
                    {
                        var s = active.OrderBy(x => x.Value).First();
                        Settlement st = world.Settlements.FirstOrDefault(x => x.Id == s.SettlementId);
                        if (st == null) break;
                        world.PendingDecisions.Add(RandomNotice(world, year, "RUMOR",
                            "市井流言：本派教义走样", st,
                            "聚落间传开一则对本派不利的流言，教义被说成「异端邪说」。",
                            new List<PendingOption>
                            {
                                new PendingOption { Code = "Clarify", Label = "公开澄清", Hint = "该聚落支持 +2；但大张旗鼓引官府注意，名望 −0.3" },
                                new PendingOption { Code = "Ignore", Label = "不加理会", Hint = "该聚落支持 −2；但免了风头，名望 +0.2" }
                            }));
                        break;
                    }
                case "PATRON":
                    {
                        var s = active.FirstOrDefault() ?? supports[0];
                        Settlement st = world.Settlements.FirstOrDefault(x => x.Id == s.SettlementId);
                        if (st == null) break;
                        world.PendingDecisions.Add(RandomNotice(world, year, "PATRON",
                            "士绅捐资兴学", st,
                            st.Name + " 的士绅愿捐资助本派修缮馆舍，但要求以本派名义立碑颂德。",
                            new List<PendingOption>
                            {
                                new PendingOption { Code = "Accept", Label = "受捐修馆", Hint = "名望 +1；但受人恩惠，该聚落支持 −0.5" },
                                new PendingOption { Code = "Decline", Label = "婉谢", Hint = "保持清望：名望 +0.5，不欠人情" }
                            }));
                        break;
                    }
                case "STYLE_DISPUTE":
                    {
                        var s = pickAny("style_dispute");
                        if (s == null) break;
                        Settlement st = world.Settlements.FirstOrDefault(x => x.Id == s.SettlementId);
                        if (st == null) break;
                        world.PendingDecisions.Add(RandomNotice(world, year, "STYLE_DISPUTE",
                            "文风之争：本派与异派在" + st.Name + "论战", st,
                            "两派文风冲突，当地百姓围观评理——胜负未卜，避战也损声望。",
                            new List<PendingOption>
                            {
                                new PendingOption { Code = "Engage", Label = "迎战", Hint = "按名望对比可能小胜（支持 +2，名望 +0.5）或小损（支持 −1，名望 −0.3）" },
                                new PendingOption { Code = "Avoid", Label = "避战", Hint = "不进不退：该聚落支持 −1，名望 −0.2" }
                            }));
                        break;
                    }
                case "FOLK_ORAL":
                    {
                        var s = pickAny("folk_oral");
                        if (s == null) break;
                        Settlement st = world.Settlements.FirstOrDefault(x => x.Id == s.SettlementId);
                        if (st == null) break;
                        world.PendingDecisions.Add(RandomNotice(world, year, "FOLK_ORAL",
                            "方言歌谣流传", st,
                            "乡里流传起了用本地话唱的歌谣，可为本派传扬词形。",
                            new List<PendingOption>
                            {
                                new PendingOption { Code = "Adopt", Label = "采录成谱", Hint = "该聚落支持 +1、名望 +0.5；但须依乡俗，将本派范本改动一例 → 名望 −0.3" },
                                new PendingOption { Code = "Ignore", Label = "不闻不问", Hint = "不涉俗务：无变化" }
                            }));
                        break;
                    }
                default: // PLAGUE
                    {
                        var s = pickAny("plague");
                        if (s == null) break;
                        Settlement st = world.Settlements.FirstOrDefault(x => x.Id == s.SettlementId);
                        if (st == null) break;
                        world.PendingDecisions.Add(RandomNotice(world, year, "PLAGUE",
                            "疫病袭聚：书院停课", st,
                            st.Name + " 爆发疫病，院舍闭门停课。",
                            new List<PendingOption>
                            {
                                new PendingOption { Code = "OpenClinic", Label = "施药济贫", Hint = "名望 +1、该聚落支持 +1；但施药劳师，名望 −0.5，净 +0.5" },
                                new PendingOption { Code = "Close", Label = "闭门避疫", Hint = "该聚落支持 −2；但省下开销，名望 +0.3" }
                            }));
                        break;
                    }
            }
        }

        /// <summary>
        /// v1.13：AI 学派随机事件（与玩家同一模板/同一间隔/同一效果，AI 用固定策略自行选最有利选项）。
        /// 注意：只对 AI 生成，不会进入玩家的待办（不影响玩家进度）；AI 的选项结算走同一份 DetermineOutcome。
        /// </summary>
        private void GenerateAiRandomEvents(WorldState world, int year)
        {
            if (world.Year < 30) return; // 开局前 30 年没有 AI 学派
            foreach (var school in world.Schools.Where(s => s.Status == SchoolStatus.Active && !s.IsPlayer)
                .OrderBy(s => s.Id).ToList())
            {
                string nextKey = RandomEventNextKey + school.Id;
                int nextYear;
                if (world.Cooldowns != null && world.Cooldowns.TryGetValue(nextKey, out nextYear) && year < nextYear) continue;

                var supports = world.SchoolSupports.Where(s => s.SchoolId == school.Id && s.Value > 0).ToList();
                if (supports.Count == 0) continue;
                var active = world.SchoolSupports.Where(s => s.SchoolId == school.Id && s.Value >= 10)
                    .OrderByDescending(s => s.Value).ToList();
                var strong = supports.Where(s => s.Value >= 20).OrderByDescending(s => s.Value).ToList();
                bool hasHouse = world.Houses.Any(h => h.SchoolId == school.Id && h.State == HouseState.Active);
                bool localRival = supports.Any(s => world.Schools.Any(o => o.Id != school.Id
                    && o.Status == SchoolStatus.Active && _schools.Support(world, o.Id, s.SettlementId) > 0));
                var pool = new List<string>();
                if (strong.Count > 0) pool.Add("SCHOLAR_DEFECTION");
                if (active.Count > 0) pool.Add("RUMOR");
                if (hasHouse && supports.Count > 0) pool.Add("PATRON");
                if (localRival) pool.Add("STYLE_DISPUTE");
                if (active.Count > 0) pool.Add("FOLK_ORAL");
                if (hasHouse) pool.Add("PLAGUE");
                if (pool.Count == 0) continue;

                int pick = (int)Math.Floor(HashRng.Uniform01(world.Seed, year, "SCHOOL_RANDOM_EVENT", "ai_pick", school.Id, 0) * pool.Count);
                pick = Math.Max(0, Math.Min(pool.Count - 1, pick));
                string kind = pool[pick];
                var anySupported = supports.OrderBy(x => x.SettlementId).ToList();
                Func<string, SchoolSupport> pickAny = tag =>
                {
                    if (anySupported.Count == 0) return null;
                    double u = HashRng.Uniform01(world.Seed, year, "SCHOOL_RANDOM_EVENT_ANY_AI", tag, school.Id, 0);
                    int idx = (int)Math.Floor(u * anySupported.Count);
                    idx = Math.Max(0, Math.Min(anySupported.Count - 1, idx));
                    return anySupported[idx];
                };
                SchoolSupport sup = null;
                switch (kind)
                {
                    case "SCHOLAR_DEFECTION": sup = strong[0]; break;
                    case "RUMOR": sup = active.OrderBy(x => x.Value).First(); break;
                    case "PATRON": sup = active.FirstOrDefault() ?? supports[0]; break;
                    default: sup = pickAny(kind.ToLowerInvariant()); break;
                }
                if (sup == null) continue;
                Settlement st = world.Settlements.FirstOrDefault(x => x.Id == sup.SettlementId);
                if (st == null) continue;

                int gap = RandomEventMinGapYears + (int)Math.Floor(
                    HashRng.Uniform01(world.Seed, year, "SCHOOL_RANDOM_EVENT", "ai_gap", school.Id, 0)
                    * (RandomEventMaxGapYears - RandomEventMinGapYears + 1));
                gap = Math.Max(RandomEventMinGapYears, Math.Min(RandomEventMaxGapYears, gap));
                if (world.Cooldowns == null) world.Cooldowns = new Dictionary<string, int>();
                world.Cooldowns[nextKey] = year + gap;

                // AI 自行选择：按当前状态挑得分最高选项（与玩家使用同一套效果）。
                string aiOption = PickAiOption(world, school, kind, sup.SettlementId);
                ResolveRandomNotice(world, school, new PendingDecision { Type = kind, SettlementId = sup.SettlementId, Id = 0 }, aiOption);
                _schools.AddEvent(world, year, "RANDOM_EVENT_AI",
                    school.Name + " 遭遇随机事件「" + RandomEventTitle(kind) + "」，选择「" + RandomEventChoiceName(kind) + "」",
                    school.Id, sup.SettlementId);
            }
        }

        private static string RandomEventTitle(string kind)
        {
            switch (kind)
            {
                case "SCHOLAR_DEFECTION": return "他邦学者来投";
                case "RUMOR": return "市井流言";
                case "PATRON": return "士绅捐资兴学";
                case "STYLE_DISPUTE": return "文风之争";
                case "FOLK_ORAL": return "方言歌谣";
                default: return "疫病袭聚";
            }
        }

        private static string RandomEventChoiceName(string kind)
        {
            switch (kind)
            {
                case "SCHOLAR_DEFECTION": return "收留并整理讲义";
                case "RUMOR": return "公开澄清";
                case "PATRON": return "受捐修馆";
                case "STYLE_DISPUTE": return "迎战";
                case "FOLK_ORAL": return "采录成谱";
                default: return "施药济贫";
            }
        }

        private string PickAiOption(WorldState world, School school, string kind, int settlementId)
        {
            switch (kind)
            {
                case "SCHOLAR_DEFECTION": return "Compile";
                case "RUMOR": return "Clarify";
                case "PATRON": return "Accept";
                case "STYLE_DISPUTE": return "Engage";
                case "FOLK_ORAL": return "Adopt";
                default: return "OpenClinic";
            }
        }

        private static PendingDecision RandomNotice(WorldState world, int year, string type, string title,
            Settlement settlement, string description, List<PendingOption> options)
        {
            return new PendingDecision
            {
                Id = world.NextDecisionId++,
                Kind = "NOTICE",
                RequiresYield = false,
                Type = type,
                SettlementId = settlement != null ? settlement.Id : 0,
                Year = year,
                Title = title,
                Description = description,
                Options = options
            };
        }

        // ---------- 冷却（每年记一次，按事件类型/目标） ----------

        /// <summary>冷却检查：上一次同类事件发生距本年是否已达冷却年数。</summary>
        private static bool OnCooldown(WorldState world, int year, string type, int targetId, int cooldownYears)
        {
            return OnCooldownKey(world, year, type + ":" + targetId, cooldownYears);
        }

        private static bool OnCooldownKey(WorldState world, int year, string key, int cooldownYears)
        {
            if (cooldownYears <= 0) return false;
            int lastYear;
            if (world.Cooldowns != null && world.Cooldowns.TryGetValue(key, out lastYear))
                return year - lastYear < cooldownYears;
            return false;
        }

        private static void RecordCooldown(WorldState world, int year, string type, int targetId)
        {
            if (world.Cooldowns == null) world.Cooldowns = new Dictionary<string, int>();
            world.Cooldowns[type + ":" + targetId] = year;
        }

        private void GenerateSeizures(WorldState world, School player, int year)
        {
            // 政权已宣布即将查封（PendingSeizureYear 已到执行年）的院舍 → BLOCKER。
            var due = world.Houses
                .Where(h => h.SchoolId == player.Id && h.State == HouseState.Active
                    && h.PendingSeizureYear.HasValue && h.PendingSeizureYear.Value <= year)
                .OrderBy(h => h.Id).ToList();
            // 同时把「刚收到 1 年预警」也列为待处理（让玩家提前选；但可在预警年不选、到期前仍可处理）。
            var warned = world.Houses
                .Where(h => h.SchoolId == player.Id && h.State == HouseState.Active
                    && h.PendingSeizureYear.HasValue && h.PendingSeizureYear.Value > year)
                .OrderBy(h => h.Id).ToList();
            foreach (var group in warned.Concat(due).GroupBy(h => h.PendingSeizureYear.Value)
                .OrderBy(g => g.Key))
            {
                var houses = group.ToList();
                int polityId = 0;
                foreach (var h in houses)
                {
                    var st = world.Settlements.FirstOrDefault(s => s.Id == h.SettlementId);
                    if (st != null) { polityId = st.PolityId; break; }
                }
                if (polityId == 0) continue;
                if (world.PendingDecisions.Any(d => d.Type == "SEIZURE" && d.PolityId == polityId
                    && d.Year >= year - 2 && d.RequiresYield))
                {
                    // 同一政权同一轮已有待处理 → 更新年份，不重复生成。
                    var existing = world.PendingDecisions.First(d => d.Type == "SEIZURE" && d.PolityId == polityId && d.RequiresYield);
                    existing.Year = Math.Min(existing.Year, year);
                    continue;
                }
                Polity polity = world.Polities.FirstOrDefault(p => p.Id == polityId);
                string polityName = polity != null ? polity.Name : "政权";
                world.PendingDecisions.Add(new PendingDecision
                {
                    Id = world.NextDecisionId++,
                    Kind = "BLOCKER",
                    RequiresYield = true,
                    Type = "SEIZURE",
                    PolityId = polityId,
                    HouseId = houses[0].Id,
                    SettlementId = houses[0].SettlementId,
                    Year = year,
                    Title = polityName + " 拟查封 " + player.Name + " 的 " + houses.Count + " 所院舍",
                    Description = "第 " + group.Key + " 年执行查封。你必须立刻选择应对方式，否则无法推进时间。",
                    Options = new List<PendingOption>
                    {
                        new PendingOption { Code = "Comply", Label = "顺从", Hint = "保住院舍；本派在该国支持 −30%、名望 −10；此后不得在该国运行冲突行动" },
                        new PendingOption { Code = "GoUnderground", Label = "转地下", Hint = "院舍转地下：不占槽位、效果减半、不再被查封、不增长名望" },
                        new PendingOption { Code = "Martyr", Label = "殉道", Hint = "失去院舍；名望 +20；该国正统性下降、全境支持回升 10 年" },
                        new PendingOption { Code = "Exile", Label = "流亡", Hint = "院舍迁往最近有槽位且无镇压的聚落" }
                    }
                });
            }
        }

        private void GenerateAppointments(WorldState world, School player, int year)
        {
            foreach (var offer in world.AppointmentOffers.Where(o => o.SchoolId == player.Id
                && o.State == "Pending" && o.ExpiresYear >= year).OrderBy(o => o.Id).ToList())
            {
                if (world.PendingDecisions.Any(d => d.Type == "APPOINTMENT" && d.OfferId == offer.Id && d.RequiresYield))
                    continue;
                Polity polity = world.Polities.FirstOrDefault(p => p.Id == offer.PolityId);
                Settlement st = world.Settlements.FirstOrDefault(s => s.Id == offer.SettlementId);
                world.PendingDecisions.Add(new PendingDecision
                {
                    Id = world.NextDecisionId++,
                    Kind = "BLOCKER",
                    RequiresYield = true,
                    Type = "APPOINTMENT",
                    PolityId = offer.PolityId,
                    OfferId = offer.Id,
                    SettlementId = offer.SettlementId,
                    Year = year,
                    Title = (polity != null ? polity.Name : "政权") + " 向 " + player.Name + " 发出受任邀请",
                    Description = "邀请在 " + (st != null ? st.Name : "该聚落") + " 开设书院；第 " + offer.ExpiresYear
                        + " 年前答复。接受后临时容量 +1、境内顺化讲学合法且无需许可。",
                    Options = new List<PendingOption>
                    {
                        new PendingOption { Code = "Accept", Label = "接受", Hint = "名望 +5，该政权正统性 +5；5 年内须在邀约聚落运行本派书院" },
                        new PendingOption { Code = "Decline", Label = "拒绝", Hint = "不产生效果，该政权本次复盘不再邀请" }
                    }
                });
            }
        }

        private const int RivalChallengeCooldownYears = 5;
        private const int FaithfulWaveCooldownYears = 10;
        private const int MaxNoticesPerYear = 2;
        /// <summary>额外随机事件：每年触发概率、每类冷却、合计最多 2 条/年。</summary>
        /// <summary>随机事件节奏：不再每年小概率触发，而是“每 5–10 年一次”的间隔触发。</summary>
        private const int RandomEventMinGapYears = 5;
        private const int RandomEventMaxGapYears = 10;
        /// <summary>上次随机事件年份的冷却键前缀；由此推算下一次允许发生的年份。</summary>
        private const string RandomEventNextKey = "RANDOM_EVENT_NEXT:";
        private const int MaxRandomEventsPerYear = 1;
        /// <summary>出示经典（CiteCanon）的有效窗口：立说后的年数。</summary>
        public const int CanonFreshYears = 30;

        /// <summary>双方是否有“同政权或相邻”的支持聚落（用于放宽对手挑战门槛）。</summary>
        private bool HasSamePolityOrAdjacentSupport(WorldState world, School rival, School player)
        {
            var rivalIds = RivalSettlementIds(world, rival);
            if (rivalIds.Count == 0) return false;
            foreach (var sup in world.SchoolSupports.Where(x => x.SchoolId == player.Id && x.Value > 0))
                if (IsSamePolityOrAdjacent(world, sup.SettlementId, rivalIds)) return true;
            return false;
        }

        private void GenerateRivalChallenges(WorldState world, School player, int year)
        {
            // 学派竞争：对手（在册）名望高且本派受其支持压制时，每年按确定性概率发起“挑战”事件。
            // 冷却：对手类型冷却 5 年（同一时期只可能有一场未处理的挑战）。
            if (!world.AiSchoolsEnabled) return;
            if (world.PendingDecisions.Any(d => d.Type == "RIVAL_CHALLENGE" && d.RequiresYield)) return;
            if (OnCooldown(world, year, "RIVAL_CHALLENGE", player.Id, RivalChallengeCooldownYears)) return;
            // v1.13：两派之间挑战 5 年只能一次（与“玩家是否先发起过”共用同一对冷却）。
            // 需要先确定对手：下面按名望最高者挑战；若这对冷却中则停手。
            var rivals = world.Schools.Where(s => s.Id != player.Id && s.Status == SchoolStatus.Active)
                .OrderByDescending(s => s.Standing).ThenBy(s => s.Id).ToList();
            if (rivals.Count == 0) return;
            School rival = rivals[0];
            double overlap = 0;
            foreach (var sup in world.SchoolSupports.Where(s => s.SchoolId == player.Id && s.Value > 0))
            {
                double rv = _schools.Support(world, rival.Id, sup.SettlementId);
                if (rv > 0) overlap += Math.Min(sup.Value, rv);
            }
            bool dominated = rival.Standing >= Math.Max(25, player.Standing + 10) || overlap >= 30
                || HasSamePolityOrAdjacentSupport(world, rival, player);
            if (!dominated) return;
            double roll = HashRng.Uniform01(world.Seed, year, "SCHOOL_CHALLENGE",
                "rival:" + rival.Id, player.Id, 0);
            if (roll >= 0.15) return; // 每年 15% 概率发难，避免年年打断
            RecordCooldown(world, year, "RIVAL_CHALLENGE", player.Id);
            RecordCooldown(world, year, "DUEL_PAIR", PairKey(player.Id, rival.Id));
            // v1.13：挑战范围放宽到「同政权 / 相邻聚落」——找本派有支持、且与对手同国或相邻的聚落。
            // 对手与玩家毫无交集（既无共同支持、也不同国/不相邻）则不挑战。
            bool overlapOut;
            int settlementId = FindChallengeSettlement(world, rival, player, out overlapOut);
            if (settlementId == 0) return;
            // 对手发起时，该聚落玩家必须也有支持（否则是“打上门来”但不是玩家主场）。
            if (_schools.Support(world, player.Id, settlementId) <= 0) return;
            Settlement st = world.Settlements.FirstOrDefault(s => s.Id == settlementId);
            // 石头剪刀布：对手已选对决域（玩家看不到），次年生效。
            world.PendingDecisions.Add(new PendingDecision
            {
                Id = world.NextDecisionId++,
                Kind = "BLOCKER",
                RequiresYield = true,
                Type = "RIVAL_CHALLENGE",
                TargetSchoolId = rival.Id,
                SettlementId = settlementId,
                Year = year,
                Challenger = "RIVAL",
                Azimuth = PickRivalField(world, rival, year, "rival:" + rival.Id),
                EffectiveYear = year + 1,
                Title = rival.Name + " 在 " + (st != null ? st.Name : "本派聚落") + " 挑战 " + player.Name,
                Description = "对手发起对经典正统的挑战。选择本年应对方式后，双方对决于次年结算：词形胜经典，经典胜仪式，仪式胜词形。",
                Options = FieldOptions(d => d)
            });
        }

        /// <summary>对手出招：按难度分布随机决定对决域，隐藏于玩家。</summary>
        public static string PickRivalField(WorldState world, School rival, int year, string tag)
        {
            double roll = HashRng.Uniform01(world.Seed, year, "SCHOOL_CHALLENGE_FIELD", tag, rival.Id, 0);
            if (roll < 0.34) return "Lexicon";
            if (roll < 0.67) return "Canon";
            return "Rite";
        }

        private static List<PendingOption> FieldOptions(Func<string, string> labelFor)
        {
            return new List<PendingOption>
            {
                new PendingOption { Code = "Debate", Label = "公开答辩", Hint = "在聚落公开讲学辩论：按名望对比可能压制对手或反被削弱" },
                new PendingOption { Code = "CiteCanon", Label = "出示经典", Hint = "以本派范本词形回应（需新鲜经典，立说后 30 年内）" },
                new PendingOption { Code = "Field:Lexicon", Label = "比词形", Hint = "以本派用词与对方争字面（词形胜经典）" },
                new PendingOption { Code = "Field:Canon", Label = "比经典", Hint = "以本派范本经典争正统（经典胜仪式）" },
                new PendingOption { Code = "Field:Rite", Label = "比仪式", Hint = "以本派讲学传帮制度争人心（仪式胜词形）" }
            };
        }

        /// <summary>石头剪刀布：Lexicon ⊃ Canon ⊃ Rite ⊃ Lexicon。</summary>
        public static string FieldBeats(string mine, string theirs)
        {
            if (mine == theirs) return "draw";
            if (mine == "Lexicon" && theirs == "Canon") return "win";
            if (mine == "Canon" && theirs == "Rite") return "win";
            if (mine == "Rite" && theirs == "Lexicon") return "win";
            return "lose";
        }

        private void GenerateFaithfulWaves(WorldState world, School player, int year)
        {
            // 信众请愿（NOTICE，可收起不阻断推进）：
            //   条件：某聚落本派支持 ∈ [8, 15)（有支持但很弱）；且在册学派数 ≥ 2（有人可招募）。
            //   冷却：冷却 10 年；且每年最多 1 条 NOTICE。
            if (world.PendingDecisions.Any(d => d.Type == "FAITHFUL_WAVE" && d.Year == year)) return;
            if (world.PendingDecisions.Count(d => !d.RequiresYield && d.Kind == "NOTICE") >= MaxNoticesPerYear) return;
            if (OnCooldown(world, year, "FAITHFUL_WAVE", player.Id, FaithfulWaveCooldownYears)) return;
            if (world.Schools.Count(s => s.Status == SchoolStatus.Active) < 2) return;
            var weak = world.SchoolSupports
                .Where(s => s.SchoolId == player.Id && s.Value >= 8 && s.Value < 15)
                .OrderBy(s => s.Value).ThenBy(s => s.SettlementId).FirstOrDefault();
            if (weak == null) return;
            Settlement st = world.Settlements.FirstOrDefault(s => s.Id == weak.SettlementId);
            if (st == null) return;
            RecordCooldown(world, year, "FAITHFUL_WAVE", player.Id);
            world.PendingDecisions.Add(new PendingDecision
            {
                Id = world.NextDecisionId++,
                Kind = "NOTICE",
                RequiresYield = false,
                Type = "FAITHFUL_WAVE",
                SettlementId = weak.SettlementId,
                Year = year,
                Title = st.Name + " 信众请愿挽留 " + player.Name,
                Description = "该聚落本派支持仅剩 " + weak.Value.ToString("0.0") + "，本地士绅请求开讲。可收起，不阻止推进。",
                Options = new List<PendingOption>
                {
                    new PendingOption { Code = "Consolation", Label = "安抚信众", Hint = "在该聚落支持 +3（不可超过 100）" },
                    new PendingOption { Code = "Ignore", Label = "暂不理会", Hint = "无变化" }
                }
            });
        }

        // ---------- 处理 ----------

        public PlayerCommandResult Resolve(WorldState world, School player, int decisionId, string optionCode)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            if (player == null) return PlayerCommandResult.Fail("NO_SCHOOL", "学派不存在");
            if (world.PendingDecisions == null) world.PendingDecisions = new List<PendingDecision>();
            PendingDecision decision = decisionId > 0
                ? world.PendingDecisions.FirstOrDefault(d => d.Id == decisionId)
                : world.PendingDecisions.OrderBy(d => d.Id).FirstOrDefault(d => d.RequiresYield)
                    ?? world.PendingDecisions.OrderBy(d => d.Id).FirstOrDefault();
            if (decision == null)
                return PlayerCommandResult.Fail("NO_PENDING", "没有待处理事件");
            if (decision.Options != null && decision.Options.Count > 0
                && decision.Options.All(o => !string.Equals(o.Code, optionCode, StringComparison.OrdinalIgnoreCase)))
                return PlayerCommandResult.Fail("BAD_OPTION", "无效的选项");

            PlayerCommandResult result;
            switch (decision.Type)
            {
                case "SEIZURE":
                    result = ResolveSeizure(world, player, decision, optionCode);
                    break;
                case "APPOINTMENT":
                    result = ResolveAppointment(world, player, decision, optionCode);
                    break;
                case "RIVAL_CHALLENGE":
                case "RIVAL_CHALLENGE_OUT":
                    result = ResolveRivalChallengeField(world, player, decision, optionCode);
                    break;
                case "FAITHFUL_WAVE":
                    result = ResolveFaithfulWave(world, player, decision, optionCode);
                    break;
                case "SCHOLAR_DEFECTION":
                case "RUMOR":
                case "PATRON":
                case "STYLE_DISPUTE":
                case "FOLK_ORAL":
                case "PLAGUE":
                    result = ResolveRandomNotice(world, player, decision, optionCode);
                    break;
                default:
                    result = PlayerCommandResult.Ok("PENDING_RESOLVED", "已处理事件");
                    break;
            }
            // 对决域“定域”结果保留到次年结算；其余成功处理移出待办。
            bool isDuel = decision.Type == "RIVAL_CHALLENGE" || decision.Type == "RIVAL_CHALLENGE_OUT";
            if (result != null && result.Success && isDuel && !string.IsNullOrEmpty(decision.PlayerField))
            {
                // 已定域：不再阻断，保留到次年 SettleDueDuels 结算。
                decision.RequiresYield = false;
                return result;
            }
            if (result != null && result.Success)
            {
                world.PendingDecisions.Remove(decision);
            }
            return result;
        }

        private PlayerCommandResult ResolveSeizure(WorldState world, School player, PendingDecision d, string option)
        {
            SuppressionResponse response;
            switch ((option ?? string.Empty).ToLowerInvariant())
            {
                case "comply": response = SuppressionResponse.Comply; break;
                case "gounderground": response = SuppressionResponse.GoUnderground; break;
                case "martyr": response = SuppressionResponse.Martyr; break;
                case "exile": response = SuppressionResponse.Exile; break;
                default: return PlayerCommandResult.Fail("BAD_OPTION", "未知的查封应对选项");
            }
            // 若执行年未到：先标记为“已决定”对应选项的方式——这里直接按选项立即生效（转地下/顺从/殉道/流亡）。
            // 把 PendingSeizureYear 统一置为当前年，以便 RespondPressure 可执行。
            foreach (var h in world.Houses.Where(h => h.SchoolId == player.Id && h.PendingSeizureYear.HasValue
                && h.State == HouseState.Active))
            {
                if (world.Settlements.Any(s => s.Id == h.SettlementId && s.PolityId == d.PolityId))
                    h.PendingSeizureYear = world.Year;
            }
            PlayerCommandResult result = _reactions.RespondPressure(world, player, d.PolityId, response);
            if (result.Success)
            {
                _schools.AddEvent(world, world.Year, "PENDING_RESOLVED",
                    player.Name + " 处理查封事件（" + d.PolityId + "）：" + option, player.Id, d.SettlementId);
            }
            return result;
        }

        private PlayerCommandResult ResolveAppointment(WorldState world, School player, PendingDecision d, string option)
        {
            bool accept = string.Equals(option, "Accept", StringComparison.OrdinalIgnoreCase);
            PlayerCommandResult result = _reactions.RespondAppointment(world, player, d.OfferId, accept);
            if (result.Success && !accept)
            {
                _schools.AddEvent(world, world.Year, "PENDING_RESOLVED",
                    player.Name + " 拒绝受任邀请 #" + d.OfferId, player.Id, d.SettlementId);
            }
            return result;
        }

        /// <summary>
        /// 挑战事件：本年只“定域”（选决斗域 → 次年结算），不再当年立刻出结果。
        /// 旧选项 Debate/CiteCanon/Yield/Withdraw 仍保留兼容（Direct 立即结算），但界面只提供三个域选项。
        /// </summary>
        private PlayerCommandResult ResolveRivalChallengeField(WorldState world, School player, PendingDecision d, string option)
        {
            // 对决域选项：Field:Lexicon / Field:Canon / Field:Rite
            if (option != null && option.StartsWith("Field:", StringComparison.OrdinalIgnoreCase))
            {
                string field = option.Substring(6);
                if (field != "Lexicon" && field != "Canon" && field != "Rite")
                    return PlayerCommandResult.Fail("BAD_OPTION", "未知的对决域");
                d.PlayerField = field;
                d.Decided = false; // 待次年结算
                // 本年不再移出待办；不阻断推进（It已定域），在 SettleDueDuels 结算时移除。
                d.RequiresYield = false;
                return PlayerCommandResult.Ok("DUEL_FIELD_CHOSEN",
                    "已选对决域「" + FieldName(field) + "」，将于第 " + d.EffectiveYear + " 年与对手结算");
            }
            // 兼容旧选项（自查/旧脚本）
            return ResolveRivalChallenge(world, player, d, option);
        }

        private PlayerCommandResult ResolveRivalChallenge(WorldState world, School player, PendingDecision d, string option)
        {
            School rival = world.Schools.FirstOrDefault(s => s.Id == d.TargetSchoolId);
            Settlement st = world.Settlements.FirstOrDefault(s => s.Id == d.SettlementId);
            if (rival == null)
                return PlayerCommandResult.Ok("CHALLENGE_RESOLVED", "对手已不在册，事件自动解除");
            double mine = _schools.Support(world, player.Id, d.SettlementId);
            double theirs = _schools.Support(world, rival.Id, d.SettlementId);
            double pStand = player.Standing;
            double rStand = rival.Standing;
            switch ((option ?? string.Empty).ToLowerInvariant())
            {
                case "debate":
                    {
                        // 公开答辩：名望高者占优；胜则对方支持 −4 本派 +3 并 +名望；败则反之。
                        double chance = 0.5 + (pStand - rStand) / 200.0;
                        chance = Math.Max(0.15, Math.Min(0.85, chance));
                        double roll = HashRng.Uniform01(world.Seed, world.Year, "SCHOOL_CHALLENGE",
                            "debate:" + d.Id, player.Id, 0);
                        bool win = roll < chance;
                        if (win)
                        {
                            _schools.AddOrSetSupport(world, rival.Id, d.SettlementId, Math.Max(0, theirs - 4));
                            _schools.AddOrSetSupport(world, player.Id, d.SettlementId, Math.Min(100, mine + 3));
                            _schools.ChangeStanding(world, player, +1.0);
                            _schools.ChangeStanding(world, rival, -1.0);
                            _schools.AddEvent(world, world.Year, "RIVAL_CHALLENGE",
                                player.Name + " 公开答辩胜 " + rival.Name + (st != null ? "（" + st.Name + "）" : ""), player.Id, d.SettlementId);
                            return PlayerCommandResult.Ok("RIVAL_CHALLENGE_WON", "答辩成功：本聚落支持 +3，对手 −4，名望 +1");
                        }
                        _schools.AddOrSetSupport(world, player.Id, d.SettlementId, Math.Max(0, mine - 3));
                        _schools.AddOrSetSupport(world, rival.Id, d.SettlementId, Math.Min(100, theirs + 2));
                        _schools.ChangeStanding(world, player, -1.0);
                        _schools.ChangeStanding(world, rival, +0.5);
                        _schools.AddEvent(world, world.Year, "RIVAL_CHALLENGE",
                            player.Name + " 公开答辩不敌 " + rival.Name + (st != null ? "（" + st.Name + "）" : ""), player.Id, d.SettlementId);
                        return PlayerCommandResult.Ok("RIVAL_CHALLENGE_LOST", "答辩失败：本聚落支持 −3，对手 +2，名望 −1");
                    }
                case "citecanon":
                    {
                        // 出示经典：不再“立说过就一直有用”，有效期只有立说后的 30 年（新鲜度）。
                        // 新鲜时：本聚落支持 +2、名望 +0.5。
                        // 过期时：拿旧说压人站不住脚，改按“无准备”处理（象征性 −0.5 名望）。
                        CanonVersion cur = _schools.GetCurrentCanon(world, player.Id);
                        bool fresh = cur != null && cur.Version >= 2
                            && (world.Year - cur.CreatedYear) <= CanonFreshYears;
                        if (fresh)
                        {
                            _schools.AddOrSetSupport(world, player.Id, d.SettlementId, Math.Min(100, mine + 2));
                            _schools.ChangeStanding(world, player, 0.5);
                            _schools.AddEvent(world, world.Year, "RIVAL_CHALLENGE",
                                player.Name + " 以经典 v" + cur.Version + " 回应 " + rival.Name, player.Id, d.SettlementId);
                            return PlayerCommandResult.Ok("RIVAL_CHALLENGE_CITED",
                                "出示经典奏效（v" + cur.Version + "，第 " + cur.CreatedYear + " 年立，距今 "
                                + (world.Year - cur.CreatedYear) + " 年）：本聚落支持 +2，名望 +0.5");
                        }
                        _schools.ChangeStanding(world, player, -0.5);
                        _schools.AddEvent(world, world.Year, "RIVAL_CHALLENGE",
                            player.Name + " 出示的经典已陈旧（对手 " + rival.Name + "）", player.Id, d.SettlementId);
                        return PlayerCommandResult.Ok("RIVAL_CHALLENGE_IGNORED",
                            "经典已陈旧（需在立说后 " + CanonFreshYears + " 年内出示才有效）：名望 −0.5");
                    }
                case "withdraw":
                    {
                        _schools.AddEvent(world, world.Year, "RIVAL_CHALLENGE",
                            player.Name + " 撤回对 " + rival.Name + " 的挑战", player.Id, d.SettlementId);
                        return PlayerCommandResult.Ok("RIVAL_CHALLENGE_WITHDRAWN", "已撤回挑战");
                    }
                default:
                    {
                        _schools.AddOrSetSupport(world, player.Id, d.SettlementId, Math.Max(0, mine - 5));
                        _schools.ChangeStanding(world, player, -1.0);
                        _schools.AddEvent(world, world.Year, "RIVAL_CHALLENGE",
                            player.Name + " 暂避 " + rival.Name + " 的挑战" + (st != null ? "（" + st.Name + "）" : ""), player.Id, d.SettlementId);
                        return PlayerCommandResult.Ok("RIVAL_CHALLENGE_YIELDED", "暂避锋芒：本聚落支持 −5，名望 −1");
                    }
            }
        }

        private PlayerCommandResult ResolveRandomNotice(WorldState world, School player, PendingDecision d, string option)
        {
            string opt = (option ?? string.Empty).ToLowerInvariant();
            int sid = d.SettlementId;
            double cur = _schools.Support(world, player.Id, sid);
            switch (d.Type)
            {
                case "SCHOLAR_DEFECTION":
                    if (opt == "compile")
                    {
                        // 收留：名望 +1；束脩使该聚落支持净 −1
                        _schools.ChangeStanding(world, player, +1.0);
                        _schools.AddOrSetSupport(world, player.Id, sid, Math.Max(0, cur - 1));
                        return PlayerCommandResult.Ok("RANDOM_EVENT", "收留并整理讲义：名望 +1，该聚落支持 −1");
                    }
                    return PlayerCommandResult.Ok("RANDOM_EVENT", "婉拒学者：无变化");
                case "RUMOR":
                    if (opt == "clarify")
                    {
                        _schools.AddOrSetSupport(world, player.Id, sid, Math.Min(100, cur + 2));
                        _schools.ChangeStanding(world, player, -0.3);
                        return PlayerCommandResult.Ok("RANDOM_EVENT", "公开澄清：该聚落支持 +2，名望 −0.3");
                    }
                    _schools.AddOrSetSupport(world, player.Id, sid, Math.Max(0, cur - 2));
                    _schools.ChangeStanding(world, player, +0.2);
                    return PlayerCommandResult.Ok("RANDOM_EVENT", "未加理会：该聚落支持 −2，名望 +0.2");
                case "PATRON":
                    if (opt == "accept")
                    {
                        _schools.ChangeStanding(world, player, +1.0);
                        _schools.AddOrSetSupport(world, player.Id, sid, Math.Max(0, cur - 0.5));
                        return PlayerCommandResult.Ok("RANDOM_EVENT", "受捐修馆：名望 +1，该聚落支持 −0.5");
                    }
                    _schools.ChangeStanding(world, player, +0.5);
                    return PlayerCommandResult.Ok("RANDOM_EVENT", "婉谢捐资：名望 +0.5");
                case "STYLE_DISPUTE":
                    if (opt == "engage")
                    {
                        double chance = 0.5 + (player.Standing - 30) / 200.0;
                        chance = Math.Max(0.15, Math.Min(0.85, chance));
                        double roll = HashRng.Uniform01(world.Seed, world.Year, "SCHOOL_RANDOM_EVENT", "dispute:" + d.Id, player.Id, 0);
                        if (roll < chance)
                        {
                            _schools.AddOrSetSupport(world, player.Id, sid, Math.Min(100, cur + 2));
                            _schools.ChangeStanding(world, player, +0.5);
                            return PlayerCommandResult.Ok("RANDOM_EVENT", "文风之争小胜：该聚落支持 +2，名望 +0.5");
                        }
                        _schools.AddOrSetSupport(world, player.Id, sid, Math.Max(0, cur - 1));
                        _schools.ChangeStanding(world, player, -0.3);
                        return PlayerCommandResult.Ok("RANDOM_EVENT", "文风之争落败：该聚落支持 −1，名望 −0.3");
                    }
                    _schools.AddOrSetSupport(world, player.Id, sid, Math.Max(0, cur - 1));
                    _schools.ChangeStanding(world, player, -0.2);
                    return PlayerCommandResult.Ok("RANDOM_EVENT", "避战：该聚落支持 −1，名望 −0.2");
                case "FOLK_ORAL":
                    if (opt == "adopt")
                    {
                        _schools.AddOrSetSupport(world, player.Id, sid, Math.Min(100, cur + 1));
                        _schools.ChangeStanding(world, player, +0.5);
                        _schools.ChangeStanding(world, player, -0.3);
                        return PlayerCommandResult.Ok("RANDOM_EVENT", "采录成谱：该聚落支持 +1，名望净 +0.2");
                    }
                    return PlayerCommandResult.Ok("RANDOM_EVENT", "不闻不问：无变化");
                default: // PLAGUE
                    if (opt == "openclinic")
                    {
                        _schools.ChangeStanding(world, player, +1.0);
                        _schools.AddOrSetSupport(world, player.Id, sid, Math.Min(100, cur + 1));
                        _schools.ChangeStanding(world, player, -0.5);
                        return PlayerCommandResult.Ok("RANDOM_EVENT", "施药济贫：名望净 +0.5，该聚落支持 +1");
                    }
                    _schools.AddOrSetSupport(world, player.Id, sid, Math.Max(0, cur - 2));
                    _schools.ChangeStanding(world, player, +0.3);
                    return PlayerCommandResult.Ok("RANDOM_EVENT", "闭门避疫：该聚落支持 −2，名望 +0.3");
            }
        }

        private PlayerCommandResult ResolveFaithfulWave(WorldState world, School player, PendingDecision d, string option)
        {
            if (string.Equals(option, "Consolation", StringComparison.OrdinalIgnoreCase))
            {
                double cur = _schools.Support(world, player.Id, d.SettlementId);
                _schools.AddOrSetSupport(world, player.Id, d.SettlementId, Math.Min(100, cur + 3));
                _schools.AddEvent(world, world.Year, "FAITHFUL_WAVE",
                    player.Name + " 安抚 " + (world.Settlements.FirstOrDefault(s => s.Id == d.SettlementId)?.Name ?? "本地") + " 信众",
                    player.Id, d.SettlementId);
                return PlayerCommandResult.Ok("FAITHFUL_WAVE_CONCILED", "信众得到安抚：该聚落支持 +3");
            }
            return PlayerCommandResult.Ok("FAITHFUL_WAVE_IGNORED", "已忽略信众请愿");
        }

        // ---------- 学派竞争（玩家主动挑战对手） ----------

        /// <summary>
        /// 找挑战落点：优先两派都有的支持聚落；否则取本派有支持且与对手支持聚落同政权或相邻的聚落。
        /// 返回 0 表示无处可挑战。
        /// </summary>
        public int FindChallengeSettlement(WorldState world, School rival, School player, out bool overlap)
        {
            overlap = false;
            int best = 0;
            double bestScore = -1;
            foreach (var sup in world.SchoolSupports.Where(s => s.SchoolId == rival.Id && s.Value > 0))
            {
                double mine = _schools.Support(world, player.Id, sup.SettlementId);
                if (mine > 0 && mine + sup.Value > bestScore)
                {
                    bestScore = mine + sup.Value;
                    best = sup.SettlementId;
                }
            }
            if (best > 0) { overlap = true; return best; }
            // 同政权 / 相邻
            var rivalSettlements = RivalSettlementIds(world, rival);
            foreach (var sup in world.SchoolSupports.Where(s => s.SchoolId == player.Id && s.Value > 0)
                .OrderByDescending(s => s.Value).ThenBy(s => s.SettlementId))
            {
                if (!IsSamePolityOrAdjacent(world, sup.SettlementId, rivalSettlements)) continue;
                return sup.SettlementId;
            }
            return 0;
        }

        public List<int> RivalSettlementIds(WorldState world, School rival)
        {
            var ids = new HashSet<int>();
            foreach (var s in world.SchoolSupports.Where(x => x.SchoolId == rival.Id && x.Value > 0))
                ids.Add(s.SettlementId);
            foreach (var h in world.Houses.Where(h => h.SchoolId == rival.Id && h.State != HouseState.Destroyed))
                ids.Add(h.SettlementId);
            return ids.ToList();
        }

        /// <summary>settlementId 所属政权 与 rivalIds 中任一聚落同政权，或经一条通路直达。</summary>
        public bool IsSamePolityOrAdjacent(WorldState world, int settlementId, List<int> rivalIds)
        {
            Settlement me = world.Settlements.FirstOrDefault(s => s.Id == settlementId);
            if (me == null || rivalIds == null || rivalIds.Count == 0) return false;
            foreach (int rid in rivalIds)
            {
                Settlement r = world.Settlements.FirstOrDefault(s => s.Id == rid);
                if (r == null) continue;
                if (me.PolityId == r.PolityId) return true;
                if (world.Routes.Any(t => (t.FromSettlementId == me.Id && t.ToSettlementId == r.Id)
                    || (t.FromSettlementId == r.Id && t.ToSettlementId == me.Id))) return true;
            }
            return false;
        }

        public PlayerCommandResult RivalChallenge(WorldState world, School player, int rivalId)
        {
            if (player == null) return PlayerCommandResult.Fail("NO_SCHOOL", "学派不存在");
            School rival = world.Schools.FirstOrDefault(s => s.Id == rivalId && s.Id != player.Id
                && s.Status == SchoolStatus.Active);
            if (rival == null) return PlayerCommandResult.Fail("NO_TARGET", "目标学派不存在或不在册");
            if (world.PendingDecisions.Any(d => d.Type == "RIVAL_CHALLENGE" && d.RequiresYield))
                return PlayerCommandResult.Fail("CHALLENGE_PENDING", "已有一场学派挑战待处理，先处理完再进行新的挑战");
            // v1.13：两派之间挑战 5 年只能一次（双向共用一个冷却键，按两派 Id 排序）。
            if (OnCooldownKey(world, world.Year, "DUEL_PAIR:" + PairKey(player.Id, rival.Id), RivalChallengeCooldownYears))
                return PlayerCommandResult.Fail("CHALLENGE_COOLDOWN", "与 " + rival.Name + " 的挑战 5 年内只能发起一次");
            // v1.13：挑战范围放宽为「同一政权 / 相邻聚落」也可挑战（不要求两派同聚落都有支持）：
            //   ① 优先取两派都有支持的聚落；② 否则取本派有支持、且与对手支持聚落同国或相邻的聚落。
            bool hasOverlap;
            int settlementId = FindChallengeSettlement(world, rival, player, out hasOverlap);
            if (settlementId == 0)
                return PlayerCommandResult.Fail("NO_OVERLAP", "与对手既无共同支持聚落，也不同国或相邻，无法挑战");
            Settlement st = world.Settlements.FirstOrDefault(s => s.Id == settlementId);
            // 玩家发起：本年先选对决域（隐藏），对手次年应对后结算（石头剪刀布）。
            world.PendingDecisions.Add(new PendingDecision
            {
                Id = world.NextDecisionId++,
                Kind = "BLOCKER",
                RequiresYield = true,
                Type = "RIVAL_CHALLENGE_OUT",
                TargetSchoolId = rival.Id,
                SettlementId = settlementId,
                Year = world.Year,
                Challenger = "PLAYER",
                EffectiveYear = world.Year + 1,
                Title = player.Name + " 向 " + rival.Name + " 发起学派论辩",
                Description = "你发起挑战并在 " + (st != null ? st.Name : "该聚落") + " 选择对决域；对手将于次年应对并结算（词形胜经典，经典胜仪式，仪式胜词形）。",
                Options = FieldOptions(d => d)
            });
            RecordCooldown(world, world.Year, "DUEL_PAIR", PairKey(player.Id, rival.Id)); // 键 = DUEL_PAIR:<pairKey>
            _schools.AddEvent(world, world.Year, "RIVAL_CHALLENGE",
                player.Name + " 在 " + (st != null ? st.Name : "聚落") + " 挑战 " + rival.Name, player.Id, settlementId);
            return PlayerCommandResult.Ok("RIVAL_CHALLENGE_STARTED", "已发起挑战：请选择对决域，次年与对手结算", world.NextDecisionId - 1);
        }

        /// <summary>两派之间挑战冷却的共享键（与发起方向无关）。</summary>
        public static int PairKey(int a, int b)
        {
            return Math.Min(a, b) * 100000 + Math.Max(a, b);
        }

        // ---------- 次年结算（对决生效） ----------

        /// <summary>每年在生成新待办之前调用：结算去年选好“对决域”的挑战。</summary>
        public void SettleDueDuels(WorldState world, int year)
        {
            if (world == null || world.PendingDecisions == null) return;
            School player = _schools.GetPlayerSchool(world);
            if (player == null) return;
            foreach (var d in world.PendingDecisions
                .Where(x => x.EffectiveYear > 0 && x.EffectiveYear <= year
                    && (x.Type == "RIVAL_CHALLENGE" || x.Type == "RIVAL_CHALLENGE_OUT"))
                .OrderBy(x => x.Id).ToList())
            {
                if (string.IsNullOrEmpty(d.PlayerField) || d.Decided) continue;
                School rival = world.Schools.FirstOrDefault(s => s.Id == d.TargetSchoolId);
                if (rival == null || rival.Status != SchoolStatus.Active)
                {
                    world.PendingDecisions.Remove(d);
                    continue;
                }
                // 对手的域：对手发起时用已记录的 Azimuth；玩家发起时由引擎帮对手随机选一个（与玩家选择独立、隐藏）。
                string rivalField = !string.IsNullOrEmpty(d.Azimuth)
                    ? d.Azimuth
                    : PickRivalField(world, rival, year, "out:" + d.Id + ":" + rival.Id);
                string result = FieldBeats(d.PlayerField, rivalField);
                Settlement st = world.Settlements.FirstOrDefault(s => s.Id == d.SettlementId);
                string stName = st != null ? st.Name : "该聚落";
                int sid = d.SettlementId;
                double mine = _schools.Support(world, player.Id, sid);
                double theirs = _schools.Support(world, rival.Id, sid);
                if (result == "win")
                {
                    _schools.AddOrSetSupport(world, rival.Id, sid, Math.Max(0, theirs - 5));
                    _schools.AddOrSetSupport(world, player.Id, sid, Math.Min(100, mine + 4));
                    _schools.ChangeStanding(world, player, +1.5);
                    _schools.ChangeStanding(world, rival, -1.0);
                    _schools.AddEvent(world, year, "DUEL_RESULT",
                        player.Name + " 在" + FieldName(d.PlayerField) + "之争胜 " + rival.Name + "（" + FieldName(rivalField) + "，" + stName + "）",
                        player.Id, sid);
                    AddDuelNotice(world, year,
                        "论辩胜利：在" + FieldName(d.PlayerField) + "之争胜 " + rival.Name,
                        "（" + stName + "，对方以" + FieldName(rivalField) + "应对）本派支持 +4、名望 +1.5；对手支持 −5、名望 −1.0");
                }
                else if (result == "lose")
                {
                    _schools.AddOrSetSupport(world, player.Id, sid, Math.Max(0, mine - 4));
                    _schools.AddOrSetSupport(world, rival.Id, sid, Math.Min(100, theirs + 3));
                    _schools.ChangeStanding(world, player, -1.5);
                    _schools.ChangeStanding(world, rival, +1.0);
                    _schools.AddEvent(world, year, "DUEL_RESULT",
                        player.Name + " 在" + FieldName(d.PlayerField) + "之争负于 " + rival.Name + "（" + FieldName(rivalField) + "，" + stName + "）",
                        player.Id, sid);
                    AddDuelNotice(world, year,
                        "论辩失利：在" + FieldName(d.PlayerField) + "之争负于 " + rival.Name,
                        "（" + stName + "，对方以" + FieldName(rivalField) + "应对）本派支持 −4、名望 −1.5；对手支持 +3、名望 +1.0");
                }
                else
                {
                    _schools.AddEvent(world, year, "DUEL_RESULT",
                        player.Name + " 与 " + rival.Name + " 在" + FieldName(d.PlayerField) + "之争不分胜负（" + stName + "）",
                        player.Id, sid);
                    AddDuelNotice(world, year,
                        "论辩平局：与 " + rival.Name + " 在" + FieldName(d.PlayerField) + "之争不分胜负",
                        "（" + stName + "）双方均无支持与名望变化");
                }
                world.PendingDecisions.Remove(d);
            }
        }

        /// <summary>把玩家参与的论辩结果写入“上一年度与你有关的变化”，点击下一年后直接显示胜负。</summary>
        private static void AddDuelNotice(WorldState world, int year, string title, string detail)
        {
            if (world.LastChangeNotices == null) world.LastChangeNotices = new List<PlayerChangeNotice>();
            world.LastChangeNotices.Add(new PlayerChangeNotice
            {
                Year = year,
                Kind = "DUEL",
                Title = title,
                Detail = detail
            });
        }

        public static string FieldName(string field)
        {
            switch (field)
            {
                case "Lexicon": return "词形";
                case "Canon": return "经典";
                case "Rite": return "仪式";
                default: return field ?? "?";
            }
        }
    }
}
