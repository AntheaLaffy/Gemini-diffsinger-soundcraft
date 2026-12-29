using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Cli.Cli;
using OpenUtau.Cli.Runtime;
using OpenUtau.Core;
using OpenUtau.Core.Format;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Cli.Commands {
    public static class ProjectCommands {
        private static readonly string[] KeyNames = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

        public static CliCommand BuildCommand() {
            return new CliCommand(
                name: "project",
                summary: "Create, inspect, validate, and edit project metadata and timing",
                group: "Project & Rendering",
                subcommands: new[] {
                    BuildNew(),
                    BuildInfo(),
                    BuildValidate(),
                    BuildTempo(),
                    BuildTimesig(),
                    BuildKey(),
                    BuildImportTracks(),
                    BuildExpressions(),
                    BuildSaveTemplate(),
                });
        }

        private static CliCommand BuildNew() {
            return new CliCommand(
                name: "new",
                summary: "Create a new empty .ustx project (or from a template)",
                options: new[] {
                    new CliOption("output", "Output .ustx file path", shortName: 'o', valueName: "path", isRequired: true),
                    new CliOption("name", "Project name", valueName: "name"),
                    new CliOption("bpm", "Initial BPM (10..1000)", valueName: "bpm"),
                    new CliOption("timesig", "Initial time signature (e.g. 4/4, 3/4, 6/8)", valueName: "num/den"),
                    new CliOption("key", "Musical key (0..11 or C, C#, D..B)", valueName: "key"),
                    new CliOption("template", "Initialize from an existing template .ustx", valueName: "path"),
                },
                examples: new[] {
                    "openutau-cli project new -o song.ustx --name \"My Song\" --bpm 135 --timesig 3/4",
                    "openutau-cli project new -o song.ustx --template template.ustx"
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string outPath = Path.GetFullPath(ctx.GetOption("output")!);
                    string? templatePath = ctx.GetOption("template");

                    var project = await host.Dispatcher!.InvokeAsync(() => {
                        UProject p;
                        if (!string.IsNullOrWhiteSpace(templatePath)) {
                            string fullTpl = ctx.RequireExistingFile(templatePath, "Template file");
                            p = Formats.ReadProject(new[] { fullTpl })
                                ?? throw new CliRuntimeException($"Could not read template: {fullTpl}");
                            p.RegenerateIds();
                            p.Saved = false;
                            p.FilePath = string.Empty;
                        } else {
                            p = Ustx.Create();
                        }

                        if (ctx.GetOption("name") is string name) {
                            p.name = name;
                        }
                        if (ctx.GetDoubleOption("bpm") is double bpm) {
                            p.tempos[0].bpm = Math.Clamp(bpm, 10, 1000);
                        }
                        if (ctx.GetOption("timesig") is string ts) {
                            var (num, den) = ParseTimeSig(ts);
                            p.timeSignatures[0].beatPerBar = num;
                            p.timeSignatures[0].beatUnit = den;
                        }
                        if (ctx.GetOption("key") is string keyStr) {
                            p.key = ParseKey(keyStr);
                        }

                        p.ValidateFull();
                        ProjectIo.SaveUstx(outPath, p);
                        return p;
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(BuildProjectSummary(project, outPath));
                    } else {
                        ctx.Output.Success($"Created project: {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildInfo() {
            return new CliCommand(
                name: "info",
                summary: "Display detailed project metadata, timing, tracks, and parts",
                arguments: new[] {
                    new CliArgument("file", "Project file (.ustx, .ust, .mid, .vsqx, .svp, .ufdata, .musicxml, .vvproj)")
                },
                options: new[] {
                    new CliOption("phonemize", "Run phonemization before reporting stats", isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    bool phonemize = ctx.HasFlag("phonemize");
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: phonemize, ct);

                    var summary = BuildProjectSummary(project, Path.GetFullPath(input));
                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(summary);
                    } else {
                        ctx.Output.WriteKeyValues(new[] {
                            ("Name", project.name),
                            ("Format Version", project.ustxVersion.ToString()),
                            ("Resolution", project.resolution.ToString(CultureInfo.InvariantCulture)),
                            ("Key", $"{KeyNames[Math.Clamp(project.key, 0, 11)]} ({project.key})"),
                            ("BPM", string.Join(", ", project.tempos.Select(t => $"{t.bpm:0.##}@{t.position}"))),
                            ("Time Signatures", string.Join(", ", project.timeSignatures.Select(t => $"{t.beatPerBar}/{t.beatUnit}@bar{t.barPosition}"))),
                            ("End Tick", project.EndTick.ToString(CultureInfo.InvariantCulture)),
                            ("Duration (ms)", project.timeAxis.TickPosToMsPos(project.EndTick).ToString("0.##", CultureInfo.InvariantCulture)),
                            ("Tracks", project.tracks.Count.ToString(CultureInfo.InvariantCulture)),
                            ("Parts", project.parts.Count.ToString(CultureInfo.InvariantCulture)),
                            ("Notes", project.parts.OfType<UVoicePart>().Sum(p => p.notes.Count).ToString(CultureInfo.InvariantCulture)),
                        });

                        if (project.tracks.Count > 0) {
                            ctx.Output.WriteLine();
                            ctx.Output.WriteTable(
                                new[] { "#", "Name", "Singer", "Phonemizer", "Renderer", "Mute/Solo", "Parts" },
                                project.tracks.Select(t => new[] {
                                    t.TrackNo.ToString(CultureInfo.InvariantCulture),
                                    t.TrackName,
                                    t.Singer?.Name ?? "(none)",
                                    t.Phonemizer?.Tag ?? "-",
                                    t.RendererSettings?.renderer ?? "-",
                                    t.Solo ? "SOLO" : (t.Muted ? "MUTE" : "-"),
                                    project.parts.Count(p => p.trackNo == t.TrackNo).ToString(CultureInfo.InvariantCulture),
                                }).ToList());
                        }
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildValidate() {
            return new CliCommand(
                name: "validate",
                summary: "Validate a project, phonemize parts, and report errors or missing assets",
                arguments: new[] {
                    new CliArgument("file", "Project file")
                },
                options: new[] {
                    new CliOption("strict", "Exit with code 1 if any missing singer, note error, phoneme error, or missing wave file is found", isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    bool strict = ctx.HasFlag("strict");
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: true, ct);

                    var issues = await host.Dispatcher!.InvokeAsync(() => {
                        var list = new List<object>();
                        foreach (var track in project.tracks) {
                            if (track.Singer == null || !track.Singer.Found) {
                                list.Add(new {
                                    severity = "warning",
                                    scope = "track",
                                    trackNo = track.TrackNo,
                                    message = $"Singer missing or not found: '{track.singer}'",
                                });
                            }
                        }
                        foreach (var part in project.parts) {
                            if (part is UVoicePart vp) {
                                foreach (var note in vp.notes) {
                                    if (note.Error || note.OverlapError) {
                                        list.Add(new {
                                            severity = "error",
                                            scope = "note",
                                            part = vp.DisplayName,
                                            position = note.position,
                                            lyric = note.lyric,
                                            message = note.OverlapError ? "Note overlaps with adjacent note" : "Invalid note",
                                        });
                                    }
                                }
                                foreach (var ph in vp.phonemes) {
                                    if (ph.Error) {
                                        list.Add(new {
                                            severity = "error",
                                            scope = "phoneme",
                                            part = vp.DisplayName,
                                            position = ph.position,
                                            phoneme = ph.phoneme,
                                            message = ph.ErrorException?.Message ?? $"Phoneme/oto error for '{ph.phoneme}'",
                                        });
                                    }
                                }
                            } else if (part is UWavePart wp && (string.IsNullOrEmpty(wp.FilePath) || !File.Exists(wp.FilePath))) {
                                list.Add(new {
                                    severity = "error",
                                    scope = "wavepart",
                                    part = wp.DisplayName,
                                    message = $"Missing audio file: {wp.FilePath}",
                                });
                            }
                        }
                        return list;
                    });

                    int totalIssues = issues.Count + host.CapturedErrors.Count + host.CapturedWarnings.Count;
                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            valid = totalIssues == 0,
                            issueCount = totalIssues,
                            issues,
                            errors = host.CapturedErrors,
                            warnings = host.CapturedWarnings,
                        });
                    } else if (totalIssues == 0) {
                        ctx.Output.Success("Project validated with 0 issues.");
                    } else {
                        ctx.Output.Warn($"Found {totalIssues} validation issue(s).");
                        foreach (dynamic issue in issues) {
                            ctx.Output.WriteLine($"  [{issue.severity}] {issue.scope}: {issue.message}");
                        }
                    }

                    return (strict && totalIssues > 0) ? CliExitCodes.RuntimeError : CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildTempo() {
            return new CliCommand(
                name: "tempo",
                summary: "Inspect or modify project tempo / BPM changes",
                arguments: new[] {
                    new CliArgument("file", "Project file")
                },
                options: new[] {
                    new CliOption("list", "List tempo changes", isFlag: true),
                    new CliOption("bpm", "Set initial BPM at tick 0", valueName: "bpm"),
                    new CliOption("remap", "When changing initial BPM, remap parts/notes to preserve ms positions", isFlag: true),
                    new CliOption("add", "Add tempo change <tick:bpm>", valueName: "tick:bpm", isRepeatable: true),
                    new CliOption("remove", "Remove tempo change at <tick>", valueName: "tick", isRepeatable: true),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    bool mutate = ctx.HasOption("bpm") || ctx.HasOption("add") || ctx.HasOption("remove");
                    string? targetPath = mutate ? ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place")) : null;

                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);
                    if (!mutate || ctx.HasFlag("list")) {
                        if (ctx.IsJson) {
                            ctx.Output.WriteJson(project.tempos.Select(t => new { t.position, t.bpm }));
                        } else {
                            ctx.Output.WriteTable(
                                new[] { "Tick", "BPM" },
                                project.tempos.Select(t => new[] {
                                    t.position.ToString(CultureInfo.InvariantCulture),
                                    t.bpm.ToString("0.###", CultureInfo.InvariantCulture),
                                }).ToList());
                        }
                        if (!mutate) return CliExitCodes.Ok;
                    }

                    await host.Dispatcher!.InvokeAsync(() => {
                        DocManager.Inst.StartUndoGroup("cli.tempo");
                        try {
                            if (ctx.GetDoubleOption("bpm") is double newBpm) {
                                double clamped = Math.Clamp(newBpm, 10, 1000);
                                if (ctx.HasFlag("remap")) {
                                    TimeAxis oldAxis = project.timeAxis.Clone();
                                    var tempProj = new UProject {
                                        tempos = project.tempos.Select(t => new UTempo(t.position, t.bpm)).ToList(),
                                        timeSignatures = project.timeSignatures.Select(s => new UTimeSignature(s.barPosition, s.beatPerBar, s.beatUnit)).ToList(),
                                    };
                                    tempProj.tempos[0].bpm = clamped;
                                    var newAxis = new TimeAxis();
                                    newAxis.BuildSegments(tempProj);
                                    RemapTimeAxis(project, oldAxis, newAxis);
                                }
                                DocManager.Inst.ExecuteCmd(new BpmCommand(project, clamped));
                            }

                            foreach (var spec in ctx.GetOptions("add")) {
                                int colon = spec.IndexOf(':');
                                if (colon <= 0 ||
                                    !int.TryParse(spec[..colon], NumberStyles.Integer, CultureInfo.InvariantCulture, out int tick) ||
                                    !double.TryParse(spec[(colon + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out double bpm)) {
                                    throw new CliUsageException($"Invalid tempo spec '{spec}'. Expected <tick:bpm>.");
                                }
                                if (tick <= 0) {
                                    throw new CliUsageException("Tempo change tick must be > 0 (use --bpm for tick 0).");
                                }
                                if (project.tempos.Any(t => t.position == tick)) {
                                    DocManager.Inst.ExecuteCmd(new DelTempoChangeCommand(project, tick));
                                }
                                DocManager.Inst.ExecuteCmd(new AddTempoChangeCommand(project, tick, Math.Clamp(bpm, 10, 1000)));
                            }

                            foreach (var tickStr in ctx.GetOptions("remove")) {
                                if (!int.TryParse(tickStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int tick)) {
                                    throw new CliUsageException($"Invalid tick '{tickStr}'.");
                                }
                                if (tick <= 0) {
                                    throw new CliUsageException("Cannot remove base tempo at tick 0.");
                                }
                                if (!project.tempos.Any(t => t.position == tick)) {
                                    throw new CliRuntimeException($"No tempo change exists at tick {tick}.");
                                }
                                DocManager.Inst.ExecuteCmd(new DelTempoChangeCommand(project, tick));
                            }
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(targetPath!, project);
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            saved = targetPath,
                            tempos = project.tempos.Select(t => new { t.position, t.bpm }),
                        });
                    } else {
                        ctx.Output.Success($"Updated tempo(s) and saved to {targetPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildTimesig() {
            return new CliCommand(
                name: "timesig",
                summary: "Inspect or modify project time signatures",
                arguments: new[] {
                    new CliArgument("file", "Project file")
                },
                options: new[] {
                    new CliOption("list", "List time signatures", isFlag: true),
                    new CliOption("set", "Set base time signature at bar 0 <num/den>", valueName: "num/den"),
                    new CliOption("add", "Add time signature change <bar:num/den>", valueName: "bar:num/den", isRepeatable: true),
                    new CliOption("remove", "Remove time signature change at <bar>", valueName: "bar", isRepeatable: true),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    bool mutate = ctx.HasOption("set") || ctx.HasOption("add") || ctx.HasOption("remove");
                    string? targetPath = mutate ? ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place")) : null;

                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);
                    if (!mutate || ctx.HasFlag("list")) {
                        if (ctx.IsJson) {
                            ctx.Output.WriteJson(project.timeSignatures.Select(t => new { t.barPosition, t.beatPerBar, t.beatUnit }));
                        } else {
                            ctx.Output.WriteTable(
                                new[] { "Bar", "Signature" },
                                project.timeSignatures.Select(t => new[] {
                                    t.barPosition.ToString(CultureInfo.InvariantCulture),
                                    $"{t.beatPerBar}/{t.beatUnit}",
                                }).ToList());
                        }
                        if (!mutate) return CliExitCodes.Ok;
                    }

                    await host.Dispatcher!.InvokeAsync(() => {
                        DocManager.Inst.StartUndoGroup("cli.timesig");
                        try {
                            if (ctx.GetOption("set") is string baseTs) {
                                var (num, den) = ParseTimeSig(baseTs);
                                DocManager.Inst.ExecuteCmd(new TimeSignatureCommand(project, num, den));
                            }
                            foreach (var spec in ctx.GetOptions("add")) {
                                int colon = spec.IndexOf(':');
                                if (colon <= 0 || !int.TryParse(spec[..colon], NumberStyles.Integer, CultureInfo.InvariantCulture, out int bar)) {
                                    throw new CliUsageException($"Invalid time signature spec '{spec}'. Expected <bar:num/den>.");
                                }
                                if (bar <= 0) {
                                    throw new CliUsageException("Time signature change bar must be > 0 (use --set for bar 0).");
                                }
                                var (num, den) = ParseTimeSig(spec[(colon + 1)..]);
                                if (project.timeSignatures.Any(t => t.barPosition == bar)) {
                                    DocManager.Inst.ExecuteCmd(new DelTimeSigCommand(project, bar));
                                }
                                DocManager.Inst.ExecuteCmd(new AddTimeSigCommand(project, bar, num, den));
                            }
                            foreach (var barStr in ctx.GetOptions("remove")) {
                                if (!int.TryParse(barStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bar)) {
                                    throw new CliUsageException($"Invalid bar index '{barStr}'.");
                                }
                                if (bar <= 0) {
                                    throw new CliUsageException("Cannot remove base time signature at bar 0.");
                                }
                                if (!project.timeSignatures.Any(t => t.barPosition == bar)) {
                                    throw new CliRuntimeException($"No time signature change at bar {bar}.");
                                }
                                DocManager.Inst.ExecuteCmd(new DelTimeSigCommand(project, bar));
                            }
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(targetPath!, project);
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            saved = targetPath,
                            timeSignatures = project.timeSignatures.Select(t => new { t.barPosition, t.beatPerBar, t.beatUnit }),
                        });
                    } else {
                        ctx.Output.Success($"Updated time signature(s) and saved to {targetPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildKey() {
            return new CliCommand(
                name: "key",
                summary: "Get or set the project musical key",
                arguments: new[] {
                    new CliArgument("file", "Project file")
                },
                options: new[] {
                    new CliOption("set", "New key (0..11 or C, C#, D..B)", valueName: "key"),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string? newKeyStr = ctx.GetOption("set");
                    string? targetPath = newKeyStr != null
                        ? ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"))
                        : null;

                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);
                    if (newKeyStr == null) {
                        if (ctx.IsJson) {
                            ctx.Output.WriteJson(new { key = project.key, name = KeyNames[Math.Clamp(project.key, 0, 11)] });
                        } else {
                            ctx.Output.WriteLine($"{KeyNames[Math.Clamp(project.key, 0, 11)]} ({project.key})");
                        }
                        return CliExitCodes.Ok;
                    }

                    int newKey = ParseKey(newKeyStr);
                    await host.Dispatcher!.InvokeAsync(() => {
                        DocManager.Inst.StartUndoGroup("cli.key");
                        try {
                            DocManager.Inst.ExecuteCmd(new KeyCommand(project, newKey));
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(targetPath!, project);
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { saved = targetPath, key = project.key, name = KeyNames[project.key] });
                    } else {
                        ctx.Output.Success($"Set key to {KeyNames[project.key]} ({project.key}) and saved to {targetPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildImportTracks() {
            return new CliCommand(
                name: "import-tracks",
                summary: "Import tracks and parts from another project file into an existing project",
                arguments: new[] {
                    new CliArgument("target", "Destination .ustx project"),
                    new CliArgument("sources", "Source project file(s) to import", isVariadic: true),
                },
                options: new[] {
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite destination .ustx file", shortName: 'i', isFlag: true),
                    new CliOption("import-tempo", "Import tempos/time signatures from first source (default: true)", valueName: "bool"),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string targetInput = ctx.GetArg(0);
                    var sources = ctx.GetArgsFrom(1).Select(s => ctx.RequireExistingFile(s, "Source project")).ToArray();
                    string outPath = ProjectIo.ResolveSaveTarget(targetInput, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    bool importTempo = ctx.GetBoolOption("import-tempo") ?? true;

                    var project = await host.LoadProjectAsync(new[] { targetInput }, waitPhonemize: false, ct);
                    int beforeTracks = project.tracks.Count;
                    int beforeParts = project.parts.Count;

                    await host.Dispatcher!.InvokeAsync(() => {
                        Formats.ImportTracks(project, sources, importTempo);
                        ProjectIo.SaveUstx(outPath, project);
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            saved = outPath,
                            tracksAdded = project.tracks.Count - beforeTracks,
                            partsAdded = project.parts.Count - beforeParts,
                            totalTracks = project.tracks.Count,
                            totalParts = project.parts.Count,
                        });
                    } else {
                        ctx.Output.Success($"Imported {project.tracks.Count - beforeTracks} track(s) and {project.parts.Count - beforeParts} part(s) to {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildExpressions() {
            return new CliCommand(
                name: "expressions",
                summary: "List, add, remove, or sync engine-suggested project expression descriptors",
                arguments: new[] {
                    new CliArgument("file", "Project file")
                },
                options: new[] {
                    new CliOption("add", "Add or update expression <abbr:name:min:max:default[:flag]>", valueName: "spec"),
                    new CliOption("remove", "Remove non-required expression by abbr", valueName: "abbr"),
                    new CliOption("sync-suggested", "Add engine/resampler suggested expressions from project tracks", isFlag: true),
                    new CliOption("track", "Limit --sync-suggested to a specific track (index or name)", valueName: "track"),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    bool syncSuggested = ctx.HasFlag("sync-suggested");
                    bool mutate = ctx.HasOption("add") || ctx.HasOption("remove") || syncSuggested;
                    string? outPath = mutate ? ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place")) : null;

                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);
                    if (!mutate) {
                        var exps = project.expressions.Values.OrderBy(e => e.abbr).ToList();
                        if (ctx.IsJson) {
                            ctx.Output.WriteJson(exps.Select(e => new {
                                e.abbr,
                                e.name,
                                type = e.type.ToString(),
                                e.min,
                                e.max,
                                e.defaultValue,
                                e.isFlag,
                                e.flag,
                                e.options,
                            }));
                        } else {
                            ctx.Output.WriteTable(
                                new[] { "Abbr", "Name", "Type", "Range", "Default", "Flag" },
                                exps.Select(e => new[] {
                                    e.abbr,
                                    e.name,
                                    e.type.ToString(),
                                    $"{e.min}..{e.max}",
                                    e.defaultValue.ToString("0.##", CultureInfo.InvariantCulture),
                                    e.isFlag ? e.flag : "-",
                                }).ToList());
                        }
                        return CliExitCodes.Ok;
                    }

                    var addedAbbrs = new List<string>();
                    await host.Dispatcher!.InvokeAsync(() => {
                        var dict = new Dictionary<string, UExpressionDescriptor>(project.expressions);
                        if (syncSuggested) {
                            var targetTracks = ctx.GetOption("track") is string tSel
                                ? new[] { CliHost.ResolveTrack(project, tSel) }
                                : project.tracks.ToArray();
                            foreach (var track in targetTracks) {
                                track.Validate(new ValidateOptions { SkipTiming = true }, project);
                                var suggested = track.RendererSettings?.Renderer?.GetSuggestedExpressions(track.Singer, track.RendererSettings);
                                if (suggested != null) {
                                    foreach (var desc in suggested) {
                                        if (desc != null && !string.IsNullOrWhiteSpace(desc.abbr) && !dict.ContainsKey(desc.abbr)) {
                                            dict[desc.abbr] = desc;
                                            addedAbbrs.Add(desc.abbr);
                                        }
                                    }
                                }
                                var manifestExps = track.RendererSettings?.Resampler?.Manifest?.expressions?.Values;
                                if (manifestExps != null) {
                                    foreach (var desc in manifestExps) {
                                        if (desc != null && !string.IsNullOrWhiteSpace(desc.abbr) && !dict.ContainsKey(desc.abbr)) {
                                            dict[desc.abbr] = desc;
                                            addedAbbrs.Add(desc.abbr);
                                        }
                                    }
                                }
                            }
                        }
                        if (ctx.GetOption("add") is string addSpec) {
                            var desc = ParseExpressionSpec(addSpec);
                            dict[desc.abbr] = desc;
                            if (!addedAbbrs.Contains(desc.abbr)) addedAbbrs.Add(desc.abbr);
                        }
                        if (ctx.GetOption("remove") is string remAbbr) {
                            string key = remAbbr.Trim().ToLowerInvariant();
                            if (Ustx.required.Contains(key)) {
                                throw new CliUsageException($"Cannot remove required expression '{key}'.");
                            }
                            if (!dict.Remove(key)) {
                                throw new CliRuntimeException($"Expression '{key}' not found.");
                            }
                        }

                        DocManager.Inst.StartUndoGroup("cli.expressions");
                        try {
                            DocManager.Inst.ExecuteCmd(new ConfigureExpressionsCommand(project, dict.Values.ToArray()));
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath!, project);
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { saved = outPath, added = addedAbbrs, total = project.expressions.Count });
                    } else {
                        string suffix = syncSuggested ? $" (synced {addedAbbrs.Count} new: {(addedAbbrs.Count > 0 ? string.Join(", ", addedAbbrs) : "none")})" : "";
                        ctx.Output.Success($"Updated expressions{suffix} and saved to {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        public static UExpressionDescriptor ParseExpressionSpec(string addSpec) {
            var parts = addSpec.Split(':');
            if (parts.Length < 5) {
                throw new CliUsageException("Expression spec must be <abbr:name:min:max:default[:flag]>.");
            }
            string abbr = parts[0].Trim().ToLowerInvariant();
            string name = parts[1].Trim();
            if (string.IsNullOrWhiteSpace(abbr)) {
                throw new CliUsageException("Expression abbr cannot be empty.");
            }
            float min = float.Parse(parts[2], CultureInfo.InvariantCulture);
            float max = float.Parse(parts[3], CultureInfo.InvariantCulture);
            float def = float.Parse(parts[4], CultureInfo.InvariantCulture);
            string flag = parts.Length > 5 ? parts[5] : string.Empty;
            return new UExpressionDescriptor(name, abbr, min, max, def, flag);
        }

        private static CliCommand BuildSaveTemplate() {
            return new CliCommand(
                name: "save-template",
                summary: "Save a project stripped of parts as a reusable .ustx template",
                arguments: new[] {
                    new CliArgument("file", "Source project file")
                },
                options: new[] {
                    new CliOption("output", "Output template .ustx path", shortName: 'o', valueName: "path", isRequired: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string outPath = Path.GetFullPath(ctx.GetOption("output")!);
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);

                    await host.Dispatcher!.InvokeAsync(() => {
                        var tpl = project.CloneAsTemplate();
                        ProjectIo.SaveUstx(outPath, tpl);
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { template = outPath });
                    } else {
                        ctx.Output.Success($"Saved template: {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static void RemapTimeAxis(UProject project, TimeAxis oldTimeAxis, TimeAxis newTimeAxis) {
            static int RemapTickPos(int tickPos, TimeAxis oldAx, TimeAxis newAx) {
                double msPos = oldAx.TickPosToMsPos(tickPos);
                return newAx.MsPosToTickPos(msPos);
            }

            foreach (var part in project.parts) {
                int partOldStart = part.position;
                int partNewStart = RemapTickPos(part.position, oldTimeAxis, newTimeAxis);
                if (partNewStart != partOldStart) {
                    DocManager.Inst.ExecuteCmd(new MovePartCommand(project, part, partNewStart, part.trackNo));
                }
                if (part is UVoicePart voicePart) {
                    int partOldDur = voicePart.Duration;
                    int partNewDur = RemapTickPos(partOldStart + voicePart.duration, oldTimeAxis, newTimeAxis) - partNewStart;
                    if (partNewDur != partOldDur) {
                        DocManager.Inst.ExecuteCmd(new ResizeVoicePartCommand(project, voicePart, partNewDur - partOldDur, false));
                    }
                    foreach (var note in voicePart.notes.ToList()) {
                        int noteOldStart = note.position + partOldStart;
                        int noteOldEnd = note.End + partOldStart;
                        int noteNewStart = RemapTickPos(noteOldStart, oldTimeAxis, newTimeAxis);
                        int noteNewEnd = RemapTickPos(noteOldEnd, oldTimeAxis, newTimeAxis);
                        int deltaPos = (noteNewStart - partNewStart) - (noteOldStart - partOldStart);
                        if (deltaPos != 0) {
                            DocManager.Inst.ExecuteCmd(new MoveNoteCommand(voicePart, note, deltaPos, 0));
                        }
                        int deltaDur = (noteNewEnd - noteNewStart) - note.duration;
                        if (deltaDur != 0) {
                            DocManager.Inst.ExecuteCmd(new ResizeNoteCommand(voicePart, note, deltaDur));
                        }
                    }
                }
            }
        }

        public static (int BeatPerBar, int BeatUnit) ParseTimeSig(string spec) {
            var parts = spec.Split('/');
            if (parts.Length != 2 ||
                !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int den) ||
                num <= 0 || den <= 0 || (den & (den - 1)) != 0) {
                throw new CliUsageException($"Invalid time signature '{spec}'. Expected <num/den> with power-of-two denominator (e.g. 4/4, 3/4, 6/8).");
            }
            return (num, den);
        }

        public static int ParseKey(string input) {
            if (int.TryParse(input.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int k)) {
                if (k < 0 || k > 11) {
                    throw new CliUsageException($"Key index {k} out of range (0..11).");
                }
                return k;
            }
            for (int i = 0; i < KeyNames.Length; i++) {
                if (string.Equals(KeyNames[i], input.Trim(), StringComparison.OrdinalIgnoreCase)) {
                    return i;
                }
            }
            throw new CliUsageException($"Invalid musical key '{input}'. Use 0..11 or C, C#, D..B.");
        }

        private static object BuildProjectSummary(UProject project, string path) {
            return new {
                path,
                name = project.name,
                ustxVersion = project.ustxVersion.ToString(),
                resolution = project.resolution,
                key = project.key,
                keyName = KeyNames[Math.Clamp(project.key, 0, 11)],
                endTick = project.EndTick,
                durationMs = project.timeAxis.TickPosToMsPos(project.EndTick),
                tempos = project.tempos.Select(t => new { t.position, t.bpm }),
                timeSignatures = project.timeSignatures.Select(t => new { t.barPosition, t.beatPerBar, t.beatUnit }),
                tracks = project.tracks.Select(t => new {
                    t.TrackNo,
                    t.TrackName,
                    singer = t.Singer?.Id ?? t.singer,
                    singerFound = t.Singer?.Found ?? false,
                    phonemizer = t.Phonemizer?.Id ?? t.phonemizer,
                    renderer = t.RendererSettings?.renderer,
                    t.Mute,
                    t.Solo,
                    t.Muted,
                    t.Volume,
                    t.Pan,
                }),
                parts = project.parts.Select(p => new {
                    p.trackNo,
                    name = p.DisplayName,
                    type = p is UVoicePart ? "voice" : "wave",
                    p.position,
                    duration = p.Duration,
                    notes = (p as UVoicePart)?.notes.Count ?? 0,
                    missing = p is UWavePart wp && (string.IsNullOrEmpty(wp.FilePath) || !File.Exists(wp.FilePath)),
                }),
            };
        }
    }
}
