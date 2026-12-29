using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Classic;
using OpenUtau.Classic;
using OpenUtau.Cli.Cli;
using OpenUtau.Cli.Runtime;
using OpenUtau.Core;
using OpenUtau.Core.Format;
using OpenUtau.Core.Render;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Cli.Commands {
    public static class ToolCommands {
        public static CliCommand BuildCommand() {
            return new CliCommand(
                name: "tool",
                summary: "Inspect renderers, resamplers, and wavtools, or install classic executables",
                group: "Assets & Tools",
                subcommands: new[] {
                    BuildList(),
                    BuildInspect(),
                    BuildInstall(),
                });
        }

        private static CliCommand BuildList() {
            return new CliCommand(
                name: "list",
                summary: "List supported renderers, installed resamplers, and wavtools",
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Tools);
                    var renderersByType = Enum.GetValues<USingerType>()
                        .ToDictionary(
                            st => st.ToString(),
                            st => Renderers.GetSupportedRenderers(st));

                    var resamplers = ToolsManager.Inst.Resamplers.Select(r => new {
                        name = r.ToString() ?? r.GetType().Name,
                        filePath = r.FilePath,
                        noWrapperScript = r.NoWrapperScript,
                    }).ToList();

                    var wavtools = ToolsManager.Inst.Wavtools.Select(w => new {
                        name = w.ToString() ?? w.GetType().Name,
                        type = w.GetType().Name,
                    }).ToList();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            renderers = renderersByType,
                            resamplers,
                            wavtools,
                        });
                    } else {
                        ctx.Output.WriteLine("Renderers by SingerType:");
                        foreach (var kv in renderersByType) {
                            ctx.Output.WriteLine($"  {kv.Key}: {(kv.Value.Length > 0 ? string.Join(", ", kv.Value) : "(none)")}");
                        }
                        ctx.Output.WriteLine();
                        ctx.Output.WriteTable(
                            new[] { "Resampler", "Path" },
                            resamplers.Select(r => new[] { r.name, r.filePath ?? "(builtin)" }).ToList());
                        ctx.Output.WriteLine();
                        ctx.Output.WriteTable(
                            new[] { "Wavtool", "Type" },
                            wavtools.Select(w => new[] { w.name, w.type }).ToList());
                    }
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }

        private static CliCommand BuildInspect() {
            return new CliCommand(
                name: "inspect",
                summary: "Inspect a renderer's capabilities, suggested expressions, resampler manifest, and package requirements",
                arguments: new[] { new CliArgument("renderer", "Renderer ID (e.g. WORLDLINE-R, WORLDLINE-R1.1, WORLDLINE-R2, CLASSIC, DIFFSINGER, ENUNU, VOGEN, VOICEVOX)") },
                options: new[] {
                    new CliOption("singer", "Optional singer ID or name for singer-specific suggested expressions (e.g. DiffSinger/ENUNU)", valueName: "singer"),
                    new CliOption("resampler", "Classic resampler name (for manifest inspection)", valueName: "name"),
                    new CliOption("wavtool", "Classic wavtool name", valueName: "name"),
                },
                handler: (ctx, ct) => {
                    string rendererId = ctx.GetArg(0);
                    string? singerQuery = ctx.GetOption("singer");
                    using var host = CliHost.Create(ctx, singerQuery != null ? InitTier.Core : InitTier.Tools);

                    var renderer = Renderers.CreateRenderer(rendererId)
                        ?? throw new CliUsageException($"Unknown renderer '{rendererId}'. Run 'openutau-cli tool list' to see supported renderers.", "tool inspect");

                    USinger singer = singerQuery != null
                        ? host.ResolveSinger(singerQuery)
                        : USinger.CreateMissing("Dummy");
                    if (singerQuery != null) {
                        singer.EnsureLoaded();
                    }

                    var settings = new URenderSettings {
                        renderer = rendererId,
                        resampler = ctx.GetOption("resampler") ?? string.Empty,
                        wavtool = ctx.GetOption("wavtool") ?? string.Empty,
                    };

                    IResampler? resampler = null;
                    if (string.Equals(rendererId, Renderers.CLASSIC, StringComparison.OrdinalIgnoreCase)) {
                        resampler = ToolsManager.Inst.GetResampler(settings.resampler);
                    }

                    UExpressionDescriptor[] suggested;
                    try {
                        suggested = renderer.GetSuggestedExpressions(singer, settings) ?? Array.Empty<UExpressionDescriptor>();
                    } catch {
                        suggested = Array.Empty<UExpressionDescriptor>();
                    }

                    var baseProject = Ustx.Create();
                    var supportedBuiltins = baseProject.expressions.Values
                        .Where(d => renderer.SupportsExpression(d))
                        .OrderBy(d => d.abbr)
                        .ToList();

                    var manifestExps = resampler?.Manifest?.expressions?.Values
                        .OrderBy(d => d.abbr)
                        .ToList() ?? new List<UExpressionDescriptor>();

                    var requiredPackages = PackageRequirements.For(settings)
                        .Select(id => new {
                            id,
                            installed = PackageManager.Inst.GetInstalledPath(id) != null,
                        })
                        .ToList();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            renderer = renderer.ToString(),
                            singerType = renderer.SingerType.ToString(),
                            singer = singerQuery != null ? singer.Id : null,
                            resampler = resampler?.ToString(),
                            expressionFilter = resampler?.Manifest?.expressionFilter,
                            supportsRenderPitch = renderer.SupportsRenderPitch,
                            supportsRealCurve = renderer.SupportsRealCurve,
                            supportsPhonemeEnvelope = renderer.SupportsPhonemeEnvelope,
                            expressionGraphSlot = renderer.ExpressionGraphSlot,
                            requiredPackages,
                            suggestedExpressions = suggested.Select(DescribeExpression),
                            manifestExpressions = manifestExps.Select(DescribeExpression),
                            supportedBuiltinExpressions = supportedBuiltins.Select(d => d.abbr),
                        });
                    } else {
                        ctx.Output.WriteKeyValues(new[] {
                            ("Renderer", renderer.ToString() ?? rendererId),
                            ("Singer Type", renderer.SingerType.ToString()),
                            ("Render Pitch", renderer.SupportsRenderPitch ? "yes" : "no"),
                            ("Real Curves", renderer.SupportsRealCurve ? "yes" : "no"),
                            ("Phoneme Envelope", renderer.SupportsPhonemeEnvelope ? "yes" : "no"),
                            ("Graph Slot", renderer.ExpressionGraphSlot),
                            ("Required Packages", requiredPackages.Count == 0 ? "(none)" : string.Join(", ", requiredPackages.Select(p => $"{p.id}({(p.installed ? "ok" : "MISSING")})"))),
                            ("Supported Builtins", string.Join(", ", supportedBuiltins.Select(d => d.abbr))),
                        });
                        if (suggested.Length > 0) {
                            ctx.Output.WriteLine();
                            ctx.Output.WriteLine("Suggested Expressions:");
                            ctx.Output.WriteTable(
                                new[] { "Abbr", "Name", "Type", "Range", "Default", "Flag" },
                                suggested.Select(d => new[] {
                                    d.abbr,
                                    d.name,
                                    d.type.ToString(),
                                    $"{d.min}..{d.max}",
                                    d.defaultValue.ToString("0.##", CultureInfo.InvariantCulture),
                                    d.isFlag ? d.flag : "-",
                                }).ToList());
                        }
                        if (manifestExps.Count > 0) {
                            ctx.Output.WriteLine();
                            ctx.Output.WriteLine("Resampler Manifest Expressions:");
                            ctx.Output.WriteTable(
                                new[] { "Abbr", "Name", "Range", "Default", "Flag" },
                                manifestExps.Select(d => new[] {
                                    d.abbr,
                                    d.name,
                                    $"{d.min}..{d.max}",
                                    d.defaultValue.ToString("0.##", CultureInfo.InvariantCulture),
                                    d.isFlag ? d.flag : "-",
                                }).ToList());
                        }
                    }
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }

        private static object DescribeExpression(UExpressionDescriptor d) => new {
            d.abbr,
            d.name,
            type = d.type.ToString(),
            d.min,
            d.max,
            d.defaultValue,
            d.isFlag,
            d.flag,
            d.options,
        };

        private static CliCommand BuildInstall() {
            return new CliCommand(
                name: "install",
                summary: "Install a classic resampler or wavtool executable",
                arguments: new[] { new CliArgument("executable", "Path to resampler/wavtool executable or script") },
                options: new[] {
                    new CliOption("type", "Tool type", valueName: "type", isRequired: true, allowedValues: new[] { "resampler", "wavtool" }),
                },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string exePath = ctx.RequireExistingFile(ctx.GetArg(0), "Tool executable");
                    string typeStr = ctx.GetOption("type")!.ToLowerInvariant();
                    ExeType exeType = typeStr == "wavtool" ? ExeType.wavtool : ExeType.resampler;

                    await host.Dispatcher!.InvokeAsync(() => ExeInstaller.Install(exePath, exeType));
                    await host.Dispatcher!.DrainAsync();
                    ToolsManager.Inst.Initialize();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { installed = Path.GetFileName(exePath), type = typeStr });
                    } else {
                        ctx.Output.Success($"Installed {typeStr}: {Path.GetFileName(exePath)}");
                    }
                    return CliExitCodes.Ok;
                });
        }
    }
}
