using System.Text;
using ASPAssistant.Core.Placement;

namespace ASPAssistant.Core.Aegir;

/// <summary>
/// 鱼头计算器的搜索：在可用格子上列举吞噬结构，决定大鱼、食物与排列，按目标评分，取格子组合互不相同的前几名。
/// <list type="bullet">
/// <item>单大鱼与层数优先用一条链（回路加 1 个终端等于 5 格直链）；多大鱼用回路加 2–3 个终端，或在链头前接 2–3 个鱼头。</item>
/// <item>大鱼：指定终端优先（不检查射程），其余挑会攻击的人里每秒攻击次数最高的；层数优先时每个会攻击的人都试着当鱼头。
/// 吟游者（浊心斯卡蒂）不攻击，只在玩家指定终端时当大鱼。</item>
/// <item>人选：不同干员优先（盟约激活与 6 人复活都看不同干员），再按基础攻击（层数优先按等阶）。</item>
/// <item>没被选上的场上阿戈尔放回整备区；非阿戈尔不动，只有玩家指定的食物会被移到链的最前端（回路不放食物）。</item>
/// <item>坏地板（活性源石、沼泽）：大鱼不站；开战后还站着的人尽量不站，比大鱼攻击低一级、比路线覆盖高一级。</item>
/// <item>排列：除大鱼外不超过 6 人时穷举，更多时两两交换爬山；同样的格型、坏地板格位与浊心周边人数只算一次。</item>
/// </list>
/// </summary>
public static class FishHeadSolver
{
    /// <summary>除大鱼外的阿戈尔不超过这个人数时穷举排列。</summary>
    private const int ExhaustiveOthers = 6;
    private const int ClimbSeeds = 4;

    public static FishSolution Solve(FishRequest request, CancellationToken cancel = default) =>
        Solve(request, exhaustive: false, cancel: cancel);

