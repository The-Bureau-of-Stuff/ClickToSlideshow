using System.Xml.Linq;
using Bureau.Common.Help;

namespace ClickToSlideshow.App.Tests;

// HelpTopics.Load leaves out a topic whose Title or Body string is missing, so a mistyped key
// would make a topic quietly vanish from Help. This reads the resw itself to catch that.
public class HelpTopicKeysTests
{
    [Fact]
    public void EveryHelpTopic_HasItsTitleAndBodyInTheResw()
    {
        Dictionary<string, string> strings = XDocument
            .Load(FindAppResw())
            .Root!.Elements("data")
            .ToDictionary(data => (string)data.Attribute("name")!, data => (string)data.Element("value")!);

        IReadOnlyList<HelpTopic> topics = HelpTopics.Load(
            key => strings.TryGetValue(key, out string? value) ? value : "",
            HelpTopicKeys.InOrder);

        Assert.Equal(HelpTopicKeys.InOrder.Count, topics.Count);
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
