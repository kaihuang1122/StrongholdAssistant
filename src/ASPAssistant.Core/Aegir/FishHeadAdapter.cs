using System.Text.Json;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Placement;
using Operator = ASPAssistant.Core.Placement.Operator;

namespace ASPAssistant.Core.Aegir;

/// <summary>鱼头计算器的设置（宿主存档，界面卡片上切换）。</summary>
public sealed record FishHeadOptions
{
    /// <summary>single 单大鱼、multi 多大鱼、layers 层数优先。</summary>
    public string Goal { get; init; } = "single";
    /// <summary>多大鱼的终端数（2 或 3）。</summary>
    public int FishCount { get; init; } = 2;
    /// <summary>本次最多用几名阿戈尔（3–8）。</summary>
    public int MaxAegir { get; init; } = 8;
    /// <summary>整备区的阿戈尔也列入候选（只换阿戈尔，上场人数不变）。</summary>
    public bool IncludeBench { get; init; } = true;
    /// <summary>指定终端：干员名；"auto" 为本回合有空中敌人时用安哲拉；"" 为不指定。</summary>
    public string Pinned { get; init; } = "auto";
    /// <summary>食物：玩家指定的非阿戈尔干员名，放到链的最前端被吃掉；"" 为不放食物（2026-12-01 起默认）。</summary>
    public string Food { get; init; } = "";

    public static bool ValidGoal(string goal) => goal is "single" or "multi" or "layers";
}

/// <summary>计算一次的输入：场上快照沿用站位推荐的 <see cref="PlacementField"/>，再加本局资讯与设置。</summary>
public sealed record FishHeadInput(PlacementField Field, int? Round, string? Mode, bool Solo, string? BossId,
    PlacementLayers[]? CovenantBar, string? StrategyId, FishHeadOptions Options)
{
    /// <summary>当回合有没有空中敌人（宿主按本回合敌人名单与怪组判断）：null 为还不确定。</summary>
    public bool? Flying { get; init; }
}

// ── 给界面的结果（对应 src/ui/src/lib/api/types.ts 的 FishHeadResult）──

/// <param name="Hazards">这张图的坏地板（活性源石 infection、沼泽 mire），给小棋盘标出来。</param>
public sealed record FishHeadResult(string BasedOn, string ComputedAt, string Goal, int FishCount, FishHeadPlan[] Plans,
    string[] Notes, string[] Assumptions, FishHeadHazard[] Hazards)
{
    /// <summary>这次用的地图 id；认不出地图时为 null。</summary>
    public string? MapId { get; init; }
    /// <summary>地图是玩家在卡片上选的（棋盘认不出地图时用，只在这一局有效），由宿主填。</summary>
    public bool MapPicked { get; init; }
    /// <summary>这张地图的格子字符（同 BoardView.cells），卡片画小棋盘用；认不出地图时为 null。</summary>
    public string[]? Cells { get; init; }
}

public sealed record FishHeadHazard(FieldCell Cell, string Kind);

/// <param name="Moves">要挪的人：上链的阿戈尔与食物（role 为 fish / link / front / food），以及放回整备区的阿戈尔（bench）。</param>
/// <param name="Units">链上每人结算后的数值，顺序同吞噬顺序（大鱼在前）。</param>
/// <param name="KeepEmpty">最前端正前方必须空着的格子。</param>
public sealed record FishHeadPlan(FishHeadMove[] Moves, FishHeadUnit[] Units, FishHeadLayers Layers, FishHeadScore Score,
    FieldCell? KeepEmpty, string Board);

public sealed record FishHeadMove(string Operator, FieldCell From, FieldCell To, string? Facing, string Role);

/// <param name="Fate">alive 没倒 / substitute 换成替身 / knockedOut 倒下 / revived 倒下后复活。</param>
public sealed record FishHeadUnit(string Operator, FieldCell Cell, string Role, double Atk, double AtkGain, int Block,
    int Marked, double Hp, double Damage, string Fate, int Kills);

public sealed record FishHeadLayers(int Devour, int Deploy, int Kills, int Sacrifice, int Revive, int Total);

/// <param name="Hazard">开战后还站在坏地板（活性源石、沼泽）上的人数。</param>
public sealed record FishHeadScore(int RouteHits, double FishAtk, int Hazard, double Route, int Layers);

/// <summary>
/// 把宿主的场上快照、本局资讯与设置换成 <see cref="FishRequest"/>，求解后再换成界面要的移动清单。
/// 资料加载照 <see cref="PlacementAdapter"/>；不碰站位推荐的计算与结果。
/// </summary>
public sealed class FishHeadAdapter
{
    /// <summary>崇高牺牲（克莱门莎的策略）。</summary>
    public const string NobleSacrificeId = "band_clementia";

