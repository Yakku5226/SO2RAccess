using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Il2CppGame;
using UnityEngine;
using V2 = System.Numerics.Vector2;
using V3 = System.Numerics.Vector3;

namespace SO2RAccess.Tests
{
    /// <summary>Runs all offline tests; exit code 0 = everything passed.</summary>
    public static class Program
    {
        private static int _checks, _failures;
        private static bool _update;
        private static string _repo;

        public static int Main(string[] args)
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            _update = args.Contains("--update");
            string only = args.FirstOrDefault(a => a.StartsWith("--only="))?.Substring("--only=".Length);
            _only = only?.Split(',');
            _repo = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(_repo, "SO2RAccess.csproj"))) _repo = Path.GetDirectoryName(_repo);

            // The mod keeps its data below the working folder: use a private one.
            string work = Path.Combine(AppContext.BaseDirectory, only == null ? "work" : "work-" + only.Replace(' ', '-').Replace(',', '_'));
            Directory.CreateDirectory(work);
            Directory.SetCurrentDirectory(work);

            Loc.Initialize();
            Run("text cleaning", TextCleaning);
            Run("language files", LanguageFiles);
            Run("chest detours", ChestDetours);
            Run("floor map ways", FloorMapWays);
            Run("breadcrumbs", () => Golden("breadcrumbs", Breadcrumbs()));
            Run("additional ground", AdditionalGround);
            Run("routes expel", () => Golden("routes-expel", Routes(WorldmapID.EXPEL)));
            Run("routes nede", () => Golden("routes-nede", Routes(WorldmapID.NEDE)));
            Console.WriteLine(_failures == 0 ? $"PASSED: {_checks} checks" : $"FAILED: {_failures} of {_checks} checks");
            return _failures == 0 ? 0 : 1;
        }

        /// <summary>Names of the tests to run; null = all.</summary>
        private static string[] _only;

        private static void Run(string name, Action test)
        {
            if (_only != null && !_only.Contains(name)) return;
            var timer = Stopwatch.StartNew();
            int before = _failures;
            try { test(); }
            catch (Exception ex) { Check(false, ex.ToString()); }
            Console.WriteLine($"{(_failures == before ? "ok" : "FAILED")}  {name} ({timer.ElapsedMilliseconds} ms)");
        }

        private static void Check(bool ok, string problem)
        {
            _checks++;
            if (ok) return;
            _failures++;
            if (_failures <= 40) Console.WriteLine("   " + problem);
        }

        private static void Same(string expected, string actual) =>
            Check(expected == actual, $"expected '{expected}', got '{actual}'");

        // ── Text ────────────────────────────────────────────────────────────

        private static void TextCleaning()
        {
            Same("Cross", TextUtil.StripTags("<sprite name=PS4_Cross>"));
            Same("L1 Combo Link", TextUtil.StripTags("<sprite name=PS5_L1><b>Combo</b> Link"));
            Same("Red text", TextUtil.StripTags("<color=#ff0000>Red</color> text "));
            Same("", TextUtil.StripTags(""));
            Check(TextUtil.StripTags(null) == null, "StripTags(null) must stay null");
            Same("Circle", TextUtil.StripControllerPrefix("xbox_Circle"));
            foreach (string none in new[] { null, "", " ", "None", "none.", "Keine", "なし", "---" })
                Check(TextUtil.IsNone(none), $"IsNone('{none}') must be true");
            Check(!TextUtil.IsNone("Nonesuch"), "IsNone('Nonesuch') must be false");
            Same("Claude", TextUtil.Capitalize("CLAUDE"));
            Same("Lizardaxe", TextUtil.ParseCharaNameID("CHARA_LIZARDAXE"));
            Same("Vopalbunny", TextUtil.ParseCharaNameID("MON_VOPALBUNNY"));
            Same("Claude", TextUtil.CharacterName(PlayerID.CLAUDE));
            Same("Blue berry", TextUtil.ResolveItemName(1));
            Check(TextUtil.ResolveItemName(2) == null, "a numeric item key is not a name");
            Same("A blade. None", TextUtil.JoinSentences(new[] { "A blade.", null, " ", "None" }));
            Same("The end? Yes!", TextUtil.NormalizeSpeech("The end?. \n Yes!."));
            Same("One two. Three...", TextUtil.NormalizeSpeech("One\r\ntwo .. Three..."));
            var sb = new StringBuilder("Blueberries. ");
            TextUtil.AppendPosition(sb, 2, 5);
            Same("Blueberries. 3 of 5.", sb.ToString());
        }

        private static readonly Regex _placeholder = new Regex(@"\{\d+[^}]*\}");

        private static void LanguageFiles()
        {
            string folder = Path.Combine(_repo, "lang");
            var english = ReadJson(Path.Combine(folder, "en.json"));
            foreach (string file in Directory.GetFiles(folder, "*.json"))
            {
                var texts = ReadJson(file);
                string name = Path.GetFileName(file);
                foreach (var (key, text) in english)
                {
                    if (!texts.TryGetValue(key, out string other)) { Check(false, $"{name}: '{key}' is missing"); continue; }
                    if (key.StartsWith("_section")) continue; // headings for translators, never spoken
                    string Holes(string t) => string.Join(" ", _placeholder.Matches(t).Select(m => m.Value).Distinct().OrderBy(v => v));
                    Check(Holes(text) == Holes(other), $"{name}: '{key}' has other placeholders than English");
                }
                foreach (string key in texts.Keys) Check(english.ContainsKey(key), $"{name}: '{key}' does not exist in English");
            }

            // Every complete key in the source must exist. Keys put together at run time are not covered.
            foreach (string file in Directory.GetFiles(_repo, "*.cs").Where(f => Path.GetFileName(f) != "Loc.cs")) // examples in comments
                foreach (Match m in Regex.Matches(File.ReadAllText(file), "Loc\\.Get\\(\\s*\"([^\"]+)\"\\s*[,)]"))
                    Check(english.ContainsKey(m.Groups[1].Value), $"{Path.GetFileName(file)}: text key '{m.Groups[1].Value}' does not exist");
        }

        private static Dictionary<string, string> ReadJson(string file)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var texts = new Dictionary<string, string>();
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String) texts[p.Name] = p.Value.GetString();
            return texts;
        }

        // ── Chest detours ───────────────────────────────────────────────────

        private static void ChestDetours()
        {
            const float grow = 0.4f;
            var random = new Random(1);
            int bent = 0;
            for (int n = 0; n < 1500; n++)
            {
                float R(float a, float b) => a + (float)random.NextDouble() * (b - a);
                var route = new List<V3> { new V3(0, 0, 0), new V3(R(4, 8), 0, R(-3, 3)), new V3(R(12, 18), 0, R(-3, 3)) };
                var boxes = new List<ObstacleBox>();
                for (int b = random.Next(1, 4); b > 0; b--)
                    boxes.Add(new ObstacleBox(new V2(R(2, 11), R(-3, 3)), new V2(R(-1, 1), R(-1, 1)), new V2(R(0.3f, 0.8f), R(0.3f, 0.8f)), 0, 1));
                bool blocked = ObstacleDetour.Blocked(route, boxes, grow);
                var way = ObstacleDetour.Find(route, boxes, grow, p => p, (a, b) => true);
                if (!blocked) { Check(way == null, "a free route must stay as it is"); continue; }
                if (way == null) continue;
                bent++;
                Check(way[0] == route[0] && way[^1] == route[^1], "a detour must keep start and end");
                Check(!ObstacleDetour.Blocked(way, boxes, grow), $"case {n}: the detour still touches a box");
            }
            Check(bent > 200, $"only {bent} detours were tested");
        }

        // ── Floor map of the Maze of Tribulations B10 ───────────────────────

        private static void FloorMapWays()
        {
            // 4 x 4 panels of 8 x 8 cells with a border of 10 cells, start panel at the bottom left lit.
            const int border = 10, size = 8, all = border * 2 + size * 4;
            for (int lit = 0; lit < 16; lit++)
            for (int goal = 0; goal < 16; goal++)
            {
                int Panel(int x, int y) => x < border || y < border || x >= all - border || y >= all - border
                    ? -1 : (y - border) / size * 4 + (x - border) / size;
                bool Free(int p) => p == -1 || p == 0 || p == lit || p == goal;
                var grid = new CostGrid(all, all);
                for (int x = 0; x < all; x++)
                for (int y = 0; y < all; y++) grid[x, y] = Free(Panel(x, y)) ? 1f : 200f;
                (int, int) Middle(int p) => (border + p % 4 * size + size / 2, border + p / 4 * size + size / 2);
                var way = grid.Find((2, 2), Middle(goal));
                Check(way != null && way[0] == (2, 2) && way[^1] == Middle(goal), $"lit {lit}, goal {goal}: wrong ends");
                if (way == null) continue;

                // Panels at the edge, and those beside a reachable lit one, must be reached without another.
                bool Edge(int p) => p % 4 == 0 || p % 4 == 3 || p / 4 == 0 || p / 4 == 3;
                bool Beside(int a, int b) => Math.Abs(a % 4 - b % 4) + Math.Abs(a / 4 - b / 4) == 1;
                bool clean = Edge(goal) || (Edge(lit) && Beside(lit, goal));
                var touched = new HashSet<int>();
                for (int i = 1; i < way.Count; i++)
                    for (int s = 0; s <= 200; s++)
                    {
                        int p = Panel((int)MathF.Round(way[i - 1].X + (way[i].X - way[i - 1].X) * s / 200f),
                                      (int)MathF.Round(way[i - 1].Y + (way[i].Y - way[i - 1].Y) * s / 200f));
                        if (!Free(p)) touched.Add(p);
                    }
                Check(!clean || touched.Count == 0, $"lit {lit}, goal {goal}: touches [{string.Join(",", touched)}]");
                Check(touched.Count <= 1, $"lit {lit}, goal {goal}: {touched.Count} wrong panels, one is enough");
            }
            var wall = new CostGrid(5, 5);
            for (int y = 0; y < 5; y++) { wall[0, y] = 1f; wall[4, y] = 1f; }
            Check(wall.Find((0, 0), (4, 0)) == null, "there is no way through a wall");
        }

        // ── Recorded breadcrumbs ────────────────────────────────────────────

        private static List<string> Breadcrumbs()
        {
            var lines = new List<string>();
            foreach (string file in Directory.GetFiles(Path.Combine(_repo, "traversals"), "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                string map = Path.GetFileNameWithoutExtension(file);
                var graph = new TraversalGraph();
                graph.StartMap(map);
                var hash = new HashCode64();
                int found = 0;
                for (int i = 0; i < 12 && graph.NodeCount > 0; i++)
                {
                    Vector3 a = graph.Nodes[i * 37 % graph.NodeCount], b = graph.Nodes[(i * 101 + 7) % graph.NodeCount];
                    hash.Add(graph.IsReachable(a, b) ? 1 : 0);
                    if (!graph.FindPath(a, b, out Vector3[] way)) continue;
                    found++;
                    foreach (Vector3 p in way) hash.Add(p);
                }
                lines.Add($"{map} nodes={graph.NodeCount} edges={graph.Edges.Count()} drops={graph.OneWayDrops.Count()} routes={found} {hash}");
            }
            return lines;
        }

        // ── World map routes ────────────────────────────────────────────────

        /// <summary>Routes between fixed random places that are connected on foot, plus one try across regions.</summary>
        private static List<string> Routes(WorldmapID world)
        {
            FieldManager.Instance.WorldmapID = world;
            WorldmapPathfinder.ClearCache();
            var grid = WorldmapPathfinder.GetCachedGrid(world);
            Check(grid != null, $"no grid for {world}");
            var lines = new List<string> { $"cells={grid.Flags.Length} footBlocked={grid.Flags.Count(f => (f & 1) != 0)}" };

            var random = new Random(7);
            var places = new List<Vector3>();
            while (places.Count < 16)
            {
                int x = random.Next(grid.GridW), z = random.Next(grid.GridH);
                Vector3 p = grid.GridToWorld(x, z);
                if (WorldmapPathfinder.IsWalkableWorld(p) && WorldmapPathfinder.GetRegionId(p) > 0) places.Add(p);
            }
            for (int i = 0; i < places.Count; i++)
            {
                Vector3 a = places[i];
                int partner = Enumerable.Range(1, places.Count - 1).Select(d => (i + d) % places.Count)
                    .FirstOrDefault(j => WorldmapPathfinder.GetRegionId(places[j]) == WorldmapPathfinder.GetRegionId(a), (i + 1) % places.Count);
                Vector3[] way = WorldmapPathfinder.FindPath(a, places[partner]);
                var hash = new HashCode64();
                float length = 0f;
                for (int k = 0; way != null && k < way.Length; k++)
                {
                    hash.Add(way[k]);
                    if (k > 0) length += Vector3.Distance(way[k - 1], way[k]);
                }
                lines.Add($"{i}->{partner} region={WorldmapPathfinder.GetRegionId(a)} points={way?.Length ?? 0} length={length:F1} " +
                    $"floorTier={WorldmapPathfinder.LastPathUsedFloorTier} apart={WorldmapPathfinder.LastNoPathWasDisconnected} {hash}");
            }
            return lines;
        }

        /// <summary>The shipped additional ground fills empty cells only, and the island south-west of Arlia is there.</summary>
        private static void AdditionalGround()
        {
            const int width = 7581, depth = 4941; // the Expel grid
            var grid = new WorldmapGridFormat.CachedGrid
            {
                IsV2 = true, GridW = width, GridH = depth, CellSize = 0.5f, WorldMinX = -1920f, WorldMinZ = -1600f,
                Height = new ushort[width, depth], Flags = new byte[(long)width * depth],
            };
            grid.WorldToGrid(-228.7f, -538.7f, out int landingX, out int landingZ);
            grid.WorldToGrid(-215f, -538f, out int knownX, out int knownZ);
            grid.Height[knownX, knownZ] = 12345;
            string file = Path.Combine(_repo, "grids", "worldmap_expel.ground.gz");
            using (var stream = File.OpenRead(file)) WorldmapGridGround.Fill(stream, grid, "expel");
            Check(grid.IsPassable(landingX, landingZ, WorldmapGridFormat.CachedGrid.FlagFootBlocked), "no ground where the psynard lands on the island");
            Check(grid.Height[knownX, knownZ] == 12345, "a cell the grid already had was changed");

            grid.Height = new ushort[10, 10];
            grid.GridW = grid.GridH = 10;
            using (var stream = File.OpenRead(file)) WorldmapGridGround.Fill(stream, grid, "expel");
            Check(grid.Height.Cast<ushort>().All(h => h == 0), "ground of another grid size was used");
        }

        // ── Golden files ────────────────────────────────────────────────────

        private static void Golden(string name, List<string> lines)
        {
            string path = Path.Combine(_repo, "tests", "SO2RAccess.Tests", "golden", name + ".txt");
            if (_update)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, string.Join("\n", lines) + "\n");
                Console.WriteLine($"   written: {name}, {lines.Count} lines");
                return;
            }
            string[] expected = File.ReadAllText(path).Replace("\r", "").TrimEnd('\n').Split('\n');
            Check(expected.Length == lines.Count, $"{name}: {lines.Count} lines instead of {expected.Length}");
            for (int i = 0; i < Math.Min(expected.Length, lines.Count); i++) Same(expected[i], lines[i]);
        }

        /// <summary>FNV hash that is the same on every run, positions rounded to millimetres.</summary>
        private sealed class HashCode64
        {
            private ulong _value = 14695981039346656037;
            public void Add(int i) { _value = (_value ^ (uint)i) * 1099511628211; }
            public void Add(Vector3 p) { Add((int)MathF.Round(p.x * 1000)); Add((int)MathF.Round(p.y * 1000)); Add((int)MathF.Round(p.z * 1000)); }
            public override string ToString() => _value.ToString("x16");
        }
    }
}
