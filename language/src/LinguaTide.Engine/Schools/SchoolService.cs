using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Random;

namespace LinguaTide.Engine.Schools
{
    /// <summary>
    /// 学派公共口径：创建、地形适配、支持度、容量、院舍/行动统计、经典版本与官方标准。
    /// 所有查询按 ID 稳定排序；本类不掷概率骰。
    /// </summary>
    public sealed class SchoolService
    {
        private readonly GameConfig _config;
        private readonly SchoolConf _conf;

        public SchoolService(GameConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _conf = config.Balance.School ?? throw new InvalidOperationException("balance.school 缺失");
        }

        public SchoolConf Conf { get { return _conf; } }

        // ---------- 院舍进阶口径（v1.13：书院 → 印坊 → 电台） ----------

        /// <summary>下一级院舍类型；电台已是最高级返回 null。</summary>
        public static HouseType? NextHouseType(HouseType type)
        {
            switch (type)
            {
                case HouseType.Academy: return HouseType.Printshop;
                case HouseType.Printshop: return HouseType.Radio;
                default: return null;
            }
        }

        /// <summary>院舍当前“算作”的类型：扩建施工期内按目标类型占位/计槽（slot 从动工起预留），
        /// 完成后 Type 已改为目标类型，两者一致。</summary>
        public static HouseType EffectiveHouseType(House house)
        {
            if (house == null) return HouseType.Academy;
            return house.UpgradeToType.HasValue ? house.UpgradeToType.Value : house.Type;
        }

        /// <summary>该聚落已占用的讲舍位数（按有效类型为书院；讲坛不占讲舍位）。</summary>
        public int LectureSlotCount(WorldState world, int settlementId)
        {
            return world.Houses.Count(h => h.SettlementId == settlementId
                && EffectiveHouseType(h) == HouseType.Academy
                && !h.IsPulpit
                && h.State != HouseState.Destroyed && h.State != HouseState.Underground);
        }

        /// <summary>该聚落已占用的传舍位数（按有效类型为印坊/电台）。excludeHouseId 用于扩建自身时排除自己。</summary>
        public int MediaSlotCount(WorldState world, int settlementId, int excludeHouseId = 0)
        {
            return world.Houses.Count(h => h.Id != excludeHouseId && h.SettlementId == settlementId
                && EffectiveHouseType(h) != HouseType.Academy
                && h.State != HouseState.Destroyed && h.State != HouseState.Underground);
        }

        /// <summary>同一学派同一聚落至多 1 所主院舍（讲坛除外，Destroyed 不计）。</summary>
        public bool HasMainHouseAt(WorldState world, int schoolId, int settlementId)
        {
            return world.Houses.Any(h => h.SchoolId == schoolId && h.SettlementId == settlementId
                && !h.IsPulpit && h.State != HouseState.Destroyed);
        }

        // ---------- 创建与开局 ----------

        public School CreatePlayerSchool(WorldState world, DoctrineCode doctrine, int startSettlementId,
            string name = null)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            if (world.Schools.Any(s => s.IsPlayer))
                throw new InvalidOperationException("世界中已存在玩家学派");
            Settlement settlement = world.Settlements.FirstOrDefault(s => s.Id == startSettlementId
                && s.Status == SettlementStatus.Active);
            if (settlement == null)
                throw new InvalidOperationException("起始聚落不存在或已废弃");
            DoctrineDef doctrineDef = _config.Doctrines[doctrine];

            var school = new School
            {
                Id = world.NextSchoolId++,
                Name = string.IsNullOrWhiteSpace(name) ? doctrineDef.Name + "派" : name,
                Doctrine = doctrine,
                IsPlayer = true,
                StartSettlementId = settlement.Id,
                Standing = _conf.InitialStanding,
                Status = SchoolStatus.Active,
                FoundedYear = world.Year
            };
            world.Schools.Add(school);
            AddOrSetSupport(world, school.Id, settlement.Id, _conf.InitialSupport);

            world.Houses.Add(new House
            {
                Id = world.NextHouseId++,
                SchoolId = school.Id,
                SettlementId = settlement.Id,
                Type = HouseType.Academy,
                State = HouseState.Active,
                StartYear = world.Year,
                CompleteYear = world.Year
            });

