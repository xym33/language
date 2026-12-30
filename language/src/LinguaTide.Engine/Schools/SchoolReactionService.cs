using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Random;

namespace LinguaTide.Engine.Schools
{
    /// <summary>
    /// 立说、分裂、游说及被动反应。P4 只处理玩家可触发的部分；政权邀请/镇压的来源在 P6/P7 接入。
    /// </summary>
    public sealed class SchoolReactionService
    {
        private readonly GameConfig _config;
        private readonly SchoolService _schools;
        private readonly SchoolConf _conf;

        public SchoolReactionService(GameConfig config, SchoolService schools)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _schools = schools ?? throw new ArgumentNullException(nameof(schools));
            _conf = config.Balance.School;
        }

        // ---------- 立说 ----------

        public PlayerCommandResult ReviseCanon(WorldState world, School school,
            List<CanonChangeRequest> requests)
        {
            if (school == null) return PlayerCommandResult.Fail("NO_SCHOOL", "玩家学派不存在");
            if (school.Status != SchoolStatus.Active)
                return PlayerCommandResult.Fail("SCHOOL_INACTIVE", "学派已不在册");
            if (school.Standing < _conf.CanonMinStanding)
                return PlayerCommandResult.Fail("STANDING_TOO_LOW",
                    "名望不足 " + _conf.CanonMinStanding + "，不能立说");
            if (requests == null || requests.Count == 0)
                return PlayerCommandResult.Fail("NO_CHANGES", "立说至少需要选择 1 个词");
            if (requests.Count > _conf.CanonMaxChanges)
                return PlayerCommandResult.Fail("TOO_MANY_CHANGES", "一次立说至多改 " + _conf.CanonMaxChanges + " 个词");
            if (_schools.UsedCapacity(world, school.Id) + 1 > _schools.Capacity(world, school))
                return PlayerCommandResult.Fail("NO_CAPACITY", "立说需要 1 格容量");

            CanonVersion current = _schools.GetCurrentCanon(world, school.Id);
            if (current == null) return PlayerCommandResult.Fail("NO_CANON", "学派缺少经典");
            var seen = new HashSet<int>();
            var resolved = new List<CanonRevisionChange>();
            foreach (var request in requests)
            {
                if (request.MeaningId <= 0) return PlayerCommandResult.Fail("BAD_MEANING", "词义编号非法");
                if (!seen.Add(request.MeaningId))
                    return PlayerCommandResult.Fail("DUPLICATE_MEANING", "同一次立说不能重复选择同一个词");
                if (!world.Meanings.Any(m => m.Id == request.MeaningId))
                    return PlayerCommandResult.Fail("BAD_MEANING", "词义不存在");
                if (_schools.IsLocked(world, school.StartSettlementId, request.MeaningId))
                    return PlayerCommandResult.Fail("WORD_LOCKED", "该词被官方正字法锁定，不能改范本");
                CanonForm resolvedForm;
                string error;
                if (!TryResolveExistingForm(world, request, out resolvedForm, out error))
                    return PlayerCommandResult.Fail("FORM_NOT_FOUND", error);
                CanonForm existing = current.Forms.FirstOrDefault(f => f.MeaningId == request.MeaningId);
                if (existing != null && existing.Form == resolvedForm.Form)
                    continue; // 与当前版本相同，不构成改动
                resolved.Add(new CanonRevisionChange
                {
                    MeaningId = resolvedForm.MeaningId,
                    Form = resolvedForm.Form,
                    FormTokens = new List<string>(resolvedForm.FormTokens),
                    FormationType = resolvedForm.FormationType,
                    ComponentsJson = resolvedForm.ComponentsJson,
                    Gloss = resolvedForm.Gloss
                });
            }
            if (resolved.Count == 0)
                return PlayerCommandResult.Fail("NO_CHANGES", "所选词形与当前经典完全相同");

            _schools.ChangeStanding(world, school, -_conf.CanonRevisionStandingCost);
            var revision = new CanonRevision
            {
                Id = world.NextCanonRevisionId++,
                SchoolId = school.Id,
                StartYear = world.Year,
                DueYear = world.Year + Math.Max(1, _conf.CanonRevisionYears),
                State = CanonRevisionState.Pending,
                Changes = resolved
            };
            world.CanonRevisions.Add(revision);
            _schools.AddEvent(world, world.Year, "CANON_REVISION_STARTED",
                school.Name + " 开始立说，拟改 " + resolved.Count + " 个词", school.Id, null);
            return PlayerCommandResult.Ok("CANON_REVISION_STARTED",
                "立说已启动，将在 " + (revision.DueYear - world.Year) + " 年后形成新版本", revision.Id);
        }

        private bool TryResolveExistingForm(WorldState world, CanonChangeRequest request,
            out CanonForm form, out string error)
        {
            form = null;
            error = null;
            if (request.CandidateId.HasValue)
            {
                WordCandidate candidate = world.WordCandidates.FirstOrDefault(c =>
                    c.Id == request.CandidateId.Value && c.MeaningId == request.MeaningId);
                if (candidate == null)
                {
                    error = "候选词不存在或不属于该词义";
                    return false;
                }
                form = FromCandidate(candidate);
                return true;
            }
            if (request.SourceSettlementId.HasValue)
            {
                LexiconEntry entry = world.Lexicon.FirstOrDefault(e =>
                    e.SettlementId == request.SourceSettlementId.Value && e.MeaningId == request.MeaningId);
                if (entry == null)
                {
                    error = "来源聚落当前没有该词的词形";
                    return false;
                }
                form = FromLexicon(entry);
                return true;
            }
            if (!string.IsNullOrWhiteSpace(request.Form))
            {
                LexiconEntry entry = world.Lexicon.FirstOrDefault(e =>
                    e.MeaningId == request.MeaningId && e.CurrentForm == request.Form);
                if (entry != null)
                {
                    form = FromLexicon(entry);
                    return true;
                }
                WordCandidate candidate = world.WordCandidates.FirstOrDefault(c =>
                    c.MeaningId == request.MeaningId && c.Form == request.Form);
                if (candidate != null)
                {
                    form = FromCandidate(candidate);
                    return true;
                }
                error = "指定词形不是任何聚落当前词形，也不是系统候选；不能拼写新词形";
                return false;
            }
            error = "必须在候选词、来源聚落或既有词形中选择一种来源";
            return false;
        }

