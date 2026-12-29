using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Classic;
using OpenUtau.Cli.Cli;
using OpenUtau.Cli.Runtime;
using OpenUtau.Core;
using OpenUtau.Core.DiffSinger;
using OpenUtau.Core.Format;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Cli.Commands {
    public static class ConvertCommands {
        private static readonly string[] ExportFormats = { "ustx", "ust", "mid", "midi", "vvproj", "ds" };

        public static CliCommand BuildCommand() {
            return new CliCommand(
                name: "convert",
                summary: "Convert between project formats (.ustx, .ust, .mid, .vsqx, .svp, .ufdata, .musicxml, .vvproj, .ds)",
                group: "Project & Rendering",
                arguments: new[] {
                    new CliArgument("inputs", "Input project file(s) (multiple .ust files merge as separate tracks)", isRequired: true, isVariadic: true)
                },
                options: new[] {
                    new CliOption("output", "Output file path (or base path when exporting multiple parts to .ust/.ds)", shortName: 'o', valueName: "path", isRequired: true),
                    new CliOption("to", "Target format (inferred from -o extension if omitted)", valueName: "fmt", allowedValues: ExportFormats),
                    new CliOption("part", "Voice part index or name to export (for .ust or .ds; defaults to all voice parts)", valueName: "part"),
                    new CliOption("export-pitch", "Export pitch contour in .ds output (default: true)", valueName: "bool"),
                    new CliOption("export-variance", "Export variance predictions in .ds output (default: false)", isFlag: true),
                },
                subcommands: new[] {
                    BuildDetect(),
                },
                examples: new[] {
                    "openutau-cli convert song.ust -o song.ustx",
                    "openutau-cli convert track1.ust track2.ust -o duet.ustx",
                    "openutau-cli convert song.ustx -o song.mid",
                    "openutau-cli convert song.ustx --to ds --part 0 -o part0.ds",
                    "openutau-cli convert detect unknown_file.txt"
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    var inputs = ctx.GetArgsFrom(0).ToArray();
                    string outputPath = Path.GetFullPath(ctx.GetOption("output")!);
                    string targetFormat = (ctx.GetOption("to") ?? Path.GetExtension(outputPath).TrimStart('.')).ToLowerInvariant();
                    if (targetFormat == "midi") targetFormat = "mid";
                    if (!ExportFormats.Contains(targetFormat)) {
                        throw new CliUsageException($"Unsupported target format '{targetFormat}'. Supported: {string.Join(", ", ExportFormats)}.");
                    }

                    bool needsPhonemize = targetFormat is "ust" or "ds";
                    var project = await host.LoadProjectAsync(inputs, waitPhonemize: needsPhonemize, ct);
                    var writtenFiles = new List<string>();

                    await host.Dispatcher!.InvokeAsync(() => {
                        string? dir = Path.GetDirectoryName(outputPath);
                        if (!string.IsNullOrEmpty(dir)) {
                            Directory.CreateDirectory(dir);
                        }

                        switch (targetFormat) {
                            case "ustx":
                                ProjectIo.SaveUstx(outputPath, project);
                                writtenFiles.Add(outputPath);
                                break;
                            case "mid":
                                MidiWriter.Save(outputPath, project);
                                writtenFiles.Add(outputPath);
                                break;
                            case "vvproj":
                                Vvproj.Save(outputPath, project);
                                writtenFiles.Add(outputPath);
                                break;
                            case "ust":
                            case "ds": {
                                var parts = ctx.HasOption("part")
                                    ? new List<UVoicePart> { CliHost.ResolveVoicePart(project, ctx.GetOption("part")) }
                                    : project.parts.OfType<UVoicePart>().ToList();
                                if (parts.Count == 0) {
                                    throw new CliRuntimeException("Project has no voice parts to export.");
                                }
                                var dsOpts = new DsScriptExportOptions {
                                    exportPitch = ctx.GetBoolOption("export-pitch") ?? true,
                                    exportVariance = ctx.HasFlag("export-variance"),
                                };
                                for (int i = 0; i < parts.Count; i++) {
                                    var part = parts[i];
                                    string dest = parts.Count == 1
                                        ? outputPath
                                        : BuildMultiPartPath(outputPath, part, i, targetFormat);
                                    if (targetFormat == "ust") {
                                        Ust.SavePart(project, part, dest);
                                    } else {
                                        DiffSingerScript.SavePart(project, part, dest, dsOpts);
                                    }
                                    writtenFiles.Add(dest);
                                }
                                break;
                            }
                        }
                    });

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            format = targetFormat,
                            inputs = inputs.Select(Path.GetFullPath),
                            outputs = writtenFiles,
                            tracks = project.tracks.Count,
                            parts = project.parts.Count,
                        });
                    } else {
                        foreach (var f in writtenFiles) {
                            ctx.Output.Success($"Exported ({targetFormat}): {f}");
                        }
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildDetect() {
            return new CliCommand(
                name: "detect",
                summary: "Detect the format of a project file without loading it",
                arguments: new[] {
                    new CliArgument("file", "File to inspect")
                },
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Minimal);
                    string file = ctx.RequireExistingFile(ctx.GetArg(0));
                    var fmt = Formats.DetectProjectFormat(file);
                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { file, format = fmt.ToString() });
                    } else {
                        ctx.Output.WriteLine(fmt.ToString());
                    }
                    return Task.FromResult(fmt == ProjectFormats.Unknown ? CliExitCodes.RuntimeError : CliExitCodes.Ok);
                });
        }

        private static string BuildMultiPartPath(string baseOutputPath, UVoicePart part, int index, string ext) {
            string dir = Path.GetDirectoryName(baseOutputPath) ?? ".";
            string stem = Path.GetFileNameWithoutExtension(baseOutputPath);
            string safeName = string.Concat(part.DisplayName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            return Path.Combine(dir, $"{stem}_{index:D2}_{safeName}.{ext}");
        }
    }
}
