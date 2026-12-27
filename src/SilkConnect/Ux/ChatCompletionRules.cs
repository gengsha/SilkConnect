// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd):
// src/HKMP/Ui/Component/ChatInputComponent.cs & src/HKMP/Game/Command/Client/ClientCommandManager.cs.
// Upstream HKMP portions retain LGPL-2.1-or-later; HollowConnect extensions retain GPL-3.0-only.
// Pure C# session chat history, command/teammate Tab completion, and ghost suffix calculator.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SilkConnect.Ux;

public sealed class ChatHistoryState
{
    public const int DefaultLimit = 100;

    private readonly List<string> entries = new();
    private readonly int limit;
    private int index;
    private string draft = "";

    public ChatHistoryState(int limit = DefaultLimit)
    {
        if (limit < 1) throw new ArgumentOutOfRangeException(nameof(limit));
        this.limit = limit;
    }

    public int Count => entries.Count;
    public int CursorIndex => index;

    public void RecordSubmit(string? message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            string trimmed = message!;
            if (entries.Count == 0 || !string.Equals(entries[entries.Count - 1], trimmed, StringComparison.Ordinal))
            {
                if (entries.Count == limit) entries.RemoveAt(0);
                entries.Add(trimmed);
            }
        }
        ResetNavigation();
    }

    public void ResetNavigation()
    {
        index = entries.Count;
        draft = "";
    }

    public bool TryStepUp(string currentInput, out string nextInput)
    {
        if (index <= 0)
        {
            nextInput = currentInput;
            return false;
        }
        if (index == entries.Count) draft = currentInput ?? "";
        index--;
        nextInput = entries[index];
        return true;
    }

    public bool TryStepDown(out string nextInput)
    {
        if (index >= entries.Count)
        {
            nextInput = draft;
            return false;
        }
        index++;
        nextInput = index == entries.Count ? draft : entries[index];
        return true;
    }
}

public sealed class ChatTabCycler
{
    private string? completionBase;
    private string? lastCompletion;

    public void Clear()
    {
        completionBase = null;
        lastCompletion = null;
    }

    public bool TryAdvance(string currentInput, Func<string, IReadOnlyList<string>> getCandidates, out string completed)
    {
        completed = currentInput;
        if (string.IsNullOrEmpty(currentInput) || currentInput[0] != '/') return false;

        string prefix = string.Equals(currentInput, lastCompletion, StringComparison.Ordinal) && completionBase != null
            ? completionBase
            : currentInput;
        var candidates = getCandidates(prefix);
        if (candidates.Count == 0) return false;

        int current = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            if (string.Equals(candidates[i], currentInput, StringComparison.Ordinal))
            {
                current = i;
                break;
            }
        }

        string candidate = candidates[(current + 1) % candidates.Count];
        completed = candidate;
        if (candidates.Count > 1 && !candidate.EndsWith(" ", StringComparison.Ordinal))
        {
            completionBase = prefix;
            lastCompletion = candidate;
        }
        else
        {
            Clear();
        }
        return true;
    }
}

public static class ChatCompletionEngine
{
    private static readonly string[] BuiltInRoomCommands = { "/list", "/skin", "/team" };

