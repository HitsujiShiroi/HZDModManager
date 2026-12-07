using System;
using System.Globalization;
using System.Windows.Data;
using HZDModManager.Models;

namespace HZDModManager.Services
{
    public sealed class ModCategoryLocalizationConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is ModCategory category
                ? LocalizationService.T($"Category{category}")
                : string.Empty;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
