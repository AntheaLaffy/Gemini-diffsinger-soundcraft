using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using NWaves.Signals;
using OpenUtau.Classic;
using OpenUtau.Cli.Cli;
using OpenUtau.Cli.Runtime;
using OpenUtau.Core;
using OpenUtau.Core.Analysis.Crepe;
using OpenUtau.Core.Format;
using OpenUtau.Core.Render;
using OpenUtau.Core.Ustx;
using OpenUtau.Core.Vogen;

namespace OpenUtau.Cli.Commands {
    public static class SingerCommands {
        private static readonly string[] SupportedAudioExts = { ".wav", ".flac", ".ogg", ".mp3", ".aiff", ".aif", ".aifc" };

        public static CliCommand BuildCommand() {
            return new CliCommand(
                name: "singer",
                summary: "Inspect, verify, install, publish, merge, and maintain voicebanks",
                group: "Assets & Tools",
                subcommands: new[] {
                    BuildList(),
                    BuildInfo(),
                    BuildOtos(),
                    BuildCheck(),
                    BuildInstall(),
                    BuildPublish(),
                    BuildRegenFrq(),
                    BuildMerge(),
                });
        }

        private static CliCommand BuildList() {
            return new CliCommand(
                name: "list",
                summary: "List all installed singers",
                options: new[] {
                    new CliOption("type", "Filter by singer type (classic, enunu, vogen, diffsinger, voicevox)", valueName: "type"),
                },
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string? typeFilter = ctx.GetOption("type");
                    var singers = SingerManager.Inst.Singers.Values
                        .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                        .Where(s => string.IsNullOrEmpty(typeFilter) ||
                                    string.Equals(s.SingerType.ToString(), typeFilter, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(singers.Select(s => new {
                            s.Id,
                            s.Name,
                            type = s.SingerType.ToString(),
                            s.Location,
                            s.DefaultPhonemizer,
                            s.Found,
                            s.Loaded,
                        }));
                    } else {
                        ctx.Output.WriteTable(
                            new[] { "ID", "Name", "Type", "DefaultPhonemizer", "Location" },
                            singers.Select(s => new[] {
                                s.Id,
                                s.Name,
                                s.SingerType.ToString(),
                                s.DefaultPhonemizer ?? "-",
                                s.Location ?? "-",
                            }).ToList());
                    }
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }

        private static CliCommand BuildInfo() {
            return new CliCommand(
                name: "info",
                summary: "Show detailed information, subbanks, and oto count for a singer",
                arguments: new[] { new CliArgument("singer", "Singer ID or name") },
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    var singer = host.ResolveSinger(ctx.GetArg(0));
                    singer.EnsureLoaded();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            singer.Id,
                            singer.Name,
                            type = singer.SingerType.ToString(),
                            singer.Location,
                            encoding = singer.TextFileEncoding?.WebName,
                            singer.Author,
                            singer.Voice,
                            singer.Web,
                            singer.Version,
                            singer.DefaultPhonemizer,
                            otoCount = singer.Otos?.Count ?? 0,
                            subbanks = singer.Subbanks?.Select(sb => new {
                                sb.Color,
                                sb.Prefix,
                                sb.Suffix,
                                toneRanges = sb.subbank.ToneRanges,
                            }),
                        });
                    } else {
                        ctx.Output.WriteKeyValues(new[] {
                            ("ID", singer.Id),
                            ("Name", singer.Name),
                            ("Type", singer.SingerType.ToString()),
                            ("Location", singer.Location ?? "-"),
                            ("Encoding", singer.TextFileEncoding?.WebName ?? "-"),
                            ("Author", string.IsNullOrEmpty(singer.Author) ? "-" : singer.Author),
                            ("Version", string.IsNullOrEmpty(singer.Version) ? "-" : singer.Version),
                            ("Default Phonemizer", singer.DefaultPhonemizer ?? "-"),
                            ("Otos", (singer.Otos?.Count ?? 0).ToString(CultureInfo.InvariantCulture)),
                            ("Subbanks", (singer.Subbanks?.Count ?? 0).ToString(CultureInfo.InvariantCulture)),
                        });
                    }
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }

