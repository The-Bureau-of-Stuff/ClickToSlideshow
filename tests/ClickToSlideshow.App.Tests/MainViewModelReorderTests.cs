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
}
