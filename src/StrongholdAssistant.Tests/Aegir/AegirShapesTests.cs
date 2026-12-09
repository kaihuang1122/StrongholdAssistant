using System.Text.Json;
using ASPAssistant.Core.Aegir;
using ASPAssistant.Core.Placement;

namespace StrongholdAssistant.Tests;

public class AegirShapesTests
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "data");

    private static readonly Lazy<GarrisonBoardData> Board = new(() =>
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Data, "garrison_maps.json")));
        return GarrisonBoardStore.Parse(doc.RootElement);
    });

    private static IReadOnlySet<BoardCell> Deployable(GarrisonMap map) => map.AllCells()
        .Where(c => c.Type is BoardCellType.Ground or BoardCellType.Special or BoardCellType.High)
        .Select(c => c.Cell).ToHashSet();

    // 名字各不相同的阿戈尔，只看标记结构。
    private static DevourUnit Unit(BoardCell cell, Facing facing, bool aegir = true) =>
        new() { Name = $"{cell.Col},{cell.Row}", Cell = cell, Facing = facing, IsAegir = aegir };

    private static string Text(IEnumerable<BoardCell> cells) => string.Join(" ", cells.Select(c => $"({c.Col},{c.Row})"));

    // 第 i 格吃到后面 n-1-i 人、被前面 i 人标记（外加 extraMarks 个终端）。
    private static void AssertChainProfile(DevourMarking m, IReadOnlyList<BoardCell> cells, string what, int extraMarks = 0)
    {
        for (int i = 0; i < cells.Count; i++)
        {
            int eats = m.EatsOf(cells[i]).Count, marked = m.EatenByOf(cells[i]).Count;
            Assert.True(eats == cells.Count - 1 - i && marked == i + extraMarks,
                $"{what} 第 {i} 格 ({cells[i].Col},{cells[i].Row})：吃 {eats}、被标记 {marked}，应为 {cells.Count - 1 - i}、{i + extraMarks}");
        }
    }

    [Fact]
    public void Board_HasTheTenSeasonMaps()
    {
        Assert.Equal(10, Board.Value.Maps.Count);
    }

    [Fact]
    public void UsableCells_DropOnlyThePalaceBombardmentZone()
    {
        foreach (var map in Board.Value.Maps)
        {
            var dropped = Deployable(map).Except(AegirShapes.UsableCells(map)).ToList();
            if (map.Id == "m10")
            {
                Assert.NotEmpty(dropped);
                Assert.All(dropped, c => Assert.True(Math.Max(Math.Abs(c.Col - 3), Math.Abs(c.Row - 3)) <= 1));
            }
            else
                Assert.Empty(dropped);
        }
    }

    [Fact]
    public void Loops_MatchThePrototypeTemplateEnumerationOnEveryMap()
    {
        foreach (var map in Board.Value.Maps)
        {
            var cells = Deployable(map);
            var expected = DevourPrototype.Loops(cells);
            foreach (int size in new[] { 4, 6, 8 })
            {
                var loops = AegirShapes.Loops(cells, size);
                var undirected = loops.Select(l => DevourPrototype.Key(l.Cells.Select(c => (c.Col, c.Row)))).ToHashSet();
                var want = expected.GetValueOrDefault(size) ?? [];
                Assert.True(want.SetEquals(undirected), $"{map.Id} {size} 格回路：原型 {want.Count} 个，这里 {undirected.Count} 个");
                Assert.Equal(2 * undirected.Count, loops.Count);
            }
            Assert.NotEmpty(AegirShapes.Loops(cells, 4));
        }
    }

    [Fact]
    public void Loops_HeadEatsTheRestAndEveryTerminalEatsTheWholeLoopUnmarked()
    {
        foreach (var map in Board.Value.Maps)
        {
            var cells = AegirShapes.UsableCells(map);
            foreach (int size in new[] { 4, 6, 8 })
                foreach (var loop in AegirShapes.Loops(cells, size))
                {
                    var units = loop.Cells.Select((c, i) => Unit(c, loop.FacingAt(i))).ToList();
                    string what = $"{map.Id} 回路 {Text(loop.Cells)}";
                    AssertChainProfile(DevourResolver.Mark(units), loop.Cells, what);

                    foreach (var spot in AegirShapes.TerminalSpots(loop, cells))
                    {
                        Assert.Equal(loop.Cells[spot.Attach], DevourResolver.Front(spot.Cell, spot.Facing));
                        var m = DevourResolver.Mark([.. units, Unit(spot.Cell, spot.Facing)]);
                        Assert.True(m.EatsOf(spot.Cell).Count == size && m.EatenByOf(spot.Cell).Count == 0,
                            $"{what} 终端 ({spot.Cell.Col},{spot.Cell.Row})");
                        AssertChainProfile(m, loop.Cells, what + " 加终端", extraMarks: 1);
                    }
                }
        }
    }

    [Fact]
    public void Chains_AreAllDistinctDirectedSelfAvoidingPaths()
    {
        foreach (var map in Board.Value.Maps)
        {
            var cells = AegirShapes.UsableCells(map);
            int edges = cells.Sum(c => AegirShapes.Facings.Count(f => cells.Contains(DevourResolver.Front(c, f)))) / 2;
            Assert.Equal(cells.Count, AegirShapes.Chains(cells, 1).Count);
            Assert.Equal(2 * edges, AegirShapes.Chains(cells, 2).Count);

            for (int length = 2; length <= 8; length++)
            {
                var chains = AegirShapes.Chains(cells, length);
                var keys = chains.Select(c => Text(c.Cells)).ToHashSet();
                Assert.Equal(chains.Count, keys.Count);
                foreach (var chain in chains)
                {
                    Assert.Equal(length, chain.Cells.Distinct().Count());
                    Assert.All(chain.Cells, c => Assert.Contains(c, cells));
                    for (int i = 0; i + 1 < length; i++)
                        Assert.Equal(1, Math.Abs(chain.Cells[i].Col - chain.Cells[i + 1].Col) + Math.Abs(chain.Cells[i].Row - chain.Cells[i + 1].Row));
                    Assert.Contains(Text(chain.Cells.Reverse()), keys);
                }
            }
        }
    }

    [Fact]
    public void Chains_HeadEatsTheWholeChainWhetherTheFrontFacesOutOrEndsInFood()
    {
        foreach (var map in Board.Value.Maps)
        {
            var cells = AegirShapes.UsableCells(map);
            for (int length = 2; length <= 8; length++)
            {
                var chains = AegirShapes.Chains(cells, length);
                Assert.NotEmpty(chains);
                for (int k = 0; k < chains.Count; k += Math.Max(1, chains.Count / 300))
                {
                    var chain = chains[k];
                    string what = $"{map.Id} 链 {Text(chain.Cells)}";
                    foreach (var front in chain.FrontFacings())
                    {
                        var units = chain.Cells.Select((c, i) => Unit(c, i < length - 1 ? chain.FacingAt(i) : front)).ToList();
                        AssertChainProfile(DevourResolver.Mark(units), chain.Cells, $"{what} 最前端朝 {front}");
                    }
                    var withFood = chain.Cells
                        .Select((c, i) => i < length - 1 ? Unit(c, chain.FacingAt(i)) : Unit(c, Facing.Right, aegir: false)).ToList();
                    AssertChainProfile(DevourResolver.Mark(withFood), chain.Cells, what + " 以食物结尾");
                }
            }
        }
    }

    [Fact]
    public void HeadSpots_AddExtraBigFishThatEachEatTheWholeChain()
    {
        int checkedChains = 0;
        foreach (var map in Board.Value.Maps)
        {
            var cells = AegirShapes.UsableCells(map);
            foreach (var chain in AegirShapes.Chains(cells, 4))
            {
                var spots = AegirShapes.HeadSpots(chain, cells);
                if (spots.Count < 2) continue;
                var heads = spots.Take(2).ToList();
                var front = chain.FrontFacings().Cast<Facing?>()
                    .FirstOrDefault(f => heads.All(h => h.Cell != DevourResolver.Front(chain.FrontEnd, f!.Value)));
                if (front is null) continue;

                var units = chain.Cells.Select((c, i) => Unit(c, i < 3 ? chain.FacingAt(i) : front.Value))
                    .Concat(heads.Select(h => Unit(h.Cell, h.Facing))).ToList();
                var m = DevourResolver.Mark(units);
                foreach (var h in heads)
                    Assert.True(m.EatsOf(h.Cell).Count == 4 && m.EatenByOf(h.Cell).Count == 0, $"{map.Id} 链 {Text(chain.Cells)}");
                AssertChainProfile(m, chain.Cells, $"{map.Id} 链 {Text(chain.Cells)} 加两个鱼头", extraMarks: 2);
                checkedChains++;
            }
        }
        Assert.True(checkedChains > 100, $"只检查到 {checkedChains} 条链");
    }
}
