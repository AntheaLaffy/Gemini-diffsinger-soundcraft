using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace OpenUtau.Cli.Test {
    public class EngineAdaptationCliTests {
        [Fact]
        public async Task Render_PrefOverrides_ValidatesAndAppliesTemporarily() {
            using var ws = new CliTempWorkspace();
            string proj = ws.WorkPath("pref_render.ustx");
            Assert.Equal(0, (await ws.RunCliAsync("project", "new", "-o", proj)).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("part", "add-voice", proj, "--duration", "960", "-i")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("note", "add", proj, "--pos", "0", "--dur", "480", "--tone", "C4", "--lyric", "a", "-i")).ExitCode);

            // Valid engine pref overrides reflected in dry-run JSON
            var rOk = await ws.RunCliAsync("render", proj, "--dry-run",
                "--pref", "DiffSingerStepsVariance=12",
                "--pref", "WorldlineR=1",
                "--pref", "DiffSingerTensorCache=false",
                "--json");
            Assert.Equal(0, rOk.ExitCode);
            using (var doc = rOk.ParseJson()) {
                var prefs = doc.RootElement.GetProperty("prefOverrides");
                Assert.Equal(12, prefs.GetProperty("DiffSingerStepsVariance").GetInt32());
                Assert.Equal(1, prefs.GetProperty("WorldlineR").GetInt32());
                Assert.False(prefs.GetProperty("DiffSingerTensorCache").GetBoolean());
            }

            // Unknown pref key fails with usage error (exit 2) and suggests close match
            var rBad = await ws.RunCliAsync("render", proj, "--dry-run", "--pref", "DiffSingerStepz=10");
            Assert.Equal(2, rBad.ExitCode);
            Assert.Contains("DiffSingerSteps", rBad.Stderr);
        }

        [Fact]
        public async Task ToolInspectAndExpressionSync_DiscoverAndRegisterEngineExpressions() {
            using var ws = new CliTempWorkspace();

            // 1. tool inspect WORLDLINE-R1.1 -> reports hnsep_240512 package requirement
            var rW11 = await ws.RunCliAsync("tool", "inspect", "WORLDLINE-R1.1", "--json");
            Assert.Equal(0, rW11.ExitCode);
            Assert.Contains("hnsep_240512", rW11.Stdout);

            // 2. tool inspect CLASSIC --resampler worldline
            var rClassic = await ws.RunCliAsync("tool", "inspect", "CLASSIC", "--resampler", "worldline", "--json");
            Assert.Equal(0, rClassic.ExitCode);
            using (var doc = rClassic.ParseJson()) {
                Assert.Equal("CLASSIC", doc.RootElement.GetProperty("renderer").GetString());
                Assert.False(doc.RootElement.GetProperty("supportsRenderPitch").GetBoolean());
            }

            // 3. Create minimal DiffSinger voicebank with speakers -> inspect & sync suggested expressions
            string dsSingers = ws.WorkPath("ds_singers");
            string dsBank = Path.Combine(dsSingers, "MiniDS");
            Directory.CreateDirectory(dsBank);
            await File.WriteAllTextAsync(Path.Combine(dsBank, "character.txt"), "name=MiniDS\n", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(dsBank, "character.yaml"),
                "singer_type: diffsinger\ntext_file_encoding: utf-8\nsubbanks:\n- color: soft\n  prefix: ''\n  suffix: ''\n  tone_ranges:\n  - C1-B7\n",
                TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(dsBank, "dsconfig.yaml"),
                "phonemes: phonemes.txt\nspeakers:\n- soft\n",
                TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(dsBank, "phonemes.txt"), "SP\nAP\na\n", TestContext.Current.CancellationToken);

            var rDsInspect = await ws.RunCliAsync("--singer-dir", dsSingers, "tool", "inspect", "DIFFSINGER", "--singer", "MiniDS", "--json");
            Assert.Equal(0, rDsInspect.ExitCode);
            using (var doc = rDsInspect.ParseJson()) {
                Assert.True(doc.RootElement.GetProperty("supportsRenderPitch").GetBoolean());
                Assert.True(doc.RootElement.GetProperty("supportsRealCurve").GetBoolean());
                string suggestedText = doc.RootElement.GetProperty("suggestedExpressions").ToString();
                Assert.Contains("velc", suggestedText);
                Assert.Contains("ene", suggestedText);
                Assert.Contains("pexp", suggestedText);
                Assert.Contains("cl01", suggestedText);
            }

            // 4. Sync suggested expressions into project and track
            string proj = ws.WorkPath("ds_sync.ustx");
            Assert.Equal(0, (await ws.RunCliAsync("project", "new", "-o", proj)).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("--singer-dir", dsSingers, "track", "set", proj, "0", "--singer", "MiniDS", "-i")).ExitCode);

            var rSync = await ws.RunCliAsync("--singer-dir", dsSingers, "project", "expressions", proj, "--sync-suggested", "-i", "--json");
            Assert.Equal(0, rSync.ExitCode);
            using (var doc = rSync.ParseJson()) {
                string added = doc.RootElement.GetProperty("added").ToString();
                Assert.Contains("velc", added);
                Assert.Contains("ene", added);
                Assert.Contains("pexp", added);
                Assert.Contains("cl01", added);
            }

            // 5. Track-level expression overrides (add, list, remove)
            Assert.Equal(0, (await ws.RunCliAsync("--singer-dir", dsSingers, "track", "expressions", proj, "0", "--add", "texp:TrackExp:0:100:25", "-i")).ExitCode);
            var rTrkExp = await ws.RunCliAsync("--singer-dir", dsSingers, "track", "expressions", proj, "0", "--json");
            Assert.Equal(0, rTrkExp.ExitCode);
            Assert.Contains("texp", rTrkExp.Stdout);
            Assert.Equal(0, (await ws.RunCliAsync("--singer-dir", dsSingers, "track", "expressions", proj, "0", "--remove", "texp", "-i")).ExitCode);
        }

        [Fact]
        public async Task NoteMaskedCurves_LineSetInspectAndClear_WorksCleanly() {
            using var ws = new CliTempWorkspace();
            string proj = ws.WorkPath("masked.ustx");
            Assert.Equal(0, (await ws.RunCliAsync("project", "new", "-o", proj)).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("part", "add-voice", proj, "--name", "V1", "--duration", "1920", "-i")).ExitCode);

            // Draw line on rpit and set discrete points
            Assert.Equal(0, (await ws.RunCliAsync("note", "masked-curves", proj, "--part", "V1", "--abbr", "rpit", "--line", "0:60:100:65", "-i")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("note", "masked-curves", proj, "--part", "V1", "--abbr", "rpit", "--set", "200:70,205:72", "-i")).ExitCode);

            var rList = await ws.RunCliAsync("note", "masked-curves", proj, "--part", "V1", "--abbr", "rpit", "--json");
            Assert.Equal(0, rList.ExitCode);
            using (var doc = rList.ParseJson()) {
                Assert.Equal(1, doc.RootElement.GetArrayLength());
                Assert.Equal(2, doc.RootElement[0].GetProperty("runCount").GetInt32());
                Assert.True(doc.RootElement[0].GetProperty("stepCount").GetInt32() > 20);
            }

            // Partial clear [0..150] leaves only the 200..205 run
            Assert.Equal(0, (await ws.RunCliAsync("note", "masked-curves", proj, "--part", "V1", "--abbr", "rpit", "--clear", "--from-tick", "0", "--to-tick", "150", "-i")).ExitCode);
            var rAfterPartial = await ws.RunCliAsync("note", "masked-curves", proj, "--part", "V1", "--abbr", "rpit", "--json");
            using (var doc = rAfterPartial.ParseJson()) {
                Assert.Equal(1, doc.RootElement[0].GetProperty("runCount").GetInt32());
                Assert.Equal(2, doc.RootElement[0].GetProperty("stepCount").GetInt32());
            }

            // Full clear removes the masked curve completely
            Assert.Equal(0, (await ws.RunCliAsync("note", "masked-curves", proj, "--part", "V1", "--abbr", "rpit", "--clear", "-i")).ExitCode);
            var rAfterFull = await ws.RunCliAsync("note", "masked-curves", proj, "--part", "V1", "--abbr", "rpit", "--json");
            using (var doc = rAfterFull.ParseJson()) {
                Assert.Equal(0, doc.RootElement.GetArrayLength());
            }
        }
    }
}
