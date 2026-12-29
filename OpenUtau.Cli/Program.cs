using System;
using System.Threading.Tasks;
using OpenUtau.Cli.Cli;
using OpenUtau.Cli.Commands;
using OpenUtau.Core.Util;

namespace OpenUtau.Cli {
    public static class Program {
        public static CliApp BuildApp() {
            var root = new CliCommand(
                name: "openutau-cli",
                summary: "Comprehensive headless CLI for OpenUtau project editing, conversion, synthesis, analysis, and asset management",
                examples: new[] {
                    "openutau-cli project new -o song.ustx --bpm 140",
                    "openutau-cli convert song.ust -o song.ustx",
                    "openutau-cli render song.ustx -o mix.wav",
                    "openutau-cli singer list --json",
                    "openutau-cli phonemizer test \"EN ARPA\" hello world",
                    "openutau-cli analyze f0 vocal.wav --method dio -o f0.csv",
                },
                subcommands: new[] {
                    ProjectCommands.BuildCommand(),
                    ConvertCommands.BuildCommand(),
                    RenderCommands.BuildCommand(),
                    TrackCommands.BuildCommand(),
                    PartCommands.BuildCommand(),
                    NoteCommands.BuildCommand(),
                    BatchCommands.BuildCommand(),
                    SingerCommands.BuildCommand(),
                    PhonemizerCommands.BuildCommand(),
                    PackageCommands.BuildCommand(),
                    ToolCommands.BuildCommand(),
                    AnalyzeCommands.BuildCommand(),
                    ConfigCacheCommands.BuildConfigCommand(),
                    ConfigCacheCommands.BuildCacheCommand(),
                    ConfigCacheCommands.BuildCompletionCommand(),
                });

            return new CliApp(root);
        }

        public static async Task<int> Main(string[] args) {
            try {
                var app = BuildApp();
                return await app.RunAsync(args);
            } finally {
                if (!OS.IsMacOS()) {
                    try {
                        NetMQ.NetMQConfig.Cleanup(false);
                    } catch {
                    }
                }
            }
        }
    }
}
