using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Runtime.InteropServices.WindowsRuntime;
using ClickToSlideshow.App.Diagnostics;
using ClickToSlideshow.App.State;
using ClickToSlideshow.Core;
using ClickToSlideshow.Core.Imaging;
using ClickToSlideshow.Core.Model;
using ClickToSlideshow.Core.Pptx;
using ClickToSlideshow.Core.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Storage;
using Windows.Storage.Streams;

namespace ClickToSlideshow.App.ViewModels;

public partial class MainViewModel : ObservableObject
{
    // §4.4's in-box + free-Store-codec-pack + HEIF tiers. RAW is deliberately excluded — it needs
    // its own thumbnail-concurrency policy (§5: "RAW is the exception that will break the
    // thumbnail budget"), a real behavioural difference, not just an extension-list entry, so it's
    // deferred rather than half-supported. .gif is deliberately excluded per spec §4.4 (silently
    // taking frame 0 is worse than not offering it). HEIC/WEBP/AVIF are included even though their
    // codecs may not be installed — DescribeLoadError below turns that into an actionable per-tile
    // message rather than a load failure, so there's no reason to pre-filter based on what happens
    // to be installed on the current machine.
    private static readonly string[] SupportedImageExtensions =
        [".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".tif", ".tiff", ".jxr", ".wdp", ".webp", ".avif", ".heic", ".heif"];

    // §4.4's natively-handled tier only. .m4a/.aac/.wma/.ogg/.opus need a MediaTranscoder import
    // pass MediaCompositionAudioMuxer doesn't have yet — deferred, not silently supported wrong.
    private static readonly string[] SupportedAudioExtensions = [".mp3", ".wav", ".flac"];

    private const int MaxConcurrentThumbnailLoads = 4;

    // WIC's "no codec registered for this container" HRESULT — see SupportedImageExtensions.
    private const int WinCodecErrComponentNotFound = unchecked((int)0x88982F50);

    private static readonly ResourceLoader ResourceLoader = new();

    private readonly SlideshowProject _project = new();
    private readonly UndoStack<Action> _undoStack = new(capacity: 20);
    private readonly SemaphoreSlim _thumbnailSemaphore = new(MaxConcurrentThumbnailLoads);
    private readonly DispatcherQueue _dispatcherQueue;

    // Set around every programmatic Slides/AudioTracks mutation that already records its own undo
    // entry, so the CollectionChanged handlers below don't double-record it. Left false only while
    // the grid's own drag-reorder is mutating Slides directly — that's the one case this VM didn't
    // initiate itself.
    private bool _suppressCollectionTracking;

    public MainViewModel(DispatcherQueue dispatcherQueue)
    {
        _dispatcherQueue = dispatcherQueue;
        Slides.CollectionChanged += OnSlidesCollectionChanged;
        AudioTracks.CollectionChanged += OnAudioTracksCollectionChanged;

        // Constructor-time only — assigning the backing fields directly (not the generated
        // property setters) so this doesn't fire RecomputeRuntime before Slides/AudioTracks exist.
        _defaultSlideMs = _project.DefaultSlideMs;
        _transitionKind = _project.TransitionKind;
        _transitionMs = _project.TransitionMs;
        _resolution = _project.Resolution;
        _fitMode = _project.FitMode;
        _backgroundColor = _project.BackgroundColor;
        _audioMatch = _project.AudioMatch;
    }

    public ObservableCollection<SlideItem> Slides { get; } = new();

    public ObservableCollection<AudioTrackItem> AudioTracks { get; } = new();

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    // Files the (future) shell extension's selection included but excluded as unsupported —
    // surfaced here rather than silently dropped. Only populated via the --list launch path;
    // a plain folder load filters silently, same asymmetry as Img2PDF's LoadFolderAsync/
    // LoadFilesAsync (a whole-folder scan naturally contains irrelevant files; an explicit
    // selection the user made is worth reporting skips for).
    [ObservableProperty]
    private bool _hasSkippedFiles;

    [ObservableProperty]
    private string? _skippedFilesMessage;

    // Grid empty state — Slides only, deliberately not ANDed with AudioTracks: "an audio-only
    // selection opens the editor with the track loaded and an empty grid" is a real acceptance
    // criterion, so an audio-only load must still show the grid's empty state.
    [ObservableProperty]
    private bool _showEmptyState = true;

    // Audio strip's own empty state — separate from the grid's, since the two are independent
    // (a slides-only load shows a populated grid next to an empty audio strip, and vice versa).
    [ObservableProperty]
    private bool _showEmptyAudioState = true;

    // Project-settings proxies (Options expander, spec §4.3) — each write-through to the held
    // SlideshowProject and recompute the runtime bar. TransitionMs < DefaultSlideMs (spec §4.2)
    // is enforced by MainWindow's options-expander UI, not here.
    [ObservableProperty]
    private int _defaultSlideMs;

    partial void OnDefaultSlideMsChanged(int value)
    {
        _project.DefaultSlideMs = value;
        RecomputeRuntime();
    }

    [ObservableProperty]
    private TransitionKind _transitionKind;

    partial void OnTransitionKindChanged(TransitionKind value) => _project.TransitionKind = value;

    [ObservableProperty]
    private int _transitionMs;

    partial void OnTransitionMsChanged(int value)
    {
        _project.TransitionMs = value;
        RecomputeRuntime();
    }

    [ObservableProperty]
    private Resolution _resolution;

    partial void OnResolutionChanged(Resolution value) => _project.Resolution = value;

    [ObservableProperty]
    private FitMode _fitMode;

    partial void OnFitModeChanged(FitMode value) => _project.FitMode = value;

    [ObservableProperty]
    private Windows.UI.Color _backgroundColor;

    partial void OnBackgroundColorChanged(Windows.UI.Color value) => _project.BackgroundColor = value;

    [ObservableProperty]
    private AudioMatch _audioMatch;

    partial void OnAudioMatchChanged(AudioMatch value)
    {
        _project.AudioMatch = value;
        RecomputeRuntime();
    }

    // Runtime bar (spec §4.3) — recomputed at every mutation that could change either value:
    // slide add/remove/reorder, duration edits, transition timing, and audio track changes.
    // Bar widths and the summary text are computed here rather than in MainWindow's XAML: x:Bind
    // function/converter bindings are unreliable with a Window (not FrameworkElement) code-behind
    // root (see MainWindow.xaml's ErrorMessage binding comment for the same limitation), so the
    // view stays a plain {Binding} consumer of already-computed display values instead.
    private const double RuntimeBarMaxWidth = 400.0;

    [ObservableProperty]
    private int _runtimeMs;

    [ObservableProperty]
    private int _audioLengthMs;

    [ObservableProperty]
    private double _runtimeBarWidth;

    [ObservableProperty]
    private double _audioBarWidth;

    [ObservableProperty]
    private string _runtimeSummaryText = "";

    // Remembered last-used choice — set once at startup from AppSettings by MainWindow before any
    // load call, and re-applied after the initial (always-natural) load completes. See LoadSlidesAsync.
    [ObservableProperty]
    private SortOrder _currentSortOrder = SortOrder.NameNatural;

    public string? FolderPath { get; private set; }

    // Snapshot for the M3 player: _project stays private and keeps being mutated in place by
    // RenumberSlides/RenumberAudioTracks, so a still-open editor's later edits must never reach
    // an in-flight playback session. SlideshowRenderer.EffectiveProject clones (and applies
    // FitSlides scaling identically to the MP4 exporter).
    internal SlideshowProject CreatePlaybackSnapshot() => SlideshowRenderer.EffectiveProject(_project);

    // For project-JSON save: unlike CreatePlaybackSnapshot, this must NOT apply FitSlides scaling
    // — a saved project has to round-trip the user's own stored per-slide durations exactly
    // (spec §4.2), not the values scaled for the current audio track.
    internal SlideshowProject CreateSaveSnapshot() => SlideshowRenderer.Clone(_project);

    internal Task RenderVideoAsync(string outputPath, IProgress<double>? progress, CancellationToken cancellationToken) =>
        SlideshowRenderer.RenderAsync(CreatePlaybackSnapshot(), outputPath, progress: progress, cancellationToken: cancellationToken);

    internal void SaveProjectJson(string outputPath) => SlideshowProjectFile.Save(CreateSaveSnapshot(), outputPath);

    // Unscaled, like SaveProjectJson — WriteAsync applies EffectiveProject internally for its own
    // rendering (so the deck's timings still match what Play/Save Video would show) but embeds
    // this original snapshot in its custom XML part, so reopening the PPTX restores the user's
    // exact authored durations rather than whatever FitSlides scaled them to (spec §4.2: "never
    // rewrites the stored per-slide values" — the same invariant JSON save already honours).
    internal Task RenderPptxAsync(string outputPath, CancellationToken cancellationToken) =>
        PptxSlideshowWriter.WriteAsync(CreateSaveSnapshot(), outputPath, cancellationToken);

    // Replaces the current project outright (Slides/AudioTracks cleared first) — unlike
    // LoadSlidesAsync, which only ever runs against a fresh, empty VM, Open can be clicked with a
    // project already loaded. No unsaved-changes prompt: flagged as a known gap, not silently cut.
    // Accepts both project-JSON and PPTX (round-trip via its embedded custom XML part, spec §4.8) —
    // dispatched by extension since both reconstruct the same SlideshowProject shape.
    internal async Task LoadProjectAsync(string projectPath)
    {
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            SlideshowProject loaded = string.Equals(Path.GetExtension(projectPath), ".pptx", StringComparison.OrdinalIgnoreCase)
                ? PptxProjectReader.ReadEmbeddedProject(projectPath)
                : SlideshowProjectFile.Load(projectPath);
            FolderPath = Path.GetDirectoryName(projectPath);

            DefaultSlideMs = loaded.DefaultSlideMs;
            TransitionKind = loaded.TransitionKind;
            TransitionMs = loaded.TransitionMs;
            Resolution = loaded.Resolution;
            FitMode = loaded.FitMode;
            BackgroundColor = loaded.BackgroundColor;
            AudioMatch = loaded.AudioMatch;

            List<AudioTrack> foundAudioTracks = [];
            List<string> missingAudioNames = [];
            foreach (AudioTrack track in loaded.AudioTracks)
            {
                if (File.Exists(track.SourcePath))
                {
                    foundAudioTracks.Add(track);
                }
                else
                {
                    missingAudioNames.Add(Path.GetFileName(track.SourcePath));
                }
            }

            SetSkippedFiles(missingAudioNames, "MissingAudioTracksFormat");

            _suppressCollectionTracking = true;
            Slides.Clear();
            AudioTracks.Clear();
            foreach (Slide slide in loaded.Slides)
            {
                Slides.Add(new SlideItem(slide));
            }

            foreach (AudioTrack track in foundAudioTracks)
            {
                AudioTracks.Add(new AudioTrackItem(track));
            }
            _suppressCollectionTracking = false;
            RenumberSlides();
            RenumberAudioTracks();
            _undoStack.Clear();

            // Missing image sources surface here as a per-tile HasError (same codec-missing path
            // LoadSlideAsync already handles) — no separate upfront existence check needed.
            await Task.WhenAll(Slides.Select(LoadSlideAsync));
        }
        catch (Exception ex)
        {
            AppLog.LogError("LoadProjectAsync", ex);
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    public static bool IsSupportedImage(string path) =>
        SupportedImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static bool IsSupportedAudio(string path) =>
        SupportedAudioExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> SupportedFileTypeFilters =>
        [.. SupportedImageExtensions, .. SupportedAudioExtensions];

    public async Task LoadFolderAsync(string folderPath)
    {
        FolderPath = folderPath;

        // Directory.EnumerateFiles validates the path eagerly (throws synchronously at the call
        // site, not lazily during enumeration) — catch it here rather than letting it escape the
        // fire-and-forget call in MainWindow's constructor.
        List<string> paths;
        try
        {
            paths = Directory.EnumerateFiles(folderPath).ToList();
        }
        catch (Exception ex)
        {
            AppLog.LogError("LoadFolderAsync", ex);
            ErrorMessage = ex.Message;
            return;
        }

        await LoadSlidesAsync(paths);
    }

    // Explicit file list from the shell extension's temp-file handshake (M6) or a hand-built
    // .list file for dev testing. Mixed images and audio, per the decisions doc's combined
    // image+audio extension table.
    public Task LoadFilesAsync(IReadOnlyList<string> filePaths, IReadOnlyList<string> skippedNames)
    {
        FolderPath = filePaths.Count > 0 ? Path.GetDirectoryName(filePaths[0]) : null;
        SetSkippedFiles(skippedNames);
        return LoadSlidesAsync(filePaths);
    }

    private void SetSkippedFiles(IReadOnlyList<string> skippedNames, string formatResourceKey = "SkippedFilesFormat")
    {
        HasSkippedFiles = skippedNames.Count > 0;
        SkippedFilesMessage = HasSkippedFiles
            ? string.Format(
                ResourceLoader.GetString(formatResourceKey), skippedNames.Count, string.Join(", ", skippedNames))
            : null;
    }

    private async Task LoadSlidesAsync(IEnumerable<string> paths)
    {
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            List<string> imagePaths = paths.Where(IsSupportedImage).OrderBy(p => p, NaturalSortComparer.Instance).ToList();
            List<string> audioPaths = paths.Where(IsSupportedAudio).ToList();

            _suppressCollectionTracking = true;
            foreach (string path in imagePaths)
            {
                int rotation = await SlideImageLoader.DetectExifRotationDegreesAsync(path);
                var slide = new Slide { SourcePath = path, RotationDegrees = rotation };
                Slides.Add(new SlideItem(slide));
            }

            foreach (string path in audioPaths)
            {
                AudioTracks.Add(new AudioTrackItem(await BuildAudioTrackAsync(path)));
            }
            _suppressCollectionTracking = false;
            RenumberSlides();
            RenumberAudioTracks();
            _undoStack.Clear();

            await Task.WhenAll(Slides.Select(LoadSlideAsync));

            // Initial order is always natural sort; re-apply a remembered non-default choice now
            // that per-slide metadata (dates) exists. Skipped for NameNatural to avoid a redundant
            // no-op resort (and an unnecessary undo-stack entry) on every load.
            if (CurrentSortOrder != SortOrder.NameNatural)
            {
                ApplySort(CurrentSortOrder);
            }
        }
        catch (Exception ex)
        {
            AppLog.LogError("LoadSlidesAsync", ex);
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private static async Task<AudioTrack> BuildAudioTrackAsync(string path)
    {
        StorageFile file = await StorageFile.GetFileFromPathAsync(path);
        var musicProperties = await file.Properties.GetMusicPropertiesAsync();
        return new AudioTrack { SourcePath = path, DurationMs = (int)musicProperties.Duration.TotalMilliseconds };
    }

    public void ApplySort(SortOrder order)
    {
        CurrentSortOrder = order;
        ApplyOrder(ComputeSortedOrder(order));
    }

    private List<SlideItem> ComputeSortedOrder(SortOrder order)
    {
        IOrderedEnumerable<SlideItem> ordered = order switch
        {
            SortOrder.DateTaken => Slides.OrderBy(s => s.DateTaken ?? s.FileModifiedUtc),
            SortOrder.DateModified => Slides.OrderBy(s => s.FileModifiedUtc),
            _ => Slides.OrderBy(s => s.FileName, NaturalSortComparer.Instance),
        };
        return ordered.ToList();
    }

    public void ReverseOrder() => ApplyOrder(Slides.Reverse().ToList());

    // Shared by ApplySort/ReverseOrder — same pattern as RemoveSelected/MoveSelected: clear and
    // re-add under _suppressCollectionTracking so the whole reorder is one undo step, not one
    // per moved item.
    private void ApplyOrder(List<SlideItem> newOrder)
    {
        List<SlideItem> previous = Slides.ToList();

        _suppressCollectionTracking = true;
        Slides.Clear();
        foreach (SlideItem item in newOrder)
        {
            Slides.Add(item);
        }
        _suppressCollectionTracking = false;
        RenumberSlides();

        _undoStack.Push(() =>
        {
            _suppressCollectionTracking = true;
            Slides.Clear();
            foreach (SlideItem item in previous)
            {
                Slides.Add(item);
            }
            _suppressCollectionTracking = false;
            RenumberSlides();
        });
    }

    public void RotateSelected(IReadOnlyList<SlideItem> selected, bool clockwise)
    {
        if (selected.Count == 0)
        {
            return;
        }

        Dictionary<SlideItem, int> previous = selected.ToDictionary(item => item, item => item.RotationDegrees);
        foreach (SlideItem item in selected)
        {
            if (clockwise)
            {
                item.RotateClockwise();
            }
            else
            {
                item.RotateCounterClockwise();
            }
        }

        _undoStack.Push(() =>
        {
            foreach ((SlideItem item, int degrees) in previous)
            {
                item.RotationDegrees = degrees;
            }
        });
    }

    public void RemoveSelected(IReadOnlyList<SlideItem> selected)
    {
        List<(SlideItem Item, int Index)> removed = selected
            .Select(item => (Item: item, Index: Slides.IndexOf(item)))
            .Where(x => x.Index >= 0)
            .OrderBy(x => x.Index)
            .ToList();

        if (removed.Count == 0)
        {
            return;
        }

        _suppressCollectionTracking = true;
        foreach ((SlideItem item, _) in removed)
        {
            Slides.Remove(item);
        }
        _suppressCollectionTracking = false;
        RenumberSlides();

        _undoStack.Push(() =>
        {
            _suppressCollectionTracking = true;
            foreach ((SlideItem item, int index) in removed)
            {
                Slides.Insert(Math.Min(index, Slides.Count), item);
            }
            _suppressCollectionTracking = false;
            RenumberSlides();
        });
    }

    // Ctrl+Left/Right: shifts the whole selection by one slot. If any selected tile is already at
    // the boundary in that direction, the whole move is a no-op rather than partially shifting.
    public void MoveSelected(IReadOnlyList<SlideItem> selected, int delta)
    {
        if (delta is not (-1 or 1))
        {
            return;
        }

        List<int> indices = selected
            .Select(item => Slides.IndexOf(item))
            .Where(i => i >= 0)
            .OrderBy(i => i)
            .ToList();

        if (indices.Count == 0)
        {
            return;
        }

        if (delta > 0)
        {
            indices.Reverse();
        }

        foreach (int index in indices)
        {
            int target = index + delta;
            if (target < 0 || target >= Slides.Count)
            {
                return;
            }
        }

        var moves = new List<(int From, int To)>();
        _suppressCollectionTracking = true;
        foreach (int index in indices)
        {
            int target = index + delta;
            Slides.Move(index, target);
            moves.Add((index, target));
        }
        _suppressCollectionTracking = false;
        RenumberSlides();

        _undoStack.Push(() =>
        {
            _suppressCollectionTracking = true;
            for (int i = moves.Count - 1; i >= 0; i--)
            {
                Slides.Move(moves[i].To, moves[i].From);
            }
            _suppressCollectionTracking = false;
            RenumberSlides();
        });
    }

    public async Task AddAudioTracksAsync(IReadOnlyList<string> paths)
    {
        List<string> supported = paths.Where(IsSupportedAudio).ToList();
        if (supported.Count == 0)
        {
            return;
        }

        List<AudioTrackItem> added = [];
        foreach (string path in supported)
        {
            added.Add(new AudioTrackItem(await BuildAudioTrackAsync(path)));
        }

        _suppressCollectionTracking = true;
        foreach (AudioTrackItem item in added)
        {
            AudioTracks.Add(item);
        }
        _suppressCollectionTracking = false;
        RenumberAudioTracks();

        _undoStack.Push(() =>
        {
            _suppressCollectionTracking = true;
            foreach (AudioTrackItem item in added)
            {
                AudioTracks.Remove(item);
            }
            _suppressCollectionTracking = false;
            RenumberAudioTracks();
        });
    }

    public void RemoveAudioTrack(AudioTrackItem item)
    {
        int index = AudioTracks.IndexOf(item);
        if (index < 0)
        {
            return;
        }

        _suppressCollectionTracking = true;
        AudioTracks.RemoveAt(index);
        _suppressCollectionTracking = false;
        RenumberAudioTracks();

        _undoStack.Push(() =>
        {
            _suppressCollectionTracking = true;
            AudioTracks.Insert(Math.Min(index, AudioTracks.Count), item);
            _suppressCollectionTracking = false;
            RenumberAudioTracks();
        });
    }

    public void Undo()
    {
        if (_undoStack.TryPop(out Action? action))
        {
            action?.Invoke();
        }
    }

    private void OnSlidesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_suppressCollectionTracking)
        {
            return;
        }

        // GridView's own drag-reorder mutated Slides directly — record the inverse ourselves.
        if (e.Action == NotifyCollectionChangedAction.Move)
        {
            int oldIndex = e.OldStartingIndex;
            int newIndex = e.NewStartingIndex;
            _undoStack.Push(() =>
            {
                _suppressCollectionTracking = true;
                Slides.Move(newIndex, oldIndex);
                _suppressCollectionTracking = false;
                RenumberSlides();
            });
        }

        RenumberSlides();
    }

    private void OnAudioTracksCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_suppressCollectionTracking)
        {
            return;
        }

