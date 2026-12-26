using System;
using System.Collections.Generic;

namespace SO2RAccess
{
    /// <summary>
    /// Cheapest way over a small grid of cells with different costs. Has no game types, so the
    /// offline tests can run it.
    /// </summary>
    internal sealed class CostGrid
    {
        private const float Diagonal = 1.41421356f;

        private readonly int _width, _height;
        /// <summary>Cost of a step into each cell; 0 = not walkable.</summary>
        private readonly float[] _cost;

        /// <summary>Creates a grid in which no cell is walkable yet.</summary>
        public CostGrid(int width, int height)
        {
            _width = width;
            _height = height;
            _cost = new float[width * height];
        }

        /// <summary>The cost of a step into a cell; 0 = not walkable. Outside the grid nothing is walkable.</summary>
        public float this[int x, int y]
        {
            get => x < 0 || y < 0 || x >= _width || y >= _height ? 0f : _cost[y * _width + x];
            set => _cost[y * _width + x] = value;
        }

        /// <summary>The walkable cell nearest to the given one within <paramref name="reach"/> cells, or null.</summary>
        public (int X, int Y)? NearestWalkable(int x, int y, int reach)
        {
            (int, int)? best = null;
            int bestDistance = int.MaxValue;
            for (int dy = -reach; dy <= reach; dy++)
            for (int dx = -reach; dx <= reach; dx++)
            {
                int distance = dx * dx + dy * dy;
                if (distance >= bestDistance || this[x + dx, y + dy] <= 0f) continue;
                bestDistance = distance;
                best = (x + dx, y + dy);
            }
            return best;
        }

        /// <summary>
        /// The cheapest way from start to goal, reduced to its corners; null when there is none.
        /// A straight piece never costs more than the part of the way it replaces.
        /// </summary>
        public List<(int X, int Y)> Find((int X, int Y) start, (int X, int Y) goal)
        {
            if (this[start.X, start.Y] <= 0f || this[goal.X, goal.Y] <= 0f) return null;
            var total = new float[_cost.Length];
            Array.Fill(total, float.MaxValue);
            var from = new int[_cost.Length];
            int first = start.Y * _width + start.X, last = goal.Y * _width + goal.X;
            var open = new PriorityQueue<int, float>();
            total[first] = 0f;
            from[first] = -1;
            open.Enqueue(first, 0f);
            while (open.TryDequeue(out int cell, out float reached))
            {
                if (cell == last) break;
                if (reached > total[cell]) continue;
                int x = cell % _width, y = cell / _width;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    float cost = this[x + dx, y + dy];
                    if (cost <= 0f) continue;
                    // Never squeeze diagonally past a corner that is not walkable, or cut a dear one.
                    if (dx != 0 && dy != 0)
                    {
                        float a = this[x + dx, y], b = this[x, y + dy];
                        if (a <= 0f || b <= 0f) continue;
                        cost = Math.Max(cost, Math.Max(a, b)) * Diagonal;
                    }
                    int next = (y + dy) * _width + x + dx;
                    float sum = reached + cost;
                    if (sum >= total[next]) continue;
                    total[next] = sum;
                    from[next] = cell;
                    open.Enqueue(next, sum);
                }
            }
            if (total[last] == float.MaxValue) return null;

            var way = new List<(int X, int Y)>();
            for (int cell = last; cell >= 0; cell = from[cell]) way.Add((cell % _width, cell / _width));
            way.Reverse();
            return Corners(way, total);
        }

        /// <summary>Leaves out every cell a straight line can skip without costing more than the way does.</summary>
        private List<(int X, int Y)> Corners(List<(int X, int Y)> way, float[] total)
        {
            float Total(int i) => total[way[i].Y * _width + way[i].X];
            var corners = new List<(int X, int Y)> { way[0] };
            int at = 0;
            while (at < way.Count - 1)
            {
                int next = at + 1;
                for (int i = at + 2; i < way.Count; i++)
                    if (StraightCost(way[at], way[i]) <= Total(i) - Total(at) + 0.5f) next = i;
                corners.Add(way[next]);
                at = next;
            }
            return corners;
        }

        /// <summary>
        /// What a straight line costs; more than any way when it leaves the walkable cells or clips
        /// one dearer than both of its ends.
        /// </summary>
        private float StraightCost((int X, int Y) a, (int X, int Y) b)
        {
            int steps = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y)) * 4;
            float length = MathF.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            float dearest = Math.Max(this[a.X, a.Y], this[b.X, b.Y]);
            float sum = 0f;
            for (int i = 1; i <= steps; i++)
            {
                float cost = this[(int)MathF.Round(a.X + (b.X - a.X) * (float)i / steps),
                                  (int)MathF.Round(a.Y + (b.Y - a.Y) * (float)i / steps)];
                if (cost <= 0f || cost > dearest) return float.MaxValue;
                sum += cost;
            }
            return sum / steps * length;
        }
    }
}
