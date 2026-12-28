using System;
using System.Collections.Generic;

/// <summary>
/// Turns the roster Flutter sends into the ordered part of the referral chain the garden shows.
///
/// The order is what makes the result a chain rather than a crowd: it runs outward from the player one
/// step at a time, so cutting it at any length never shows someone while leaving out a closer person.
/// Within a step the upline comes first, and people invited by the same fellow stay next to each other.
/// </summary>
public static class FellowshipChain
{
    /// <summary>
    /// The first <paramref name="max"/> fellows, nearest first. Null entries and repeated user ids are
    /// dropped. Never modifies <paramref name="fellows"/>.
    /// </summary>
    public static List<FellowProfileData> Select(IList<FellowProfileData> fellows, int max)
    {
        List<FellowProfileData> people = Distinct(fellows);
        people.Sort(CompareByStep);

        // Steps are resolved nearest first, so a fellow's inviter already has a position by the time the
        // fellow is placed.
        var position = new Dictionary<string, int>();
        var result = new List<FellowProfileData>(people.Count);

        for (int start = 0; start < people.Count;)
        {
            int end = start + 1;
            while (end < people.Count && Rank(people[end]) == Rank(people[start])) end++;

            List<FellowProfileData> step = people.GetRange(start, end - start);
            step.Sort((a, b) =>
            {
                int byInviter = InviterPosition(a, position).CompareTo(InviterPosition(b, position));
                return byInviter != 0 ? byInviter : CompareByStep(a, b);
            });

            foreach (FellowProfileData f in step)
            {
                if (!string.IsNullOrEmpty(f.userId)) position[f.userId] = result.Count;
                result.Add(f);
            }

            start = end;
        }

        if (result.Count > max) result.RemoveRange(Math.Max(0, max), result.Count - Math.Max(0, max));
        return result;
    }

    /// <summary>Copy of the roster without null entries or repeated user ids, in the order sent.</summary>
    public static List<FellowProfileData> Distinct(IList<FellowProfileData> fellows)
    {
        var result = new List<FellowProfileData>();
        if (fellows == null) return result;

        var seen = new HashSet<string>();
        foreach (FellowProfileData f in fellows)
        {
            if (f == null) continue;
            // An account without an id cannot be recognised as a repeat, so it is always kept.
            if (!string.IsNullOrEmpty(f.userId) && !seen.Add(f.userId)) continue;
            result.Add(f);
        }

        return result;
    }

    /// <summary>
    /// Lower is closer: inviter = 1, invited by the player = 2, inviter's inviter = 3, and so on. A fellow
    /// with no level (older app builds) sorts last.
    /// </summary>
    public static int Rank(FellowProfileData f)
    {
        int depth = f.isDirect ? 1 : f.level;
        if (depth <= 0) return int.MaxValue;

        return depth * 2 - (f.IsUpline ? 1 : 0);
    }

    private static int InviterPosition(FellowProfileData f, Dictionary<string, int> position)
    {
        // Only the downline branches; there is one upline person per step.
        if (f.IsUpline || string.IsNullOrEmpty(f.invitedById)) return int.MaxValue;
        return position.TryGetValue(f.invitedById, out int index) ? index : int.MaxValue;
    }

    /// <summary>Ends on the user id so equal fellows keep the same place on every refresh.</summary>
    private static int CompareByStep(FellowProfileData a, FellowProfileData b)
    {
        int byRank = Rank(a).CompareTo(Rank(b));
        if (byRank != 0) return byRank;

        int byCoins = b.noorCoins.CompareTo(a.noorCoins);
        return byCoins != 0 ? byCoins : string.CompareOrdinal(a.userId, b.userId);
    }
}
