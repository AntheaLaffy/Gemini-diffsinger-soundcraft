using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Api;
using OpenUtau.Classic;
using OpenUtau.Cli.Cli;
using OpenUtau.Core;
using OpenUtau.Core.Format;
using OpenUtau.Core.Ustx;
using OpenUtau.Core.Util;
using Serilog;
using Serilog.Events;

namespace OpenUtau.Cli.Runtime {
    public enum InitTier {
        Minimal,
        Tools,
        Core
    }

    public sealed class CliHost : ICmdSubscriber, IDisposable {
        private static readonly object InitLock = new object();
        private static bool coreInitialized;
        private static SingleThreadDispatcher? sharedDispatcher;
        private static bool toolsInitialized;

        private readonly CliContext ctx;
        private readonly InitTier tier;
        private readonly ConcurrentQueue<string> capturedErrors = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<string> capturedWarnings = new ConcurrentQueue<string>();
        private TaskCompletionSource<bool>? phonemizedSignal;

        public SingleThreadDispatcher? Dispatcher => sharedDispatcher;
        public IReadOnlyCollection<string> CapturedErrors => capturedErrors.ToArray();
        public IReadOnlyCollection<string> CapturedWarnings => capturedWarnings.ToArray();

        private CliHost(CliContext ctx, InitTier tier) {
            this.ctx = ctx;
            this.tier = tier;
        }

        public static CliHost Create(CliContext ctx, InitTier tier = InitTier.Core) {
            var host = new CliHost(ctx, tier);
            host.Initialize();
            return host;
        }

        private void Initialize() {
            lock (InitLock) {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
                CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
                Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
                Thread.CurrentThread.CurrentUICulture = CultureInfo.InvariantCulture;

                if (!string.IsNullOrWhiteSpace(ctx.DataDir)) {
                    PathManager.DataPathOverride = Path.GetFullPath(ctx.DataDir);
                }
                if (!string.IsNullOrWhiteSpace(ctx.CacheDir)) {
                    PathManager.CachePathOverride = Path.GetFullPath(ctx.CacheDir);
                }

                ConfigureLogger();

                Directory.CreateDirectory(PathManager.Inst.DataPath);
                Directory.CreateDirectory(PathManager.Inst.CachePath);

                foreach (var dir in ctx.SingerDirs) {
                    string full = Path.GetFullPath(dir);
                    if (!Directory.Exists(full)) {
                        throw new CliRuntimeException($"Singer directory does not exist: {full}");
                    }
                    // If user pointed directly at a voicebank folder, add its parent or warn?
                    // Standard behavior scans subdirectories; if it directly has character.txt/yaml,
                    // add its parent so VoicebankLoader discovers it seamlessly.
                    string searchDir = (File.Exists(Path.Combine(full, "character.txt")) ||
                                        File.Exists(Path.Combine(full, "character.yaml")))
                        ? (Path.GetDirectoryName(full) ?? full)
                        : full;
                    if (!PathManager.ExtraSingerPaths.Contains(searchDir, StringComparer.Ordinal)) {
                        PathManager.ExtraSingerPaths.Add(searchDir);
                    }
                }

                if (tier == InitTier.Minimal) {
                    return;
                }

                if (!toolsInitialized) {
                    ToolsManager.Inst.Initialize();
                    toolsInitialized = true;
                }

                if (tier == InitTier.Tools) {
                    return;
                }

                if (!coreInitialized) {
                    sharedDispatcher = new SingleThreadDispatcher();
                    DocManager.Inst.PostOnUIThread = action => sharedDispatcher.Post(action);
                    DocManager.Inst.Initialize(sharedDispatcher.Thread, sharedDispatcher.Scheduler);
                    Preferences.Default.PreRender = false;
                    SingerManager.Inst.Initialize();
                    _ = PlaybackManager.Inst;
                    coreInitialized = true;
                } else if (ctx.SingerDirs.Count > 0) {
                    SingerManager.Inst.SearchAllSingers();
                }

                Preferences.Default.PreRender = false;
                DocManager.Inst.AddSubscriber(this);
            }
        }

