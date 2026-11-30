using Serilog.Core;
using Serilog.Events;

namespace DentalLab.Api.Logging;

/// <summary>
/// Masks log properties whose names indicate sensitive data (passwords, secrets, tokens, cookies,
/// authorization headers, connection strings, patient references), including inside structured
/// values. Runs last, so it also covers properties added by other enrichers.
/// </summary>
public sealed class SensitiveDataRedactionEnricher : ILogEventEnricher
{
    public const string Mask = "***";

    private static readonly string[] SensitiveNameParts =
    [
        "password", "pwd", "secret", "token", "cookie", "authorization", "connectionstring", "patientreference", "apikey",
    ];

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);

        foreach (var (name, value) in logEvent.Properties.ToList())
        {
            var redacted = IsSensitive(name) ? new ScalarValue(Mask) : Redact(value);
            if (!ReferenceEquals(redacted, value))
            {
                logEvent.AddOrUpdateProperty(new LogEventProperty(name, redacted));
            }
        }
    }

    public static bool IsSensitive(string name)
    {
        var normalized = name.Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        return SensitiveNameParts.Any(part => normalized.Contains(part, StringComparison.OrdinalIgnoreCase));
    }

    private static LogEventPropertyValue Redact(LogEventPropertyValue value)
    {
        switch (value)
        {
            case StructureValue structure:
            {
                var properties = structure.Properties
                    .Select(p => new LogEventProperty(p.Name, IsSensitive(p.Name) ? new ScalarValue(Mask) : Redact(p.Value)))
                    .ToList();
                return properties.Zip(structure.Properties).Any(pair => !ReferenceEquals(pair.First.Value, pair.Second.Value))
                    ? new StructureValue(properties, structure.TypeTag)
                    : value;
            }

            case SequenceValue sequence:
            {
                var elements = sequence.Elements.Select(Redact).ToList();
                return elements.Zip(sequence.Elements).Any(pair => !ReferenceEquals(pair.First, pair.Second))
                    ? new SequenceValue(elements)
                    : value;
            }

            case DictionaryValue dictionary:
            {
                var entries = dictionary.Elements
                    .Select(entry => new KeyValuePair<ScalarValue, LogEventPropertyValue>(
                        entry.Key,
                        entry.Key.Value is string key && IsSensitive(key) ? new ScalarValue(Mask) : Redact(entry.Value)))
                    .ToList();
                return entries.Zip(dictionary.Elements).Any(pair => !ReferenceEquals(pair.First.Value, pair.Second.Value))
                    ? new DictionaryValue(entries)
                    : value;
            }

            default:
                return value;
        }
    }
}