    /// <param name="exhaustive">测试用：每个结构都穷举所有排列，并用 <see cref="DevourResolver.Resolve"/> 结算，不用快速结算、缓存与剪枝。</param>
    /// <param name="exhaustiveOthers">测试用：除大鱼外超过这个人数就改用爬山。</param>
    internal static FishSolution Solve(FishRequest request, bool exhaustive, int exhaustiveOthers = ExhaustiveOthers,
        CancellationToken cancel = default)
    {
        var notes = new List<string>();
        var map = request.Map;
        var usable = AegirShapes.UsableCells(map);
        var hazards = AegirShapes.Hazards(map).Keys.ToHashSet();
        var summons = request.Summons.ToHashSet();
        var weights = RouteWeights(request);
        var fixedAll = request.Board.Where(p => !p.IsAegir && p.Cell is not null).ToList();
        var pool = request.Board.Where(p => p.IsAegir)
            .Concat(request.IncludeBench ? request.Bench.Where(p => p.IsAegir) : []).ToList();
        var foods = request.AllowFood
            ? request.Board.Concat(request.Bench)
                .Where(p => !p.IsAegir && p.Movable && (request.FoodName is null || p.Name == request.FoodName)).ToList()
            : [];
        if (request.AllowFood && request.FoodName is { } wantedFood && foods.Count == 0)
            notes.Add($"指定的食物「{wantedFood}」不在场上或整备区，这次不放食物。");
        int fish = request.Objective == FishObjective.MultiFish ? Math.Clamp(request.FishCount, 2, 3) : 1;

        FishPiece? pinned = null;
        if (request.PinnedHead is { } wanted)
        {
            pinned = pool.FirstOrDefault(p => p.Name == wanted);
            if (pinned is null) notes.Add($"指定的终端「{wanted}」不在可用的阿戈尔里，改为自动挑大鱼。");
        }
        if (pool.Select(p => p.Name).Distinct().Count() < AegirTraits.ActivateCount)
        {
            notes.Add("可用的阿戈尔不足 3 名不同干员，盟约不会激活。");
            return new([], notes);
        }

        int maxAegir = Math.Clamp(request.MaxAegir, AegirTraits.ActivateCount, 8);
        bool layersFirst = request.Objective == FishObjective.Layers;
        var configs = new List<Config>();
        bool fewAttackers = false;
        // 玩家指定了食物就一定吃他（找不到那名才不放）；任选时也试不放食物。
        IEnumerable<FishPiece?> foodChoices = request.FoodName is not null && foods.Count > 0 ? foods : new FishPiece?[] { null }.Concat(foods);
        foreach (var food in foodChoices)
        {
            var fixedHere = fixedAll.Where(p => !ReferenceEquals(p, food)).ToList();
            var fixedCells = fixedHere.Select(p => p.Cell!.Value).ToHashSet();
            var free = usable.Where(c => !fixedCells.Contains(c) && !summons.Contains(c)).ToHashSet();
            int slots = request.DeployLimit - fixedHere.Count - (food is null ? 0 : 1);
            // 单大鱼与多大鱼也试少用几人（攻击较低，只在站不到路线时才会胜出）；层数优先只用最多人。
            for (int k = Math.Min(Math.Min(maxAegir, pool.Count), slots); k >= Math.Max(AegirTraits.ActivateCount, fish + 1); k--)
            {
                // 能当大鱼的人（指定终端与会攻击的人）凑不满时，人数再少也一样凑不满。
                if (Select(pool, k, request.Objective, pinned, fish) is not { } members) { fewAttackers = true; break; }
                if (members.Select(p => p.Name).Distinct().Count() < AegirTraits.ActivateCount) continue;
                var sets = FishSets(members, fish, layersFirst && pinned is null);
                if (sets.Count == 0) { fewAttackers = true; break; }
                FishPiece[] pieces = food is null ? [.. members] : [.. members, food];
                var eval = new ChainEvaluator(pieces, request.Context, fish);
                configs.Add(new Config(food, members, pieces, eval, fish, sets,
                    eval.FishAtk([.. Enumerable.Range(0, pieces.Length)]), fixedHere, fixedCells, free, hazards));
                if (layersFirst) break;
            }
        }

        // 上界高的组合先搜；凑满前几名后，上界赢不了的组合、大鱼与结构直接跳过（穷举模式当对照组，不剪）。
        var top = new TopPlans(request.Objective, request.TopCount);
        foreach (var cfg in configs.OrderByDescending(c => layersFirst ? c.FishSets.Max(s => c.Eval.LayerBound(s)) : c.FishAtk))
        {
            cancel.ThrowIfCancellationRequested();
            Search(request, cfg, pinned, weights, top, exhaustive, exhaustiveOthers, cancel);
        }

        var plans = top.Best().Select(c => Build(request, c, summons)).ToList();
        if (plans.Count == 0)
            notes.Add(configs.Count == 0 && fewAttackers
                ? $"能当大鱼的阿戈尔不足 {fish} 名（浊心斯卡蒂不攻击，只在指定终端时当大鱼）。"
                : "找不到放得下的吞噬结构。");
        else
        {
            if (plans[0].Score.RouteHits < fish)
                notes.Add(fish == 1 ? "鱼头站不到这回合的敌人路线上。" : $"有 {fish - plans[0].Score.RouteHits} 条大鱼站不到这回合的敌人路线上。");
            if (plans[0].Score.Hazard > 0)
                notes.Add($"避不开坏地板：第 1 名摆法有 {plans[0].Score.Hazard} 人开战后还站在活性源石或沼泽上。");
        }
        return new(plans, notes);
    }

    /// <param name="FishSets">大鱼的人选与站位：第 i 个大鱼格放 <c>Pieces[set[i]]</c>。</param>
    /// <param name="FishAtk">大鱼攻击总和，整组固定，与站位排列无关。</param>
    /// <param name="Hazards">坏地板（活性源石、沼泽）的格子。</param>
    private sealed record Config(FishPiece? Food, IReadOnlyList<FishPiece> Members, FishPiece[] Pieces, ChainEvaluator Eval,
        int Fish, IReadOnlyList<int[]> FishSets, double FishAtk, IReadOnlyList<FishPiece> Fixed,
        IReadOnlySet<BoardCell> FixedCells, IReadOnlySet<BoardCell> Free, IReadOnlySet<BoardCell> Hazards);

