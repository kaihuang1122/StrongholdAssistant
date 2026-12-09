using ASPAssistant.Core.Aegir;
using ASPAssistant.Core.Placement;

namespace StrongholdAssistant.Tests;

/// <summary>
/// 原型 devour.py 里 devour() 的逐行移植（只保留标记部分），当参考实现对照 <see cref="DevourResolver.Mark"/>。
/// 刻意保持原型的写法（字符朝向、defaultdict），不要顺手改成和正式代码一样。
/// </summary>
internal static class DevourPrototype
{
    private static readonly Dictionary<char, (int Dx, int Dy)> Dirs = new()
    {
        ['R'] = (1, 0), ['L'] = (-1, 0), ['D'] = (0, 1), ['U'] = (0, -1),
    };

    public static List<(BoardCell By, BoardCell Target)> Devour(IEnumerable<DevourUnit> source)
    {
        var units = source.ToDictionary(u => (u.Cell.Col, u.Cell.Row), u => (Aegir: u.IsAegir, Facing: u.Facing switch
        {
            Facing.Right => 'R', Facing.Left => 'L', Facing.Down => 'D', _ => 'U',
        }));
        var marksBy = new Dictionary<(int, int), List<(int, int)>>();   // 标记者 -> 按顺序的目标
        var log = new List<(BoardCell, BoardCell)>();                   // 全局标记顺序

        List<(int, int)> MarksBy((int, int) key)                        // defaultdict(list)
        {
            if (!marksBy.TryGetValue(key, out var list)) marksBy[key] = list = [];
            return list;
        }

        foreach (var x in units.Keys.Where(c => units[c].Aegir).OrderBy(c => c.Item1).ThenBy(c => c.Item2))
        {
            var (dx, dy) = Dirs[units[x].Facing];
            var cur = x;
            while (true)
            {
                var nxt = (cur.Item1 + dx, cur.Item2 + dy);
                if (!units.ContainsKey(nxt)) break;
                if (nxt == x || MarksBy(x).Contains(nxt) || marksBy.ContainsKey(nxt) && marksBy[nxt].Contains(x))
                    break;                                              // 自身 / 已标记过 / 已标记过自己的捕食者
                MarksBy(x).Add(nxt);
                log.Add((new(x.Item1, x.Item2), new(nxt.Item1, nxt.Item2)));
                if (!units[nxt].Aegir) break;
                cur = nxt;
                (dx, dy) = Dirs[units[cur].Facing];
            }
        }
        return log;
    }

    /// <summary>
    /// 原型的回路模板枚举（dfs）：从每格出发，只走部署顺序在起点之后的格子，回到起点且长度为 4/6/8 时记下。
    /// 结果按格子集合去重（frozenset），键是回路格数。
    /// </summary>
    public static Dictionary<int, HashSet<string>> Loops(IEnumerable<BoardCell> deployable)
    {
        var cells = deployable.Select(c => (c.Col, c.Row)).ToHashSet();
        var adj = cells.ToDictionary(c => c, c => Dirs.Values.Select(d => (c.Col + d.Dx, c.Row + d.Dy)).Where(cells.Contains).ToList());
        var found = new Dictionary<int, HashSet<string>>();

        void Dfs((int, int) start, List<(int, int)> path, HashSet<(int, int)> seen)
        {
            var cur = path[^1];
            foreach (var n in adj[cur])
            {
                if (n == start && path.Count >= 4 && path.Count % 2 == 0)
                {
                    if (!found.TryGetValue(path.Count, out var bucket)) found[path.Count] = bucket = [];
                    bucket.Add(Key(path));
                }
                else if (!seen.Contains(n) && path.Count < 8 && n.CompareTo(start) > 0)
                {
                    seen.Add(n); path.Add(n); Dfs(start, path, seen); path.RemoveAt(path.Count - 1); seen.Remove(n);
                }
            }
        }

        foreach (var origin in cells) Dfs(origin, [origin], [origin]);
        return found;
    }

    /// <summary>格子集合的键（与顺序无关）。</summary>
    public static string Key(IEnumerable<(int Col, int Row)> cells) =>
        string.Join(";", cells.OrderBy(c => c).Select(c => $"{c.Col},{c.Row}"));
}
