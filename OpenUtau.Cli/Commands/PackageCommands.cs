using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Cli.Cli;
using OpenUtau.Cli.Runtime;
using OpenUtau.Core;
using OpenUtau.Core.Render;

namespace OpenUtau.Cli.Commands {
    public static class PackageCommands {
        public static CliCommand BuildCommand() {
            return new CliCommand(
                name: "package",
                summary: "List, search, install, uninstall, and check .oudep dependency packages",
                group: "Assets & Tools",
                subcommands: new[] {
                    BuildList(),
                    BuildSearch(),
                    BuildInstall(),
                    BuildUninstall(),
                    BuildCheck(),
                });
        }

        private static CliCommand BuildList() {
            return new CliCommand(
                name: "list",
                summary: "List installed .oudep dependency packages",
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Minimal);
                    var installed = await PackageManager.Inst.GetInstalledAsync();
                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(installed.Select(p => new {
                            p.id,
                            p.version,
                            p.description,
                            entrypoints = p.entrypoints?.Select(e => new { e.loader, e.path }),
                            path = PackageManager.Inst.GetInstalledPath(p.id),
                        }));
                    } else {
                        ctx.Output.WriteTable(
                            new[] { "ID", "Version", "Description", "Path" },
                            installed.Select(p => new[] {
                                p.id,
                                p.version,
                                p.description,
                                PackageManager.Inst.GetInstalledPath(p.id) ?? "-",
                            }).ToList());
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildSearch() {
            return new CliCommand(
                name: "search",
                summary: "Search the online OpenUtau package registry for .oudep packages",
                arguments: new[] { new CliArgument("query", "Optional search substring", isRequired: false) },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Minimal);
                    string? query = ctx.TryGetArg(0);
                    var all = await PackageManager.Inst.FetchRegistryAsync();
                    var filtered = string.IsNullOrWhiteSpace(query)
                        ? all
                        : all.Where(s =>
                            s.id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            s.LocalizedName().Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            s.category.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(filtered.Select(s => new {
                            s.id,
                            name = s.LocalizedName(),
                            s.category,
                            latestVersion = PackageManager.GetLatestVersionString(s.versions),
                            s.tags,
                        }));
                    } else {
                        ctx.Output.WriteTable(
                            new[] { "ID", "Name", "Category", "Latest" },
                            filtered.Select(s => new[] {
                                s.id,
                                s.LocalizedName(),
                                s.category,
                                PackageManager.GetLatestVersionString(s.versions),
                            }).ToList());
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildInstall() {
            return new CliCommand(
                name: "install",
                summary: "Install a .oudep package from a local file or by registry ID",
                arguments: new[] { new CliArgument("source", "Path to local .oudep file or registry package ID") },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string source = ctx.GetArg(0);
                    if (File.Exists(source)) {
                        string full = Path.GetFullPath(source);
                        await PackageManager.Inst.InstallFromFileAsync(full);
                        await host.Dispatcher!.DrainAsync();
                        if (ctx.IsJson) {
                            ctx.Output.WriteJson(new { installedFrom = full });
                        } else {
                            ctx.Output.Success($"Installed package from file: {full}");
                        }
                        return CliExitCodes.Ok;
                    }

                    var all = await PackageManager.Inst.FetchRegistryAsync();
                    var match = all.FirstOrDefault(s => string.Equals(s.id, source, StringComparison.OrdinalIgnoreCase))
                        ?? throw new CliRuntimeException($"Package '{source}' not found in registry or on disk.");

                    int lastPct = -1;
                    var progress = new Progress<int>(pct => {
                        if (pct != lastPct) {
                            lastPct = pct;
                            ctx.Output.Progress(pct / 100.0, $"Downloading {match.id}...");
                        }
                    });
                    await PackageManager.Inst.InstallAsync(match, progress);
                    await host.Dispatcher!.DrainAsync();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { installed = match.id, version = PackageManager.GetLatestVersionString(match.versions) });
                    } else {
                        ctx.Output.Success($"Installed package '{match.id}'.");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildUninstall() {
            return new CliCommand(
                name: "uninstall",
                summary: "Uninstall an installed .oudep package by ID",
                arguments: new[] { new CliArgument("id", "Package ID") },
                handler: async (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Core);
                    string id = ctx.GetArg(0);
                    if (PackageManager.Inst.GetInstalledPath(id) == null) {
                        throw new CliRuntimeException($"Package '{id}' is not installed.");
                    }
                    await PackageManager.Inst.UninstallAsync(id);
                    await host.Dispatcher!.DrainAsync();
                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { uninstalled = id });
                    } else {
                        ctx.Output.Success($"Uninstalled package '{id}'.");
                    }
                    return CliExitCodes.Ok;
                });
        }

        private static CliCommand BuildCheck() {
            return new CliCommand(
                name: "check",
                summary: "Check required .oudep packages for a project file or a renderer/resampler",
                arguments: new[] { new CliArgument("target", "Project file path (optional if --renderer is used)", isRequired: false) },
                options: new[] {
                    new CliOption("renderer", "Renderer ID (e.g. WORLDLINE-R1.1, WORLDLINE-R2, CLASSIC)", valueName: "id"),
                    new CliOption("resampler", "Resampler name (e.g. hifisampler)", valueName: "name"),
                },
                handler: async (ctx, ct) => {
                    string? target = ctx.TryGetArg(0);
                    string? renderer = ctx.GetOption("renderer");
                    string? resampler = ctx.GetOption("resampler");
                    if (target == null && renderer == null && resampler == null) {
                        throw new CliUsageException("Provide a project file or '--renderer' / '--resampler'.", "package check");
                    }

                    using var host = CliHost.Create(ctx, target != null ? InitTier.Core : InitTier.Minimal);
                    var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    if (target != null) {
                        var project = await host.LoadProjectAsync(new[] { target }, waitPhonemize: false, ct);
                        foreach (var track in project.tracks) {
                            foreach (var pkg in PackageRequirements.For(track.RendererSettings)) {
                                required.Add(pkg);
                            }
                        }
                    } else {
                        var settings = new Core.Ustx.URenderSettings {
                            renderer = renderer ?? Renderers.CLASSIC,
                            resampler = resampler ?? string.Empty,
                        };
                        foreach (var pkg in PackageRequirements.For(settings)) {
                            required.Add(pkg);
                        }
                    }

                    var status = required.OrderBy(id => id).Select(id => new {
                        id,
                        installed = PackageManager.Inst.GetInstalledPath(id) != null,
                        path = PackageManager.Inst.GetInstalledPath(id),
                        installable = PackageRequirements.Installable.Contains(id),
                    }).ToList();

                    bool allOk = status.All(s => s.installed);
                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { satisfied = allOk, packages = status });
                    } else if (status.Count == 0) {
                        ctx.Output.Success("No extra .oudep packages required.");
                    } else {
                        ctx.Output.WriteTable(
                            new[] { "Package", "Installed", "Path" },
                            status.Select(s => new[] { s.id, s.installed ? "yes" : "NO", s.path ?? "-" }).ToList());
                    }
                    return allOk ? CliExitCodes.Ok : CliExitCodes.RuntimeError;
                });
        }
    }
}