        private static CanonForm FromLexicon(LexiconEntry entry)
        {
            return new CanonForm
            {
                MeaningId = entry.MeaningId,
                Form = entry.CurrentForm,
                FormTokens = new List<string>(entry.FormTokens),
                FormationType = entry.FormationType,
                ComponentsJson = entry.ComponentsJson,
                Gloss = entry.Gloss
            };
        }

        private static CanonForm FromCandidate(WordCandidate candidate)
        {
            return new CanonForm
            {
                MeaningId = candidate.MeaningId,
                Form = candidate.Form,
                FormTokens = new List<string>(candidate.FormTokens),
                FormationType = candidate.FormationType,
                ComponentsJson = candidate.ComponentsJson,
                Gloss = candidate.Gloss
            };
        }

        /// <summary>第 1 步：到期的立说形成新版本，并按 6.7 抛分裂判定。</summary>
        public void AdvanceCanonRevisions(WorldState world, int year)
        {
            foreach (var revision in world.CanonRevisions
                .Where(r => r.State == CanonRevisionState.Pending && r.DueYear <= year)
                .OrderBy(r => r.Id).ToList())
            {
                School school = world.Schools.FirstOrDefault(s => s.Id == revision.SchoolId);
                if (school == null)
                {
                    revision.State = CanonRevisionState.Cancelled;
                    continue;
                }
                SchoolCanon canon = _schools.GetCanonRecord(world, school.Id);
                CanonVersion current = _schools.GetCurrentCanon(world, school.Id);
                if (canon == null || current == null)
                {
                    revision.State = CanonRevisionState.Cancelled;
                    continue;
                }
                var forms = current.Forms.Select(SchoolService.CloneForm).ToList();
                foreach (var change in revision.Changes)
                {
                    var existing = forms.FirstOrDefault(f => f.MeaningId == change.MeaningId);
                    if (existing == null)
                    {
                        forms.Add(new CanonForm
                        {
                            MeaningId = change.MeaningId,
                            Form = change.Form,
                            FormTokens = new List<string>(change.FormTokens),
                            FormationType = change.FormationType,
                            ComponentsJson = change.ComponentsJson,
                            Gloss = change.Gloss
                        });
                    }
                    else
                    {
                        existing.Form = change.Form;
                        existing.FormTokens = new List<string>(change.FormTokens);
                        existing.FormationType = change.FormationType;
                        existing.ComponentsJson = change.ComponentsJson;
                        existing.Gloss = change.Gloss;
                    }
                }
                int nextVersion = canon.Versions.Count == 0 ? 1 : canon.Versions.Max(v => v.Version) + 1;
                CanonVersion created = _schools.CreateCanonVersion(world, school.Id, nextVersion,
                    year, "立说 v" + nextVersion, forms);
                revision.ResultVersion = nextVersion;
                revision.State = CanonRevisionState.Completed;
                _schools.AddEvent(world, year, "CANON_VERSION",
                    school.Name + " 完成立说，经典升为 v" + nextVersion, school.Id, null);
                // v1.13：若本派是某政权国家学派，官方标准范本随立说同步升到新版本。
                foreach (var adoptedPolity in world.Polities.Where(p => p.Status == PolityStatus.Active
                    && p.AdoptedSchoolId == school.Id))
                {
                    adoptedPolity.AdoptedCanonVersion = nextVersion;
                }

                var conflicts = FindConflictSettlements(world, school, created,
                    revision.Changes.Select(c => c.MeaningId).ToList());
                if (conflicts.Count > 0)
                {
                    double roll = HashRng.Uniform01(world.Seed, year, "SCHOOL_SCHISM",
                        "revision:" + revision.Id, school.Id, 0);
                    if (roll < _conf.SchismChance)
                        TriggerSchism(world, school, conflicts, year, "立说");
                }
            }
        }

        private List<int> FindConflictSettlements(WorldState world, School school, CanonVersion version,
            List<int> changedMeanings)
        {
            var result = new HashSet<int>();
            var changed = new HashSet<int>(changedMeanings);
            foreach (var house in world.Houses.Where(h => h.SchoolId == school.Id
                && h.Type == HouseType.Academy && h.State == HouseState.Active).OrderBy(h => h.Id))
            {
                if (_schools.Support(world, school.Id, house.SettlementId) < _conf.LectureMinSupport)
                    continue;
                foreach (var form in version.Forms.Where(f => changed.Contains(f.MeaningId)))
                {
                    LexiconEntry local = world.Lexicon.FirstOrDefault(e =>
                        e.SettlementId == house.SettlementId && e.MeaningId == form.MeaningId);
                    if (local != null && local.CurrentForm != form.Form)
                    {
                        result.Add(house.SettlementId);
                        break;
                    }
                }
            }
            return result.OrderBy(id => id).ToList();
        }

        // ---------- 分裂 ----------

