using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using GitGraph.Core;
using Xunit;

namespace GitGraph.Tests
{
    public class LayoutTests
    {
        /// <summary>Checks that the lines join up from row to row and lead from each commit to its parents.</summary>
        internal static void AssertConnected(IReadOnlyList<(string Hash, string[] Parents)> commits, IReadOnlyList<GraphRow> rows)
        {
            // Lane at the lower edge of the current row -> the commits that a line there started from.
            var edge = new Dictionary<int, HashSet<string>>();
            var children = new Dictionary<string, HashSet<string>>();
            for (int i = 0; i < rows.Count; i++)
            {
                GraphRow row = rows[i];
                GraphLine[] above = row.Lines.Where(l => l.Part != LinePart.BottomHalf).ToArray();
                Assert.Equal(edge.Keys.OrderBy(k => k), above.Select(l => l.From).OrderBy(k => k));
                Assert.All(row.Lines.Where(l => l.Part == LinePart.TopHalf), l => Assert.Equal(row.Lane, l.To));
                Assert.All(row.Lines.Where(l => l.Part == LinePart.BottomHalf), l => Assert.Equal(row.Lane, l.From));
                Assert.DoesNotContain(row.Lines, l => l.Part == LinePart.Full && l.From == row.Lane);
                children[commits[i].Hash] = new HashSet<string>(above.Where(l => l.Part == LinePart.TopHalf).SelectMany(l => edge[l.From]));

                var next = new Dictionary<int, HashSet<string>>();
                foreach (GraphLine l in row.Lines.Where(l => l.Part != LinePart.TopHalf))
                {
                    if (!next.TryGetValue(l.To, out HashSet<string>? from)) next[l.To] = from = new HashSet<string>();
                    if (l.Part == LinePart.Full) from.UnionWith(edge[l.From]); else from.Add(commits[i].Hash);
                }
                edge = next;
            }
            foreach ((string hash, string[] parents) in commits)
                foreach (string parent in parents.Where(children.ContainsKey)) Assert.Contains(hash, children[parent]);
        }

        [Fact]
        public void LinearHistoryUsesOneLaneAndOneColor()
        {
            var layout = new GraphLayout();
            GraphRow[] rows = { layout.Add("c", new[] { "b" }), layout.Add("b", new[] { "a" }), layout.Add("a", new string[0]) };
            Assert.All(rows, r => { Assert.Equal(0, r.Lane); Assert.Equal(0, r.Color); Assert.Equal(1, r.LaneCount); });
        }

        [Fact]
        public void MergeOpensALaneThatClosesAtTheFork()
        {
            var layout = new GraphLayout();
            GraphRow merge = layout.Add("m", new[] { "a", "b" });
            GraphRow b = layout.Add("b", new[] { "base" });
            GraphRow a = layout.Add("a", new[] { "base" });
            GraphRow root = layout.Add("base", new string[0]);
            Assert.Equal(new[] { 0, 1, 0, 0 }, new[] { merge.Lane, b.Lane, a.Lane, root.Lane });
            Assert.NotEqual(merge.Color, b.Color);
            Assert.Equal(2, root.Lines.Count(l => l.Part == LinePart.TopHalf));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void RandomHistoriesStayConnected(int seed)
        {
            var random = new Random(seed);
            const int count = 1500;
            var commits = new List<(string, string[])>();
            for (int i = 0; i < count; i++)
            {
                int parents = i == count - 1 ? 0 : random.Next(20) == 0 ? 0 : random.Next(5) == 0 ? random.Next(2, 5) : 1;
                commits.Add(("c" + i, Enumerable.Range(0, parents).Select(_ => "c" + Math.Min(count + 5, i + 1 + random.Next(12))).Distinct().ToArray()));
            }
            var layout = new GraphLayout();
            AssertConnected(commits, commits.Select(c => layout.Add(c.Item1, c.Item2)).ToList());
        }

        [Fact]
        public void LaysOutAHundredThousandCommitsQuickly()
        {
            var layout = new GraphLayout();
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < 100000; i++) layout.Add("c" + i, i % 7 == 0 ? new[] { "c" + (i + 1), "c" + (i + 9) } : new[] { "c" + (i + 1) });
            Assert.True(watch.ElapsedMilliseconds < 5000, watch.ElapsedMilliseconds + " ms");
        }
    }
}