        private void ConfigureLogger() {
            var level = ctx.IsVerbose && !ctx.IsQuiet
                ? LogEventLevel.Information
                : LogEventLevel.Fatal + 1;

            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Is(level)
                .WriteTo.Console(
                    standardErrorFromLevel: LogEventLevel.Verbose,
                    outputTemplate: "[{Level:u3}] {Message:lj}{NewLine}{Exception}",
                    formatProvider: CultureInfo.InvariantCulture)
                .CreateLogger();
        }

        public async Task<UProject> LoadProjectAsync(string[] files, bool waitPhonemize, CancellationToken ct) {
            if (files.Length == 0) {
                throw new CliUsageException("At least one project file is required.");
            }
            var fullFiles = files.Select(f => ctx.RequireExistingFile(f, "Project file")).ToArray();
            var dispatcher = sharedDispatcher ?? throw new InvalidOperationException("Core host is not initialized.");

            UProject project = await dispatcher.InvokeAsync(() => {
                UProject? proj = Formats.ReadProject(fullFiles);
                if (proj == null) {
                    throw new CliRuntimeException($"Unsupported or unreadable project format: {fullFiles[0]}");
                }
                ApplyEffectiveMuteState(proj);
                DocManager.Inst.ExecuteCmd(new LoadProjectNotification(proj));
                return proj;
            });

            if (waitPhonemize) {
                await WaitPhonemizationAndPhrasesAsync(project, ct);
            }
            return project;
        }

        public async Task InstallProjectAsync(UProject project, bool waitPhonemize, CancellationToken ct) {
            var dispatcher = sharedDispatcher ?? throw new InvalidOperationException("Core host is not initialized.");
            await dispatcher.InvokeAsync(() => {
                ApplyEffectiveMuteState(project);
                DocManager.Inst.ExecuteCmd(new LoadProjectNotification(project));
            });
            if (waitPhonemize) {
                await WaitPhonemizationAndPhrasesAsync(project, ct);
            }
        }

        public static void ApplyEffectiveMuteState(UProject project) {
            bool anySolo = project.SoloTrackExist;
            foreach (var track in project.tracks) {
                track.Muted = anySolo ? !track.Solo : track.Mute;
            }
        }

        public async Task WaitPhonemizationAndPhrasesAsync(UProject project, CancellationToken ct) {
            var dispatcher = sharedDispatcher ?? throw new InvalidOperationException("Core host is not initialized.");
            var deadline = DateTime.UtcNow.AddSeconds(60);

            while (true) {
                ct.ThrowIfCancellationRequested();
                await dispatcher.DrainAsync();
                bool allPhonemesReady = await dispatcher.InvokeAsync(() =>
                    project.parts.OfType<UVoicePart>().All(p => p.notes.Count == 0 || p.PhonemesUpToDate));
                if (allPhonemesReady) {
                    break;
                }
                if (DateTime.UtcNow > deadline) {
                    throw new CliRuntimeException("Timed out waiting for phonemization to complete.");
                }
                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Volatile.Write(ref phonemizedSignal, tcs);
                await Task.WhenAny(tcs.Task, Task.Delay(50, ct));
            }

            var voiceParts = await dispatcher.InvokeAsync(() => project.parts.OfType<UVoicePart>().ToArray());
            var wavePeaks = await dispatcher.InvokeAsync(() => project.parts.OfType<UWavePart>().Select(wp => wp.Peaks).Where(t => t != null).ToArray());
            if (wavePeaks.Length > 0) {
                await Task.WhenAll(wavePeaks);
            }
            await Task.Run(() => {
                foreach (var part in voiceParts) {
                    ct.ThrowIfCancellationRequested();
                    if (part.notes.Count > 0) {
                        part.WaitPhraseSource(TimeSpan.FromSeconds(30));
                    }
                }
            }, ct);
            await dispatcher.DrainAsync();
        }

