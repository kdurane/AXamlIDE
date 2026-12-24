using System;
using System.Collections.Generic;
using System.Linq;
using AvaloniaEdit.Document;
using AvaloniaEdit.Utils;

namespace AvaloniaEdit.Tests;

/// <summary>
/// Random edits checked against simple models: anchors and text segments move as their rules say, version change
/// lists replay to the same text, and the rope's search (chunked for ordinal searches since 2026-12-24) finds what
/// string.IndexOf finds.
/// </summary>
public sealed class AnchorAndSearchFuzzTests
{
    private static string Random(Random random, int length)
        => new([.. Enumerable.Range(0, length).Select(_ => "ab\nxy<"[random.Next(6)])]);

    [Theory]
    [InlineData(21)]
    [InlineData(22)]
    [InlineData(23)]
    public void Anchors_MoveAsTheirRulesSay(int seed)
    {
        var random = new Random(seed);
        var document = new TextDocument(Random(random, 200));
        var anchors = new List<(TextAnchor Anchor, int Expected, bool Deleted)>();
        for (var i = 0; i < 60; i++)
        {
            var anchor = document.CreateAnchor(random.Next(document.TextLength + 1));
            anchor.MovementType = random.Next(2) == 0 ? AnchorMovementType.BeforeInsertion : AnchorMovementType.AfterInsertion;
            anchor.SurviveDeletion = random.Next(2) == 0;
            anchors.Add((anchor, anchor.Offset, false));
        }

        for (var step = 0; step < 800; step++)
        {
            var offset = random.Next(document.TextLength + 1);
            var removed = random.Next(Math.Min(10, document.TextLength - offset) + 1);
            var inserted = random.Next(3) == 0 ? 0 : random.Next(1, 6);
            document.Replace(offset, removed, Random(random, inserted));

            for (var i = 0; i < anchors.Count; i++)
            {
                var (anchor, expected, deleted) = anchors[i];
                if (deleted)
                    continue;
                if (removed > 0 && expected > offset && expected < offset + removed && !anchor.SurviveDeletion)
                    deleted = true;   // strictly inside a removal: gone unless it survives
                else if (expected > offset + removed || (expected == offset + removed && removed > 0))
                    expected += inserted - removed;   // after the change (or at its removed end): shifts
                else if (expected > offset)
                    expected = anchor.MovementType == AnchorMovementType.AfterInsertion ? offset + inserted : offset;
                else if (expected == offset && inserted > 0 && removed == 0 && anchor.MovementType == AnchorMovementType.AfterInsertion)
                    expected += inserted;   // at an insertion point: moves past it only when it asks to
                anchors[i] = (anchor, expected, deleted);

                Assert.True(deleted == anchor.IsDeleted, $"seed {seed} step {step} anchor {i}: deleted {anchor.IsDeleted}, expected {deleted}");
                if (!deleted)
                    Assert.True(expected == anchor.Offset, $"seed {seed} step {step} anchor {i} ({anchor.MovementType}): at {anchor.Offset}, expected {expected}");
            }
        }
    }

    [Theory]
    [InlineData(31)]
    [InlineData(32)]
    public void Segments_StayOnTheirText(int seed)
    {
        var random = new Random(seed);
        var document = new TextDocument(Random(random, 300));
        var segments = new TextSegmentCollection<TextSegment>(document);
        var model = new List<(TextSegment Segment, int Start, int End)>();
        for (var i = 0; i < 40; i++)
        {
            var start = random.Next(document.TextLength);
            var segment = new TextSegment { StartOffset = start, Length = random.Next(Math.Min(30, document.TextLength - start) + 1) };
            segments.Add(segment);
            model.Add((segment, segment.StartOffset, segment.EndOffset));
        }

        for (var step = 0; step < 600; step++)
        {
            var offset = random.Next(document.TextLength + 1);
            var removed = random.Next(Math.Min(8, document.TextLength - offset) + 1);
            var inserted = random.Next(5);
            document.Replace(offset, removed, Random(random, inserted));
            for (var i = 0; i < model.Count; i++)
            {
                var (segment, start, end) = model[i];
                (start, end) = Move(start, end, offset, removed, inserted);
                model[i] = (segment, start, end);
                Assert.True(start == segment.StartOffset && end == segment.EndOffset,
                    $"seed {seed} step {step} segment {i}: [{segment.StartOffset},{segment.EndOffset}), expected [{start},{end})");
            }

            var probe = random.Next(document.TextLength + 1);
            var found = segments.FindSegmentsContaining(probe).OrderBy(s => s.StartOffset).ToList();
            var want = model.Where(m => m.Start <= probe && probe <= m.End).Select(m => m.Segment).OrderBy(s => s.StartOffset).ToList();
            Assert.True(want.Count == found.Count, $"seed {seed} step {step}: {found.Count} segments contain {probe}, expected {want.Count}");
        }
    }

