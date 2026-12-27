using System;
using System.IO;
using System.Text;

namespace SilkConnect.Progress;

internal enum WishStep { None, Prompt, Begin, Result, Waiting, InputReady, Donate }

// Track only the current native interaction. Waiting is a snapshot, not an error:
// the player may simply be reading the prompt.
internal sealed class WishWatch
{
    internal ProgressId Id { get; private set; }
    internal WishStep Stage { get; private set; }
    internal float Started { get; private set; }
    private int visit, slot;
    private bool reported;

    internal void Clear() => Id = ProgressId.None;

    internal bool Enter(ProgressId id, int currentVisit, int currentSlot, WishStep step, float now)
    {
        bool same = Id == id && visit == currentVisit && slot == currentSlot;
        if (step == WishStep.Result && (!same || Stage != WishStep.Begin)) return false;
        if (same && (Stage == step || (step == WishStep.Begin && Stage == WishStep.Result))) return false;
        if (step != WishStep.Result)
        {
            Started = now;
            reported = false;
        }
        (Id, visit, slot, Stage) = (id, currentVisit, currentSlot, step);
        return true;
    }

    internal WishStep Sample(int currentVisit, int currentSlot, bool inputReady, float now)
    {
        if (visit != currentVisit || slot != currentSlot) Clear();
        if (Id == ProgressId.None) return WishStep.None;
        if (inputReady)
        {
            Clear();
            return WishStep.InputReady;
        }
        if (reported || now - Started < 15f) return WishStep.None;
        reported = true;
        return WishStep.Waiting;
    }
}

// Append across restarts without copying the general BepInEx log or other mods' output.
internal static class WishJournal
{
    internal const int Limit = 16 * 1024;
    internal static void Append(string directory, string line)
    {
        string path = Path.Combine(directory, "SilkConnect-wishes.log");
        string entry = line + Environment.NewLine;
        int bytes = Encoding.UTF8.GetByteCount(entry);
        if (bytes > Limit) return;
        var file = new FileInfo(path);
        if (file.Exists && file.Length + bytes > Limit)
        {
            if (file.Length <= Limit) File.Copy(path, path + ".1", overwrite: true);
            File.WriteAllText(path, entry);
        }
        else File.AppendAllText(path, entry);
    }
}
