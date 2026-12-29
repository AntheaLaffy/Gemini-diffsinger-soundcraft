using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenUtau.Cli.Cli {
    public sealed class CliOutput {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };

        public bool Json { get; }
        public bool Quiet { get; }
        public bool Verbose { get; }
        public bool UseColor { get; }
        public TextWriter Out { get; }
        public TextWriter Err { get; }

        public CliOutput(bool json, bool quiet, bool verbose, bool noColor, TextWriter? stdout = null, TextWriter? stderr = null) {
            Json = json;
            Quiet = quiet;
            Verbose = verbose;
            Out = stdout ?? Console.Out;
            Err = stderr ?? Console.Error;
            UseColor = !noColor && !json && !Console.IsOutputRedirected && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));
        }

        public void WriteJson(object? data) {
            Out.WriteLine(JsonSerializer.Serialize(data, JsonOptions));
        }

        public void WriteLine(string text = "") {
            if (!Json) {
                Out.WriteLine(text);
            }
        }

        public void WriteKeyValues(IEnumerable<(string Key, string Value)> pairs) {
            if (Json) return;
            var list = pairs.ToList();
            if (list.Count == 0) return;
            int width = list.Max(p => p.Key.Length) + 2;
            foreach (var (key, value) in list) {
                Out.WriteLine($"{(key + ":").PadRight(width)}{value}");
            }
        }

        public void WriteTable(IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> rows) {
            if (Json) return;
            if (headers.Count == 0) return;
            int cols = headers.Count;
            var widths = new int[cols];
            for (int c = 0; c < cols; c++) {
                widths[c] = headers[c].Length;
            }
            foreach (var row in rows) {
                for (int c = 0; c < Math.Min(cols, row.Count); c++) {
                    widths[c] = Math.Max(widths[c], row[c].Length);
                }
            }

            var sb = new StringBuilder();
            for (int c = 0; c < cols; c++) {
                if (c > 0) sb.Append("  ");
                sb.Append(c == cols - 1 ? headers[c] : headers[c].PadRight(widths[c]));
            }
            Out.WriteLine(sb.ToString());

            sb.Clear();
            for (int c = 0; c < cols; c++) {
                if (c > 0) sb.Append("  ");
                sb.Append(new string('-', widths[c]));
            }
            Out.WriteLine(sb.ToString());

            foreach (var row in rows) {
                sb.Clear();
                for (int c = 0; c < cols; c++) {
                    if (c > 0) sb.Append("  ");
                    string cell = c < row.Count ? row[c] : string.Empty;
                    sb.Append(c == cols - 1 ? cell : cell.PadRight(widths[c]));
                }
                Out.WriteLine(sb.ToString());
            }
        }

        public void Info(string message) {
            if (!Quiet && !Json) {
                Err.WriteLine(message);
            }
        }

        public void Debug(string message) {
            if (Verbose && !Quiet && !Json) {
                Err.WriteLine($"[debug] {message}");
            }
        }

        public void Success(string message) {
            if (!Quiet && !Json) {
                Err.WriteLine(Colorize("32", message));
            }
        }

        public void Warn(string message) {
            if (!Quiet && !Json) {
                Err.WriteLine(Colorize("33", $"warning: {message}"));
            }
        }

        public void Error(string message) {
            if (Json) {
                Err.WriteLine(JsonSerializer.Serialize(new { error = message }, JsonOptions));
            } else {
                Err.WriteLine(Colorize("31", $"error: {message}"));
            }
        }

        public void Progress(double fraction, string? info = null) {
            if (Quiet || Json) return;
            int pct = Math.Clamp((int)Math.Round(fraction * 100), 0, 100);
            if (!string.IsNullOrWhiteSpace(info)) {
                Err.WriteLine($"[{pct,3}%] {info}");
            } else {
                Err.WriteLine($"[{pct,3}%]");
            }
        }

        private string Colorize(string ansiCode, string text) {
            return UseColor ? $"\x1b[{ansiCode}m{text}\x1b[0m" : text;
        }
    }
}