        public PlayerCommandResult TriggerSchism(WorldState world, School school, List<int> triggerSettlements,
            int year, string reason)
        {
            if (school == null) return PlayerCommandResult.Fail("NO_SCHOOL", "学派不存在");
            School player = _schools.GetPlayerSchool(world);
            // v1.13 修复：上限（maxSchools）对 AI 学派同样生效。原来只拦玩家，AI 学派无限分裂
            //（分裂出的“同门异解”不计上限 → 300 年可滚出 10 个在册学派，打破 4 派上限）。
            if (world.Schools.Count(s => s.Status == SchoolStatus.Active) >= _conf.MaxSchools)
            {
                ApplySchismAttemptPenalty(world, school, triggerSettlements, year);
                return PlayerCommandResult.Fail("SCHISM_BLOCKED",
                    "在册学派已达上限，本次分裂未生成新派");
            }
            var houses = world.Houses.Where(h => h.SchoolId == school.Id
                && h.State != HouseState.Destroyed).OrderBy(h => h.Id).ToList();
            if (houses.Count < 2)
            {
                ApplySchismAttemptPenalty(world, school, triggerSettlements, year);
                return PlayerCommandResult.Fail("SCHISM_ATTEMPT",
                    "本派院舍不足 2 所，无法分裂；触发地支持度下降");
            }

            var ordered = houses.OrderBy(h => _schools.Support(world, school.Id, h.SettlementId))
                .ThenBy(h => h.Id).ToList();
            int take = houses.Count / 2;
            var transferred = ordered.Take(take).ToList();
            var transferredIds = new HashSet<int>(transferred.Select(h => h.Id));
            var settlements = transferred.Select(h => h.SettlementId).Distinct().OrderBy(id => id).ToList();

            var newSchool = new School
            {
                Id = world.NextSchoolId++,
                Name = school.Name + "（同门异解）",
                Doctrine = school.Doctrine,
                IsPlayer = false,
                StartSettlementId = transferred[0].SettlementId,
                Standing = school.Standing * 0.6,
                Status = SchoolStatus.Active,
                FoundedYear = year
            };
            school.Standing *= 0.4;
            world.Schools.Add(newSchool);

            foreach (int settlementId in settlements)
            {
                double before = _schools.Support(world, school.Id, settlementId);
                _schools.AddOrSetSupport(world, newSchool.Id, settlementId, before * 0.6);
                _schools.AddOrSetSupport(world, school.Id, settlementId, before * 0.4);
            }
            foreach (var house in transferred)
                house.SchoolId = newSchool.Id;
            foreach (var action in world.SchoolActions.Where(a => a.State != SchoolActionState.Ended
                && (transferredIds.Contains(a.HouseId)
                    || (a.PartnerHouseId.HasValue && transferredIds.Contains(a.PartnerHouseId.Value))))
                .OrderBy(a => a.Id))
            {
                action.State = SchoolActionState.Ended;
                action.EndYear = year;
            }

            SchoolCanon oldCanon = _schools.GetCanonRecord(world, school.Id);
            CanonVersion oldVersion = _schools.GetCurrentCanon(world, school.Id);
            var forms = oldVersion.Forms.Select(SchoolService.CloneForm).ToList();
            world.Canons.Add(new SchoolCanon
            {
                SchoolId = newSchool.Id,
                CurrentVersion = 1,
                Versions = new List<CanonVersion>
                {
                    new CanonVersion
                    {
                        Id = world.NextCanonVersionId++,
                        SchoolId = newSchool.Id,
                        Version = 1,
                        CreatedYear = year,
                        Note = "分裂自 " + school.Name + " v" + oldVersion.Version,
                        Forms = forms
                    }
                }
            });
            _schools.EnsureRelations(world, newSchool);
            _schools.AddEvent(world, year, "SCHISM",
                newSchool.Name + " 从 " + school.Name + " 分裂（" + reason + "）", newSchool.Id,
                newSchool.StartSettlementId);
            return PlayerCommandResult.Ok("SCHISM", "新学派 " + newSchool.Name + " 已生成", newSchool.Id);
        }

        private void ApplySchismAttemptPenalty(WorldState world, School school, List<int> triggers, int year)
        {
            int settlementId = triggers != null && triggers.Count > 0 ? triggers[0]
                : school.StartSettlementId;
            double support = _schools.Support(world, school.Id, settlementId);
            _schools.AddOrSetSupport(world, school.Id, settlementId,
                support * _conf.SchismAttemptSupportFactor);
            _schools.AddEvent(world, year, "SCHISM_ATTEMPT",
                school.Name + " 分裂未成，触发地支持度一次性下降", school.Id, settlementId);
        }

        // ---------- 游说 ----------

