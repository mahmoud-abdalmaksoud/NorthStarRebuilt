using System.Collections;
using System.Reflection;
using Serilog.Core;
using Serilog.Events;

namespace NorthStarRebuilt.Logging.Security;

/// <summary>
/// Intercepts structured object and dictionary destructuring ({@Payload}) to redact sensitive
/// properties before they enter the Serilog pipeline.
/// </summary>
public sealed class SensitiveDataDestructuringPolicy : IDestructuringPolicy
{
    private const int MaxDepth = 6;

    public bool TryDestructure(object value, ILogEventPropertyValueFactory propertyValueFactory, out LogEventPropertyValue result)
    {
        result = default!;
        if (value is null) return false;

        var type = value.GetType();
        if (IsScalarType(type)) return false;

        if (value is IDictionary dictionary)
        {
            result = DestructureDictionary(dictionary, propertyValueFactory, 0);
            return true;
        }

        if (value is IEnumerable and not string)
            return false;

        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
            .ToArray();

        if (properties.Length == 0) return false;

        var hasSensitiveProperty = properties.Any(p => SensitiveDataMasker.IsSensitiveKey(p.Name));
        if (!hasSensitiveProperty) return false;

        var logProperties = new List<LogEventProperty>(properties.Length);
        foreach (var prop in properties)
        {
            if (SensitiveDataMasker.IsSensitiveKey(prop.Name))
            {
                logProperties.Add(new LogEventProperty(prop.Name, new ScalarValue(SensitiveDataMasker.RedactedValue)));
                continue;
            }

            object? propValue;
            try
            {
                propValue = prop.GetValue(value);
            }
            catch
            {
                propValue = null;
            }

            var converted = ConvertValue(propValue, propertyValueFactory, 1);
            logProperties.Add(new LogEventProperty(prop.Name, converted));
        }

        result = new StructureValue(logProperties, type.Name);
        return true;
    }

    private static LogEventPropertyValue DestructureDictionary(
        IDictionary dictionary,
        ILogEventPropertyValueFactory factory,
        int depth)
    {
        var entries = new List<KeyValuePair<ScalarValue, LogEventPropertyValue>>();
        foreach (DictionaryEntry entry in dictionary)
        {
            var keyText = entry.Key?.ToString() ?? string.Empty;
            var keyScalar = new ScalarValue(keyText);
            var val = SensitiveDataMasker.IsSensitiveKey(keyText)
                ? new ScalarValue(SensitiveDataMasker.RedactedValue)
                : ConvertValue(entry.Value, factory, depth + 1);
            entries.Add(new KeyValuePair<ScalarValue, LogEventPropertyValue>(keyScalar, val));
        }

        return new DictionaryValue(entries);
    }

    private static LogEventPropertyValue ConvertValue(
        object? value,
        ILogEventPropertyValueFactory factory,
        int depth)
    {
        if (value is null) return new ScalarValue(null);
        if (depth > MaxDepth) return new ScalarValue(SensitiveDataMasker.ScrubText(value.ToString()));

        if (value is string text)
            return new ScalarValue(SensitiveDataMasker.ScrubText(text));

        if (value is IDictionary dict)
            return DestructureDictionary(dict, factory, depth);

        return factory.CreatePropertyValue(value, destructureObjects: true);
    }

    private static bool IsScalarType(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return underlying.IsPrimitive ||
               underlying.IsEnum ||
               underlying == typeof(string) ||
               underlying == typeof(decimal) ||
               underlying == typeof(DateTime) ||
               underlying == typeof(DateTimeOffset) ||
               underlying == typeof(TimeSpan) ||
               underlying == typeof(Guid) ||
               underlying == typeof(Uri);
    }
}
