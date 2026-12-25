using System.Text;
using Javbuddy.Services.SceneRemoval;

namespace Javbuddy.Tests.Services.SceneRemoval;

public sealed class SubtitleRetimerTests : IDisposable
{
    private static readonly SceneCut[] Cuts = [new(new RemovalRange(10, 20), 10, 18)];

    private readonly string folder = Directory.CreateTempSubdirectory("javbuddy-tests-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public void Srt_MovesCues_DropsRemovedOnes_AndRenumbers()
    {
        const string srt = "1\r\n00:00:01,000 --> 00:00:03,500\r\nHello\r\nthere\r\n\r\n2\r\n00:00:11,000 --> 00:00:13,000\r\nGone\r\n\r\n3\r\n00:00:19,000 --> 01:00:20,250\r\nBack\r\n";

        Assert.Equal(
            "1\r\n00:00:01,000 --> 00:00:03,500\r\nHello\r\nthere\r\n\r\n2\r\n00:00:11,000 --> 01:00:12,250\r\nBack\r\n",
            SubtitleRetimer.RetimeCues(srt, Cuts));
    }

    [Fact]
    public void Srt_ACueAcrossTheCut_KeepsItsVisiblePart() =>
        Assert.Equal("1\n00:00:09,000 --> 00:00:11,000\nx\n", SubtitleRetimer.RetimeCues("1\n00:00:09,000 --> 00:00:19,000\nx\n", Cuts));

    [Fact]
    public void Vtt_KeepsHeaderNotesIdsAndCueSettings()
    {
        const string vtt = "WEBVTT\n\nNOTE a note\n\nintro\n00:30.000 --> 00:32.000 line:80%\nHi\n";

        Assert.Equal("WEBVTT\n\nNOTE a note\n\nintro\n00:00:22.000 --> 00:00:24.000 line:80%\nHi\n", SubtitleRetimer.RetimeCues(vtt, Cuts));
    }

    [Fact]
    public void Ass_MovesEventsByTheFormatLine_AndKeepsTextWithCommas()
    {
        const string ass = "[Script Info]\nTitle: x\n[Events]\nFormat: Layer, Start, End, Style, Text\nDialogue: 0,0:00:30.00,0:00:31.50,Default,Well, yes\nDialogue: 0,0:00:12.00,0:00:13.00,Default,Gone\n";

        Assert.Equal(
            "[Script Info]\nTitle: x\n[Events]\nFormat: Layer, Start, End, Style, Text\nDialogue: 0,0:00:22.00,0:00:23.50,Default,Well, yes\n",
            SubtitleRetimer.RetimeAss(ass, Cuts));
    }

    [Fact]
    public void Retime_ReadsShiftJis()
    {
        var path = Path.Combine(folder, "ABC-123.srt");
        File.WriteAllBytes(path, CodePagesEncodingProvider.Instance.GetEncoding(932)!.GetBytes("1\n00:00:30,000 --> 00:00:31,000\nこんにちは\n"));

        Assert.Equal("1\n00:00:22,000 --> 00:00:23,000\nこんにちは\n", SubtitleRetimer.Retime(path, Cuts));
    }

    [Fact]
    public void FindBeside_TakesOnlyTheVideosOwnSubtitles()
    {
        foreach (var name in new[] { "ABC-123.mp4", "ABC-123.srt", "ABC-123.en.ass", "ABC-123.idx", "ABC-1234.srt", "other.srt" })
        {
            File.WriteAllText(Path.Combine(folder, name), "");
        }

        var (text, other) = SubtitleRetimer.FindBeside(Path.Combine(folder, "ABC-123.mp4"));

        Assert.Equal(["ABC-123.en.ass", "ABC-123.srt"], text.Select(Path.GetFileName));
        Assert.Equal(["ABC-123.idx"], other.Select(Path.GetFileName));
    }
}
