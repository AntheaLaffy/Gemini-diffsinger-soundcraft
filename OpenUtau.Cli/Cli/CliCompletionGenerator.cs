using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OpenUtau.Cli.Cli {
    public static class CliCompletionGenerator {
        public static string Generate(string shell, CliCommand root, IReadOnlyList<CliOption> globalOptions) {
            return shell.ToLowerInvariant() switch {
                "bash" => GenerateBash(root, globalOptions),
                "zsh" => GenerateZsh(root, globalOptions),
                "fish" => GenerateFish(root, globalOptions),
                "powershell" or "pwsh" => GeneratePowerShell(root, globalOptions),
                _ => throw new CliUsageException($"Unsupported shell '{shell}'. Supported: bash, zsh, fish, powershell.")
            };
        }

        private static string GenerateBash(CliCommand root, IReadOnlyList<CliOption> globalOptions) {
            var sb = new StringBuilder();
            string bin = root.Name;
            sb.AppendLine($"# Bash completion for {bin}");
            sb.AppendLine("_openutau_cli_complete() {");
            sb.AppendLine("    local cur prev words cword");
            sb.AppendLine("    cur=\"${COMP_WORDS[COMP_CWORD]}\"");
            sb.AppendLine("    local path=\"\"");
            sb.AppendLine("    local i=1");
            sb.AppendLine("    while [[ $i -lt $COMP_CWORD ]]; do");
            sb.AppendLine("        local w=\"${COMP_WORDS[$i]}\"");
            sb.AppendLine("        if [[ \"$w\" != -* ]]; then");
            sb.AppendLine("            if [[ -z \"$path\" ]]; then path=\"$w\"; else path=\"$path:$w\"; fi");
            sb.AppendLine("        fi");
            sb.AppendLine("        ((i++))");
            sb.AppendLine("    done");
            sb.AppendLine("    case \"$path\" in");
            EmitBashCases(sb, root, "", globalOptions);
            sb.AppendLine("        *)");
            sb.AppendLine($"            COMPREPLY=( $(compgen -W \"{string.Join(" ", FormatOptionNames(globalOptions))}\" -- \"$cur\") )");
            sb.AppendLine("            ;;");
            sb.AppendLine("    esac");
            sb.AppendLine("}");
            sb.AppendLine($"complete -o default -F _openutau_cli_complete {bin}");
            return sb.ToString();
        }

        private static void EmitBashCases(StringBuilder sb, CliCommand cmd, string path, IReadOnlyList<CliOption> globalOptions) {
            var words = cmd.Subcommands.Select(s => s.Name)
                .Concat(FormatOptionNames(cmd.Options))
                .Concat(FormatOptionNames(globalOptions))
                .Distinct();
            sb.AppendLine($"        \"{path}\")");
            sb.AppendLine($"            COMPREPLY=( $(compgen -W \"{string.Join(" ", words)}\" -- \"$cur\") )");
            sb.AppendLine("            ;;");
            foreach (var sub in cmd.Subcommands) {
                string subPath = string.IsNullOrEmpty(path) ? sub.Name : $"{path}:{sub.Name}";
                EmitBashCases(sb, sub, subPath, globalOptions);
            }
        }

        private static string GenerateZsh(CliCommand root, IReadOnlyList<CliOption> globalOptions) {
            var sb = new StringBuilder();
            string bin = root.Name;
            sb.AppendLine($"#compdef {bin}");
            sb.AppendLine();
            sb.AppendLine($"_{bin.Replace('-', '_')}() {{");
            sb.AppendLine("    local -a commands");
            sb.AppendLine("    commands=(");
            foreach (var sub in root.Subcommands) {
                sb.AppendLine($"        '{sub.Name}:{EscapeSingle(sub.Summary)}'");
            }
            sb.AppendLine("    )");
            sb.AppendLine("    _arguments -C \\");
            foreach (var opt in globalOptions) {
                sb.AppendLine($"        '--{opt.LongName}[{EscapeSingle(opt.Description)}]' \\");
            }
            sb.AppendLine("        '1: :->cmds' \\");
            sb.AppendLine("        '*::arg:->args'");
            sb.AppendLine("    case \"$state\" in");
            sb.AppendLine("        cmds)");
            sb.AppendLine("            _describe 'command' commands");
            sb.AppendLine("            ;;");
            sb.AppendLine("        args)");
            sb.AppendLine("            case \"$line[1]\" in");
            foreach (var sub in root.Subcommands) {
                var subWords = sub.Subcommands.Select(s => $"'{s.Name}:{EscapeSingle(s.Summary)}'").ToList();
                sb.AppendLine($"                {sub.Name})");
                if (subWords.Count > 0) {
                    sb.AppendLine($"                    local -a subcmds; subcmds=({string.Join(" ", subWords)})");
                    sb.AppendLine("                    _describe 'subcommand' subcmds");
                }
                sb.AppendLine("                    ;;");
            }
            sb.AppendLine("            esac");
            sb.AppendLine("            ;;");
            sb.AppendLine("    esac");
            sb.AppendLine("}");
            sb.AppendLine($"compdef _{bin.Replace('-', '_')} {bin}");
            return sb.ToString();
        }

        private static string GenerateFish(CliCommand root, IReadOnlyList<CliOption> globalOptions) {
            var sb = new StringBuilder();
            string bin = root.Name;
            sb.AppendLine($"# Fish completion for {bin}");
            foreach (var opt in globalOptions) {
                EmitFishOption(sb, bin, null, opt);
            }
            foreach (var sub in root.Subcommands) {
                sb.AppendLine($"complete -c {bin} -n '__fish_use_subcommand' -a '{sub.Name}' -d '{EscapeSingle(sub.Summary)}'");
                foreach (var opt in sub.Options) {
                    EmitFishOption(sb, bin, $"__fish_seen_subcommand_from {sub.Name}", opt);
                }
                foreach (var child in sub.Subcommands) {
                    sb.AppendLine($"complete -c {bin} -n '__fish_seen_subcommand_from {sub.Name}; and not __fish_seen_subcommand_from {string.Join(" ", sub.Subcommands.Select(c => c.Name))}' -a '{child.Name}' -d '{EscapeSingle(child.Summary)}'");
                    foreach (var opt in child.Options) {
                        EmitFishOption(sb, bin, $"__fish_seen_subcommand_from {sub.Name}; and __fish_seen_subcommand_from {child.Name}", opt);
                    }
                }
            }
            return sb.ToString();
        }

        private static void EmitFishOption(StringBuilder sb, string bin, string? cond, CliOption opt) {
            sb.Append($"complete -c {bin}");
            if (!string.IsNullOrEmpty(cond)) {
                sb.Append($" -n '{cond}'");
            }
            if (opt.ShortName.HasValue) {
                sb.Append($" -s {opt.ShortName.Value}");
            }
            sb.Append($" -l {opt.LongName}");
            if (!opt.IsFlag) {
                sb.Append(" -r");
            }
            sb.AppendLine($" -d '{EscapeSingle(opt.Description)}'");
        }

        private static string GeneratePowerShell(CliCommand root, IReadOnlyList<CliOption> globalOptions) {
            var sb = new StringBuilder();
            string bin = root.Name;
            var topCmds = string.Join(", ", root.Subcommands.Select(s => $"'{s.Name}'"));
            var globalFlags = string.Join(", ", FormatOptionNames(globalOptions).Select(o => $"'{o}'"));
            sb.AppendLine($"# PowerShell completion for {bin}");
            sb.AppendLine($"Register-ArgumentCompleter -Native -CommandName '{bin}' -ScriptBlock {{");
            sb.AppendLine("    param($wordToComplete, $commandAst, $cursorPosition)");
            sb.AppendLine($"    $topCommands = @({topCmds})");
            sb.AppendLine($"    $globalOptions = @({globalFlags})");
            sb.AppendLine("    $tokens = $commandAst.CommandElements | ForEach-Object { $_.ToString() }");
            sb.AppendLine("    $subMap = @{");
            foreach (var sub in root.Subcommands) {
                var words = sub.Subcommands.Select(c => c.Name)
                    .Concat(FormatOptionNames(sub.Options))
                    .Select(w => $"'{w}'");
                sb.AppendLine($"        '{sub.Name}' = @({string.Join(", ", words)})");
            }
            sb.AppendLine("    }");
            sb.AppendLine("    $candidates = $topCommands + $globalOptions");
            sb.AppendLine("    if ($tokens.Count -ge 2 -and $subMap.ContainsKey($tokens[1])) {");
            sb.AppendLine("        $candidates = $subMap[$tokens[1]] + $globalOptions");
            sb.AppendLine("    }");
            sb.AppendLine("    $candidates | Where-Object { $_ -like \"$wordToComplete*\" } | ForEach-Object {");
            sb.AppendLine("        [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_)");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static IEnumerable<string> FormatOptionNames(IEnumerable<CliOption> options) {
            foreach (var o in options) {
                yield return $"--{o.LongName}";
                if (o.ShortName.HasValue) {
                    yield return $"-{o.ShortName.Value}";
                }
            }
        }

        private static string EscapeSingle(string s) => s.Replace("'", "'\\''");
    }
}
