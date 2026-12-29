using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using NWaves.Signals;
using OpenUtau.Classic;
using OpenUtau.Cli.Cli;
using OpenUtau.Cli.Runtime;
using OpenUtau.Core;
using OpenUtau.Core.Analysis;
using OpenUtau.Core.Analysis.Crepe;
using OpenUtau.Core.Format;
using OpenUtau.Core.Render;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Cli.Commands {
    public static class AnalyzeCommands {
        public static CliCommand BuildCommand() {
            return new CliCommand(
                name: "analyze",
                summary: "Inspect audio, slice silence, estimate F0, separate harmonics, and transcribe audio to MIDI/USTx",
                group: "Analysis & Maintenance",
                subcommands: new[] {
                    BuildInfo(),
                    BuildSlice(),
                    BuildF0(),
                    BuildHnsep(),
                    BuildTranscribe(),
                    BuildPitchToPart(),
                });
        }

        private static CliCommand BuildInfo() {
            return new CliCommand(
                name: "info",
                summary: "Inspect audio file metadata (sample rate, channels, bit depth, duration, peak RMS)",
                arguments: new[] { new CliArgument("audio", "Audio file (.wav, .mp3, .ogg, .flac, .aiff, .m4a)") },
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Minimal);
                    string audioPath = ctx.RequireExistingFile(ctx.GetArg(0), "Audio file");
                    using var ws = Wave.OpenFile(audioPath);
                    var wf = ws.WaveFormat;
                    double durationMs = ws.TotalTime.TotalMilliseconds;
                    var samples = Wave.GetSamples(ws.ToSampleProvider().ToMono(1, 0));
                    float peak = samples.Length > 0 ? samples.Max(Math.Abs) : 0f;
                    double rms = samples.Length > 0 ? Math.Sqrt(samples.Average(s => (double)s * s)) : 0.0;

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            path = audioPath,
                            sampleRate = wf.SampleRate,
                            channels = wf.Channels,
                            bitsPerSample = wf.BitsPerSample,
                            encoding = wf.Encoding.ToString(),
                            durationMs = Math.Round(durationMs, 2),
                            mono44kSamples = samples.Length,
                            peakAmplitude = Math.Round(peak, 6),
                            rms = Math.Round(rms, 6),
                        });
                    } else {
                        ctx.Output.WriteKeyValues(new[] {
                            ("File", audioPath),
                            ("Format", $"{wf.SampleRate} Hz, {wf.Channels} ch, {wf.BitsPerSample}-bit {wf.Encoding}"),
                            ("Duration", $"{durationMs:0.##} ms"),
                            ("Peak", $"{peak:0.####}"),
                            ("RMS", $"{rms:0.####}"),
                        });
                    }
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }

        private static CliCommand BuildSlice() {
            return new CliCommand(
                name: "slice",
                summary: "Split an audio file on silence using OpenUtau's AudioSlicer",
                arguments: new[] { new CliArgument("audio", "Audio file") },
                options: new[] {
                    new CliOption("output-dir", "Directory to write sliced WAV chunks", shortName: 'o', valueName: "dir"),
                    new CliOption("dry-run", "Compute slice boundaries without writing WAV files", isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Minimal);
                    string audioPath = ctx.RequireExistingFile(ctx.GetArg(0), "Audio file");
                    bool dryRun = ctx.HasFlag("dry-run");
                    string? outDir = ctx.GetOption("output-dir");
                    if (!dryRun && string.IsNullOrWhiteSpace(outDir)) {
                        throw new CliUsageException("Specify '--output-dir <dir>' or '--dry-run'.", "analyze slice");
                    }

                    var chunks = await Task.Run(() => {
                        using var ws = Wave.OpenFile(audioPath);
                        var mono = Wave.GetSamples(ws.ToSampleProvider().ToMono(1, 0));
                        return AudioSlicer.Slice(mono);
                    }, ct);

                    var written = new List<object>();
                    if (!dryRun) {
                        string fullOut = Path.GetFullPath(outDir!);
                        Directory.CreateDirectory(fullOut);
                        string stem = Path.GetFileNameWithoutExtension(audioPath);
                        for (int i = 0; i < chunks.Count; i++) {
                            var c = chunks[i];
                            string dest = Path.Combine(fullOut, $"{stem}_{i:D3}.wav");
                            Wave.WriteMono16Wav(dest, c.samples);
                            written.Add(new {
                                index = i,
                                offsetMs = Math.Round(c.offsetMs, 2),
                                durationMs = Math.Round(c.samples.Length * 1000.0 / AudioSlicer.SampleRate, 2),
                                file = dest,
                            });
                        }
                    } else {
                        for (int i = 0; i < chunks.Count; i++) {
                            var c = chunks[i];
                            written.Add(new {
                                index = i,
                                offsetMs = Math.Round(c.offsetMs, 2),
                                durationMs = Math.Round(c.samples.Length * 1000.0 / AudioSlicer.SampleRate, 2),
                            });
                        }
                    }

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { source = audioPath, sliceCount = chunks.Count, slices = written });
                    } else {
                        ctx.Output.Success($"Found {chunks.Count} audio chunk(s).");
                        if (!dryRun) {
                            ctx.Output.WriteLine($"Wrote slices to {Path.GetFullPath(outDir!)}");
                        }
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildF0() {
            return new CliCommand(
                name: "f0",
                summary: "Estimate F0 pitch contour of an audio file (dio, harvest, pyin, crepe, or rmvpe)",
                arguments: new[] { new CliArgument("audio", "Audio file") },
                options: new[] {
                    new CliOption("method", "F0 estimator", valueName: "method", defaultValue: "dio",
                        allowedValues: new[] { "dio", "harvest", "pyin", "crepe", "rmvpe" }),
                    new CliOption("step-ms", "Frame step in ms (for dio/harvest/pyin/crepe)", valueName: "ms", defaultValue: "5.80498866"),
                    new CliOption("output", "Output path (.csv, .json, or .frq)", shortName: 'o', valueName: "path"),
                    new CliOption("format", "Output format", valueName: "fmt", defaultValue: "csv",
                        allowedValues: new[] { "csv", "json", "frq" }),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string audioPath = ctx.RequireExistingFile(ctx.GetArg(0), "Audio file");
                    string method = (ctx.GetOption("method") ?? "dio").ToLowerInvariant();
                    string format = (ctx.GetOption("format") ?? "csv").ToLowerInvariant();
                    string? outPath = ctx.GetOption("output");
                    if (outPath != null && Path.GetExtension(outPath).Equals(".frq", StringComparison.OrdinalIgnoreCase)) {
                        format = "frq";
                    }
                    if (format == "frq" && string.IsNullOrWhiteSpace(outPath)) {
                        throw new CliUsageException("'--format frq' requires '-o <path.frq>'.", "analyze f0");
                    }

                    double stepMs = ctx.GetDoubleOption("step-ms") ?? (Frq.kHopSize * 1000.0 / 44100.0);

                    var (samples44k, f0Values, actualStepMs) = await Task.Run(() => {
                        using var ws = Wave.OpenFile(audioPath);
                        var mono = Wave.GetSamples(ws.ToSampleProvider().ToMono(1, 0));
                        double[] f0;
                        double usedStep = stepMs;

                        if (method == "crepe") {
                            using var crepe = new Crepe();
                            var sig = new DiscreteSignal(44100, mono);
                            f0 = crepe.ComputeF0(sig, stepMs);
                        } else if (method == "rmvpe") {
                            if (!RmvpeTranscriber.IsInstalled()) {
                                throw new CliRuntimeException("RMVPE package ('rmvpe') is not installed. Run 'openutau-cli package install rmvpe'.");
                            }
                            var tmpProj = Core.Format.Ustx.Create();
                            var wp = new UWavePart { FilePath = audioPath };
                            wp.Load(tmpProj);
                            wp.Peaks?.GetAwaiter().GetResult();
                            if (wp.Samples == null) {
                                throw new CliRuntimeException($"Failed to load audio for RMVPE: {audioPath}");
                            }
                            using var rmvpe = new RmvpeTranscriber();
                            var res = rmvpe.Infer(wp);
                            usedStep = (res?.TimeStepSeconds ?? 0.01) * 1000.0;
                            f0 = (res?.MidiPitch ?? Array.Empty<float>())
                                .Select(m => float.IsNaN(m) ? 0.0 : 440.0 * Math.Pow(2.0, (m - 69.0) / 12.0))
                                .ToArray();
                        } else {
                            int m = method switch {
                                "harvest" => 1,
                                "pyin" => 2,
                                _ => 0,
                            };
                            f0 = Worldline.F0(mono, 44100, stepMs, m);
                        }
                        return (mono, f0, usedStep);
                    }, ct);

                    if (format == "frq") {
                        string fullOut = Path.GetFullPath(outPath!);
                        string? dir = Path.GetDirectoryName(fullOut);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        var frq = Frq.Build(samples44k, f0Values);
                        using (var fs = File.Create(fullOut)) {
                            frq.Save(fs);
                        }
                        if (ctx.IsJson) {
                            ctx.Output.WriteJson(new { method, output = fullOut, frames = f0Values.Length, averageF0 = frq.averageF0 });
                        } else {
                            ctx.Output.Success($"Wrote {fullOut} ({f0Values.Length} frames, avg F0={frq.averageF0:0.##} Hz)");
                        }
                        return CliExitCodes.Ok;
                    }

                    if (ctx.IsJson || format == "json") {
                        var payload = new {
                            audio = audioPath,
                            method,
                            stepMs = actualStepMs,
                            frames = f0Values.Select((hz, i) => new {
                                timeMs = Math.Round(i * actualStepMs, 3),
                                f0Hz = Math.Round(hz, 3),
                            }),
                        };
                        if (outPath != null) {
                            await File.WriteAllTextAsync(Path.GetFullPath(outPath),
                                System.Text.Json.JsonSerializer.Serialize(payload, new System.Text.Json.JsonSerializerOptions {
                                    WriteIndented = true,
                                    PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
                                }), ct);
                            ctx.Output.Success($"Wrote F0 JSON -> {Path.GetFullPath(outPath)}");
                        } else {
                            ctx.Output.WriteJson(payload);
                        }
                        return CliExitCodes.Ok;
                    }

                    var sb = new StringBuilder();
                    sb.AppendLine("time_ms,f0_hz");
                    for (int i = 0; i < f0Values.Length; i++) {
                        sb.Append((i * actualStepMs).ToString("0.###", CultureInfo.InvariantCulture));
                        sb.Append(',');
                        sb.AppendLine(f0Values[i].ToString("0.###", CultureInfo.InvariantCulture));
                    }
                    if (outPath != null) {
                        string fullOut = Path.GetFullPath(outPath);
                        string? dir = Path.GetDirectoryName(fullOut);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        await File.WriteAllTextAsync(fullOut, sb.ToString(), ct);
                        ctx.Output.Success($"Wrote F0 CSV -> {fullOut} ({f0Values.Length} frames)");
                    } else {
                        ctx.Output.Out.Write(sb.ToString());
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildHnsep() {
            return new CliCommand(
                name: "hnsep",
                summary: "Separate an audio file into harmonic and noise WAV stems (requires 'hnsep_240512' package)",
                arguments: new[] { new CliArgument("audio", "Input audio file") },
                options: new[] {
                    new CliOption("harmonic-out", "Output WAV path for harmonic component", valueName: "path", isRequired: true),
                    new CliOption("noise-out", "Optional output WAV path for residual noise component", valueName: "path"),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string audioPath = ctx.RequireExistingFile(ctx.GetArg(0), "Audio file");
                    string harmonicOut = Path.GetFullPath(ctx.GetOption("harmonic-out")!);
                    string? noiseOut = ctx.GetOption("noise-out") is string no ? Path.GetFullPath(no) : null;

                    await Task.Run(() => {
                        using var ws = Wave.OpenFile(audioPath);
                        var mono = Wave.GetSamples(ws.ToSampleProvider().ToMono(1, 0));
                        var harmonic = Hnsep.Instance.Harmonic(mono);
                        string? hDir = Path.GetDirectoryName(harmonicOut);
                        if (!string.IsNullOrEmpty(hDir)) Directory.CreateDirectory(hDir);
                        Wave.WriteMono16Wav(harmonicOut, harmonic);

                        if (noiseOut != null) {
                            var noise = new float[mono.Length];
                            for (int i = 0; i < mono.Length; i++) {
                                noise[i] = mono[i] - (i < harmonic.Length ? harmonic[i] : 0f);
                            }
                            string? nDir = Path.GetDirectoryName(noiseOut);
                            if (!string.IsNullOrEmpty(nDir)) Directory.CreateDirectory(nDir);
                            Wave.WriteMono16Wav(noiseOut, noise);
                        }
                    }, ct);

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { audio = audioPath, harmonicOut, noiseOut });
                    } else {
                        ctx.Output.Success($"Wrote harmonic WAV -> {harmonicOut}");
                        if (noiseOut != null) ctx.Output.Success($"Wrote noise WAV -> {noiseOut}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildTranscribe() {
            return new CliCommand(
                name: "transcribe",
                summary: "Transcribe vocal audio to notes (.ustx or .mid) using SOME or GAME",
                arguments: new[] { new CliArgument("audio", "Vocal audio file") },
                options: new[] {
                    new CliOption("output", "Output .ustx or .mid path", shortName: 'o', valueName: "path", isRequired: true),
                    new CliOption("engine", "Transcription engine", valueName: "engine", defaultValue: "some",
                        allowedValues: new[] { "some", "game" }),
                    new CliOption("bpm", "Project BPM for transcribed grid", valueName: "bpm", defaultValue: "120"),
                    new CliOption("lang", "GAME language code (e.g. en, zh)", valueName: "code"),
                    new CliOption("steps", "GAME sampling steps", valueName: "n"),
                    new CliOption("boundary-threshold", "GAME boundary threshold", valueName: "float"),
                    new CliOption("score-threshold", "GAME score threshold", valueName: "float"),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string audioPath = ctx.RequireExistingFile(ctx.GetArg(0), "Audio file");
                    string outPath = Path.GetFullPath(ctx.GetOption("output")!);
                    string engine = (ctx.GetOption("engine") ?? "some").ToLowerInvariant();
                    double bpm = Math.Clamp(ctx.GetDoubleOption("bpm") ?? 120.0, 10, 1000);

                    var project = Core.Format.Ustx.Create();
                    project.tempos[0].bpm = bpm;
                    project.timeAxis.BuildSegments(project);
                    var wp = new UWavePart { FilePath = audioPath, trackNo = 0, position = 0 };
                    wp.Load(project);
                    if (wp.Peaks != null) await wp.Peaks;
                    if (wp.Samples == null) throw new CliRuntimeException($"Failed to read audio: {audioPath}");

                    UVoicePart? transcribed = await Task.Run(() => {
                        if (engine == "game") {
                            if (!Game.IsInstalled()) {
                                throw new CliRuntimeException("GAME package is not installed. Run 'openutau-cli package install game'.");
                            }
                            using var game = new Game();
                            var opts = new GameOptions {
                                LanguageCode = ctx.GetOption("lang"),
                                SamplingSteps = ctx.GetIntOption("steps") ?? 8,
                                BoundaryThreshold = (float)(ctx.GetDoubleOption("boundary-threshold") ?? 0.2),
                                ScoreThreshold = (float)(ctx.GetDoubleOption("score-threshold") ?? 0.2),
                            };
                            return game.Transcribe(project, wp, opts, null, () => !ct.IsCancellationRequested,
                                (cur, total) => ctx.Output.Progress(total > 0 ? (double)cur / total : 0, $"GAME {cur}/{total}"));
                        }

                        if (!Some.IsInstalled()) {
                            throw new CliRuntimeException("SOME package is not installed. Run 'openutau-cli package install some'.");
                        }
                        using var some = new Some();
                        return some.Transcribe(project, wp, new SomeOptions(), null, () => !ct.IsCancellationRequested,
                            (cur, total) => ctx.Output.Progress(total > 0 ? (double)cur / total : 0, $"SOME {cur}/{total}"));
                    }, ct);

                    if (transcribed == null) {
                        throw new CliRuntimeException("Transcription produced no notes or was cancelled.");
                    }

                    project.parts.Add(transcribed);
                    project.ValidateFull();

                    string? dir = Path.GetDirectoryName(outPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    if (Path.GetExtension(outPath).Equals(".mid", StringComparison.OrdinalIgnoreCase) ||
                        Path.GetExtension(outPath).Equals(".midi", StringComparison.OrdinalIgnoreCase)) {
                        MidiWriter.Save(outPath, project);
                    } else {
                        ProjectIo.SaveUstx(outPath, project);
                    }

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { engine, output = outPath, noteCount = transcribed.notes.Count });
                    } else {
                        ctx.Output.Success($"Transcribed {transcribed.notes.Count} note(s) via {engine.ToUpperInvariant()} -> {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildPitchToPart() {
            return new CliCommand(
                name: "pitch-to-part",
                summary: "Extract RMVPE pitch from a wave part in a project and apply it as PITD curve to a voice part",
                arguments: new[] { new CliArgument("file", "Project file") },
                options: new[] {
                    new CliOption("wave-part", "Source wave part selector", valueName: "part", isRequired: true),
                    new CliOption("voice-part", "Target voice part selector", valueName: "part", isRequired: true),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    if (!RmvpeTranscriber.IsInstalled()) {
                        throw new CliRuntimeException("RMVPE package ('rmvpe') is not installed.");
                    }
                    string input = ctx.GetArg(0);
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: true, ct);

                    var wp = CliHost.ResolvePart(project, ctx.GetOption("wave-part")!) as UWavePart
                        ?? throw new CliUsageException("'--wave-part' must reference a wave part.");
                    var vp = CliHost.ResolveVoicePart(project, ctx.GetOption("voice-part")!);
                    if (wp.Peaks != null) await wp.Peaks;

                    var result = await Task.Run(() => {
                        using var rmvpe = new RmvpeTranscriber();
                        return rmvpe.Infer(wp);
                    }, ct) ?? throw new CliRuntimeException("RMVPE produced no output.");

                    await host.Dispatcher!.InvokeAsync(() => {
                        double offsetMs = project.timeAxis.TickPosToMsPos(wp.position) - project.timeAxis.TickPosToMsPos(vp.position);
                        DocManager.Inst.StartUndoGroup("cli.analyze.pitch-to-part");
                        try {
                            result.ApplyToPart(project, vp, offsetMs);
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath, project);
                    });

                    ctx.Output.Success($"Applied RMVPE pitch contour to '{vp.DisplayName}' -> {outPath}");
                    return CliExitCodes.Ok;
                });
        }
    }
}
