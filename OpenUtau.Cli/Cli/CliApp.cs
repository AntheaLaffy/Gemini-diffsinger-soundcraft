using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace OpenUtau.Cli.Cli {
    public sealed class CliApp {
        public CliCommand Root { get; }
        public IReadOnlyList<CliOption> GlobalOptions { get; }

        public CliApp(CliCommand root, IReadOnlyList<CliOption>? extraGlobalOptions = null) {
            Root = root;
            var globals = new List<CliOption> {
                new("help", "Show help information", shortName: 'h', isFlag: true),
                new("version", "Show version information", shortName: 'V', isFlag: true),
                new("json", "Output machine-readable JSON to stdout", isFlag: true),
                new("quiet", "Suppress informational output on stderr", shortName: 'q', isFlag: true),
                new("verbose", "Enable verbose diagnostic logs on stderr", shortName: 'v', isFlag: true),
                new("no-color", "Disable ANSI colors", isFlag: true),
                new("data-dir", "Override OpenUtau data directory", valueName: "dir"),
                new("cache-dir", "Override OpenUtau cache directory", valueName: "dir"),
                new("singer-dir", "Add an extra singer search directory", valueName: "dir", isRepeatable: true),
            };
            if (extraGlobalOptions != null) {
                globals.AddRange(extraGlobalOptions);
            }
            GlobalOptions = globals;
        }

        public async Task<int> RunAsync(string[] args, TextWriter? stdout = null, TextWriter? stderr = null) {
            TextWriter outWriter = stdout ?? Console.Out;
            TextWriter errWriter = stderr ?? Console.Error;

            CliParseResult parsed;
            try {
                parsed = CliParser.Parse(Root, GlobalOptions, args);
            } catch (CliUsageException ex) {
                bool errJson = Array.Exists(args, a => a == "--json");
                bool errNoColor = Array.Exists(args, a => a == "--no-color");
                var errOut = new CliOutput(errJson, quiet: false, verbose: false, errNoColor, outWriter, errWriter);
                errOut.Error(ex.Message);
                if (!errJson) {
                    string helpTarget = string.IsNullOrEmpty(ex.CommandPath)
                        ? Root.Name
                        : $"{Root.Name} {ex.CommandPath}";
                    errWriter.WriteLine($"Run '{helpTarget} --help' for usage.");
                }
                return CliExitCodes.UsageError;
            }

            bool isJson = parsed.Flags.TryGetValue("json", out bool j) && j;
            bool isQuiet = parsed.Flags.TryGetValue("quiet", out bool q) && q;
            bool isVerbose = parsed.Flags.TryGetValue("verbose", out bool v) && v;
            bool noColor = parsed.Flags.TryGetValue("no-color", out bool nc) && nc;
            var output = new CliOutput(isJson, isQuiet, isVerbose, noColor, outWriter, errWriter);

            if (parsed.VersionRequested) {
                string ver = GetVersionString();
                if (isJson) {
                    output.WriteJson(new {
                        name = Root.Name,
                        version = ver,
                        coreVersion = typeof(OpenUtau.Core.DocManager).Assembly.GetName().Version?.ToString()
                    });
                } else {
                    outWriter.WriteLine($"{Root.Name} {ver}");
                }
                return CliExitCodes.Ok;
            }

            if (parsed.HelpRequested) {
                CliHelpFormatter.WriteHelp(outWriter, parsed.CommandChain, GlobalOptions);
                return CliExitCodes.Ok;
            }

            if (parsed.Command.Handler == null) {
                CliHelpFormatter.WriteHelp(outWriter, parsed.CommandChain, GlobalOptions);
                return CliExitCodes.Ok;
            }

            using var cts = new CancellationTokenSource();
            void OnCancel(object? sender, ConsoleCancelEventArgs e) {
                e.Cancel = true;
                cts.Cancel();
            }

            Console.CancelKeyPress += OnCancel;
            try {
                var ctx = new CliContext(parsed, Root, GlobalOptions, output);
                return await parsed.Command.Handler(ctx, cts.Token);
            } catch (OperationCanceledException) {
                output.Error("Operation cancelled.");
                return CliExitCodes.Cancelled;
            } catch (CliUsageException ex) {
                output.Error(ex.Message);
                return CliExitCodes.UsageError;
            } catch (CliRuntimeException ex) {
                output.Error(ex.Message);
                if (isVerbose && ex.InnerException != null) {
                    errWriter.WriteLine(ex.InnerException.ToString());
                }
                return CliExitCodes.RuntimeError;
            } catch (Exception ex) {
                output.Error(ex.Message);
                if (isVerbose) {
                    errWriter.WriteLine(ex.ToString());
                }
                return CliExitCodes.RuntimeError;
            } finally {
                Console.CancelKeyPress -= OnCancel;
            }
        }

        public static string GetVersionString() {
            var asm = typeof(CliApp).Assembly;
            var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrEmpty(infoVer)) {
                int plus = infoVer.IndexOf('+');
                return plus > 0 ? infoVer[..plus] : infoVer;
            }
            return asm.GetName().Version?.ToString() ?? "0.1.0";
        }
    }
}
