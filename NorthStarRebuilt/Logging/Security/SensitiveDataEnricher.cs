using Serilog.Core;
using Serilog.Events;

namespace NorthStarRebuilt.Logging.Security;

/// <summary>
/// Scrubs sensitive property keys and inline secret patterns across all Serilog event properties
/// so secrets cannot leak into either the rendered message or JSON Properties payload.
/// </summary>
public sealed class SensitiveDataEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        if (logEvent.Properties.Count == 0) return;

        List<LogEventProperty>? updates = null;
        foreach (var pair in logEvent.Properties)
        {
            if (SensitiveDataMasker.IsSensitiveKey(pair.Key))
            {
                updates ??= [];
                updates.Add(new LogEventProperty(pair.Key, new ScalarValue(SensitiveDataMasker.RedactedValue)));
                continue;
            }

            if (TrySanitizeValue(pair.Value, out var sanitized))
            {
                updates ??= [];
                updates.Add(new LogEventProperty(pair.Key, sanitized));
            }
        }

        if (updates is null) return;

        foreach (var updated in updates)
        {
            logEvent.AddOrUpdateProperty(updated);
        }
    }

    private static bool TrySanitizeValue(LogEventPropertyValue value, out LogEventPropertyValue sanitized)
    {
        switch (value)
        {
            case ScalarValue { Value: string text }:
            {
                var scrubbed = SensitiveDataMasker.ScrubText(text);
                if (!string.Equals(text, scrubbed, StringComparison.Ordinal))
                {
                    sanitized = new ScalarValue(scrubbed);
                    return true;
                }
                sanitized = value;
                return false;
            }

            case StructureValue structure:
            {
                var changed = false;
                var newProps = new List<LogEventProperty>(structure.Properties.Count);
                foreach (var prop in structure.Properties)
                {
                    if (SensitiveDataMasker.IsSensitiveKey(prop.Name))
                    {
                        changed = true;
                        newProps.Add(new LogEventProperty(prop.Name, new ScalarValue(SensitiveDataMasker.RedactedValue)));
                    }
                    else if (TrySanitizeValue(prop.Value, out var cleanPropVal))
                    {
                        changed = true;
                        newProps.Add(new LogEventProperty(prop.Name, cleanPropVal));
                    }
                    else
                    {
                        newProps.Add(prop);
                    }
                }

                sanitized = changed ? new StructureValue(newProps, structure.TypeTag) : value;
                return changed;
            }

            case DictionaryValue dictionary:
            {
                var changed = false;
                var newElements = new List<KeyValuePair<ScalarValue, LogEventPropertyValue>>(dictionary.Elements.Count);
                foreach (var element in dictionary.Elements)
                {
                    var keyText = element.Key.Value?.ToString();
                    if (SensitiveDataMasker.IsSensitiveKey(keyText))
                    {
                        changed = true;
                        newElements.Add(new KeyValuePair<ScalarValue, LogEventPropertyValue>(
                            element.Key, new ScalarValue(SensitiveDataMasker.RedactedValue)));
                    }
                    else if (TrySanitizeValue(element.Value, out var cleanElemVal))
                    {
                        changed = true;
                        newElements.Add(new KeyValuePair<ScalarValue, LogEventPropertyValue>(element.Key, cleanElemVal));
                    }
                    else
                    {
                        newElements.Add(element);
                    }
                }

                sanitized = changed ? new DictionaryValue(newElements) : value;
                return changed;
            }

            case SequenceValue sequence:
            {
                var changed = false;
                var newItems = new List<LogEventPropertyValue>(sequence.Elements.Count);
                foreach (var item in sequence.Elements)
                {
                    if (TrySanitizeValue(item, out var cleanItem))
                    {
                        changed = true;
                        newItems.Add(cleanItem);
                    }
                    else
                    {
                        newItems.Add(item);
                    }
                }

                sanitized = changed ? new SequenceValue(newItems) : value;
                return changed;
            }

            default:
                sanitized = value;
                return false;
        }
    }
}
