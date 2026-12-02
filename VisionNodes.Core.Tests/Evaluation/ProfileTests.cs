using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Tests.Model;

namespace VisionNodes.Core.Tests.Evaluation;

public class ProfileTests
{
    [Fact]
    public async Task Timings_ListEveryNodeInRunOrder_AndTellWhatWasComputedNow()
    {
        var graph = new Graph();
        var source = graph.AddNode(new ImageSourceNode());
        var first = graph.AddNode(new ImageFilterNode());
        var second = graph.AddNode(new ImageFilterNode());
        Assert.True(graph.Connect(source.Id, "out", first.Id, "in").IsSuccess);
        Assert.True(graph.Connect(first.Id, "out", second.Id, "in").IsSuccess);
        await using var session = new EvaluationSession(thumbnailSize: 16);

        using (EvaluationReport? cold = await session.EvaluateAsync(graph))
        {
            Assert.Equal([source.Id, first.Id, second.Id], cold!.Timings.Select(t => t.NodeId));
            Assert.All(cold.Timings, t => Assert.True(t.ComputedNow));
            Assert.All(cold.Timings, t => Assert.Equal(4 * 4 * 3, t.OutputBytes)); // 4x4 BGR images
            Assert.Equal(3 * 4 * 4 * 3, cold.CacheBytes);
            Assert.True(cold.OpenCvThreads >= 1);
            // In run order: nobody starts before the node it depends on.
            Assert.True(cold.Timings[1].Start >= cold.Timings[0].Start);
        }

        first.Invalidate(); // as if a parameter of the middle node changed
        using EvaluationReport? warm = await session.EvaluateAsync(graph);

        Assert.Equal([false, true, true], warm!.Timings.Select(t => t.ComputedNow));
        Assert.All(warm.Timings, t => Assert.NotEqual(0, t.ThreadId));
    }
}
