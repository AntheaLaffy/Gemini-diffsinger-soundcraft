using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Cli.Cli;
using OpenUtau.Cli.Runtime;
using OpenUtau.Core;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Cli.Commands {
    public static class TrackCommands {
        public static CliCommand BuildCommand() {
            return new CliCommand(
                name: "track",
                summary: "List, add, remove, reorder, and configure project tracks and MixFX",
                group: "Editing",
                subcommands: new[] {
                    BuildList(),
                    BuildAdd(),
                    BuildRemove(),
                    BuildSet(),
                    BuildMove(),
                    BuildExpressions(),
                });
        }

        private static CliCommand BuildList() {
            return new CliCommand(
                name: "list",
                summary: "List all tracks in a project",
                arguments: new[] { new CliArgument("file", "Project file") },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    var project = await host.LoadProjectAsync(new[] { ctx.GetArg(0) }, waitPhonemize: false, ct);

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(project.tracks.Select(t => new {
                            t.TrackNo,
                            t.TrackName,
                            t.TrackColor,
                            singer = t.Singer?.Id ?? t.singer,
                            singerName = t.Singer?.Name,
                            singerFound = t.Singer?.Found ?? false,
                            phonemizer = t.Phonemizer?.Id ?? t.phonemizer,
                            phonemizerTag = t.Phonemizer?.Tag,
                            renderer = t.RendererSettings?.renderer,
                            resampler = t.RendererSettings?.resampler,
                            wavtool = t.RendererSettings?.wavtool,
                            t.Volume,
                            t.Pan,
                            t.Mute,
                            t.Solo,
                            t.Muted,
                            mixFxEnabled = t.MixFx?.Enabled ?? false,
                            parts = project.parts.Count(p => p.trackNo == t.TrackNo),
                        }));
                    } else {
                        ctx.Output.WriteTable(
                            new[] { "#", "Name", "Singer", "Phonemizer", "Renderer", "Vol(dB)", "Pan", "State", "MixFX" },
                            project.tracks.Select(t => new[] {
                                t.TrackNo.ToString(CultureInfo.InvariantCulture),
                                t.TrackName,
                                t.Singer?.Name ?? "(none)",
                                t.Phonemizer?.Tag ?? "-",
                                t.RendererSettings?.renderer ?? "-",
                                t.Volume.ToString("0.#", CultureInfo.InvariantCulture),
                                t.Pan.ToString("0.#", CultureInfo.InvariantCulture),
                                t.Solo ? "SOLO" : (t.Muted ? "MUTE" : "-"),
                                (t.MixFx?.Enabled ?? false) ? "on" : "off",
                            }).ToList());
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildAdd() {
            return new CliCommand(
                name: "add",
                summary: "Add a new track to a project",
                arguments: new[] { new CliArgument("file", "Project file") },
                options: new[] {
                    new CliOption("name", "Track name", valueName: "name"),
                    new CliOption("singer", "Singer ID or name", valueName: "singer"),
                    new CliOption("phonemizer", "Phonemizer ID or tag", valueName: "phonemizer"),
                    new CliOption("renderer", "Renderer ID (e.g. WORLDLINE-R, CLASSIC)", valueName: "id"),
                    new CliOption("color", "Track color name", valueName: "color"),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);

                    var singer = ctx.GetOption("singer") is string sq ? host.ResolveSinger(sq) : null;
                    var phonemizer = ctx.GetOption("phonemizer") is string pq ? host.ResolvePhonemizer(pq) : null;

                    var created = await host.Dispatcher!.InvokeAsync(() => {
                        var track = new UTrack(project) {
                            TrackNo = project.tracks.Count,
                            TrackName = ctx.GetOption("name") ?? $"Track{project.tracks.Count + 1}",
                        };
                        if (ctx.GetOption("color") is string color) {
                            track.TrackColor = color;
                        }
                        if (singer != null) {
                            track.Singer = singer;
                        }
                        if (phonemizer != null) {
                            track.Phonemizer = phonemizer.Create();
                        }
                        if (ctx.GetOption("renderer") is string renderer) {
                            track.RendererSettings.renderer = renderer;
                        }

                        DocManager.Inst.StartUndoGroup("cli.track.add");
                        try {
                            DocManager.Inst.ExecuteCmd(new AddTrackCommand(project, track));
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath, project);
                        return track;
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            saved = outPath,
                            trackNo = created.TrackNo,
                            trackName = created.TrackName,
                            singer = created.Singer?.Id,
                            phonemizer = created.Phonemizer?.Id,
                            renderer = created.RendererSettings?.renderer,
                        });
                    } else {
                        ctx.Output.Success($"Added track #{created.TrackNo} '{created.TrackName}' -> {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildRemove() {
            return new CliCommand(
                name: "remove",
                summary: "Remove a track (and its parts) from a project",
                arguments: new[] {
                    new CliArgument("file", "Project file"),
                    new CliArgument("track", "Track index or name"),
                },
                options: new[] {
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string trackSel = ctx.GetArg(1);
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);

                    var removed = await host.Dispatcher!.InvokeAsync(() => {
                        if (project.tracks.Count <= 1) {
                            throw new CliRuntimeException("Cannot remove the last remaining track in a project.");
                        }
                        var track = CliHost.ResolveTrack(project, trackSel);
                        int removedNo = track.TrackNo;
                        string removedName = track.TrackName;
                        DocManager.Inst.StartUndoGroup("cli.track.remove");
                        try {
                            DocManager.Inst.ExecuteCmd(new RemoveTrackCommand(project, track));
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath, project);
                        return (removedNo, removedName);
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { saved = outPath, removedTrackNo = removed.removedNo, removedTrackName = removed.removedName });
                    } else {
                        ctx.Output.Success($"Removed track #{removed.removedNo} '{removed.removedName}' -> {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildSet() {
            return new CliCommand(
                name: "set",
                summary: "Configure track properties (singer, phonemizer, renderer, mixer, MixFX)",
                arguments: new[] {
                    new CliArgument("file", "Project file"),
                    new CliArgument("track", "Track index or name"),
                },
                options: new[] {
                    new CliOption("name", "Rename track", valueName: "name"),
                    new CliOption("singer", "Set singer ID or name", valueName: "singer"),
                    new CliOption("phonemizer", "Set phonemizer ID or tag", valueName: "phonemizer"),
                    new CliOption("renderer", "Set renderer ID", valueName: "id"),
                    new CliOption("resampler", "Set classic resampler name", valueName: "name"),
                    new CliOption("wavtool", "Set classic wavtool name", valueName: "name"),
                    new CliOption("color", "Set track color", valueName: "color"),
                    new CliOption("volume", "Set track volume in dB (-24..6)", valueName: "db"),
                    new CliOption("pan", "Set track pan (-100..100)", valueName: "pan"),
                    new CliOption("mute", "Set mute state (true/false)", valueName: "bool"),
                    new CliOption("solo", "Set solo state (true/false)", valueName: "bool"),
                    new CliOption("mixfx", "Enable/disable track MixFX (true/false)", valueName: "bool"),
                    new CliOption("eq-low", "MixFX EQ low shelf dB", valueName: "db"),
                    new CliOption("eq-mid-freq", "MixFX EQ mid frequency Hz", valueName: "hz"),
                    new CliOption("eq-mid", "MixFX EQ mid gain dB", valueName: "db"),
                    new CliOption("eq-high", "MixFX EQ high shelf dB", valueName: "db"),
                    new CliOption("comp-thresh", "MixFX compressor threshold dB", valueName: "db"),
                    new CliOption("comp-ratio", "MixFX compressor ratio", valueName: "ratio"),
                    new CliOption("comp-makeup", "MixFX compressor makeup gain dB", valueName: "db"),
                    new CliOption("reverb-size", "MixFX reverb room size (0..1)", valueName: "val"),
                    new CliOption("reverb-damp", "MixFX reverb damping (0..1)", valueName: "val"),
                    new CliOption("reverb-wet", "MixFX reverb wet mix (0..1)", valueName: "val"),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string trackSel = ctx.GetArg(1);
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);

                    var newSinger = ctx.GetOption("singer") is string sq ? host.ResolveSinger(sq) : null;
                    var newPhonemizer = ctx.GetOption("phonemizer") is string pq ? host.ResolvePhonemizer(pq) : null;

                    var updated = await host.Dispatcher!.InvokeAsync(() => {
                        var track = CliHost.ResolveTrack(project, trackSel);
                        DocManager.Inst.StartUndoGroup("cli.track.set");
                        try {
                            if (ctx.GetOption("name") is string newName) {
                                DocManager.Inst.ExecuteCmd(new RenameTrackCommand(project, track, newName));
                            }
                            if (ctx.GetOption("color") is string newColor) {
                                DocManager.Inst.ExecuteCmd(new ChangeTrackColorCommand(project, track, newColor));
                            }
                            if (newSinger != null) {
                                DocManager.Inst.ExecuteCmd(new TrackChangeSingerCommand(project, track, newSinger));
                            }
                            if (newPhonemizer != null) {
                                DocManager.Inst.ExecuteCmd(new TrackChangePhonemizerCommand(project, track, newPhonemizer.Create()));
                            }
                            if (ctx.HasOption("renderer") || ctx.HasOption("resampler") || ctx.HasOption("wavtool")) {
                                var rs = track.RendererSettings.Clone();
                                if (ctx.GetOption("renderer") is string r) rs.renderer = r;
                                if (ctx.GetOption("resampler") is string res) rs.resampler = res;
                                if (ctx.GetOption("wavtool") is string wav) rs.wavtool = wav;
                                DocManager.Inst.ExecuteCmd(new TrackChangeRenderSettingCommand(project, track, rs));
                            }
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }

                        if (ctx.GetDoubleOption("volume") is double vol) {
                            track.Volume = Math.Clamp(vol, -24, 6);
                        }
                        if (ctx.GetDoubleOption("pan") is double pan) {
                            track.Pan = Math.Clamp(pan, -100, 100);
                        }
                        if (ctx.GetBoolOption("mute") is bool mute) {
                            track.Mute = mute;
                        }
                        if (ctx.GetBoolOption("solo") is bool solo) {
                            track.Solo = solo;
                        }
                        CliHost.ApplyEffectiveMuteState(project);

                        bool hasMixFxOpt = ctx.HasOption("mixfx") || ctx.HasOption("eq-low") || ctx.HasOption("eq-mid-freq") ||
                            ctx.HasOption("eq-mid") || ctx.HasOption("eq-high") || ctx.HasOption("comp-thresh") ||
                            ctx.HasOption("comp-ratio") || ctx.HasOption("comp-makeup") ||
                            ctx.HasOption("reverb-size") || ctx.HasOption("reverb-damp") || ctx.HasOption("reverb-wet");
                        if (hasMixFxOpt) {
                            track.MixFx ??= new UMixFx();
                            if (ctx.GetBoolOption("mixfx") is bool fxOn) track.MixFx.Enabled = fxOn;
                            if (ctx.GetDoubleOption("eq-low") is double eql) track.MixFx.EqLowDb = eql;
                            if (ctx.GetDoubleOption("eq-mid-freq") is double eqmf) track.MixFx.EqMidFreq = eqmf;
                            if (ctx.GetDoubleOption("eq-mid") is double eqm) track.MixFx.EqMidDb = eqm;
                            if (ctx.GetDoubleOption("eq-high") is double eqh) track.MixFx.EqHighDb = eqh;
                            if (ctx.GetDoubleOption("comp-thresh") is double ctDb) track.MixFx.CompThresholdDb = ctDb;
                            if (ctx.GetDoubleOption("comp-ratio") is double cr) track.MixFx.CompRatio = cr;
                            if (ctx.GetDoubleOption("comp-makeup") is double cm) track.MixFx.CompMakeupDb = cm;
                            if (ctx.GetDoubleOption("reverb-size") is double rs) track.MixFx.ReverbSize = rs;
                            if (ctx.GetDoubleOption("reverb-damp") is double rd) track.MixFx.ReverbDamp = rd;
                            if (ctx.GetDoubleOption("reverb-wet") is double rw) track.MixFx.ReverbWet = rw;
                        }

                        ProjectIo.SaveUstx(outPath, project);
                        return track;
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            saved = outPath,
                            updated.TrackNo,
                            updated.TrackName,
                            singer = updated.Singer?.Id,
                            phonemizer = updated.Phonemizer?.Id,
                            renderer = updated.RendererSettings?.renderer,
                            updated.Volume,
                            updated.Pan,
                            updated.Mute,
                            updated.Solo,
                            mixFxEnabled = updated.MixFx?.Enabled ?? false,
                        });
                    } else {
                        ctx.Output.Success($"Updated track #{updated.TrackNo} '{updated.TrackName}' -> {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildMove() {
            return new CliCommand(
                name: "move",
                summary: "Move a track to a new 0-based track index",
                arguments: new[] {
                    new CliArgument("file", "Project file"),
                    new CliArgument("track", "Track index or name"),
                    new CliArgument("to-index", "Target 0-based track index"),
                },
                options: new[] {
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string trackSel = ctx.GetArg(1);
                    if (!int.TryParse(ctx.GetArg(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int targetIdx)) {
                        throw new CliUsageException("Target index must be an integer.");
                    }
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);

                    await host.Dispatcher!.InvokeAsync(() => {
                        if (targetIdx < 0 || targetIdx >= project.tracks.Count) {
                            throw new CliUsageException($"Target index {targetIdx} out of range (0..{project.tracks.Count - 1}).");
                        }
                        var track = CliHost.ResolveTrack(project, trackSel);
                        if (track.TrackNo != targetIdx) {
                            DocManager.Inst.StartUndoGroup("cli.track.move");
                            try {
                                DocManager.Inst.ExecuteCmd(new SetTrackNoCommand(project, track, targetIdx));
                            } finally {
                                DocManager.Inst.EndUndoGroup();
                            }
                        }
                        ProjectIo.SaveUstx(outPath, project);
                    });

                    ctx.Output.Success($"Moved track '{trackSel}' to index {targetIdx} -> {outPath}");
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildExpressions() {
            return new CliCommand(
                name: "expressions",
                summary: "List, add, remove, or sync per-track expression overrides",
                arguments: new[] {
                    new CliArgument("file", "Project file"),
                    new CliArgument("track", "Track index or name"),
                },
                options: new[] {
                    new CliOption("add", "Add or update track expression override <abbr:name:min:max:default[:flag]>", valueName: "spec"),
                    new CliOption("remove", "Remove track expression override by abbr", valueName: "abbr"),
                    new CliOption("sync-suggested", "Sync engine/resampler suggested expressions into track overrides", isFlag: true),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string trackSel = ctx.GetArg(1);
                    bool syncSuggested = ctx.HasFlag("sync-suggested");
                    bool mutate = ctx.HasOption("add") || ctx.HasOption("remove") || syncSuggested;
                    string? outPath = mutate ? ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place")) : null;

                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);
                    var track = CliHost.ResolveTrack(project, trackSel);

                    if (!mutate) {
                        var suggested = track.RendererSettings?.Renderer?.GetSuggestedExpressions(track.Singer, track.RendererSettings)
                            ?? Array.Empty<UExpressionDescriptor>();
                        if (ctx.IsJson) {
                            ctx.Output.WriteJson(new {
                                trackNo = track.TrackNo,
                                trackName = track.TrackName,
                                voiceColors = track.VoiceColorNames,
                                trackExpressions = track.TrackExpressions.Select(e => new {
                                    e.abbr, e.name, type = e.type.ToString(), e.min, e.max, e.defaultValue, e.isFlag, e.flag,
                                }),
                                suggestedExpressions = suggested.Select(e => new {
                                    e.abbr, e.name, type = e.type.ToString(), e.min, e.max, e.defaultValue, e.isFlag, e.flag,
                                }),
                            });
                        } else {
                            ctx.Output.WriteLine($"Track #{track.TrackNo} '{track.TrackName}' (VoiceColors: {(track.VoiceColorNames?.Length > 0 ? string.Join(", ", track.VoiceColorNames) : "-")})");
                            ctx.Output.WriteTable(
                                new[] { "Abbr", "Name", "Type", "Range", "Default", "Flag" },
                                track.TrackExpressions.Select(e => new[] {
                                    e.abbr, e.name, e.type.ToString(), $"{e.min}..{e.max}",
                                    e.defaultValue.ToString("0.##", CultureInfo.InvariantCulture),
                                    e.isFlag ? e.flag : "-",
                                }).ToList());
                        }
                        return CliExitCodes.Ok;
                    }

                    await host.Dispatcher!.InvokeAsync(() => {
                        var dict = track.TrackExpressions.ToDictionary(e => e.abbr, StringComparer.OrdinalIgnoreCase);
                        if (syncSuggested) {
                            track.Validate(new ValidateOptions { SkipTiming = true }, project);
                            var suggested = track.RendererSettings?.Renderer?.GetSuggestedExpressions(track.Singer, track.RendererSettings);
                            if (suggested != null) {
                                foreach (var desc in suggested) {
                                    if (desc != null && !string.IsNullOrWhiteSpace(desc.abbr) && !dict.ContainsKey(desc.abbr)) {
                                        dict[desc.abbr] = desc;
                                    }
                                }
                            }
                            var manifestExps = track.RendererSettings?.Resampler?.Manifest?.expressions?.Values;
                            if (manifestExps != null) {
                                foreach (var desc in manifestExps) {
                                    if (desc != null && !string.IsNullOrWhiteSpace(desc.abbr) && !dict.ContainsKey(desc.abbr)) {
                                        dict[desc.abbr] = desc;
                                    }
                                }
                            }
                        }
                        if (ctx.GetOption("add") is string addSpec) {
                            var desc = ProjectCommands.ParseExpressionSpec(addSpec);
                            dict[desc.abbr] = desc;
                        }
                        if (ctx.GetOption("remove") is string remAbbr) {
                            string key = remAbbr.Trim().ToLowerInvariant();
                            if (!dict.Remove(key)) {
                                throw new CliRuntimeException($"Track expression override '{key}' not found on track #{track.TrackNo}.");
                            }
                        }

                        DocManager.Inst.StartUndoGroup("cli.track.expressions");
                        try {
                            DocManager.Inst.ExecuteCmd(new ConfigureExpressionsCommand(
                                project,
                                project.expressions.Values.ToArray(),
                                track,
                                dict.Values.ToArray()));
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath!, project);
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            saved = outPath,
                            trackNo = track.TrackNo,
                            count = track.TrackExpressions.Count,
                            expressions = track.TrackExpressions.Select(e => e.abbr),
                        });
                    } else {
                        ctx.Output.Success($"Updated track #{track.TrackNo} expression overrides -> {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }
    }
}
