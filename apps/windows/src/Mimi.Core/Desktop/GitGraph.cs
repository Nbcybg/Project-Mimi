namespace Mimi.Core.Desktop;

/// <summary>A piece of a line in one row of the graph, from one lane to another.</summary>
public readonly record struct GraphLine(int From, int To, int Color);

/// <summary>
/// One row of the graph: the commit's dot in <c>Lane</c>; <c>Above</c> runs from the row's top edge to its middle,
/// <c>Below</c> from the middle to the bottom edge. <c>Width</c> is the number of lanes the row uses.
/// </summary>
public sealed record GraphRow(int Lane, int Color, IReadOnlyList<GraphLine> Above, IReadOnlyList<GraphLine> Below, int Width);

/// <summary>Places the commits of a list (children before parents) in lanes and says which lines join them.</summary>
public static class GitGraph
{
    public static IReadOnlyList<GraphRow> Layout(IReadOnlyList<GitCommit> commits)
    {
        var rows = new List<GraphRow>(commits.Count);
        // The commit each lane is waiting for, with the colour of its line; null is a free lane.
        var lanes = new List<(string Hash, int Color)?>();
        var colors = 0;

        int Free()
        {
            var at = lanes.IndexOf(null);
            if (at >= 0) return at;
            lanes.Add(null);
            return lanes.Count - 1;
        }

        int WaitingFor(string hash) => lanes.FindIndex(lane => lane?.Hash == hash);

        foreach (var commit in commits)
        {
            var lane = WaitingFor(commit.Hash);
            int color;
            if (lane < 0)
            {
                // Nothing above led here: a branch's newest commit.
                lane = Free();
                color = colors++;
            }
            else color = lanes[lane]!.Value.Color;

            var above = new List<GraphLine>();
            for (var i = 0; i < lanes.Count; i++)
            {
                if (lanes[i] is not { } line) continue;
                var ends = line.Hash == commit.Hash;
                above.Add(new GraphLine(i, ends ? lane : i, line.Color));
                if (ends) lanes[i] = null;
            }

            var below = new List<GraphLine>();
            for (var i = 0; i < lanes.Count; i++)
                if (lanes[i] is { } passing) below.Add(new GraphLine(i, i, passing.Color));

            for (var p = 0; p < commit.Parents.Count; p++)
            {
                var parent = commit.Parents[p];
                if (p == 0)
                {
                    lanes[lane] = (parent, color);
                    below.Add(new GraphLine(lane, lane, color));
                    continue;
                }
                var other = WaitingFor(parent);
                if (other == lane) continue;
                if (other < 0)
                {
                    other = Free();
                    lanes[other] = (parent, colors++);
                }
                var join = new GraphLine(lane, other, lanes[other]!.Value.Color);
                if (!below.Contains(join)) below.Add(join);
            }

            var width = lane + 1;
            foreach (var line in above) width = Math.Max(width, Math.Max(line.From, line.To) + 1);
            foreach (var line in below) width = Math.Max(width, Math.Max(line.From, line.To) + 1);
            rows.Add(new GraphRow(lane, color, above, below, width));

            while (lanes.Count > 0 && lanes[^1] is null) lanes.RemoveAt(lanes.Count - 1);
        }
        return rows;
    }
}
