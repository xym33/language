using LinguaTide.Engine.Model;
using LinguaTide.Engine.Persistence;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    public class ArchiveTests
    {
        [Fact]
        public void Summaries_EveryFiftyYears_AndEndingAtThreeHundred_AndArchiveIsReadOnly()
        {
            var engine = new SimulationEngine();
            var world = engine.NewWorld(new NewWorldOptions
            {
                Seed = "archive-summary-1",
                PlayerDoctrine = DoctrineCode.TongWen,
                EnableAiSchools = true,
                EnablePolitics = true
            });
            engine.AdvanceYears(world, 50);
            Assert.Single(world.Summaries);
            Assert.Equal(50, world.Summaries[0].Year);
            Assert.False(string.IsNullOrWhiteSpace(world.Summaries[0].LanguageIndex));
            Assert.False(string.IsNullOrWhiteSpace(world.Summaries[0].NextWatch));
            Assert.True(world.Summaries[0].MajorEvents.Count > 0);
            Assert.Null(world.Ending);

            engine.AdvanceYears(world, 150);
            Assert.Equal(4, world.Summaries.Count);
            // v1.11：结业改为第 300 年，200 年不再生成结局。
            Assert.Null(world.Ending);

            engine.AdvanceYears(world, 100);
            Assert.Equal(6, world.Summaries.Count);
            Assert.NotNull(world.Ending);
            Assert.Equal(300, world.Ending.Year);
            Assert.False(string.IsNullOrWhiteSpace(world.Ending.Outcome));
            Assert.False(string.IsNullOrWhiteSpace(world.Ending.ClaimEvidence));

            string before = SnapshotSerializer.SerializeState(world, false);
            var archive = engine.BuildArchive(world);
            string after = SnapshotSerializer.SerializeState(world, false);
            Assert.Equal(before, after);
            Assert.NotNull(archive.Ending);
            Assert.Equal(6, archive.Summaries.Count);
            Assert.Contains("互通", archive.LanguageIndex);
            Assert.True(archive.WordMuseum.Count > 0);
        }

        [Fact]
        public void Summary_DoesNotRepeat_AndPostTwoHundredDoesNotRejudge()
        {
            var engine = new SimulationEngine();
            var world = engine.NewWorld(new NewWorldOptions
            {
                Seed = "archive-post-200",
                PlayerDoctrine = DoctrineCode.BaoYu,
                EnableAiSchools = true,
                EnablePolitics = true
            });
            engine.AdvanceYears(world, 300);
            var ending = world.Ending;
            Assert.NotNull(ending);
            Assert.Equal(300, ending.Year);
            engine.AdvanceYears(world, 20);
            Assert.Same(ending, world.Ending);
            Assert.Equal(6, world.Summaries.Count);
        }
    }
}