    /// <summary>
    /// 一个结构的格子：前 Fish 格是大鱼，之后是链或回路（有食物时最后一格是食物）。另记每格朝向、哪些格位近战能站、
    /// 哪些格位是坏地板、最前端前方要空着的格子，以及浊心斯卡蒂要的周边人数。
    /// </summary>
    private sealed record Shape(BoardCell[] Cells, Facing[] Facings, bool Loop, int MeleeMask, int HazardMask, BoardCell? KeepEmpty,
        int[] Count, int[] Near, ulong CountKey, ulong NearKey, ulong CellKey);

    private sealed record Candidate(Config Config, Shape Shape, int[] Order, FishScore Score);

    /// <summary>
    /// 大鱼在前：指定终端，再从会攻击的人里按每秒攻击次数补满（凑不满时返回 null）；其余不同干员优先，再按基础攻击（层数优先按等阶）。
    /// </summary>
    private static List<FishPiece>? Select(List<FishPiece> pool, int k, FishObjective objective, FishPiece? pinned, int fish)
    {
        bool layers = objective == FishObjective.Layers;
        var fishes = new List<FishPiece>();
        if (pinned is not null) fishes.Add(pinned);
        if (!layers)
        {
            fishes.AddRange(pool.Where(p => p.Attacks && !ReferenceEquals(p, pinned))
                .OrderByDescending(p => p.AttacksPerSecond).ThenByDescending(p => p.BaseAtk).ThenBy(p => p.Name, StringComparer.Ordinal)
                .Take(fish - fishes.Count));
            if (fishes.Count < fish) return null;
        }
        var chosen = fishes.ToHashSet(ReferenceEqualityComparer.Instance);
        var rest = pool.Where(p => !chosen.Contains(p))
            .OrderByDescending(p => layers ? p.Tier : p.BaseAtk).ThenByDescending(p => p.BaseAtk)
            .ThenBy(p => p.Name, StringComparer.Ordinal).ToList();
        var names = fishes.Select(p => p.Name).ToHashSet();
        var distinct = rest.Where(p => names.Add(p.Name)).ToList();
        var taken = distinct.ToHashSet(ReferenceEqualityComparer.Instance);
        return [.. fishes, .. distinct.Concat(rest.Where(p => !taken.Contains(p))).Take(k - fishes.Count)];
    }

    /// <summary>大鱼的人选与站位：层数优先每个会攻击的人轮流当鱼头；否则是前 fish 人（多大鱼时试遍他们在各终端位的排列）。</summary>
    private static IReadOnlyList<int[]> FishSets(IReadOnlyList<FishPiece> members, int fish, bool everyone) => everyone
        ? [.. Enumerable.Range(0, members.Count).Where(h => members[h].Attacks).Select(h => new[] { h })]
        : [.. Permutations([.. Enumerable.Range(0, fish)])];

