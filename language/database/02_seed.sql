-- 语脉 v1.5 / P8 静态配置种子（与 Engine/Configuration/Data 的 JSON 保持一致）
SET NOCOUNT ON;
GO

IF NOT EXISTS (SELECT 1 FROM dbo.TerrainTypes WHERE TerrainId = 0)
INSERT INTO dbo.TerrainTypes(TerrainId, Code, Name, InnovationMul, BorrowMul, DefenseBonus, StandardMul, IdentityDrift, InitialPopBase) VALUES
(0, N'Plain',   N'平原', 1.00, 1.00, 0.00, 1.00, 0.00, 95),
(1, N'Valley',  N'河谷', 1.00, 1.10, 0.10, 1.00, 0.00, 80),
(2, N'Coast',   N'海岸', 1.00, 1.20, 0.00, 1.00, 0.00, 85),
(3, N'Hills',   N'丘陵', 1.10, 0.90, 0.15, 0.90, 0.10, 60),
(4, N'Wetland', N'湿地', 1.15, 0.85, 0.20, 0.80, 0.10, 50),
(5, N'Island',  N'海岛', 1.10, 0.80, 0.25, 0.80, 0.15, 40);

IF NOT EXISTS (SELECT 1 FROM dbo.RouteTypes WHERE RouteTypeId = 0)
INSERT INTO dbo.RouteTypes(RouteTypeId, Code, Name, Passability, IsWater) VALUES
(0, N'PlainRoad', N'平原大道', 0.85, 0),
(1, N'ValleyCorridor', N'河谷走廊', 0.80, 1),
(2, N'CoastRoad', N'海岸大道', 0.85, 0),
(3, N'HillTrail', N'丘陵山道', 0.65, 0),
(4, N'HillTrailSteep', N'丘陵险道', 0.60, 0),
(5, N'ValleyFerry', N'河谷渡口', 0.55, 1),
(6, N'WetlandWaterway', N'湿地水道', 0.55, 1),
(7, N'RiverSeaPlain', N'河海平原', 0.60, 1),
(8, N'FoothillGorge', N'山麓峡谷', 0.45, 0),
(9, N'ArchipelagoRoute', N'群岛航线', 0.30, 1),
(10, N'StraitRoute', N'海峡航线', 0.15, 1);

IF NOT EXISTS (SELECT 1 FROM dbo.Meanings WHERE MeaningId = 1)
INSERT INTO dbo.Meanings(MeaningId, Code, Name, IsCore, EraUnlocked, ProtoForm) VALUES
(1, N'water', N'水', 1, 0, N'sui'),
(2, N'fire', N'火', 1, 0, N'ka'),
(3, N'mountain', N'山', 1, 0, N'tan'),
(4, N'tree', N'树', 1, 0, N'mu'),
(5, N'person', N'人', 1, 0, N'min'),
(6, N'fish', N'鱼', 1, 0, N'pai'),
(7, N'bird', N'鸟', 1, 0, N'toli'),
(8, N'sun', N'日', 1, 0, N'hi'),
(9, N'moon', N'月', 1, 0, N'luna'),
(10, N'rain', N'雨', 1, 0, N'ame'),
(11, N'stone', N'石', 1, 0, N'ko'),
(12, N'home', N'家', 1, 0, N'domu'),
(13, N'road', N'路', 1, 0, N'lo'),
(14, N'heart', N'心', 1, 0, N'sim'),
(15, N'hand', N'手', 1, 0, N'te'),
(16, N'eat', N'吃', 1, 0, N'paku'),
(17, N'walk', N'走', 1, 0, N'kulu'),
(18, N'see', N'看', 1, 0, N'mi'),
(19, N'big', N'大', 1, 0, N'pela'),
(20, N'small', N'小', 1, 0, N'sio');

IF NOT EXISTS (SELECT 1 FROM dbo.SoundRules WHERE RuleId = 1)
INSERT INTO dbo.SoundRules(RuleId, Code, Name, ConditionType, ChangeSpec, Description) VALUES
(1, N'InitialVoicing', N'词首清音浊化', N'WordInitial',
 N'{"operation":"Replace","targets":["p","t","k"],"replacements":{"p":"b","t":"d","k":"g"}}', N'词首 p/t/k 浊化'),
(2, N'IntervocalicVoicing', N'元音间浊化', N'Intervocalic',
 N'{"operation":"Replace","targets":["p","t","k"],"replacements":{"p":"b","t":"d","k":"g"}}', N'元音间 p/t/k 浊化'),
(3, N'PalatalizationS', N's 颚化', N'BeforeToken',
 N'{"operation":"Replace","targets":["s"],"followingToken":"i","replacements":{"s":"sh"}}', N'i 前 s 变 sh'),
(4, N'FinalVowelDeletion', N'词尾元音脱落', N'WordFinalVowel',
 N'{"operation":"Delete","targets":[]}', N'词尾元音删除，保留至少一个元音'),
(5, N'FinalStopDeletion', N'词尾塞音脱落', N'WordFinal',
 N'{"operation":"Delete","targets":["p","t","k"]}', N'词尾塞音删除'),
(6, N'InitialSpirantization', N'词首擦化', N'WordInitial',
 N'{"operation":"Replace","targets":["p","t","k"],"replacements":{"p":"f","t":"s","k":"h"}}', N'词首擦化'),
(7, N'FinalNasalization', N'词尾鼻化', N'WordFinalVowel',
 N'{"operation":"Append","targets":["a","e","o"],"appendToken":"n"}', N'词尾元音后加 n'),
(8, N'FinalVowelRaising', N'词尾元音高化', N'WordFinalVowel',
 N'{"operation":"Replace","targets":["a","e","o"],"replacements":{"a":"e","e":"i","o":"u"}}', N'词尾元音高化'),
(9, N'InitialAugment', N'词首增音', N'WordInitialVowel',
 N'{"operation":"Prepend","targets":[],"prependToken":"h"}', N'词首元音前加 h'),
(10, N'IntervocalicSpirantization', N'元音间擦化', N'Intervocalic',
 N'{"operation":"Replace","targets":["p","t","k"],"replacements":{"p":"f","t":"s","k":"h"}}', N'元音间擦化');
GO
