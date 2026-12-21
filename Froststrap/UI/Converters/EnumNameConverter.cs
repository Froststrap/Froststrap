// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Diagnostics.CodeAnalysis;
using Avalonia.Data.Converters;

namespace Froststrap.UI.Converters
{
    internal sealed class EnumNameConverter : IValueConverter, IMultiValueConverter
    {
        [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Enum member lookup targets the app's own rooted enum types, so their members are always preserved.")]
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not Enum enumVal)
                return value?.ToString() ?? "Unknown";

            var stringVal = enumVal.ToString();
            var type = enumVal.GetType();
            var typeName = type.FullName;

            if (string.IsNullOrEmpty(typeName))
                return stringVal;

            var memberInfo = type.GetMember(stringVal).FirstOrDefault();

            if (memberInfo?.GetCustomAttributes(typeof(EnumNameAttribute), false).FirstOrDefault() is EnumNameAttribute attribute)
            {
                if (!string.IsNullOrEmpty(attribute.StaticName))
                    return attribute.StaticName;

                if (!string.IsNullOrEmpty(attribute.FromTranslation))
                    return Translations.Get(attribute.FromTranslation);
            }

            var dotIndex = typeName.IndexOf('.', StringComparison.Ordinal);

            var trimmedTypeName = dotIndex >= 0 ? typeName[(dotIndex + 1)..] : typeName;

            // Try with underscore (for C# identifier compatibility in translation keys)
            var keyWithUnderscore = $"{trimmedTypeName}_{stringVal}";
            var translation = Translations.Get(keyWithUnderscore);
            if (!string.IsNullOrEmpty(translation))
                return translation;

            // Fallback to dot notation
            return Translations.Get($"{trimmedTypeName}.{stringVal}");
        }

        public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
            values.Count > 0 ? Convert(values[0], targetType, parameter, culture) : null;

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}