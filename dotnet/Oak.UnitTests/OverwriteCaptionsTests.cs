using System.Text;
using System.Text.Json.Nodes;
using Quercus;
using Xunit;

namespace Oak.UnitTests;

public sealed class OverwriteCaptionsTests
{
    private static Captions Start => Captions.Decode("""{"tracks":[]}"""u8).AddTrack("A").AddTrack("B");
    private static JsonNode Raw(Captions doc) => JsonNode.Parse(doc.Encode())!["tracks"]![0]!["cues"]!;

    [Fact]
    public void MoveWithinTrackExcludesSourceBeforeClearingDestination()
    {
        var before = Start.Insert(0, 1, 5, "a").Insert(0, 5, 10, "b").Insert(0, 10, 15, "c");
        var (a, b, c) = (before.Tracks[0].Cues[0], before.Tracks[0].Cues[1], before.Tracks[0].Cues[2]);
        var moved = before.OverwriteCue(b.Id, 0, 3, 13);
        Assert.Equal(new CaptionCue[] { a with { End = 3 }, b with { Start = 3, End = 13 }, c with { Start = 13 } },
            moved.Tracks[0].Cues.ToArray());
        Assert.Equal(new CaptionCue[] { a, b, c }, before.Tracks[0].Cues.ToArray());
        var narrowed = before.OverwriteCue(b.Id, 0, 6, 7);
        Assert.Equal(new CaptionCue[] { a, b with { Start = 6, End = 7 }, c }, narrowed.Tracks[0].Cues.ToArray());
    }

    [Fact]
    public void SplitCopiesStyleAndKeepsOnlyOneOriginalIdentity()
    {
        var before = Start.Insert(0, 2, 14, "原文");
        var id = before.Tracks[0].Cues.Single().Id;
        var style = new CaptionStyle { Font = "Inter", Weight = 600 };
        var after = before.SetStyle(0, id, style).OverwriteInsert(0, 4, 7, "覆盖");
        var cues = after.Tracks[0].Cues;
        Assert.Equal(3, cues.Select(c => c.Id).Distinct().Count());
        Assert.Equal(new CaptionCue(id, 2, 4, "原文"), cues[0]);
        Assert.Equal("覆盖", cues[1].Text);
        Assert.Equal(new CaptionCue(cues[2].Id, 7, 14, "原文"), cues[2]);
        Assert.Equal(style, after.Style(0, id));
        Assert.Equal(style, after.Style(0, cues[2].Id));
        Assert.Equal(before.Style(0), after.Style(0, cues[1].Id));
    }

    [Fact]
    public void MoveBetweenTracksReplacesWholeCuesAndPreservesStyle()
    {
        var before = Start.Insert(0, 3, 5, "a").Insert(1, 0, 3, "b").Insert(1, 3, 7, "c")
            .Insert(1, 8, 11, "d").Insert(1, 11, 18, "e");
        var style = new CaptionStyle { Font = "Inter" };
        var source = before.Tracks[0].Cues.Single();
        var previous = before.Tracks[1].Cues;
        var moved = before.SetStyle(0, null, style).OverwriteCue(source.Id, 1, 3, 11);
        Assert.Empty(moved.Tracks[0].Cues);
        Assert.Equal(new CaptionCue[] { previous[0], source with { End = 11 }, previous[3] }, moved.Tracks[1].Cues.ToArray());
        Assert.Equal(style, moved.Style(1, source.Id));
        Assert.NotEqual(style, moved.Style(1));
    }

    [Fact]
    public void RelativeWordTimingCanBeMovedAndRetimeNeverDropsAWord()
    {
        var json = JsonNode.Parse(Start.Insert(0, 0, 10, "one two").Encode())!;
        var cue = json["tracks"]![0]!["cues"]![0]!;
        cue["words"] = JsonNode.Parse("""[{"start":0,"end":1},{"start":1,"end":10}]""");
        cue["actor"] = "Alice";
        var before = Captions.Decode(Encoding.UTF8.GetBytes(json.ToJsonString()));
        var id = before.Tracks[0].Cues[0].Id;
        var moved = Raw(before.OverwriteCue(id, 0, 10, 20));
        Assert.True(JsonNode.DeepEquals(cue["words"], moved[0]!["words"]));
        var split = Raw(before.OverwriteInsert(0, 2, 8, "new"));
        foreach (int i in new[] { 0, 2 })
        {
            Assert.Equal("Alice", (string?)split[i]!["actor"]);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""[{"start":0,"end":1},{"start":1,"end":2}]"""),
                split[i]!["words"]));
        }
        Assert.Throws<InvalidOperationException>(() => before.OverwriteInsert(0, 1, 8, "too short"));
    }

    [Fact]
    public void LocksAndValidationApplyBeforeCommittingAndInsertRemainsStrict()
    {
        var before = Start.Insert(0, 1, 3, "a").Configure(1, true, true, 7);
        var id = before.Tracks[0].Cues.Single().Id;
        Assert.Throws<InvalidOperationException>(() => before.OverwriteCue(id, 1, 0, 2));
        Assert.Throws<InvalidOperationException>(() => before.Configure(0, true, true, 7).OverwriteCue(id, 0, 0, 2));
        Assert.Throws<InvalidOperationException>(() => before.OverwriteInsert(1, 0, 3, "x"));
        Assert.Throws<InvalidOperationException>(() => before.Insert(0, 1, 2, "x"));
        Assert.Throws<ArgumentException>(() => before.OverwriteCue(Guid.Empty, 0, 1, 2));
        Assert.Throws<ArgumentException>(() => before.OverwriteInsert(0, -1, 2, "x"));
        Assert.Throws<ArgumentException>(() => before.OverwriteCue(id, 0, 2, 2));
        Assert.Throws<ArgumentException>(() => before.OverwriteInsert(0, 1, long.MaxValue, "x"));
        Assert.Throws<ArgumentException>(() => before.OverwriteInsert(0, 0, 1, " "));
        Assert.Throws<ArgumentException>(() => before.OverwriteInsert(0, 0, 1, "x\0"));
        Assert.Equal(new CaptionCue(id, 1, 3, "a"), before.Tracks[0].Cues.Single());
    }
}
