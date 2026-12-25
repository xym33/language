-- P8 查询索引与投影唯一性
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO
CREATE INDEX IX_Snapshots_World_Year ON dbo.Snapshots(WorldId, SavedYear DESC);
CREATE INDEX IX_Snapshots_Worldline_Year ON dbo.Snapshots(WorldlineId, SavedYear DESC);
CREATE INDEX IX_Events_World_Year ON dbo.Events(WorldId, Year DESC);
CREATE INDEX IX_Events_Type ON dbo.Events(WorldId, EventType);
CREATE INDEX IX_AIDecisionLogs_World_Year ON dbo.AIDecisionLogs(WorldId, Year DESC);
CREATE INDEX IX_AIDecisionLogs_Stage ON dbo.AIDecisionLogs(WorldId, StageCode, Year);
CREATE INDEX IX_Settlements_Polity ON dbo.Settlements(WorldId, PolityId);
CREATE INDEX IX_FormHistory_Settlement_Year ON dbo.FormHistory(WorldId, SettlementId, ChangedYear DESC);
CREATE INDEX IX_Lexicon_Settlement ON dbo.Lexicon(WorldId, SettlementId);
CREATE INDEX IX_SchoolSupport_School ON dbo.SettlementSchoolSupport(WorldId, SchoolId);
CREATE INDEX IX_Houses_School ON dbo.Houses(WorldId, SchoolId, SettlementId);
CREATE INDEX IX_Treaties_Polities ON dbo.Treaties(WorldId, PolityAId, PolityBId, Active);
CREATE INDEX IX_Wars_State ON dbo.Wars(WorldId, State);
CREATE UNIQUE INDEX UX_SettlementOwnership_Open ON dbo.SettlementOwnershipHistory(WorldId, SettlementId)
    WHERE ToYear IS NULL;
GO
