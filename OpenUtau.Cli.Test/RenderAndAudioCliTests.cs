using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using NAudio.Wave;
using Xunit;

namespace OpenUtau.Cli.Test {
    public class RenderAndAudioCliTests {
        private static string CreateTestVoicebank(string singersRoot, string name) {
            string vbDir = Path.Combine(singersRoot, name);
            Directory.CreateDirectory(vbDir);

            // Generate a clean 0.6s 220Hz 16-bit mono WAV at 44100 Hz
            string wavPath = Path.Combine(vbDir, "vowel.wav");
            int sampleRate = 44100;
            int totalSamples = (int)(sampleRate * 0.6);
            using (var writer = new WaveFileWriter(wavPath, new WaveFormat(sampleRate, 16, 1))) {
                var bytes = new byte[totalSamples * 2];
                for (int i = 0; i < totalSamples; i++) {
                    double t = i / (double)sampleRate;
                    double env = Math.Min(1.0, Math.Min(i / 441.0, (totalSamples - i) / 441.0));
                    short s = (short)(Math.Sin(2.0 * Math.PI * 220.0 * t) * 0.5 * env * short.MaxValue);
                    bytes[i * 2] = (byte)(s & 0xFF);
                    bytes[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
                }
                writer.Write(bytes, 0, bytes.Length);
            }

            File.WriteAllText(Path.Combine(vbDir, "character.txt"), $"name={name}\n", Encoding.UTF8);
            File.WriteAllText(Path.Combine(vbDir, "character.yaml"), "text_file_encoding: utf-8\nsinger_type: utau\n", Encoding.UTF8);
            File.WriteAllText(Path.Combine(vbDir, "oto.ini"),
                "vowel.wav=あ,30,150,-250,40,15\nvowel.wav=い,30,150,-250,40,15\nvowel.wav=う,30,150,-250,40,15\n",
                Encoding.UTF8);
            return vbDir;
        }

        private static (int SampleRate, int Channels, int BitsPerSample, float Peak) InspectWav(string path) {
            using var reader = new WaveFileReader(path);
            var sp = reader.ToSampleProvider();
            var buf = new float[4096];
            float peak = 0f;
            int read;
            while ((read = sp.Read(buf, 0, buf.Length)) > 0) {
                for (int i = 0; i < read; i++) {
                    peak = Math.Max(peak, Math.Abs(buf[i]));
                }
            }
            return (reader.WaveFormat.SampleRate, reader.WaveFormat.Channels, reader.WaveFormat.BitsPerSample, peak);
        }

        [Fact]
        public async Task Render_WorldlineMixdownAndStems_ProducesNonSilentValidWavs() {
            using var ws = new CliTempWorkspace();
            string singersRoot = ws.WorkPath("singers");
            CreateTestVoicebank(singersRoot, "TestVoice");

            string proj = ws.WorkPath("render_test.ustx");
            Assert.Equal(0, (await ws.RunCliAsync("project", "new", "-o", proj, "--bpm", "120")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("--singer-dir", singersRoot, "track", "set", proj, "0",
                "--singer", "TestVoice", "--phonemizer", "JA CV", "--renderer", "WORLDLINE-R", "-i")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("part", "add-voice", proj, "--name", "Lead", "--duration", "1920", "-i")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("note", "add", proj, "--pos", "0", "--dur", "480", "--tone", "A3", "--lyric", "あ", "-i")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("note", "add", proj, "--pos", "480", "--dur", "480", "--tone", "C4", "--lyric", "い", "-i")).ExitCode);

            // Dry run
            var rDry = await ws.RunCliAsync("--singer-dir", singersRoot, "render", proj, "--dry-run", "--json");
            Assert.Equal(0, rDry.ExitCode);
            using (var doc = rDry.ParseJson()) {
                Assert.True(doc.RootElement.GetProperty("dryRun").GetBoolean());
                Assert.True(doc.RootElement.GetProperty("phraseCount").GetInt32() > 0);
            }

            // Mixdown render
            string mixWav = ws.WorkPath("mix.wav");
            var rMix = await ws.RunCliAsync("--singer-dir", singersRoot, "render", proj, "-o", mixWav, "--json");
            Assert.Equal(0, rMix.ExitCode);
            Assert.True(File.Exists(mixWav));
            var mixInfo = InspectWav(mixWav);
            Assert.Equal(44100, mixInfo.SampleRate);
            Assert.Equal(2, mixInfo.Channels);
            Assert.Equal(16, mixInfo.BitsPerSample);
            Assert.True(mixInfo.Peak > 0.01f, $"Expected non-silent mixdown audio, got peak={mixInfo.Peak}");

            // Stems render
            string stemBase = ws.WorkPath("stems", "song.wav");
            var rStems = await ws.RunCliAsync("--singer-dir", singersRoot, "render", proj, "--stems", "-o", stemBase, "--json");
            Assert.Equal(0, rStems.ExitCode);
            string expectedStem = ws.WorkPath("stems", "song_Track1.wav");
            Assert.True(File.Exists(expectedStem));
            var stemInfo = InspectWav(expectedStem);
            Assert.Equal(44100, stemInfo.SampleRate);
            Assert.Equal(1, stemInfo.Channels);
            Assert.True(stemInfo.Peak > 0.01f, $"Expected non-silent stem audio, got peak={stemInfo.Peak}");
        }

        [Fact]
        public async Task Render_SineFallback_ProducesValidWav() {
            using var ws = new CliTempWorkspace();
            string proj = ws.WorkPath("sine_fallback.ustx");
            Assert.Equal(0, (await ws.RunCliAsync("project", "new", "-o", proj)).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("part", "add-voice", proj, "--duration", "960", "-i")).ExitCode);
            Assert.Equal(0, (await ws.RunCliAsync("note", "add", proj, "--pos", "0", "--dur", "480", "--tone", "A4", "--lyric", "a", "-i")).ExitCode);

            string outWav = ws.WorkPath("sine_out.wav");
            var r = await ws.RunCliAsync("render", proj, "-o", outWav, "--no-mixfx", "--start-tick", "0", "--end-tick", "480");
            Assert.Equal(0, r.ExitCode);
            var info = InspectWav(outWav);
            Assert.Equal(44100, info.SampleRate);
            Assert.True(info.Peak > 0.005f);
        }

