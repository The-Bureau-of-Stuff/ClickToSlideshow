using System.Xml.Linq;
using Bureau.Common.Help;

namespace ClickToSlideshow.App.Tests;

// HelpTopics.Load leaves out a topic whose Title or Body string is missing, so a mistyped key
// would make a topic quietly vanish from Help. This reads the resw itself to catch that.
public class HelpTopicKeysTests
{
    private static readonly Lazy<Dictionary<string, string>> ReswStrings = new(() => XDocument
        .Load(FindAppResw())
        .Root!.Elements("data")
        .ToDictionary(data => (string)data.Attribute("name")!, data => (string)data.Element("value")!));

    [Fact]
    public void EveryHelpTopic_HasItsTitleAndBodyInTheResw()
    {
        IReadOnlyList<HelpTopic> topics = HelpTopics.Load(
            key => ReswStrings.Value.TryGetValue(key, out string? value) ? value : "",
            HelpTopicKeys.InOrder);

        Assert.Equal(HelpTopicKeys.InOrder.Count, topics.Count);
    }

    // Named one by one so that dropping a topic from InOrder fails here, and a missing string
    // names the topic it belongs to.
    [Theory]
    [InlineData("HelpGettingStarted")]
    [InlineData("HelpSupportedFiles")]
    [InlineData("HelpSkippedFiles")]
    [InlineData("HelpArrangingSlides")]
    [InlineData("HelpDurations")]
    [InlineData("HelpTransitions")]
    [InlineData("HelpMusic")]
    [InlineData("HelpRuntimeBar")]
    [InlineData("HelpOptions")]
    [InlineData("HelpPlaying")]
    [InlineData("HelpSaving")]
    [InlineData("HelpReopening")]
    [InlineData("HelpKeyboardShortcuts")]
    [InlineData("HelpPrivacy")]
    public void HelpTopic_IsListedAndResolvesToText(string key)
    {
        Assert.Contains(key, HelpTopicKeys.InOrder);
        Assert.False(string.IsNullOrWhiteSpace(ReswStrings.Value.GetValueOrDefault(key + "Title")), $"{key}Title");
        Assert.False(string.IsNullOrWhiteSpace(ReswStrings.Value.GetValueOrDefault(key + "Body")), $"{key}Body");
    }

    // HelpBody turns any line holding " | " into a shortcut-table row, so a stray one in prose
    // would render as a key cap. Only the shortcuts topic is meant to have a table.
    [Fact]
    public void OnlyTheShortcutsTopic_HasTableRows()
    {
        List<string> topicsWithRows = HelpTopicKeys.InOrder
            .Where(key => ReswStrings.Value[key + "Body"].Contains(" | ", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(["HelpKeyboardShortcuts"], topicsWithRows);
    }

    private static string FindAppResw()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "src", "ClickToSlideshow.App", "Strings", "en-us", "Resources.resw");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("src/ClickToSlideshow.App/Strings/en-us/Resources.resw not found above the test output folder");
    }
}
