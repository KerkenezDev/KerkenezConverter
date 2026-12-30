using System.Globalization;
using System.Windows;
using System.Windows.Controls;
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
        var fileT = new DataTemplate();
        var textT = new DataTemplate();

        var selector = new OptionTemplateSelector
        {
            BooleanTemplate = boolT,
            EnumTemplate = enumT,
            ColorTemplate = colorT,
            MultilineTemplate = multiT,
            NumericTemplate = numT,
            FilePathTemplate = fileT,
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
        Assert.Same(fileT, Select(ToolOptionKind.FilePath));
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

    [Fact]
    public void MainWindow_InspectorComboBoxesAreFullWidth_AndRunButtonIsPinnedInsideViewport()
    {
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                var vm = new MainWindowViewModel();
                var window = new MainWindow(vm)
                {
                    Width = 1300,
                    Height = 780,
                    Left = -32000,
                    Top = -32000,
                    ShowInTaskbar = false,
                    ShowActivated = false
                };
                window.Show();

                foreach (var toolId in new[] { "ai-transcribe", "md-pdf", "util-qr", "video-subtitles" })
                {
                    var tool = vm.Categories.SelectMany(c => c.Tools).Single(t => t.Id == toolId);
                    vm.SelectToolCommand.Execute(tool);
                    PumpDispatcher();
                    window.UpdateLayout();

                    var comboBoxes = FindDescendants<ComboBox>(window).Where(cb => cb.IsVisible).ToList();
                    Assert.NotEmpty(comboBoxes);
                    foreach (var cb in comboBoxes)
                    {
                        Assert.True(cb.ActualWidth >= 240, $"[{toolId}] ComboBox too narrow: {cb.ActualWidth}px");
                        Assert.True(cb.ActualHeight >= 30, $"[{toolId}] ComboBox too short: {cb.ActualHeight}px");
                        cb.IsDropDownOpen = true;
                        PumpDispatcher();
                        Assert.True(cb.IsDropDownOpen, $"[{toolId}] ComboBox failed to open.");
                        cb.IsDropDownOpen = false;
                        PumpDispatcher();
                    }

                    var runBtn = Assert.IsType<Button>(window.FindName("RunActionButton"));
                    var topLeft = runBtn.TranslatePoint(new Point(0, 0), window);
                    Assert.True(topLeft.Y >= 0 && topLeft.Y + runBtn.ActualHeight <= 780,
                        $"[{toolId}] Run button outside viewport: Y={topLeft.Y}, H={runBtn.ActualHeight}");
                }

                window.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(20));

        Assert.Null(failure);
    }

    [Fact]
    public void MainWindow_WhisperModelComboBox_GroupsChoicesAndUpdatesCliPreview()
    {
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                var vm = new MainWindowViewModel();
                var window = new MainWindow(vm)
                {
                    Width = 1300,
                    Height = 780,
                    Left = -32000,
                    Top = -32000,
                    ShowInTaskbar = false,
                    ShowActivated = false
                };
                window.Show();

                var tool = vm.Categories.SelectMany(c => c.Tools).Single(t => t.Id == "ai-transcribe");
                vm.SelectToolCommand.Execute(tool);
                PumpDispatcher();
                window.UpdateLayout();

                var modelField = vm.ActiveOptions.Single(o => o.Key == "model");
                Assert.Equal("base", modelField.TextValue);
                Assert.NotNull(modelField.OptionChoicesView.Groups);
                Assert.Equal(2, modelField.OptionChoicesView.Groups.Count);
                Assert.Equal("Any Language", ((System.Windows.Data.CollectionViewGroup)modelField.OptionChoicesView.Groups[0]).Name);
                Assert.Equal("English", ((System.Windows.Data.CollectionViewGroup)modelField.OptionChoicesView.Groups[1]).Name);

                var modelCombo = FindDescendants<ComboBox>(window)
                    .Single(cb => ReferenceEquals(cb.DataContext, modelField));
                Assert.Equal("base", modelCombo.SelectedValue);

                modelCombo.IsDropDownOpen = true;
                PumpDispatcher();
                Assert.True(modelCombo.IsDropDownOpen);
                var groupItems = FindDescendants<GroupItem>(modelCombo.Template.FindName("Popup", modelCombo) is System.Windows.Controls.Primitives.Popup p && p.Child is DependencyObject d ? d : modelCombo).ToList();
                Assert.Equal(2, groupItems.Count);
                modelCombo.IsDropDownOpen = false;
                PumpDispatcher();

                modelCombo.SelectedValue = "large-v3-turbo";
                PumpDispatcher();
                Assert.Equal("large-v3-turbo", modelField.TextValue);
                Assert.Contains("1.6 GB", modelField.SelectedChoiceSummary);
                Assert.Contains("2.2 GB", modelField.SelectedChoiceSummary);
                Assert.Contains("--model large-v3-turbo", vm.LiveCliCommand);

                window.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(20));

        Assert.Null(failure);
    }

    [Fact]
    public void MainWindow_ConditionalOptionsAndCollapsibleColorGroup_WorkDynamically()
    {
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                var vm = new MainWindowViewModel();
                var window = new MainWindow(vm)
                {
                    Width = 1300,
                    Height = 780,
                    Left = -32000,
                    Top = -32000,
                    ShowInTaskbar = false,
                    ShowActivated = false
                };
                window.Show();

                // 1. QR Code: Wi-Fi options hidden for text payload, visible for wifi payload
                var qrTool = vm.Categories.SelectMany(c => c.Tools).Single(t => t.Id == "util-qr");
                vm.SelectToolCommand.Execute(qrTool);
                PumpDispatcher();
                Assert.False(vm.ActiveOptions.Single(o => o.Key == "wifi-ssid").IsVisible);
                Assert.False(vm.ActiveOptions.Single(o => o.Key == "wifi-password").IsVisible);
                Assert.False(vm.ActiveOptions.Single(o => o.Key == "wifi-auth").IsVisible);
                Assert.False(vm.ActiveOptions.Single(o => o.Key == "wifi-hidden").IsVisible);

                vm.ActiveOptions.Single(o => o.Key == "payload-type").TextValue = "wifi";
                PumpDispatcher();
                Assert.True(vm.ActiveOptions.Single(o => o.Key == "wifi-ssid").IsVisible);
                Assert.True(vm.ActiveOptions.Single(o => o.Key == "wifi-password").IsVisible);
                Assert.True(vm.ActiveOptions.Single(o => o.Key == "wifi-auth").IsVisible);
                Assert.True(vm.ActiveOptions.Single(o => o.Key == "wifi-hidden").IsVisible);

                // 2. Video Subtitles: subtitle-path only in burn; stream-index & format only in extract
                var subTool = vm.Categories.SelectMany(c => c.Tools).Single(t => t.Id == "video-subtitles");
                vm.SelectToolCommand.Execute(subTool);
                PumpDispatcher();
                Assert.True(vm.ActiveOptions.Single(o => o.Key == "subtitle-path").IsVisible);
                Assert.False(vm.ActiveOptions.Single(o => o.Key == "stream-index").IsVisible);
                Assert.False(vm.ActiveOptions.Single(o => o.Key == "format").IsVisible);

                vm.ActiveOptions.Single(o => o.Key == "action").TextValue = "extract";
                PumpDispatcher();
                Assert.False(vm.ActiveOptions.Single(o => o.Key == "subtitle-path").IsVisible);
                Assert.True(vm.ActiveOptions.Single(o => o.Key == "stream-index").IsVisible);
                Assert.True(vm.ActiveOptions.Single(o => o.Key == "format").IsVisible);

                // 3. Video Compress: target-mb hidden on discord-10mb, visible on custom
                var vcTool = vm.Categories.SelectMany(c => c.Tools).Single(t => t.Id == "video-compress");
                vm.SelectToolCommand.Execute(vcTool);
                PumpDispatcher();
                Assert.False(vm.ActiveOptions.Single(o => o.Key == "target-mb").IsVisible);
                vm.ActiveOptions.Single(o => o.Key == "preset").TextValue = "custom";
                PumpDispatcher();
                Assert.True(vm.ActiveOptions.Single(o => o.Key == "target-mb").IsVisible);

                // 4. Markdown to PDF: Custom Colors group starts collapsed and expands on toggle
                var mdTool = vm.Categories.SelectMany(c => c.Tools).Single(t => t.Id == "md-pdf");
                vm.SelectToolCommand.Execute(mdTool);
                PumpDispatcher();
                var colorsHeader = vm.ActiveOptions.First(o => o.IsGroupHeaderStart && o.GroupName == "Colors");
                Assert.False(colorsHeader.IsGroupExpanded);
                Assert.StartsWith("Custom Colors (", colorsHeader.GroupHeaderTitle);
                Assert.All(vm.ActiveOptions.Where(o => o.GroupName == "Colors"), o => Assert.False(o.IsVisible));

                vm.ToggleOptionGroupCommand.Execute(colorsHeader);
                PumpDispatcher();
                Assert.True(colorsHeader.IsGroupExpanded);
                Assert.All(vm.ActiveOptions.Where(o => o.GroupName == "Colors"), o => Assert.True(o.IsVisible));

                window.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(20));

        Assert.Null(failure);
    }

    private static void PumpDispatcher()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new System.Windows.Threading.DispatcherOperationCallback(_ =>
            {
                frame.Continue = false;
                return null;
            }),
            null);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var nested in FindDescendants<T>(child))
            {
                yield return nested;
            }
        }
    }
}
