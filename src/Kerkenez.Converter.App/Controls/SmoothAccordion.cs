using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace Kerkenez.Converter.App.Controls;

/// <summary>
/// Clips and animates expandable child content with a quick fast-out, slow-end QuarticEase curve.
/// </summary>
public sealed class SmoothAccordion : ContentControl
{
    public static readonly DependencyProperty IsExpandedProperty =
        DependencyProperty.Register(
            nameof(IsExpanded),
            typeof(bool),
            typeof(SmoothAccordion),
            new PropertyMetadata(false, OnIsExpandedChanged));

    public static readonly DependencyProperty DurationMsProperty =
        DependencyProperty.Register(
            nameof(DurationMs),
            typeof(double),
            typeof(SmoothAccordion),
            new PropertyMetadata(190d));

    private int _animationVersion;

    public SmoothAccordion()
    {
        ClipToBounds = true;
        Focusable = false;
        Visibility = Visibility.Collapsed;
        Opacity = 0d;
        Height = 0d;
        Loaded += OnLoaded;
    }

    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public double DurationMs
    {
        get => (double)GetValue(DurationMsProperty);
        set => SetValue(DurationMsProperty, value);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Snap initial state cleanly without playing a distracting open animation at startup.
        BeginAnimation(HeightProperty, null);
        BeginAnimation(OpacityProperty, null);
        if (IsExpanded)
        {
            Visibility = Visibility.Visible;
            Height = double.NaN;
            Opacity = 1d;
        }
        else
        {
            Visibility = Visibility.Collapsed;
            Height = 0d;
            Opacity = 0d;
        }
    }

    private static void OnIsExpandedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SmoothAccordion accordion)
        {
            accordion.ApplyExpandedState((bool)e.NewValue);
        }
    }

    private void ApplyExpandedState(bool expand)
    {
        var version = ++_animationVersion;

        if (!IsLoaded)
        {
            Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            Height = expand ? double.NaN : 0d;
            Opacity = expand ? 1d : 0d;
            return;
        }

        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        var heightDuration = TimeSpan.FromMilliseconds(Math.Max(60d, DurationMs));

        if (expand)
        {
            var startHeight = Visibility == Visibility.Visible && ActualHeight > 0 ? ActualHeight : 0d;
            var startOpacity = Visibility == Visibility.Visible ? Opacity : 0d;

            BeginAnimation(HeightProperty, null);
            BeginAnimation(OpacityProperty, null);
            Visibility = Visibility.Visible;

            var availableWidth = ActualWidth > 0
                ? ActualWidth
                : (Parent as FrameworkElement)?.ActualWidth > 0
                    ? ((FrameworkElement)Parent).ActualWidth
                    : 204d;

            double targetHeight = 0d;
            if (Content is UIElement contentElement)
            {
                contentElement.Measure(new Size(availableWidth, double.PositiveInfinity));
                targetHeight = contentElement.DesiredSize.Height;
            }

            if (targetHeight <= 0.5)
            {
                Height = double.NaN;
                Opacity = 1d;
                return;
            }

            Height = startHeight;
            Opacity = startOpacity;

            var heightAnim = new DoubleAnimation
            {
                From = startHeight,
                To = targetHeight,
                Duration = heightDuration,
                EasingFunction = ease
            };
            heightAnim.Completed += (_, _) =>
            {
                if (_animationVersion == version && IsExpanded)
                {
                    BeginAnimation(HeightProperty, null);
                    Height = double.NaN; // Return to Auto so dynamic children never clip.
                }
            };

            var opacityAnim = new DoubleAnimation
            {
                From = startOpacity,
                To = 1d,
                Duration = TimeSpan.FromMilliseconds(Math.Max(50d, DurationMs * 0.85)),
                EasingFunction = ease
            };

            BeginAnimation(HeightProperty, heightAnim);
            BeginAnimation(OpacityProperty, opacityAnim);
        }
        else
        {
            if (Visibility != Visibility.Visible || ActualHeight <= 0.5)
            {
                BeginAnimation(HeightProperty, null);
                BeginAnimation(OpacityProperty, null);
                Height = 0d;
                Opacity = 0d;
                Visibility = Visibility.Collapsed;
                return;
            }

            var startHeight = ActualHeight;
            var startOpacity = Opacity;

            BeginAnimation(HeightProperty, null);
            BeginAnimation(OpacityProperty, null);
            Height = startHeight;

            var heightAnim = new DoubleAnimation
            {
                From = startHeight,
                To = 0d,
                Duration = heightDuration,
                EasingFunction = ease
            };
            heightAnim.Completed += (_, _) =>
            {
                if (_animationVersion == version && !IsExpanded)
                {
                    BeginAnimation(HeightProperty, null);
                    Height = 0d;
                    Opacity = 0d;
                    Visibility = Visibility.Collapsed;
                }
            };

            var opacityAnim = new DoubleAnimation
            {
                From = startOpacity,
                To = 0d,
                Duration = TimeSpan.FromMilliseconds(Math.Max(40d, DurationMs * 0.72)),
                EasingFunction = ease
            };

            BeginAnimation(HeightProperty, heightAnim);
            BeginAnimation(OpacityProperty, opacityAnim);
        }
    }
}
