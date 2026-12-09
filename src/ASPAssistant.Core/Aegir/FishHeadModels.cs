using ASPAssistant.Core.Placement;

namespace ASPAssistant.Core.Aegir;

// 鱼头计算器的输入与结果。坐标一律用原图（未镜像）的格子；镜像地图由调用方换算后再显示。

/// <summary>参与开战吞噬结算的一名在场干员。召唤物不算干员，按空格处理，不要放进来。</summary>
public sealed record DevourUnit
{
    public required string Name { get; init; }
    public required BoardCell Cell { get; init; }
    /// <summary>朝向；只有阿戈尔干员会用到。</summary>
    public Facing Facing { get; init; }
    public bool IsAegir { get; init; }
    /// <summary>等阶（1–6）：被吞噬时叠这么多层，崇高牺牲也按它叠层。</summary>
    public int Tier { get; init; }
    public bool Elite { get; init; }
    /// <summary>局外 0 练度的基础攻击力（普通或精锐面板）。</summary>
    public double BaseAtk { get; init; }
    public int Block { get; init; }
    /// <summary>局外 0 练度的基础生命值。</summary>
    public double BaseHp { get; init; }
    /// <summary>装备等其他生命加成，用小数表示（0.2 即 +20%），与阿戈尔的 +(35+层数)% 相加。</summary>
    public double HpBonus { get; init; }
    /// <summary>防御力（局外 0 练度面板，含装备加成）：吞噬的那一下是物理伤害，扣一次防御。</summary>
    public double Def { get; init; }
}

public sealed record DevourContext
{
    /// <summary>休整期顶栏显示的阿戈尔层数。</summary>
    public int CovenantLayers { get; init; }
    /// <summary>本局是否带策略「崇高牺牲」。</summary>
    public bool NobleSacrifice { get; init; }
}

public enum DevourFate
{
    /// <summary>没被标记，或扛住了这一下。</summary>
    Alive,
    /// <summary>归溟幽灵鲨受致命伤换成替身，不算被击倒。</summary>
    Substitute,
    KnockedOut,
    /// <summary>被击倒后立刻复活（仍算被击倒过）。</summary>
    Revived,
}

public readonly record struct DevourMark(BoardCell By, BoardCell Target);

/// <summary>只看站位与朝向的标记结果，与盟约是否激活无关。</summary>
public sealed record DevourMarking(
    IReadOnlyList<DevourMark> Log,
    IReadOnlyDictionary<BoardCell, IReadOnlyList<BoardCell>> Eats,
    IReadOnlyDictionary<BoardCell, IReadOnlyList<BoardCell>> EatenBy)
{
    public IReadOnlyList<BoardCell> EatsOf(BoardCell cell) => Eats.GetValueOrDefault(cell) ?? [];
    public IReadOnlyList<BoardCell> EatenByOf(BoardCell cell) => EatenBy.GetValueOrDefault(cell) ?? [];
}

public sealed record DevourUnitResult
{
    public required DevourUnit Unit { get; init; }
    /// <summary>他标记的目标，按标记顺序。</summary>
    public IReadOnlyList<BoardCell> Eats { get; init; } = [];
    /// <summary>标记他的人，按处理顺序。</summary>
    public IReadOnlyList<BoardCell> EatenBy { get; init; } = [];
    public double AtkGain { get; init; }
    public double Atk => Unit.BaseAtk + AtkGain;
    public int BlockGain { get; init; }
    /// <summary>结算后的阻挡数；替身的阻挡固定为 0，吞噬拿到的阻挡也不算。</summary>
    public int Block { get; init; }
    /// <summary>受击时的最大生命（按快照层数算）。</summary>
    public double Hp { get; init; }
    /// <summary>这一下的物理伤害：5000 × 被标记次数，扣一次防御（至少 5%）。</summary>
    public double Damage { get; init; }
    public DevourFate Fate { get; init; }
    /// <summary>他标记过、并被这一下打倒的人数（共吃时每个标记者都算）。</summary>
    public int Kills { get; init; }
    public bool KnockedOut => Fate is DevourFate.KnockedOut or DevourFate.Revived;
}

