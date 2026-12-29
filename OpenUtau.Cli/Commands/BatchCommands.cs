using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Classic;
using OpenUtau.Cli.Cli;
using OpenUtau.Cli.Runtime;
using OpenUtau.Core;
using OpenUtau.Core.Editing;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Cli.Commands {
    public static class BatchCommands {
        private sealed record BatchEditEntry(
            string Id,
            string Category,
            string Description,
            bool IsAsync,
            Func<CliContext, BatchEdit> Factory);

        private static readonly IReadOnlyList<BatchEditEntry> BuiltinEdits = new List<BatchEditEntry> {
            // Note edits
            new("transpose", "note", "Shift note pitch by semitones (--semitones)", false,
                ctx => new Transpose(ctx.GetIntOption("semitones") ?? throw new CliUsageException("'transpose' requires --semitones <n>."), "Transpose")),
            new("quantize", "note", "Quantize note positions & durations to grid (--ticks, default 120)", false,
                ctx => new QuantizeNotes(ctx.GetIntOption("ticks") ?? 120)),
            new("auto-legato", "note", "Extend each note's duration to meet the next note", false,
                _ => new AutoLegato()),
            new("fix-overlap", "note", "Remove simultaneous duplicates and trim overlapping notes", false,
                _ => new FixOverlap()),
            new("add-tail-note", "note", "Append tail note when gap > 120 ticks (--lyric, default '-')", false,
                ctx => { string lyr = ctx.GetOption("lyric") ?? "-"; return new AddTailNote(lyr, $"Add tail ({lyr})"); }),
            new("remove-tail-note", "note", "Remove phrase-end tail notes matching lyric (--lyric, default '-')", false,
                ctx => { string lyr = ctx.GetOption("lyric") ?? "-"; return new RemoveTailNote(lyr, $"Remove tail ({lyr})"); }),
            new("add-breath-note", "note", "Insert breath note before gaps > 120 ticks (--lyric, default 'br')", false,
                ctx => new AddBreathNote(ctx.GetOption("lyric") ?? "br")),
            new("lengthen-crossfade", "note", "Adjust preutter & overlap crossfade (--ratio, default 0.5)", false,
                ctx => new LengthenCrossfade(ctx.GetDoubleOption("ratio") ?? 0.5)),
            new("randomize-timing", "note", "Randomize note start timing", false,
                _ => new RandomizeTiming()),
            new("randomize-phoneme-offset", "note", "Randomize phoneme timing offsets", false,
                _ => new RandomizePhonemeOffset()),
            new("randomize-tuning", "note", "Randomize note tuning in cents (--max, default 15)", false,
                ctx => new RandomizeTuning(ctx.GetIntOption("max") ?? 15)),
            new("load-rendered-pitch", "note", "Load AI-rendered pitch curve from renderer into PITD/RPIT", true,
                _ => new LoadRenderedPitch()),
            new("bake-pitch", "note", "Bake PITD/vibrato pitch contour into note pitch points", false,
                _ => new BakePitch()),
            new("refresh-real-curves", "note", "Refresh renderer-predicted real curves", true,
                _ => new RefreshRealCurves()),
            new("hanzi-to-pinyin", "lyric", "Convert Chinese Hanzi lyrics to Pinyin", false,
                _ => new HanziToPinyin()),

            // Lyric edits
            new("romaji-to-hiragana", "lyric", "Convert Romaji lyrics to Hiragana", false,
                _ => new RomajiToHiragana()),
            new("hiragana-to-romaji", "lyric", "Convert Hiragana lyrics to Romaji", false,
                _ => new HiraganaToRomaji()),
            new("vcv-to-cv", "lyric", "Strip Japanese VCV vowel prefix (e.g. 'a か' -> 'か')", false,
                _ => new JapaneseVCVtoCV()),
            new("remove-tone-suffix", "lyric", "Strip pitch suffix (e.g. _C4, F#3)", false,
                _ => new RemoveToneSuffix()),
            new("remove-letter-suffix", "lyric", "Strip trailing ASCII letter suffix", false,
                _ => new RemoveLetterSuffix()),
            new("move-suffix-to-color", "lyric", "Move voice color suffix from lyric into CLR expression", false,
                _ => new MoveSuffixToVoiceColor()),
            new("add-phonetic-hints", "lyric", "Append phonetic hints using track phonemizer", false,
                _ => new AddPhoneticHints()),
            new("remove-phonetic-hint", "lyric", "Strip [hint] annotations from lyrics", false,
                _ => new RemovePhoneticHint()),
            new("dash-to-plus", "lyric", "Convert '-' continuation lyrics to '+'", false,
                _ => new DashToPlus()),
            new("dash-to-plus-tilda", "lyric", "Convert '-' continuation lyrics to '+~'", false,
                _ => new DashToPlusTilda()),
            new("insert-slur", "lyric", "Shift lyrics right and insert '+~' slur", false,
                _ => new InsertSlur()),

            // Reset edits
            new("reset-all", "reset", "Reset pitch bends, expressions, vibratos, timings, aliases, and curves", false,
                _ => new ResetAll()),
            new("reset-pitch", "reset", "Reset pitch bend points", false,
                _ => new ResetPitchBends()),
            new("reset-expressions", "reset", "Reset all note expressions and curves", false,
                _ => new ResetAllExpressions()),
            new("clear-vibratos", "reset", "Clear note vibratos (length = 0)", false,
                _ => new ClearVibratos()),
            new("reset-vibratos", "reset", "Reset vibratos to NotePresets defaults", false,
                _ => new ResetVibratos()),
            new("clear-timings", "reset", "Clear phoneme offset, preutter, and overlap overrides", false,
                _ => new ClearTimings()),
            new("reset-aliases", "reset", "Clear phoneme alias overrides", false,
                _ => new ResetAliases()),
        };

        public static CliCommand BuildCommand() {
            return new CliCommand(
                name: "batch",
                summary: "Run built-in/plugin BatchEdits and legacy UTAU plugins",
                group: "Editing",
                subcommands: new[] {
                    BuildList(),
                    BuildRun(),
                    BuildLegacyList(),
                    BuildLegacyRun(),
                });
        }

        private static CliCommand BuildList() {
            return new CliCommand(
                name: "list",
                summary: "List all built-in and external BatchEdits",
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    var external = DocManager.Inst.ExternalBatchEditTypes
                        .Where(t => t.GetConstructor(Type.EmptyTypes) != null)
                        .Select(t => {
                            var inst = (BatchEdit)Activator.CreateInstance(t)!;
                            return new { id = t.FullName ?? t.Name, category = "external", description = inst.Name, isAsync = inst.IsAsync };
                        })
                        .ToList();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            builtin = BuiltinEdits.Select(e => new { id = e.Id, category = e.Category, description = e.Description, isAsync = e.IsAsync }),
                            external,
                        });
                    } else {
                        var rows = BuiltinEdits
                            .Select(e => new[] { e.Id, e.Category, e.IsAsync ? "async" : "sync", e.Description })
                            .Concat(external.Select(e => new[] { e.id, e.category, e.isAsync ? "async" : "sync", e.description }))
                            .ToList();
                        ctx.Output.WriteTable(new[] { "ID", "Category", "Mode", "Description" }, rows);
                    }
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }

        private static CliCommand BuildRun() {
            return new CliCommand(
                name: "run",
                summary: "Apply a BatchEdit to a voice part (or all voice parts)",
                arguments: new[] {
                    new CliArgument("file", "Project file"),
                    new CliArgument("edit", "BatchEdit ID (see 'batch list')"),
                },
                options: new[] {
                    new CliOption("part", "Voice part selector (omit with --all-parts)", valueName: "part"),
                    new CliOption("all-parts", "Apply edit to every voice part in the project", isFlag: true),
                    new CliOption("index", "0-based note index (repeatable)", valueName: "i", isRepeatable: true),
                    new CliOption("from-tick", "Select notes starting >= tick", valueName: "tick"),
                    new CliOption("to-tick", "Select notes starting < tick", valueName: "tick"),
                    new CliOption("semitones", "Semitone shift for 'transpose'", valueName: "n"),
                    new CliOption("ticks", "Quantize grid in ticks for 'quantize'", valueName: "ticks"),
                    new CliOption("lyric", "Lyric argument for 'add-tail-note' / 'remove-tail-note' / 'add-breath-note'", valueName: "text"),
                    new CliOption("ratio", "Ratio for 'lengthen-crossfade'", valueName: "ratio"),
                    new CliOption("max", "Max cents for 'randomize-tuning'", valueName: "cents"),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string editId = ctx.GetArg(1);
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));

                    BatchEdit edit = ResolveBatchEdit(editId, ctx);
                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: edit.IsAsync || editId is "add-phonetic-hints" or "bake-pitch" or "lengthen-crossfade", ct);

                    List<UVoicePart> targetParts;
                    if (ctx.HasFlag("all-parts")) {
                        targetParts = project.parts.OfType<UVoicePart>().ToList();
                    } else {
                        targetParts = new List<UVoicePart> { CliHost.ResolveVoicePart(project, ctx.GetOption("part")) };
                    }
                    if (targetParts.Count == 0) {
                        throw new CliRuntimeException("No voice parts found.");
                    }

                    bool hasExplicitSelection = ctx.HasOption("index") || ctx.HasOption("from-tick") || ctx.HasOption("to-tick");

                    foreach (var vp in targetParts) {
                        var selected = hasExplicitSelection
                            ? NoteCommands.SelectNotes(vp, ctx)
                            : (editId is "hanzi-to-pinyin" or "insert-slur" ? vp.notes.ToList() : new List<UNote>());

                        if (edit.IsAsync) {
                            await Task.Run(() => edit.RunAsync(project, vp, selected, DocManager.Inst,
                                (cur, total) => ctx.Output.Progress(total > 0 ? (double)cur / total : 0, $"{editId}: {cur}/{total}"),
                                ct), ct);
                            await host.Dispatcher!.DrainAsync();
                        } else {
                            await host.Dispatcher!.InvokeAsync(() => edit.Run(project, vp, selected, DocManager.Inst));
                        }
                    }

                    await host.Dispatcher!.InvokeAsync(() => ProjectIo.SaveUstx(outPath, project));

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { saved = outPath, edit = editId, partsProcessed = targetParts.Count });
                    } else {
                        ctx.Output.Success($"Applied '{editId}' to {targetParts.Count} part(s) -> {outPath}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildLegacyList() {
            return new CliCommand(
                name: "legacy-list",
                summary: "List installed legacy UTAU plugins from Plugins directory",
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    var plugins = DocManager.Inst.Plugins ?? Array.Empty<OpenUtau.Classic.Plugin>();
                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(plugins.Select(p => new {
                            p.Name,
                            p.Executable,
                            p.AllNotes,
                            p.UseShell,
                            p.Encoding,
                            p.Shortcut,
                        }));
                    } else {
                        ctx.Output.WriteTable(
                            new[] { "Name", "AllNotes", "Encoding", "Executable" },
                            plugins.Select(p => new[] {
                                p.Name,
                                p.AllNotes ? "yes" : "no",
                                p.Encoding,
                                p.Executable,
                            }).ToList());
                    }
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }

        private static CliCommand BuildLegacyRun() {
            return new CliCommand(
                name: "legacy-run",
                summary: "Execute a legacy UTAU plugin on a voice part",
                arguments: new[] {
                    new CliArgument("file", "Project file"),
                    new CliArgument("plugin", "Legacy plugin name"),
                },
                options: new[] {
                    new CliOption("part", "Voice part selector", valueName: "part"),
                    new CliOption("output", "Output .ustx path", shortName: 'o', valueName: "path"),
                    new CliOption("in-place", "Overwrite input .ustx file", shortName: 'i', isFlag: true),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string input = ctx.GetArg(0);
                    string pluginQuery = ctx.GetArg(1);
                    string outPath = ProjectIo.ResolveSaveTarget(input, ctx.GetOption("output"), ctx.HasFlag("in-place"));

                    var plugin = (DocManager.Inst.Plugins ?? Array.Empty<OpenUtau.Classic.Plugin>())
                        .FirstOrDefault(p => string.Equals(p.Name, pluginQuery, StringComparison.OrdinalIgnoreCase) ||
                                             p.Name.Contains(pluginQuery, StringComparison.OrdinalIgnoreCase))
                        ?? throw new CliRuntimeException($"Legacy plugin '{pluginQuery}' not found.");

                    var project = await host.LoadProjectAsync(new[] { input }, waitPhonemize: true, ct);
                    var vp = CliHost.ResolveVoicePart(project, ctx.GetOption("part"));
                    var notes = vp.notes.ToList();
                    if (notes.Count == 0) {
                        throw new CliRuntimeException("Voice part contains no notes.");
                    }

                    var runner = PluginRunner.from(PathManager.Inst, DocManager.Inst);
                    await runner.Execute(project, vp, notes[0], notes[^1], plugin);
                    await host.Dispatcher!.InvokeAsync(() => ProjectIo.SaveUstx(outPath, project));

                    ctx.Output.Success($"Executed legacy plugin '{plugin.Name}' on '{vp.DisplayName}' -> {outPath}");
                    return CliExitCodes.Ok;
                });
        }

        private static BatchEdit ResolveBatchEdit(string id, CliContext ctx) {
            var entry = BuiltinEdits.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
            if (entry != null) {
                return entry.Factory(ctx);
            }

            var extType = DocManager.Inst.ExternalBatchEditTypes
                .FirstOrDefault(t => string.Equals(t.FullName, id, StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(t.Name, id, StringComparison.OrdinalIgnoreCase));
            if (extType != null) {
                return (BatchEdit)Activator.CreateInstance(extType)!;
            }

            string suggestion = CliParser.Suggest(id, BuiltinEdits.Select(e => e.Id));
            string hint = string.IsNullOrEmpty(suggestion) ? "" : $" Did you mean '{suggestion}'?";
            throw new CliUsageException($"Unknown BatchEdit '{id}'.{hint} Run 'openutau-cli batch list' to see all edits.");
        }
    }
}
