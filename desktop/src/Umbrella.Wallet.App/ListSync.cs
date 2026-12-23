using System.Collections.ObjectModel;

namespace Umbrella.Wallet.App;

/// <summary>
/// Brings a list on screen to a new state by touching only the rows that differ.
///
/// The lists used to be emptied and filled again on every refresh. Each row is a small tree of controls, so
/// that rebuilt and re-laid every one of them: the page paused, the list blinked and lost its place, and a
/// row under the pointer lost its hover, once a minute and when nothing had changed at all.
/// </summary>
public static class ListSync
{
    /// <summary>Rows are matched by position and compared by value (the rows are records).</summary>
    public static void To<T>(ObservableCollection<T> shown, IReadOnlyList<T> wanted)
    {
        var comparer = EqualityComparer<T>.Default;
        var common = Math.Min(shown.Count, wanted.Count);
        for (var i = 0; i < common; i++)
        {
            if (!comparer.Equals(shown[i], wanted[i])) shown[i] = wanted[i];
        }

        while (shown.Count > wanted.Count) shown.RemoveAt(shown.Count - 1);
        for (var i = shown.Count; i < wanted.Count; i++) shown.Add(wanted[i]);
    }

    /// <summary>
    /// The same, for rows that have an identity (a transaction, a wallet): a row that moved is moved, and a
    /// new one on top is inserted, instead of every row below it being rewritten.
    /// </summary>
    public static void To<T, TKey>(ObservableCollection<T> shown, IReadOnlyList<T> wanted, Func<T, TKey> key)
        where TKey : notnull
    {
        var keep = new HashSet<TKey>(wanted.Select(key));
        for (var i = shown.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(key(shown[i]))) shown.RemoveAt(i);
        }

        var comparer = EqualityComparer<T>.Default;
        var keys = EqualityComparer<TKey>.Default;
        for (var i = 0; i < wanted.Count; i++)
        {
            var id = key(wanted[i]);
            var at = -1;
            for (var j = i; j < shown.Count; j++)
            {
                if (keys.Equals(key(shown[j]), id)) { at = j; break; }
            }

            if (at < 0) shown.Insert(i, wanted[i]);
            else
            {
                if (at != i) shown.Move(at, i);
                if (!comparer.Equals(shown[i], wanted[i])) shown[i] = wanted[i];
            }
        }

        while (shown.Count > wanted.Count) shown.RemoveAt(shown.Count - 1);
    }
}
