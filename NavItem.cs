using Il2CppGame;
using UnityEngine;

namespace SO2RAccess
{
    internal struct NavItem
    {
        public string    Label;
        public float     Distance;
        public Vector3   Position;
        /// <summary>
        /// Live transform of the target object (NPCs, chests, markers).
        /// Updated each frame during auto-walk so moving NPCs are tracked.
        /// Null for exits — their position in the world does not change.
        /// </summary>
        public Transform LiveTransform;
        /// <summary>
        /// True for functional NPCs (shops, inns, guilds) that are commonly
        /// behind counters. These skip the NavMesh reachability filter because
        /// the game allows interaction over the counter.
        /// </summary>
        public bool      IsCounterNpc;
        /// <summary>
        /// Optional world position to face on arrival (e.g. water center for
        /// fishing spots). Used instead of LiveTransform for facing when the
        /// target object is off the NavMesh and shouldn't drive distance checks.
        /// </summary>
        public Vector3?  FacePosition;
        /// <summary>
        /// True for targets that are still listed but no longer worth a beacon:
        /// an opened chest. Set by the builder so beacon code never parses labels.
        /// </summary>
        public bool      Consumed;
        /// <summary>
        /// What the target is when it is an interactable (fishing spot, gathering
        /// point, switch…); None for everything else. Set by the builder so the
        /// beacon code and the arrival logic never parse labels.
        /// </summary>
        public InteractableKind Kind;
        /// <summary>
        /// Name for the messages after the start of a walk, when the list label
        /// says things that are no longer true on arrival; null = the label.
        /// </summary>
        public string    ArrivalLabel;

        /// <summary>A way auto-walk would follow by floor scan counts as reachable (<see cref="FieldRoutePlanner.HasScannedWay"/>).</summary>
        public bool      ScanForWay;
        /// <summary>True for fishing spots on any map.</summary>
        public bool      IsFishing => Kind == InteractableKind.Fishing;
        /// <summary>True for world map dungeon symbols; cities are the other Location kind.</summary>
        public bool      IsDungeon;
        /// <summary>World map places only: the place's identity, which decides which gates are its own.</summary>
        public LocalityID Locality;
        /// <summary>How the target takes the player to another map without being a door or gate.</summary>
        public CrossingKind Crossing;
        /// <summary>
        /// True when a PROVEN region lookup says the target cannot be reached in
        /// the current travel mode (world map fishing stands). The builder
        /// annotates the label; the item stays listed.
        /// </summary>
        public bool      Unreachable;
        /// <summary>
        /// World map fishing only: the lake's nearest bake-PROVEN stand, set when
        /// it differs from the listed nearest-shore stand. The route planner
        /// retargets to it once, silently, when the nearest stand's route is
        /// refused by the body sweep (user decision 2026-09-09).
        /// </summary>
        public Vector3?  FishingFallback;
        /// <summary>Water point to face at <see cref="FishingFallback"/>.</summary>
        public Vector3?  FishingFallbackFace;
        /// <summary>World map fishing only: the listed stand's proof swept nothing (see <see cref="FishingStandEntry.GridOnlyProof"/>).</summary>
        public bool      FishingGridOnlyProof;
        /// <summary>World map fishing only: the same for <see cref="FishingFallback"/>.</summary>
        public bool      FishingFallbackGridOnly;
        /// <summary>
        /// Identity for stable numbering: something that names the same
        /// thing after the field is rebuilt (chests use their save flag,
        /// fishing spots their water place ID). Null = the resting position
        /// rounded to half a metre is used. Never a Unity object or instance
        /// ID: a battle reloads the field and every object comes back with a
        /// new ID, which used to renumber every chest after every fight.
        /// </summary>
        public string Identity;
        /// <summary>
        /// Loc key wrapped around the numbered label for a state the player
        /// can see ("{0}, pressed" for a switch); null for none. Applied by
        /// the builder after numbering so the number stays stable.
        /// </summary>
        public string NoteKey;
        /// <summary>
        /// Identity of the group the item belongs to, numbered in that group's
        /// sequence: a switch carries the boulder it feeds ("boulder16:1506"),
        /// spoken as "Switch 3, boulder 2". Null for everything else.
        /// </summary>
        public string GroupIdentity;
    }

    /// <summary>How a crossing is used once the player is there.</summary>
    internal enum CrossingKind
    {
        /// <summary>Not a crossing.</summary>
        None,

        /// <summary>Stepping onto the spot starts it (an event trigger on the floor).</summary>
        WalkIn,

        /// <summary>Somebody takes the party across when spoken to.</summary>
        Talk,
    }
}
