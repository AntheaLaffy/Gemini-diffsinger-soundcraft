using System;

namespace OpenUtau.Cli.Cli {
    public static class CliExitCodes {
        public const int Ok = 0;
        public const int RuntimeError = 1;
        public const int UsageError = 2;
        public const int Cancelled = 130;
    }

    public sealed class CliUsageException : Exception {
        public string? CommandPath { get; }

        public CliUsageException(string message, string? commandPath = null)
            : base(message) {
            CommandPath = commandPath;
        }
    }

    public sealed class CliRuntimeException : Exception {
        public CliRuntimeException(string message) : base(message) { }
        public CliRuntimeException(string message, Exception inner) : base(message, inner) { }
    }
}