    private static void Search(FishRequest request, Config cfg, FishPiece? pinned, Dictionary<BoardCell, double> weights,
        TopPlans top, bool exhaustive, int exhaustiveOthers, CancellationToken cancel)
    {
        var eval = cfg.Eval;
        bool layersFirst = request.Objective == FishObjective.Layers;
        if (!exhaustive && top.Floor() is { } floor && (layersFirst
                ? floor.Layers > cfg.FishSets.Max(s => eval.LayerBound(s))
                : FishScore.Compare(request.Objective, floor, new(cfg.Fish, cfg.FishAtk, 0, double.MaxValue, int.MaxValue)) > 0))
            return;

        var shapes = Shapes(request.Map, cfg, eval.HasSkadi2).ToList();
        var memo = new Dictionary<(int, int, int, ulong, ulong), (int Layers, int Hazard, int[]? Order)>();
        foreach (var set in cfg.FishSets.OrderByDescending(s => eval.LayerBound(s)))
        {
            // 层数优先：这个鱼头的层数上界赢不了第几名就跳过。
            if (!exhaustive && layersFirst && top.Floor() is { } f && f.Layers > eval.LayerBound(set)) continue;
            int setKey = set.Aggregate(0, (key, p) => key * 16 + p + 1);
            cancel.ThrowIfCancellationRequested();
            foreach (var shape in shapes)
            {
                int hits = 0;
                double route = 0;
                bool fits = true;
                for (int i = 0; i < cfg.Fish && fits; i++)
                {
                    var piece = cfg.Pieces[set[i]];
                    if (piece.Melee && (shape.MeleeMask >> i & 1) == 0 || (shape.HazardMask >> i & 1) != 0) fits = false; // 大鱼不站坏地板
                    else if (ReferenceEquals(piece, pinned)) hits++;   // 指定终端不检查射程
                    else
                    {
                        var (ok, score) = RouteScore(piece, shape.Cells[i], shape.Facings[i], weights);
                        hits += ok ? 1 : 0;
                        route += score;
                    }
                }
                if (!fits) continue;
                if (!exhaustive && !layersFirst && top.Floor() is { } fl
                    && FishScore.Compare(request.Objective, new(hits, cfg.FishAtk, 0, route, int.MaxValue), fl) < 0) continue;

                int layers, hazard;
                int[]? order;
                double atk = cfg.FishAtk;
                if (exhaustive)
                    (layers, hazard, order, atk) = Exhaust(request, cfg, set, shape, layersFirst);
                else
                {
                    var key = (setKey, shape.MeleeMask, shape.HazardMask, shape.CountKey, shape.NearKey);
                    if (!memo.TryGetValue(key, out var found))
                        memo[key] = found = Arrange(cfg, set, shape, exhaustiveOthers, layersFirst);
                    (layers, hazard, order) = found;
                }
                if (order is null) continue;
                var score2 = new FishScore(hits, atk, hazard, route, layers);
                var chosen = order;
                top.Offer(score2, shape.CellKey, () => new Candidate(cfg, shape, chosen, score2));
            }
        }
    }

    /// <summary>列举这组人能摆的结构：单大鱼与层数优先是一条链；多大鱼是链头前接鱼头，或（没有食物时）回路加终端。</summary>
    private static IEnumerable<Shape> Shapes(GarrisonMap map, Config cfg, bool skadi2)
    {
        int fish = cfg.Fish, core = cfg.Members.Count - fish + (cfg.Food is null ? 0 : 1);
        if (fish == 1)
        {
            foreach (var chain in AegirShapes.Chains(cfg.Free, core + 1))
                if (ChainShape(map, cfg, chain.Cells.Skip(1).ToArray(), [chain.Cells[0]], [chain.FacingAt(0)], skadi2) is { } s)
                    yield return s;
            yield break;
        }

        foreach (var chain in AegirShapes.Chains(cfg.Free, core))
        {
            var spots = AegirShapes.HeadSpots(chain, cfg.Free);
            foreach (var pick in Combinations(spots.Count, fish))
                if (ChainShape(map, cfg, [.. chain.Cells], [.. pick.Select(i => spots[i].Cell)],
                        [.. pick.Select(i => spots[i].Facing)], skadi2) is { } s)
                    yield return s;
        }

        if (cfg.Food is not null || core is not (4 or 6 or 8)) yield break;
        foreach (var loop in AegirShapes.Loops(cfg.Free, core))
        {
            var spots = AegirShapes.TerminalSpots(loop, cfg.Free);
            foreach (var pick in Combinations(spots.Count, fish))
            {
                if (pick.Select(i => spots[i].Cell).Distinct().Count() < fish) continue;
                BoardCell[] cells = [.. pick.Select(i => spots[i].Cell), .. loop.Cells];
                Facing[] facings = [.. pick.Select(i => spots[i].Facing), .. Enumerable.Range(0, loop.Size).Select(loop.FacingAt)];
                yield return MakeShape(map, cfg, cells, facings, loop: true, keepEmpty: null, skadi2);
            }
        }
    }