        public PlayerCommandResult Lobby(WorldState world, School school, int polityId)
        {
            if (school == null) return PlayerCommandResult.Fail("NO_SCHOOL", "玩家学派不存在");
            if (school.Status != SchoolStatus.Active)
                return PlayerCommandResult.Fail("SCHOOL_INACTIVE", "学派已不在册");
            Polity polity = world.Polities.FirstOrDefault(p => p.Id == polityId
                && p.Status == PolityStatus.Active);
            if (polity == null) return PlayerCommandResult.Fail("NO_POLITY", "目标政权不存在");
            // v1.13：本派已是该政权的国家学派 → 不能再对它游说（被立后不可游说；玩家与 AI 一致）。
            if (polity.AdoptedSchoolId.HasValue && polity.AdoptedSchoolId.Value == school.Id)
                return PlayerCommandResult.Fail("ALREADY_STATE", "本派已是该政权的国家学派，不能再对该政权游说");
            double supportPop = SupportPopulationInPolity(world, school.Id, polity.Id);
            bool hasHouse = world.Houses.Any(h => h.SchoolId == school.Id
                && h.State != HouseState.Destroyed
                && world.Settlements.Any(s => s.Id == h.SettlementId && s.PolityId == polity.Id));
            if (!hasHouse && supportPop < 50)
                return PlayerCommandResult.Fail("NO_CONTACT", "目标政权境内没有本派院舍或足够的支持人口");
            var record = world.SchoolLobbies.FirstOrDefault(l => l.SchoolId == school.Id
                && l.PolityId == polity.Id);
            if (record != null && record.LastAttemptYear.HasValue
                && world.Year - record.LastAttemptYear.Value < _conf.LobbyCooldownYears)
                return PlayerCommandResult.Fail("LOBBY_COOLDOWN",
                    "游说冷却未满（每政权 " + _conf.LobbyCooldownYears + " 年）");

            double chance = _conf.LobbyBaseChance
                + school.Standing / Math.Max(1.0, _conf.LobbyStandingDivisor)
                + supportPop / Math.Max(1.0, _conf.LobbySupportDivisor);
            if (FeatureMatches(world, polity, school.Doctrine)) chance += _conf.LobbyFeatureBonus;
            if (polity.AdoptedSchoolId.HasValue && polity.AdoptedSchoolId.Value != school.Id)
                chance -= _conf.LobbyOtherCanonPenalty;
            if (polity.IsAtWar) chance -= _conf.LobbyWarPenalty;
            // v1.13：政权对本派的“接纳度”直接影响游说成功率（−100..+100 → 每 100 点 0.1，封顶 ±0.15）；
            // 接纳度加成不参与 LobbyMaxChance 的封顶，确保“政权态度”真的能改变结果。
            double accept = _schools.PolityRelationValue(world, school.Id, polity.Id);
            double baseChance = SchoolService.Clamp(chance, _conf.LobbyMinChance, _conf.LobbyMaxChance);
            chance = SchoolService.Clamp(baseChance + SchoolService.Clamp(accept / 1000.0, -0.15, 0.15),
                _conf.LobbyMinChance, Math.Max(_conf.LobbyMaxChance + 0.05, 0.90));

            if (record == null)
            {
                record = new SchoolLobby
                {
                    Id = world.NextLobbyId++,
                    SchoolId = school.Id,
                    PolityId = polity.Id
                };
                world.SchoolLobbies.Add(record);
            }
            record.LastAttemptYear = world.Year;
            record.LastSuccessChance = chance;
            double roll = HashRng.Uniform01(world.Seed, world.Year, "SCHOOL_LOBBY",
                "polity:" + polity.Id, school.Id, 0);
            bool success = roll < chance;
            if (success)
            {
                record.LastSuccessYear = world.Year;
                record.PendingSuccess = true;
                // v1.13：游说成功 → 接纳度 +5（态度改善）+ 国家学派倾向度 +0.08（3 年内有效；这是立国家学派时
                // “0.5×倾向度”加分项的来源，否则新门槛（名望 40 + 接纳度 20 + 支持占比 15%）下游说没有实际作用）。
                _schools.ChangePolityRelation(world, school.Id, polity.Id, +5, world.Year, "游说成功");
                SchoolPolityRelation rel = _schools.GetOrCreatePolityRelation(world, school.Id, polity.Id);
                rel.CanonAffinityBonus = Math.Min(0.5, rel.CanonAffinityBonus + 0.08);
                rel.CanonAffinityUntilYear = Math.Max(rel.CanonAffinityUntilYear, world.Year + 3);
                _schools.AddEvent(world, world.Year, "LOBBY_SUCCESS",
                    school.Name + " 游说 " + polity.Name + " 成功（成功率 " + chance.ToString("P0") + "）",
                    school.Id, null);
                return PlayerCommandResult.Ok("LOBBY_SUCCESS",
                    "游说成功，成功率 " + chance.ToString("P0") + "；接纳度 +5、立国倾向 +0.08（3 年）；将在下一次 10 年复盘形成候选", record.Id);
            }
            _schools.AddEvent(world, world.Year, "LOBBY_FAILED",
                school.Name + " 游说 " + polity.Name + " 未果（成功率 " + chance.ToString("P0") + "）",
                school.Id, null);
            // 游说未成 = 失败结果（Success=false），避免界面把它显示成绿色 ✓；
            // 冷却已照常记录（LastAttemptYear 已写入），因此本次仍返回失败而非重试。
            return PlayerCommandResult.Fail("LOBBY_FAILED",
                "游说未成，成功率 " + chance.ToString("P0") + "；冷却 " + _conf.LobbyCooldownYears + " 年");
        }

        public double SupportPopulationInPolity(WorldState world, int schoolId, int polityId)
        {
            double total = 0;
            foreach (var support in world.SchoolSupports.Where(s => s.SchoolId == schoolId))
            {
                Settlement settlement = world.Settlements.FirstOrDefault(s => s.Id == support.SettlementId
                    && s.PolityId == polityId);
                if (settlement == null) continue;
                total += settlement.Population * support.Value / 100.0;
            }
            return total;
        }

        // ---------- 受任 ----------

