using System;

namespace SilkConnect.Room;

// Connection is issued by the room. Revision advances on every change, including leave.
// A new connection can start its scene visits and revisions from one again.
internal readonly struct VisitStamp : IComparable<VisitStamp>
{
    internal readonly ulong Connection;
    internal readonly uint Revision;

    internal VisitStamp(ulong connection, uint revision) => (Connection, Revision) = (connection, revision);

    public int CompareTo(VisitStamp other) => Connection == other.Connection
        ? Revision.CompareTo(other.Revision) : Connection.CompareTo(other.Connection);
}

internal sealed class MemberVisit
{
    internal VisitStamp Stamp { get; private set; }
    internal int Visit { get; private set; }
    internal string Scene { get; private set; } = "";
    internal int Slot { get; private set; }
    internal bool Connected { get; private set; }
    internal bool QuestStage { get; private set; }

    internal static bool SupportsQuestStage(string scene) => scene is "Library_13" or "Bone_East_08";

    internal bool IsInScene(string localScene) => Connected && localScene.Length != 0 && Scene == localScene;

    internal bool CanApply(VisitStamp stamp, int visit, string scene, int slot, bool connected) =>
        stamp.Connection != 0 && stamp.Revision != 0 && stamp.CompareTo(Stamp) > 0 &&
        (stamp.Connection != Stamp.Connection || Connected && visit >= Visit) &&
        visit >= 0 && slot is >= 0 and <= 4 && scene.Length <= 160 && !ContainsControl(scene) &&
        (scene.Length == 0 || connected && visit > 0 && slot > 0);

    internal bool Apply(VisitStamp stamp, int visit, string scene, int slot, bool connected, bool questStage = false)
    {
        if (!CanApply(stamp, visit, scene, slot, connected)) return false;
        Stamp = stamp;
        Visit = visit;
        Scene = scene;
        Slot = slot;
        Connected = connected;
        QuestStage = connected && SupportsQuestStage(scene) && questStage;
        return true;
    }

    internal bool MarkDisconnectedLocally()
    {
        if (!Connected) return false;
        Scene = "";
        Slot = 0;
        Connected = false;
        QuestStage = false;
        return true;
    }

    private static bool ContainsControl(string value)
    {
        foreach (char character in value)
            if (char.IsControl(character)) return true;
        return false;
    }
}

