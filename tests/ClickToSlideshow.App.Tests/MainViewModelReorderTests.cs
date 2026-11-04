using ClickToSlideshow.App.ViewModels;
using ClickToSlideshow.Core.Model;

namespace ClickToSlideshow.App.Tests;

// MoveSelected/RemoveSelected's index arithmetic (multi-select iteration order, undo
// reinsertion at the original index) is easy to get subtly wrong and reachable without a live
// DispatcherQueue — MainViewModel's constructor only stores it, and neither method under test
// touches it (only LoadSlideAsync's decode callback does).
public class MainViewModelReorderTests
{
    private static MainViewModel CreateViewModelWithSlides(params string[] paths)
    {
        var viewModel = new MainViewModel(null!);
        foreach (string path in paths)
        {
            viewModel.Slides.Add(new SlideItem(new Slide { SourcePath = path }));
        }

        return viewModel;
    }

    private static List<string> SourcePaths(MainViewModel viewModel) =>
        viewModel.Slides.Select(s => s.SourcePath).ToList();

    [Fact]
    public void MoveSelected_SingleItemRight_MovesOneSlotRight()
    {
        MainViewModel viewModel = CreateViewModelWithSlides("a", "b", "c");
        SlideItem b = viewModel.Slides[1];

        viewModel.MoveSelected([b], delta: 1);

        Assert.Equal(["a", "c", "b"], SourcePaths(viewModel));
    }

    [Fact]
    public void MoveSelected_ItemAlreadyAtBoundary_LeavesOrderUnchanged()
    {
        MainViewModel viewModel = CreateViewModelWithSlides("a", "b", "c");
        SlideItem c = viewModel.Slides[2];

        viewModel.MoveSelected([c], delta: 1);

        Assert.Equal(["a", "b", "c"], SourcePaths(viewModel));
    }

    // Regression guard for the reverse-iteration-when-shifting-right requirement: moving two
    // selected items right by one slot must preserve their relative order (A before B), not
    // swap them or clobber one with the other's index mid-move.
    [Fact]
    public void MoveSelected_TwoAdjacentItemsRight_PreservesRelativeOrder()
    {
        MainViewModel viewModel = CreateViewModelWithSlides("a", "b", "c");
        SlideItem a = viewModel.Slides[0];
        SlideItem b = viewModel.Slides[1];

        viewModel.MoveSelected([a, b], delta: 1);

        Assert.Equal(["c", "a", "b"], SourcePaths(viewModel));
    }

    [Fact]
    public void MoveSelected_ThenUndo_RestoresOriginalOrder()
    {
        MainViewModel viewModel = CreateViewModelWithSlides("a", "b", "c");
        SlideItem b = viewModel.Slides[1];
        viewModel.MoveSelected([b], delta: 1);

        viewModel.Undo();

        Assert.Equal(["a", "b", "c"], SourcePaths(viewModel));
    }

    [Fact]
    public void RemoveSelected_RemovesOnlyTheSelectedItem()
    {
        MainViewModel viewModel = CreateViewModelWithSlides("a", "b", "c");
        SlideItem b = viewModel.Slides[1];

        viewModel.RemoveSelected([b]);

        Assert.Equal(["a", "c"], SourcePaths(viewModel));
    }

    // Regression guard for the "insert at Math.Min(originalIndex, Count)" undo logic: removing
    // two non-adjacent items and undoing must reinsert each at its own original index, not just
    // append both at the end or swap their positions.
    [Fact]
    public void RemoveSelected_MultipleNonAdjacent_ThenUndo_ReinsertsAtOriginalIndices()
    {
        MainViewModel viewModel = CreateViewModelWithSlides("a", "b", "c");
        SlideItem a = viewModel.Slides[0];
        SlideItem c = viewModel.Slides[2];
        viewModel.RemoveSelected([a, c]);
        Assert.Equal(["b"], SourcePaths(viewModel));

        viewModel.Undo();

        Assert.Equal(["a", "b", "c"], SourcePaths(viewModel));
    }

    // The grid and audio list reorder by RemoveAt then Insert, never Move — the shape these tests
    // replay. Undo used to listen only for Move, so a drag could never be undone.
    private static void DragWithin<T>(IList<T> items, int from, int to)
    {
        T item = items[from];
        items.RemoveAt(from);
        items.Insert(to, item);
    }

    [Fact]
    public void SlideDrag_ThenUndo_RestoresOriginalOrder()
    {
        MainViewModel viewModel = CreateViewModelWithSlides("a", "b", "c");

        viewModel.BeginSlideDrag();
        DragWithin(viewModel.Slides, from: 0, to: 2);
        viewModel.EndDrag();
        Assert.Equal(["b", "c", "a"], SourcePaths(viewModel));

        viewModel.Undo();

        Assert.Equal(["a", "b", "c"], SourcePaths(viewModel));
    }

    // A multi-item drag is several Remove/Insert pairs. One Undo must take back the whole drag,
    // and the next Undo must reach the step before it rather than another part of the drag.
    [Fact]
    public void MultiItemSlideDrag_IsOneUndoStep()
    {
        MainViewModel viewModel = CreateViewModelWithSlides("a", "b", "c", "d");
        viewModel.MoveSelected([viewModel.Slides[0]], delta: 1);
        Assert.Equal(["b", "a", "c", "d"], SourcePaths(viewModel));

        viewModel.BeginSlideDrag();
        DragWithin(viewModel.Slides, from: 0, to: 3);
        DragWithin(viewModel.Slides, from: 0, to: 3);
        viewModel.EndDrag();
        Assert.Equal(["c", "d", "b", "a"], SourcePaths(viewModel));

        viewModel.Undo();
        Assert.Equal(["b", "a", "c", "d"], SourcePaths(viewModel));

        viewModel.Undo();
        Assert.Equal(["a", "b", "c", "d"], SourcePaths(viewModel));
    }

    // A drag dropped where it started changes nothing, so it must not leave an empty undo step
    // that swallows the next Ctrl+Z.
    [Fact]
    public void SlideDrag_WithNoChange_RecordsNoUndoStep()
    {
        MainViewModel viewModel = CreateViewModelWithSlides("a", "b", "c");
        viewModel.MoveSelected([viewModel.Slides[0]], delta: 1);

        viewModel.BeginSlideDrag();
        viewModel.EndDrag();
        viewModel.Undo();

        Assert.Equal(["a", "b", "c"], SourcePaths(viewModel));
    }

    [Fact]
    public void AudioTrackDrag_ThenUndo_RestoresOriginalOrder()
    {
        var viewModel = new MainViewModel(null!);
        foreach (string path in (string[])["one.mp3", "two.mp3", "three.mp3"])
        {
            viewModel.AudioTracks.Add(new AudioTrackItem(new AudioTrack { SourcePath = path, DurationMs = 1000 }));
        }

        viewModel.BeginAudioTrackDrag();
        DragWithin(viewModel.AudioTracks, from: 2, to: 0);
        viewModel.EndDrag();
        Assert.Equal(["three.mp3", "one.mp3", "two.mp3"], viewModel.AudioTracks.Select(t => t.FileName));

        viewModel.Undo();

        Assert.Equal(["one.mp3", "two.mp3", "three.mp3"], viewModel.AudioTracks.Select(t => t.FileName));
        Assert.Equal([1, 2, 3], viewModel.AudioTracks.Select(t => t.TrackNumber));
    }
}