        /// <summary>政权侧邀请入口（P6 的 10 年复盘/低整合检查调用）。</summary>
        public PlayerCommandResult OfferAppointment(WorldState world, School school, int polityId,
            int invitedSettlementId = 0)
        {
            if (school == null) return PlayerCommandResult.Fail("NO_SCHOOL", "学派不存在");
            Polity polity = world.Polities.FirstOrDefault(p => p.Id == polityId
                && p.Status == PolityStatus.Active);
            if (polity == null) return PlayerCommandResult.Fail("NO_POLITY", "目标政权不存在");
            if (school.Standing < _conf.AppointmentMinStanding)
                return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足，不足以被邀请");
            double supportPop = SupportPopulationInPolity(world, school.Id, polityId);
            bool hasHouse = world.Houses.Any(h => h.SchoolId == school.Id
                && h.State != HouseState.Destroyed
                && world.Settlements.Any(s => s.Id == h.SettlementId && s.PolityId == polityId));
            if (!hasHouse && supportPop < _conf.AppointmentMinSupport)
                return PlayerCommandResult.Fail("NO_CONTACT", "该政权境内缺少本派院舍且支持人口不足");
            if (world.AppointmentOffers.Any(o => o.SchoolId == school.Id && o.PolityId == polityId
                && o.State == "Pending"))
                return PlayerCommandResult.Fail("OFFER_PENDING", "已有待答复的邀请");

            // v1.12：邀请指向聚落（SettlementId）。
            if (invitedSettlementId <= 0)
            {
                Settlement start = world.Settlements.FirstOrDefault(s => s.Id == school.StartSettlementId);
                invitedSettlementId = start != null ? start.Id
                    : world.Settlements.Where(s => s.Status == SettlementStatus.Active && s.PolityId == polityId)
                        .OrderBy(s => s.Id).Select(s => s.Id).FirstOrDefault();
            }
            if (!world.Settlements.Any(p => p.Id == invitedSettlementId && p.PolityId == polityId))
                return PlayerCommandResult.Fail("NO_SETTLEMENT", "邀请聚落不属于目标政权");
            var offer = new AppointmentOffer
            {
                Id = world.NextAppointmentOfferId++,
                SchoolId = school.Id,
                PolityId = polityId,
                SettlementId = invitedSettlementId,
                OfferedYear = world.Year,
                ExpiresYear = world.Year + 1,
                Type = CommissionTypeCode.LanguageDelegation,
                State = "Pending"
            };
            world.AppointmentOffers.Add(offer);
            _schools.AddEvent(world, world.Year, "APPOINTMENT_OFFER",
                polity.Name + " 向 " + school.Name + " 发出受任邀请", school.Id, null);
            return PlayerCommandResult.Ok("APPOINTMENT_OFFER", "收到受任邀请", offer.Id);
        }

        public PlayerCommandResult RespondAppointment(WorldState world, School school, int offerId, bool accept)
        {
            if (school == null) return PlayerCommandResult.Fail("NO_SCHOOL", "学派不存在");
            AppointmentOffer offer = world.AppointmentOffers.FirstOrDefault(o => o.Id == offerId
                && o.SchoolId == school.Id);
            if (offer == null) return PlayerCommandResult.Fail("NO_OFFER", "找不到该邀请");
            if (offer.State != "Pending") return PlayerCommandResult.Fail("OFFER_CLOSED", "该邀请已处理");
            if (world.Year > offer.ExpiresYear)
            {
                offer.State = "Expired";
                return PlayerCommandResult.Fail("OFFER_EXPIRED", "邀请已过期");
            }
            if (!accept)
            {
                offer.State = "Rejected";
                _schools.AddEvent(world, world.Year, "APPOINTMENT_REJECTED",
                    school.Name + " 拒绝受任邀请", school.Id, null);
                _schools.ChangePolityRelation(world, school.Id, offer.PolityId, -5, world.Year, "拒绝受任邀请");
                return PlayerCommandResult.Ok("APPOINTMENT_REJECTED", "已拒绝受任（该政权对本派接纳度 −5）");
            }
            if (_schools.HasActiveDelegation(world, school.Id))
                return PlayerCommandResult.Fail("DELEGATION_ACTIVE", "同时只能接受 1 份语言委托");
            Polity polity = world.Polities.FirstOrDefault(p => p.Id == offer.PolityId);
            if (polity == null) return PlayerCommandResult.Fail("NO_POLITY", "政权不存在");

            var commission = new LanguageCommission
            {
                Id = world.NextCommissionId++,
                SchoolId = school.Id,
                PolityId = polity.Id,
                SettlementId = offer.SettlementId,
                Type = CommissionTypeCode.LanguageDelegation,
                StartYear = world.Year,
                EndYear = world.Year + Math.Max(1, _conf.AppointmentDurationYears),
                Active = true,
                Fulfilled = false,
                Source = "APPOINTMENT"
            };
            world.LanguageCommissions.Add(commission);
            offer.State = "Accepted";
            _schools.ChangeStanding(world, school, _conf.AppointmentStandingGain);
            polity.Legitimacy += _conf.AppointmentLegitimacyGain;
            _schools.AddEvent(world, world.Year, "APPOINTMENT_ACCEPTED",
                school.Name + " 接受 " + polity.Name + " 受任，临时容量 +1", school.Id, null);
            _schools.ChangePolityRelation(world, school.Id, polity.Id, +10, world.Year, "接受语言委托");
            return PlayerCommandResult.Ok("APPOINTMENT_ACCEPTED",
                "已接受受任：临时容量 +1，境内顺化讲学合法", commission.Id);
        }

        // ---------- 抗压 ----------

        /// <summary>政权侧预警入口：先预警，随后（1 年/保育派 2 年）才执行查封。</summary>
        public PlayerCommandResult WarnSuppression(WorldState world, School school, int polityId)
        {
            if (school == null) return PlayerCommandResult.Fail("NO_SCHOOL", "学派不存在");
            var houses = world.Houses.Where(h => h.SchoolId == school.Id
                && h.State == HouseState.Active
                && world.Settlements.Any(s => s.Id == h.SettlementId && s.PolityId == polityId))
                .OrderBy(h => h.Id).ToList();
            if (houses.Count == 0)
                return PlayerCommandResult.Fail("NO_HOUSE", "该政权境内没有可查封的公开院舍");
            if (houses.Any(h => h.PendingSeizureYear.HasValue))
                return PlayerCommandResult.Fail("ALREADY_WARNED", "已有待执行查封");
            int lead = school.Doctrine == DoctrineCode.BaoYu ? 2 : 1;
            int seizeYear = world.Year + lead;
            foreach (var house in houses)
            {
                house.WarningYear = world.Year;
                house.PendingSeizureYear = seizeYear;
            }
            _schools.AddEvent(world, world.Year, "SUPPRESSION_WARNING",
                "政权警告将查封 " + school.Name + " 的 " + houses.Count + " 所院舍（第 " + seizeYear + " 年执行）",
                school.Id, houses[0].SettlementId);
            return PlayerCommandResult.Ok("SUPPRESSION_WARNING", "已收到拟查封预警", seizeYear);
        }

