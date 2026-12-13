using System.Collections.Generic;
using System.Linq;
namespace SilkConnect.Combat;

// Reliable handoff baselines retain the last observed state of each actor.
// Revision ordering restarts per authority epoch, independently for every slot.
internal sealed class EncounterFrames<T>
{
    internal readonly struct Frame
    {
        internal readonly ulong Entity, Epoch;
        internal readonly uint Revision;
        internal readonly T Data;
        internal Frame(ulong entity, ulong epoch, uint revision, T data) => (Entity, Epoch, Revision, Data) = (entity, epoch, revision, data);
    }
    private readonly Dictionary<ulong, Frame> frames = new();
    private ulong attempt, epoch;
    internal void Follow(ulong nextAttempt, ulong nextEpoch)
    {
        if (attempt != nextAttempt) frames.Clear();
        attempt = nextAttempt; epoch = nextEpoch;
    }
    internal bool Store(ulong suppliedAttempt, ulong suppliedEpoch, ulong entity, uint revision, T data)
    {
        if (attempt == 0 || suppliedAttempt != attempt || suppliedEpoch != epoch || entity == 0 || revision == 0 ||
            frames.TryGetValue(entity, out var prior) && prior.Epoch == epoch && revision <= prior.Revision) return false;
        frames[entity] = new Frame(entity, epoch, revision, data);
        return true;
    }
    internal bool TryGet(ulong entity, out Frame frame) => frames.TryGetValue(entity, out frame);
    internal IEnumerable<Frame> Snapshot() => frames.Values.OrderBy(frame => frame.Entity);
}
