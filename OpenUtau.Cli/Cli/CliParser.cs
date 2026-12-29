using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenUtau.Cli.Cli {
    public sealed class CliParseResult {
        public IReadOnlyList<CliCommand> CommandChain { get; }
        public CliCommand Command => CommandChain[^1];
        public string CommandPath => string.Join(" ", CommandChain.Skip(1).Select(c => c.Name));
        public Dictionary<string, List<string>> OptionValues { get; }
        public Dictionary<string, bool> Flags { get; }
        public List<string> PositionalArgs { get; }
        public bool HelpRequested { get; }
        public bool VersionRequested { get; }

        public CliParseResult(
            IReadOnlyList<CliCommand> commandChain,
            Dictionary<string, List<string>> optionValues,
            Dictionary<string, bool> flags,
            List<string> positionalArgs,
            bool helpRequested,
            bool versionRequested) {
            CommandChain = commandChain;
            OptionValues = optionValues;
            Flags = flags;
            PositionalArgs = positionalArgs;
            HelpRequested = helpRequested;
            VersionRequested = versionRequested;
        }
    }

    public static class CliParser {
        public static CliParseResult Parse(
            CliCommand root,
            IReadOnlyList<CliOption> globalOptions,
            string[] args) {
            var chain = new List<CliCommand> { root };
            var optionValues = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var flags = new Dictionary<string, bool>(StringComparer.Ordinal);
            var rawTail = new List<string>();
            bool stopOptions = false;
            bool helpRequested = false;
            bool versionRequested = false;

            // First pass: walk command path and collect all tokens (allows global & local options anywhere)
            int idx = 0;
            while (idx < args.Length) {
                string token = args[idx];
                if (!stopOptions && token == "--") {
                    stopOptions = true;
                    idx++;
                    while (idx < args.Length) {
                        rawTail.Add(args[idx++]);
                    }
                    break;
                }

                if (!stopOptions && IsOptionToken(token, chain[^1], globalOptions)) {
                    var currentOpts = BuildOptionMap(globalOptions, chain[^1].Options);
                    ConsumeOption(token, args, ref idx, currentOpts, optionValues, flags, ref helpRequested, ref versionRequested, chain);
                    continue;
                }

                // Try descending into a subcommand if we haven't seen positional args yet
                if (!stopOptions && rawTail.Count == 0 && chain[^1].Subcommands.Count > 0) {
                    var match = FindSubcommand(chain[^1], token);
                    if (match != null) {
                        chain.Add(match);
                        idx++;
                        continue;
                    }
                }

                rawTail.Add(token);
                idx++;
            }

            // Note: If options appeared *before* a subcommand resolved, re-validate unknown options?
            // Already validated against current command; if option belonged to parent globalOptions, it matched.
            // What if user put a subcommand option *before* subcommand? Standard CLI expects subcommand then its options,
            // while global options work anywhere.

            var leaf = chain[^1];
            string cmdPath = string.Join(" ", chain.Skip(1).Select(c => c.Name));

            if (helpRequested || versionRequested) {
                return new CliParseResult(chain, optionValues, flags, rawTail, helpRequested, versionRequested);
            }

            // If a group command has subcommands and no handler, show help or report missing subcommand
            if (leaf.Handler == null) {
                if (rawTail.Count > 0 && leaf.Subcommands.Count > 0) {
                    string suggestion = Suggest(rawTail[0], leaf.Subcommands.Select(s => s.Name));
                    string hint = string.IsNullOrEmpty(suggestion) ? "" : $" Did you mean '{suggestion}'?";
                    throw new CliUsageException($"Unknown subcommand '{rawTail[0]}' for '{(string.IsNullOrEmpty(cmdPath) ? root.Name : cmdPath)}'.{hint}", cmdPath);
                }
                return new CliParseResult(chain, optionValues, flags, rawTail, helpRequested: true, versionRequested: false);
            }

            // Apply defaults & validate required/allowed options
            var allOptions = globalOptions.Concat(leaf.Options).ToList();
            foreach (var opt in allOptions) {
                if (!opt.IsFlag) {
                    if (!optionValues.ContainsKey(opt.LongName) && opt.DefaultValue != null) {
                        optionValues[opt.LongName] = new List<string> { opt.DefaultValue };
                    }
                    if (opt.IsRequired && (!optionValues.TryGetValue(opt.LongName, out var vals) || vals.Count == 0)) {
                        throw new CliUsageException($"Missing required option '--{opt.LongName}'.", cmdPath);
                    }
                    if (opt.AllowedValues != null && optionValues.TryGetValue(opt.LongName, out var provided)) {
                        foreach (var v in provided) {
                            if (!opt.AllowedValues.Contains(v, StringComparer.OrdinalIgnoreCase)) {
                                throw new CliUsageException(
                                    $"Invalid value '{v}' for '--{opt.LongName}'. Allowed values: {string.Join(", ", opt.AllowedValues)}.",
                                    cmdPath);
                            }
                        }
                    }
                }
            }

            // Validate positional arguments
            ValidateArguments(leaf, rawTail, cmdPath);

            return new CliParseResult(chain, optionValues, flags, rawTail, helpRequested, versionRequested);
        }

        private static bool IsOptionToken(string token, CliCommand current, IReadOnlyList<CliOption> globalOptions) {
            if (token.Length <= 1 || !token.StartsWith('-')) {
                return false;
            }
            if (token.StartsWith("--")) {
                return true;
            }
            // Single-dash token: treat negative numbers (e.g. -1, -12, -3.5) as positional values
            // unless the first char after '-' is a defined short option.
            char first = token[1];
            if (char.IsDigit(first) || first == '.') {
                return FindShortOption(first, globalOptions, current.Options) != null;
            }
            return true;
        }

        private static CliOption? FindShortOption(char c, IReadOnlyList<CliOption> globalOptions, IReadOnlyList<CliOption> cmdOptions) {
            foreach (var o in cmdOptions) {
                if (o.ShortName == c) return o;
            }
            foreach (var o in globalOptions) {
                if (o.ShortName == c) return o;
            }
            return null;
        }

        private static Dictionary<string, CliOption> BuildOptionMap(IReadOnlyList<CliOption> globalOptions, IReadOnlyList<CliOption> cmdOptions) {
            var map = new Dictionary<string, CliOption>(StringComparer.Ordinal);
            foreach (var o in globalOptions) {
                map[o.LongName] = o;
            }
            foreach (var o in cmdOptions) {
                map[o.LongName] = o;
            }
            return map;
        }

        private static CliCommand? FindSubcommand(CliCommand parent, string token) {
            foreach (var sub in parent.Subcommands) {
                if (string.Equals(sub.Name, token, StringComparison.OrdinalIgnoreCase)) {
                    return sub;
                }
                foreach (var alias in sub.Aliases) {
                    if (string.Equals(alias, token, StringComparison.OrdinalIgnoreCase)) {
                        return sub;
                    }
                }
            }
            return null;
        }

        private static void ConsumeOption(
            string token,
            string[] args,
            ref int idx,
            Dictionary<string, CliOption> optMap,
            Dictionary<string, List<string>> optionValues,
            Dictionary<string, bool> flags,
            ref bool helpRequested,
            ref bool versionRequested,
            List<CliCommand> chain) {
            string cmdPath = string.Join(" ", chain.Skip(1).Select(c => c.Name));
            if (token.StartsWith("--")) {
                string body = token[2..];
                string? inlineVal = null;
                int eq = body.IndexOf('=');
                if (eq >= 0) {
                    inlineVal = body[(eq + 1)..];
                    body = body[..eq];
                }
                if (body == "help") {
                    helpRequested = true;
                    idx++;
                    return;
                }
                if (body == "version") {
                    versionRequested = true;
                    idx++;
                    return;
                }
                if (!optMap.TryGetValue(body, out var opt)) {
                    string suggestion = Suggest(body, optMap.Keys);
                    string hint = string.IsNullOrEmpty(suggestion) ? "" : $" Did you mean '--{suggestion}'?";
                    throw new CliUsageException($"Unknown option '--{body}'.{hint}", cmdPath);
                }
                if (opt.IsFlag) {
                    if (inlineVal != null) {
                        if (!bool.TryParse(inlineVal, out bool b)) {
                            throw new CliUsageException($"Invalid boolean value '{inlineVal}' for flag '--{opt.LongName}'.", cmdPath);
                        }
                        flags[opt.LongName] = b;
                    } else {
                        flags[opt.LongName] = true;
                    }
                    idx++;
                    return;
                }

                string val;
                if (inlineVal != null) {
                    val = inlineVal;
                    idx++;
                } else if (idx + 1 < args.Length) {
                    val = args[idx + 1];
                    idx += 2;
                } else {
                    throw new CliUsageException($"Option '--{opt.LongName}' requires a value.", cmdPath);
                }
                AddOptionValue(opt, val, optionValues, cmdPath);
                return;
            }

            // Short option(s): -o, -o val, -qh
            string shorts = token[1..];
            for (int s = 0; s < shorts.Length; s++) {
                char c = shorts[s];
                if (c == 'h') {
                    helpRequested = true;
                    continue;
                }
                if (c == 'V') {
                    versionRequested = true;
                    continue;
                }
                var opt = optMap.Values.FirstOrDefault(o => o.ShortName == c);
                if (opt == null) {
                    throw new CliUsageException($"Unknown option '-{c}'.", cmdPath);
                }
                if (opt.IsFlag) {
                    flags[opt.LongName] = true;
                    continue;
                }
                // Non-flag short option: remainder of token or next arg is its value
                string val;
                if (s + 1 < shorts.Length) {
                    val = shorts[(s + 1)..];
                    idx++;
                } else if (idx + 1 < args.Length) {
                    val = args[idx + 1];
                    idx += 2;
                } else {
                    throw new CliUsageException($"Option '-{c}' (--{opt.LongName}) requires a value.", cmdPath);
                }
                AddOptionValue(opt, val, optionValues, cmdPath);
                return;
            }
            idx++;
        }

        private static void AddOptionValue(
            CliOption opt,
            string val,
            Dictionary<string, List<string>> optionValues,
            string cmdPath) {
            if (!optionValues.TryGetValue(opt.LongName, out var list)) {
                list = new List<string>();
                optionValues[opt.LongName] = list;
            } else if (!opt.IsRepeatable) {
                throw new CliUsageException($"Option '--{opt.LongName}' cannot be specified more than once.", cmdPath);
            }
            list.Add(val);
        }

        private static void ValidateArguments(CliCommand leaf, List<string> positional, string cmdPath) {
            int requiredCount = leaf.Arguments.Count(a => a.IsRequired);
            if (positional.Count < requiredCount) {
                var missing = leaf.Arguments[positional.Count];
                throw new CliUsageException($"Missing required argument '<{missing.Name}>'.", cmdPath);
            }
            bool hasVariadic = leaf.Arguments.Any(a => a.IsVariadic);
            if (!hasVariadic && positional.Count > leaf.Arguments.Count) {
                throw new CliUsageException(
                    $"Unexpected argument '{positional[leaf.Arguments.Count]}' (expected at most {leaf.Arguments.Count} argument(s)).",
                    cmdPath);
            }
        }

        public static string Suggest(string input, IEnumerable<string> candidates) {
            string best = string.Empty;
            int bestDist = 3; // threshold <= 2
            foreach (var c in candidates) {
                int d = Levenshtein(input.ToLowerInvariant(), c.ToLowerInvariant());
                if (d < bestDist) {
                    bestDist = d;
                    best = c;
                }
            }
            return best;
        }

        private static int Levenshtein(string a, string b) {
            int[,] dp = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) dp[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) dp[0, j] = j;
            for (int i = 1; i <= a.Length; i++) {
                for (int j = 1; j <= b.Length; j++) {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    dp[i, j] = Math.Min(
                        Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1),
                        dp[i - 1, j - 1] + cost);
                }
            }
            return dp[a.Length, b.Length];
        }
    }
}
