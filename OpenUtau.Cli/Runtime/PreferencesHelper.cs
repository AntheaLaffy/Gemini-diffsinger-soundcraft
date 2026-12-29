using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using OpenUtau.Cli.Cli;
using OpenUtau.Core.Util;

namespace OpenUtau.Cli.Runtime {
    public static class PreferencesHelper {
        private sealed class TemporaryPrefScope : IDisposable {
            private readonly List<(FieldInfo Field, object? OriginalValue)> backups;

            public TemporaryPrefScope(List<(FieldInfo Field, object? OriginalValue)> backups) {
                this.backups = backups;
            }

            public void Dispose() {
                for (int i = backups.Count - 1; i >= 0; i--) {
                    backups[i].Field.SetValue(Preferences.Default, backups[i].OriginalValue);
                }
            }
        }

        public static IReadOnlyList<FieldInfo> GetPreferenceFields() {
            return typeof(Preferences.SerializablePreferences)
                .GetFields(BindingFlags.Public | BindingFlags.Instance)
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static FieldInfo FindField(string key) {
            var fields = GetPreferenceFields();
            var match = fields.FirstOrDefault(f => string.Equals(f.Name, key, StringComparison.OrdinalIgnoreCase));
            if (match != null) {
                return match;
            }
            string suggestion = CliParser.Suggest(key, fields.Select(f => f.Name));
            string hint = string.IsNullOrEmpty(suggestion) ? "" : $" Did you mean '{suggestion}'?";
            throw new CliUsageException($"Unknown preference key '{key}'.{hint}");
        }

        public static string FormatValue(object? val) {
            if (val == null) return "null";
            if (val is IEnumerable<string> strs) return string.Join(", ", strs);
            if (val is IFormattable fmt) return fmt.ToString(null, CultureInfo.InvariantCulture);
            return val.ToString() ?? string.Empty;
        }

        public static object? ParseValue(Type t, string raw, string keyName) {
            Type underlying = Nullable.GetUnderlyingType(t) ?? t;
            if (underlying == typeof(string)) return raw;
            if (underlying == typeof(bool)) {
                if (bool.TryParse(raw, out bool b)) return b;
                if (raw == "1") return true;
                if (raw == "0") return false;
                throw new CliUsageException($"Invalid boolean '{raw}' for '{keyName}'.");
            }
            if (underlying == typeof(int)) {
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i)) return i;
                throw new CliUsageException($"Invalid integer '{raw}' for '{keyName}'.");
            }
            if (underlying == typeof(float)) {
                if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float f)) return f;
                throw new CliUsageException($"Invalid float '{raw}' for '{keyName}'.");
            }
            if (underlying == typeof(double)) {
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
                throw new CliUsageException($"Invalid number '{raw}' for '{keyName}'.");
            }
            if (underlying == typeof(List<string>)) {
                return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            }
            if (underlying == typeof(string[])) {
                return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }
            throw new CliUsageException($"Setting preference '{keyName}' of type '{t.Name}' via CLI is not supported.");
        }

        public static (IDisposable Scope, Dictionary<string, object?> Applied) ApplyTemporaryOverrides(IEnumerable<string> specs) {
            var backups = new List<(FieldInfo Field, object? OriginalValue)>();
            var applied = new Dictionary<string, object?>(StringComparer.Ordinal);
            try {
                foreach (var spec in specs) {
                    int eq = spec.IndexOf('=');
                    if (eq <= 0) {
                        throw new CliUsageException($"Invalid preference override '{spec}'. Expected <Key=Value>.");
                    }
                    string key = spec[..eq].Trim();
                    string rawVal = spec[(eq + 1)..];
                    var field = FindField(key);
                    object? parsed = ParseValue(field.FieldType, rawVal, field.Name);

                    object? orig = field.GetValue(Preferences.Default);
                    if (orig is List<string> origList) {
                        orig = new List<string>(origList);
                    } else if (orig is string[] origArr) {
                        orig = (string[])origArr.Clone();
                    }
                    backups.Add((field, orig));
                    field.SetValue(Preferences.Default, parsed);
                    applied[field.Name] = parsed;
                }
                return (new TemporaryPrefScope(backups), applied);
            } catch {
                for (int i = backups.Count - 1; i >= 0; i--) {
                    backups[i].Field.SetValue(Preferences.Default, backups[i].OriginalValue);
                }
                throw;
            }
        }
    }
}
