using ASPAssistant.Core.Placement;

namespace ASPAssistant.Core.Aegir;

/// <summary>
/// 一条吞噬链：格子从鱼头（<c>Cells[0]</c>）排到最前端，除最前端外每格朝向下一格。
/// 链没有环，所以每个人都吃到他后面的整条链：鱼头吃到所有人，越靠前端被标记越多次。
/// 最前端要么朝外（前方必须是空格或场外），要么放一个非阿戈尔的食物（朝向无关）。
/// </summary>
public sealed record AegirChain(IReadOnlyList<BoardCell> Cells)
{
    public BoardCell Head => Cells[0];
    public BoardCell FrontEnd => Cells[^1];
    public int Length => Cells.Count;

    /// <summary>第 <paramref name="index"/> 格（不含最前端）的朝向：指向下一格。</summary>
    public Facing FacingAt(int index) => AegirShapes.Toward(Cells[index], Cells[index + 1]);

    /// <summary>最前端可选的朝向：前方不是链上的格子。前方有没有别的干员（会被吃掉）由调用方再判断。</summary>
    public IEnumerable<Facing> FrontFacings() =>
        AegirShapes.Facings.Where(f => !Cells.Contains(DevourResolver.Front(FrontEnd, f)));
}

/// <summary>
/// 一个吞噬回路：格子从回路头（最先部署，即最靠左、再靠上的那格）开始，每格朝向下一格，最后一格朝向回路头。
/// 环在回路头前断开，所以回路头吃到其余所有人；回路外朝向回路任一格的终端吃到整个回路，而且不会被标记。
/// </summary>
public sealed record AegirLoop(IReadOnlyList<BoardCell> Cells)
{
    public BoardCell Head => Cells[0];
    public int Size => Cells.Count;

    public Facing FacingAt(int index) => AegirShapes.Toward(Cells[index], Cells[(index + 1) % Cells.Count]);
}

/// <summary>终端位：站在 <see cref="Cell"/>、朝向 <see cref="Facing"/>，正对结构里的第 <see cref="Attach"/> 格。</summary>
public readonly record struct TerminalSpot(BoardCell Cell, Facing Facing, int Attach);

/// <summary>
/// 鱼头摆法的形状：在给定的可用格子上执行时列举链、回路与终端位，只描述格子和朝向，不放干员。
/// 单大鱼与层数优先用一条链就够（回路加 1 个终端等于 5 格直链）；多大鱼才需要回路加 2–3 个终端，或在链头前多接鱼头。
/// </summary>
public static class AegirShapes
{
    public static readonly IReadOnlyList<Facing> Facings = [Facing.Right, Facing.Down, Facing.Left, Facing.Up];

    // 宫殿（m10）D6 传送炮的落点与周围一格会周期性受伤，与 PlacementPlanner.PalaceTeleport 相同，不放鱼头。
    private const string PalaceMap = "m10";
    private static readonly BoardCell PalaceLanding = new(3, 3);

    /// <summary>能放阿戈尔的格子：地面、特殊格与高台（高台只能放远程），去掉宫殿传送炮的伤害区。</summary>
    public static IReadOnlySet<BoardCell> UsableCells(GarrisonMap map) => map.AllCells()
        .Where(c => c.Type is BoardCellType.Ground or BoardCellType.Special or BoardCellType.High)
        .Select(c => c.Cell)
        .Where(c => !(map.Id == PalaceMap
            && Math.Max(Math.Abs(c.Col - PalaceLanding.Col), Math.Abs(c.Row - PalaceLanding.Row)) <= 1))
        .ToHashSet();

    /// <summary>
    /// 坏地板（2026-12-01 使用者实测反馈）：活性源石（站着的干员持续掉血）与沼泽（干员攻速逐渐下降）。
    /// 大鱼不站上去；其余开战后还站着的人（没倒、替身、复活、没死的食物）尽量不站。开战就倒下的人站哪都没差。
    /// </summary>
    public static IReadOnlyDictionary<BoardCell, TerrainKind> Hazards(GarrisonMap map) => map.Terrain
        .Where(t => t.Value is TerrainKind.Infection or TerrainKind.Mire)
        .ToDictionary(t => t.Key, t => t.Value);

