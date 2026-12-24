using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;

namespace SO2RAccess
{
    /// <summary>
    /// Adds ground the shipped world map grids lack. The bakes loaded some streamed map pieces on the wrong
    /// layer, so whole islands had no ground and every walk there was refused (2026-12-24). The addition is
    /// applied in memory, because a player keeps the grid file unpacked by an earlier version. Cells the grid
    /// has are never changed. Made by the robot step 'bake-missing' and tools/worldmap/add_missing_ground.py.
    /// </summary>
    internal static class WorldmapGridGround
    {
        private const string Magic = "WMGA";
        private const byte NoOffset = 125;
        private const ushort NoClearance = ushort.MaxValue;

        /// <summary>Fills the cells without ground of a freshly loaded grid. Call before its clearance lane is built.</summary>
        public static void AddTo(WorldmapGridFormat.CachedGrid grid, string mapName)
        {
            if (!grid.IsV2) return;
            var assembly = Assembly.GetExecutingAssembly();
            string resource = Array.Find(assembly.GetManifestResourceNames(),
                n => n.EndsWith($"grids.worldmap_{mapName}.ground.gz", StringComparison.OrdinalIgnoreCase));
            if (resource == null)
            {
                DebugLogger.LogState($"[GridGen] No additional ground shipped for {mapName}.");
                return;
            }

            using var stream = assembly.GetManifestResourceStream(resource);
            Fill(stream, grid, mapName);
        }

        /// <summary>Reads one packed ground file into the empty cells of a grid of the same size.</summary>
        internal static void Fill(Stream stream, WorldmapGridFormat.CachedGrid grid, string mapName)
        {
            using var unpacked = new GZipStream(stream, CompressionMode.Decompress);
            using var reader = new BinaryReader(unpacked);
            string magic = new string(reader.ReadChars(4));
            int width = reader.ReadInt32(), depth = reader.ReadInt32(), count = reader.ReadInt32();
            if (magic != Magic || width != grid.GridW || depth != grid.GridH)
            {
                MelonLoader.MelonLogger.Warning(
                    $"[GridGen] Additional ground of {mapName} is for a {width}x{depth} grid, this one is {grid.GridW}x{grid.GridH}: not used.");
                return;
            }

            int added = 0;
            for (int i = 0; i < count; i++)
            {
                int ax = reader.ReadUInt16(), az = reader.ReadUInt16();
                ushort height = reader.ReadUInt16();
                byte flags = reader.ReadByte(), offsetX = reader.ReadByte(), offsetZ = reader.ReadByte();
                ushort clearance = reader.ReadUInt16();
                if (grid.Height[ax, az] != 0) continue; // a newer bake knows this cell
                long key = (long)ax * grid.GridH + az;
                grid.Height[ax, az] = height;
                grid.Flags[key] = flags;
                if (grid.ClearanceOffsets != null && (offsetX != NoOffset || offsetZ != NoOffset))
                    grid.ClearanceOffsets[key] = (WorldmapGridFormat.DecodeClearanceOffset(offsetX), WorldmapGridFormat.DecodeClearanceOffset(offsetZ));
                if (grid.ClearanceValues != null && clearance != NoClearance)
                    grid.ClearanceValues[key] = clearance / 100f;
                added++;
            }
            DebugLogger.LogState($"[GridGen] Additional ground of {mapName}: {added} of {count} cells added.");
        }
    }
}