        public USinger ResolveSinger(string query) {
            var singers = SingerManager.Inst.Singers.Values.ToList();
            var exactId = singers.FirstOrDefault(s => string.Equals(s.Id, query, StringComparison.OrdinalIgnoreCase));
            if (exactId != null) return exactId;

            var exactName = singers.FirstOrDefault(s => string.Equals(s.Name, query, StringComparison.OrdinalIgnoreCase));
            if (exactName != null) return exactName;

            var partial = singers.Where(s =>
                s.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

            if (partial.Count == 1) return partial[0];
            if (partial.Count > 1) {
                throw new CliRuntimeException($"Ambiguous singer '{query}'. Matches: {string.Join(", ", partial.Select(s => s.Id))}");
            }
            throw new CliRuntimeException($"Singer '{query}' not found. Run 'openutau-cli singer list' to see installed singers.");
        }

        public PhonemizerFactory ResolvePhonemizer(string query) {
            var all = PhonemizerFactory.GetAll();
            var byId = PhonemizerFactory.Get(query);
            if (byId != null) return byId;

            var byTag = all.FirstOrDefault(f => string.Equals(f.tag, query, StringComparison.OrdinalIgnoreCase));
            if (byTag != null) return byTag;

            var byName = all.FirstOrDefault(f => string.Equals(f.name, query, StringComparison.OrdinalIgnoreCase));
            if (byName != null) return byName;

            var byTypeName = all.FirstOrDefault(f => f.type != null && string.Equals(f.type.Name, query, StringComparison.OrdinalIgnoreCase));
            if (byTypeName != null) return byTypeName;

            var partial = all.Where(f =>
                (f.tag?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (f.name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();

            if (partial.Count == 1) return partial[0];
            if (partial.Count > 1) {
                throw new CliRuntimeException($"Ambiguous phonemizer '{query}'. Matches: {string.Join(", ", partial.Select(f => f.tag))}");
            }
            throw new CliRuntimeException($"Phonemizer '{query}' not found. Run 'openutau-cli phonemizer list' to see available phonemizers.");
        }

        public static UTrack ResolveTrack(UProject project, string selector) {
            if (int.TryParse(selector, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)) {
                if (index < 0 || index >= project.tracks.Count) {
                    throw new CliRuntimeException($"Track index {index} out of range (0..{Math.Max(0, project.tracks.Count - 1)}).");
                }
                return project.tracks[index];
            }
            var matches = project.tracks
                .Where(t => string.Equals(t.TrackName, selector, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count == 1) return matches[0];
            if (matches.Count > 1) {
                throw new CliRuntimeException($"Multiple tracks named '{selector}'. Specify 0-based track index instead.");
            }
            throw new CliRuntimeException($"Track '{selector}' not found.");
        }

        public static UPart ResolvePart(UProject project, string selector) {
            if (int.TryParse(selector, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)) {
                if (index < 0 || index >= project.parts.Count) {
                    throw new CliRuntimeException($"Part index {index} out of range (0..{Math.Max(0, project.parts.Count - 1)}).");
                }
                return project.parts[index];
            }

            // Support "<trackNo>:<partIndexOrName>"
            int colon = selector.IndexOf(':');
            if (colon > 0) {
                string trackSel = selector[..colon];
                string partSel = selector[(colon + 1)..];
                var track = ResolveTrack(project, trackSel);
                var trackParts = project.parts.Where(p => p.trackNo == track.TrackNo).ToList();
                if (int.TryParse(partSel, NumberStyles.Integer, CultureInfo.InvariantCulture, out int subIdx)) {
                    if (subIdx < 0 || subIdx >= trackParts.Count) {
                        throw new CliRuntimeException($"Part index {subIdx} out of range for track {track.TrackNo}.");
                    }
                    return trackParts[subIdx];
                }
                var subMatches = trackParts
                    .Where(p => string.Equals(p.name, partSel, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(p.DisplayName, partSel, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (subMatches.Count == 1) return subMatches[0];
                if (subMatches.Count > 1) {
                    throw new CliRuntimeException($"Multiple parts named '{partSel}' on track {track.TrackNo}.");
                }
            }

            var matches = project.parts
                .Where(p => string.Equals(p.name, selector, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(p.DisplayName, selector, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count == 1) return matches[0];
            if (matches.Count > 1) {
                throw new CliRuntimeException($"Multiple parts named '{selector}'. Specify 0-based part index or '<track>:<part>' instead.");
            }
            throw new CliRuntimeException($"Part '{selector}' not found.");
        }

        public static UVoicePart ResolveVoicePart(UProject project, string? selector) {
            if (string.IsNullOrWhiteSpace(selector)) {
                var voiceParts = project.parts.OfType<UVoicePart>().ToList();
                if (voiceParts.Count == 1) return voiceParts[0];
                if (voiceParts.Count == 0) throw new CliRuntimeException("Project contains no voice parts.");
                throw new CliUsageException("Project has multiple voice parts; specify '--part <index|name>'.");
            }
            var part = ResolvePart(project, selector);
            if (part is not UVoicePart vp) {
                throw new CliRuntimeException($"Part '{selector}' is not a voice part.");
            }
            return vp;
        }

        private static readonly Regex NoteNameRegex = new Regex(@"^([A-Ga-g])([#b♯♭]?)(-?\d+)$", RegexOptions.Compiled);

        public static int ParseTone(string input) {
            if (int.TryParse(input.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int midi)) {
                if (midi < 0 || midi > 127) {
                    throw new CliUsageException($"MIDI tone {midi} out of range (0..127).");
                }
                return midi;
            }
            var m = NoteNameRegex.Match(input.Trim());
            if (!m.Success) {
                throw new CliUsageException($"Invalid tone '{input}'. Use MIDI number (0..127) or note name (e.g. C4, F#3, Bb5).");
            }
            int semitone = char.ToUpperInvariant(m.Groups[1].Value[0]) switch {
                'C' => 0,
                'D' => 2,
                'E' => 4,
                'F' => 5,
                'G' => 7,
                'A' => 9,
                'B' => 11,
                _ => throw new CliUsageException($"Invalid note letter in '{input}'.")
            };
            semitone += m.Groups[2].Value switch {
                "#" or "♯" => 1,
                "b" or "♭" => -1,
                _ => 0
            };
            int octave = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            int noteNum = (octave + 1) * 12 + semitone;
            if (noteNum < 0 || noteNum > 127) {
                throw new CliUsageException($"Note '{input}' resolves to MIDI {noteNum}, which is out of range (0..127).");
            }
            return noteNum;
        }

        public void OnNext(UCommand cmd, bool isUndo) {
            switch (cmd) {
                case ErrorMessageNotification err:
                    string msg = err.e != null ? $"{err.message}: {err.e.Message}" : (err.message ?? "Unknown error");
                    capturedErrors.Enqueue(msg);
                    ctx.Output.Error(msg);
                    break;
                case WarningNotification warn: {
                    string argsStr = warn.Args != null && warn.Args.Length > 0
                        ? $" ({string.Join(", ", warn.Args)})"
                        : string.Empty;
                    string warnMsg = !string.IsNullOrWhiteSpace(warn.DetailKey)
                        ? $"{warn.TitleKey}: {warn.DetailKey}{argsStr}"
                        : $"{warn.TitleKey}{argsStr}";
                    capturedWarnings.Enqueue(warnMsg);
                    ctx.Output.Warn(warnMsg);
                    break;
                }
                case PhonemizedNotification:
                    Volatile.Read(ref phonemizedSignal)?.TrySetResult(true);
                    break;
                case ProgressBarNotification prog:
                    if (prog.Progress > 0 || !string.IsNullOrWhiteSpace(prog.Info)) {
                        ctx.Output.Debug($"[{prog.Progress:0.#}%] {prog.Info}");
                    }
                    break;
            }
        }

        public void Dispose() {
            if (tier == InitTier.Core) {
                DocManager.Inst.RemoveSubscriber(this);
            }
        }
    }
}
