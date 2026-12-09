using ASPAssistant.Core.Placement;

namespace ASPAssistant.Core.Aegir;

/// <summary>
/// 规程季【阿戈尔】开战吞噬结算：鱼头计算器的评分核心，不跑战斗模拟。规则经使用者确认（2026-11-30）：
/// <list type="number">
/// <item>处理顺序 = 部署顺序：先比列（靠左），再比行（靠上）；先处理的先吃。</item>
/// <item>每名阿戈尔沿朝向往前走并标记前方干员：目标是阿戈尔就改用它的朝向继续走，非阿戈尔标记后停下；
/// 遇到空格、回到自己、已标记过的目标，或标记过自己的阿戈尔时停下，所以环在最先部署者前断开。</item>
/// <item>标记者获得每个目标的基础攻击力与阻挡数，共吃的人都拿得到。</item>
/// <item>同一目标身上的标记合并成一下 5000 × 标记数的物理伤害，扣一次防御（至少 5%，2026-12-01 改回）；
/// 生命按「顶栏层数 + 开战部署叠层」的快照算，结算途中新叠的层数不回头改生命。打倒时每个标记者都算击倒；
/// 归溟幽灵鲨换成替身，不算击倒。</item>
/// <item>6 名不同阿戈尔时，前 3 名被击倒的阿戈尔立刻复活，从链的最前端往回；复活算部署，保留吞噬加成，
/// 不再吞噬或被吞噬。</item>
/// </list>
/// </summary>
public static class DevourResolver
{
    /// <summary>只做标记（与原型 devour.py 逐步相同），不看盟约是否激活。</summary>
    public static DevourMarking Mark(IReadOnlyList<DevourUnit> units)
    {
        var at = Index(units);
        var eats = new Dictionary<BoardCell, List<BoardCell>>();
        var eatenBy = new Dictionary<BoardCell, List<BoardCell>>();
        var log = new List<DevourMark>();
        foreach (var eater in DeployOrder(units))
        {
            if (!eater.IsAegir) continue;
            var mine = new List<BoardCell>();
            eats[eater.Cell] = mine;
            var cur = eater;
            while (true)
            {
                var next = Front(cur.Cell, cur.Facing);
                if (!at.TryGetValue(next, out var target)) break;                       // 空格或场外
                if (next == eater.Cell || mine.Contains(next)) break;                   // 回到自己，或已标记过
                if (eats.TryGetValue(next, out var theirs) && theirs.Contains(eater.Cell)) break; // 它先吃过自己
                mine.Add(next);
                if (!eatenBy.TryGetValue(next, out var by)) eatenBy[next] = by = [];
                by.Add(eater.Cell);
                log.Add(new(eater.Cell, next));
                if (!target.IsAegir) break;                                             // 非阿戈尔被吃后停下
                cur = target;
            }
        }
        return new(log,
            eats.Where(e => e.Value.Count > 0).ToDictionary(e => e.Key, e => (IReadOnlyList<BoardCell>)e.Value),
            eatenBy.ToDictionary(e => e.Key, e => (IReadOnlyList<BoardCell>)e.Value));
    }