        public PlayerCommandResult RespondPressure(WorldState world, School school, int polityId,
            SuppressionResponse response)
        {
            if (school == null) return PlayerCommandResult.Fail("NO_SCHOOL", "学派不存在");
            Polity polity = world.Polities.FirstOrDefault(p => p.Id == polityId);
            if (polity == null) return PlayerCommandResult.Fail("NO_POLITY", "政权不存在");
            var houses = world.Houses.Where(h => h.SchoolId == school.Id
                && h.PendingSeizureYear.HasValue && h.PendingSeizureYear.Value <= world.Year
                && world.Settlements.Any(s => s.Id == h.SettlementId && s.PolityId == polityId))
                .OrderBy(h => h.Id).ToList();
            if (houses.Count == 0)
                return PlayerCommandResult.Fail("NO_SEIZURE", "当前没有到达执行年的拟查封院舍");

            switch (response)
            {
                case SuppressionResponse.Comply:
                    foreach (var support in world.SchoolSupports.Where(s => s.SchoolId == school.Id
                        && world.Settlements.Any(st => st.Id == s.SettlementId && st.PolityId == polity.Id)))
                        support.Value *= _conf.ComplianceSupportFactor;
                    _schools.ChangeStanding(world, school, -_conf.ComplianceStandingCost);
                    if (!school.CompliancePolityIds.Contains(polity.Id))
                        school.CompliancePolityIds.Add(polity.Id);
                    ClearWarnings(houses);
                    EndActionsOnHouses(world, houses);
                    break;
                case SuppressionResponse.GoUnderground:
                    foreach (var house in houses)
                    {
                        CancelUpgrade(house);
                        house.State = HouseState.Underground;
                        house.WarningYear = null;
                        house.PendingSeizureYear = null;
                    }
                    break;
                case SuppressionResponse.Martyr:
                    foreach (var house in houses)
                    {
                        CancelUpgrade(house);
                        house.State = HouseState.Destroyed;
                        house.WarningYear = null;
                        house.PendingSeizureYear = null;
                    }
                    EndActionsOnHouses(world, houses);
                    _schools.ChangeStanding(world, school, _conf.MartyrStandingGain);
                    world.Martyrs.Add(new MartyrRecord
                    {
                        Id = world.NextMartyrId++,
                        SchoolId = school.Id,
                        PolityId = polity.Id,
                        StartYear = world.Year,
                        EndYear = world.Year + _conf.MartyrDurationYears
                    });
                    break;
                case SuppressionResponse.Exile:
                    foreach (var house in houses)
                    {
                        CancelUpgrade(house);
                        int target = FindExileSettlement(world, school, house, polity.Id);
                        if (target > 0)
                        {
                            house.SettlementId = target;
                            house.State = HouseState.Active;
                            house.StartYear = world.Year;
                            house.CompleteYear = world.Year;
                            house.WarningYear = null;
                            house.PendingSeizureYear = null;
                            EndActionsOnHouses(world, new List<House> { house });
                        }
                        else
                        {
                            house.State = HouseState.Underground;
                            house.WarningYear = null;
                            house.PendingSeizureYear = null;
                        }
                    }
                    break;
            }
            polity.SuppressedSchoolIds.Remove(school.Id);
            _schools.AddEvent(world, world.Year, "SUPPRESSION_RESPONSE",
                school.Name + " 对 " + polity.Name + " 的查封选择 " + response, school.Id, null);
            return PlayerCommandResult.Ok("SUPPRESSION_RESPONSE", "已处理查封", (int)response);
        }

        public void AdvanceOffers(WorldState world, int year)
        {
            foreach (var offer in world.AppointmentOffers.Where(o => o.State == "Pending"
                && year > o.ExpiresYear).OrderBy(o => o.Id))
                offer.State = "Expired";
        }

        // ---------- 合宗 ----------

        public void AdvanceMerges(WorldState world, int year)
        {
            foreach (var relation in world.SchoolRelations.OrderBy(r => r.SchoolAId).ThenBy(r => r.SchoolBId))
            {
                School a = world.Schools.FirstOrDefault(s => s.Id == relation.SchoolAId);
                School b = world.Schools.FirstOrDefault(s => s.Id == relation.SchoolBId);
                if (a == null || b == null || a.Status != SchoolStatus.Active
                    || b.Status != SchoolStatus.Active || a.Doctrine != b.Doctrine)
                {
                    relation.MergeYears = 0;
                    continue;
                }
                if (relation.RelationValue < 0)
                {
                    relation.MergeYears = 0;
                    continue;
                }
                School high = a.Standing >= b.Standing ? a : b;
                School low = high == a ? b : a;
                if (high.Standing < 60.0 || low.Standing >= 25.0)
                {
                    relation.MergeYears = 0;
                    continue;
                }
                relation.MergeYears++;
                if (relation.MergeYears >= 3)
                {
                    TryMerge(world, low, high, year);
                    relation.MergeYears = 0;
                }
            }
        }