            CreateInitialCanon(world, school, settlement);
            EnsureRelations(world, school);
            AddEvent(world, world.Year, "SCHOOL_FOUNDED",
                school.Name + " 在 " + settlement.Name + " 创立",
                school.Id, settlement.Id);
            return school;
        }

        /// <summary>P5 自发涌现 AI 学派：建成 1 所书院、支持 40、名望 30、经典 v1。</summary>
        public School CreateAiSchool(WorldState world, DoctrineCode doctrine, int startSettlementId,
            string name = null)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            Settlement settlement = world.Settlements.FirstOrDefault(s => s.Id == startSettlementId
                && s.Status == SettlementStatus.Active);
            if (settlement == null) throw new InvalidOperationException("学派起始聚落不存在");
            if (world.Schools.Count(s => s.Status == SchoolStatus.Active) >= _conf.MaxSchools)
                return null;
            DoctrineDef doctrineDef = _config.Doctrines[doctrine];
            int id = world.NextSchoolId++;
            var school = new School
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(name) ? doctrineDef.Name + "宗" + id : name,
                Doctrine = doctrine,
                IsPlayer = false,
                StartSettlementId = settlement.Id,
                Standing = _config.Balance.AiSchool.InitialStanding,
                Status = SchoolStatus.Active,
                FoundedYear = world.Year
            };
            world.Schools.Add(school);
            AddOrSetSupport(world, school.Id, settlement.Id, _config.Balance.AiSchool.InitialSupport);
            world.Houses.Add(new House
            {
                Id = world.NextHouseId++,
                SchoolId = school.Id,
                SettlementId = settlement.Id,
                Type = HouseType.Academy,
                State = HouseState.Active,
                StartYear = world.Year,
                CompleteYear = world.Year
            });
            CreateInitialCanon(world, school, settlement);
            EnsureRelations(world, school);
            AddEvent(world, world.Year, "SCHOOL_FOUNDED",
                school.Name + " 在 " + settlement.Name + " 自发涌现", school.Id, settlement.Id);
            return school;
        }

        /// <summary>v1.13：开局补足到 4 个在册学派（含玩家）：即玩家 + 3 个 AI 学派
        /// （计划 2 同文、1 保育、1 通译；玩家占据其中一个名额时按表顺延补足）。
        /// 与玩家开局一致：初始支持 30、名望 30、经典 v1、1 所书院；各自落在不同聚落。</summary>
        public List<School> CreateInitialAiSchools(WorldState world, int playerSettlementId)
        {
            var created = new List<School>();
            if (world == null) return created;
            int active = world.Schools.Count(s => s.Status == SchoolStatus.Active);
            int room = Math.Max(0, _conf.MaxSchools - active);
            if (room <= 0) return created;
            // v1.13：开局 4 个在册学派（含玩家）= 2 同文 + 1 保育 + 1 通译。
            // 玩家已占一个名额时，按“2 同文 + 1 保育 + 1 通译”扣掉玩家主张后补剩余（不是简单取表前 room 个，
            // 否则玩家选保育会变成 2 同文 + 2 保育、没有通译）。
            var plan = new List<DoctrineCode> { DoctrineCode.TongWen, DoctrineCode.TongWen, DoctrineCode.BaoYu, DoctrineCode.TongYi };
            School playerSchool = GetPlayerSchool(world);
            if (playerSchool != null)
            {
                int idx = plan.IndexOf(playerSchool.Doctrine);
                if (idx >= 0) plan.RemoveAt(idx);
            }
            var used = new HashSet<int> { playerSettlementId };
            int seq = 1;
            foreach (var doctrine in plan)
            {
                if (created.Count >= room) break;
                int sid = PickInitialAiSettlement(world, doctrine, used);
                if (sid == 0) continue;
                used.Add(sid);
                School school = CreateAiSchool(world, doctrine, sid, MakeAiSchoolName(world, doctrine, seq++));
                if (school == null) continue;
                // 与玩家开局一致：支持 30、名望 30（覆盖 CreateAiSchool 的 40/30 默认值）。
                school.Standing = _conf.InitialStanding;
                AddOrSetSupport(world, school.Id, sid, _conf.InitialSupport);
                created.Add(school);
            }
            // 若四个名额没排满（地图聚落受限），用剩余适配位置补齐到满（同主张可重复）。
            while (created.Count < room)
            {
                int sid = PickInitialAiSettlement(world, DoctrineCode.TongWen, used);
                if (sid == 0) break;
                used.Add(sid);
                School school = CreateAiSchool(world, DoctrineCode.TongWen, sid, MakeAiSchoolName(world, DoctrineCode.TongWen, seq++));
                if (school == null) break;
                school.Standing = _conf.InitialStanding;
                AddOrSetSupport(world, school.Id, sid, _conf.InitialSupport);
                created.Add(school);
            }
            return created;
        }

        private int PickInitialAiSettlement(WorldState world, DoctrineCode doctrine, HashSet<int> used)
        {
            var settled = world.Settlements.Where(s => s.Status == SettlementStatus.Active
                && !used.Contains(s.Id)).OrderBy(s => s.Id).ToList();
            // 优先：适配该主张、且该聚落没有任何在册学派支持（开局时学校自己的 30 会落在这里）。
            foreach (var s in settled.OrderByDescending(s => DoctrineAffinity(world, doctrine, s.Id))
                .ThenBy(s => s.Population))
            {
                if (world.Schools.Any(sch => sch.Status == SchoolStatus.Active && Support(world, sch.Id, s.Id) > 0.5)) continue;
                return s.Id;
            }
            // 次选：只要不是同一个聚落就行
            foreach (var s in settled.OrderByDescending(s => s.Population))
                return s.Id;
            return 0;
        }

        /// <summary>v1.13：AI 学派取名——文言雅称，按主张分类，避免与既有学派重名。</summary>
        private static readonly Dictionary<DoctrineCode, string[]> AiSchoolNames = new Dictionary<DoctrineCode, string[]>
        {
            { DoctrineCode.TongWen, new[] { "崇正书院", "明伦精舍", "正名之派", "一统文脉", "官雅宗", "清雅之学", "同轨书院", "定音堂" } },
            { DoctrineCode.BaoYu, new[] { "守拙书院", "存古学舍", "乡音之派", "保土文脉", "素朴宗", "守正之学", "方言书院", "故土堂" } },
            { DoctrineCode.TongYi, new[] { "通译书院", "达意学舍", "译林之派", "融通文脉", "易言宗", "桥梁之学", "互译书院", "通好堂" } }
        };

        public string MakeAiSchoolName(WorldState world, DoctrineCode doctrine, int seq)
        {
            string[] pool;
            if (!AiSchoolNames.TryGetValue(doctrine, out pool) || pool == null || pool.Length == 0)
                pool = new[] { "无名书院" };
            var used = new HashSet<string>(world.Schools.Select(s => s.Name ?? string.Empty));
            for (int i = 0; i < pool.Length; i++)
            {
                string name = pool[(seq - 1 + i) % pool.Length];
                if (!used.Contains(name)) return name;
            }
            return pool[(seq - 1) % pool.Length] + "二";
        }

        /// <summary>v1.13：某学派灭亡（Historical）后满 40 年 → 自动重生一个（同主张、同起点区域的新学派）。</summary>
        public School TryRebirthHistoricalSchool(WorldState world, int year)
        {
            if (world == null) return null;
            // 只处理 AI 学派；每个 Historical 学派只重生一次（用 RebirthYear 标记已处理）。
            var dead = world.Schools.Where(s => s.Status == SchoolStatus.Historical && !s.IsPlayer
                && s.RebirthHandledYear == 0
                && s.HistoricalYear.HasValue && year - s.HistoricalYear.Value >= 40)
                .OrderBy(s => s.Id).ToList();
            if (dead.Count == 0) return null;
            if (world.Schools.Count(s => s.Status == SchoolStatus.Active) >= _conf.MaxSchools)
            {
                // 在册已满：标记为已处理，避免后续年重复尝试
                foreach (var d in dead) d.RebirthHandledYear = year;
                return null;
            }
            School corpse = dead[0];
            corpse.RebirthHandledYear = year;
            int sid = 0;
            foreach (var s in world.Settlements.Where(x => x.Status == SettlementStatus.Active)
                .OrderByDescending(x => DoctrineAffinity(world, corpse.Doctrine, x.Id))
                .ThenBy(x => x.Population).ThenBy(x => x.Id))
            {
                bool squatted = world.Schools.Any(sch => sch.Status == SchoolStatus.Active
                    && Support(world, sch.Id, s.Id) >= 30.0);
                if (squatted) continue;
                if (LectureSlotCount(world, s.Id) >= _conf.LectureSlots) continue;
                sid = s.Id;
                break;
            }
            if (sid == 0) return null;
            string name = MakeAiSchoolName(world, corpse.Doctrine, (int)(world.NextSchoolId + 1));
            School reborn = CreateAiSchool(world, corpse.Doctrine, sid, name);
            if (reborn == null) return null;
            reborn.Standing = _conf.InitialStanding;
            AddOrSetSupport(world, reborn.Id, sid, _conf.InitialSupport);
            AddEvent(world, year, "AI_SCHOOL_REBORN",
                reborn.Name + " 重现于世（承 " + corpse.Name + " 之主张 " + corpse.Doctrine + "）", reborn.Id, sid);
            return reborn;
        }

        public School GetPlayerSchool(WorldState world)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            return world.Schools.Where(s => s.IsPlayer).OrderBy(s => s.Id).FirstOrDefault();
        }

        public IReadOnlyList<School> GetActiveSchools(WorldState world)
        {
            return world.Schools.Where(s => s.Status == SchoolStatus.Active).OrderBy(s => s.Id).ToList();
        }

        public IReadOnlyList<SchoolStartSite> GetStartSites(WorldState world, DoctrineCode doctrine)
        {
            return world.Settlements
                .Where(s => s.Status == SettlementStatus.Active)
                .OrderByDescending(s => DoctrineAffinity(world, doctrine, s.Id))
                .ThenByDescending(s => s.Population)
                .ThenBy(s => s.Id)
                .Select(s => new SchoolStartSite
                {
                    SettlementId = s.Id,
                    SettlementName = s.Name,
                    Terrain = _config.Terrain(s.Terrain).Name,
                    PolityName = world.Polities.FirstOrDefault(p => p.Id == s.PolityId)?.Name,
                    Population = s.Population,
                    Affinity = DoctrineAffinity(world, doctrine, s.Id)
                })
                .ToList();
        }

        private void CreateInitialCanon(WorldState world, School school, Settlement settlement)
        {
            var forms = world.Lexicon
                .Where(e => e.SettlementId == settlement.Id)
                .OrderBy(e => e.MeaningId)
                .Select(e => new CanonForm
                {
                    MeaningId = e.MeaningId,
                    Form = e.CurrentForm,
                    FormTokens = new List<string>(e.FormTokens),
                    FormationType = e.FormationType,
                    ComponentsJson = e.ComponentsJson,
                    Gloss = e.Gloss
                }).ToList();
            world.Canons.Add(new SchoolCanon
            {
                SchoolId = school.Id,
                CurrentVersion = 1,
                Versions = new List<CanonVersion>
                {
                    new CanonVersion
                    {
                        Id = world.NextCanonVersionId++,
                        SchoolId = school.Id,
                        Version = 1,
                        CreatedYear = world.Year,
                        Note = "开局经典",
                        Forms = forms
                    }
                }
            });
        }

        // ---------- 地形适配与主张 ----------

        public double DoctrineAffinity(WorldState world, DoctrineCode doctrine, int settlementId)
        {
            Settlement settlement = world.Settlements.FirstOrDefault(s => s.Id == settlementId);
            if (settlement == null || settlement.Status != SettlementStatus.Active) return 1.0;
            DoctrineDef def = _config.Doctrines[doctrine];
            Polity polity = world.Polities.FirstOrDefault(p => p.Id == settlement.PolityId);
            bool favorable = def.FavorableTerrains.Contains(settlement.Terrain);
            if (def.StandardSourceFavorable && polity != null
                && polity.OfficialStandardSettlementId == settlement.Id)
                favorable = true;
            if (def.FavorableAutonomyLevel > 0 && settlement.AutonomyLevel >= def.FavorableAutonomyLevel)
                favorable = true;
            if (doctrine == DoctrineCode.BaoYu && settlement.IsBlockaded)
                favorable = true;
            if (doctrine == DoctrineCode.TongYi)
            {
                double avg = AverageIncidentPassability(world, settlement.Id);
                if (def.HubPassability > 0 && avg >= def.HubPassability) favorable = true;
                if ((polity != null && polity.IsAtWar) || HasOccupiedNeighbor(world, settlement))
                    favorable = true;
            }
            if (favorable) return def.FavorableMultiplier;
            if (def.UnfavorableTerrains.Contains(settlement.Terrain)) return def.UnfavorableMultiplier;
            return 1.0;
        }

        public bool IsFavorable(WorldState world, DoctrineCode doctrine, int settlementId)
        {
            return DoctrineAffinity(world, doctrine, settlementId)
                   > _config.Doctrines[doctrine].FavorableMultiplier - 1e-9;
        }

        private static bool HasOccupiedNeighbor(WorldState world, Settlement settlement)
        {
            foreach (var route in world.Routes)
            {
                int otherId = route.FromSettlementId == settlement.Id ? route.ToSettlementId
                    : route.ToSettlementId == settlement.Id ? route.FromSettlementId : 0;
                if (otherId == 0) continue;
                Settlement other = world.Settlements.FirstOrDefault(s => s.Id == otherId);
                if (other == null) continue;
                if (other.OccupiedByPolityId.HasValue) return true;
            }
            return false;
        }

        private static double AverageIncidentPassability(WorldState world, int settlementId)
        {
            var routes = world.Routes.Where(r => r.FromSettlementId == settlementId
                                                  || r.ToSettlementId == settlementId).ToList();
            if (routes.Count == 0) return 0;
            return routes.Average(r => r.Passability + r.InfraBonus);
        }

        // ---------- 支持度、名望、容量 ----------

        public double Support(WorldState world, int schoolId, int settlementId)
        {
            var entry = world.SchoolSupports.FirstOrDefault(s => s.SchoolId == schoolId
                                                                 && s.SettlementId == settlementId);
            return entry != null ? entry.Value : 0.0;
        }

        public void AddOrSetSupport(WorldState world, int schoolId, int settlementId, double value)
        {
            value = Clamp(value, 0, _conf.SupportMax);
            var entry = world.SchoolSupports.FirstOrDefault(s => s.SchoolId == schoolId
                                                                 && s.SettlementId == settlementId);
            if (entry == null)
            {
                world.SchoolSupports.Add(new SchoolSupport
                {
                    SchoolId = schoolId,
                    SettlementId = settlementId,
                    Value = value
                });
            }
            else
            {
                entry.Value = value;
            }
        }

        public double SupportPopulation(WorldState world, int schoolId)
        {
            double total = 0;
            foreach (var support in world.SchoolSupports.Where(s => s.SchoolId == schoolId))
            {
                Settlement settlement = world.Settlements.FirstOrDefault(s => s.Id == support.SettlementId);
                if (settlement == null || settlement.Status != SettlementStatus.Active) continue;
                total += settlement.Population * support.Value / 100.0;
            }
            return total;
        }

        public int EraCapacity(WorldState world)
        {
            var caps = _conf.CapacityEraCaps;
            // v1.11：与 60/150/240 时代轴对齐（原 50/120/180 与 v1.9 时间轴冲突）。
            if (world.Year < Timeline.ScriptYear) return caps[0];
            if (world.Year < Timeline.PrintYear) return caps[1];
            if (world.Year < Timeline.BroadcastYear) return caps[2];
            return caps[3];
        }

        public int Capacity(WorldState world, School school)
        {
            if (school == null) return 0;
            int raw = Math.Max(_conf.BaseCapacity,
                1 + (int)Math.Floor(SupportPopulation(world, school.Id) / _conf.SupportPerCapacity));
            int cap = Math.Min(EraCapacity(world), raw);
            if (HasActiveDelegation(world, school.Id)) cap += _conf.AppointmentCapacityBonus;
            return cap;
        }

        public int UsedCapacity(WorldState world, int schoolId)
        {
            int used = 0;
            foreach (var action in world.SchoolActions.Where(a => a.SchoolId == schoolId
                && (a.State == SchoolActionState.Queued || a.State == SchoolActionState.Active
                    || a.State == SchoolActionState.Withdrawing)))
            {
                House primary = world.Houses.FirstOrDefault(h => h.Id == action.HouseId);
                if (primary != null && primary.State == HouseState.Underground) continue;
                used += ActionCapacityCost(world, schoolId, action.Type);
            }
            used += world.CanonRevisions.Count(r => r.SchoolId == schoolId
                && r.State == CanonRevisionState.Pending);
            return used;
        }

        public int ActionCapacityCost(WorldState world, int schoolId, SchoolActionType type)
        {
            if (type != SchoolActionType.Translate) return 1;
            School school = world.Schools.FirstOrDefault(s => s.Id == schoolId);
            return school != null && school.Doctrine == DoctrineCode.TongYi
                ? _conf.TongYiTranslationCapacity : _conf.TranslationCapacity;
        }

        public int RemainingCapacity(WorldState world, School school)
        {
            return Math.Max(0, Capacity(world, school) - UsedCapacity(world, school.Id));
        }

        public int HouseCount(WorldState world, int schoolId)
        {
            return world.Houses.Count(h => h.SchoolId == schoolId && h.State != HouseState.Destroyed);
        }

        public int TotalHouseCount(WorldState world)
        {
            return world.Houses.Count(h => h.State != HouseState.Destroyed);
        }

        public bool HasActiveDelegation(WorldState world, int schoolId)
        {
            return world.LanguageCommissions.Any(c => c.SchoolId == schoolId
                && c.Type == CommissionTypeCode.LanguageDelegation
                && c.Active && c.EndYear > world.Year);
        }

        public bool HasActiveDelegation(WorldState world, int schoolId, int polityId)
        {
            return world.LanguageCommissions.Any(c => c.SchoolId == schoolId
                && c.PolityId == polityId && c.Type == CommissionTypeCode.LanguageDelegation
                && c.Active && c.EndYear > world.Year);
        }

        public bool HasActivePermit(WorldState world, int schoolId, int polityId)
        {
            return world.LanguageCommissions.Any(c => c.SchoolId == schoolId
                && c.PolityId == polityId && c.Type == CommissionTypeCode.LecturingPermit
                && c.Active && c.EndYear > world.Year);
        }

        public bool IsSchoolSuppressed(WorldState world, int schoolId, int polityId)
        {
            Polity polity = world.Polities.FirstOrDefault(p => p.Id == polityId);
            return polity != null && polity.SuppressedSchoolIds.Contains(schoolId);
        }

        public void ChangeStanding(WorldState world, School school, double delta)
        {
            school.Standing = Clamp(school.Standing + delta, _conf.StandingMin, _conf.StandingMax);
        }

        public bool IsLocked(WorldState world, int settlementId, int meaningId)
        {
            // P4 尚无政权正字法锁定；P7 在此接入 OrthographyLocks。
            return false;
        }

        // ---------- 经典与官方标准 ----------

        public SchoolCanon GetCanonRecord(WorldState world, int schoolId)
        {
            return world.Canons.FirstOrDefault(c => c.SchoolId == schoolId);
        }

        public CanonVersion GetCurrentCanon(WorldState world, int schoolId)
        {
            SchoolCanon canon = GetCanonRecord(world, schoolId);
            if (canon == null) return null;
            return canon.Versions.FirstOrDefault(v => v.Version == canon.CurrentVersion);
        }

        public CanonVersion GetCanonVersion(WorldState world, int schoolId, int version)
        {
            SchoolCanon canon = GetCanonRecord(world, schoolId);
            return canon == null ? null : canon.Versions.FirstOrDefault(v => v.Version == version);
        }

        public CanonVersion CreateCanonVersion(WorldState world, int schoolId, int version, int createdYear,
            string note, IEnumerable<CanonForm> forms)
        {
            SchoolCanon canon = GetCanonRecord(world, schoolId);
            if (canon == null) throw new InvalidOperationException("学派缺少经典记录");
            if (canon.Versions.Any(v => v.Version == version))
                throw new InvalidOperationException("经典版本已存在: v" + version);
            var copy = forms.OrderBy(f => f.MeaningId).Select(CloneForm).ToList();
            var created = new CanonVersion
            {
                Id = world.NextCanonVersionId++,
                SchoolId = schoolId,
                Version = version,
                CreatedYear = createdYear,
                Note = note,
                Forms = copy
            };
            canon.Versions.Add(created);
            canon.CurrentVersion = version;
            return created;
        }

        public static CanonForm CloneForm(CanonForm form)
        {
            return new CanonForm
            {
                MeaningId = form.MeaningId,
                Form = form.Form,
                FormTokens = form.FormTokens != null ? new List<string>(form.FormTokens) : new List<string>(),
                FormationType = form.FormationType,
                ComponentsJson = form.ComponentsJson,
                Gloss = form.Gloss
            };
        }

        /// <summary>官方标准：优先已采经典范本，否则官方标准源聚落当前词库。</summary>
        public CanonForm GetOfficialStandardForm(WorldState world, Polity polity, int meaningId)
        {
            if (polity == null) return null;
            if (polity.AdoptedSchoolId.HasValue && polity.AdoptedCanonVersion.HasValue)
            {
                CanonVersion version = GetCanonVersion(world, polity.AdoptedSchoolId.Value,
                    polity.AdoptedCanonVersion.Value);
                CanonForm form = version == null ? null
                    : version.Forms.FirstOrDefault(f => f.MeaningId == meaningId);
                if (form != null) return form;
            }
            LexiconEntry entry = world.Lexicon.FirstOrDefault(e => e.SettlementId ==
                polity.OfficialStandardSettlementId && e.MeaningId == meaningId);
            if (entry == null) return null;
            return new CanonForm
            {
                MeaningId = meaningId,
                Form = entry.CurrentForm,
                FormTokens = new List<string>(entry.FormTokens),
                FormationType = entry.FormationType,
                ComponentsJson = entry.ComponentsJson,
                Gloss = entry.Gloss
            };
        }

        public int OfficialStandardSourceId(WorldState world, Polity polity)
        {
            if (polity == null) return 0;
            if (polity.AdoptedSchoolId.HasValue && polity.AdoptedCanonVersion.HasValue)
                return 0; // 经典范本无聚落来源
            return polity.OfficialStandardSettlementId;
        }

        /// <summary>当前经典与某政权官方标准的词形一致数/可比较词数。</summary>
        public int CanonAgreementCount(WorldState world, School school, Polity polity, out int comparable)
        {
            comparable = 0;
            int agree = 0;
            CanonVersion canon = GetCurrentCanon(world, school.Id);
            if (canon == null || polity == null) return 0;
            foreach (var form in canon.Forms)
            {
                CanonForm official = GetOfficialStandardForm(world, polity, form.MeaningId);
                if (official == null) continue;
                comparable++;
                if (string.Equals(official.Form, form.Form, StringComparison.Ordinal)) agree++;
            }
            return agree;
        }

        // ---------- 关系 ----------

        public SchoolRelation GetOrCreateRelation(WorldState world, int a, int b)
        {
            if (a == b) throw new ArgumentException("不可与自身建立学派关系");
            int lo = Math.Min(a, b), hi = Math.Max(a, b);
            var relation = world.SchoolRelations.FirstOrDefault(r => r.SchoolAId == lo && r.SchoolBId == hi);
            if (relation != null) return relation;
            School sa = world.Schools.FirstOrDefault(s => s.Id == lo);
            School sb = world.Schools.FirstOrDefault(s => s.Id == hi);
            relation = new SchoolRelation
            {
                SchoolAId = lo,
                SchoolBId = hi,
                RelationValue = sa != null && sb != null && sa.Doctrine == sb.Doctrine ? -20 : 0,
                State = "NONE",
                LastUpdatedYear = world.Year
            };
            world.SchoolRelations.Add(relation);
            return relation;
        }

        public void EnsureRelations(WorldState world, School school)
        {
            foreach (var other in world.Schools.Where(s => s.Id != school.Id).OrderBy(s => s.Id))
                GetOrCreateRelation(world, school.Id, other.Id);
        }

        public SchoolPolityRelation GetOrCreatePolityRelation(WorldState world, int schoolId, int polityId)
        {
            var relation = world.SchoolPolityRelations.FirstOrDefault(r => r.SchoolId == schoolId
                && r.PolityId == polityId);
            if (relation != null) return relation;
            relation = new SchoolPolityRelation
            {
                SchoolId = schoolId,
                PolityId = polityId,
                Value = 0
            };
            world.SchoolPolityRelations.Add(relation);
            return relation;
        }

        /// <summary>
        /// v1.13：政权关系唯一写入口——调整某学派在某政权的“接纳度”（−100..+100）。
        /// 所有 +/- 都从这里走，并写一条 world 事件（供前端与“上一年变化”展示来由）。
        /// </summary>
        public SchoolPolityRelation ChangePolityRelation(WorldState world, int schoolId, int polityId,
            double delta, int year, string cause)
        {
            var relation = GetOrCreatePolityRelation(world, schoolId, polityId);
            double before = relation.Value;
            relation.Value = Clamp(before + delta, -100, 100);
            if (Math.Abs(relation.Value - before) > 1e-9)
            {
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = "POLITY_RELATION",
                    Title = cause + "：对 " + (world.Schools.FirstOrDefault(x => x.Id == schoolId)?.Name ?? "学派")
                        + " 接纳度 " + (delta > 0 ? "+" : "") + delta.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)
                        + "（现 " + relation.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "）",
                    Description = cause,
                    PolityId = polityId,
                    PayloadJson = "{\"schoolId\":" + schoolId + "}"
                });
            }
            return relation;
        }

        /// <summary>v1.13：读某学派在某政权的接纳度（无记录返回 0）。</summary>
        public double PolityRelationValue(WorldState world, int schoolId, int polityId)
        {
            var relation = world.SchoolPolityRelations.FirstOrDefault(r => r.SchoolId == schoolId
                && r.PolityId == polityId);
            return relation != null ? relation.Value : 0;
        }

        /// <summary>
        /// 学派边缘化：连续 20 年无未毁院舍转 Marginalized，再 20 年转 Historical。
        /// 玩家记录仍是同一条（IsPlayer 恒为 1 条），只改变在册与可操作性。
        /// </summary>
        public void SettleMarginalization(WorldState world, int year)
        {
            foreach (var school in world.Schools.Where(s => s.Status != SchoolStatus.Historical)
                .OrderBy(s => s.Id))
            {
                bool hasHouse = world.Houses.Any(h => h.SchoolId == school.Id
                    && h.State != HouseState.Destroyed);
                if (hasHouse)
                {
                    school.NoHouseYears = 0;
                    continue;
                }
                if (school.Status == SchoolStatus.Marginalized)
                {
                    school.NoHouseYears++;
                    if (school.NoHouseYears >= 40)
                    {
                        school.Status = SchoolStatus.Historical;
                        school.HistoricalYear = year;
                    }
                    continue;
                }
                school.NoHouseYears++;
                if (school.NoHouseYears >= 20)
                {
                    school.Status = SchoolStatus.Marginalized;
                    AddEvent(world, year, "SCHOOL_MARGINALIZED",
                        school.Name + " 连续 20 年无院舍，转为边缘化", school.Id, null);
                }
            }
        }

        // ---------- 工具 ----------

        public void AddEvent(WorldState world, int year, string type, string title,
            int? schoolId, int? settlementId)
        {
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = type,
                Title = title,
                Description = title,
                SettlementId = settlementId,
                PayloadJson = schoolId.HasValue ? "{\"schoolId\":" + schoolId.Value + "}" : null
            });
        }

        public static double Clamp(double value, double min, double max)
        {
            return value < min ? min : (value > max ? max : value);
        }
    }
}