    private readonly Dictionary<string, Operator> _operators;
    private readonly CombatEffectStore _effects;
    private readonly GarrisonBoardData _board;
    private readonly EnemyRouteStore _routes;
    private readonly string? _aegirId;

    private FishHeadAdapter(Dictionary<string, Operator> operators, CombatEffectStore effects, GarrisonBoardData board,
        EnemyRouteStore routes, string? aegirId, bool rulesChanged)
        => (_operators, _effects, _board, _routes, _aegirId, RulesChanged) = (operators, effects, board, routes, aegirId, rulesChanged);

    /// <summary>covenant_effects.json 里阿戈尔的规则和计算器对不上（新赛季改规则）：计算器停用，只提示。</summary>
    public bool RulesChanged { get; }

    /// <summary>有这张地图的资料（玩家手动选地图时检查）。</summary>
    public bool KnowsMap(string id) => _board.Find(id) is not null;

    public static async Task<FishHeadAdapter> LoadAsync(string directory)
    {
        var operators = (await new JsonDataStore(directory).LoadOperatorsAsync()).ToDictionary(o => o.Name);
        var ids = JsonSerializer.Deserialize<Dictionary<string, string>>(
            await File.ReadAllTextAsync(Path.Combine(directory, "covenant_ids.json")))!;
        using var effects = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "covenant_effects.json")));
        var texts = effects.RootElement.GetProperty("covenants").TryGetProperty(AegirTraits.Covenant, out var list)
            ? string.Join("\n", list.EnumerateArray().Select(e => e.GetProperty("condition").GetString() + e.GetProperty("text").GetString()))
            : "";
        bool rulesChanged = !(texts.Contains($"{AegirTraits.MarkDamage}点") && texts.Contains($"+({AegirTraits.HpBasePercent}+1×层数)%")
            && texts.Contains($"在场{AegirTraits.ReviveDistinct}名不同") && texts.Contains($"前{AegirTraits.ReviveSlots}名"));
        return new(operators, await CombatEffectStore.LoadAsync(directory), (await GarrisonBoardStore.LoadAsync(directory))!,
            EnemyRouteStore.Load(directory), ids.GetValueOrDefault(AegirTraits.Covenant), rulesChanged);
    }

    public FishHeadResult Compute(FishHeadInput input, CancellationToken cancel = default)
    {
        var field = input.Field;
        var options = input.Options;
        string goal = FishHeadOptions.ValidGoal(options.Goal) ? options.Goal : "single";
        int fishCount = Math.Clamp(options.FishCount, 2, 3);
        var assumptions = new List<string> { "按局外 0 练度算：不算模组、潜能、信赖；吞噬那一下扣一次防御（含装备）" };
        var notes = new List<string>();
        FishHeadHazard[] hazards = [];
        GarrisonMap? used = null;
        FishHeadResult Done(FishHeadPlan[] plans) => new(field.UpdatedAt, DateTimeOffset.UtcNow.ToString("O"), goal, fishCount,
            plans, [.. notes], [.. assumptions], hazards) { MapId = used?.Id, Cells = used?.CellRows };

        if (RulesChanged)
        {
            notes.Add("阿戈尔的盟约规则和计算器对不上（可能换赛季改了规则），先停用鱼头计算器。");
            return Done([]);
        }
        if (field.MapId is null || _board.Find(field.MapId) is not { } map)
        {
            // 2026-12-08 实测：游戏更新后棋盘识别可能对不上，人认得出、地图认不出；让玩家在卡片上选。
            notes.Add("认不出这是哪张地图（棋盘识别没对上），在「地图」选这一局的地图再算。");
            return Done([]);
        }
        used = map;
        hazards = [.. AegirShapes.Hazards(map).OrderBy(h => h.Key.Row).ThenBy(h => h.Key.Col)
            .Select(h => new FishHeadHazard(new("board", h.Key.Col, h.Key.Row), h.Value == TerrainKind.Infection ? "infection" : "mire"))];

        var origin = new Dictionary<FishPiece, FieldCell>(ReferenceEqualityComparer.Instance);
        var board = new List<FishPiece>();
        var bench = new List<FishPiece>();
        int unknown = 0, pending = 0, missingElite = 0;
        var noData = new List<string>();
        foreach (var unit in field.Units.OrderBy(u => u.Zone, StringComparer.Ordinal).ThenBy(u => u.Row).ThenBy(u => u.Col))
        {
            bool onBoard = unit.Zone == "board";
            if (unit.Status == "unknown" || unit.Operator is not { } name
                || !_operators.TryGetValue(name, out var op) || op.Profile?.StatsFor(unit.Elite ?? false) is not { } stats)
            {
                if (unit.Status == "unknown" || unit.Operator is null) unknown++;
                else noData.Add(unit.Operator);
                // 认不出的人仍占着格子，也算浊心斯卡蒂周围的人；不能当食物。
                if (onBoard) board.Add(new FishPiece { Name = unit.Operator ?? "?", Cell = new(unit.Col, unit.Row), Movable = false });
                continue;
            }
            pending += unit.Status == "pending" ? 1 : 0;
            missingElite += unit.Elite is null ? 1 : 0;
            bool elite = unit.Elite ?? false;
            var (hpBonus, defBonus) = EquipmentBonus(unit.Equipment);
            var piece = new FishPiece
            {
                Name = name, IsAegir = op.CoreCovenants.Contains(AegirTraits.Covenant), Tier = op.Tier, Elite = elite,
                BaseAtk = stats.Atk, Block = stats.Block, BaseHp = stats.Hp, HpBonus = hpBonus, Def = stats.Def * (1 + defBonus),
                Melee = op.Profile.IsMelee, AttacksPerSecond = stats.AttackSpeed / 100 / Math.Max(0.1, stats.Interval),
                Attacks = op.Profile.SubProfession != AegirTraits.NonAttackingBranch, Range = op.Profile.RangeFor(elite), Cell = onBoard ? new BoardCell(unit.Col, unit.Row) : null,
            };
            origin[piece] = unit.Cell;
            (onBoard ? board : bench).Add(piece);
        }
        if (pending > 0) assumptions.Add($"有 {pending} 格待确认，按第一候选算");
        if (missingElite > 0) assumptions.Add("精锐没读到的按普通算");
        if (unknown > 0) assumptions.Add($"有 {unknown} 格认不出是谁，当成不动的人");
        if (noData.Count > 0) assumptions.Add($"{string.Join("、", noData.Distinct())} 没有计算资料，当成不动的人");

        int layers = 0;
        var bar = input.CovenantBar?.FirstOrDefault(c => c.Id == _aegirId);
        if (bar?.Layers is { } read) layers = read;
        else assumptions.Add("阿戈尔层数没读到，按 0 算");

        var routeMode = input.Mode ?? (input.Solo ? "mode_single_20" : null);
        var round = input.Round is > 0 ? _routes.Find(map.Id, input.Round.Value, routeMode, input.BossId) : null;
        if (round is null) assumptions.Add("本回合路线没查到，按地图基础路线算");

        var pool = board.Concat(options.IncludeBench ? bench : []).Where(p => p.IsAegir).ToList();
        // 自动终端看「当回合」的敌人（宿主按本回合名单与怪组判断），不看整局可能出的怪。
        bool aglina = pool.Any(p => p.Name == AegirTraits.Aglina);
        string? pinned = options.Pinned switch
        {
            "" => null,
            "auto" => input.Flying == true && aglina ? AegirTraits.Aglina : null,
            var wanted => wanted,
        };
        if (options.Pinned == "auto" && pinned is not null) notes.Add("本回合有空中敌人，安哲拉当指定终端。");
        else if (options.Pinned == "auto" && aglina && input.Flying is null)
            notes.Add("还不确定本回合有没有空中敌人（本回合敌人名单没读到），先不指定安哲拉；需要的话在「终端」手动选。");

        int onBoardNow = field.Units.Count(u => u.Zone == "board");
        assumptions.Add($"上场人数不变（{onBoardNow} 人）");
        var request = new FishRequest
        {
            Map = map, Board = board, Bench = bench,
            Summons = [.. (field.Summons ?? []).Where(s => s.Zone == "board").Select(s => new BoardCell(s.Col, s.Row))],
            Routes = round is null ? null : GroundRoutes(round),
            Objective = goal switch { "multi" => FishObjective.MultiFish, "layers" => FishObjective.Layers, _ => FishObjective.SingleFish },
            FishCount = fishCount, MaxAegir = options.MaxAegir, IncludeBench = options.IncludeBench, PinnedHead = pinned,
            // 食物只用玩家指定的那名；不指定就不吃任何非阿戈尔（放着的人多半有用，例如奶）。
            AllowFood = options.Food != "", FoodName = options.Food == "" ? null : options.Food,
            DeployLimit = Math.Min(8, onBoardNow),
            Context = new() { CovenantLayers = layers, NobleSacrifice = input.StrategyId == NobleSacrificeId },
        };
        var solution = FishHeadSolver.Solve(request, cancel);
        notes.AddRange(solution.Notes);
        return Done([.. solution.Plans.Select(plan => Plan(plan, field, origin))]);
    }

    /// <summary>装备的生命与防御加成（小数，多件相加）；只算有模拟数据的装备。</summary>
    private (double Hp, double Def) EquipmentBonus(FieldEquipment[]? equipment)
    {
        double hp = 0, def = 0;
        foreach (var item in equipment ?? [])
        {
            if (!_effects.Equipment.TryGetValue(item.Name, out var versions)) continue;
            var effect = item.Elite == true && versions.Elite.Status == "simulated" ? versions.Elite : versions.Normal;
            if (effect.Status != "simulated") continue;
            hp += effect.Hp;
            def += effect.Def;
        }
        return (hp, def);
    }

    /// <summary>本回合的地面路线：折线经过的格子，权重是这条路线的敌人数（首领算 4 个）。空中敌人不走地面，不算。</summary>
    internal static IReadOnlyList<FishRoute> GroundRoutes(RoundRoutes round) => [.. round.Routes.Where(r => !r.Flying).Select(r =>
    {
        var cells = new List<BoardCell>();
        foreach (var segment in r.Segments)
            for (int i = 0; i < segment.Count; i++)
            {
                var (a, b) = (segment[i], segment[Math.Min(i + 1, segment.Count - 1)]);
                int steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(b.Col - a.Col), Math.Abs(b.Row - a.Row)) * 4));
                for (int s = 0; s <= steps; s++)
                {
                    var cell = new BoardCell((int)Math.Floor(a.Col + (b.Col - a.Col) * s / steps), (int)Math.Floor(a.Row + (b.Row - a.Row) * s / steps));
                    if (cells.Count == 0 || cells[^1] != cell) cells.Add(cell);
                }
            }
        return new FishRoute(cells, r.Count * (r.Boss ? 4 : 1));
    })];

    private static FishHeadPlan Plan(FishPlan plan, PlacementField field, Dictionary<FishPiece, FieldCell> origin)
    {
        var placed = plan.Placements.Select(p => p.Piece).ToHashSet(ReferenceEqualityComparer.Instance);
        // 留在整备区的人与召唤物占着的位置；上场的人空出原来的整备区格子。
        var benchTaken = field.Units.Where(u => u.Zone == "bench")
            .Where(u => !origin.Any(o => placed.Contains(o.Key) && o.Value == u.Cell)).Select(u => u.Col)
            .Concat((field.Summons ?? []).Where(s => s.Zone == "bench").Select(s => s.Col)).ToHashSet();
        var moves = plan.Placements.Select(p => new FishHeadMove(p.Piece.Name, origin[p.Piece], new("board", p.Cell.Col, p.Cell.Row),
            p.Facing.ToString().ToLowerInvariant(), p.Role.ToString().ToLowerInvariant())).ToList();
        foreach (var piece in plan.ToBench)
        {
            int col = Enumerable.Range(1, 10).FirstOrDefault(c => !benchTaken.Contains(c));
            if (col == 0) continue;
            benchTaken.Add(col);
            moves.Add(new(piece.Name, origin[piece], new("bench", col, 0), null, "bench"));
        }
        var units = plan.Placements.Select(p =>
        {
            var r = plan.Result.Of(p.Cell);
            string fate = r.Fate switch
            {
                DevourFate.Substitute => "substitute", DevourFate.KnockedOut => "knockedOut", DevourFate.Revived => "revived", _ => "alive",
            };
            return new FishHeadUnit(p.Piece.Name, new("board", p.Cell.Col, p.Cell.Row), p.Role.ToString().ToLowerInvariant(),
                r.Atk, r.AtkGain, r.Block, r.EatenBy.Count, Math.Round(r.Hp), r.Damage, fate, r.Kills);
        }).ToArray();
        var l = plan.Result.Layers;
        return new([.. moves], units, new(l.Devour, l.Deploy, l.Kills, l.Sacrifice, l.Revive, l.Total),
            new(plan.Score.RouteHits, plan.Score.FishAtk, plan.Score.Hazard, Math.Round(plan.Score.Route, 2), plan.Score.Layers),
            plan.KeepEmpty is { } keep ? new("board", keep.Col, keep.Row) : null, plan.Board);
    }
}
