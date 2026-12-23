using System;
using System.Collections.Generic;

// Just enough of Unity, MelonLoader and the game for the linked mod files to compile and run.
namespace UnityEngine
{
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 zero => new Vector3(0, 0, 0);
        public static Vector3 up => new Vector3(0, 1, 0);
        public float sqrMagnitude => x * x + y * y + z * z;
        public float magnitude => MathF.Sqrt(sqrMagnitude);
        public Vector3 normalized { get { float m = magnitude; return m > 1e-5f ? this / m : zero; } }
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator *(Vector3 a, float f) => new Vector3(a.x * f, a.y * f, a.z * f);
        public static Vector3 operator /(Vector3 a, float f) => new Vector3(a.x / f, a.y / f, a.z / f);
        public static float Distance(Vector3 a, Vector3 b) => (a - b).magnitude;
        public static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
        public static Vector3 Lerp(Vector3 a, Vector3 b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);
    }

    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
        public static float Distance(Vector2 a, Vector2 b) => MathF.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y));
    }

    public struct Vector2Int
    {
        public int x, y;
        public Vector2Int(int x, int y) { this.x = x; this.y = y; }
    }

    public static class Mathf
    {
        public static float Abs(float f) => Math.Abs(f);
        public static int Abs(int i) => Math.Abs(i);
        public static float Sqrt(float f) => MathF.Sqrt(f);
        public static int CeilToInt(float f) => (int)Math.Ceiling(f);
        public static int FloorToInt(float f) => (int)Math.Floor(f);
        public static int RoundToInt(float f) => (int)Math.Round(f);
        public static float Clamp(float v, float a, float b) => Math.Clamp(v, a, b);
        public static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
        public static int Clamp(int v, int a, int b) => Math.Clamp(v, a, b);
        public static float Max(float a, float b) => Math.Max(a, b);
        public static int Max(int a, int b) => Math.Max(a, b);
        public static float Min(float a, float b) => Math.Min(a, b);
        public static int Min(int a, int b) => Math.Min(a, b);
    }
}

namespace MelonLoader
{
    public static class MelonLogger
    {
        public static void Msg(string text) { }
        public static void Warning(string text) { }
        public static void Error(string text) => Console.WriteLine("mod error: " + text);
    }
}

namespace MelonLoader.Utils
{
    public static class MelonEnvironment { public static string UserDataDirectory => "UserData"; }
}

namespace Il2CppTMPro { public class TMP_Text { public string text; } }

namespace Il2CppGame
{
    public class GameText : Il2CppTMPro.TMP_Text { }
    public enum PlayerID { INVALID, CLAUDE }
    public enum FactorID { INVALID }
    public class Named { public string itemNameID, messageID, CharacterName; }

    /// <summary>Answers like the game does for an unknown key: with the key itself.</summary>
    public class TextManager
    {
        public enum MessageType { System, Item }
        public static TextManager Instance = new TextManager();
        public string GetMessage(string id, MessageType type) => type == MessageType.Item ? id : null;
    }

    public class ParameterManager
    {
        public static ParameterManager Instance = new ParameterManager();
        public ParameterManager UserParameter => this;
        public Named GetCharacterParameter(PlayerID id) => null;
        public Named GetItemParameter(int id) => new Named { itemNameID = id == 1 ? "ITEM_BLUE_BERRY" : "0813" };
        public string GetItemMessage(string id) => null;
        public Named GetFactorParameter(FactorID id) => null;
        public string GetFactorMessage(string id) => null;
    }

    public enum WorldmapID { INVALID, EXPEL, NEDE }

    [Flags] public enum FieldBitFlag { Bunny = 1, Psynard = 2 }

    public class FieldPlayer { public T TryCast<T>() where T : class => this as T; }
    public class FieldBunny : FieldPlayer { }

    public class FieldManager
    {
        public static FieldManager Instance = new FieldManager();
        public WorldmapID WorldmapID = WorldmapID.EXPEL;
        public bool IsExistWorldGridData() => true;
        public bool IsFieldFlag(FieldBitFlag flag) => false;
        public FieldPlayer GetControlPlayer() => new FieldPlayer();
    }
}

namespace SO2RAccess
{
    public static class DebugLogger
    {
        public static bool Enabled => false;
        public static void LogState(string text) { }
    }

    public static class ModSettings { public static string Language = "en"; }

    public static class WorldmapFishingStands
    {
        public static string MapName(Il2CppGame.WorldmapID id) => id switch
        {
            Il2CppGame.WorldmapID.EXPEL => "expel",
            Il2CppGame.WorldmapID.NEDE => "nede",
            _ => null,
        };
    }
}