        private static CliCommand BuildOtos() {
            return new CliCommand(
                name: "otos",
                summary: "Search or inspect oto.ini entries for a singer",
                arguments: new[] { new CliArgument("singer", "Singer ID or name") },
                options: new[] {
                    new CliOption("search", "Filter otos by alias or wav substring", valueName: "text"),
                    new CliOption("set", "Filter by oto set name", valueName: "set"),
                    new CliOption("limit", "Maximum rows to output (0 = unlimited)", valueName: "n", defaultValue: "100"),
                },
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    var singer = host.ResolveSinger(ctx.GetArg(0));
                    singer.EnsureLoaded();

                    string? search = ctx.GetOption("search");
                    string? setFilter = ctx.GetOption("set");
                    int limit = ctx.GetIntOption("limit") ?? 100;

                    var query = (singer.Otos ?? Enumerable.Empty<UOto>())
                        .Where(o => string.IsNullOrEmpty(setFilter) || string.Equals(o.Set, setFilter, StringComparison.OrdinalIgnoreCase))
                        .Where(o => string.IsNullOrEmpty(search) ||
                                    o.Alias.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                    (o.DisplayFile ?? "").Contains(search, StringComparison.OrdinalIgnoreCase));

                    var otos = limit > 0 ? query.Take(limit).ToList() : query.ToList();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(otos.Select(o => new {
                            o.Set,
                            o.Alias,
                            wav = o.DisplayFile,
                            o.Offset,
                            o.Consonant,
                            o.Cutoff,
                            o.Preutter,
                            o.Overlap,
                            file = o.File,
                        }));
                    } else {
                        ctx.Output.WriteTable(
                            new[] { "Set", "Alias", "Wav", "Offset", "Consonant", "Cutoff", "Preutter", "Overlap" },
                            otos.Select(o => new[] {
                                o.Set ?? "-",
                                o.Alias,
                                o.DisplayFile ?? "-",
                                o.Offset.ToString("0.##", CultureInfo.InvariantCulture),
                                o.Consonant.ToString("0.##", CultureInfo.InvariantCulture),
                                o.Cutoff.ToString("0.##", CultureInfo.InvariantCulture),
                                o.Preutter.ToString("0.##", CultureInfo.InvariantCulture),
                                o.Overlap.ToString("0.##", CultureInfo.InvariantCulture),
                            }).ToList());
                    }
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }

        private static CliCommand BuildCheck() {
            return new CliCommand(
                name: "check",
                summary: "Run VoicebankErrorChecker on a singer or voicebank directory",
                arguments: new[] { new CliArgument("target", "Installed singer ID/name or path to voicebank directory") },
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string target = ctx.GetArg(0);
                    string vbPath;
                    string basePath;
                    if (Directory.Exists(target)) {
                        vbPath = Path.GetFullPath(target);
                        basePath = Path.GetDirectoryName(vbPath) ?? vbPath;
                    } else {
                        var singer = host.ResolveSinger(target);
                        vbPath = singer.Location;
                        basePath = Path.GetDirectoryName(vbPath) ?? vbPath;
                    }

                    var checker = new VoicebankErrorChecker(vbPath, basePath);
                    checker.Check();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            path = vbPath,
                            errorCount = checker.Errors.Count,
                            infoCount = checker.Infos.Count,
                            errors = checker.Errors.Select(e => new { e.messageKey, e.strings, trace = e.trace?.ToString(), e.soundFile, exception = e.e?.Message }),
                            infos = checker.Infos.Select(e => new { e.messageKey, e.strings, trace = e.trace?.ToString(), e.soundFile }),
                        });
                    } else {
                        foreach (var err in checker.Errors) {
                            ctx.Output.Error($"{err.messageKey}: {string.Join(" ", err.strings ?? Array.Empty<string>())} {(err.trace != null ? err.trace.ToString() : err.soundFile ?? "")}");
                        }
                        foreach (var info in checker.Infos) {
                            ctx.Output.Warn($"{info.messageKey}: {string.Join(" ", info.strings ?? Array.Empty<string>())}");
                        }
                        if (checker.Errors.Count == 0) {
                            ctx.Output.Success($"Voicebank check passed ({checker.Infos.Count} info(s)).");
                        }
                    }

