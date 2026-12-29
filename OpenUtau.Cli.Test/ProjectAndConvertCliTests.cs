using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace OpenUtau.Cli.Test {
    public class ProjectAndConvertCliTests {
        [Fact]
        public async Task ProjectLifecycle_NewInfoValidateTempoTimesigKeyExpressionsTemplateImport() {
            using var ws = new CliTempWorkspace();
            string projPath = ws.WorkPath("song.ustx");

            // 1. project new
            var rNew = await ws.RunCliAsync("project", "new", "-o", projPath, "--name", "TestSong", "--bpm", "130", "--timesig", "3/4", "--key", "D", "--json");
            Assert.Equal(0, rNew.ExitCode);
            Assert.True(File.Exists(projPath));
            using (var doc = rNew.ParseJson()) {
                Assert.Equal("TestSong", doc.RootElement.GetProperty("name").GetString());
                Assert.Equal(2, doc.RootElement.GetProperty("key").GetInt32());
            }

            // 2. project tempo --bpm --remap + --add + --remove
            var rTempo = await ws.RunCliAsync("project", "tempo", projPath, "--bpm", "145", "--remap", "--add", "960:160", "-i", "--json");
            Assert.Equal(0, rTempo.ExitCode);
            using (var doc = rTempo.ParseJson()) {
                Assert.Equal(2, doc.RootElement.GetProperty("tempos").GetArrayLength());
            }

            var rTempoRem = await ws.RunCliAsync("project", "tempo", projPath, "--remove", "960", "-i", "--json");
            Assert.Equal(0, rTempoRem.ExitCode);
            using (var doc = rTempoRem.ParseJson()) {
                Assert.Equal(1, doc.RootElement.GetProperty("tempos").GetArrayLength());
            }

            // 3. project timesig
            var rTs = await ws.RunCliAsync("project", "timesig", projPath, "--set", "4/4", "--add", "2:6/8", "-i", "--json");
            Assert.Equal(0, rTs.ExitCode);
            var rTsRem = await ws.RunCliAsync("project", "timesig", projPath, "--remove", "2", "-i", "--json");
            Assert.Equal(0, rTsRem.ExitCode);

            // 4. project key
            var rKey = await ws.RunCliAsync("project", "key", projPath, "--set", "F#", "-i", "--json");
            Assert.Equal(0, rKey.ExitCode);
            using (var doc = rKey.ParseJson()) {
                Assert.Equal(6, doc.RootElement.GetProperty("key").GetInt32());
            }

            // 5. project expressions
            var rExpAdd = await ws.RunCliAsync("project", "expressions", projPath, "--add", "xcli:CliExp:0:100:50", "-i");
            Assert.Equal(0, rExpAdd.ExitCode);
            var rExpList = await ws.RunCliAsync("project", "expressions", projPath, "--json");
            Assert.Equal(0, rExpList.ExitCode);
            Assert.Contains("xcli", rExpList.Stdout);
            var rExpRem = await ws.RunCliAsync("project", "expressions", projPath, "--remove", "xcli", "-i");
            Assert.Equal(0, rExpRem.ExitCode);

            // 6. project info & validate
            var rInfo = await ws.RunCliAsync("project", "info", projPath, "--json");
            Assert.Equal(0, rInfo.ExitCode);
            var rVal = await ws.RunCliAsync("project", "validate", projPath, "--json");
            Assert.Equal(0, rVal.ExitCode);

            // 7. save-template & new --template
            string tplPath = ws.WorkPath("tpl.ustx");
            Assert.Equal(0, (await ws.RunCliAsync("project", "save-template", projPath, "-o", tplPath)).ExitCode);
            string fromTpl = ws.WorkPath("from_tpl.ustx");
            Assert.Equal(0, (await ws.RunCliAsync("project", "new", "-o", fromTpl, "--template", tplPath)).ExitCode);

            // 8. import-tracks
            string otherPath = ws.WorkPath("other.ustx");
            Assert.Equal(0, (await ws.RunCliAsync("project", "new", "-o", otherPath, "--name", "Other")).ExitCode);
            var rImp = await ws.RunCliAsync("project", "import-tracks", projPath, otherPath, "-i", "--json");
            Assert.Equal(0, rImp.ExitCode);
            using (var doc = rImp.ParseJson()) {
                Assert.Equal(1, doc.RootElement.GetProperty("tracksAdded").GetInt32());
                Assert.Equal(2, doc.RootElement.GetProperty("totalTracks").GetInt32());
            }
        }

        [Fact]
        public async Task Convert_DetectAndRoundTrips_BetweenSupportedFormats() {
            using var ws = new CliTempWorkspace();

            // Detect real fixtures
            string dummyUst = Path.Combine(ws.TestUstsDir, "_dummy.ust");
            string musicXml = Path.Combine(ws.TestFilesDir, "MusicXML", "61a-Lyrics.musicxml");
            string svp = Path.Combine(ws.TestFilesDir, "Svp", "instrumental.svp");

            var dUst = await ws.RunCliAsync("convert", "detect", dummyUst, "--json");
            Assert.Equal(0, dUst.ExitCode);
            Assert.Contains("Ust", dUst.Stdout);

            var dXml = await ws.RunCliAsync("convert", "detect", musicXml, "--json");
            Assert.Equal(0, dXml.ExitCode);
            Assert.Contains("Musicxml", dXml.Stdout);

            var dSvp = await ws.RunCliAsync("convert", "detect", svp, "--json");
            Assert.Equal(0, dSvp.ExitCode);
            Assert.Contains("Svp", dSvp.Stdout);

            // Convert _dummy.ust -> .ustx
            string fromUst = ws.WorkPath("from_ust.ustx");
            Assert.Equal(0, (await ws.RunCliAsync("convert", dummyUst, "-o", fromUst)).ExitCode);
            Assert.True(File.Exists(fromUst));

            // Convert MusicXML -> .ustx
            string fromXml = ws.WorkPath("from_xml.ustx");
            Assert.Equal(0, (await ws.RunCliAsync("convert", musicXml, "-o", fromXml)).ExitCode);
            Assert.True(File.Exists(fromXml));

            // Build a small song and export to .mid, .vvproj, .ust, .ds
            string song = ws.WorkPath("conv_song.ustx");
            Assert.Equal(0, (await ws.RunCliAsync("project", "new", "-o", song)).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("part", "add-voice", song, "--name", "V1", "--duration", "1920", "-i")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("note", "add", song, "--pos", "0", "--dur", "480", "--tone", "C4", "--lyric", "あ", "-i")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("note", "add", song, "--pos", "480", "--dur", "480", "--tone", "D4", "--lyric", "い", "-i")).ExitCode);

            string mid = ws.WorkPath("conv.mid");
            Assert.Equal(0, (await ws.RunCliAsync("convert", song, "-o", mid)).ExitCode);
            Assert.True(new FileInfo(mid).Length > 0);
            Assert.Equal(0, (await ws.RunCliAsync("convert", mid, "-o", ws.WorkPath("from_mid.ustx"))).ExitCode);

            string vvproj = ws.WorkPath("conv.vvproj");
            Assert.Equal(0, (await ws.RunCliAsync("convert", song, "-o", vvproj)).ExitCode);
            Assert.True(new FileInfo(vvproj).Length > 0);
            Assert.Equal(0, (await ws.RunCliAsync("convert", vvproj, "-o", ws.WorkPath("from_vv.ustx"))).ExitCode);

            string ustOut = ws.WorkPath("conv.ust");
            Assert.Equal(0, (await ws.RunCliAsync("convert", song, "-o", ustOut)).ExitCode);
            Assert.True(new FileInfo(ustOut).Length > 0);

            // Non-DiffSinger track -> convert --to ds returns runtime error cleanly
            string dsFailOut = ws.WorkPath("conv_fail.ds");
            var rDsFail = await ws.RunCliAsync("convert", song, "--to", "ds", "-o", dsFailOut);
            Assert.Equal(1, rDsFail.ExitCode);

            // Minimal DiffSinger singer -> convert --to ds succeeds and outputs valid JSON array
            string dsSingers = ws.WorkPath("ds_singers");
            string dsBank = Path.Combine(dsSingers, "MiniDS");
            Directory.CreateDirectory(dsBank);
            await File.WriteAllTextAsync(Path.Combine(dsBank, "character.txt"), "name=MiniDS\n", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(dsBank, "character.yaml"), "singer_type: diffsinger\ntext_file_encoding: utf-8\n", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(dsBank, "dsconfig.yaml"), "phonemes: phonemes.txt\n", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(dsBank, "phonemes.txt"), "SP\nAP\na\ni\nu\ne\no\n", TestContext.Current.CancellationToken);

            string dsSong = ws.WorkPath("ds_song.ustx");
            Assert.Equal(0, (await ws.RunCliAsync("project", "new", "-o", dsSong)).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("--singer-dir", dsSingers, "track", "set", dsSong, "0", "--singer", "MiniDS", "-i")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("--singer-dir", dsSingers, "part", "add-voice", dsSong, "--name", "V1", "--duration", "1920", "-i")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("--singer-dir", dsSingers, "note", "add", dsSong, "--pos", "0", "--dur", "480", "--tone", "C4", "--lyric", "a", "-i")).ExitCode);

            string dsOut = ws.WorkPath("conv.ds");
            var rDs = await ws.RunCliAsync("--singer-dir", dsSingers, "convert", dsSong, "--to", "ds", "-o", dsOut);
            Assert.Equal(0, rDs.ExitCode);
            using (var dsDoc = JsonDocument.Parse(await File.ReadAllTextAsync(dsOut, TestContext.Current.CancellationToken))) {
                Assert.Equal(JsonValueKind.Array, dsDoc.RootElement.ValueKind);
                Assert.True(dsDoc.RootElement.GetArrayLength() > 0);
            }
        }
    }
}
