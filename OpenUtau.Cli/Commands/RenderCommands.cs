using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using OpenUtau.Cli.Cli;
using OpenUtau.Cli.Runtime;
using OpenUtau.Core;
using OpenUtau.Core.Render;
using OpenUtau.Core.SignalChain;
using OpenUtau.Core.Ustx;
using OpenUtau.Core.Util;

namespace OpenUtau.Cli.Commands {
    public static class RenderCommands {
        public static CliCommand BuildCommand() {
            return new CliCommand(
                name: "render",
                summary: "Render a project to mixdown WAV or per-track stem WAV files",
                group: "Project & Rendering",
                arguments: new[] {
                    new CliArgument("file", "Project file (.ustx, .ust, .mid, .vsqx, .svp, .ufdata, .musicxml, .vvproj)")
                },
                options: new[] {
                    new CliOption("output", "Output WAV path (or base path when using --stems)", shortName: 'o', valueName: "path"),
                    new CliOption("stems", "Export one mono WAV per unmuted track instead of a stereo mixdown", isFlag: true),
                    new CliOption("no-mixfx", "Bypass per-track MixFX (EQ/Compressor/Reverb) during mixdown", isFlag: true),
                    new CliOption("track", "Only render matching track (index or name)", valueName: "track", isRepeatable: true),
                    new CliOption("start-tick", "Range start tick (inclusive)", valueName: "tick"),
                    new CliOption("end-tick", "Range end tick (exclusive)", valueName: "tick"),
                    new CliOption("start-bar", "Range start bar (0-based)", valueName: "bar"),
                    new CliOption("end-bar", "Range end bar (0-based, exclusive)", valueName: "bar"),
                    new CliOption("skip-muted", "Skip rendering muted tracks", isFlag: true),
                    new CliOption("include-muted", "Render muted tracks too (at muted gain)", isFlag: true),
                    new CliOption("renderer", "Temporarily override renderer on rendered tracks", valueName: "id"),
                    new CliOption("resampler", "Temporarily override classic resampler", valueName: "name"),
                    new CliOption("wavtool", "Temporarily override classic wavtool", valueName: "name"),
                    new CliOption("singer", "Temporarily override singer on rendered tracks", valueName: "singer"),
                    new CliOption("phonemizer", "Temporarily override phonemizer on rendered tracks", valueName: "phonemizer"),
                    new CliOption("threads", "Override number of render threads", valueName: "n"),
                    new CliOption("onnx-runner", "Override ONNX execution provider (e.g. cpu, cuda, dml)", valueName: "provider"),
                    new CliOption("onnx-gpu", "Override ONNX GPU device index", valueName: "index"),
                    new CliOption("ds-steps", "Override DiffSinger acoustic steps", valueName: "steps"),
                    new CliOption("ds-depth", "Override DiffSinger depth", valueName: "depth"),
                    new CliOption("pref", "Temporarily override any engine preference <Key=Value> for this render", valueName: "key=val", isRepeatable: true),
                    new CliOption("dry-run", "Inspect render plan (tracks, phrases, duration) without writing WAV", isFlag: true),
                },
                examples: new[] {
                    "openutau-cli render song.ustx -o mix.wav",
                    "openutau-cli render song.ustx --stems -o stems/track.wav",
                    "openutau-cli render song.ustx -o part.wav --start-bar 4 --end-bar 12 --no-mixfx",
                    "openutau-cli render song.ustx --dry-run --json"
                },
                handler: async (ctx, ct) => {
                    bool dryRun = ctx.HasFlag("dry-run");
                    string? outOpt = ctx.GetOption("output");
                    if (!dryRun && string.IsNullOrWhiteSpace(outOpt)) {
                        throw new CliUsageException("Option '--output' is required unless '--dry-run' is specified.", "render");
                    }
                    if (ctx.HasFlag("skip-muted") && ctx.HasFlag("include-muted")) {
                        throw new CliUsageException("Cannot specify both '--skip-muted' and '--include-muted'.", "render");
                    }

                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);

                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);

                    // Save preferences we might temporarily override
                    bool origSkipMuted = Preferences.Default.SkipRenderingMutedTracks;
                    int origThreads = Preferences.Default.NumRenderThreads;
                    string origOnnxRunner = Preferences.Default.OnnxRunner;
                    int origOnnxGpu = Preferences.Default.OnnxGpu;
                    int origDsSteps = Preferences.Default.DiffSingerSteps;
                    double origDsDepth = Preferences.Default.DiffSingerDepth;

                    var (prefScope, prefOverrides) = PreferencesHelper.ApplyTemporaryOverrides(ctx.GetOptions("pref"));
                    try {
                        using var _ = prefScope;
                        if (ctx.HasFlag("skip-muted")) Preferences.Default.SkipRenderingMutedTracks = true;
                        if (ctx.HasFlag("include-muted")) Preferences.Default.SkipRenderingMutedTracks = false;
                        if (ctx.GetIntOption("threads") is int threads) Preferences.Default.NumRenderThreads = Math.Max(1, threads);
                        if (ctx.GetOption("onnx-runner") is string runner) Preferences.Default.OnnxRunner = runner;
                        if (ctx.GetIntOption("onnx-gpu") is int gpu) Preferences.Default.OnnxGpu = gpu;
                        if (ctx.GetIntOption("ds-steps") is int steps) Preferences.Default.DiffSingerSteps = Math.Max(1, steps);
                        if (ctx.GetDoubleOption("ds-depth") is double depth) Preferences.Default.DiffSingerDepth = depth;

                        var trackFilterSelectors = ctx.GetOptions("track");
                        HashSet<int>? selectedTrackNos = null;
                        if (trackFilterSelectors.Count > 0) {
                            selectedTrackNos = new HashSet<int>();
                            foreach (var sel in trackFilterSelectors) {
                                selectedTrackNos.Add(CliHost.ResolveTrack(project, sel).TrackNo);
                            }
                        }

                        var singerOverride = ctx.GetOption("singer") is string sQuery ? host.ResolveSinger(sQuery) : null;
                        var phonemizerOverride = ctx.GetOption("phonemizer") is string pQuery ? host.ResolvePhonemizer(pQuery) : null;
                        string? rendererOverride = ctx.GetOption("renderer");
                        string? resamplerOverride = ctx.GetOption("resampler");
                        string? wavtoolOverride = ctx.GetOption("wavtool");

                        await host.Dispatcher!.InvokeAsync(() => {
                            for (int i = 0; i < project.tracks.Count; i++) {
                                var track = project.tracks[i];
                                bool inSelection = selectedTrackNos == null || selectedTrackNos.Contains(track.TrackNo);
                                if (!inSelection) {
                                    track.Muted = true;
                                    continue;
                                }
                                if (singerOverride != null) {
                                    track.Singer = singerOverride;
                                }
                                if (phonemizerOverride != null) {
                                    track.Phonemizer = phonemizerOverride.Create();
                                }
                                if (rendererOverride != null) {
                                    track.RendererSettings.renderer = rendererOverride;
                                }
                                if (resamplerOverride != null) {
                                    track.RendererSettings.resampler = resamplerOverride;
                                }
                                if (wavtoolOverride != null) {
                                    track.RendererSettings.wavtool = wavtoolOverride;
                                }
                            }
                            project.ValidateFull();
                        });

                        await host.WaitPhonemizationAndPhrasesAsync(project, ct);

                        int startTick = ResolveRangeTick(project, ctx.GetIntOption("start-tick"), ctx.GetIntOption("start-bar"), 0);
                        int endTick = ResolveRangeTick(project, ctx.GetIntOption("end-tick"), ctx.GetIntOption("end-bar"), -1);
                        if (endTick != -1 && endTick <= startTick) {
                            throw new CliUsageException($"Range endTick ({endTick}) must be greater than startTick ({startTick}).", "render");
                        }

                        var voiceParts = project.parts.OfType<UVoicePart>()
                            .Where(p => selectedTrackNos == null || selectedTrackNos.Contains(p.trackNo))
                            .Where(p => !Preferences.Default.SkipRenderingMutedTracks || !project.tracks[p.trackNo].Muted)
                            .ToList();

                        var allPhrases = voiceParts.SelectMany(p => p.renderPhrases)
                            .Where(ph => endTick == -1 || (ph.end > startTick && ph.position < endTick))
                            .ToList();

                        if (dryRun) {
                            var plan = new {
                                dryRun = true,
                                startTick,
                                endTick,
                                stems = ctx.HasFlag("stems"),
                                applyMixFx = !ctx.HasFlag("no-mixfx"),
                                prefOverrides = prefOverrides.Count > 0 ? prefOverrides : null,
                                phraseCount = allPhrases.Count,
                                tracks = project.tracks
                                    .Where(t => selectedTrackNos == null || selectedTrackNos.Contains(t.TrackNo))
                                    .Select(t => new {
                                        t.TrackNo,
                                        t.TrackName,
                                        singer = t.Singer?.Name ?? "(sine fallback)",
                                        renderer = t.RendererSettings?.renderer,
                                        t.Muted,
                                        phrases = voiceParts.Where(p => p.trackNo == t.TrackNo).Sum(p => p.renderPhrases.Count),
                                    }),
                            };
                            if (ctx.IsJson) {
                                ctx.Output.WriteJson(plan);
                            } else {
                                ctx.Output.WriteLine($"Dry run: {allPhrases.Count} phrase(s), range [{startTick}, {endTick}]");
                                ctx.Output.WriteTable(
                                    new[] { "#", "Track", "Singer", "Renderer", "Muted", "Phrases" },
                                    project.tracks.Select(t => new[] {
                                        t.TrackNo.ToString(CultureInfo.InvariantCulture),
                                        t.TrackName,
                                        t.Singer?.Name ?? "(none)",
                                        t.RendererSettings?.renderer ?? "-",
                                        t.Muted ? "yes" : "no",
                                        voiceParts.Where(p => p.trackNo == t.TrackNo).Sum(p => p.renderPhrases.Count).ToString(CultureInfo.InvariantCulture),
                                    }).ToList());
                            }
                            return CliExitCodes.Ok;
                        }

                        string outputPath = Path.GetFullPath(outOpt!);
                        bool stems = ctx.HasFlag("stems");
                        bool applyMixFx = !ctx.HasFlag("no-mixfx");
                        int singleTrackNo = (selectedTrackNos != null && selectedTrackNos.Count == 1) ? selectedTrackNos.First() : -1;

                        var sw = Stopwatch.StartNew();
                        var exportedFiles = new List<object>();

                        await Task.Run(() => {
                            double startMs = project.timeAxis.TickPosToMsPos(startTick);
                            double endMs = endTick == -1 ? double.PositiveInfinity : project.timeAxis.TickPosToMsPos(endTick);
                            var engine = new RenderEngine(project, startTick, endTick, singleTrackNo);
                            var planner = new MixPlanner();
                            var renderCts = new CancellationTokenSource();
                            using var reg = ct.Register(() => renderCts.Cancel());

                            if (stems) {
                                var trackMixes = engine.RenderTracks(DocManager.Inst.MainScheduler, ref renderCts, planner);
                                ct.ThrowIfCancellationRequested();
                                for (int i = 0; i < Math.Min(project.tracks.Count, trackMixes.Count); i++) {
                                    var track = project.tracks[i];
                                    if (trackMixes[i] == null || track.Muted) continue;
                                    if (selectedTrackNos != null && !selectedTrackNos.Contains(track.TrackNo)) continue;

                                    string stemPath = PathManager.Inst.GetExportPath(outputPath, track, project);
                                    string? stemDir = Path.GetDirectoryName(stemPath);
                                    if (!string.IsNullOrEmpty(stemDir)) Directory.CreateDirectory(stemDir);

                                    WaveFileWriter.CreateWaveFile16(
                                        stemPath,
                                        new ExportAdapter(trackMixes[i], startMs, endMs).ToMono(1, 0));

                                    exportedFiles.Add(DescribeWav(stemPath, channels: 1, trackNo: track.TrackNo, trackName: track.TrackName));
                                }
                            } else {
                                string? outDir = Path.GetDirectoryName(outputPath);
                                if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

                                var result = engine.RenderMixdown(DocManager.Inst.MainScheduler, ref renderCts, wait: true, applyMixFx: applyMixFx, planner);
                                ct.ThrowIfCancellationRequested();
                                WaveFileWriter.CreateWaveFile16(outputPath, new ExportAdapter(result.Item1, startMs, endMs));
                                exportedFiles.Add(DescribeWav(outputPath, channels: 2, trackNo: null, trackName: null));
                            }
                        }, ct);

                        sw.Stop();
                        if (ctx.IsJson) {
                            ctx.Output.WriteJson(new {
                                stems,
                                applyMixFx,
                                startTick,
                                endTick,
                                phraseCount = allPhrases.Count,
                                elapsedMs = sw.ElapsedMilliseconds,
                                prefOverrides = prefOverrides.Count > 0 ? prefOverrides : null,
                                files = exportedFiles,
                            });
                        } else {
                            if (exportedFiles.Count == 0) {
                                ctx.Output.Warn("No audio files were written (no active phrases or unmuted tracks).");
                            } else {
                                foreach (dynamic item in exportedFiles) {
                                    ctx.Output.Success($"Rendered {item.path} ({item.durationMs:0.##} ms, {item.channels}ch, {item.sampleRate}Hz)");
                                }
                            }
                        }
                        return CliExitCodes.Ok;
                    } finally {
                        Preferences.Default.SkipRenderingMutedTracks = origSkipMuted;
                        Preferences.Default.NumRenderThreads = origThreads;
                        Preferences.Default.OnnxRunner = origOnnxRunner;
                        Preferences.Default.OnnxGpu = origOnnxGpu;
                        Preferences.Default.DiffSingerSteps = origDsSteps;
                        Preferences.Default.DiffSingerDepth = origDsDepth;
                    }
                });
        }

        private static int ResolveRangeTick(UProject project, int? tickOpt, int? barOpt, int defaultValue) {
            if (tickOpt.HasValue && barOpt.HasValue) {
                throw new CliUsageException("Specify either tick or bar bound, not both.");
            }
            if (tickOpt.HasValue) return tickOpt.Value;
            if (barOpt.HasValue) return project.timeAxis.BarBeatToTickPos(barOpt.Value, 0);
            return defaultValue;
        }

        private static object DescribeWav(string path, int channels, int? trackNo, string? trackName) {
            long bytes = new FileInfo(path).Length;
            long dataBytes = Math.Max(0, bytes - 44);
            double durationMs = dataBytes / (double)(44100 * channels * 2) * 1000.0;
            return new {
                path,
                channels,
                sampleRate = 44100,
                bitDepth = 16,
                bytes,
                durationMs = Math.Round(durationMs, 2),
                trackNo,
                trackName,
            };
        }
    }
}