    /// <summary>链结构：大鱼格 + 链（核心格）。没有食物时最前端要朝外且前方不能有人；有食物时最后一格放食物。</summary>
    private static Shape? ChainShape(GarrisonMap map, Config cfg, BoardCell[] chain, BoardCell[] fishCells, Facing[] fishFacings,
        bool skadi2)
    {
        BoardCell[] cells = [.. fishCells, .. chain];
        var facings = new Facing[cells.Length];
        fishFacings.CopyTo(facings, 0);
        for (int i = 0; i + 1 < chain.Length; i++) facings[fishCells.Length + i] = AegirShapes.Toward(chain[i], chain[i + 1]);
        BoardCell? keepEmpty = null;
        if (cfg.Food is not null)
        {
            if (!GarrisonMap.CanDeploy(map.At(chain[^1]), cfg.Food.Melee)) return null;
            facings[^1] = chain.Length > 1 ? AegirShapes.Toward(chain[^2], chain[^1]) : fishFacings[0];
        }
        else
        {
            // 最前端：前方不能是结构里或不动干员的格子；优先朝向不可部署的格子或场外，免得之后有人放进去被吃掉。
            var options = AegirShapes.Facings.Where(f => !cells.Contains(DevourResolver.Front(chain[^1], f))
                && !cfg.FixedCells.Contains(DevourResolver.Front(chain[^1], f))).ToList();
            if (options.Count == 0) return null;
            var front = options.Cast<Facing?>().FirstOrDefault(f => !Deployable(map, DevourResolver.Front(chain[^1], f!.Value))) ?? options[0];
            facings[^1] = front;
            if (Deployable(map, DevourResolver.Front(chain[^1], front))) keepEmpty = DevourResolver.Front(chain[^1], front);
        }
        return MakeShape(map, cfg, cells, facings, loop: false, keepEmpty, skadi2);
    }

    private static Shape MakeShape(GarrisonMap map, Config cfg, BoardCell[] cells, Facing[] facings, bool loop, BoardCell? keepEmpty,
        bool skadi2)
    {
        int meleeMask = 0, hazardMask = 0;
        for (int i = 0; i < cells.Length; i++)
        {
            if (GarrisonMap.CanDeploy(map.At(cells[i]), melee: true)) meleeMask |= 1 << i;
            if (cfg.Hazards.Contains(cells[i])) hazardMask |= 1 << i;
        }
        var count = new int[cells.Length];
        var near = new int[cells.Length];
        if (skadi2) Surroundings(cells, cfg.FixedCells, count, near);
        return new(cells, facings, loop, meleeMask, hazardMask, keepEmpty, count, near, Pack(count, 4), Pack(near, 8), CellMask(map, cells));
    }

    private static bool Deployable(GarrisonMap map, BoardCell cell) =>
        map.At(cell) is BoardCellType.Ground or BoardCellType.Special or BoardCellType.High;

    /// <summary>每格曼哈顿距离 2 以内的在场人数（结构里与不动的干员，含自己）与结构格位掩码，供浊心斯卡蒂用。</summary>
    private static void Surroundings(IReadOnlyList<BoardCell> cells, IReadOnlySet<BoardCell> fixedCells, int[] count, int[] near)
    {
        for (int i = 0; i < cells.Count; i++)
        {
            int mask = 0;
            for (int j = 0; j < cells.Count; j++)
                if (DevourResolver.InSkadi2Range(cells[i], cells[j])) mask |= 1 << j;
            near[i] = mask;
            count[i] = System.Numerics.BitOperations.PopCount((uint)mask) + fixedCells.Count(f => DevourResolver.InSkadi2Range(cells[i], f));
        }
    }

    /// <summary>
    /// 排列的取舍：层数优先时先比层数、再比站在坏地板上的人数；其余目标先比坏地板（大鱼攻击与路线已由人选和格型定下），
    /// 再比层数。合成一个整数比大小（层数不超过 4096，人数不超过 16）。
    /// </summary>
    private static int ArrangeValue(int layers, int hazard, bool layersFirst) =>
        layersFirst ? layers * 16 - hazard : layers - hazard * 4096;

