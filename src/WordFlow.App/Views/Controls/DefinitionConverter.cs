using System.Globalization;
using System.Windows.Data;

namespace WordFlow.App.Views.Controls;

public sealed class DefinitionConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var text = (value as string ?? "").Replace("\\n", "\n").ReplaceLineEndings("\n");
        return parameter is "inline" ? text.Replace("\n", "  ·  ") : text;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
