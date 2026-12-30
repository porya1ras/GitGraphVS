using System.Collections.Generic;
using System.Linq;

namespace GitGraph.Core
{
    /// <summary>The part of a row that a line covers. The commit's dot is at the middle of the row.</summary>
    public enum LinePart { TopHalf, BottomHalf, Full }

    public readonly struct GraphLine
    {
        public GraphLine(int from, int to, LinePart part, int color, bool dashed) { From = from; To = to; Part = part; Color = color; Dashed = dashed; }
        public int From { get; }
        public int To { get; }
        public LinePart Part { get; }
        public int Color { get; }
        public bool Dashed { get; }
    }

    /// <summary>All that is needed to draw one row of the graph, without looking at any other row.</summary>
    public sealed class GraphRow
    {
        public GraphRow(int lane, int color, GraphLine[] lines, int laneCount) { Lane = lane; Color = color; Lines = lines; LaneCount = laneCount; }
        public int Lane { get; }
        public int Color { get; }
        public GraphLine[] Lines { get; }
        public int LaneCount { get; }
    }

    /// <summary>
    /// Assigns commits to lanes in a single pass, newest first. A lane is a column that waits for one particular commit.
    /// The only state is the set of open lanes, so more commits can be added later without revisiting earlier rows.
    /// </summary>
    public sealed class GraphLayout
    {
        private sealed class Lane
        {
            public Lane(string waitsFor, int color, bool dashed) { WaitsFor = waitsFor; Color = color; Dashed = dashed; }
            public string WaitsFor { get; }
            public int Color { get; }
            public bool Dashed { get; }
        }

        private readonly List<Lane?> _lanes = new List<Lane?>();

        public GraphRow Add(string hash, IReadOnlyList<string> parents, bool dashed = false)
        {
            var lines = new List<GraphLine>(_lanes.Count + parents.Count);
            int widest = _lanes.Count;

            int lane = _lanes.FindIndex(l => l?.WaitsFor == hash);
            int color;
            if (lane >= 0) color = _lanes[lane]!.Color;
            else { color = FreeColor(); lane = FreeLane(); }

            // Lanes that waited for this commit end here; the others pass by.
            for (int i = 0; i < _lanes.Count; i++)
            {
                Lane? open = _lanes[i];
                if (open == null) continue;
                if (open.WaitsFor == hash)
                {
                    lines.Add(new GraphLine(i, lane, LinePart.TopHalf, open.Color, open.Dashed));
                    _lanes[i] = null;
                }
                else lines.Add(new GraphLine(i, i, LinePart.Full, open.Color, open.Dashed));
            }

            for (int p = 0; p < parents.Count; p++)
            {
                if (p == 0)
                {
                    // The first parent continues in the same lane and color, which keeps a branch a straight line.
                    Open(lane, new Lane(parents[0], color, dashed));
                    lines.Add(new GraphLine(lane, lane, LinePart.BottomHalf, color, dashed));
                    continue;
                }
                int target = _lanes.FindIndex(l => l?.WaitsFor == parents[p]);
                if (target < 0)
                {
                    int newColor = FreeColor();
                    target = FreeLane();
                    Open(target, new Lane(parents[p], newColor, false));
                }
                lines.Add(new GraphLine(lane, target, LinePart.BottomHalf, _lanes[target]!.Color, false));
            }

            widest = System.Math.Max(System.Math.Max(widest, _lanes.Count), lane + 1);
            while (_lanes.Count > 0 && _lanes[_lanes.Count - 1] == null) _lanes.RemoveAt(_lanes.Count - 1);
            return new GraphRow(lane, color, lines.ToArray(), widest);
        }

        private void Open(int index, Lane lane)
        {
            while (_lanes.Count <= index) _lanes.Add(null);
            _lanes[index] = lane;
        }

        private int FreeLane()
        {
            int free = _lanes.IndexOf(null);
            return free >= 0 ? free : _lanes.Count;
        }

        private int FreeColor()
        {
            int color = 0;
            while (_lanes.Any(l => l != null && l.Color == color)) color++;
            return color;
        }
    }
}