    private static readonly HashSet<string> ArgumentTakingCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "/tp",
        "/teleport",
        "/watch",
        "/spectate",
        "/obs",
        "/schud",
        "/screscue",
        "/scdebug",
        "/sc_debug",
        "/scsettings",
        "/scmenu",
        "/scopacity",
        "/sctransparency",
        "/sctools",
        "/scskin",
        "/scskins"
    };

    private static readonly Dictionary<string, string[]> StaticSubcommands = new(StringComparer.OrdinalIgnoreCase)
    {
        ["/schud"] = new[] { "on", "off", "toggle" },
        ["/screscue"] = new[] { "status", "giveup", "next" },
        ["/scdebug"] = new[] { "show", "export", "recover confirm" },
        ["/sc_debug"] = new[] { "show", "export", "recover confirm" },
        ["/scsettings"] = new[] { "show", "lang auto", "lang zh", "lang en", "lang ja" },
        ["/scmenu"] = new[] { "show", "lang auto", "lang zh", "lang en", "lang ja" },
        ["/scopacity"] = new[] { "100", "75", "50", "25", "0" },
        ["/sctransparency"] = new[] { "100", "75", "50", "25", "0" },
        ["/sctools"] = new[] { "on", "off", "toggle" },
        ["/scskin"] = new[] { "show", "list", "default", "rescan", "set", "teammates on", "teammates off", "share on", "share off", "fulltheme on", "fulltheme off" },
        ["/scskins"] = new[] { "show", "list", "default", "rescan", "set", "teammates on", "teammates off", "share on", "share off", "fulltheme on", "fulltheme off" }
    };

    public static IReadOnlyList<string> GetCompletions(
        string? input,
        bool connected,
        IEnumerable<string>? primaryTriggers,
        IEnumerable<string>? aliases,
        IEnumerable<string>? onlineTeammates,
        int maxLength = 255)
    {
        if (string.IsNullOrEmpty(input) || input![0] != '/') return Array.Empty<string>();

        int separator = 0;
        while (separator < input.Length && !char.IsWhiteSpace(input[separator])) separator++;

        if (separator == input.Length)
        {
            var primaries = new HashSet<string>(primaryTriggers ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var aliasSet = new HashSet<string>(aliases ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

            var allKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in primaries) if (!string.IsNullOrWhiteSpace(p) && p[0] == '/') allKeys.Add(p);
            foreach (var a in aliasSet) if (!string.IsNullOrWhiteSpace(a) && a[0] == '/') allKeys.Add(a);
            if (connected)
            {
                foreach (var r in BuiltInRoomCommands) allKeys.Add(r);
            }

            return allKeys
                .Where(k => k.StartsWith(input, StringComparison.OrdinalIgnoreCase))
                .OrderBy(k => primaries.Contains(k) ? 0 : (aliasSet.Contains(k) ? 2 : 1))
                .ThenBy(k => k, StringComparer.OrdinalIgnoreCase)
                .Select(k => ArgumentTakingCommands.Contains(k) ? k + " " : k)
                .Where(c => !string.Equals(c, input, StringComparison.Ordinal) && c.Length <= maxLength)
                .ToArray();
        }

        string command = input.Substring(0, separator);
        int argStart = separator;
        while (argStart < input.Length && char.IsWhiteSpace(input[argStart])) argStart++;
        string head = input.Substring(0, argStart);
        string partial = input.Substring(argStart);

        if (string.Equals(command, "/tp", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(command, "/teleport", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(command, "/watch", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(command, "/spectate", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(command, "/obs", StringComparison.OrdinalIgnoreCase))
        {
            bool quoted = partial.StartsWith("\"", StringComparison.Ordinal);
            string namePrefix = quoted ? partial.Substring(1) : partial;
            if (namePrefix.Contains("\"") || (!quoted && namePrefix.Any(char.IsWhiteSpace)))
                return Array.Empty<string>();

            return (onlineTeammates ?? Array.Empty<string>())
                .Where(name => !string.IsNullOrEmpty(name) &&
                               !name.Any(c => c == '"' || char.IsControl(c)) &&
                               name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .Select(name => head + (quoted || name.Any(char.IsWhiteSpace) ? "\"" + name + "\"" : name))
                .Where(c => !string.Equals(c, input, StringComparison.Ordinal) && c.Length <= maxLength)
                .ToArray();
        }

        if (StaticSubcommands.TryGetValue(command, out var subcommands))
        {
            return subcommands
                .Where(sub => sub.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
                .OrderBy(sub => sub, StringComparer.OrdinalIgnoreCase)
                .Select(sub => head + sub)
                .Where(c => !string.Equals(c, input, StringComparison.Ordinal) && c.Length <= maxLength)
                .ToArray();
        }

        return Array.Empty<string>();
    }

    public static string ComputeGhostSuffix(string input, string? candidate)
    {
        if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(candidate)) return "";
        string normalized = candidate!;
        // Quoting is applied on Tab; when previewing an unquoted name with spaces,
        // strip quotes so the inline suffix continues seamlessly from the caret.
        if (!normalized.StartsWith(input, StringComparison.OrdinalIgnoreCase))
            normalized = normalized.Replace("\"", "");
        if (!normalized.StartsWith(input, StringComparison.OrdinalIgnoreCase))
            return "";
        if (normalized.Length <= input.Length) return "";
        string suffix = normalized.Substring(input.Length);
        return string.IsNullOrWhiteSpace(suffix) ? "" : suffix;
    }
}
