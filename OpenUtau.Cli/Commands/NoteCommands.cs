using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Cli.Cli;
using OpenUtau.Cli.Runtime;
using OpenUtau.Core;
using OpenUtau.Core.Format;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Cli.Commands {
    public static class NoteCommands {
        private sealed class NoteJsonInput {
            public int Position { get; set; }
            public int Duration { get; set; } = 480;
            public string? Tone { get; set; }
            public int? Midi { get; set; }
            public string Lyric { get; set; } = "a";
            public int? Tuning { get; set; }
        }

        public static CliCommand BuildCommand() {
            return new CliCommand(
                name: "note",
                summary: "Inspect, add, edit, remove notes, lyrics, Commonnote JSON, and curves",
                group: "Editing",
                subcommands: new[] {
                    BuildList(),
                    BuildAdd(),
                    BuildEdit(),
                    BuildRemove(),
                    BuildLyrics(),
                    BuildCommonnote(),
                    BuildCurves(),
                    BuildMaskedCurves(),
                });
        }

        private static CliCommand BuildList() {
            return new CliCommand(
                name: "list",
                summary: "List notes (and optionally resolved phonemes) in a voice part",
                arguments: new[] { new CliArgument("file", "Project file") },
                options: new[] {
                    new CliOption("part", "Voice part selector (required if multiple parts)", valueName: "part"),
                    new CliOption("phonemes", "Wait for phonemizer and include phoneme/oto details", isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    bool withPhonemes = ctx.HasFlag("phonemes");
                    var project = await host.LoadProjectAsync(new[] { ctx.GetArg(0) }, waitPhonemize: withPhonemes, ct);
                    var vp = CliHost.ResolveVoicePart(project, ctx.GetOption("part"));
                    var notes = vp.notes.ToList();

                    if (ctx.IsJson) {
                        var noteRows = notes.Select((n, idx) => new {
                            index = idx,
                            n.position,
                            n.duration,
                            n.End,
                            n.tone,
                            toneName = MusicMath.GetToneName(n.tone),
                            n.lyric,
                            n.tuning,
                            n.Error,
                            n.OverlapError,
                            phonemes = withPhonemes
                                ? vp.phonemes.Where(ph => ph.Parent == n).Select(ph => new {
                                    ph.index,
                                    ph.phoneme,
                                    ph.position,
                                    ph.Duration,
                                    otoAlias = ph.oto?.Alias,
                                    ph.Error,
                                }).ToArray()
                                : null,
                        });
                        ctx.Output.WriteJson(noteRows);
                    } else {
                        ctx.Output.WriteTable(
                            withPhonemes
                                ? new[] { "#", "Pos", "Dur", "Tone", "Lyric", "Phonemes" }
                                : new[] { "#", "Pos", "Dur", "Tone", "Lyric", "Tuning" },
                            notes.Select((n, idx) => {
                                string extra = withPhonemes
                                    ? string.Join(" ", vp.phonemes.Where(ph => ph.Parent == n).Select(ph => ph.Error ? $"!{ph.phoneme}" : ph.phoneme))
                                    : n.tuning.ToString(CultureInfo.InvariantCulture);
                                return new[] {
                                    idx.ToString(CultureInfo.InvariantCulture),
                                    n.position.ToString(CultureInfo.InvariantCulture),
                                    n.duration.ToString(CultureInfo.InvariantCulture),
                                    $"{MusicMath.GetToneName(n.tone)}({n.tone})",
                                    n.lyric,
                                    extra,
                                };
                            }).ToList());
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildAdd() {
            return new CliCommand(
                name: "add",
                summary: "Add one note (or a JSON array of notes) to a voice part",
                arguments: new[] { new CliArgument("file", "Project file") },
                options: new[] {
                    new CliOption("part", "Voice part selector", valueName: "part"),
                    new CliOption("pos", "Part-relative start tick", valueName: "tick"),
                    new CliOption("dur", "Note duration in ticks", valueName: "ticks", defaultValue: "480"),
                    new CliOption("tone", "MIDI note (0..127) or name (e.g. C4)", valueName: "tone"),
                    new CliOption("lyric", "Note lyric", valueName: "text", defaultValue: "a"),
                    new CliOption("tuning", "Note tuning in cents", valueName: "cents", defaultValue: "0"),
                    new CliOption("from-json", "JSON file (or '-' for stdin) containing array of {position,duration,tone|midi,lyric,tuning}", valueName: "path"),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);
                    var vp = CliHost.ResolveVoicePart(project, ctx.GetOption("part"));

                    var toAdd = new List<UNote>();
                    if (ctx.GetOption("from-json") is string jsonSource) {
                        string jsonText = jsonSource == "-"
                            ? await Console.In.ReadToEndAsync(ct)
                            : await File.ReadAllTextAsync(ctx.RequireExistingFile(jsonSource, "Notes JSON"), ct);
                        var items = JsonSerializer.Deserialize<List<NoteJsonInput>>(jsonText, new JsonSerializerOptions {
                            PropertyNameCaseInsensitive = true
                        }) ?? throw new CliRuntimeException("Empty JSON note array.");

                        foreach (var item in items) {
                            int tone = item.Midi ?? (item.Tone != null
                                ? CliHost.ParseTone(item.Tone)
                                : throw new CliUsageException("Each JSON note must specify 'tone' or 'midi'."));
                            var note = project.CreateNote(tone, item.Position, Math.Max(15, item.Duration));
                            note.lyric = item.Lyric;
                            if (item.Tuning.HasValue) note.tuning = item.Tuning.Value;
                            toAdd.Add(note);
                        }
                    } else {
                        int pos = ctx.GetIntOption("pos") ?? throw new CliUsageException("Specify '--pos <tick>' (or '--from-json').");
                        string toneStr = ctx.GetOption("tone") ?? throw new CliUsageException("Specify '--tone <tone>' (or '--from-json').");
                        int tone = CliHost.ParseTone(toneStr);
                        int dur = Math.Max(15, ctx.GetIntOption("dur") ?? 480);
                        var note = project.CreateNote(tone, pos, dur);
                        note.lyric = ctx.GetOption("lyric") ?? "a";
                        note.tuning = ctx.GetIntOption("tuning") ?? 0;
                        toAdd.Add(note);
                    }

                    await host.Dispatcher!.InvokeAsync(() => {
                        DocManager.Inst.StartUndoGroup("cli.note.add");
                        try {
                            DocManager.Inst.ExecuteCmd(new AddNoteCommand(vp, toAdd, project));
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath, project);
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { saved = outPath, added = toAdd.Count, totalNotes = vp.notes.Count });
                    } else {
                        ctx.Output.Success($"Added {toAdd.Count} note(s) to '{vp.DisplayName}' -> {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildEdit() {
            return new CliCommand(
                name: "edit",
                summary: "Edit selected notes' lyric, position, duration, tone, tuning, vibrato, or expressions",
                arguments: new[] { new CliArgument("file", "Project file") },
                options: new[] {
                    new CliOption("part", "Voice part selector", valueName: "part"),
                    new CliOption("index", "0-based note index (repeatable; defaults to all notes if no range given)", valueName: "i", isRepeatable: true),
                    new CliOption("from-tick", "Select notes starting >= tick", valueName: "tick"),
                    new CliOption("to-tick", "Select notes starting < tick", valueName: "tick"),
                    new CliOption("lyric", "Set lyric", valueName: "text"),
                    new CliOption("pos", "Set absolute part-relative position in ticks", valueName: "tick"),
                    new CliOption("delta-pos", "Shift position by delta ticks", valueName: "ticks"),
                    new CliOption("dur", "Set note duration in ticks", valueName: "ticks"),
                    new CliOption("tone", "Set MIDI tone or note name", valueName: "tone"),
                    new CliOption("transpose", "Shift tone by semitones", valueName: "semitones"),
                    new CliOption("tuning", "Set tuning in cents", valueName: "cents"),
                    new CliOption("vibrato-length", "Set vibrato length % (0..100)", valueName: "pct"),
                    new CliOption("vibrato-depth", "Set vibrato depth in cents (5..200)", valueName: "cents"),
                    new CliOption("vibrato-period", "Set vibrato period in ms (5..500)", valueName: "ms"),
                    new CliOption("exp", "Set expression <abbr=value> (repeatable)", valueName: "abbr=val", isRepeatable: true),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);
                    var vp = CliHost.ResolveVoicePart(project, ctx.GetOption("part"));
                    var selected = SelectNotes(vp, ctx);
                    if (selected.Count == 0) {
                        throw new CliRuntimeException("No notes matched selection.");
                    }

                    await host.Dispatcher!.InvokeAsync(() => {
                        var track = project.tracks[vp.trackNo];
                        DocManager.Inst.StartUndoGroup("cli.note.edit");
                        try {
                            if (ctx.GetOption("lyric") is string newLyric) {
                                DocManager.Inst.ExecuteCmd(new ChangeNoteLyricCommand(vp, selected.ToArray(),
                                    Enumerable.Repeat(newLyric, selected.Count).ToArray()));
                            }
                            if (ctx.GetIntOption("tuning") is int newTuning) {
                                DocManager.Inst.ExecuteCmd(new ChangeNoteTuningCommand(vp, selected.ToArray(),
                                    Enumerable.Repeat(newTuning, selected.Count).ToArray()));
                            }
                            if (ctx.GetIntOption("dur") is int newDur) {
                                foreach (var n in selected) {
                                    int delta = Math.Max(15, newDur) - n.duration;
                                    if (delta != 0) DocManager.Inst.ExecuteCmd(new ResizeNoteCommand(vp, n, delta));
                                }
                            }
                            if (ctx.GetIntOption("pos") is int absPos) {
                                foreach (var n in selected) {
                                    int delta = absPos - n.position;
                                    if (delta != 0) DocManager.Inst.ExecuteCmd(new MoveNoteCommand(vp, n, delta, 0));
                                }
                            } else if (ctx.GetIntOption("delta-pos") is int dPos && dPos != 0) {
                                DocManager.Inst.ExecuteCmd(new MoveNoteCommand(vp, selected, dPos, 0));
                            }

                            if (ctx.GetOption("tone") is string toneStr) {
                                int targetTone = CliHost.ParseTone(toneStr);
                                foreach (var n in selected) {
                                    int delta = targetTone - n.tone;
                                    if (delta != 0) DocManager.Inst.ExecuteCmd(new MoveNoteCommand(vp, n, 0, delta));
                                }
                            } else if (ctx.GetIntOption("transpose") is int semis && semis != 0) {
                                DocManager.Inst.ExecuteCmd(new MoveNoteCommand(vp, selected, 0, semis));
                            }

                            if (ctx.HasOption("vibrato-length") || ctx.HasOption("vibrato-depth") || ctx.HasOption("vibrato-period")) {
                                foreach (var n in selected) {
                                    var v = n.vibrato.Clone();
                                    if (ctx.GetDoubleOption("vibrato-length") is double vl) v.length = (float)Math.Clamp(vl, 0, 100);
                                    if (ctx.GetDoubleOption("vibrato-depth") is double vd) v.depth = (float)Math.Clamp(vd, 5, 200);
                                    if (ctx.GetDoubleOption("vibrato-period") is double vpMs) v.period = (float)Math.Clamp(vpMs, 5, 500);
                                    DocManager.Inst.ExecuteCmd(new SetVibratoCommand(vp, n, v));
                                }
                            }

                            foreach (var expSpec in ctx.GetOptions("exp")) {
                                int eq = expSpec.IndexOf('=');
                                if (eq <= 0 || !float.TryParse(expSpec[(eq + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out float val)) {
                                    throw new CliUsageException($"Invalid expression spec '{expSpec}'. Expected <abbr=value>.");
                                }
                                string abbr = expSpec[..eq].Trim().ToLowerInvariant();
                                if (!track.TryGetExpDescriptor(project, abbr, out _)) {
                                    throw new CliRuntimeException($"Unknown expression '{abbr}'.");
                                }
                                DocManager.Inst.ExecuteCmd(new SetNotesSameExpressionCommand(project, track, vp, selected, abbr, val));
                            }
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath, project);
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { saved = outPath, edited = selected.Count });
                    } else {
                        ctx.Output.Success($"Edited {selected.Count} note(s) -> {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildRemove() {
            return new CliCommand(
                name: "remove",
                summary: "Remove selected notes from a voice part",
                arguments: new[] { new CliArgument("file", "Project file") },
                options: new[] {
                    new CliOption("part", "Voice part selector", valueName: "part"),
                    new CliOption("index", "0-based note index (repeatable)", valueName: "i", isRepeatable: true),
                    new CliOption("from-tick", "Select notes starting >= tick", valueName: "tick"),
                    new CliOption("to-tick", "Select notes starting < tick", valueName: "tick"),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);
                    var vp = CliHost.ResolveVoicePart(project, ctx.GetOption("part"));
                    var selected = SelectNotes(vp, ctx);
                    if (selected.Count == 0) {
                        throw new CliRuntimeException("No notes matched selection.");
                    }

                    await host.Dispatcher!.InvokeAsync(() => {
                        DocManager.Inst.StartUndoGroup("cli.note.remove");
                        try {
                            DocManager.Inst.ExecuteCmd(new RemoveNoteCommand(vp, selected, project));
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath, project);
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { saved = outPath, removed = selected.Count, remaining = vp.notes.Count });
                    } else {
                        ctx.Output.Success($"Removed {selected.Count} note(s) -> {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildLyrics() {
            return new CliCommand(
                name: "lyrics",
                summary: "Inspect, bulk-set, or regex find-and-replace note lyrics in a voice part",
                arguments: new[] { new CliArgument("file", "Project file") },
                options: new[] {
                    new CliOption("part", "Voice part selector", valueName: "part"),
                    new CliOption("replace", "Find text or regex pattern", valueName: "pattern"),
                    new CliOption("with", "Replacement text", valueName: "replacement", defaultValue: ""),
                    new CliOption("regex", "Interpret --replace as regular expression", isFlag: true),
                    new CliOption("set", "Replace all lyrics from space-separated list", valueName: "lyrics"),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    bool mutate = ctx.HasOption("replace") || ctx.HasOption("set");
                    string? outPath = mutate ? ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place")) : null;

                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);
                    var vp = CliHost.ResolveVoicePart(project, ctx.GetOption("part"));
                    var notes = vp.notes.ToList();

                    if (!mutate) {
                        var lyrics = notes.Select(n => n.lyric).ToArray();
                        if (ctx.IsJson) {
                            ctx.Output.WriteJson(new { part = vp.DisplayName, lyrics });
                        } else {
                            ctx.Output.WriteLine(string.Join(" ", lyrics));
                        }
                        return CliExitCodes.Ok;
                    }

                    int changed = await host.Dispatcher!.InvokeAsync(() => {
                        var newLyrics = notes.Select(n => n.lyric).ToArray();
                        if (ctx.GetOption("set") is string setList) {
                            var tokens = setList.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                            for (int i = 0; i < Math.Min(newLyrics.Length, tokens.Length); i++) {
                                newLyrics[i] = tokens[i];
                            }
                        } else if (ctx.GetOption("replace") is string find) {
                            string replacement = ctx.GetOption("with") ?? string.Empty;
                            bool useRegex = ctx.HasFlag("regex");
                            Regex? rx = useRegex ? new Regex(find) : null;
                            for (int i = 0; i < newLyrics.Length; i++) {
                                newLyrics[i] = rx != null
                                    ? rx.Replace(newLyrics[i], replacement)
                                    : newLyrics[i].Replace(find, replacement, StringComparison.Ordinal);
                            }
                        }

                        int count = 0;
                        for (int i = 0; i < notes.Count; i++) {
                            if (notes[i].lyric != newLyrics[i]) count++;
                        }
                        DocManager.Inst.StartUndoGroup("cli.note.lyrics");
                        try {
                            DocManager.Inst.ExecuteCmd(new ChangeNoteLyricCommand(vp, notes.ToArray(), newLyrics));
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath!, project);
                        return count;
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { saved = outPath, changed });
                    } else {
                        ctx.Output.Success($"Updated {changed} lyric(s) -> {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildCommonnote() {
            return new CliCommand(
                name: "commonnote",
                summary: "Export or import notes using OpenUtau's Commonnote JSON format",
                arguments: new[] { new CliArgument("file", "Project file") },
                options: new[] {
                    new CliOption("part", "Voice part selector", valueName: "part"),
                    new CliOption("export", "Write Commonnote JSON to file (or '-' for stdout)", valueName: "path"),
                    new CliOption("import", "Import Commonnote JSON from file (or '-' for stdin)", valueName: "path"),
                    new CliOption("at", "Insert offset tick when importing", valueName: "tick", defaultValue: "0"),
                    new CliOption("output", "Output .ustx path (for --import)", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file (for --import)", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string? exportTarget = ctx.GetOption("export");
                    string? importSource = ctx.GetOption("import");
                    if (exportTarget == null && importSource == null) {
                        throw new CliUsageException("Specify either '--export <path>' or '--import <path>'.");
                    }

                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);
                    var vp = CliHost.ResolveVoicePart(project, ctx.GetOption("part"));

                    if (exportTarget != null) {
                        string dumped = await host.Dispatcher!.InvokeAsync(() => Commonnote.Dumps(vp.notes.ToList(), project));
                        if (exportTarget == "-") {
                            ctx.Output.Out.WriteLine(dumped);
                        } else {
                            await File.WriteAllTextAsync(Path.GetFullPath(exportTarget), dumped, ct);
                            ctx.Output.Success($"Exported Commonnote JSON -> {Path.GetFullPath(exportTarget)}");
                        }
                        return CliExitCodes.Ok;
                    }

                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));
                    string json = importSource == "-"
                        ? await Console.In.ReadToEndAsync(ct)
                        : await File.ReadAllTextAsync(ctx.RequireExistingFile(importSource!, "Commonnote JSON"), ct);
                    int offsetTick = ctx.GetIntOption("at") ?? 0;

                    int count = await host.Dispatcher!.InvokeAsync(() => {
                        var imported = Commonnote.Loads(json, project);
                        foreach (var n in imported) {
                            n.position += offsetTick;
                        }
                        if (imported.Count > 0) {
                            DocManager.Inst.StartUndoGroup("cli.note.commonnote");
                            try {
                                DocManager.Inst.ExecuteCmd(new AddNoteCommand(vp, imported, project));
                            } finally {
                                DocManager.Inst.EndUndoGroup();
                            }
                        }
                        ProjectIo.SaveUstx(outPath, project);
                        return imported.Count;
                    });

                    ctx.Output.Success($"Imported {count} Commonnote note(s) -> {outPath}");
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildCurves() {
            return new CliCommand(
                name: "curves",
                summary: "Inspect, set, or clear expression curves (e.g. pitd, dyn, brec) on a voice part",
                arguments: new[] { new CliArgument("file", "Project file") },
                options: new[] {
                    new CliOption("part", "Voice part selector", valueName: "part"),
                    new CliOption("abbr", "Curve expression abbreviation (e.g. pitd, dyn)", valueName: "abbr"),
                    new CliOption("clear", "Clear the specified curve", isFlag: true),
                    new CliOption("set", "Set curve points <x1:y1,x2:y2,...>", valueName: "points"),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    bool mutate = ctx.HasFlag("clear") || ctx.HasOption("set");
                    string? outPath = mutate ? ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place")) : null;

                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);
                    var vp = CliHost.ResolveVoicePart(project, ctx.GetOption("part"));
                    string? abbr = ctx.GetOption("abbr")?.Trim().ToLowerInvariant();

                    if (!mutate) {
                        var curves = string.IsNullOrEmpty(abbr)
                            ? vp.curves
                            : vp.curves.Where(c => c.abbr == abbr).ToList();

                        if (ctx.IsJson) {
                            ctx.Output.WriteJson(curves.Select(c => new {
                                c.abbr,
                                points = c.xs.Zip(c.ys, (x, y) => new { x, y }),
                            }));
                        } else {
                            ctx.Output.WriteTable(
                                new[] { "Abbr", "Points", "MinY", "MaxY" },
                                curves.Select(c => new[] {
                                    c.abbr,
                                    c.xs.Count.ToString(CultureInfo.InvariantCulture),
                                    c.ys.Count > 0 ? c.ys.Min().ToString(CultureInfo.InvariantCulture) : "-",
                                    c.ys.Count > 0 ? c.ys.Max().ToString(CultureInfo.InvariantCulture) : "-",
                                }).ToList());
                        }
                        return CliExitCodes.Ok;
                    }

                    if (string.IsNullOrWhiteSpace(abbr)) {
                        throw new CliUsageException("Option '--abbr' is required when modifying curves.");
                    }

                    await host.Dispatcher!.InvokeAsync(() => {
                        DocManager.Inst.StartUndoGroup("cli.note.curves");
                        try {
                            if (ctx.HasFlag("clear")) {
                                DocManager.Inst.ExecuteCmd(new ClearCurveCommand(vp, abbr));
                            }
                            if (ctx.GetOption("set") is string ptsSpec) {
                                var xs = new List<int>();
                                var ys = new List<int>();
                                foreach (var pair in ptsSpec.Split(',', StringSplitOptions.RemoveEmptyEntries)) {
                                    var kv = pair.Split(':');
                                    if (kv.Length != 2 ||
                                        !int.TryParse(kv[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
                                        !int.TryParse(kv[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)) {
                                        throw new CliUsageException($"Invalid curve point '{pair}'. Expected <x:y>.");
                                    }
                                    xs.Add(x);
                                    ys.Add(y);
                                }
                                DocManager.Inst.ExecuteCmd(new PasteCurveCommand(project, vp, abbr, xs, ys));
                            }
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath!, project);
                    });

                    ctx.Output.Success($"Updated curve '{abbr}' on '{vp.DisplayName}' -> {outPath}");
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildMaskedCurves() {
            return new CliCommand(
                name: "masked-curves",
                summary: "Inspect, set, draw lines on, or clear sparse masked curves (e.g. rpit, pito)",
                arguments: new[] { new CliArgument("file", "Project file") },
                options: new[] {
                    new CliOption("part", "Voice part selector", valueName: "part"),
                    new CliOption("abbr", "Masked curve abbreviation (e.g. rpit, pito)", valueName: "abbr"),
                    new CliOption("set", "Set discrete points <x1:y1,x2:y2,...>", valueName: "points"),
                    new CliOption("line", "Draw straight line <x0:y0:x1:y1>", valueName: "x0:y0:x1:y1"),
                    new CliOption("clear", "Clear masked curve (or range when --from-tick and --to-tick are given)", isFlag: true),
                    new CliOption("from-tick", "Clear range start tick (inclusive)", valueName: "tick"),
                    new CliOption("to-tick", "Clear range end tick (inclusive)", valueName: "tick"),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    bool mutate = ctx.HasFlag("clear") || ctx.HasOption("set") || ctx.HasOption("line");
                    string? outPath = mutate ? ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place")) : null;

                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: false, ct);
                    var vp = CliHost.ResolveVoicePart(project, ctx.GetOption("part"));
                    string? abbr = ctx.GetOption("abbr")?.Trim().ToLowerInvariant();

                    if (!mutate) {
                        var curves = string.IsNullOrEmpty(abbr)
                            ? vp.maskedCurves
                            : vp.maskedCurves.Where(c => c.abbr == abbr).ToList();

                        if (ctx.IsJson) {
                            ctx.Output.WriteJson(curves.Select(c => new {
                                c.abbr,
                                runCount = c.runs.Count,
                                stepCount = c.runs.Sum(r => r.ys.Length),
                                runs = c.runs.Select(r => new { r.x, end = r.End, r.ys }),
                            }));
                        } else {
                            ctx.Output.WriteTable(
                                new[] { "Abbr", "Runs", "Steps" },
                                curves.Select(c => new[] {
                                    c.abbr,
                                    c.runs.Count.ToString(CultureInfo.InvariantCulture),
                                    c.runs.Sum(r => r.ys.Length).ToString(CultureInfo.InvariantCulture),
                                }).ToList());
                        }
                        return CliExitCodes.Ok;
                    }

                    if (string.IsNullOrWhiteSpace(abbr)) {
                        throw new CliUsageException("Option '--abbr' is required when modifying masked curves.");
                    }

                    await host.Dispatcher!.InvokeAsync(() => {
                        DocManager.Inst.StartUndoGroup("cli.note.masked-curves");
                        try {
                            if (ctx.HasFlag("clear")) {
                                int? fromTick = ctx.GetIntOption("from-tick");
                                int? toTick = ctx.GetIntOption("to-tick");
                                if (fromTick.HasValue && toTick.HasValue) {
                                    DocManager.Inst.ExecuteCmd(new ClearMaskedCurveCommand(vp, abbr, fromTick.Value, toTick.Value));
                                } else {
                                    DocManager.Inst.ExecuteCmd(new ReplaceMaskedCurveCommand(vp, abbr, new UMaskedCurve(abbr)));
                                }
                            }
                            if (ctx.GetOption("line") is string lineSpec) {
                                var parts = lineSpec.Split(':');
                                if (parts.Length != 4 ||
                                    !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x0) ||
                                    !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y0) ||
                                    !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x1) ||
                                    !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float y1)) {
                                    throw new CliUsageException($"Invalid line spec '{lineSpec}'. Expected <x0:y0:x1:y1>.");
                                }
                                DocManager.Inst.ExecuteCmd(new SetMaskedCurveCommand(vp, abbr, x0, y0, x1, y1));
                            }
                            if (ctx.GetOption("set") is string ptsSpec) {
                                var values = new List<(int x, float y)>();
                                foreach (var pair in ptsSpec.Split(',', StringSplitOptions.RemoveEmptyEntries)) {
                                    var kv = pair.Split(':');
                                    if (kv.Length != 2 ||
                                        !int.TryParse(kv[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
                                        !float.TryParse(kv[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)) {
                                        throw new CliUsageException($"Invalid masked curve point '{pair}'. Expected <x:y>.");
                                    }
                                    values.Add((x, y));
                                }
                                DocManager.Inst.ExecuteCmd(new SetMaskedCurveValuesCommand(vp, abbr, values));
                            }
                        } finally {
                            DocManager.Inst.EndUndoGroup();
                        }
                        ProjectIo.SaveUstx(outPath!, project);
                    });

                    ctx.Output.Success($"Updated masked curve '{abbr}' on '{vp.DisplayName}' -> {outPath}");
                    return CliExitCodes.Ok;
                });
        }

        public static List<UNote> SelectNotes(UVoicePart vp, CliContext ctx) {
            var all = vp.notes.ToList();
            var idxOpts = ctx.GetOptions("index");
            int? fromTick = ctx.GetIntOption("from-tick");
            int? toTick = ctx.GetIntOption("to-tick");

            if (idxOpts.Count > 0) {
                var result = new List<UNote>();
                foreach (var s in idxOpts) {
                    if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) || idx < 0 || idx >= all.Count) {
                        throw new CliUsageException($"Note index '{s}' out of range (0..{Math.Max(0, all.Count - 1)}).");
                    }
                    if (!result.Contains(all[idx])) {
                        result.Add(all[idx]);
                    }
                }
                return result;
            }

            if (fromTick.HasValue || toTick.HasValue) {
                return all.Where(n =>
                    (!fromTick.HasValue || n.position >= fromTick.Value) &&
                    (!toTick.HasValue || n.position < toTick.Value)).ToList();
            }

            return all;
        }
    }
}
