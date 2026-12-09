using System.Text.Json;
using ASPAssistant.Core.Aegir;
using ASPAssistant.Core.Placement;

namespace StrongholdAssistant.Tests;

public class FishHeadSolverTests
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "data");

    private static readonly Lazy<GarrisonBoardData> Board = new(() =>
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Data, "garrison_maps.json")));
        return GarrisonBoardStore.Parse(doc.RootElement);
    });

    private static GarrisonMap Map(string id) => Board.Value.Find(id)!;

    private static readonly AttackRange MeleeRange = new("melee", [(0, 0), (1, 0)]);
    private static readonly AttackRange RangedRange = new("ranged", [(0, 0), (1, 0), (2, 0), (1, -1), (1, 1)]);

    private static FishPiece Piece(string name, bool aegir, bool melee, double aps, double atk, BoardCell? cell = null,
        int tier = 3, double hp = 3000, int block = 2, bool elite = false) => new()
    {
        Name = name, IsAegir = aegir, Melee = melee, AttacksPerSecond = aps, BaseAtk = atk, Cell = cell, Tier = tier,
        BaseHp = hp, Block = block, Elite = elite, Range = melee ? MeleeRange : RangedRange,
    };

    // m01：沙漠（中央木箱），全是地面格；两条路线在 (1,0)–(1,3) 与 (2,0)–(5,0) 汇合。
    private static FishRequest Desert(FishObjective objective = FishObjective.SingleFish, int deployLimit = 8,
        bool includeBench = true, string? pinned = null, int fishCount = 2, bool allowFood = true) => new()
    {
        Map = Map("m01"),
        Board =
        [
            Piece("乌尔比安", true, true, 0.8, 900, new(0, 0), tier: 5),
            Piece(AegirTraits.Skadi, true, true, 0.6, 1000, new(3, 1), tier: 3),
            Piece("水月", true, true, 1.2, 700, new(5, 3), tier: 4),
            Piece(AegirTraits.Ghost, true, true, 0.9, 650, new(0, 2), tier: 1),
            Piece("能天使", false, false, 2.0, 600, new(4, 2), tier: 6),
        ],
        Bench =
        [
            Piece("歌蕾蒂娅", true, true, 0.7, 850, tier: 5),
            Piece(AegirTraits.Skadi2, true, false, 0.77, 380, tier: 6),
            Piece("推进之王", false, true, 0.8, 1100, tier: 6),
        ],
        Objective = objective, DeployLimit = deployLimit, IncludeBench = includeBench, PinnedHead = pinned,
        FishCount = fishCount, AllowFood = allowFood,
    };

    /// <summary>
    /// 每个摆法都要合法：格子、格型、上限、人选，以及用通用结算核对结构——每条大鱼吃到整串且不被标记，
    /// 串上第 i 格被标记 i + 大鱼数 次，不动的干员不被吃；评分也要对得上结算结果。
    /// </summary>
    private static void AssertValid(FishRequest request, FishPlan plan)
    {
        var map = request.Map;
        var usable = AegirShapes.UsableCells(map);
        var cells = plan.Placements.Select(p => p.Cell).ToList();
        var staying = request.Board.Where(p => !p.IsAegir && !ReferenceEquals(p, plan.Food)).ToList();
        string board = "\n" + plan.Board;

        Assert.True(cells.Distinct().Count() == cells.Count, "格子重复" + board);
        Assert.All(cells, c => Assert.True(usable.Contains(c) && !request.Summons.Contains(c), $"({c.Col},{c.Row}) 不能放" + board));
        Assert.All(plan.Placements, p => Assert.True(GarrisonMap.CanDeploy(map.At(p.Cell), p.Piece.Melee), $"{p.Piece.Name} 站错格型" + board));
        Assert.True(staying.All(p => !cells.Contains(p.Cell!.Value)), "占了不动干员的格子" + board);

        int fish = request.Objective == FishObjective.MultiFish ? Math.Clamp(request.FishCount, 2, 3) : 1;
        Assert.True(plan.Placements.Take(fish).All(p => p.Role == FishRole.Fish)
            && plan.Placements.Skip(fish).All(p => p.Role != FishRole.Fish), "大鱼要排在前面" + board);
        var chain = plan.Placements.Skip(fish).ToList();
        foreach (var f in plan.Placements.Take(fish))
        {
            var r = plan.Result.Of(f.Cell);
            Assert.True(r.Eats.Count == chain.Count && r.EatenBy.Count == 0, $"大鱼 {f.Piece.Name} 吃 {r.Eats.Count}、被标记 {r.EatenBy.Count}" + board);
        }
        for (int i = 0; i < chain.Count; i++)
            Assert.True(plan.Result.Of(chain[i].Cell).EatenBy.Count == i + fish, $"第 {i} 格被标记次数不对" + board);
        Assert.All(staying, s => Assert.Empty(plan.Result.Of(s.Cell!.Value).EatenBy));
        if (plan.Food is not null)
            Assert.True(chain[^1].Role == FishRole.Food && ReferenceEquals(chain[^1].Piece, plan.Food), "食物要在最前端" + board);

        // 坏地板：大鱼不站；评分里的人数是开战后还站着（没倒、替身、复活）且站在坏地板上的人。
        var hazards = AegirShapes.Hazards(map);
        Assert.All(plan.Placements.Take(fish), f => Assert.False(hazards.ContainsKey(f.Cell), $"大鱼 {f.Piece.Name} 站在坏地板上" + board));
        Assert.Equal(plan.Placements.Count(p => hazards.ContainsKey(p.Cell) && plan.Result.Of(p.Cell).Fate != DevourFate.KnockedOut),
            plan.Score.Hazard);

        int aegir = plan.Placements.Count(p => p.Piece.IsAegir);
        Assert.True(aegir <= request.MaxAegir, $"用了 {aegir} 名阿戈尔");
        Assert.True(staying.Count + cells.Count <= request.DeployLimit, $"场上 {staying.Count + cells.Count} 人，上限 {request.DeployLimit}");
        if (!request.IncludeBench)
            Assert.All(plan.Placements.Where(p => p.Piece.IsAegir), p => Assert.NotNull(p.Piece.Cell));
        Assert.Equal(plan.Result.Layers.Total, plan.Score.Layers);
        Assert.Equal(plan.Placements.Take(fish).Sum(f => plan.Result.Of(f.Cell).Atk), plan.Score.FishAtk, 6);
    }

    private static bool IsLoop(FishPlan plan, int fish) =>
        plan.Placements.Count - fish >= 4 && plan.Food is null
        && DevourResolver.Front(plan.Placements[^1].Cell, plan.Placements[^1].Facing) == plan.Placements[fish].Cell;

    // ── 快速结算与通用结算对照 ──

    [Fact]
    public void ChainEvaluator_MatchesTheResolverOnRandomStructures()
    {
        string[] names = [AegirTraits.Ghost, AegirTraits.Ghost2, AegirTraits.Skadi, AegirTraits.Skadi2, AegirTraits.Aglina,
            AegirTraits.Skadi2, "甲", "乙", "丙", "丁", "戊"];
        int checkedShapes = 0, loops = 0, multiHead = 0;
        for (int seed = 0; seed < 4000; seed++)
        {
            var rng = new Random(seed);
            var map = Board.Value.Maps[rng.Next(Board.Value.Maps.Count)];
            var usable = AegirShapes.UsableCells(map);
            int fish = rng.Next(1, 4);
            bool loop = fish > 1 && rng.Next(2) == 0;
            bool food = !loop && rng.Next(3) == 0;
            List<BoardCell> fishCells, core;
            List<Facing> facings;
            if (loop)
            {
                var all = AegirShapes.Loops(usable, 4 + 2 * rng.Next(3));
                if (all.Count == 0) continue;
                var shape = all[rng.Next(all.Count)];
                var spots = AegirShapes.TerminalSpots(shape, usable).GroupBy(s => s.Cell).Select(g => g.First())
                    .OrderBy(_ => rng.Next()).Take(fish).ToList();
                if (spots.Count < fish) continue;
                (fishCells, core) = ([.. spots.Select(s => s.Cell)], [.. shape.Cells]);
                facings = [.. spots.Select(s => s.Facing), .. Enumerable.Range(0, shape.Size).Select(shape.FacingAt)];
                loops++;
            }
            else
            {
                int coreLength = fish == 1 ? rng.Next(2, 8) : rng.Next(1, 6);
                var chains = AegirShapes.Chains(usable, coreLength + (fish == 1 ? 1 : 0));
                var chain = chains[rng.Next(chains.Count)];
                if (fish == 1)
                {
                    fishCells = [chain.Head];
                    core = [.. chain.Cells.Skip(1)];
                    facings = [.. Enumerable.Range(0, chain.Length - 1).Select(chain.FacingAt)];
                }
                else
                {
                    var spots = AegirShapes.HeadSpots(chain, usable).OrderBy(_ => rng.Next()).Take(fish).ToList();
                    if (spots.Count < fish) continue;
                    fishCells = [.. spots.Select(s => s.Cell)];
                    core = [.. chain.Cells];
                    facings = [.. spots.Select(s => s.Facing), .. Enumerable.Range(0, chain.Length - 1).Select(chain.FacingAt)];
                    multiHead++;
                }
            }
            var cells = fishCells.Concat(core).ToList();
            var fixedCells = usable.Except(cells).OrderBy(_ => rng.Next()).Take(rng.Next(0, 5)).ToList();
            if (!loop)
            {
                var fronts = AegirShapes.Facings.Where(f => !cells.Contains(DevourResolver.Front(core[^1], f))
                    && !fixedCells.Contains(DevourResolver.Front(core[^1], f))).ToList();
                if (!food && fronts.Count == 0) continue;
                facings.Add(food ? Facing.Up : fronts[0]);
            }

            var pieces = cells.Select((_, i) => new FishPiece
            {
                Name = names[rng.Next(names.Length)], IsAegir = !(food && i == cells.Count - 1), Elite = rng.Next(2) == 0,
                Tier = rng.Next(1, 7), BaseAtk = rng.Next(200, 1500), Block = rng.Next(1, 4),
                BaseHp = rng.Next(1500, 12000), HpBonus = rng.Next(0, 4) * 0.1, Def = rng.Next(0, 5) * 150,
            }).ToList();
            var units = cells.Select((c, i) => pieces[i].At(c, facings[i]))
                .Concat(fixedCells.Select((c, i) => new DevourUnit { Name = $"不动{i}", Cell = c, BaseHp = 3000 })).ToList();
            var context = new DevourContext { CovenantLayers = rng.Next(0, 80), NobleSacrifice = rng.Next(2) == 0 };
            var expected = DevourResolver.Resolve(units, context);

            var occupied = cells.Concat(fixedCells).ToList();
            int[] count = [.. cells.Select(c => occupied.Count(o => DevourResolver.InSkadi2Range(c, o)))];
            int[] near = [.. cells.Select(c => Enumerable.Range(0, cells.Count).Where(j => DevourResolver.InSkadi2Range(c, cells[j])).Sum(j => 1 << j))];
            int[] order = [.. Enumerable.Range(0, cells.Count)];
            var eval = new ChainEvaluator(pieces, context, fish);

            int layers = eval.Layers(order, count, near, out int standing);
            Assert.True(expected.Layers.Total == layers,
                $"seed {seed}（大鱼 {fish}{(loop ? "，回路" : "")}）：通用 {expected.Layers.Total}，快速 {layers}");
            Assert.Equal(fishCells.Sum(c => expected.Of(c).Atk), eval.FishAtk(order), 6);
            int stillThere = Enumerable.Range(0, cells.Count).Where(i => expected.Of(cells[i]).Fate != DevourFate.KnockedOut).Sum(i => 1 << i);
            Assert.True(stillThere == standing, $"seed {seed}：开战后还站着的格位，通用 {stillThere:b}，快速 {standing:b}");
            checkedShapes++;
        }
        Assert.True(checkedShapes > 2500 && loops > 300 && multiHead > 300, $"对照 {checkedShapes} 个（回路 {loops}、多鱼头链 {multiHead}）");
    }

    // ── 单大鱼 ──

    [Fact]
    public void SingleFish_HeadHasTheMostAttacksPerSecondAndEatsEveryoneIncludingTheBestFood()
    {
        var request = Desert();
        var solution = FishHeadSolver.Solve(request);

        Assert.NotEmpty(solution.Plans);
        var plan = solution.Plans[0];
        foreach (var p in solution.Plans) AssertValid(request, p);
        Assert.Equal("水月", plan.Placements[0].Piece.Name);
        Assert.Equal("推进之王", plan.Food?.Name);
        Assert.Equal(7, plan.Placements.Count);
        Assert.True(plan.Score.RouteOk);
        Assert.Equal(900 + 1000 + 700 + 650 + 850 + 380 + 1100, plan.Score.FishAtk, 6);
        Assert.Empty(plan.ToBench);
        Assert.Equal(3, solution.Plans.Count);
        Assert.Equal(3, solution.Plans.Select(p => string.Join(" ", p.Placements.Select(x => x.Cell).OrderBy(c => c.Col).ThenBy(c => c.Row))).Distinct().Count());
    }

    [Fact]
    public void SingleFish_PinnedTerminalBecomesTheHead()
    {
        var plan = FishHeadSolver.Solve(Desert(pinned: AegirTraits.Skadi)).Plans[0];

        Assert.Equal(AegirTraits.Skadi, plan.Placements[0].Piece.Name);
    }

    [Fact]
    public void SingleFish_UnknownPinnedTerminalFallsBackWithANote()
    {
        var solution = FishHeadSolver.Solve(Desert(pinned: "不存在"));

        Assert.Contains(solution.Notes, n => n.Contains("不存在"));
        Assert.Equal("水月", solution.Plans[0].Placements[0].Piece.Name);
    }

    [Fact]
    public void SingleFish_PinnedTerminalIsNotRangeChecked()
    {
        // 路线放在场外，谁都盖不到：没指定时站不到路线并提示；指定的终端不检查射程。
        var offBoard = new[] { new FishRoute([new BoardCell(9, 4)]) };
        var auto = FishHeadSolver.Solve(Desert() with { Routes = offBoard });
        var pinned = FishHeadSolver.Solve(Desert(pinned: AegirTraits.Skadi) with { Routes = offBoard });

        Assert.False(auto.Plans[0].Score.RouteOk);
        Assert.Contains(auto.Notes, n => n.Contains("站不到"));
        Assert.True(pinned.Plans[0].Score.RouteOk);
        Assert.DoesNotContain(pinned.Notes, n => n.Contains("站不到"));
    }

    [Fact]
    public void SingleFish_DeployLimitDecidesHowManyGoOnTheChain()
    {
        // 上限 5：用场上的能天使当食物，链上 4 名阿戈尔加食物刚好 5 人，幽灵鲨回整备区。
        var request = Desert(deployLimit: 5);
        var plan = FishHeadSolver.Solve(request).Plans[0];

        AssertValid(request, plan);
        Assert.Equal("能天使", plan.Food?.Name);
        Assert.Equal(4, plan.Placements.Count(p => p.Piece.IsAegir));
        Assert.Equal([AegirTraits.Ghost], plan.ToBench.Select(p => p.Name));
    }

    [Fact]
    public void Food_OnlyThePlayersPickIsEatenOrNoneAtAll()
    {
        // 推进之王攻击最高，任选时会被吃；玩家指定能天使就只吃能天使；不允许食物就谁都不吃；指定的人不在就提示并不吃。
        var named = Desert() with { FoodName = "能天使" };
        var none = Desert(allowFood: false);
        var missing = Desert() with { FoodName = "不在场上" };

        var a = FishHeadSolver.Solve(named);
        var b = FishHeadSolver.Solve(none);
        var c = FishHeadSolver.Solve(missing);

        Assert.All(a.Plans, p => Assert.Equal("能天使", p.Food?.Name));
        foreach (var p in a.Plans) AssertValid(named, p);
        Assert.All(b.Plans, p => Assert.Null(p.Food));
        foreach (var p in b.Plans) AssertValid(none, p);
        Assert.All(c.Plans, p => Assert.Null(p.Food));
        Assert.Contains(c.Notes, n => n.Contains("不在场上"));
    }

    // m04 沙漠（红地板）：(3,1)、(3,2) 是活性源石。
    private static FishRequest RedFloor(FishObjective objective = FishObjective.SingleFish) => new()
    {
        Map = Map("m04"),
        Bench =
        [
            Piece("甲", true, true, 1.5, 900, tier: 5), Piece(AegirTraits.Skadi, true, true, 0.6, 1000, tier: 3),
            Piece(AegirTraits.Ghost, true, true, 0.9, 650, tier: 1), Piece("乙", true, true, 0.7, 850, tier: 5),
            Piece("丙", true, true, 0.5, 700, tier: 4), Piece("丁", true, false, 0.4, 600, tier: 2),
        ],
        // 敌人几乎都走活性源石那两格，另有一只走 (1,1)：近战鱼头想站源石，但不能站。
        Routes = [new FishRoute([new(3, 1), new(3, 2)], 10), new FishRoute([new(1, 1)], 1)],
        Objective = objective, IncludeBench = true, AllowFood = false,
    };

    [Theory]
    [InlineData(FishObjective.SingleFish)]
    [InlineData(FishObjective.MultiFish)]
    [InlineData(FishObjective.Layers)]
    public void Hazards_FishNeverStandOnActiveOriginiumAndTheRestAvoidItWhenTheyCan(FishObjective objective)
    {
        var request = RedFloor(objective);
        var solution = FishHeadSolver.Solve(request);

        Assert.NotEmpty(solution.Plans);
        foreach (var p in solution.Plans) AssertValid(request, p);
        // 6 名不同阿戈尔会复活 3 人，开战后站着的人不少；这张图还是摆得开，不用站源石。
        Assert.Equal(0, solution.Plans[0].Score.Hazard);
        Assert.DoesNotContain(solution.Notes, n => n.Contains("坏地板"));
        if (objective == FishObjective.SingleFish)
        {
            Assert.True(solution.Plans[0].Score.RouteOk, "\n" + solution.Plans[0].Board);
            Assert.Equal(new BoardCell(1, 1), solution.Plans[0].Placements[0].Cell);
        }
    }

    [Theory]
    [InlineData(FishObjective.SingleFish)]
    [InlineData(FishObjective.MultiFish)]
    [InlineData(FishObjective.Layers)]
    public void Hazards_FastSearchMatchesTheExhaustiveSearch(FishObjective objective)
    {
        // 小块地图（含两格源石）：生命高的人挨一下撑得住，站哪格就有差别；快速搜索要和穷举一样好。
        var map = Map("m04");
        BoardCell[] free = [new(1, 1), new(2, 1), new(3, 1), new(4, 1), new(1, 2), new(2, 2), new(3, 2), new(4, 2)];
        var request = new FishRequest
        {
            Map = map,
            Bench =
            [
                Piece("甲", true, true, 1.5, 900, hp: 4000), Piece("乙", true, true, 0.9, 850, hp: 4000),
                Piece("丙", true, false, 0.5, 700, hp: 4000), Piece("丁", true, true, 0.4, 600, hp: 2000),
            ],
            Summons = [.. AegirShapes.UsableCells(map).Except(free)],
            Routes = [new FishRoute([new(3, 1), new(3, 2)], 5), new FishRoute([new(1, 1), new(4, 2)])],
            Objective = objective, IncludeBench = true, AllowFood = false,
        };
        var fast = FishHeadSolver.Solve(request);
        var brute = FishHeadSolver.Solve(request, exhaustive: true);

        Assert.Equal(brute.Plans.Count, fast.Plans.Count);
        for (int i = 0; i < fast.Plans.Count; i++)
        {
            AssertValid(request, fast.Plans[i]);
            Assert.True(FishScore.Compare(objective, fast.Plans[i].Score, brute.Plans[i].Score) == 0,
                $"第 {i + 1} 名：快速 {fast.Plans[i].Score}，穷举 {brute.Plans[i].Score}");
        }
    }

    [Fact]
    public void Hazards_WhenTheyCannotBeAvoidedThePlanSaysSo()
    {
        // 只留 (2,1)(3,1)(4,1) 一排与 (3,2)：三人一直线，大鱼站 (2,1) 或 (4,1)，开战后撑住的人只能站源石。
        var map = Map("m04");
        BoardCell[] free = [new(2, 1), new(3, 1), new(4, 1), new(3, 2)];
        var request = new FishRequest
        {
            Map = map,
            Bench =
            [
                Piece("甲", true, true, 1.5, 900), Piece("乙", true, true, 0.7, 850, hp: 9000), Piece("丙", true, true, 0.5, 700, hp: 9000),
            ],
            Summons = [.. AegirShapes.UsableCells(map).Except(free)],
            Routes = [new FishRoute([new(2, 1), new(4, 1)])],
            Objective = FishObjective.SingleFish, IncludeBench = true, AllowFood = false,
        };
        var solution = FishHeadSolver.Solve(request);

        var plan = solution.Plans[0];
        AssertValid(request, plan);
        Assert.True(plan.Score.Hazard > 0, "\n" + plan.Board);
        Assert.Contains(solution.Notes, n => n.Contains("坏地板"));
    }

    [Fact]
    public void SingleFish_BenchAegirStayOffWithoutIncludeBench()
    {
        var request = Desert(includeBench: false);
        var plan = FishHeadSolver.Solve(request).Plans[0];

        AssertValid(request, plan);
        Assert.Equal(4, plan.Placements.Count(p => p.Piece.IsAegir));
    }

    // ── 不攻击的人（吟游者，2026-12-07 决定不自动当大鱼） ──

    /// <summary>Desert 的浊心斯卡蒂改成每秒攻击次数最高、但不攻击。</summary>
    private static FishRequest WithBard(FishRequest request) => request with
    {
        Bench = [.. request.Bench.Select(p => p.Name == AegirTraits.Skadi2 ? p with { AttacksPerSecond = 5, Attacks = false } : p)],
    };

    [Theory]
    [InlineData(FishObjective.SingleFish)]
    [InlineData(FishObjective.MultiFish)]
    [InlineData(FishObjective.Layers)]
    public void NonAttackers_AreNeverPickedAsTheFishButStayOnTheChain(FishObjective objective)
    {
        var request = WithBard(Desert(objective));
        var solution = FishHeadSolver.Solve(request);

        Assert.NotEmpty(solution.Plans);
        foreach (var plan in solution.Plans)
        {
            AssertValid(request, plan);
            Assert.DoesNotContain(plan.Placements, p => p.Role == FishRole.Fish && p.Piece.Name == AegirTraits.Skadi2);
        }
        Assert.Contains(solution.Plans[0].Placements, p => p.Piece.Name == AegirTraits.Skadi2);
        if (objective == FishObjective.SingleFish) Assert.Equal("水月", solution.Plans[0].Placements[0].Piece.Name);
    }

    [Theory]
    [InlineData(FishObjective.SingleFish)]
    [InlineData(FishObjective.Layers)]
    public void NonAttackers_StillBecomeTheFishWhenThePlayerPinsThem(FishObjective objective)
    {
        var request = WithBard(Desert(objective, pinned: AegirTraits.Skadi2));
        var plan = FishHeadSolver.Solve(request).Plans[0];

        AssertValid(request, plan);
        Assert.Equal(AegirTraits.Skadi2, plan.Placements[0].Piece.Name);
    }

    [Fact]
    public void NonAttackers_WhenTooFewCanBeTheFishThePlanSaysSo()
    {
        // 3 条大鱼要 3 名能当大鱼的人：只有水月与幽灵鲨会攻击，另两格是不攻击的浊心斯卡蒂。
        var request = new FishRequest
        {
            Map = Map("m01"),
            Board =
            [
                Piece("水月", true, true, 1.2, 700, new(5, 3)),
                Piece(AegirTraits.Ghost, true, true, 0.9, 650, new(0, 2)),
                Piece(AegirTraits.Skadi2, true, false, 5, 380, new(3, 1)) with { Attacks = false },
                Piece(AegirTraits.Skadi2, true, false, 5, 380, new(4, 2)) with { Attacks = false },
            ],
            Objective = FishObjective.MultiFish, FishCount = 3, AllowFood = false,
        };
        var solution = FishHeadSolver.Solve(request);

        Assert.Empty(solution.Plans);
        Assert.Contains(solution.Notes, n => n.Contains("能当大鱼的阿戈尔不足 3 名"));
    }

    // ── 层数优先 ──

    [Fact]
    public void Layers_BeatsOrTiesTheSingleFishPlanOnLayers()
    {
        var single = FishHeadSolver.Solve(Desert()).Plans[0];
        var request = Desert(FishObjective.Layers);
        var layers = FishHeadSolver.Solve(request).Plans[0];

        AssertValid(request, layers);
        Assert.True(layers.Score.Layers >= single.Score.Layers, $"层数优先 {layers.Score.Layers}，单大鱼 {single.Score.Layers}");
    }

    // ── 多大鱼 ──

    [Fact]
    public void MultiFish_TwoFastestAreTheFishAndEachEatsTheWholeChain()
    {
        // 水月（1.2 次/秒）与幽灵鲨（0.9）当大鱼，各吃 4 名阿戈尔加推进之王：2 × (900 + 1000 + 850 + 380 + 1100) + 700 + 650。
        var request = Desert(FishObjective.MultiFish);
        var solution = FishHeadSolver.Solve(request);

        foreach (var p in solution.Plans) AssertValid(request, p);
        var plan = solution.Plans[0];
        Assert.Equal(new[] { "水月", AegirTraits.Ghost }.Order(StringComparer.Ordinal),
            plan.Placements.Take(2).Select(p => p.Piece.Name).Order(StringComparer.Ordinal));
        Assert.Equal("推进之王", plan.Food?.Name);
        Assert.Equal(2, plan.Score.RouteHits);
        Assert.Equal(2 * (900 + 1000 + 850 + 380 + 1100) + 700 + 650, plan.Score.FishAtk, 6);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void MultiFish_WithoutFoodLoopsCompeteAndEveryPlanIsValid(int fishCount)
    {
        var request = Desert(FishObjective.MultiFish, fishCount: fishCount, allowFood: false);
        var solution = FishHeadSolver.Solve(request);

        Assert.NotEmpty(solution.Plans);
        foreach (var p in solution.Plans) AssertValid(request, p);
        Assert.Equal(fishCount, solution.Plans[0].Placements.Count(p => p.Role == FishRole.Fish));
    }

    [Fact]
    public void MultiFish_LoopWinsWhenTheFishMustStandApart()
    {
        // m01 只留 2×2 方块 (4,1)(5,1)(4,2)(5,2) 与三格 (3,1)(4,0)(5,3)，三条「路线」各占一格。
        // 三格不全挨着同一格，链头前接鱼头最多两条站得到；回路加 3 个终端能三条都站上去。
        var map = Map("m01");
        BoardCell[] free = [new(4, 1), new(5, 1), new(4, 2), new(5, 2), new(3, 1), new(4, 0), new(5, 3)];
        string[] names = ["甲", "乙", "丙", "丁", "戊", "己", "庚"];
        var request = new FishRequest
        {
            Map = map,
            Bench = [.. names.Select((n, i) => Piece(n, true, true, 1.5 - 0.1 * i, 600 + 50 * i))],
            Summons = [.. AegirShapes.UsableCells(map).Except(free)],
            Routes = [new FishRoute([new(3, 1)]), new FishRoute([new(4, 0)]), new FishRoute([new(5, 3)])],
            Objective = FishObjective.MultiFish, FishCount = 3, IncludeBench = true,
        };
        var solution = FishHeadSolver.Solve(request);
        var brute = FishHeadSolver.Solve(request, exhaustive: true);

        var plan = solution.Plans[0];
        AssertValid(request, plan);
        Assert.True(IsLoop(plan, 3), "\n" + plan.Board);
        Assert.Equal(3, plan.Score.RouteHits);
        Assert.Equal(new[] { "甲", "乙", "丙" }.Order(StringComparer.Ordinal),
            plan.Placements.Take(3).Select(p => p.Piece.Name).Order(StringComparer.Ordinal));
        Assert.Equal(0, FishScore.Compare(request.Objective, plan.Score, brute.Plans[0].Score));
    }

    // ── 与暴力解对照 ──

    private static FishRequest RandomBoard(int seed)
    {
        var rng = new Random(seed);
        var map = Board.Value.Maps[rng.Next(Board.Value.Maps.Count)];
        var usable = AegirShapes.UsableCells(map).OrderBy(c => c.Col).ThenBy(c => c.Row).OrderBy(_ => rng.Next()).ToList();
        string[] names = [AegirTraits.Ghost, AegirTraits.Ghost2, AegirTraits.Skadi, AegirTraits.Skadi2, AegirTraits.Aglina, "甲", "乙", "丙", "丁"];
        var objective = (FishObjective)rng.Next(3);
        int aegir = rng.Next(3, objective == FishObjective.MultiFish ? 7 : 6), foods = rng.Next(0, 3), free = rng.Next(7, 10);
        var cells = new Queue<BoardCell>(usable);
        FishPiece Make(string name, bool isAegir, bool onBoard) => Piece(name, isAegir, melee: rng.Next(10) < 7,
            aps: rng.Next(3, 15) / 10.0, atk: rng.Next(300, 1300), cell: onBoard ? cells.Dequeue() : null, tier: rng.Next(1, 7),
            hp: rng.Next(1500, 9000), block: rng.Next(1, 4), elite: rng.Next(2) == 0);
        var pieces = names.OrderBy(_ => rng.Next()).Take(aegir).Select(n => Make(n, true, rng.Next(2) == 0))
            .Concat(Enumerable.Range(0, foods).Select(i => Make($"食物{i}", false, rng.Next(2) == 0))).ToList();
        var board = pieces.Where(p => p.Cell is not null).ToList();
        var summons = cells.Skip(free).ToList();   // 用召唤物挡住多余的格子，让暴力解跑得完
        return new FishRequest
        {
            Map = map, Board = board, Bench = [.. pieces.Where(p => p.Cell is null)], Summons = summons,
            Objective = objective, FishCount = rng.Next(2, 4), IncludeBench = true,
            DeployLimit = 30, PinnedHead = rng.Next(5) == 0 ? pieces[0].Name : null,
            Context = new() { CovenantLayers = rng.Next(0, 60), NobleSacrifice = rng.Next(2) == 0 },
        };
    }

    [Fact]
    public void Solve_MatchesTheExhaustiveResolverSearchOnRandomSmallBoards()
    {
        var solved = new Dictionary<FishObjective, int>();
        for (int seed = 0; seed < 90; seed++)
        {
            var request = RandomBoard(seed);
            var fast = FishHeadSolver.Solve(request);
            var brute = FishHeadSolver.Solve(request, exhaustive: true);

            Assert.Equal(brute.Plans.Count, fast.Plans.Count);
            for (int i = 0; i < fast.Plans.Count; i++)
                Assert.True(FishScore.Compare(request.Objective, fast.Plans[i].Score, brute.Plans[i].Score) == 0,
                    $"seed {seed}（{request.Objective}）第 {i + 1} 名：快速 {fast.Plans[i].Score}，暴力 {brute.Plans[i].Score}");
            foreach (var plan in fast.Plans) AssertValid(request, plan);
            if (fast.Plans.Count > 0) solved[request.Objective] = solved.GetValueOrDefault(request.Objective) + 1;
        }
        Assert.True(solved.Values.All(n => n >= 12) && solved.Count == 3, string.Join("、", solved.Select(p => $"{p.Key} {p.Value}")));
    }

    [Fact]
    public void Solve_HillClimbingFindsTheSameBestAsFullPermutationsOnRandomSmallBoards()
    {
        int same = 0, total = 0;
        for (int seed = 100; seed < 160; seed++)
        {
            var request = RandomBoard(seed);
            var climb = FishHeadSolver.Solve(request, exhaustive: false, exhaustiveOthers: 0);
            var full = FishHeadSolver.Solve(request);
            if (full.Plans.Count == 0) continue;
            total++;
            foreach (var plan in climb.Plans) AssertValid(request, plan);
            if (FishScore.Compare(request.Objective, climb.Plans[0].Score, full.Plans[0].Score) == 0) same++;
        }
        Assert.True(total >= 40 && same == total, $"爬山在 {total} 个局面里有 {same} 个找到最佳");
    }
}