    /// <summary>
    /// 大鱼按 <paramref name="set"/> 站好、食物在最后一格，替其余阿戈尔找最好的排列（见 <see cref="ArrangeValue"/>）；
    /// 近战不能站高台。其余不超过 <paramref name="exhaustiveOthers"/> 人时穷举，否则从几个起点两两交换爬山。
    /// </summary>
    private static (int Layers, int Hazard, int[]? Order) Arrange(Config cfg, int[] set, Shape shape, int exhaustiveOthers,
        bool layersFirst)
    {
        var (eval, pieces, meleeMask, count, near) = (cfg.Eval, cfg.Pieces, shape.MeleeMask, shape.Count, shape.Near);
        int k = cfg.Members.Count, fish = cfg.Fish, length = pieces.Length, hazardMask = shape.HazardMask;
        var others = Enumerable.Range(0, k).Where(i => !set.Contains(i)).ToArray();
        bool Fits(int piece, int pos) => !pieces[piece].Melee || (meleeMask >> pos & 1) != 0;
        var order = new int[length];
        set.CopyTo(order, 0);
        if (length > k) order[length - 1] = k;
        int best = int.MinValue, bestLayers = 0, bestHazard = 0;
        int[]? bestOrder = null;
        // 一次结算：返回合成值，并记下层数与站在坏地板上的人数。
        int Evaluate(out int layers, out int hazard)
        {
            layers = eval.Layers(order, count, near, out int standing);
            hazard = System.Numerics.BitOperations.PopCount((uint)(standing & hazardMask));
            return ArrangeValue(layers, hazard, layersFirst);
        }

        if (others.Length <= exhaustiveOthers)
        {
            var used = new bool[length];
            void Place(int pos)
            {
                if (pos == k)
                {
                    int v = Evaluate(out int layers, out int hazard);
                    if (v > best) (best, bestLayers, bestHazard, bestOrder) = (v, layers, hazard, (int[])order.Clone());
                    return;
                }
                foreach (int m in others)
                {
                    if (used[m] || !Fits(m, pos)) continue;
                    used[m] = true;
                    order[pos] = m;
                    Place(pos + 1);
                    used[m] = false;
                }
            }
            Place(fish);
            return (bestLayers, bestHazard, bestOrder);
        }

        var rng = new Random(20261130);
        for (int seed = 0; seed < ClimbSeeds; seed++)
        {
            var start = seed == 0 ? others : [.. others.OrderBy(_ => rng.Next())];
            if (!Feasible(start, order, fish, pieces, meleeMask)) continue;
            int current = Evaluate(out int curLayers, out int curHazard);
            for (bool improved = true; improved;)
            {
                improved = false;
                for (int i = fish; i < k; i++)
                    for (int j = i + 1; j < k; j++)
                    {
                        if (!Fits(order[j], i) || !Fits(order[i], j)) continue;
                        (order[i], order[j]) = (order[j], order[i]);
                        int v = Evaluate(out int layers, out int hazard);
                        if (v > current) { (current, curLayers, curHazard) = (v, layers, hazard); improved = true; }
                        else (order[i], order[j]) = (order[j], order[i]);
                    }
            }
            if (current > best) (best, bestLayers, bestHazard, bestOrder) = (current, curLayers, curHazard, (int[])order.Clone());
        }
        return (bestLayers, bestHazard, bestOrder);
    }

    /// <summary>把 <paramref name="others"/> 从第 <paramref name="from"/> 格填起：高台（只能站远程）先挑远程，其余照原顺序填。</summary>
    private static bool Feasible(int[] others, int[] order, int from, FishPiece[] pieces, int meleeMask)
    {
        var left = others.ToList();
        int end = from + others.Length;
        for (int pos = from; pos < end; pos++)
        {
            if ((meleeMask >> pos & 1) != 0) continue;
            int pick = left.FindIndex(m => !pieces[m].Melee);
            if (pick < 0) return false;
            order[pos] = left[pick];
            left.RemoveAt(pick);
        }
        for (int pos = from; pos < end; pos++)
        {
            if ((meleeMask >> pos & 1) == 0) continue;
            order[pos] = left[0];
            left.RemoveAt(0);
        }
        return true;
    }