    /// <summary>所有 <paramref name="length"/> 格的有向链（格子不重复的路径），鱼头在前；同一条路径正反两个方向各算一条。</summary>
    public static IReadOnlyList<AegirChain> Chains(IReadOnlySet<BoardCell> cells, int length)
    {
        var result = new List<AegirChain>();
        if (length < 1) return result;
        var path = new List<BoardCell>(length);
        var used = new HashSet<BoardCell>();

        void Walk()
        {
            if (path.Count == length)
            {
                result.Add(new([.. path]));
                return;
            }
            foreach (var f in Facings)
            {
                var next = DevourResolver.Front(path[^1], f);
                if (!cells.Contains(next) || !used.Add(next)) continue;
                path.Add(next);
                Walk();
                path.RemoveAt(path.Count - 1);
                used.Remove(next);
            }
        }

        foreach (var start in InDeployOrder(cells))
        {
            path.Add(start);
            used.Add(start);
            Walk();
            path.Clear();
            used.Clear();
        }
        return result;
    }

    /// <summary>所有 <paramref name="size"/> 格的有向回路（顺、逆时针各一个），从回路头开始排。方格上的回路只有 4、6、8… 格。</summary>
    public static IReadOnlyList<AegirLoop> Loops(IReadOnlySet<BoardCell> cells, int size)
    {
        var result = new List<AegirLoop>();
        if (size < 4 || size % 2 != 0) return result;
        var path = new List<BoardCell>(size);
        var used = new HashSet<BoardCell>();

        foreach (var head in InDeployOrder(cells))
        {
            void Walk()
            {
                var cur = path[^1];
                if (path.Count == size)
                {
                    if (Math.Abs(cur.Col - head.Col) + Math.Abs(cur.Row - head.Row) == 1) result.Add(new([.. path]));
                    return;
                }
                foreach (var f in Facings)
                {
                    var next = DevourResolver.Front(cur, f);
                    // 回路头必须是回路里最先部署的格子，其余格子都排在它后面
                    if (!cells.Contains(next) || !DeployedAfter(next, head) || !used.Add(next)) continue;
                    path.Add(next);
                    Walk();
                    path.RemoveAt(path.Count - 1);
                    used.Remove(next);
                }
            }

            path.Add(head);
            Walk();
            path.Clear();
            used.Clear();
        }
        return result;
    }

    /// <summary>回路外可接终端的位置：与回路相邻、不在回路上的可用格，朝向相邻的回路格。</summary>
    public static IReadOnlyList<TerminalSpot> TerminalSpots(AegirLoop loop, IReadOnlySet<BoardCell> cells) =>
        Spots(loop.Cells, Enumerable.Range(0, loop.Size), cells);

    /// <summary>链头前还能接的鱼头位置（多大鱼）：与链头相邻、不在链上，朝向链头；每个都吃到整条链。</summary>
    public static IReadOnlyList<TerminalSpot> HeadSpots(AegirChain chain, IReadOnlySet<BoardCell> cells) =>
        Spots(chain.Cells, [0], cells);

    public static Facing Toward(BoardCell from, BoardCell to) => (to.Col - from.Col, to.Row - from.Row) switch
    {
        (1, 0) => Facing.Right,
        (-1, 0) => Facing.Left,
        (0, 1) => Facing.Down,
        (0, -1) => Facing.Up,
        _ => throw new ArgumentException($"({from.Col},{from.Row}) 与 ({to.Col},{to.Row}) 不相邻"),
    };

    private static IReadOnlyList<TerminalSpot> Spots(IReadOnlyList<BoardCell> structure, IEnumerable<int> attachable,
        IReadOnlySet<BoardCell> cells)
    {
        var spots = new List<TerminalSpot>();
        foreach (int i in attachable)
            foreach (var f in Facings)
            {
                var spot = DevourResolver.Front(structure[i], f);
                if (cells.Contains(spot) && !structure.Contains(spot))
                    spots.Add(new(spot, Toward(spot, structure[i]), i));
            }
        return spots;
    }

    private static IEnumerable<BoardCell> InDeployOrder(IEnumerable<BoardCell> cells) =>
        cells.OrderBy(c => c.Col).ThenBy(c => c.Row);

    private static bool DeployedAfter(BoardCell a, BoardCell b) => a.Col != b.Col ? a.Col > b.Col : a.Row > b.Row;
}
