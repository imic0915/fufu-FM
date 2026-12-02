using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;

namespace AppleMusicDesktop.Controls;

public partial class SidebarControl : UserControl
{
    public static readonly IMultiValueConverter IsSectionActiveConverter = new SectionMatchConverter();

    public SidebarControl()
    {
        InitializeComponent();
    }

    private sealed class SectionMatchConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length < 2 || values[0] is null || values[1] is null)
            {
                return false;
            }

            return Equals(values[0], values[1]);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
