using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OpenUtau.Cli.Cli {
    public static class CliHelpFormatter {
        public static void WriteHelp(
            TextWriter writer,
            IReadOnlyList<CliCommand> chain,
            IReadOnlyList<CliOption> globalOptions) {
            var cmd = chain[^1];
            bool isRoot = chain.Count == 1;
            string fullPath = string.Join(" ", chain.Select(c => c.Name));

            writer.WriteLine($"{fullPath} - {cmd.Summary}");
            if (!string.IsNullOrWhiteSpace(cmd.Description)) {
                writer.WriteLine();
                writer.WriteLine(cmd.Description);
            }

            writer.WriteLine();
            writer.WriteLine("USAGE:");
            writer.WriteLine($"  {BuildUsageLine(fullPath, cmd)}");

            if (cmd.Arguments.Count > 0) {
                writer.WriteLine();
                writer.WriteLine("ARGUMENTS:");
                var argRows = cmd.Arguments.Select(a => (
                    Left: FormatArg(a),
                    Right: a.Description + (a.IsRequired ? "" : " (optional)")
                )).ToList();
                WriteAligned(writer, argRows);
            }

            if (cmd.Subcommands.Count > 0) {
                if (isRoot && cmd.Subcommands.Any(s => !string.IsNullOrEmpty(s.Group))) {
                    foreach (var grp in cmd.Subcommands.GroupBy(s => s.Group ?? "COMMANDS")) {
                        writer.WriteLine();
                        writer.WriteLine($"{grp.Key.ToUpperInvariant()}:");
                        var rows = grp.Select(s => (
                            Left: s.Aliases.Count > 0 ? $"{s.Name} ({string.Join(", ", s.Aliases)})" : s.Name,
                            Right: s.Summary
                        )).ToList();
                        WriteAligned(writer, rows);
                    }
                } else {
                    writer.WriteLine();
                    writer.WriteLine("COMMANDS:");
                    var rows = cmd.Subcommands.Select(s => (
                        Left: s.Aliases.Count > 0 ? $"{s.Name} ({string.Join(", ", s.Aliases)})" : s.Name,
                        Right: s.Summary
                    )).ToList();
                    WriteAligned(writer, rows);
                }
            }

            if (cmd.Options.Count > 0) {
                writer.WriteLine();
                writer.WriteLine("OPTIONS:");
                WriteAligned(writer, cmd.Options.Select(FormatOptionRow).ToList());
            }

            writer.WriteLine();
            writer.WriteLine("GLOBAL OPTIONS:");
            WriteAligned(writer, globalOptions.Select(FormatOptionRow).ToList());

            if (cmd.Examples.Count > 0) {
                writer.WriteLine();
                writer.WriteLine("EXAMPLES:");
                foreach (var ex in cmd.Examples) {
                    writer.WriteLine($"  {ex}");
                }
            }

            if (cmd.Subcommands.Count > 0) {
                writer.WriteLine();
                writer.WriteLine($"Run '{fullPath} <command> --help' for more information on a command.");
            }
        }

        private static string BuildUsageLine(string fullPath, CliCommand cmd) {
            var sb = new StringBuilder(fullPath);
            if (cmd.Subcommands.Count > 0) {
                sb.Append(cmd.Handler != null ? " [command]" : " <command>");
            }
            if (cmd.Options.Count > 0) {
                sb.Append(" [options]");
            }
            foreach (var arg in cmd.Arguments) {
                sb.Append(' ').Append(FormatArg(arg));
            }
            return sb.ToString();
        }

        private static string FormatArg(CliArgument arg) {
            string suffix = arg.IsVariadic ? "..." : "";
            return arg.IsRequired ? $"<{arg.Name}{suffix}>" : $"[{arg.Name}{suffix}]";
        }

        private static (string Left, string Right) FormatOptionRow(CliOption opt) {
            string shortPart = opt.ShortName.HasValue ? $"-{opt.ShortName.Value}, " : "    ";
            string valPart = opt.IsFlag ? "" : $" <{opt.ValueName}>";
            string left = $"{shortPart}--{opt.LongName}{valPart}";

            var desc = new StringBuilder(opt.Description);
            if (opt.AllowedValues != null && opt.AllowedValues.Count > 0) {
                desc.Append($" [{string.Join("|", opt.AllowedValues)}]");
            }
            if (opt.DefaultValue != null) {
                desc.Append($" (default: {opt.DefaultValue})");
            }
            if (opt.IsRequired) {
                desc.Append(" (required)");
            }
            if (opt.IsRepeatable) {
                desc.Append(" (repeatable)");
            }
            return (left, desc.ToString());
        }

        private static void WriteAligned(TextWriter writer, List<(string Left, string Right)> rows) {
            if (rows.Count == 0) return;
            int width = Math.Min(Math.Max(rows.Max(r => r.Left.Length) + 2, 20), 42);
            foreach (var (left, right) in rows) {
                if (left.Length + 2 <= width) {
                    writer.WriteLine($"  {left.PadRight(width)}{right}");
                } else {
                    writer.WriteLine($"  {left}");
                    writer.WriteLine($"  {new string(' ', width)}{right}");
                }
            }
        }
    }
}
