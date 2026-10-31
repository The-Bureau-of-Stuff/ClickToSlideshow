using ClickToSlideshow.App.ViewModels;

namespace ClickToSlideshow.App.Tests;

// HadProblemThisSession decides whether the Store rating prompt may appear after a save
// (app-conventions.md → Rating prompt, Gavin 2026-10-31). An error must keep counting after it has
// been cleared from view. (The unsupported-file case can't be tested here: reporting a skip reads
// a resw string, which needs a WinUI-hosted process.)
public class MainViewModelRatingGateTests
{
    [Fact]
    public void ErrorMessage_StillCountsAfterItIsCleared()
    {
        var viewModel = new MainViewModel(null!);

        viewModel.ErrorMessage = "Save failed";
        viewModel.ErrorMessage = null;

        Assert.True(viewModel.HadProblemThisSession);
    }
}
