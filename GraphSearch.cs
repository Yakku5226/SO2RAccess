using System;
using System.Collections.Generic;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// Shortest route over a graph of floor points, shared by the recorded breadcrumbs and the scanned floor grid.
    /// </summary>
    internal static class GraphSearch
    {
        /// <summary>A* over a graph of positions (Euclidean heuristic): the nodes from start to goal, or null when unreachable.</summary>
        public static List<int> ShortestPath(
            List<Vector3> positions, List<List<int>> links, int start, int goal, out float length)
        {
            length = 0f;
            int n = positions.Count;
            var g = new float[n];
            var came = new int[n];
            var closed = new bool[n];
            for (int i = 0; i < n; i++) { g[i] = float.MaxValue; came[i] = -1; }

            var heap = new MinHeap(256);
            g[start] = 0f;
            heap.Push(start, Vector3.Distance(positions[start], positions[goal]));
            bool found = false;
            while (heap.Count > 0)
            {
                int cur = heap.Pop();
                if (cur == goal) { found = true; break; }
                if (closed[cur]) continue;
                closed[cur] = true;
                foreach (int nb in links[cur])
                {
                    if (closed[nb]) continue;
                    float t = g[cur] + Vector3.Distance(positions[cur], positions[nb]);
                    if (t < g[nb])
                    {
                        g[nb] = t; came[nb] = cur;
                        heap.Push(nb, t + Vector3.Distance(positions[nb], positions[goal]));
                    }
                }
            }
            if (!found) return null;

            length = g[goal];
            var path = new List<int>(64);
            for (int node = goal; node != -1; node = came[node]) path.Add(node);
            path.Reverse();
            return path;
        }

        /// <summary>Minimal binary min-heap of node numbers.</summary>
        internal sealed class MinHeap
        {
            private int[] _items; private float[] _prio; private int _count;
            public int Count => _count;
            public MinHeap(int cap) { _items = new int[cap]; _prio = new float[cap]; }
            public void Push(int item, float prio)
            {
                if (_count == _items.Length)
                { Array.Resize(ref _items, _count * 2); Array.Resize(ref _prio, _count * 2); }
                int i = _count++; _items[i] = item; _prio[i] = prio;
                while (i > 0) { int p = (i - 1) / 2; if (_prio[p] <= _prio[i]) break; Swap(i, p); i = p; }
            }
            public int Pop()
            {
                int top = _items[0]; _count--;
                _items[0] = _items[_count]; _prio[0] = _prio[_count];
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1, r = 2 * i + 2, s = i;
                    if (l < _count && _prio[l] < _prio[s]) s = l;
                    if (r < _count && _prio[r] < _prio[s]) s = r;
                    if (s == i) break; Swap(i, s); i = s;
                }
                return top;
            }
            private void Swap(int a, int b)
            {
                (int ti, float tp) = (_items[a], _prio[a]);
                _items[a] = _items[b]; _prio[a] = _prio[b]; _items[b] = ti; _prio[b] = tp;
            }
        }
    }
}