public sealed record DevourLayers
{
    /// <summary>被吞噬者的等阶和，每个目标只算一次。</summary>
    public int Devour { get; init; }
    /// <summary>开战部署：幽灵鲨、斯卡蒂、浊心斯卡蒂，各自按上限截断。</summary>
    public int Deploy { get; init; }
    /// <summary>安哲拉的击倒叠层。</summary>
    public int Kills { get; init; }
    /// <summary>崇高牺牲：被击倒的阿戈尔按等阶叠层（之后复活的也算）。</summary>
    public int Sacrifice { get; init; }
    /// <summary>复活视为部署后，斯卡蒂与浊心斯卡蒂再叠的层数。</summary>
    public int Revive { get; init; }
    public int Total => Devour + Deploy + Kills + Sacrifice + Revive;
}

public sealed record DevourResult
{
    /// <summary>场上至少 3 名不同的阿戈尔干员时盟约才激活；未激活就没有吞噬，也没有生命加成。</summary>
    public bool CovenantActive { get; init; }
    public int DistinctAegir { get; init; }
    /// <summary>6 名不同阿戈尔时为 3，否则为 0。</summary>
    public int ReviveSlots { get; init; }
    public IReadOnlyList<DevourMark> Marks { get; init; } = [];
    public IReadOnlyList<DevourUnitResult> Units { get; init; } = [];
    /// <summary>实际复活的人，按复活先后。</summary>
    public IReadOnlyList<BoardCell> Revived { get; init; } = [];
    /// <summary>算生命用的层数：顶栏 + 开战部署叠层（盟约未激活时不用）。</summary>
    public int HpLayers { get; init; }
    public DevourLayers Layers { get; init; } = new();

    public DevourUnitResult Of(BoardCell cell) => Units.First(u => u.Unit.Cell == cell);
}

// ── 求解器 ──

/// <summary>求解器看到的一名干员：在场（<see cref="Cell"/> 有值）或在整备区（为 null）。数值都是局外 0 练度。</summary>
public sealed record FishPiece
{
    public required string Name { get; init; }
    public bool IsAegir { get; init; }
    public int Tier { get; init; }
    public bool Elite { get; init; }
    public double BaseAtk { get; init; }
    public int Block { get; init; }
    public double BaseHp { get; init; }
    /// <summary>装备等其他生命加成（小数），与阿戈尔的 +(35+层数)% 相加。</summary>
    public double HpBonus { get; init; }
    /// <summary>防御力（含装备加成）。</summary>
    public double Def { get; init; }
    /// <summary>近战位不能站高台。</summary>
    public bool Melee { get; init; }
    /// <summary>每秒攻击次数：没指定终端时，会攻击的人里由它最高的人当鱼头。</summary>
    public double AttacksPerSecond { get; init; }
    /// <summary>会不会攻击：吟游者（浊心斯卡蒂）不攻击，不会被自动挑成大鱼；玩家指定她当终端时照用。</summary>
    public bool Attacks { get; init; } = true;
    /// <summary>攻击范围；没有时只算自身格。</summary>
    public AttackRange? Range { get; init; }
    public BoardCell? Cell { get; init; }
    /// <summary>能不能被移去当食物；认不出是谁的格子只占位置，设为 false。</summary>
    public bool Movable { get; init; } = true;

    internal DevourUnit At(BoardCell cell, Facing facing) => new()
    {
        Name = Name, Cell = cell, Facing = facing, IsAegir = IsAegir, Tier = Tier, Elite = Elite,
        BaseAtk = BaseAtk, Block = Block, BaseHp = BaseHp, HpBonus = HpBonus, Def = Def,
    };
}

/// <summary>一条地面路线及权重（例如这回合走这条路的敌人数）。</summary>
public sealed record FishRoute(IReadOnlyList<BoardCell> Cells, double Weight = 1);

public enum FishObjective
{
    /// <summary>单大鱼：鱼头站得到路线，再比鱼头攻击、路线覆盖，层数最后比。</summary>
    SingleFish,
    /// <summary>层数优先：本回合叠层最多，再比路线与鱼头攻击。</summary>
    Layers,
    /// <summary>多大鱼：<see cref="FishRequest.FishCount"/> 条大鱼各吃整串（回路加终端，或链头前接多个鱼头），比站得到路线的条数、攻击总和、路线覆盖、层数。</summary>
    MultiFish,
}

