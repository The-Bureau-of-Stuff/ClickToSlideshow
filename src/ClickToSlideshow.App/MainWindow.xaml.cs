using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using ClickToSlideshow.App.State;
using ClickToSlideshow.App.ViewModels;
using ClickToSlideshow.Core.Imaging;
using ClickToSlideshow.Core.Model;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Core;

namespace ClickToSlideshow.App;

public sealed partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; }

    private static readonly ResourceLoader ResourceLoader = new();

    private SlideItem? _previewItem;

    public MainWindow(string? folderPath)
    {
        ViewModel = InitializeCommon();

        if (!string.IsNullOrWhiteSpace(folderPath))
        {
            _ = ViewModel.LoadFolderAsync(folderPath);
        }
    }

    // --list/--skipped launch path (App.xaml.cs) — an explicit file selection rather than a whole
    // folder, the eventual M6 shell-extension contract. skippedNames are files the selection
    // included but the (future) shell extension excluded as unsupported.
    public MainWindow(IReadOnlyList<string> filePaths, IReadOnlyList<string> skippedNames)
    {
        ViewModel = InitializeCommon();

        if (filePaths.Count > 0)
        {
            _ = ViewModel.LoadFilesAsync(filePaths, skippedNames);
        }
    }

    private MainViewModel InitializeCommon()
    {
        InitializeComponent();
        Title = ResourceLoader.GetString("WindowTitle");
        var viewModel = new MainViewModel(DispatcherQueue);
        RootGrid.DataContext = viewModel;

        // The native titlebar isn't part of the XAML visual tree, so it doesn't pick up the
        // client area's dark theme on its own — DWM draws it separately and defaults to light
        // regardless of what ThemeResource the rest of the window resolves to. ActualTheme
        // already reflects the system app-mode setting (no RequestedTheme override anywhere in
        // this app), so mirror it into DWM explicitly, and again on ActualThemeChanged in case
        // the user flips Windows' theme while the app is running.
        IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ApplyTitleBarTheme(hwnd, RootGrid.ActualTheme == ElementTheme.Dark);
        RootGrid.ActualThemeChanged += (sender, _) =>
            ApplyTitleBarTheme(hwnd, ((FrameworkElement)sender).ActualTheme == ElementTheme.Dark);

        AppSettingsData settings = AppSettings.Load();
        ZoomSlider.Value = settings.ZoomValue;
        viewModel.CurrentSortOrder = settings.LastSortOrder;

        // Save-on-close rather than save-on-every-drag-tick: a continuous Slider.ValueChanged
        // during a drag would otherwise hammer disk I/O for no benefit — the setting only needs
        // to survive across sessions, not live-sync mid-drag.
        Closed += (_, _) => AppSettings.Save(new AppSettingsData(ZoomSlider.Value, viewModel.CurrentSortOrder));

        return viewModel;
    }

    private const int DwmwaUseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    private static void ApplyTitleBarTheme(IntPtr hwnd, bool useDarkMode)
    {
        int value = useDarkMode ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref value, sizeof(int));
    }

    // Source of truth stays GridView.SelectedItems; this just mirrors it onto each SlideItem so
    // the DataTemplate can draw its own selection highlight (a container-level template can't
    // reach into the ContentPresenter's own templated content).
    private void SlidesGridView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        foreach (SlideItem item in e.RemovedItems.OfType<SlideItem>())
        {
            item.IsSelected = false;
        }

        foreach (SlideItem item in e.AddedItems.OfType<SlideItem>())
        {
            item.IsSelected = true;
        }
    }

    // Handled on the tile's root Grid rather than per-button: PointerEntered/Exited only fire at
    // the boundary of the element they're attached to, so attaching them here means moving the
    // pointer between the tile and its own buttons never fires Exited.
    private void Tile_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (((FrameworkElement)sender).FindName("ChromePill") is Border pill)
        {
            pill.Opacity = 1.0;
        }
    }

    private void Tile_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (((FrameworkElement)sender).FindName("ChromePill") is Border pill)
        {
            pill.Opacity = 0.55;
        }
    }

    private void UndoButton_Click(object sender, RoutedEventArgs e) => ViewModel.Undo();

    private void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Slides.Count == 0)
        {
            return;
        }

        // PlayerWindow activates itself during construction (needs to be shown before it can
        // switch to a fullscreen presenter) — nothing further to do here.
        _ = new PlayerWindow(ViewModel.CreatePlaybackSnapshot());
    }

    private bool _optionsExpanded;

    private void OptionsHeaderButton_Click(object sender, RoutedEventArgs e)
    {
        _optionsExpanded = !_optionsExpanded;
        OptionsBody.Visibility = _optionsExpanded ? Visibility.Visible : Visibility.Collapsed;
        OptionsHeaderChevron.Glyph = _optionsExpanded ? "" : "";
    }

    private void SortByName_Click(object sender, RoutedEventArgs e) => ApplySortAndPersist(SortOrder.NameNatural);

    private void SortByDateTaken_Click(object sender, RoutedEventArgs e) => ApplySortAndPersist(SortOrder.DateTaken);

    private void SortByDateModified_Click(object sender, RoutedEventArgs e) => ApplySortAndPersist(SortOrder.DateModified);

    private void ReverseOrder_Click(object sender, RoutedEventArgs e) => ViewModel.ReverseOrder();

    private void ApplySortAndPersist(SortOrder order)
    {
        ViewModel.ApplySort(order);
        AppSettings.Save(new AppSettingsData(ZoomSlider.Value, order));
    }

    private void RotateButton_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is SlideItem item)
        {
            ViewModel.RotateSelected([item], clockwise: true);
        }
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is SlideItem item)
        {
            ViewModel.RemoveSelected([item]);
        }
    }

    // NumberBox's Minimum=0 doubles as "use the project default" (SlideItem.DurationMsOrZero) —
    // 0 or NaN both clear the override rather than writing a nonsensical zero-length slide.
    private void DurationNumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (sender.Tag is SlideItem item)
        {
            item.DurationMs = double.IsNaN(args.NewValue) || args.NewValue <= 0 ? null : (int)args.NewValue;
        }
    }

    // ValueChanged handlers, not TwoWay x:Bind: NumberBox.Value is a double and both VM
    // properties are int — TwoWay x:Bind needs an implicit conversion in both directions, and
    // double-to-int narrowing isn't one. OneWay display binding (XAML) + this handler for the
    // write-back avoids the compile failure that would otherwise cause.
    private void DefaultSlideMsNumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (ViewModel is not null && !double.IsNaN(args.NewValue))
        {
            ViewModel.DefaultSlideMs = (int)args.NewValue;
        }
    }

    private void TransitionMsNumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (ViewModel is not null && !double.IsNaN(args.NewValue))
        {
            ViewModel.TransitionMs = (int)args.NewValue;
        }
    }

    private async void Tile_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // DoubleTapped is routed and bubbles from the chrome buttons up through this tile's root
        // Grid — a Button's Click handler doesn't mark it handled, so two quick clicks on
        // Preview/Rotate/Remove/set-duration also opened the preview underneath. Ignore
        // double-taps that originated inside a button rather than on the tile/image itself.
        if (e.OriginalSource is DependencyObject originalSource && HasButtonAncestor(originalSource))
        {
            return;
        }

        if (((FrameworkElement)sender).Tag is SlideItem item)
        {
            await ShowPreviewAsync(item);
        }
    }

    private static bool HasButtonAncestor(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is Button)
            {
                return true;
            }
        }

        return false;
    }

    private async void PreviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is SlideItem item)
        {
            await ShowPreviewAsync(item);
        }
    }

    private async Task ShowPreviewAsync(SlideItem item)
    {
        try
        {
            byte[] bytes = await SlideImageInspector.GetThumbnailAsync(item.SourcePath, requestedLongEdge: 1600);

            var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);

            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);

            _previewItem = item;
            PreviewImage.Source = bitmap;
            PreviewImageRotation.Angle = item.RotationDegrees;
            PreviewOverlay.Visibility = Visibility.Visible;
            UpdatePreviewIndicator();
        }
        catch (Exception)
        {
            // Preview is best-effort — leave the overlay closed on failure rather than crash.
        }
    }

    // Left/Right while the overlay is open (wired from SlidesGridView_KeyDown) — clamps at the
    // ends rather than wrapping, the less surprising choice for stepping through a finite order.
    private async Task StepPreviewAsync(int delta)
    {
        if (_previewItem is null)
        {
            return;
        }

        int index = ViewModel.Slides.IndexOf(_previewItem);
        int target = index + delta;
        if (index < 0 || target < 0 || target >= ViewModel.Slides.Count)
        {
            return;
        }

        await ShowPreviewAsync(ViewModel.Slides[target]);
    }

    private void UpdatePreviewIndicator()
    {
        if (_previewItem is null)
        {
            return;
        }

        int index = ViewModel.Slides.IndexOf(_previewItem);
        PreviewIndicatorText.Text = string.Format(
            ResourceLoader.GetString("PreviewIndicatorFormat"), index + 1, ViewModel.Slides.Count);
    }

    private void PreviewOverlay_Tapped(object sender, TappedRoutedEventArgs e) => ClosePreview();

    private void PreviewCloseButton_Click(object sender, RoutedEventArgs e) => ClosePreview();

    private void PreviewRotateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_previewItem is not null)
        {
            ViewModel.RotateSelected([_previewItem], clockwise: true);
            PreviewImageRotation.Angle = _previewItem.RotationDegrees;
        }
    }

    // The overlay's own Background is Tapped-enabled to close on click-outside — since Tapped
    // bubbles, a control placed inside the overlay (close button, rotate button) needs to stop
    // that bubble or every click on them would also close the overlay it just acted on.
    private void StopTappedPropagation(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    private void ClosePreview()
    {
        PreviewOverlay.Visibility = Visibility.Collapsed;
        PreviewImage.Source = null;
        _previewItem = null;
    }

    // ComboBox's SelectedIndex="0" in XAML fires SelectionChanged synchronously during
    // InitializeComponent() — before the constructor below has assigned ViewModel — so these
    // guard against a null ViewModel rather than relying on ordering.
    //
    // Read via each ComboBoxItem's Tag rather than SelectedIndex — the Tag names the enum member
    // directly, so reordering or inserting a ComboBoxItem in XAML can't silently desync from the
    // enum the way a positional index cast could. Each ComboBox's item order is chosen so index 0
    // matches SlideshowProject's own default for that property (see MainWindow.xaml).
    private static T SelectedOption<T>(ComboBox combo) where T : struct, Enum =>
        Enum.Parse<T>((string)((ComboBoxItem)combo.SelectedItem).Tag);

    private void TransitionKindCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.TransitionKind = SelectedOption<TransitionKind>(TransitionKindCombo);
        }
    }

    private void ResolutionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.Resolution = SelectedOption<Resolution>(ResolutionCombo);
        }
    }

    private void FitModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.FitMode = SelectedOption<FitMode>(FitModeCombo);
        }
    }

    private void AudioMatchCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.AudioMatch = SelectedOption<AudioMatch>(AudioMatchCombo);
        }
    }

    private async void ChooseFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add("*");

        StorageFolder? folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            await ViewModel.LoadFolderAsync(folder.Path);
        }
    }

    private async void AddAudioButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { ViewMode = PickerViewMode.List };
        picker.FileTypeFilter.Add(".mp3");
        picker.FileTypeFilter.Add(".wav");
        picker.FileTypeFilter.Add(".flac");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));

        IReadOnlyList<StorageFile> files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0)
        {
            await ViewModel.AddAudioTracksAsync(files.Select(f => f.Path).ToList());
        }
    }

    private void RemoveAudioTrackButton_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is AudioTrackItem item)
        {
            ViewModel.RemoveAudioTrack(item);
        }
    }

    private void SlidesGridView_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(CoreVirtualKeyStates.Down);
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(CoreVirtualKeyStates.Down);

        var selected = SlidesGridView.SelectedItems.OfType<SlideItem>().ToList();

        switch (e.Key)
        {
            case VirtualKey.Escape:
                ClosePreview();
                e.Handled = true;
                break;

            case VirtualKey.Left when !ctrl && PreviewOverlay.Visibility == Visibility.Visible:
                _ = StepPreviewAsync(-1);
                e.Handled = true;
                break;

            case VirtualKey.Right when !ctrl && PreviewOverlay.Visibility == Visibility.Visible:
                _ = StepPreviewAsync(1);
                e.Handled = true;
                break;

            case VirtualKey.Left when ctrl:
                ViewModel.MoveSelected(selected, -1);
                e.Handled = true;
                break;

            case VirtualKey.Right when ctrl:
                ViewModel.MoveSelected(selected, 1);
                e.Handled = true;
                break;

            case VirtualKey.R:
                ViewModel.RotateSelected(selected, clockwise: !shift);
                e.Handled = true;
                break;

            case VirtualKey.Delete:
                ViewModel.RemoveSelected(selected);
                e.Handled = true;
                break;

            case VirtualKey.Z when ctrl:
                ViewModel.Undo();
                e.Handled = true;
                break;

            case VirtualKey.A when ctrl:
                SlidesGridView.SelectAll();
                e.Handled = true;
                break;
        }
    }
}