        public PlayerCommandResult TryMerge(WorldState world, School low, School high, int year)
        {
            if (low == null || high == null || low.Id == high.Id)
                return PlayerCommandResult.Fail("SAME_SCHOOL", "合宗对象非法");
            if (low.Status != SchoolStatus.Active || high.Status != SchoolStatus.Active)
                return PlayerCommandResult.Fail("SCHOOL_INACTIVE", "合宗双方必须都在册");
            if (low.Doctrine != high.Doctrine)
                return PlayerCommandResult.Fail("DIFFERENT_DOCTRINE", "合宗要求同主张");
            if (high.Standing < 60.0 || low.Standing >= 25.0)
                return PlayerCommandResult.Fail("STANDING_CONDITION", "合宗要求高方名望≥60且低方<25");
            SchoolRelation relation = _schools.GetOrCreateRelation(world, low.Id, high.Id);
            if (relation.RelationValue < 0)
                return PlayerCommandResult.Fail("RELATION_TOO_LOW", "双方关系必须 ≥0");

            var houses = world.Houses.Where(h => h.SchoolId == low.Id
                && h.State != HouseState.Destroyed).OrderBy(h => h.Id).ToList();
            var houseIds = new HashSet<int>(houses.Select(h => h.Id));
            foreach (var settlementId in world.SchoolSupports.Where(s => s.SchoolId == low.Id)
                .Select(s => s.SettlementId).Distinct().ToList())
            {
                double add = _schools.Support(world, low.Id, settlementId);
                double current = _schools.Support(world, high.Id, settlementId);
                _schools.AddOrSetSupport(world, high.Id, settlementId,
                    Math.Min(_conf.SupportMax, current + add));
                _schools.AddOrSetSupport(world, low.Id, settlementId, 0);
            }
            foreach (var house in houses)
            {
                if (house.IsPulpit)
                {
                    // 讲坛并入有正式院舍的一方没有意义：目标聚落已有高方主院舍时直接撤掉讲坛。
                    bool highHasMain = world.Houses.Any(h => h.Id != house.Id && h.SchoolId == high.Id
                        && h.SettlementId == house.SettlementId && !h.IsPulpit && h.State != HouseState.Destroyed);
                    if (highHasMain)
                    {
                        house.IsPulpit = false;
                        house.State = HouseState.Destroyed;
                    }
                    else
                    {
                        house.SchoolId = high.Id;
                    }
                    continue;
                }
                House existing = world.Houses.Where(h => h.Id != house.Id && h.SchoolId == high.Id
                        && h.SettlementId == house.SettlementId && !h.IsPulpit && h.State != HouseState.Destroyed)
                    .OrderByDescending(h => (int)SchoolService.EffectiveHouseType(h)).ThenBy(h => h.Id).FirstOrDefault();
                if (existing == null)
                {
                    house.SchoolId = high.Id;
                    continue;
                }
                // 同一聚落同派只保留 1 所主院舍：保留台阶更高的一所（同级保留高方原院舍）。
                if ((int)SchoolService.EffectiveHouseType(house) > (int)SchoolService.EffectiveHouseType(existing))
                {
                    existing.State = HouseState.Destroyed;
                    existing.UpgradeToType = null;
                    house.SchoolId = high.Id;
                }
                else
                {
                    house.State = HouseState.Destroyed;
                    house.UpgradeToType = null;
                }
            }
            // 高方任一聚落已有正式院舍时，同聚落的讲坛作废。
            foreach (int sid in world.Houses.Where(h => h.SchoolId == high.Id
                && !h.IsPulpit && h.State != HouseState.Destroyed).Select(h => h.SettlementId).Distinct().ToList())
            {
                foreach (var pulpit in world.Houses.Where(h => h.SchoolId == high.Id
                    && h.SettlementId == sid && h.IsPulpit && h.State != HouseState.Destroyed).ToList())
                {
                    pulpit.IsPulpit = false;
                    pulpit.State = HouseState.Destroyed;
                }
            }
            foreach (var action in world.SchoolActions.Where(a => a.State != SchoolActionState.Ended
                && (houseIds.Contains(a.HouseId)
                    || (a.PartnerHouseId.HasValue && houseIds.Contains(a.PartnerHouseId.Value))))
                .OrderBy(a => a.Id))
            {
                action.State = SchoolActionState.Ended;
                action.EndYear = year;
            }
            low.Standing = Math.Max(0, low.Standing - 5);
            low.Status = SchoolStatus.Historical;
            relation.MergeYears = 0;
            _schools.AddEvent(world, year, "MERGE",
                low.Name + " 合入 " + high.Name + "（经典取高方版本）", high.Id, null);
            return PlayerCommandResult.Ok("MERGE", low.Name + " 已并入 " + high.Name, high.Id);
        }

        // ---------- 委托履约 ----------

        /// <summary>第 9 步：5 年语言委托的履约检查；到期未履约或运行冲突行动则作废。</summary>
        public void AdvanceCommissions(WorldState world, int year)
        {
            foreach (var commission in world.LanguageCommissions.Where(c => c.Active)
                .OrderBy(c => c.Id).ToList())
            {
                School school = world.Schools.FirstOrDefault(s => s.Id == commission.SchoolId);
                if (school == null)
                {
                    commission.Active = false;
                    continue;
                }
                if (commission.Type != CommissionTypeCode.LanguageDelegation)
                {
                    if (year >= commission.EndYear) commission.Active = false;
                    continue;
                }

                bool conflict = world.SchoolActions.Any(a => a.SchoolId == school.Id
                    && (a.State == SchoolActionState.Active || a.State == SchoolActionState.Withdrawing)
                    && (a.Type == SchoolActionType.ReverseLecture || a.Type == SchoolActionType.Conserve)
                    && world.Settlements.Any(s => s.Id == a.SettlementId && s.PolityId == commission.PolityId));
                if (conflict)
                {
                    PenalizeCommission(world, commission, year, "运行与官方标准冲突的行动");
                    continue;
                }

                if (HasDelegationFulfillment(world, commission))
                    commission.Fulfilled = true;
                if (year >= commission.EndYear)
                {
                    if (!commission.Fulfilled)
                        PenalizeCommission(world, commission, year, "5 年到期未在邀约省运行讲学");
                    else
                        commission.Active = false;
                }
            }
        }

