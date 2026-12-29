using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace OpenUtau.Cli.Test {
    public class TrackPartNoteBatchCliTests {
        [Fact]
        public async Task TrackPartNoteAndBatchEdits_EndToEndWorkflow() {
            using var ws = new CliTempWorkspace();
            string proj = ws.WorkPath("edit.ustx");

            Assert.Equal(0, (await ws.RunCliAsync("project", "new", "-o", proj)).ExitCode);

            // Track add / set / move / list / remove
            Assert.Equal(0, (await ws.RunCliAsync("track", "add", proj, "--name", "Harmony", "--color", "Red", "-i")).ExitCode);
            var rTrackSet = await ws.RunCliAsync("track", "set", proj, "Harmony", "--volume", "-3.5", "--pan", "25", "--mixfx", "true", "--eq-high", "2.0", "-i", "--json");
            Assert.Equal(0, rTrackSet.ExitCode);
            using (var doc = rTrackSet.ParseJson()) {
                Assert.True(doc.RootElement.GetProperty("mixFxEnabled").GetBoolean());
                Assert.Equal(-3.5, doc.RootElement.GetProperty("volume").GetDouble(), 2);
            }
            Assert.Equal(0, (await ws.RunCliAsync("track", "move", proj, "Harmony", "0", "-i")).ExitCode);
            var rTracks = await ws.RunCliAsync("track", "list", proj, "--json");
            Assert.Equal(0, rTracks.ExitCode);
            Assert.Contains("Harmony", rTracks.Stdout);

            // Part add-voice / add-wave / set / split / merge / remove
            Assert.Equal(0, (await ws.RunCliAsync("part", "add-voice", proj, "--track", "0", "--name", "Verse", "--duration", "1920", "-i")).ExitCode);
            string sineWav = Path.Combine(ws.TestFilesDir, "sine.wav");
            Assert.Equal(0, (await ws.RunCliAsync("part", "add-wave", proj, sineWav, "--track", "1", "--pos", "0", "-i")).ExitCode);
            var rParts = await ws.RunCliAsync("part", "list", proj, "--json");
            Assert.Equal(0, rParts.ExitCode);
            Assert.Contains("wave", rParts.Stdout);

            // Add notes (single + JSON)
            Assert.Equal(0, (await ws.RunCliAsync("note", "add", proj, "--part", "Verse", "--pos", "0", "--dur", "480", "--tone", "C4", "--lyric", "ka", "-i")).ExitCode);
            string notesJson = ws.WorkPath("notes.json");
            await File.WriteAllTextAsync(notesJson, "[{\"position\":480,\"duration\":480,\"tone\":\"D4\",\"lyric\":\"sa\"},{\"position\":960,\"duration\":480,\"tone\":\"E4\",\"lyric\":\"-\"}]", TestContext.Current.CancellationToken);
            Assert.Equal(0, (await ws.RunCliAsync("note", "add", proj, "--part", "Verse", "--from-json", notesJson, "-i")).ExitCode);

            // Edit notes, lyrics, commonnote, curves
            Assert.Equal(0, (await ws.RunCliAsync("note", "edit", proj, "--part", "Verse", "--index", "0", "--transpose", "2", "--vibrato-length", "40", "--exp", "dyn=120", "-i")).ExitCode);
            var rNotes = await ws.RunCliAsync("note", "list", proj, "--part", "Verse", "--json");
            Assert.Equal(0, rNotes.ExitCode);
            using (var doc = rNotes.ParseJson()) {
                Assert.Equal(3, doc.RootElement.GetArrayLength());
                Assert.Equal(62, doc.RootElement[0].GetProperty("tone").GetInt32());
            }

            string commonPath = ws.WorkPath("common.json");
            Assert.Equal(0, (await ws.RunCliAsync("note", "commonnote", proj, "--part", "Verse", "--export", commonPath)).ExitCode);
            Assert.True(File.Exists(commonPath));

            Assert.Equal(0, (await ws.RunCliAsync("note", "curves", proj, "--part", "Verse", "--abbr", "pitd", "--set", "0:0,240:100,480:0", "-i")).ExitCode);
            var rCurves = await ws.RunCliAsync("note", "curves", proj, "--part", "Verse", "--json");
            Assert.Contains("pitd", rCurves.Stdout);
            Assert.Equal(0, (await ws.RunCliAsync("note", "curves", proj, "--part", "Verse", "--abbr", "pitd", "--clear", "-i")).ExitCode);

            // Batch edits: list, romaji-to-hiragana, dash-to-plus-tilda, transpose, auto-legato, reset-all
            var rBatchList = await ws.RunCliAsync("batch", "list", "--json");
            Assert.Equal(0, rBatchList.ExitCode);
            Assert.Contains("romaji-to-hiragana", rBatchList.Stdout);

            Assert.Equal(0, (await ws.RunCliAsync("batch", "run", proj, "romaji-to-hiragana", "--part", "Verse", "-i")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("batch", "run", proj, "dash-to-plus-tilda", "--part", "Verse", "-i")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("batch", "run", proj, "transpose", "--part", "Verse", "--semitones", "3", "-i")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("batch", "run", proj, "auto-legato", "--part", "Verse", "-i")).ExitCode);

            var rAfterBatch = await ws.RunCliAsync("note", "list", proj, "--part", "Verse", "--json");
            using (var doc = rAfterBatch.ParseJson()) {
                Assert.Equal("か", doc.RootElement[0].GetProperty("lyric").GetString());
                Assert.Equal("さ", doc.RootElement[1].GetProperty("lyric").GetString());
                Assert.Equal("+~", doc.RootElement[2].GetProperty("lyric").GetString());
                Assert.Equal(65, doc.RootElement[0].GetProperty("tone").GetInt32());
            }

            // Part split & merge
            Assert.Equal(0, (await ws.RunCliAsync("part", "split", proj, "Verse", "--at", "480", "-i")).ExitCode);
            var rAfterSplit = await ws.RunCliAsync("part", "list", proj, "--track", "0", "--json");
            using (var doc = rAfterSplit.ParseJson()) {
                Assert.Equal(2, doc.RootElement.GetArrayLength());
            }

            // Remove note, remove part, remove track
            Assert.Equal(0, (await ws.RunCliAsync("note", "remove", proj, "--part", "0", "--index", "0", "-i")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("part", "remove", proj, "0", "-i")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("track", "remove", proj, "1", "-i")).ExitCode);
        }
    }
}