    public static DevourResult Resolve(IReadOnlyList<DevourUnit> units, DevourContext? context = null)
    {
        context ??= new();
        var at = Index(units);
        int distinct = units.Where(u => u.IsAegir).Select(u => u.Name).Distinct().Count();
        if (distinct < AegirTraits.ActivateCount)
            return new()
            {
                DistinctAegir = distinct, HpLayers = context.CovenantLayers,
                Units = [.. units.Select(u => new DevourUnitResult { Unit = u, Block = u.Block, Hp = u.BaseHp * (1 + u.HpBonus) })],
            };

        var order = DeployOrder(units);
        var marking = Mark(units);
        var gained = new Dictionary<BoardCell, int>();
        int Stack(DevourUnit u, AegirTraits.Stack stack, int times = 1)
        {
            int had = gained.GetValueOrDefault(u.Cell);
            int add = Math.Clamp(stack.Amount(u.Elite) * times, 0, Math.Max(0, stack.Cap(u.Elite) - had));
            gained[u.Cell] = had + add;
            return add;
        }

        // 开战部署叠层：盟约按开战时的摆法判定已激活，所有人都算，与部署先后无关。
        int deploy = order.Where(u => u.IsAegir).Sum(u => u.Name switch
        {
            AegirTraits.Ghost => Stack(u, AegirTraits.GhostDeploy),
            AegirTraits.Skadi => Stack(u, AegirTraits.SkadiDeploy),
            AegirTraits.Skadi2 => Stack(u, AegirTraits.Skadi2Deploy, units.Count(o => InSkadi2Range(u.Cell, o.Cell))),
            _ => 0,
        });
        int hpLayers = context.CovenantLayers + deploy;

        // 合并成一下的物理伤害，扣一次防御。
        var hp = new Dictionary<BoardCell, double>();
        var fate = new Dictionary<BoardCell, DevourFate>();
        foreach (var u in units)
        {
            double bonus = u.HpBonus + (u.IsAegir ? (AegirTraits.HpBasePercent + hpLayers) / 100.0 : 0);
            hp[u.Cell] = u.BaseHp * (1 + bonus);
            double damage = AegirTraits.MarkHit(marking.EatenByOf(u.Cell).Count, u.Def);
            fate[u.Cell] = damage == 0 || damage < hp[u.Cell] ? DevourFate.Alive
                : u.IsAegir && u.Name == AegirTraits.Ghost2 ? DevourFate.Substitute
                : DevourFate.KnockedOut;
        }

        // 击倒算给每个标记者；安哲拉按击倒叠层，崇高牺牲按被击倒阿戈尔的等阶叠层（之后复活的也算）。
        var kills = units.ToDictionary(u => u.Cell, _ => 0);
        foreach (var (target, by) in marking.EatenBy)
            if (fate[target] == DevourFate.KnockedOut)
                foreach (var eater in by) kills[eater]++;
        int killLayers = units.Where(u => u.IsAegir && u.Name == AegirTraits.Aglina)
            .Sum(u => Stack(u, AegirTraits.AglinaKill, kills[u.Cell]));
        int sacrifice = context.NobleSacrifice
            ? units.Where(u => u.IsAegir && fate[u.Cell] == DevourFate.KnockedOut).Sum(u => u.Tier)
            : 0;

        // 复活：从链的最前端往回，即被标记最多的先；同票时吃得少的、再按部署顺序。复活算部署。
        int slots = distinct >= AegirTraits.ReviveDistinct ? AegirTraits.ReviveSlots : 0;
        var rank = order.Select((u, i) => (u.Cell, i)).ToDictionary(p => p.Cell, p => p.i);
        var revived = units
            .Where(u => u.IsAegir && fate[u.Cell] == DevourFate.KnockedOut)
            .OrderByDescending(u => marking.EatenByOf(u.Cell).Count)
            .ThenBy(u => marking.EatsOf(u.Cell).Count)
            .ThenBy(u => rank[u.Cell])
            .Take(slots)
            .ToList();
        int revive = 0;
        foreach (var r in revived)
        {
            fate[r.Cell] = DevourFate.Revived;
            revive += r.Name switch
            {
                AegirTraits.Ghost => Stack(r, AegirTraits.GhostDeploy),
                AegirTraits.Skadi => Stack(r, AegirTraits.SkadiDeploy),
                _ => 0,
            };
            // 浊心斯卡蒂在场（没倒或已复活，含她自己刚复活）时，范围内每复活一人叠一次；原本在场的人不重算。
            foreach (var z in units)
                if (z.IsAegir && z.Name == AegirTraits.Skadi2 && InSkadi2Range(z.Cell, r.Cell)
                    && fate[z.Cell] is DevourFate.Alive or DevourFate.Revived)
                    revive += Stack(z, AegirTraits.Skadi2Deploy);
        }

        var results = units.Select(u =>
        {
            var eats = marking.EatsOf(u.Cell);
            var by = marking.EatenByOf(u.Cell);
            int blockGain = eats.Sum(t => at[t].Block);
            return new DevourUnitResult
            {
                Unit = u, Eats = eats, EatenBy = by,
                AtkGain = eats.Sum(t => at[t].BaseAtk), BlockGain = blockGain,
                Block = fate[u.Cell] == DevourFate.Substitute ? 0 : u.Block + blockGain, // 替身阻挡固定为 0
                Hp = hp[u.Cell], Damage = AegirTraits.MarkHit(by.Count, u.Def), Fate = fate[u.Cell], Kills = kills[u.Cell],
            };
        }).ToList();

        return new()
        {
            CovenantActive = true, DistinctAegir = distinct, ReviveSlots = slots,
            Marks = marking.Log, Units = results, Revived = [.. revived.Select(u => u.Cell)], HpLayers = hpLayers,
            Layers = new()
            {
                Devour = marking.EatenBy.Keys.Sum(c => at[c].Tier), Deploy = deploy,
                Kills = killLayers, Sacrifice = sacrifice, Revive = revive,
            },
        };
    }

    /// <summary>部署顺序：先比列（靠左），再比行（靠上）。</summary>
    public static IReadOnlyList<DevourUnit> DeployOrder(IEnumerable<DevourUnit> units) =>
        [.. units.OrderBy(u => u.Cell.Col).ThenBy(u => u.Cell.Row)];

    public static BoardCell Front(BoardCell cell, Facing facing) => facing switch
    {
        Facing.Right => new(cell.Col + 1, cell.Row),
        Facing.Left => new(cell.Col - 1, cell.Row),
        Facing.Down => new(cell.Col, cell.Row + 1),
        _ => new(cell.Col, cell.Row - 1),
    };

    public static bool InSkadi2Range(BoardCell skadi2, BoardCell other) =>
        Math.Abs(skadi2.Col - other.Col) + Math.Abs(skadi2.Row - other.Row) <= AegirTraits.Skadi2Reach;

    private static Dictionary<BoardCell, DevourUnit> Index(IReadOnlyList<DevourUnit> units)
    {
        var at = new Dictionary<BoardCell, DevourUnit>();
        foreach (var u in units)
            if (!at.TryAdd(u.Cell, u))
                throw new ArgumentException($"格子 ({u.Cell.Col},{u.Cell.Row}) 上有两名干员：{at[u.Cell].Name}、{u.Name}", nameof(units));
        return at;
    }
}