                    return Task.FromResult(checker.Errors.Count > 0 ? CliExitCodes.RuntimeError : CliExitCodes.Ok);
                });
        }

        private static CliCommand BuildInstall() {
            return new CliCommand(
                name: "install",
                summary: "Install a voicebank archive (.zip, .rar, .7z, .tar) or .vogeon singer",
                arguments: new[] { new CliArgument("archive", "Path to voicebank archive or .vogeon file") },
                options: new[] {
                    new CliOption("type", "Singer type for archive", valueName: "type", defaultValue: "utau",
                        allowedValues: new[] { "utau", "enunu", "diffsinger", "voicevox" }),
                    new CliOption("archive-encoding", "Archive filename encoding (e.g. shift_jis, utf-8)", valueName: "enc", defaultValue: "shift_jis"),
                    new CliOption("text-encoding", "character.txt / oto.ini encoding (e.g. shift_jis, utf-8, gbk)", valueName: "enc", defaultValue: "shift_jis"),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string archivePath = ctx.RequireExistingFile(ctx.GetArg(0), "Singer archive");

                    if (string.Equals(Path.GetExtension(archivePath), VogenSingerInstaller.FileExt, StringComparison.OrdinalIgnoreCase)) {
                        await host.Dispatcher!.InvokeAsync(() => VogenSingerInstaller.Install(archivePath));
                        await host.Dispatcher!.DrainAsync();
                        SingerManager.Inst.SearchAllSingers();
                        if (ctx.IsJson) {
                            ctx.Output.WriteJson(new { installed = archivePath, type = "vogen" });
                        } else {
                            ctx.Output.Success($"Installed Vogen singer from {archivePath}");
                        }
                        return CliExitCodes.Ok;
                    }

                    string singerType = ctx.GetOption("type") ?? "utau";
                    Encoding archiveEnc = Encoding.GetEncoding(ctx.GetOption("archive-encoding") ?? "shift_jis");
                    Encoding textEnc = Encoding.GetEncoding(ctx.GetOption("text-encoding") ?? "shift_jis");
                    string installRoot = PathManager.Inst.SingersInstallPath;

                    await Task.Run(() => {
                        var installer = new VoicebankInstaller(
                            installRoot,
                            (pct, info) => ctx.Output.Progress(pct / 100.0, info),
                            archiveEnc,
                            textEnc);
                        installer.Install(archivePath, singerType);
                    }, ct);

                    SingerManager.Inst.SearchAllSingers();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { installed = archivePath, installPath = installRoot, type = singerType });
                    } else {
                        ctx.Output.Success($"Installed voicebank to {installRoot}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildPublish() {
            return new CliCommand(
                name: "publish",
                summary: "Package a Classic/ENUNU/DiffSinger voicebank into a distributable .zip archive",
                arguments: new[] {
                    new CliArgument("singer", "Singer ID or name"),
                    new CliArgument("output", "Output .zip file path"),
                },
                options: new[] {
                    new CliOption("gitignore", "Optional .gitignore-style file specifying exclusions", valueName: "path"),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    var singer = host.ResolveSinger(ctx.GetArg(0));
                    if (singer.SingerType == USingerType.Vogen) {
                        throw new CliRuntimeException("Publishing Vogen voicebanks is not supported.");
                    }
                    string outZip = Path.GetFullPath(ctx.GetArg(1));
                    string? outDir = Path.GetDirectoryName(outZip);
                    if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

                    string? ignoreText = null;
                    if (ctx.GetOption("gitignore") is string giPath) {
                        ignoreText = await File.ReadAllTextAsync(ctx.RequireExistingFile(giPath, "Ignore file"), ct);
                    }

                    await Task.Run(() => {
                        var publisher = new VoicebankPublisher((pct, info) => ctx.Output.Progress(pct / 100.0, info), ignoreText);
                        publisher.Publish(singer, outZip);
                    }, ct);

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { singer = singer.Id, output = outZip, bytes = new FileInfo(outZip).Length });
                    } else {
                        ctx.Output.Success($"Published '{singer.Name}' -> {outZip}");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildRegenFrq() {
            return new CliCommand(
                name: "regen-frq",
                summary: "Regenerate .frq frequency files for a Classic singer's wav samples",
                arguments: new[] { new CliArgument("singer", "Classic singer ID or name (or directory path)") },
                options: new[] {
                    new CliOption("method", "F0 estimation method", valueName: "method", defaultValue: "dio",
                        allowedValues: new[] { "dio", "harvest", "pyin", "crepe" }),
                    new CliOption("threads", "Parallel worker count", valueName: "n"),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string target = ctx.GetArg(0);
                    string method = (ctx.GetOption("method") ?? "dio").ToLowerInvariant();
                    int maxThreads = ctx.GetIntOption("threads") ?? Math.Max(1, Environment.ProcessorCount / 2);

                    string[] wavFiles;
                    if (Directory.Exists(target)) {
                        wavFiles = Directory.EnumerateFiles(Path.GetFullPath(target), "*.wav", SearchOption.AllDirectories).ToArray();
                    } else {
                        var singer = host.ResolveSinger(target);
                        singer.EnsureLoaded();
                        var fromOtos = (singer.Otos ?? new List<UOto>())
                            .Select(o => o.File)
                            .Where(f => !string.IsNullOrEmpty(f) && File.Exists(f))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToArray();
                        wavFiles = fromOtos.Length > 0
                            ? fromOtos
                            : Directory.EnumerateFiles(singer.Location, "*.wav", SearchOption.AllDirectories).ToArray();
                    }

                    if (wavFiles.Length == 0) {
                        throw new CliRuntimeException("No .wav files found to process.");
                    }

                    int generated = 0;
                    double stepMs = Frq.kHopSize * 1000.0 / 44100.0;

                    await Task.Run(() => {
                        var opts = new ParallelOptions {
                            MaxDegreeOfParallelism = maxThreads,
                            CancellationToken = ct,
                        };
                        if (method == "crepe") {
                            Parallel.For(0, wavFiles.Length, opts,
                                () => new Crepe(),
                                (i, _, crepe) => {
                                    string file = wavFiles[i];
                                    string frqFile = VoicebankFiles.GetFrqFile(file);
                                    DiscreteSignal? signal;
                                    using (var ws = Wave.OpenFile(file)) {
                                        signal = Wave.GetSignal(ws.ToSampleProvider().ToMono(1, 0));
                                    }
                                    if (signal != null) {
                                        var frq = Frq.Build(signal.Samples, crepe.ComputeF0(signal, stepMs));
                                        using var stream = File.Create(frqFile);
                                        frq.Save(stream);
                                        int done = Interlocked.Increment(ref generated);
                                        ctx.Output.Progress((double)done / wavFiles.Length, Path.GetFileName(frqFile));
                                    }
                                    return crepe;
                                },
                                crepe => crepe.Dispose());
                        } else {
                            int f0Method = method switch {
                                "harvest" => 1,
                                "pyin" => 2,
                                _ => 0,
                            };
                            Parallel.ForEach(wavFiles, opts, file => {
                                string frqFile = VoicebankFiles.GetFrqFile(file);
                                float[]? samples;
                                using (var ws = Wave.OpenFile(file)) {
                                    samples = Wave.GetSamples(ws.ToSampleProvider().ToMono(1, 0));
                                }
                                if (samples != null) {
                                    var f0 = Worldline.F0(samples, 44100, stepMs, f0Method);
                                    var frq = Frq.Build(samples, f0);
                                    using var stream = File.Create(frqFile);
                                    frq.Save(stream);
                                    int done = Interlocked.Increment(ref generated);
                                    ctx.Output.Progress((double)done / wavFiles.Length, Path.GetFileName(frqFile));
                                }
                            });
                        }
                    }, ct);

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { method, totalWavs = wavFiles.Length, generated });
                    } else {
                        ctx.Output.Success($"Generated {generated} .frq file(s) using {method}.");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildMerge() {
            return new CliCommand(
                name: "merge",
                summary: "Merge a source Classic voicebank into a target Classic voicebank as subbanks/voice colors",
                arguments: new[] {
                    new CliArgument("target", "Target Classic singer ID or name"),
                    new CliArgument("source", "Source Classic singer ID or name to merge into target"),
                },
                options: new[] {
                    new CliOption("color", "Voice color name to assign to merged subbanks (defaults to auto-suffixed)", valueName: "name"),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    var targetSinger = host.ResolveSinger(ctx.GetArg(0)) as ClassicSinger
                        ?? throw new CliRuntimeException("Target singer must be a Classic voicebank.");
                    var sourceSinger = host.ResolveSinger(ctx.GetArg(1)) as ClassicSinger
                        ?? throw new CliRuntimeException("Source singer must be a Classic voicebank.");
                    if (targetSinger.Id == sourceSinger.Id) {
                        throw new CliUsageException("Target and source singers must be different.");
                    }

                    targetSinger.EnsureLoaded();
                    sourceSinger.EnsureLoaded();
                    string? forcedColor = ctx.GetOption("color");

                    var result = await Task.Run(() => MergeVoicebanksHeadless(targetSinger, sourceSinger, forcedColor), ct);
                    SingerManager.Inst.SearchAllSingers();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            target = targetSinger.Id,
                            source = sourceSinger.Id,
                            copiedAudioFiles = result.CopiedFiles,
                            convertedOtos = result.ConvertedOtos,
                            addedSubbanks = result.AddedSubbanks,
                        });
                    } else {
                        ctx.Output.Success($"Merged '{sourceSinger.Name}' into '{targetSinger.Name}' ({result.ConvertedOtos} oto.ini, {result.CopiedFiles} audio files).");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static (int ConvertedOtos, int CopiedFiles, int AddedSubbanks) MergeVoicebanksHeadless(
            ClassicSinger target, ClassicSinger source, string? forcedColor) {
            static string AutoSuffix(string name, IList<string> existing) {
                if (!existing.Contains(name)) return name;
                int i = 1;
                while (existing.Contains($"{name}_{i}")) i++;
                return $"{name}_{i}";
            }

            var existingDirs = Directory.GetFiles(target.Location)
                .Concat(Directory.GetDirectories(target.Location))
                .Select(Path.GetFileName)
                .Where(n => n != null)
                .Cast<string>()
                .ToList();

            var folderMap = new List<(string OldFolder, string NewFolder)>();
            if (File.Exists(Path.Join(source.Location, "oto.ini"))) {
                string newName = AutoSuffix(Path.GetFileName(source.Location), existingDirs);
                existingDirs.Add(newName);
                folderMap.Add((".", newName));
            }
            foreach (string dir in Directory.GetDirectories(source.Location)
                .Where(d => Directory.EnumerateFiles(d, "oto.ini", SearchOption.AllDirectories).Any())
                .Select(d => Path.GetFileName(d)!)) {
                string newName = AutoSuffix(dir, existingDirs);
                existingDirs.Add(newName);
                folderMap.Add((dir, newName));
            }

            var oldSubbanks = source.Subbanks
                .OrderByDescending(sb => sb.Prefix.Length + sb.Suffix.Length)
                .Select(sb => sb.subbank)
                .ToList();
            if (oldSubbanks.Count == 0) {
                oldSubbanks.Add(new Subbank {
                    Prefix = "",
                    Suffix = "",
                    Color = "",
                    ToneRanges = new[] { "C1-B7" },
                });
            }

            var existingSubbanks = target.Subbanks.Select(b => $"{b.Prefix},{b.Suffix}").ToList();
            var existingColors = target.Subbanks.Select(b => b.Color).Distinct().ToList();

            var newSubbanks = new List<Subbank>();
            foreach (var oldSb in oldSubbanks) {
                string key = $"{oldSb.Prefix},{oldSb.Suffix}";
                string mappedSub = AutoSuffix(key, existingSubbanks);
                existingSubbanks.Add(mappedSub);
                string mappedColor = forcedColor ?? AutoSuffix(oldSb.Color, existingColors);
                if (forcedColor == null && !existingColors.Contains(mappedColor)) {
                    existingColors.Add(mappedColor);
                }
                var parts = mappedSub.Split(',');
                newSubbanks.Add(new Subbank {
                    Prefix = parts.Length > 1 ? parts[0] : "",
                    Suffix = parts[^1],
                    Color = mappedColor,
                    ToneRanges = oldSb.ToneRanges,
                });
            }

            var otosToConvert = new List<(string From, string To)>();
            var filesToCopy = new List<(string From, string To)>();

            void AddFolder(string fromDir, string toDir) {
                if (File.Exists(Path.Join(fromDir, "oto.ini"))) {
                    Directory.CreateDirectory(toDir);
                    otosToConvert.Add((Path.Join(fromDir, "oto.ini"), Path.Join(toDir, "oto.ini")));
                    foreach (var f in Directory.GetFiles(fromDir)) {
                        if (SupportedAudioExts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)) {
                            filesToCopy.Add((f, Path.Join(toDir, Path.GetFileName(f))));
                        }
                    }
                }
            }

            foreach (var (oldFolder, newFolder) in folderMap) {
                Directory.CreateDirectory(Path.Join(target.Location, newFolder));
                if (oldFolder == ".") {
                    AddFolder(source.Location, Path.Join(target.Location, newFolder));
                } else {
                    string currentFolder = Path.Join(source.Location, oldFolder);
                    foreach (var d in Directory.EnumerateFiles(currentFolder, "oto.ini", SearchOption.AllDirectories)
                        .Select(p => Path.GetDirectoryName(p)!)) {
                        AddFolder(d, Path.Join(target.Location, newFolder, Path.GetRelativePath(currentFolder, d)));
                    }
                }
            }

            var patterns = oldSubbanks
                .Select(sb => new Regex($"^{Regex.Escape(sb.Prefix)}(.*){Regex.Escape(sb.Suffix)}$"))
                .ToList();

            foreach (var (fromOto, toOto) in otosToConvert) {
                var otoSet = VoicebankLoader.ParseOtoSet(fromOto, source.TextFileEncoding, source.UseFilenameAsAlias);
                foreach (var oto in otoSet.Otos) {
                    if (!oto.IsValid) continue;
                    for (int i = 0; i < patterns.Count; i++) {
                        var m = patterns[i].Match(oto.Alias);
                        if (m.Success) {
                            oto.Alias = newSubbanks[i].Prefix + m.Groups[1].Value + newSubbanks[i].Suffix;
                            break;
                        }
                    }
                }
                using var stream = File.Open(toOto, FileMode.Create, FileAccess.Write);
                VoicebankLoader.WriteOtoSet(otoSet, stream, target.TextFileEncoding);
            }

            foreach (var (fromFile, toFile) in filesToCopy) {
                File.Copy(fromFile, toFile, overwrite: true);
            }

            string yamlFile = Path.Combine(target.Location, "character.yaml");
            VoicebankConfig? bankConfig = null;
            if (File.Exists(yamlFile)) {
                using var stream = File.OpenRead(yamlFile);
                bankConfig = VoicebankConfig.Load(stream);
            }
            bankConfig ??= new VoicebankConfig();
            bankConfig.Subbanks = (target.Subbanks ?? new List<USubbank>())
                .Select(s => s.subbank)
                .Concat(newSubbanks)
                .ToArray();
            foreach (var sb in bankConfig.Subbanks) {
                if (sb.ToneRanges == null || sb.ToneRanges.Length == 0) {
                    sb.ToneRanges = new[] { "C1-B7" };
                }
            }
            using (var outStream = File.Open(yamlFile, FileMode.Create)) {
                bankConfig.Save(outStream);
            }

            return (otosToConvert.Count, filesToCopy.Count, newSubbanks.Count);
        }
    }
}
