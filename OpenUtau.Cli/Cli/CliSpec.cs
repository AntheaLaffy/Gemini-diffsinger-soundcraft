using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OpenUtau.Cli.Cli {
    public sealed class CliOption {
        public string LongName { get; }
        public char? ShortName { get; }
        public string? ValueName { get; }
        public string Description { get; }
        public bool IsFlag { get; }
        public bool IsRepeatable { get; }
        public bool IsRequired { get; }
        public string? DefaultValue { get; }
        public IReadOnlyList<string>? AllowedValues { get; }

        public CliOption(
            string longName,
            string description,
            char? shortName = null,
            string? valueName = null,
            bool isFlag = false,
            bool isRepeatable = false,
            bool isRequired = false,
            string? defaultValue = null,
            IReadOnlyList<string>? allowedValues = null) {
            LongName = longName.TrimStart('-');
            ShortName = shortName;
            ValueName = isFlag ? null : (valueName ?? "value");
            Description = description;
            IsFlag = isFlag;
            IsRepeatable = isRepeatable;
            IsRequired = isRequired;
            DefaultValue = defaultValue;
            AllowedValues = allowedValues;
        }
    }

    public sealed class CliArgument {
        public string Name { get; }
        public string Description { get; }
        public bool IsRequired { get; }
        public bool IsVariadic { get; }

        public CliArgument(string name, string description, bool isRequired = true, bool isVariadic = false) {
            Name = name;
            Description = description;
            IsRequired = isRequired;
            IsVariadic = isVariadic;
        }
    }

    public sealed class CliCommand {
        public string Name { get; }
        public IReadOnlyList<string> Aliases { get; }
        public string Summary { get; }
        public string? Description { get; }
        public string? Group { get; }
        public IReadOnlyList<string> Examples { get; }
        public IReadOnlyList<CliOption> Options { get; }
        public IReadOnlyList<CliArgument> Arguments { get; }
        public IReadOnlyList<CliCommand> Subcommands { get; }
        public Func<CliContext, CancellationToken, Task<int>>? Handler { get; }

        public CliCommand(
            string name,
            string summary,
            string? description = null,
            string? group = null,
            IReadOnlyList<string>? aliases = null,
            IReadOnlyList<string>? examples = null,
            IReadOnlyList<CliOption>? options = null,
            IReadOnlyList<CliArgument>? arguments = null,
            IReadOnlyList<CliCommand>? subcommands = null,
            Func<CliContext, CancellationToken, Task<int>>? handler = null) {
            Name = name;
            Summary = summary;
            Description = description;
            Group = group;
            Aliases = aliases ?? Array.Empty<string>();
            Examples = examples ?? Array.Empty<string>();
            Options = options ?? Array.Empty<CliOption>();
            Arguments = arguments ?? Array.Empty<CliArgument>();
            Subcommands = subcommands ?? Array.Empty<CliCommand>();
            Handler = handler;
        }
    }
}