        private bool HasDelegationFulfillment(WorldState world, LanguageCommission commission)
        {
            return world.SchoolActions.Any(a => a.SchoolId == commission.SchoolId
                && a.Type == SchoolActionType.TongWenLecture
                && (a.State == SchoolActionState.Active || a.State == SchoolActionState.Withdrawing)
                && world.Houses.Any(h => h.Id == a.HouseId && h.State == HouseState.Active
                    && world.Settlements.Any(s => s.Id == h.SettlementId
                        && s.Id == (commission.SettlementId > 0 ? commission.SettlementId : s.Id))));
        }

        private void PenalizeCommission(WorldState world, LanguageCommission commission, int year, string reason)
        {
            commission.Active = false;
            School school = world.Schools.FirstOrDefault(s => s.Id == commission.SchoolId);
            if (school != null)
            {
                _schools.ChangeStanding(world, school, -5);
                SchoolPolityRelation relation = _schools.GetOrCreatePolityRelation(
                    world, commission.SchoolId, commission.PolityId);
                relation.Value = Math.Max(-100, relation.Value - 10);
                _schools.AddEvent(world, year, "COMMISSION_FAILED",
                    school.Name + " 与政权 #" + commission.PolityId + " 的委托作废：" + reason,
                    school.Id, null);
            }
        }

        private static void ClearWarnings(IEnumerable<House> houses)
        {
            foreach (var house in houses)
            {
                house.WarningYear = null;
                house.PendingSeizureYear = null;
            }
        }

        /// <summary>v1.13：扩建中若院舍被查封/转地下/毁弃/流亡搬迁，扩建中止（UpgradeToType 清空，不白送升级）。</summary>
        private static void CancelUpgrade(House house)
        {
            if (house == null) return;
            house.UpgradeToType = null;
        }

        private static void EndActionsOnHouses(WorldState world, IEnumerable<House> houses)
        {
            var ids = new HashSet<int>(houses.Select(h => h.Id));
            foreach (var action in world.SchoolActions.Where(a => a.State != SchoolActionState.Ended
                && (ids.Contains(a.HouseId)
                    || (a.PartnerHouseId.HasValue && ids.Contains(a.PartnerHouseId.Value))))
                .OrderBy(a => a.Id))
            {
                action.State = SchoolActionState.Ended;
                action.EndYear = world.Year;
            }
        }

        private int FindExileSettlement(WorldState world, School school, House house, int suppressPolityId)
        {
            var distances = SettlementDistances(world, house.SettlementId);
            foreach (var kv in distances.OrderBy(x => x.Value).ThenBy(x => x.Key))
            {
                Settlement target = world.Settlements.FirstOrDefault(s => s.Id == kv.Key
                    && s.Status == SettlementStatus.Active);
                if (target == null || target.Id == house.SettlementId) continue;
                Polity polity = world.Polities.FirstOrDefault(p => p.Id == target.PolityId);
                if (polity == null) continue;
                if (polity.Id == suppressPolityId) continue;
                if (polity.SuppressedSchoolIds.Contains(school.Id)) continue;
                if (!HouseSlotFree(world, school, house.Type, target.Id)) continue;
                return target.Id;
            }
            return 0;
        }

        private bool HouseSlotFree(WorldState world, School school, HouseType type, int settlementId)
        {
            // v1.13：同一学派同一聚落只保留 1 所主院舍（讲坛除外）；槽位按有效类型计（扩建中占目标槽）。
            if (world.Houses.Any(h => h.SchoolId == school.Id && h.SettlementId == settlementId
                && !h.IsPulpit && h.State != HouseState.Destroyed))
                return false;
            if (type == HouseType.Academy)
                return _schools.LectureSlotCount(world, settlementId) < _conf.LectureSlots;
            return _schools.MediaSlotCount(world, settlementId) < _conf.MediaSlots;
        }

        private static Dictionary<int, int> SettlementDistances(WorldState world, int from)
        {
            var adj = new Dictionary<int, List<int>>();
            foreach (var route in world.Routes.OrderBy(r => r.Id))
            {
                if (route.Passability <= 0) continue;
                if (route.DisabledUntilYear.HasValue && route.DisabledUntilYear.Value >= world.Year) continue;
                AddEdge(adj, route.FromSettlementId, route.ToSettlementId);
                AddEdge(adj, route.ToSettlementId, route.FromSettlementId);
            }
            var distance = new Dictionary<int, int>();
            var queue = new Queue<int>();
            distance[from] = 0;
            queue.Enqueue(from);
            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                List<int> next;
                if (!adj.TryGetValue(current, out next)) continue;
                foreach (int id in next)
                {
                    if (distance.ContainsKey(id)) continue;
                    distance[id] = distance[current] + 1;
                    queue.Enqueue(id);
                }
            }
            return distance;
        }

        private static void AddEdge(Dictionary<int, List<int>> map, int a, int b)
        {
            List<int> list;
            if (!map.TryGetValue(a, out list))
            {
                list = new List<int>();
                map[a] = list;
            }
            if (!list.Contains(b)) list.Add(b);
        }

        private bool FeatureMatches(WorldState world, Polity polity, DoctrineCode doctrine)
        {
            CultureCircle culture = world.Cultures.FirstOrDefault(c => c.Id == polity.StateCultureId);
            if (culture == null) return false;
            DoctrineDef def = _config.Doctrines[doctrine];
            return def.MatchTraits.Contains(culture.Trait1) || def.MatchTraits.Contains(culture.Trait2);
        }
    }
}
