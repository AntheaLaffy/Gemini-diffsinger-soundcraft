using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.Cli.Cli;
using OpenUtau.Cli.Runtime;
using OpenUtau.Core;
using OpenUtau.Core.Util;

namespace OpenUtau.Cli.Commands {
    public static class ConfigCacheCommands {
        public static CliCommand BuildConfigCommand() {
            return new CliCommand(
                name: "config",
                summary: "Inspect or modify OpenUtau paths and preferences (prefs.json)",
                group: "Analysis & Maintenance",
                subcommands: new[] {
                    BuildConfigPaths(),
                    BuildConfigGet(),
                    BuildConfigSet(),
                    BuildConfigReset(),
                });
        }

        private static CliCommand BuildConfigPaths() {
            return new CliCommand(
                name: "paths",
                summary: "Show resolved OpenUtau directories (data, cache, singers, plugins, etc.)",
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Minimal);
                    var pm = PathManager.Inst;
                    var paths = new Dictionary<string, string> {
                        ["rootPath"] = pm.RootPath ?? "",
                        ["dataPath"] = pm.DataPath,
                        ["cachePath"] = pm.CachePath,
                        ["singersPath"] = pm.SingersPath,
                        ["singersInstallPath"] = pm.SingersInstallPath,
                        ["resamplersPath"] = pm.ResamplersPath,
                        ["wavtoolsPath"] = pm.WavtoolsPath,
                        ["dependencyPath"] = pm.DependencyPath,
                        ["pluginsPath"] = pm.PluginsPath,
                        ["dictionariesPath"] = pm.DictionariesPath,
                        ["templatesPath"] = pm.TemplatesPath,
                        ["backupsPath"] = pm.BackupsPath,
                        ["logsPath"] = pm.LogsPath,
                        ["prefsFilePath"] = pm.PrefsFilePath,
                    };

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new {
                            paths,
                            singersPaths = pm.SingersPaths,
                        });
                    } else {
                        ctx.Output.WriteKeyValues(paths.Select(kv => (kv.Key, kv.Value)));
                    }
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }

        private static CliCommand BuildConfigGet() {
            return new CliCommand(
                name: "get",
                summary: "Get one preference value or list all preferences",
                arguments: new[] { new CliArgument("key", "Preference field name (omit to show all)", isRequired: false) },
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Minimal);
                    string? key = ctx.TryGetArg(0);
                    var fields = PreferencesHelper.GetPreferenceFields();

                    if (!string.IsNullOrWhiteSpace(key)) {
                        var f = PreferencesHelper.FindField(key);
                        object? val = f.GetValue(Preferences.Default);
                        if (ctx.IsJson) {
                            ctx.Output.WriteJson(new { key = f.Name, type = f.FieldType.Name, value = val });
                        } else {
                            ctx.Output.WriteLine(PreferencesHelper.FormatValue(val));
                        }
                        return Task.FromResult(CliExitCodes.Ok);
                    }

                    if (ctx.IsJson) {
                        var dict = fields.ToDictionary(f => f.Name, f => f.GetValue(Preferences.Default));
                        ctx.Output.WriteJson(dict);
                    } else {
                        ctx.Output.WriteTable(
                            new[] { "Key", "Type", "Value" },
                            fields.Select(f => new[] {
                                f.Name,
                                f.FieldType.Name,
                                PreferencesHelper.FormatValue(f.GetValue(Preferences.Default)),
                            }).ToList());
                    }
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }

        private static CliCommand BuildConfigSet() {
            return new CliCommand(
                name: "set",
                summary: "Set a preference key in prefs.json",
                arguments: new[] {
                    new CliArgument("key", "Preference field name"),
                    new CliArgument("value", "New value (comma-separated for list/array fields)"),
                },
                handler: (ctx, ct) => {
                    using var host = CliHost.Create(ctx, InitTier.Minimal);
                    string key = ctx.GetArg(0);
                    string rawVal = ctx.GetArg(1);

                    var field = PreferencesHelper.FindField(key);
                    object? parsed = PreferencesHelper.ParseValue(field.FieldType, rawVal, field.Name);
                    field.SetValue(Preferences.Default, parsed);
                    Preferences.Save();

                    if (ctx.IsJson) {
                        ctx.Output.WriteJson(new { key = field.Name, value = parsed, saved = PathManager.Inst.PrefsFilePath });
                    } else {
                        ctx.Output.Success($"Set {field.Name} = {PreferencesHelper.FormatValue(parsed)}");
                    }
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }

        private static CliCommand BuildConfigReset() {
            return new CliCommand(
                name: "reset",
                summary: "Reset preferences to defaults",
                options: new[] {
                    new CliOption("yes", "Confirm resetting prefs.json to defaults", isFlag: true),
                },
                handler: (ctx, ct) => {
                    if (!ctx.HasFlag("yes")) {
                        throw new CliUsageException("Pass '--yes' to confirm resetting preferences.", "config reset");
                    }
                    using var host = CliHost.Create(ctx, InitTier.Minimal);
                    Preferences.Reset();
                    ctx.Output.Success($"Reset preferences at {PathManager.Inst.PrefsFilePath}");
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }

        public static CliCommand BuildCacheCommand() {
            return new CliCommand(
                name: "cache",
                summary: "Inspect or clear OpenUtau's render cache",
                group: "Analysis & Maintenance",
                subcommands: new[] {
                    new CliCommand(
                        name: "info",
                        summary: "Show render cache path and current size",
                        handler: (ctx, ct) => {
                            using var host = CliHost.Create(ctx, InitTier.Minimal);
                            string path = PathManager.Inst.CachePath;
                            string size = PathManager.Inst.GetCacheSize();
                            if (ctx.IsJson) {
                                ctx.Output.WriteJson(new { cachePath = path, size });
                            } else {
                                ctx.Output.WriteKeyValues(new[] {
                                    ("Cache Path", path),
                                    ("Cache Size", size),
                                });
                            }
                            return Task.FromResult(CliExitCodes.Ok);
                        }),
                    new CliCommand(
                        name: "clear",
                        summary: "Delete all cached files in CachePath",
                        handler: async (ctx, ct) => {
                            using var host = CliHost.Create(ctx, InitTier.Core);
                            string before = PathManager.Inst.GetCacheSize();
                            await host.Dispatcher!.InvokeAsync(() => PathManager.Inst.ClearCache());
                            string after = PathManager.Inst.GetCacheSize();
                            if (ctx.IsJson) {
                                ctx.Output.WriteJson(new { cachePath = PathManager.Inst.CachePath, sizeBefore = before, sizeAfter = after });
                            } else {
                                ctx.Output.Success($"Cleared render cache ({before} -> {after}).");
                            }
                            return CliExitCodes.Ok;
                        }),
                });
        }

        public static CliCommand BuildCompletionCommand() {
            return new CliCommand(
                name: "completion",
                summary: "Generate shell completion script (bash, zsh, fish, powershell)",
                group: "Analysis & Maintenance",
                arguments: new[] {
                    new CliArgument("shell", "Target shell: bash, zsh, fish, or powershell")
                },
                handler: (ctx, ct) => {
                    string shell = ctx.GetArg(0);
                    string script = CliCompletionGenerator.Generate(shell, ctx.RootCommand, ctx.GlobalOptions);
                    ctx.Output.Out.Write(script);
                    return Task.FromResult(CliExitCodes.Ok);
                });
        }
    }
}
