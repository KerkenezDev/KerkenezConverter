using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Kerkenez.Converter.App.ViewModels;

namespace Kerkenez.Converter.App;

public partial class MainWindow : Window
{
    private const double ExpandedRailWidth = 220;
    private const double CollapsedRailWidth = 60;

    private readonly MainWindowViewModel _viewModel;

    public MainWindow() : this(new MainWindowViewModel())
    {
    }

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        TryApplyWindowIcon();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Loaded += OnWindowLoaded;
        Closed += OnWindowClosed;
    }

    private void TryApplyWindowIcon()
    {
        if (Application.Current is null)
        {
            return;
        }

        try
        {
            var iconUri = new Uri("pack://application:,,,/KerkenezConverter;component/Assets/KerkenezConverter.ico", UriKind.Absolute);
            Icon = BitmapFrame.Create(iconUri);
        }
        catch
        {
            // Safe no-op in headless/test hosts without pack URI scheme registration.
        }
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.RefreshDependenciesCommand.ExecuteAsync(null);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        Loaded -= OnWindowLoaded;
        Closed -= OnWindowClosed;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.IsRailExpanded))
        {
            AnimateRail(_viewModel.IsRailExpanded ? ExpandedRailWidth : CollapsedRailWidth);
        }
    }

    private void AnimateRail(double targetWidth)
    {
        var animation = new DoubleAnimation
        {
            To = targetWidth,
            Duration = TimeSpan.FromMilliseconds(180),
            // Starts fast and decelerates smoothly, matching Kerkenez Mail's crisp feel.
            EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut }
        };

        LeftRailBorder.BeginAnimation(WidthProperty, animation);
    }

    private void Workspace_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            _viewModel.IsDragOver = true;
        }
    }

    private void Workspace_DragLeave(object sender, DragEventArgs e)
    {
        _viewModel.IsDragOver = false;
    }

    private void Workspace_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void Workspace_Drop(object sender, DragEventArgs e)
    {
        _viewModel.IsDragOver = false;
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] droppedPaths)
        {
            _viewModel.AddPaths(droppedPaths);
            e.Handled = true;
        }
    }
}