        if (e.Action == NotifyCollectionChangedAction.Move)
        {
            int oldIndex = e.OldStartingIndex;
            int newIndex = e.NewStartingIndex;
            _undoStack.Push(() =>
            {
                _suppressCollectionTracking = true;
                AudioTracks.Move(newIndex, oldIndex);
                _suppressCollectionTracking = false;
                RenumberAudioTracks();
            });
        }

        RenumberAudioTracks();
    }

    // The one place called after every single Slides mutation (load, remove, sort, reorder, and
    // each operation's undo) — the single choke point for keeping ShowEmptyState and the held
    // SlideshowProject's Slides list in sync with the ObservableCollection's current order.
    private void RenumberSlides()
    {
        ShowEmptyState = Slides.Count == 0;

        for (int i = 0; i < Slides.Count; i++)
        {
            Slides[i].SlideNumber = i + 1;
        }

        _project.Slides.Clear();
        _project.Slides.AddRange(Slides.Select(s => s.Slide));
        RecomputeRuntime();
    }

    private void RenumberAudioTracks()
    {
        ShowEmptyAudioState = AudioTracks.Count == 0;

        _project.AudioTracks.Clear();
        _project.AudioTracks.AddRange(AudioTracks.Select(a => a.Track));
        RecomputeRuntime();
    }

    private void RecomputeRuntime()
    {
        RuntimeMs = (int)_project.Runtime.TotalMilliseconds;
        AudioLengthMs = AudioTracks.Sum(t => t.DurationMs);

        int longer = Math.Max(RuntimeMs, AudioLengthMs);
        RuntimeBarWidth = longer == 0 ? 0 : RuntimeBarMaxWidth * RuntimeMs / longer;
        AudioBarWidth = longer == 0 ? 0 : RuntimeBarMaxWidth * AudioLengthMs / longer;

        RuntimeSummaryText = $"{FormatDuration(RuntimeMs)} show / {FormatDuration(AudioLengthMs)} audio";
    }

    internal static string FormatDuration(int milliseconds)
    {
        var span = TimeSpan.FromMilliseconds(milliseconds);
        return span.Hours > 0
            ? $"{span.Hours}:{span.Minutes:D2}:{span.Seconds:D2}"
            : $"{span.Minutes}:{span.Seconds:D2}";
    }

    private async Task LoadSlideAsync(SlideItem item)
    {
        await _thumbnailSemaphore.WaitAsync();
        try
        {
            SlideInfo info = await SlideImageInspector.InspectAsync(item.SourcePath);
            byte[] thumbnailBytes = await SlideImageInspector.GetThumbnailAsync(item.SourcePath);

            _dispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    var stream = new InMemoryRandomAccessStream();
                    await stream.WriteAsync(thumbnailBytes.AsBuffer());
                    stream.Seek(0);

                    var bitmap = new BitmapImage();
                    await bitmap.SetSourceAsync(stream);

                    item.ApplySlideInfo(info);
                    item.ThumbnailSource = bitmap;
                    item.IsLoading = false;
                }
                catch (Exception)
                {
                    item.HasError = true;
                    item.IsLoading = false;
                }
            });
        }
        catch (Exception ex)
        {
            // Per-tile error state, not a crash — corrupt/unreadable source files shouldn't take
            // down the whole load. Warning, not error: an individual bad file is expected
            // user-data noise, not an app defect worth treating the same as an unhandled exception.
            AppLog.LogWarning("LoadSlideAsync", $"{item.FileName}: {ex}");
            (string detail, Uri? storeLinkUri) = DescribeLoadError(ex, item.SourcePath);
            _dispatcherQueue.TryEnqueue(() =>
            {
                item.HasError = true;
                item.ErrorDetail = detail;
                item.ErrorStoreLinkUri = storeLinkUri;
                item.IsLoading = false;
            });
        }
        finally
        {
            _thumbnailSemaphore.Release();
        }
    }

    private static (string Message, Uri? StoreLinkUri) DescribeLoadError(Exception ex, string sourcePath)
    {
        // Checked directly (not by exception type) since a reopened project makes "the source
        // moved or was deleted" a first-class scenario, and WinRT's own exception shape for a
        // missing file isn't consistent enough to pattern-match on reliably.
        if (!File.Exists(sourcePath))
        {
            return (ResourceLoader.GetString("SourceFileMissingMessage"), null);
        }

        if (ex.HResult == WinCodecErrComponentNotFound &&
            CodecFixLinks.GetFixLink(Path.GetExtension(sourcePath)) is (string messageKey, Uri storeLinkUri))
        {
            return (ResourceLoader.GetString(messageKey), storeLinkUri);
        }

        return (ex.Message, null);
    }
}