        [Fact]
        public async Task Analyze_InfoSliceAndF0Methods_WorkOnAudioFile() {
            using var ws = new CliTempWorkspace();
            string sineWav = Path.Combine(ws.TestFilesDir, "sine.wav");

            var rInfo = await ws.RunCliAsync("analyze", "info", sineWav, "--json");
            Assert.Equal(0, rInfo.ExitCode);
            using (var doc = rInfo.ParseJson()) {
                Assert.True(doc.RootElement.GetProperty("durationMs").GetDouble() > 0);
                Assert.True(doc.RootElement.GetProperty("peakAmplitude").GetDouble() > 0);
            }

            var rSliceDry = await ws.RunCliAsync("analyze", "slice", sineWav, "--dry-run", "--json");
            Assert.Equal(0, rSliceDry.ExitCode);
            Assert.Contains("sliceCount", rSliceDry.Stdout);

            string sliceDir = ws.WorkPath("slices");
            Assert.Equal(0, (await ws.RunCliAsync("analyze", "slice", sineWav, "-o", sliceDir)).ExitCode);
            Assert.NotEmpty(Directory.GetFiles(sliceDir, "*.wav"));

            string f0Csv = ws.WorkPath("f0_dio.csv");
            Assert.Equal(0, (await ws.RunCliAsync("analyze", "f0", sineWav, "--method", "dio", "-o", f0Csv)).ExitCode);
            Assert.Contains("time_ms,f0_hz", await File.ReadAllTextAsync(f0Csv, TestContext.Current.CancellationToken));

            var rCrepe = await ws.RunCliAsync("analyze", "f0", sineWav, "--method", "crepe", "--format", "json");
            Assert.Equal(0, rCrepe.ExitCode);
            Assert.Contains("f0Hz", rCrepe.Stdout);

            string frqOut = ws.WorkPath("sine.frq");
            Assert.Equal(0, (await ws.RunCliAsync("analyze", "f0", sineWav, "--method", "dio", "--format", "frq", "-o", frqOut)).ExitCode);
            byte[] header = await File.ReadAllBytesAsync(frqOut, TestContext.Current.CancellationToken);
            Assert.Equal("FREQ0003", Encoding.ASCII.GetString(header, 0, 8));
        }
    }
}
