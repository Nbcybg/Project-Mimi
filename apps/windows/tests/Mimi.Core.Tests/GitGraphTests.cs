using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

public class GitGraphTests
{
    private static GitCommit Commit(string hash, params string[] parents) => new(hash, parents, "a", DateTimeOffset.UnixEpoch, hash, []);

    [Fact]
    public void A_straight_line_stays_in_one_lane()
    {
        var rows = GitGraph.Layout([Commit("c", "b"), Commit("b", "a"), Commit("a")]);
        Assert.All(rows, row => Assert.Equal((0, 1), (row.Lane, row.Width)));
        Assert.Empty(rows[0].Above);
        Assert.Empty(rows[2].Below);
    }

    [Fact]
    public void A_merge_opens_a_second_lane_that_closes_at_the_common_parent()
    {
        var rows = GitGraph.Layout([Commit("m", "a2", "b1"), Commit("a2", "root"), Commit("b1", "root"), Commit("root")]);
        Assert.Equal([0, 0, 1, 0], rows.Select(row => row.Lane));
        Assert.Contains(new GraphLine(0, 1, rows[2].Color), rows[0].Below);
        Assert.Equal([new GraphLine(0, 0, rows[0].Color), new GraphLine(1, 0, rows[2].Color)], rows[3].Above);
        Assert.NotEqual(rows[0].Color, rows[2].Color);
    }

    [Fact]
    public void Two_histories_with_no_common_commit_do_not_join()
    {
        var rows = GitGraph.Layout([Commit("x2", "x1"), Commit("y2", "y1"), Commit("x1"), Commit("y1")]);
        Assert.Equal([0, 1, 0, 1], rows.Select(row => row.Lane));
        Assert.DoesNotContain(rows[3].Above, line => line.From != line.To);
    }

    [Fact]
    public void An_octopus_merge_has_a_line_to_each_parent()
    {
        var rows = GitGraph.Layout([Commit("m", "a", "b", "c"), Commit("a", "r"), Commit("b", "r"), Commit("c", "r"), Commit("r")]);
        Assert.Equal([0, 1, 2], rows[0].Below.Select(line => line.To).Order());
        Assert.Equal(3, rows[4].Above.Count);
        Assert.All(rows[4].Above, line => Assert.Equal(0, line.To));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Lines_of_any_history_are_unbroken_and_reach_every_parent(int seed)
    {
        // Children first: a commit's parents are later in the list, or cut off (not in it at all).
        var random = new Random(seed);
        var commits = new List<GitCommit>();
        for (var i = 0; i < 300; i++)
        {
            var parents = Enumerable.Range(0, random.Next(20) == 0 ? 0 : random.Next(6) == 0 ? random.Next(2, 4) : 1)
                .Select(_ => $"{i + 1 + random.Next(12)}").Distinct().ToArray();
            commits.Add(Commit($"{i}", parents));
        }
        var rows = GitGraph.Layout(commits);

        Assert.Equal(commits.Count, rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            Assert.InRange(rows[i].Lane, 0, rows[i].Width - 1);
            Assert.All(rows[i].Above.Concat(rows[i].Below), line => Assert.True(line.From < rows[i].Width && line.To < rows[i].Width));
            if (i > 0) Assert.Equal(rows[i - 1].Below.Select(line => line.To).Distinct().Order(), rows[i].Above.Select(line => line.From).Order());
        }
        for (var i = 0; i < rows.Count; i++)
        {
            foreach (var parent in commits[i].Parents.Where(parent => int.Parse(parent) < commits.Count))
            {
                var at = int.Parse(parent);
                // Some line leaving the child goes on, lane by lane, into the parent's dot.
                var reached = rows[i].Below.Any(start =>
                {
                    var lane = start.To;
                    for (var row = i + 1; row <= at; row++)
                    {
                        var above = rows[row].Above.Where(line => line.From == lane).ToList();
                        if (above.Count == 0) return false;
                        if (row == at) return above[0].To == rows[row].Lane;
                        if (above[0].To != lane) return false;
                        var below = rows[row].Below.Where(line => line.From == lane && line.To == lane).ToList();
                        if (below.Count == 0) return false;
                    }
                    return false;
                });
                Assert.True(reached, $"seed {seed}: no line from {i} to {at}");
            }
        }
    }
}
