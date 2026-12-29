using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Api;
using OpenUtau.Cli.Cli;
using OpenUtau.Cli.Runtime;
using OpenUtau.Core;
using OpenUtau.Core.G2p;
using OpenUtau.Core.Js;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Cli.Commands {
    public static class PhonemizerCommands {
        private static readonly IReadOnlyDictionary<string, Func<IG2p>> BuiltinG2ps =
            new Dictionary<string, Func<IG2p>>(StringComparer.OrdinalIgnoreCase) {
                ["arpabet"] = () => new ArpabetG2p(),
                ["arpabet-plus"] = () => new ArpabetPlusG2p(),
                ["filipino"] = () => new FilipinoG2p(),
                ["french"] = () => new FrenchG2p(),
                ["french-millefeuille"] = () => new FrenchMillefeuilleG2p(),
                ["german"] = () => new GermanG2p(),
                ["german-marzipan"] = () => new GermanMarzipanG2p(),
                ["italian"] = () => new ItalianG2p(),
                ["japanese-monophone"] = () => new JapaneseMonophoneG2p(),
                ["korean"] = () => new KoreanG2p(),
                ["portuguese"] = () => new PortugueseG2p(),
                ["russian"] = () => new RussianG2p(),
                ["spanish"] = () => new SpanishG2p(),
                ["ukrainian"] = () => new UkrainianG2p(),
            };

        public static CliCommand BuildCommand() {
            return new CliCommand(
                name: "phonemizer",
                summary: "List, test phonemizers, query built-in G2P dictionaries, and manage phonemizer plugins",
                group: "Assets & Tools",
                subcommands: new[] {
                    BuildList(),
                    BuildTest(),
                    BuildG2p(),
                    BuildInstall(),
                    BuildInitJs(),
                });
        }

        private static CliCommand BuildList() {
            return new CliCommand(
                name: "list",
                summary: "List all available phonemizers (built-in, DLL plugins, and JS phonemizers)",
                options: new[] {
                    new CliOption("lang", "Filter by language code (e.g. EN, JA, ZH)", valueName: "code"),
                },
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string? lang = ctx.GetOption("lang");
                    var factories = PhonemizerFactory.GetAll()
                        .Where(f => string.IsNullOrEmpty(lang) ||
                                    string.Equals(f.language, lang, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(factories.Select(f => new {
                            id = f.type?.FullName ?? f.name,
                            f.tag,
                            f.name,
                            f.language,
                            f.author,
                        }));
                    } else {
                        ctx.Output.WriteTable(
                            new[] { "Tag", "Name", "Lang", "Author", "ID" },
                            factories.Select(f => new[] {
                                f.tag ?? "-",
                                f.name ?? "-",
                                f.language ?? "-",
                                f.author ?? "-",
                                f.type?.FullName ?? f.name ?? "-",
                            }).ToList());
                    }
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }

        private static CliCommand BuildTest() {
            return new CliCommand(
                name: "test",
                summary: "Run a phonemizer on a sequence of lyrics and print generated phonemes",
                arguments: new[] {
                    new CliArgument("phonemizer", "Phonemizer ID, tag, or name"),
                    new CliArgument("lyrics", "One or more lyrics (space-separated)", isRequired: true, isVariadic: true),
                },
                options: new[] {
                    new CliOption("singer", "Singer ID or name for oto lookup", valueName: "singer"),
                    new CliOption("tone", "Note pitch (MIDI or note name)", valueName: "tone", defaultValue: "C4"),
                    new CliOption("bpm", "Tempo BPM", valueName: "bpm", defaultValue: "120"),
                    new CliOption("dur", "Duration per note in ticks", valueName: "ticks", defaultValue: "480"),
                },
                examples: new[] {
                    "openutau-cli phonemizer test \"EN ARPA\" hello world",
                    "openutau-cli phonemizer test \"JA VCV\" --singer ja_cv か さ た",
                },
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    var factory = host.ResolvePhonemizer(ctx.GetArg(0));
                    var lyrics = ctx.GetArgsFrom(1);
                    int tone = CliHost.ParseTone(ctx.GetOption("tone") ?? "C4");
                    double bpm = ctx.GetDoubleOption("bpm") ?? 120.0;
                    int dur = Math.Max(15, ctx.GetIntOption("dur") ?? 480);

                    USinger singer;
                    if (ctx.GetOption("singer") is string sq) {
                        singer = host.ResolveSinger(sq);
                        singer.EnsureLoaded();
                    } else {
                        singer = USinger.CreateMissing("Dummy");
                    }

                    var project = Core.Format.Ustx.Create();
                    project.tempos[0].bpm = Math.Clamp(bpm, 10, 1000);
                    project.timeAxis.BuildSegments(project);
                    var track = project.tracks[0];
                    track.Singer = singer;

                    var phonemizer = factory.Create();
                    track.Phonemizer = phonemizer;

                    var noteGroups = new List<Phonemizer.Note[]>();
                    int pos = 0;
                    for (int i = 0; i < lyrics.Count; i++) {
                        string raw = lyrics[i];
                        string lyr = raw;
                        string? hint = null;
                        int lb = raw.IndexOf('[');
                        int rb = raw.LastIndexOf(']');
                        if (lb >= 0 && rb > lb) {
                            hint = raw[(lb + 1)..rb];
                            lyr = raw[..lb].Trim();
                        }
                        noteGroups.Add(new[] {
                            new Phonemizer.Note {
                                lyric = lyr,
                                phoneticHint = hint!,
                                tone = tone,
                                position = pos,
                                duration = dur,
                                phonemeAttributes = Array.Empty<Phonemizer.PhonemeAttributes>(),
                            }
                        });
                        pos += dur;
                    }

                    phonemizer.SetSinger(singer);
                    phonemizer.SetTiming(project.timeAxis);
                    phonemizer.SetUp(noteGroups.ToArray(), project, track);

                    var outputs = new List<object>();
                    var rows = new List<string[]>();
                    try {
                        for (int i = 0; i < noteGroups.Count; i++) {
                            var prev = i > 0 ? noteGroups[i - 1][0] : (Phonemizer.Note?)null;
                            var next = i + 1 < noteGroups.Count ? noteGroups[i + 1][0] : (Phonemizer.Note?)null;
                            var res = phonemizer.Process(noteGroups[i], prev, next, prev, next, Array.Empty<Phonemizer.Note>());

                            var phList = (res.phonemes ?? Array.Empty<Phonemizer.Phoneme>()).Select(p => {
                                bool hasOto = singer.Found && singer.TryGetMappedOto(p.phoneme, tone, out _);
                                return new {
                                    p.phoneme,
                                    p.position,
                                    otoFound = singer.Found ? hasOto : (bool?)null,
                                    error = p.error?.Message,
                                };
                            }).ToList();

                            outputs.Add(new {
                                noteIndex = i,
                                lyric = lyrics[i],
                                phonemes = phList,
                            });
                            rows.Add(new[] {
                                i.ToString(CultureInfo.InvariantCulture),
                                lyrics[i],
                                string.Join(" ", phList.Select(p => p.error != null ? $"!{p.phoneme}" : p.phoneme)),
                            });
                        }
                    } finally {
                        phonemizer.CleanUp();
                    }

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            phonemizer = factory.tag,
                            singer = singer.Found ? singer.Id : null,
                            results = outputs,
                        });
                    } else {
                        ctx.Output.WriteTable(new[] { "#", "Lyric", "Phonemes" }, rows);
                    }
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }

        private static CliCommand BuildG2p() {
            return new CliCommand(
                name: "g2p",
                summary: "Query one of OpenUtau's 14 built-in G2P dictionaries",
                arguments: new[] {
                    new CliArgument("pack", "G2P pack name (use --list to view all)", isRequired: false),
                    new CliArgument("words", "Words/graphemes to convert to phonemes", isRequired: false, isVariadic: true),
                },
                options: new[] {
                    new CliOption("list", "List available built-in G2P packs", isFlag: true),
                },
                examples: new[] {
                    "openutau-cli phonemizer g2p --list",
                    "openutau-cli phonemizer g2p arpabet hello world",
                },
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Minimal);
                    if (ctx.HasFlag("list")) {
                        var names = BuiltinG2ps.Keys.OrderBy(k => k).ToList();
                        if (ctx.IsJson) {
                            ctx.Output.WriteJson(names);
                        } else {
                            foreach (var n in names) ctx.Output.WriteLine(n);
                        }
                        return Task.FromResult(CliExitCodes.Ok);
                    }

                    string? packName = ctx.TryGetArg(0);
                    var words = ctx.GetArgsFrom(1);
                    if (string.IsNullOrWhiteSpace(packName) || words.Count == 0) {
                        throw new CliUsageException("Specify '<pack> <word...>' or '--list'.", "phonemizer g2p");
                    }
                    if (!BuiltinG2ps.TryGetValue(packName, out var factory)) {
                        string sug = CliParser.Suggest(packName, BuiltinG2ps.Keys);
                        string hint = string.IsNullOrEmpty(sug) ? "" : $" Did you mean '{sug}'?";
                        throw new CliUsageException($"Unknown G2P pack '{packName}'.{hint} Run 'openutau-cli phonemizer g2p --list'.");
                    }

                    var g2p = factory();
                    var results = words.Select(w => new {
                        word = w,
                        phonemes = g2p.Query(w) ?? Array.Empty<string>(),
                    }).ToList();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { pack = packName, results });
                    } else {
                        ctx.Output.WriteTable(
                            new[] { "Word", "Phonemes" },
                            results.Select(r => new[] { r.word, r.phonemes.Length > 0 ? string.Join(" ", r.phonemes) : "(none)" }).ToList());
                    }
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }

        private static CliCommand BuildInstall() {
            return new CliCommand(
                name: "install",
                summary: "Install a managed phonemizer/plugin .dll into Plugins directory",
                arguments: new[] { new CliArgument("dll", "Path to .dll file") },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string dllPath = ctx.RequireExistingFile(ctx.GetArg(0), "Phonemizer DLL");
                    await host.Dispatcher!.InvokeAsync(() => OpenUtau.Core.Api.PhonemizerInstaller.Install(dllPath));
                    await host.Dispatcher!.DrainAsync();
                    ctx.Output.Success($"Installed phonemizer DLL: {dllPath}");
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildInitJs() {
            return new CliCommand(
                name: "init-js",
                summary: "Scaffold a starter JavaScript phonemizer package in Dependencies",
                arguments: new[] { new CliArgument("id", "Package ID (e.g. my-js-phonemizer)") },
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Minimal);
                    string id = ctx.GetArg(0);
                    string createdDir = JsPhonemizerFactory.CreatePackage(id);
                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { id, path = createdDir });
                    } else {
                        ctx.Output.Success($"Scaffolded JS phonemizer package at: {createdDir}");
                    }
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }
    }
}