public sealed record FishRequest
{
    public required GarrisonMap Map { get; init; }
    /// <summary>场上的干员，阿戈尔与非阿戈尔都放；召唤物不算干员，放在 <see cref="Summons"/>。</summary>
    public IReadOnlyList<FishPiece> Board { get; init; } = [];
    public IReadOnlyList<FishPiece> Bench { get; init; } = [];
    public IReadOnlyCollection<BoardCell> Summons { get; init; } = [];
    /// <summary>本回合的地面路线；null 时用地图的固定路线，权重各 1。</summary>
    public IReadOnlyList<FishRoute>? Routes { get; init; }
    public FishObjective Objective { get; init; }
    /// <summary>本次最多用几名阿戈尔（3–8）。</summary>
    public int MaxAegir { get; init; } = 8;
    /// <summary>整备区的阿戈尔也列入候选。</summary>
    public bool IncludeBench { get; init; }
    /// <summary>指定终端（单大鱼时就是鱼头，多大鱼时占一个终端）；不检查射程。null 时挑会攻击的人里每秒攻击次数最高的。</summary>
    public string? PinnedHead { get; init; }
    /// <summary>多大鱼的终端数（2 或 3），由每秒攻击次数最高的人担任。</summary>
    public int FishCount { get; init; } = 2;
    /// <summary>允许在链的最前端放一名非阿戈尔当食物（场上或整备区，最多 1 名，损失不计分）。</summary>
    public bool AllowFood { get; init; } = true;
    /// <summary>玩家指定的食物：一定把这名非阿戈尔放到最前端（找不到他才不放）；null 时任一名都可以，也可以不放。</summary>
    public string? FoodName { get; init; }
    /// <summary>部署上限：摆好后场上干员总数不超过它。</summary>
    public int DeployLimit { get; init; } = 8;
    public DevourContext Context { get; init; } = new();
    public int TopCount { get; init; } = 3;
}

public enum FishRole
{
    /// <summary>大鱼：单大鱼的鱼头，或多大鱼的终端；不会被标记。</summary>
    Fish,
    /// <summary>链或回路上的人。</summary>
    Link,
    /// <summary>链的最前端（朝外，前方要空着）。</summary>
    Front,
    Food,
}

public sealed record FishPlacement(FishPiece Piece, BoardCell Cell, Facing Facing, FishRole Role);

/// <summary>
/// 一个摆法的评分：站得到路线的大鱼条数（指定终端不检查射程，直接算站得到）、大鱼攻击总和、
/// 开战后还站在坏地板（活性源石、沼泽）上的人数（越少越好；大鱼本来就不站上去）、路线覆盖、层数。
/// 比较规则随目标而定，见 <see cref="Compare"/>；权重之后再校准。
/// </summary>
public readonly record struct FishScore(int RouteHits, double FishAtk, int Hazard, double Route, int Layers)
{
    public bool RouteOk => RouteHits > 0;

    public static int Compare(FishObjective objective, FishScore a, FishScore b)
    {
        int route = a.RouteHits.CompareTo(b.RouteHits), atk = Near(a.FishAtk, b.FishAtk), cover = Near(a.Route, b.Route);
        int layers = a.Layers.CompareTo(b.Layers), hazard = b.Hazard.CompareTo(a.Hazard);
        return objective == FishObjective.Layers
            ? First(layers, hazard, route, atk, cover)
            : First(route, atk, hazard, cover, layers);
    }

    private static int Near(double x, double y) => Math.Abs(x - y) < 1e-6 ? 0 : x.CompareTo(y);
    private static int First(params int[] order) => order.FirstOrDefault(c => c != 0);
}

public sealed record FishPlan
{
    /// <summary>大鱼在前，再按吞噬顺序排链或回路（回路从回路头排起），有食物时最后是食物。</summary>
    public required IReadOnlyList<FishPlacement> Placements { get; init; }
    /// <summary>不在链上的场上阿戈尔，要放回整备区。</summary>
    public IReadOnlyList<FishPiece> ToBench { get; init; } = [];
    public FishPiece? Food { get; init; }
    /// <summary>最前端正前方的可部署格：必须空着，放了人就会被吃掉。</summary>
    public BoardCell? KeepEmpty { get; init; }
    public required DevourResult Result { get; init; }
    public required FishScore Score { get; init; }
    /// <summary>文字棋盘（除错用）：数字是吞噬顺序（大鱼在前），箭头是朝向，F 食物，# 不动的干员，S 召唤物，. 空的可部署格。</summary>
    public string Board { get; init; } = "";
}

public sealed record FishSolution(IReadOnlyList<FishPlan> Plans, IReadOnlyList<string> Notes);
