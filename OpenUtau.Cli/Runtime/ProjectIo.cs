using System;
using System.IO;
using System.Text;
using OpenUtau.Cli.Cli;
using OpenUtau.Core;
using OpenUtau.Core.Format;
using OpenUtau.Core.Ustx;
using OpenUtau.Core.Util;

namespace OpenUtau.Cli.Runtime {
    public static class ProjectIo {
        public static void SaveUstx(string filePath, UProject project) {
            string fullPath = Path.GetFullPath(filePath);
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir)) {
                Directory.CreateDirectory(dir);
            }

            project.ustxVersion = Ustx.kUstxVersion;
            project.FilePath = fullPath;
            project.BeforeSave();
            try {
                string yaml = Yaml.DefaultSerializer.Serialize(project);
                File.WriteAllText(fullPath, yaml, Encoding.UTF8);
                project.Saved = true;
            } finally {
                project.AfterSave();
            }
        }

        public static string ResolveSaveTarget(string inputPath, string? outputPath, bool inPlace) {
            if (!string.IsNullOrWhiteSpace(outputPath) && inPlace) {
                throw new CliUsageException("Options '--output' and '--in-place' cannot be used together.");
            }
            if (!string.IsNullOrWhiteSpace(outputPath)) {
                return Path.GetFullPath(outputPath);
            }
            if (inPlace) {
                return Path.GetFullPath(inputPath);
            }
            throw new CliUsageException("Specify either '--output <path>' or '--in-place'.");
        }
    }
}