    // TextSegmentCollection's rules: an insertion grows only a segment it's strictly inside, and moves one starting at
    // or after it; a removal cuts a segment it runs into, and one starting inside it begins after the inserted text.
    private static (int Start, int End) Move(int start, int end, int offset, int removed, int inserted)
    {
        if (removed == 0)
        {
            if (start < offset && offset < end)
                return (start, end + inserted);
            return start >= offset ? (start + inserted, end + inserted) : (start, end);
        }

        var removedEnd = offset + removed;
        if (start <= offset)
            return (start, end >= removedEnd ? end + inserted - removed : Math.Min(end, offset));
        return (start >= removedEnd ? start + inserted - removed : offset + inserted,
                end >= removedEnd ? end + inserted - removed : offset + inserted);
    }

    [Theory]
    [InlineData(41)]
    [InlineData(42)]
    public void VersionChanges_ReplayToTheSameText(int seed)
    {
        var random = new Random(seed);
        var document = new TextDocument(Random(random, 100));
        var before = document.Text;
        var version = document.Version;
        for (var step = 0; step < 200; step++)
        {
            var offset = random.Next(document.TextLength + 1);
            document.Replace(offset, random.Next(Math.Min(5, document.TextLength - offset) + 1), Random(random, random.Next(4)));
        }

        var replayed = before;
        foreach (var change in version.GetChangesTo(document.Version))
            replayed = replayed.Remove(change.Offset, change.RemovalLength).Insert(change.Offset, change.InsertedText.Text);
        Assert.Equal(document.Text, replayed);
        Assert.True(version.CompareAge(document.Version) < 0);
    }

    [Theory]
    [InlineData(StringComparison.Ordinal)]
    [InlineData(StringComparison.OrdinalIgnoreCase)]
    [InlineData(StringComparison.CurrentCulture)]
    public void RopeSearch_FindsWhatStringIndexOfFinds(StringComparison comparison)
    {
        var random = new Random(51);
        // Past the 64K search chunk several times, so matches fall across chunk ends.
        var text = new string([.. Enumerable.Range(0, 200_000).Select(_ => "abAB<"[random.Next(5)])]);
        var rope = new Rope<char>(text.ToCharArray());
        string[] needles = ["<<<<<<<", "abAB", "BbaA<", "x", "", "aaaaaaaaaaaa"];
        foreach (var needle in needles)
        {
            for (var trial = 0; trial < 20; trial++)
            {
                var start = random.Next(text.Length);
                var length = random.Next(text.Length - start + 1);
                Assert.Equal(text.IndexOf(needle, start, length, comparison), rope.IndexOf(needle, start, length, comparison));
            }
            Assert.Equal(text.IndexOf(needle, comparison), rope.IndexOf(needle, 0, text.Length, comparison));
        }
    }

    [Fact]
    public void RopeSearch_FindsAMatchAcrossAChunkEnd()
    {
        var text = new string('a', 65_533) + "<<<<<<<" + new string('a', 1000);   // the match spans 65,536
        var rope = new Rope<char>(text.ToCharArray());
        Assert.Equal(65_533, rope.IndexOf("<<<<<<<", 0, text.Length, StringComparison.Ordinal));
        Assert.Equal(65_533, rope.IndexOf("<<<<<<<", 10, text.Length - 10, StringComparison.Ordinal));
    }
}
