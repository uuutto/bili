namespace Bili.Core;

// Windows virtual keys. Persisted slots are ordered by action, independent of UI language.
public static class PlaybackKeys
{
    static readonly int[] actions = [37, 39, 38, 40, 'M', 'D', 'U', 'I', 'N', 'P', 'F', 'J'];
    public static int[] Defaults => [.. actions];
    public static readonly IReadOnlyList<int> Steps = Array.AsReadOnly<int>([5, 10, 15, 30]);
    public static bool Allowed(int code) => code is >= 37 and <= 40 or >= 'A' and <= 'Z' and not ('B' or 'Q' or 'T' or 'S');
    public static bool IsDefault(int key) => actions.Contains(key);
    public static bool Valid(int[]? keys) =>
        keys?.Length == actions.Length && keys.All(Allowed) && keys.Distinct().Count() == actions.Length;

    public static int[] Assign(int[] keys, int slot, int code)
    {
        if (!Allowed(code)) throw new ArgumentOutOfRangeException(nameof(code));
        int[] result = [.. keys];
        int conflict = Array.IndexOf(keys, code);
        if (conflict >= 0) result[conflict] = keys[slot];
        result[slot] = code;
        return result;
    }
    public static int Resolve(int[] keys, int physical)
    {
        int slot = Array.IndexOf(keys, physical);
        return slot < 0 ? 0 : actions[slot];
    }
    public static int Binding(int[] keys, int action) => keys[Array.IndexOf(actions, action)];
}