    /// <summary>测试用的穷举：所有排列都用通用结算器算，按 <see cref="ArrangeValue"/> 取最好的一个。</summary>
    private static (int Layers, int Hazard, int[]? Order, double FishAtk) Exhaust(FishRequest request, Config cfg, int[] set,
        Shape shape, bool layersFirst)
    {
        var pieces = cfg.Pieces;
        int k = cfg.Members.Count, fish = cfg.Fish, length = pieces.Length;
        var others = Enumerable.Range(0, k).Where(i => !set.Contains(i)).ToArray();
        var order = new int[length];
        set.CopyTo(order, 0);
        if (length > k) order[length - 1] = k;
        var used = new bool[length];
        int bestValue = int.MinValue;
        (int Layers, int Hazard, int[]? Order, double FishAtk) best = (0, 0, null, 0);
        void Place(int pos)
        {
            if (pos == k)
            {
                var result = DevourResolver.Resolve(Units(cfg, shape, order), request.Context);
                int layers = result.Layers.Total;
                int hazard = Enumerable.Range(0, length).Count(i => (shape.HazardMask >> i & 1) != 0
                    && result.Of(shape.Cells[i]).Fate != DevourFate.KnockedOut);
                int v = ArrangeValue(layers, hazard, layersFirst);
                if (v > bestValue)
                {
                    bestValue = v;
                    best = (layers, hazard, (int[])order.Clone(), Enumerable.Range(0, fish).Sum(i => result.Of(shape.Cells[i]).Atk));
                }
                return;
            }
            foreach (int m in others)
            {
                if (used[m] || pieces[m].Melee && (shape.MeleeMask >> pos & 1) == 0) continue;
                used[m] = true;
                order[pos] = m;
                Place(pos + 1);
                used[m] = false;
            }
        }
        Place(fish);
        return best;
    }

    private static List<DevourUnit> Units(Config cfg, Shape shape, int[] order)
    {
        var units = new List<DevourUnit>(shape.Cells.Length + cfg.Fixed.Count);
        for (int i = 0; i < shape.Cells.Length; i++)
            units.Add(cfg.Pieces[order[i]].At(shape.Cells[i], shape.Facings[i]));
        units.AddRange(cfg.Fixed.Select(p => p.At(p.Cell!.Value, Facing.Right)));
        return units;
    }

    private static FishPlan Build(FishRequest request, Candidate c, IReadOnlySet<BoardCell> summons)
    {
        var (cfg, shape) = (c.Config, c.Shape);
        int last = shape.Cells.Length - 1;
        var placements = shape.Cells.Select((cell, i) => new FishPlacement(cfg.Pieces[c.Order[i]], cell, shape.Facings[i],
            i < cfg.Fish ? FishRole.Fish
            : i < last || shape.Loop ? FishRole.Link
            : cfg.Food is null ? FishRole.Front : FishRole.Food)).ToList();
        return new FishPlan
        {
            Placements = placements,
            ToBench = [.. request.Board.Where(p => p.IsAegir && !cfg.Members.Contains(p, ReferenceEqualityComparer.Instance))],
            Food = cfg.Food,
            KeepEmpty = shape.KeepEmpty,
            Result = DevourResolver.Resolve(Units(cfg, shape, c.Order), request.Context),
            Score = c.Score,
            Board = Draw(request.Map, placements, cfg.FixedCells, summons),
        };
    }

    private static string Draw(GarrisonMap map, IReadOnlyList<FishPlacement> placements, IReadOnlySet<BoardCell> fixedCells,
        IReadOnlySet<BoardCell> summons)
    {
        var at = placements.Select((p, i) => (p, i)).ToDictionary(x => x.p.Cell);
        var text = new StringBuilder();
        for (int r = 0; r < map.RowCount; r++)
        {
            for (int col = 0; col < map.ColumnCount; col++)
            {
                var cell = new BoardCell(col + map.FirstColumn, r);
                text.Append(at.TryGetValue(cell, out var x)
                    ? x.p.Role == FishRole.Food ? "F " : $"{x.i}{x.p.Facing switch { Facing.Right => '>', Facing.Down => 'v', Facing.Left => '<', _ => '^' }}"
                    : fixedCells.Contains(cell) ? "# "
                    : summons.Contains(cell) ? "S "
                    : Deployable(map, cell) ? ". " : "  ");
            }
            text.Append('\n');
        }
        return text.ToString().TrimEnd('\n');
    }

