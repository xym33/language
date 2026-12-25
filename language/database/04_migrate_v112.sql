-- 语脉 v1.11 → v1.12 增量迁移：取消行省、改为“政权 → 聚落”两级结构
-- 适用对象：已按 v1.11 schema 建库的库（如本机 LinguaTide）。执行前请备份；脚本不含 USE，执行时请指定目标库。
-- 说明：可重复执行；旧行省表与 ProvinceId 列会被删除，聚落级自治/占领/整合字段加入 Settlements。
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

-- 1. Polities：LastProvinceReviewYear → LastGovernanceReviewYear
IF COL_LENGTH('dbo.Polities', 'LastProvinceReviewYear') IS NOT NULL
   AND COL_LENGTH('dbo.Polities', 'LastGovernanceReviewYear') IS NULL
    EXEC sp_rename 'dbo.Polities.LastProvinceReviewYear', 'LastGovernanceReviewYear', 'COLUMN';
GO

-- 2. Settlements：新增聚落级政治属性（原行省级字段下放）
IF COL_LENGTH('dbo.Settlements', 'AutonomyLevel') IS NULL
    ALTER TABLE dbo.Settlements ADD AutonomyLevel INT NOT NULL DEFAULT 1;
IF COL_LENGTH('dbo.Settlements', 'AutonomyBufferUntilYear') IS NULL
    ALTER TABLE dbo.Settlements ADD AutonomyBufferUntilYear INT NOT NULL DEFAULT 0;
IF COL_LENGTH('dbo.Settlements', 'OccupiedByPolityId') IS NULL
    ALTER TABLE dbo.Settlements ADD OccupiedByPolityId INT NULL;
IF COL_LENGTH('dbo.Settlements', 'OccupiedSinceYear') IS NULL
    ALTER TABLE dbo.Settlements ADD OccupiedSinceYear INT NULL;
IF COL_LENGTH('dbo.Settlements', 'LinguisticIntegration') IS NULL
    ALTER TABLE dbo.Settlements ADD LinguisticIntegration DECIMAL(18,6) NOT NULL DEFAULT 1;
IF COL_LENGTH('dbo.Settlements', 'Tension') IS NULL
    ALTER TABLE dbo.Settlements ADD Tension DECIMAL(18,6) NOT NULL DEFAULT 0;
IF COL_LENGTH('dbo.Settlements', 'LowLinguisticYears') IS NULL
    ALTER TABLE dbo.Settlements ADD LowLinguisticYears INT NOT NULL DEFAULT 0;
IF COL_LENGTH('dbo.Settlements', 'HighLoyaltyYears') IS NULL
    ALTER TABLE dbo.Settlements ADD HighLoyaltyYears INT NOT NULL DEFAULT 0;
IF COL_LENGTH('dbo.Settlements', 'IndependenceYears') IS NULL
    ALTER TABLE dbo.Settlements ADD IndependenceYears INT NOT NULL DEFAULT 0;
GO

-- 3. 各引用表：ProvinceId → SettlementId
IF COL_LENGTH('dbo.LanguageCommissions', 'ProvinceId') IS NOT NULL
   AND COL_LENGTH('dbo.LanguageCommissions', 'SettlementId') IS NULL
    EXEC sp_rename 'dbo.LanguageCommissions.ProvinceId', 'SettlementId', 'COLUMN';
IF COL_LENGTH('dbo.CasusBellis', 'ProvinceId') IS NOT NULL
   AND COL_LENGTH('dbo.CasusBellis', 'SettlementId') IS NULL
    EXEC sp_rename 'dbo.CasusBellis.ProvinceId', 'SettlementId', 'COLUMN';
IF COL_LENGTH('dbo.PolityLanguageActions', 'ProvinceId') IS NOT NULL
    ALTER TABLE dbo.PolityLanguageActions DROP COLUMN ProvinceId;
-- 旧索引 IX_Settlements_Province 依赖 ProvinceId，须先删除索引再删列
IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Settlements_Province'
           AND object_id = OBJECT_ID('dbo.Settlements'))
    DROP INDEX IX_Settlements_Province ON dbo.Settlements;
IF COL_LENGTH('dbo.Settlements', 'ProvinceId') IS NOT NULL
    ALTER TABLE dbo.Settlements DROP COLUMN ProvinceId;
GO

-- 4. 归属历史表：ProvinceOwnershipHistory → SettlementOwnershipHistory（保留历史数据）
IF OBJECT_ID('dbo.SettlementOwnershipHistory', 'U') IS NULL AND OBJECT_ID('dbo.ProvinceOwnershipHistory', 'U') IS NOT NULL
    EXEC sp_rename 'dbo.ProvinceOwnershipHistory', 'SettlementOwnershipHistory';
GO
IF COL_LENGTH('dbo.SettlementOwnershipHistory', 'ProvinceId') IS NOT NULL
   AND COL_LENGTH('dbo.SettlementOwnershipHistory', 'SettlementId') IS NULL
    EXEC sp_rename 'dbo.SettlementOwnershipHistory.ProvinceId', 'SettlementId', 'COLUMN';
GO

-- 5. 删除行省表（依赖的索引随表删除）
IF OBJECT_ID('dbo.Provinces', 'U') IS NOT NULL
    DROP TABLE dbo.Provinces;
GO
