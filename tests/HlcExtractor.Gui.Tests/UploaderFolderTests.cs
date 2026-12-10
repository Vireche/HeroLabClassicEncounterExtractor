using HloUploader;

namespace HlcExtractor.Gui.Tests;

public class UploaderFolderTests
{
    [Theory]
    [InlineData("https://herolab.online/campaign/c1/encounters", "https://herolab.online/campaign/c1/encounters/f1/Chapter", true)]
    [InlineData("https://herolab.online/campaign/c1/encounters/f1/Chapter", "https://herolab.online/campaign/c1/encounters/f2/Chapter/Part%201", true)]
    [InlineData("https://herolab.online/campaign/c1/encounters/f1/Chapter", "https://herolab.online/campaign/c1/encounters/f3/Elsewhere/Part%201", false)]
    [InlineData("https://herolab.online/campaign/c1/encounters/f1/Chapter", "https://herolab.online/campaign/c1/encounters/f4/Chapter/Part%201/Nested", false)]
    [InlineData("https://herolab.online/campaign/c1/encounters/f1", "https://herolab.online/campaign/c1/encounters/f2/Part%201", false)]
    [InlineData("https://herolab.online/campaign/c1/encounters", "https://herolab.online/campaign/c2/encounters/f1/Chapter", false)]
    public void MatchesOnlyImmediateChildFolders(string parent, string candidate, bool expected) =>
        Assert.Equal(expected, UploadRunner.IsDirectFolder(parent, candidate));
}
