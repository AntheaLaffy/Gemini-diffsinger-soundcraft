using System;
using System.IO;
using System.Threading.Tasks;
using OpenUtau.Cli.Cli;
using Xunit;

namespace OpenUtau.Cli.Test {
    public class CliParserTests {
        [Fact]
        public void Parse_SupportsGlobalOptionsAnywhereAndInlineValues() {
            var app = Program.BuildApp();
            var parsed = CliParser.Parse(app.Root, app.GlobalOptions, new[] {
                "--json", "project", "info", "--data-dir=/tmp/ou-data", "--singer-dir", "/s1", "--singer-dir", "/s2", "song.ustx", "-q"
            });

            Assert.Equal("project info", parsed.CommandPath);
            Assert.True(parsed.Flags["json"]);
            Assert.True(parsed.Flags["quiet"]);
            Assert.Equal(new[] { "/tmp/ou-data" }, parsed.OptionValues["data-dir"]);
            Assert.Equal(new[] { "/s1", "/s2" }, parsed.OptionValues["singer-dir"]);
            Assert.Equal(new[] { "song.ustx" }, parsed.PositionalArgs);
        }

        [Fact]
        public void Parse_TreatsNegativeNumbersAsOptionValuesOrPositionalArgs() {
            var app = Program.BuildApp();
            var parsed = CliParser.Parse(app.Root, app.GlobalOptions, new[] {
                "batch", "run", "song.ustx", "transpose", "--semitones", "-12", "-o", "out.ustx"
            });

            Assert.Equal("batch run", parsed.CommandPath);
            Assert.Equal(new[] { "-12" }, parsed.OptionValues["semitones"]);
            Assert.Equal(new[] { "out.ustx" }, parsed.OptionValues["output"]);
            Assert.Equal(new[] { "song.ustx", "transpose" }, parsed.PositionalArgs);
        }

        [Fact]
        public void Parse_SupportsDoubleDashTerminator() {
            var app = Program.BuildApp();
            var parsed = CliParser.Parse(app.Root, app.GlobalOptions, new[] {
                "phonemizer", "test", "EN ARPA", "--", "-a", "--weird"
            });

            Assert.Equal("phonemizer test", parsed.CommandPath);
            Assert.Equal(new[] { "EN ARPA", "-a", "--weird" }, parsed.PositionalArgs);
        }

        [Fact]
        public void Parse_UnknownOptionSuggestsCloseMatch() {
            var app = Program.BuildApp();
            var ex = Assert.Throws<CliUsageException>(() =>
                CliParser.Parse(app.Root, app.GlobalOptions, new[] { "render", "song.ustx", "--outpt", "a.wav" }));

            Assert.Contains("--output", ex.Message);
        }

        [Fact]
        public void Parse_UnknownSubcommandSuggestsCloseMatch() {
            var app = Program.BuildApp();
            var ex = Assert.Throws<CliUsageException>(() =>
                CliParser.Parse(app.Root, app.GlobalOptions, new[] { "projct" }));

            Assert.Contains("project", ex.Message);
        }

        [Fact]
        public void Parse_MissingRequiredOptionThrowsUsageError() {
            var app = Program.BuildApp();
            var ex = Assert.Throws<CliUsageException>(() =>
                CliParser.Parse(app.Root, app.GlobalOptions, new[] { "project", "new" }));

            Assert.Contains("--output", ex.Message);
        }

        [Fact]
        public async Task RunAsync_HelpAndVersionReturnZero() {
            var app = Program.BuildApp();
            using var outHelp = new StringWriter();
            using var errHelp = new StringWriter();
            int codeHelp = await app.RunAsync(new[] { "--help" }, outHelp, errHelp);
            Assert.Equal(CliExitCodes.Ok, codeHelp);
            Assert.Contains("openutau-cli", outHelp.ToString());
            Assert.Contains("project", outHelp.ToString());
            Assert.Contains("render", outHelp.ToString());

            using var outVer = new StringWriter();
            using var errVer = new StringWriter();
            int codeVer = await app.RunAsync(new[] { "--version", "--json" }, outVer, errVer);
            Assert.Equal(CliExitCodes.Ok, codeVer);
            Assert.Contains("openutau-cli", outVer.ToString());
            Assert.Contains("coreVersion", outVer.ToString());
        }

        [Theory]
        [InlineData("bash")]
        [InlineData("zsh")]
        [InlineData("fish")]
        [InlineData("powershell")]
        public async Task Completion_GeneratesNonEmptyScriptForAllShells(string shell) {
            var app = Program.BuildApp();
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int code = await app.RunAsync(new[] { "completion", shell }, stdout, stderr);
            Assert.Equal(CliExitCodes.Ok, code);
            Assert.False(string.IsNullOrWhiteSpace(stdout.ToString()));
            Assert.Contains("openutau-cli", stdout.ToString());
        }
    }
}