    private static Dictionary<BoardCell, double> RouteWeights(FishRequest request)
    {
        var weights = new Dictionary<BoardCell, double>();
        var routes = request.Routes ?? [.. request.Map.Routes.Select(r => new FishRoute(r))];
        foreach (var route in routes)
            foreach (var cell in route.Cells.Distinct())
                weights[cell] = weights.GetValueOrDefault(cell) + route.Weight;
        return weights;
    }

    /// <summary>
    /// 大鱼的路线评分：攻击范围盖到的路线格权重和；近战另加脚下路线格的权重（站在路上才挡得住）。
    /// 近战要站在路线上、远程要盖到路线，才算站得到。
    /// </summary>
    private static (bool Ok, double Score) RouteScore(FishPiece piece, BoardCell cell, Facing facing, Dictionary<BoardCell, double> weights)
    {
        double cover = 0;
        foreach (var (dc, dr) in piece.Range?.Offsets(facing) ?? [(0, 0)])
            cover += weights.GetValueOrDefault(new BoardCell(cell.Col + dc, cell.Row + dr));
        double underfoot = weights.GetValueOrDefault(cell);
        return piece.Melee ? (underfoot > 0, cover + underfoot) : (cover > 0, cover);
    }

    private static ulong CellMask(GarrisonMap map, IReadOnlyList<BoardCell> cells)
    {
        ulong mask = 0;
        foreach (var c in cells) mask |= 1UL << (c.Row * map.ColumnCount + c.Col - map.FirstColumn);
        return mask;
    }

    private static ulong Pack(int[] values, int bits)
    {
        ulong packed = 0;
        foreach (int v in values) packed = packed << bits | (uint)v;
        return packed;
    }

    private static IEnumerable<int[]> Combinations(int n, int r)
    {
        if (r > n) yield break;
        var pick = Enumerable.Range(0, r).ToArray();
        while (true)
        {
            yield return (int[])pick.Clone();
            int i = r - 1;
            while (i >= 0 && pick[i] == n - r + i) i--;
            if (i < 0) yield break;
            pick[i]++;
            for (int j = i + 1; j < r; j++) pick[j] = pick[j - 1] + 1;
        }
    }

    private static IEnumerable<int[]> Permutations(int[] items)
    {
        if (items.Length <= 1)
        {
            yield return items;
            yield break;
        }
        for (int i = 0; i < items.Length; i++)
            foreach (var rest in Permutations([.. items.Where((_, j) => j != i)]))
                yield return [items[i], .. rest];
    }

    /// <summary>
    /// 每组格子只留最好的一个摆法，另外维护目前的前几名（格子组合互不相同）。某组格子的分数只会变高，
    /// 所以只在它变高时检查要不要挤进前几名，就能一直保持正确。
    /// </summary>
    private sealed class TopPlans(FishObjective objective, int size)
    {
        private readonly Dictionary<ulong, Candidate> _best = [];
        private readonly List<ulong> _top = [];
        private int Compare(FishScore a, FishScore b) => FishScore.Compare(objective, a, b);

        public void Offer(FishScore score, ulong cells, Func<Candidate> make)
        {
            if (_best.TryGetValue(cells, out var old) && Compare(score, old.Score) <= 0) return;
            if (!_top.Contains(cells))
            {
                if (_top.Count >= size && Compare(score, _best[_top[^1]].Score) <= 0)
                {
                    _best[cells] = make();
                    return;
                }
                if (_top.Count >= size) _top.RemoveAt(_top.Count - 1);
                _top.Add(cells);
            }
            _best[cells] = make();
            _top.Sort((a, b) => Compare(_best[b].Score, _best[a].Score));
        }

        /// <summary>凑满前几名时最后一名的分数；还没凑满时为 null。</summary>
        public FishScore? Floor() => size > 0 && _top.Count >= size ? _best[_top[^1]].Score : null;

        public IEnumerable<Candidate> Best() => _top.Select(c => _best[c]);
    }
}
