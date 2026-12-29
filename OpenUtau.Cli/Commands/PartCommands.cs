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
using OpenUtau.Core.Ustx;

namespace OpenUtau.Cli.Commands {
    public static class PartCommands {
        public static CliCommand BuildCommand() {
            return new CliCommand(
                name: "part",
                summary: "List, add, remove, edit, merge, and split voice and wave parts",
                group: "Editing",
                subcommands: new[] {
                    BuildList(),
                    BuildAddVoice(),
                    BuildAddWave(),
                    BuildRemove(),
                    BuildSet(),
                    BuildMerge(),
                    BuildSplit(),
                });
        }

        private static CliCommand BuildList() {
            return new CliCommand(
                name: "list",
                summary: "List all parts in a project",
                arguments: new[] { new CliArgument("file", "Project file") },
                options: new[] {
                    new CliOption("track", "Filter by track index or name", valueName: "track"),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    var project = await host.LoadProjectAsync(new[] { ctx.GetArg(0) }, waitPhonemize: false, ct);
                    int? trackFilter = ctx.GetOption("track") is string tSel ? CliHost.ResolveTrack(project, tSel).TrackNo : null;

                    var items = project.parts
                        .Select((p, idx) => (Part: p, Index: idx))
                        .Where(x => !trackFilter.HasValue || x.Part.trackNo == trackFilter.Value)
                        .ToList();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(items.Select(x => new {
                            index = x.Index,
                            x.Part.trackNo,
                            name = x.Part.DisplayName,
                            type = x.Part is UVoicePart ? "voice" : "wave",
                            x.Part.position,
                            duration = x.Part.Duration,
                            end = x.Part.End,
                            notes = (x.Part as UVoicePart)?.notes.Count,
                            waveFile = (x.Part as UWavePart)?.FilePath,
                            missing = x.Part is UWavePart wp && (string.IsNullOrEmpty(wp.FilePath) || !File.Exists(wp.FilePath)),
                        }));
                    } else {
                        ctx.Output.WriteTable(
                            new[] { "#", "Track", "Type", "Name", "Pos", "Duration", "Notes/File" },
                            items.Select(x => new[] {
                                x.Index.ToString(CultureInfo.InvariantCulture),
                                x.Part.trackNo.ToString(CultureInfo.InvariantCulture),
                                x.Part is UVoicePart ? "voice" : "wave",
                                x.Part.DisplayName,
                                x.Part.position.ToString(CultureInfo.InvariantCulture),
                                x.Part.Duration.ToString(CultureInfo.InvariantCulture),
                                x.Part is UVoicePart vp
                                    ? $"{vp.notes.Count} notes"
                                    : Path.GetFileName(((UWavePart)x.Part).FilePath ?? ""),
                            }).ToList());
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildAddVoice() {
            return new CliCommand(
                name: "add-voice",
                summary: "Add a new voice part to a track",
                arguments: new[] { new CliArgument("file", "Project file") },
                options: new[] {
                    new CliOption("track", "Track index or name", valueName: "track", defaultValue: "0"),
                    new CliOption("name", "Part name", valueName: "name", defaultValue: "New Part"),
                    new CliOption("pos", "Start position in ticks", valueName: "tick", defaultValue: "0"),
                    new CliOption("duration", "Duration in ticks (default: 4 bars)", valueName: "ticks"),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);

                    int pos = ctx.GetIntOption("pos") ?? 0;
                    int defaultDur = project.timeAxis.BarBeatToTickPos(4, 0);
                    int dur = ctx.GetIntOption("duration") ?? Math.Max(480, defaultDur);
                    string name = ctx.GetOption("name") ?? "New Part";
                    string trackSel = ctx.GetOption("track") ?? "0";

                    int partIndex = await host.Dispatcher!.InvokeAsync(() => {
                        var track = CliHost.ResolveTrack(project, trackSel);
                        var vp = new UVoicePart {
                            name = name,
                            trackNo = track.TrackNo,
                            position = pos,
                            Duration = dur,
                        };
                        DocManager.Inst.StartUndoGroup("cli.part.add-voice");
                        try {
                            DocManager.Inst.ExecuteCmd(new AddPartCommand(project, vp));
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath, project);
                        return project.parts.IndexOf(vp);
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { saved = outPath, partIndex, name, position = pos, duration = dur });
                    } else {
                        ctx.Output.Success($"Added voice part #{partIndex} '{name}' -> {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildAddWave() {
            return new CliCommand(
                name: "add-wave",
                summary: "Import an audio file as a wave part on a track",
                arguments: new[] {
                    new CliArgument("file", "Project file"),
                    new CliArgument("audio", "Audio file (.wav, .mp3, .ogg, .flac, .aiff, .m4a)"),
                },
                options: new[] {
                    new CliOption("track", "Track index or name", valueName: "track", defaultValue: "0"),
                    new CliOption("pos", "Start position in ticks", valueName: "tick", defaultValue: "0"),
                    new CliOption("name", "Part name (defaults to audio filename)", valueName: "name"),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string audioPath = ctx.RequireExistingFile(ctx.GetArg(1), "Audio file");
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);

                    int pos = ctx.GetIntOption("pos") ?? 0;
                    string trackSel = ctx.GetOption("track") ?? "0";
                    string? customName = ctx.GetOption("name");

                    var part = await host.Dispatcher!.InvokeAsync(() => {
                        var track = CliHost.ResolveTrack(project, trackSel);
                        var wp = new UWavePart {
                            FilePath = audioPath,
                            trackNo = track.TrackNo,
                            position = pos,
                        };
                        if (!string.IsNullOrWhiteSpace(customName)) {
                            wp.name = customName;
                        }
                        wp.Load(project);
                        return wp;
                    });

                    if (part.Peaks != null) {
                        await part.Peaks;
                    }
                    if (part.Samples == null) {
                        throw new CliRuntimeException($"Failed to decode audio file: {audioPath}");
                    }

                    int partIndex = await host.Dispatcher!.InvokeAsync(() => {
                        DocManager.Inst.StartUndoGroup("cli.part.add-wave");
                        try {
                            DocManager.Inst.ExecuteCmd(new AddPartCommand(project, part));
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath, project);
                        return project.parts.IndexOf(part);
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            saved = outPath,
                            partIndex,
                            name = part.DisplayName,
                            fileDurationMs = part.fileDurationMs,
                            durationTicks = part.Duration,
                        });
                    } else {
                        ctx.Output.Success($"Added wave part #{partIndex} '{part.DisplayName}' ({part.fileDurationMs:0.##} ms) -> {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildRemove() {
            return new CliCommand(
                name: "remove",
                summary: "Remove a part from a project",
                arguments: new[] {
                    new CliArgument("file", "Project file"),
                    new CliArgument("part", "Part selector (<index>, <name>, or <track>:<part>)"),
                },
                options: new[] {
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string partSel = ctx.GetArg(1);
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);

                    string removedName = await host.Dispatcher!.InvokeAsync(() => {
                        var part = CliHost.ResolvePart(project, partSel);
                        string name = part.DisplayName;
                        DocManager.Inst.StartUndoGroup("cli.part.remove");
                        try {
                            DocManager.Inst.ExecuteCmd(new RemovePartCommand(project, part));
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath, project);
                        return name;
                    });

                    ctx.Output.Success($"Removed part '{removedName}' -> {outPath}");
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildSet() {
            return new CliCommand(
                name: "set",
                summary: "Modify part properties (name, position, track, duration, wave trim/fades)",
                arguments: new[] {
                    new CliArgument("file", "Project file"),
                    new CliArgument("part", "Part selector"),
                },
                options: new[] {
                    new CliOption("name", "Rename part", valueName: "name"),
                    new CliOption("pos", "Move to tick position", valueName: "tick"),
                    new CliOption("track", "Move to track index or name", valueName: "track"),
                    new CliOption("duration", "Set voice part duration in ticks", valueName: "ticks"),
                    new CliOption("fade-in", "Set wave part fade-in in ticks", valueName: "ticks"),
                    new CliOption("fade-out", "Set wave part fade-out in ticks", valueName: "ticks"),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string partSel = ctx.GetArg(1);
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);

                    await host.Dispatcher!.InvokeAsync(() => {
                        var part = CliHost.ResolvePart(project, partSel);
                        DocManager.Inst.StartUndoGroup("cli.part.set");
                        try {
                            if (ctx.GetOption("name") is string newName) {
                                DocManager.Inst.ExecuteCmd(new RenamePartCommand(project, part, newName));
                            }
                            if (ctx.HasOption("pos") || ctx.HasOption("track")) {
                                int newPos = ctx.GetIntOption("pos") ?? part.position;
                                int newTrackNo = ctx.GetOption("track") is string tSel
                                    ? CliHost.ResolveTrack(project, tSel).TrackNo
                                    : part.trackNo;
                                DocManager.Inst.ExecuteCmd(new MovePartCommand(project, part, newPos, newTrackNo));
                            }
                            if (ctx.GetIntOption("duration") is int newDur) {
                                if (part is not UVoicePart vp) {
                                    throw new CliUsageException("'--duration' applies only to voice parts.");
                                }
                                int delta = newDur - vp.Duration;
                                if (delta != 0) {
                                    DocManager.Inst.ExecuteCmd(new ResizeVoicePartCommand(project, vp, delta, false));
                                }
                            }
                            if (ctx.GetIntOption("fade-in") is int fadeIn) {
                                if (part is not UWavePart wp) throw new CliUsageException("'--fade-in' applies only to wave parts.");
                                DocManager.Inst.ExecuteCmd(new PartFadeInCommand(project, wp, Math.Max(0, fadeIn)));
                            }
                            if (ctx.GetIntOption("fade-out") is int fadeOut) {
                                if (part is not UWavePart wp) throw new CliUsageException("'--fade-out' applies only to wave parts.");
                                DocManager.Inst.ExecuteCmd(new PartFadeOutCommand(project, wp, Math.Max(0, fadeOut)));
                            }
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath, project);
                    });

                    ctx.Output.Success($"Updated part '{partSel}' -> {outPath}");
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildMerge() {
            return new CliCommand(
                name: "merge",
                summary: "Merge two or more voice parts into a single voice part",
                arguments: new[] {
                    new CliArgument("file", "Project file"),
                    new CliArgument("parts", "Two or more voice part selectors", isVariadic: true),
                },
                options: new[] {
                    new CliOption("name", "Name for merged part", valueName: "name"),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    var partSels = ctx.GetArgsFrom(1);
                    if (partSels.Count < 2) {
                        throw new CliUsageException("Specify at least two voice parts to merge.");
                    }
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);

                    await host.Dispatcher!.InvokeAsync(() => {
                        var parts = partSels.Select(s => CliHost.ResolvePart(project, s) as UVoicePart
                            ?? throw new CliUsageException($"Part '{s}' is not a voice part."))
                            .Distinct()
                            .OrderBy(p => p.position)
                            .ToList();

                        int minPos = parts.Min(p => p.position);
                        int maxEnd = parts.Max(p => p.End);
                        var merged = new UVoicePart {
                            name = ctx.GetOption("name") ?? parts[0].name,
                            trackNo = parts[0].trackNo,
                            position = minPos,
                            Duration = Math.Max(480, maxEnd - minPos),
                        };

                        foreach (var src in parts) {
                            int offset = src.position - minPos;
                            foreach (var note in src.notes) {
                                var clone = note.Clone();
                                clone.position += offset;
                                merged.notes.Add(clone);
                            }
                            foreach (var curve in src.curves) {
                                var existing = merged.curves.FirstOrDefault(c => c.abbr == curve.abbr);
                                if (existing == null) {
                                    var c = curve.Clone();
                                    for (int i = 0; i < c.xs.Count; i++) c.xs[i] += offset;
                                    merged.curves.Add(c);
                                } else {
                                    for (int i = 0; i < curve.xs.Count; i++) {
                                        existing.Set(curve.xs[i] + offset, curve.ys[i], curve.xs[i] + offset, curve.ys[i]);
                                    }
                                }
                            }
                        }

                        DocManager.Inst.StartUndoGroup("cli.part.merge");
                        try {
                            foreach (var src in parts) {
                                DocManager.Inst.ExecuteCmd(new RemovePartCommand(project, src));
                            }
                            DocManager.Inst.ExecuteCmd(new AddPartCommand(project, merged));
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath, project);
                    });

                    ctx.Output.Success($"Merged {partSels.Count} voice parts -> {outPath}");
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildSplit() {
            return new CliCommand(
                name: "split",
                summary: "Split a voice part at a project-relative tick position",
                arguments: new[] {
                    new CliArgument("file", "Project file"),
                    new CliArgument("part", "Voice part selector"),
                },
                options: new[] {
                    new CliOption("at", "Project tick at which to split", valueName: "tick", isRequired: true),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string partSel = ctx.GetArg(1);
                    int splitTick = ctx.GetIntOption("at")!.Value;
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);

                    await host.Dispatcher!.InvokeAsync(() => {
                        var vp = CliHost.ResolveVoicePart(project, partSel);
                        if (splitTick <= vp.position || splitTick >= vp.End) {
                            throw new CliUsageException($"Split tick {splitTick} must be strictly inside part range ({vp.position}..{vp.End}).");
                        }
                        int localSplit = splitTick - vp.position;
                        var right = new UVoicePart {
                            name = vp.name,
                            trackNo = vp.trackNo,
                            position = splitTick,
                            Duration = vp.End - splitTick,
                        };

                        var toMove = vp.notes.Where(n => n.position >= localSplit).ToList();
                        foreach (var n in toMove) {
                            var clone = n.Clone();
                            clone.position -= localSplit;
                            right.notes.Add(clone);
                        }

                        DocManager.Inst.StartUndoGroup("cli.part.split");
                        try {
                            if (toMove.Count > 0) {
                                DocManager.Inst.ExecuteCmd(new RemoveNoteCommand(vp, toMove, project));
                            }
                            DocManager.Inst.ExecuteCmd(new ResizeVoicePartCommand(project, vp, -(vp.End - splitTick), false));
                            DocManager.Inst.ExecuteCmd(new AddPartCommand(project, right));
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath, project);
                    });

                    ctx.Output.Success($"Split part '{partSel}' at tick {splitTick} -> {outPath}");
                    return CliExitCodes.Ok;
                });
        }
    }
}
