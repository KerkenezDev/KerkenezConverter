using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Kerkenez.Converter.App;
using Kerkenez.Converter.App.Controls;
using Kerkenez.Converter.App.Converters;
using Kerkenez.Converter.App.ViewModels;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Batch;
using Kerkenez.Converter.Core.Dependencies;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class WpfControlsAndConvertersTests
{
    [Fact]
    public void BoolToVisibilityConverter_HandlesNormalAndInverted()
    {
        var conv = new BoolToVisibilityConverter();
        Assert.Equal(Visibility.Visible, conv.Convert(true, typeof(Visibility), null, CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Collapsed, conv.Convert(false, typeof(Visibility), null, CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Collapsed, conv.Convert(true, typeof(Visibility), "Invert", CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Visible, conv.Convert(false, typeof(Visibility), "Invert", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void HexToBrushConverter_ParsesValidColorsAndFallsBackSafely()
    {
        var conv = new HexToBrushConverter();

        var b6 = Assert.IsType<SolidColorBrush>(conv.Convert("#2563EB", typeof(Brush), null, CultureInfo.InvariantCulture));
        Assert.Equal(Color.FromRgb(0x25, 0x63, 0xEB), b6.Color);

        var b3 = Assert.IsType<SolidColorBrush>(conv.Convert("#F00", typeof(Brush), null, CultureInfo.InvariantCulture));
        Assert.Equal(Color.FromRgb(0xFF, 0x00, 0x00), b3.Color);

        var fallback = Assert.IsType<SolidColorBrush>(conv.Convert("invalid", typeof(Brush), null, CultureInfo.InvariantCulture));
        Assert.Equal(Colors.Transparent, fallback.Color);
    }

    [Fact]
    public void StatusAndAvailabilityConverters_ReturnNonNullBrushesForAllValues()
    {
        var avail = new AvailabilityToBrushConverter();
        foreach (var v in Enum.GetValues<DependencyAvailability>())
        {
            Assert.IsType<SolidColorBrush>(avail.Convert(v, typeof(Brush), null, CultureInfo.InvariantCulture));
        }

        var status = new BatchStatusToBrushConverter();
        foreach (var v in Enum.GetValues<BatchItemStatus>())
        {
            Assert.IsType<SolidColorBrush>(status.Convert(v, typeof(Brush), null, CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public void OptionTemplateSelector_MapsEveryOptionKind()
    {
        var boolT = new DataTemplate();
        var enumT = new DataTemplate();
        var colorT = new DataTemplate();
        var multiT = new DataTemplate();
        var numT = new DataTemplate();
        var textT = new DataTemplate();

        var selector = new OptionTemplateSelector
        {
            BooleanTemplate = boolT,
            EnumTemplate = enumT,
            ColorTemplate = colorT,
            MultilineTemplate = multiT,
            NumericTemplate = numT,
            TextTemplate = textT
        };

        DataTemplate? Select(ToolOptionKind kind) =>
            selector.SelectTemplate(
                new OptionFieldViewModel(new ToolOptionDefinition("k", "K", "D", kind), () => { }),
                container: null!);

        Assert.Same(boolT, Select(ToolOptionKind.Boolean));
        Assert.Same(enumT, Select(ToolOptionKind.Enum));
        Assert.Same(enumT, Select(ToolOptionKind.Theme));
        Assert.Same(colorT, Select(ToolOptionKind.Color));
        Assert.Same(multiT, Select(ToolOptionKind.MultilineText));
        Assert.Same(numT, Select(ToolOptionKind.Integer));
        Assert.Same(numT, Select(ToolOptionKind.Double));
        Assert.Same(textT, Select(ToolOptionKind.String));
    }

    [Fact]
    public void MainWindow_ConstructsCleanlyOnStaThread()
    {
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                var window = new MainWindow(new MainWindowViewModel());
                Assert.NotNull(window.DataContext);
                Assert.IsType<MainWindowViewModel>(window.DataContext);
                window.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(15));

        Assert.Null(failure);
    }
}
