using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using NAudio.Wave;
using Xunit;

namespace OpenUtau.Cli.Test {
    public class SingerPhonemizerToolsCliTests {
        private static void CreateDummyWav(string path) {
            int sampleRate = 44100;
            int totalSamples = sampleRate / 4;
            using var writer = new WaveFileWriter(path, new WaveFormat(sampleRate, 16, 1));
            var bytes = new byte[totalSamples * 2];
            for (int i = 0; i < totalSamples; i++) {
                short s = (short)(Math.Sin(2.0 * Math.PI * 261.63 * i / sampleRate) * 0.4 * short.MaxValue);
                bytes[i * 2] = (byte)(s & 0xFF);
                bytes[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
            }
            writer.Write(bytes, 0, bytes.Length);
        }

        private static string CreateValidClassicBank(string root, string name, string alias) {
            string dir = Path.Combine(root, name);
            Directory.CreateDirectory(dir);
            CreateDummyWav(Path.Combine(dir, "sample.wav"));
            File.WriteAllText(Path.Combine(dir, "character.txt"), $"name={name}\n", Encoding.UTF8);
            File.WriteAllText(Path.Combine(dir, "character.yaml"), "text_file_encoding: utf-8\nsinger_type: utau\n", Encoding.UTF8);
            File.WriteAllText(Path.Combine(dir, "oto.ini"), $"sample.wav={alias},10,60,-150,20,10\n", Encoding.UTF8);
            return dir;
        }

        [Fact]
        public async Task Singer_ListInfoOtosCheckPublishInstallRegenFrqAndMerge() {
            using var ws = new CliTempWorkspace();
            string singersRoot = ws.WorkPath("singers");
            string bankA = CreateValidClassicBank(singersRoot, "BankA", "あ");
            string bankB = CreateValidClassicBank(singersRoot, "BankB", "い");

            var rList = await ws.RunCliAsync("--singer-dir", singersRoot, "singer", "list", "--json");
            Assert.Equal(0, rList.ExitCode);
            Assert.Contains("BankA", rList.Stdout);

            var rInfo = await ws.RunCliAsync("--singer-dir", singersRoot, "singer", "info", "BankA", "--json");
            Assert.Equal(0, rInfo.ExitCode);
            Assert.Contains("otoCount", rInfo.Stdout);

            var rOtos = await ws.RunCliAsync("--singer-dir", singersRoot, "singer", "otos", "BankA", "--search", "あ", "--json");
            Assert.Equal(0, rOtos.ExitCode);
            Assert.Contains("sample.wav", rOtos.Stdout);

            var rCheck = await ws.RunCliAsync("singer", "check", bankA, "--json");
            Assert.Equal(0, rCheck.ExitCode);

            // Publish BankA and install into isolated DataDir/Singers
            string zipPath = ws.WorkPath("BankA.zip");
            Assert.Equal(0, (await ws.RunCliAsync("--singer-dir", singersRoot, "singer", "publish", "BankA", zipPath)).ExitCode);
            Assert.True(File.Exists(zipPath));

            Assert.Equal(0, (await ws.RunCliAsync("singer", "install", zipPath, "--text-encoding", "utf-8")).ExitCode);
            var rListInstalled = await ws.RunCliAsync("singer", "list", "--json");
            Assert.Equal(0, rListInstalled.ExitCode);
            Assert.Contains("BankA", rListInstalled.Stdout);

            // Regen FRQ (dio + crepe)
            Assert.Equal(0, (await ws.RunCliAsync("singer", "regen-frq", bankA, "--method", "dio")).ExitCode);
            Assert.True(File.Exists(Path.Combine(bankA, "sample_wav.frq")));
            File.Delete(Path.Combine(bankA, "sample_wav.frq"));
            Assert.Equal(0, (await ws.RunCliAsync("singer", "regen-frq", bankA, "--method", "crepe")).ExitCode);
            Assert.True(File.Exists(Path.Combine(bankA, "sample_wav.frq")));

            // Merge BankB into the installed BankA in ws.DataDir/Singers (avoids duplicate BankA ID ambiguity)
            var rMerge = await ws.RunCliAsync("--singer-dir", singersRoot, "singer", "merge", "BankA", "BankB", "--color", "Soft", "--json");
            Assert.Equal(0, rMerge.ExitCode);
            string installedBankAYaml = Path.Combine(ws.DataDir, "Singers", "BankA", "character.yaml");
            Assert.Contains("Soft", await File.ReadAllTextAsync(installedBankAYaml, TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task PhonemizerToolPackageConfigCache_AllWorkInIsolation() {
            using var ws = new CliTempWorkspace();

            // Phonemizer list, test, g2p, init-js
            var rPhList = await ws.RunCliAsync("phonemizer", "list", "--json");
            Assert.Equal(0, rPhList.ExitCode);
            Assert.Contains("EN ARPA", rPhList.Stdout);

            var rPhTest = await ws.RunCliAsync("phonemizer", "test", "EN ARPA", "hello", "world", "--json");
            Assert.Equal(0, rPhTest.ExitCode);
            Assert.Contains("hh", rPhTest.Stdout);

            var rG2pList = await ws.RunCliAsync("phonemizer", "g2p", "--list", "--json");
            Assert.Equal(0, rG2pList.ExitCode);
            Assert.Contains("arpabet", rG2pList.Stdout);

            var rG2pQuery = await ws.RunCliAsync("phonemizer", "g2p", "arpabet", "hello", "--json");
            Assert.Equal(0, rG2pQuery.ExitCode);
            Assert.Contains("hh", rG2pQuery.Stdout);

            var rInitJs = await ws.RunCliAsync("phonemizer", "init-js", "cli-sample-js", "--json");
            Assert.Equal(0, rInitJs.ExitCode);
            Assert.True(File.Exists(Path.Combine(ws.DataDir, "Dependencies", "cli-sample-js", "oudep.yaml")));

            // Tool list
            var rTools = await ws.RunCliAsync("tool", "list", "--json");
            Assert.Equal(0, rTools.ExitCode);
            Assert.Contains("WORLDLINE-R", rTools.Stdout);

            // Package list & check
            var rPkgList = await ws.RunCliAsync("package", "list", "--json");
            Assert.Equal(0, rPkgList.ExitCode);
            var rPkgCheckOk = await ws.RunCliAsync("package", "check", "--renderer", "WORLDLINE-R", "--json");
            Assert.Equal(0, rPkgCheckOk.ExitCode);
            var rPkgCheckMissing = await ws.RunCliAsync("package", "check", "--renderer", "WORLDLINE-R1.1", "--json");
            Assert.Equal(1, rPkgCheckMissing.ExitCode);
            Assert.Contains("hnsep_240512", rPkgCheckMissing.Stdout);

            // Config paths / get / set (isolated to ws.DataDir!)
            var rPaths = await ws.RunCliAsync("config", "paths", "--json");
            Assert.Equal(0, rPaths.ExitCode);
            Assert.Contains(ws.DataDir, rPaths.Stdout);

            Assert.Equal(0, (await ws.RunCliAsync("config", "set", "NumRenderThreads", "4")).ExitCode);
            var rGet = await ws.RunCliAsync("config", "get", "NumRenderThreads");
            Assert.Equal(0, rGet.ExitCode);
            Assert.Equal("4", rGet.Stdout.Trim());

            // Cache info & clear
            await File.WriteAllTextAsync(Path.Combine(ws.CacheDir, "dummy.tmp"), "12345", TestContext.Current.CancellationToken);
            var rCacheInfo = await ws.RunCliAsync("cache", "info", "--json");
            Assert.Equal(0, rCacheInfo.ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("cache", "clear", "--json")).ExitCode);
            Assert.Empty(Directory.GetFiles(ws.CacheDir));
        }
    }
}
