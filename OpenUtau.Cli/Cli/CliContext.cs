using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace OpenUtau.Cli.Cli {
    public sealed class CliContext {
        public CliParseResult Parsed { get; }
        public CliCommand RootCommand { get; }
        public IReadOnlyList<CliOption> GlobalOptions { get; }
        public CliOutput Output { get; }

        public bool IsJson => HasFlag("json");
        public bool IsQuiet => HasFlag("quiet");
        public bool IsVerbose => HasFlag("verbose");
        public string? DataDir => GetOption("data-dir");
        public string? CacheDir => GetOption("cache-dir");
        public IReadOnlyList<string> SingerDirs => GetOptions("singer-dir");

        public CliContext(
            CliParseResult parsed,
            CliCommand rootCommand,
            IReadOnlyList<CliOption> globalOptions,
            CliOutput output) {
            Parsed = parsed;
            RootCommand = rootCommand;
            GlobalOptions = globalOptions;
            Output = output;
        }

        public bool HasFlag(string name) =>
            Parsed.Flags.TryGetValue(name, out bool val) && val;

        public bool HasOption(string name) =>
            Parsed.OptionValues.TryGetValue(name, out var vals) && vals.Count > 0;

        public string? GetOption(string name) =>
            Parsed.OptionValues.TryGetValue(name, out var vals) && vals.Count > 0 ? vals[^1] : null;

        public IReadOnlyList<string> GetOptions(string name) =>
            Parsed.OptionValues.TryGetValue(name, out var vals) ? vals : Array.Empty<string>();

        public int? GetIntOption(string name) {
            string? raw = GetOption(name);
            if (raw == null) return null;
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val)) {
                throw new CliUsageException($"Invalid integer '{raw}' for option '--{name}'.", Parsed.CommandPath);
            }
            return val;
        }

        public double? GetDoubleOption(string name) {
            string? raw = GetOption(name);
            if (raw == null) return null;
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double val)) {
                throw new CliUsageException($"Invalid number '{raw}' for option '--{name}'.", Parsed.CommandPath);
            }
            return val;
        }

        public bool? GetBoolOption(string name) {
            string? raw = GetOption(name);
            if (raw == null) return null;
            if (string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase) || raw == "1" || string.Equals(raw, "yes", StringComparison.OrdinalIgnoreCase)) {
                return true;
            }
            if (string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase) || raw == "0" || string.Equals(raw, "no", StringComparison.OrdinalIgnoreCase)) {
                return false;
            }
            throw new CliUsageException($"Invalid boolean '{raw}' for option '--{name}'.", Parsed.CommandPath);
        }

        public string GetArg(int index) {
            if (index < 0 || index >= Parsed.PositionalArgs.Count) {
                throw new CliUsageException($"Missing argument at position {index}.", Parsed.CommandPath);
            }
            return Parsed.PositionalArgs[index];
        }

        public string? TryGetArg(int index) =>
            index >= 0 && index < Parsed.PositionalArgs.Count ? Parsed.PositionalArgs[index] : null;

        public IReadOnlyList<string> GetArgsFrom(int startIndex) =>
            startIndex < Parsed.PositionalArgs.Count
                ? Parsed.PositionalArgs.Skip(startIndex).ToList()
                : Array.Empty<string>();

        public string RequireExistingFile(string path, string label = "Input file") {
            string full = Path.GetFullPath(path);
            if (!File.Exists(full)) {
                throw new CliRuntimeException($"{label} not found: {full}");
            }
            return full;
        }
    }
}
