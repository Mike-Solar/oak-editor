using Quercus;
using Xunit;

public class CaptionTests
{
    private static Captions Empty => Captions.Decode("""{"tracks":[]}"""u8);

    [Fact]
    public void ReviseAndRemoveById()
    {
        var original = Empty.AddTrack("A").Insert(0, 0, 3, "left").Insert(0, 3, 6, "right");
        var id = original.Tracks[0].Cues[0].Id;
        var moved = original.Revise(0, id, 6, 8, "new");
        Assert.Equal(new CaptionCue(id, 6, 8, "new"), moved.Tracks[0].Cues[1]);
        Assert.Equal("right", moved.Remove(0, id).Tracks[0].Cues.Single().Text);
        Assert.Equal("left", original.Tracks[0].Cues[0].Text);
        Assert.Throws<InvalidOperationException>(() => original.Revise(0, id, 2, 4, "overlap"));
        Assert.Throws<ArgumentException>(() => original.Remove(0, Guid.Empty));
        Assert.Throws<ArgumentException>(() => original.Revise(0, Guid.Empty, 0, 3, "bad"));
        var locked = original.Configure(0, true, true, 7);
        Assert.Throws<InvalidOperationException>(() => locked.Remove(0, id));
        Assert.Throws<InvalidOperationException>(() => locked.Revise(0, id, 0, 3, "bad"));
    }

    [Fact]
    public void ProtectCueMetadata()
    {
        var doc = Empty.AddTrack("A").Insert(0, 1, 4, "test");
        var id = doc.Tracks[0].Cues.Single().Id;
        var json = System.Text.Json.Nodes.JsonNode.Parse(doc.Encode())!;
        var cue = json["tracks"]![0]!["cues"]![0]!;
        Captions Read() => Captions.Decode(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString()));
        cue["actor"] = "Alice";
        cue["spans"] = System.Text.Json.Nodes.JsonNode.Parse("[{}]");
        Assert.Throws<InvalidOperationException>(() => Read().Revise(0, id, 1, 4, "edit"));
        Assert.Contains("Alice", System.Text.Encoding.UTF8.GetString(Read().Revise(0, id, 4, 8, "test").Encode()));
        cue["words"] = System.Text.Json.Nodes.JsonNode.Parse("[{}]");
        Assert.Throws<InvalidOperationException>(() => Read().Revise(0, id, 1, 5, "test"));
    }

    [Fact]
    public void TrackLayoutBounds()
    {
        var original = Empty.AddTrack("A").AddTrack("B");
        var layout = new CaptionLayout(0, -1, 1, 1, 0, .499);
        var next = Captions.Decode(original.Position(0, 2, layout).Encode());
        Assert.Equal(layout, next.Layout(0));
        Assert.Equal(original.Layout(1), next.Layout(1));
        Assert.Equal(2, next.Tracks[0].Anchor);
        Assert.Throws<InvalidOperationException>(() => next.Configure(0, true, true, 2).Position(0, 2, layout));
        foreach (var invalid in new[]
        {
            layout with { Alignment = -1 }, layout with { Alignment = 3 }, layout with { X = double.NaN },
            layout with { X = -1.1 }, layout with { X = 1.1 }, layout with { Y = double.PositiveInfinity },
            layout with { Y = -1.1 }, layout with { Width = 0 }, layout with { Width = 1.1 },
            layout with { MarginX = -.1 }, layout with { MarginX = .5 }, layout with { MarginY = -.1 },
            layout with { MarginY = .5 }
        }) Assert.Throws<ArgumentOutOfRangeException>(() => next.Position(0, 1, invalid));
    }

    [Fact]
    public void AdjacentCuesAreSortedAndIndependent()
    {
        var start = Empty.AddTrack("中文", "zh-Hans").AddTrack("English", "en", 1);
        var result = start.Insert(0, 3, 5, "二").Insert(0, 0, 3, "一").Insert(1, 1, 4, "😀");
        Assert.Empty(start.Tracks[0].Cues);
        var copy = Captions.Decode(result.Encode());
        Assert.Equal(["一", "二"], copy.Tracks[0].Cues.Select(c => c.Text));
        Assert.Equal(result.Tracks[1].Cues.Single(), copy.Tracks[1].Cues.Single());
        Assert.Equal(1, copy.Tracks[1].Anchor);
        Assert.Equal(7, copy.Tracks[0].Anchor);
        Assert.NotEqual(copy.Tracks[0].Id, copy.Tracks[1].Id);
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(3, 4)]
    [InlineData(2, 9)]
    [InlineData(4, 6)]
    public void RejectOverlap(long start, long end) =>
        Assert.Throws<InvalidOperationException>(() => Empty.AddTrack("A").Insert(0, 3, 5, "A").Insert(0, start, end, "B"));

    [Fact]
    public void LockedTrackAllowsVisibilityAndUnlockOnly()
    {
        var doc = Empty.AddTrack("A").Configure(0, true, true, 0);
        Assert.Throws<InvalidOperationException>(() => doc.Configure(0, true, false, 8));
        Assert.Throws<InvalidOperationException>(() => doc.Insert(0, 0, 1, "B"));
        var hidden = doc.Configure(0, false, false, 0);
        Assert.False(hidden.Tracks[0].Visible);
        Assert.True(doc.Tracks[0].Visible);
        Assert.Equal(8, hidden.Configure(0, false, false, 8).Tracks[0].Anchor);
    }

    [Fact]
    public void KeepUneditedMetadata()
    {
        var doc = Captions.Decode("""{"tracks":[{"id":"7fc79eae-ecee-49bf-a5fa-36507c85d241","name":"A","language":"und","locked":false,"visible":true,"layout":{"anchor":3,"x":0.12345678912345678},"style":{"font":"Inter"},"cues":[]}]}"""u8);
        string text = System.Text.Encoding.UTF8.GetString(doc.Insert(0, 1, 3, "Title").Configure(0, true, false, 4).Encode());
        Assert.Contains("0.12345678912345678", text);
        Assert.Contains("Inter", text);
    }

    [Fact]
    public void RejectInvalidInputs()
    {
        Assert.Throws<InvalidDataException>(() => Captions.Decode("null"u8));
        Assert.Throws<ArgumentException>(() => Empty.AddTrack(" "));
        Assert.Throws<ArgumentException>(() => Empty.AddTrack("A", ""));
        Assert.Throws<ArgumentOutOfRangeException>(() => Empty.AddTrack("A", "en", -1));
        Assert.Throws<ArgumentException>(() => Empty.AddTrack("A\0"));
        Assert.Throws<ArgumentException>(() => Empty.AddTrack("A", "en-"));
        Assert.Throws<ArgumentException>(() => Empty.AddTrack("A", "abcdefghj"));
        Assert.Throws<ArgumentException>(() => Empty.AddTrack("A", "en_UK"));
        var doc = Empty.AddTrack("A");
        Assert.Throws<ArgumentException>(() => doc.Insert(0, 0, 1, "a\0b"));
        Assert.Throws<ArgumentException>(() => doc.Insert(0, 0, (long)int.MaxValue + 1, "text"));
        Assert.Equal(int.MaxValue, doc.Insert(0, 0, int.MaxValue, "t").Tracks[0].Cues.Single().End);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.Configure(0, true, true, 9));
        Assert.Throws<ArgumentException>(() => doc.Insert(0, -1, 4, "X"));
        Assert.Throws<ArgumentException>(() => doc.Insert(0, 1, 1, "X"));
        Assert.Throws<ArgumentException>(() => doc.Insert(0, 0, 1, " "));
    }
}
