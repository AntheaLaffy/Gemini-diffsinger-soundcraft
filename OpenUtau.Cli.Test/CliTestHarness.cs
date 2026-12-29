using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace OpenUtau.Cli.Test {
    public sealed class CliRunResult {
        public int ExitCode { get; init; }
        public string Stdout { get; init; } = string.Empty;
        public string Stderr { get; init; } = string.Empty;

        public JsonDocument ParseJson() => JsonDocument.Parse(Stdout);
    }

    public sealed class CliTempWorkspace : IDisposable {
        public string RootDir { get; }
        public string DataDir { get; }
        public string CacheDir { get; }
        public string WorkDir { get; }
        public string TestFilesDir { get; }
        public string TestUstsDir { get; }

        public CliTempWorkspace() {
            RootDir = Path.Combine(Path.GetTempPath(), $"openutau-cli-test-{Guid.NewGuid():N}");
            DataDir = Path.Combine(RootDir, "data");
            CacheDir = Path.Combine(RootDir, "cache");
            WorkDir = Path.Combine(RootDir, "work");
            Directory.CreateDirectory(DataDir);
            Directory.CreateDirectory(CacheDir);
            Directory.CreateDirectory(WorkDir);
            TestFilesDir = Path.Combine(AppContext.BaseDirectory, "Files");
            TestUstsDir = Path.Combine(AppContext.BaseDirectory, "Usts");
        }

        public string WorkPath(params string[] parts) {
            var all = new string[parts.Length + 1];
            all[0] = WorkDir;
            Array.Copy(parts, 0, all, 1, parts.Length);
            return Path.Combine(all);
        }

        public async Task<CliRunResult> RunCliAsync(params string[] args) {
            return await RunCliWithOptionsAsync(includeIsolationDirs: true, args);
        }

        public async Task<CliRunResult> RunCliWithOptionsAsync(bool includeIsolationDirs, params string[] args) {
            string cliDll = Path.Combine(AppContext.BaseDirectory, "openutau-cli.dll");
            if (!File.Exists(cliDll)) {
                throw new FileNotFoundException($"CLI assembly not found at {cliDll}");
            }

            var psi = new ProcessStartInfo("dotnet") {
                WorkingDirectory = WorkDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.ArgumentList.Add(cliDll);
            if (includeIsolationDirs) {
                psi.ArgumentList.Add("--data-dir");
                psi.ArgumentList.Add(DataDir);
                psi.ArgumentList.Add("--cache-dir");
                psi.ArgumentList.Add(CacheDir);
            }
            foreach (var arg in args) {
                psi.ArgumentList.Add(arg);
            }

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start dotnet process.");
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();

            return new CliRunResult {
                ExitCode = proc.ExitCode,
                Stdout = await stdoutTask,
                Stderr = await stderrTask,
            };
        }

        public void Dispose() {
            try {
                if (Directory.Exists(RootDir)) {
                    Directory.Delete(RootDir, recursive: true);
                }
            } catch {
            }
        }
    }
}
