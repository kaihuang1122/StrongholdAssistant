using System.Numerics;

namespace ASPAssistant.Core.Aegir;

/// <summary>
/// 吞噬结构的快速结算：只算评分要用的大鱼攻击与层数，供搜索大量调用；结果与 <see cref="DevourResolver.Resolve"/>
/// 对同一个摆法相同（由测试对照）。
/// <para>
/// 前 <c>fish</c> 格是大鱼（链头，或回路外 / 链头前的终端），各自吃到后面整串且不会被标记；之后是链或回路
/// （从回路头排起），第 i 格被前面的链成员与所有大鱼标记，共 i 次；最后一格可以是食物。
/// 单大鱼是 fish = 1 的一条链；回路加 t 个终端与链头前接 t 个鱼头的标记方式相同。
/// </para>
/// </summary>
internal sealed class ChainEvaluator
{
    private enum Kind : byte { Plain, Ghost, Ghost2, Skadi, Skadi2, Aglina }

    private readonly int _fish;
    private readonly bool[] _aegir;
    private readonly Kind[] _kind;
    private readonly bool[] _elite;
    private readonly int[] _tier;
    private readonly double[] _atk;
    private readonly double[] _hp;
    private readonly double[] _hpBonus;
    private readonly double[] _def;
    private readonly bool _active;
    private readonly int _slots;
    private readonly int _topLayers;
    private readonly bool _sacrifice;

    public ChainEvaluator(IReadOnlyList<FishPiece> pieces, DevourContext context, int fish = 1)
    {
        _fish = fish;
        _aegir = [.. pieces.Select(p => p.IsAegir)];
        _kind = [.. pieces.Select(p => !p.IsAegir ? Kind.Plain : p.Name switch
        {
            AegirTraits.Ghost => Kind.Ghost,
            AegirTraits.Ghost2 => Kind.Ghost2,
            AegirTraits.Skadi => Kind.Skadi,
            AegirTraits.Skadi2 => Kind.Skadi2,
            AegirTraits.Aglina => Kind.Aglina,
            _ => Kind.Plain,
        })];
        _elite = [.. pieces.Select(p => p.Elite)];
        _tier = [.. pieces.Select(p => p.Tier)];
        _atk = [.. pieces.Select(p => p.BaseAtk)];
        _hp = [.. pieces.Select(p => p.BaseHp)];
        _hpBonus = [.. pieces.Select(p => p.HpBonus)];
        _def = [.. pieces.Select(p => p.Def)];
        int distinct = pieces.Where(p => p.IsAegir).Select(p => p.Name).Distinct().Count();
        _active = distinct >= AegirTraits.ActivateCount;
        _slots = distinct >= AegirTraits.ReviveDistinct ? AegirTraits.ReviveSlots : 0;
        _topLayers = context.CovenantLayers;
        _sacrifice = context.NobleSacrifice;
        HasSkadi2 = _kind.Contains(Kind.Skadi2);
    }

    public int Fish => _fish;

    /// <summary>有浊心斯卡蒂：层数会受格子周围的人数影响。</summary>
    public bool HasSkadi2 { get; }

    /// <summary>大鱼攻击总和：每条大鱼是自身加上整串的基础攻击（盟约激活时），与串里的排列无关。</summary>
    public double FishAtk(IReadOnlyList<int> order)
    {
        double own = 0, chain = 0;
        for (int i = 0; i < order.Count; i++)
            if (i < _fish) own += _atk[order[i]];
            else chain += _atk[order[i]];
        return own + (_active ? _fish * chain : 0);
    }

    /// <summary>
    /// 本回合开战叠层。<paramref name="order"/>[i] 是第 i 格的干员下标；<paramref name="count"/>[i] 是第 i 格曼哈顿
    /// 距离 2 以内的在场人数（含自己）；<paramref name="near"/>[i] 是与第 i 格距离 2 以内的格位掩码。后两项只在有浊心时用到。
    /// </summary>
    public int Layers(IReadOnlyList<int> order, IReadOnlyList<int> count, IReadOnlyList<int> near) =>
        Layers(order, count, near, out _);

    /// <param name="standing">开战结算后还站在场上的格位掩码：大鱼、没倒的（含替身与没死的食物）、复活的。</param>
    public int Layers(IReadOnlyList<int> order, IReadOnlyList<int> count, IReadOnlyList<int> near, out int standing)
    {
        int length = order.Count;
        standing = (1 << length) - 1;
        if (!_active) return 0;
        Span<int> gained = stackalloc int[length];
        int deploy = 0;
        for (int i = 0; i < length; i++)
        {
            int p = order[i];
            deploy += _kind[p] switch
            {
                Kind.Ghost => Stack(ref gained[i], AegirTraits.GhostDeploy, _elite[p]),
                Kind.Skadi => Stack(ref gained[i], AegirTraits.SkadiDeploy, _elite[p]),
                Kind.Skadi2 => Stack(ref gained[i], AegirTraits.Skadi2Deploy, _elite[p], count[i]),
                _ => 0,
            };
        }

        double hpLayers = (AegirTraits.HpBasePercent + _topLayers + deploy) / 100.0;
        int knockedOut = 0, devour = 0, sacrifice = 0;
        for (int i = _fish; i < length; i++)
        {
            int p = order[i];
            devour += _tier[p];
            double hp = _hp[p] * (1 + _hpBonus[p] + (_aegir[p] ? hpLayers : 0));
            if (AegirTraits.MarkHit(i, _def[p]) < hp || _kind[p] == Kind.Ghost2) continue;
            knockedOut |= 1 << i;
            if (_sacrifice && _aegir[p]) sacrifice += _tier[p];
        }

        int kills = 0;
        for (int i = 0; i < length; i++)
        {
            int p = order[i];
            if (_kind[p] != Kind.Aglina) continue;
            int down = BitOperations.PopCount((uint)(knockedOut >> Math.Max(i + 1, _fish)));
            kills += Stack(ref gained[i], AegirTraits.AglinaKill, _elite[p], down);
        }

        int revive = 0, revived = 0, taken = 0;
        for (int i = length - 1; i >= _fish && taken < _slots; i--)
        {
            int p = order[i];
            if ((knockedOut >> i & 1) == 0 || !_aegir[p]) continue;
            taken++;
            revived |= 1 << i;
            if (_kind[p] == Kind.Skadi) revive += Stack(ref gained[i], AegirTraits.SkadiDeploy, _elite[p]);
            else if (_kind[p] == Kind.Ghost) revive += Stack(ref gained[i], AegirTraits.GhostDeploy, _elite[p]);
            for (int z = 0; z < length; z++)
            {
                int q = order[z];
                if (_kind[q] == Kind.Skadi2 && (near[z] >> i & 1) != 0
                    && ((knockedOut >> z & 1) == 0 || (revived >> z & 1) != 0))
                    revive += Stack(ref gained[z], AegirTraits.Skadi2Deploy, _elite[q]);
            }
        }
        standing &= ~knockedOut | revived;
        return devour + deploy + kills + sacrifice + revive;
    }

    /// <summary>
    /// <paramref name="fish"/> 这些人当大鱼时层数的上界（与站位、排列无关）：吞噬是大鱼以外的等阶和，
    /// 部署与复活叠层各取满额，安哲拉与浊心斯卡蒂取上限，崇高牺牲算大鱼以外的阿戈尔全倒。
    /// </summary>
    public int LayerBound(IReadOnlyCollection<int> fish)
    {
        if (!_active) return 0;
        int bound = 0;
        for (int p = 0; p < _tier.Length; p++)
        {
            bool isFish = fish.Contains(p);
            if (!isFish) bound += _tier[p] + (_sacrifice && _aegir[p] ? _tier[p] : 0);
            bound += _kind[p] switch
            {
                Kind.Ghost => AegirTraits.GhostDeploy.Amount(_elite[p]),
                Kind.Skadi => AegirTraits.SkadiDeploy.Amount(_elite[p]) * (!isFish && _slots > 0 ? 2 : 1),
                Kind.Skadi2 => AegirTraits.Skadi2Deploy.Cap(_elite[p]),
                Kind.Aglina => AegirTraits.AglinaKill.Cap(_elite[p]),
                _ => 0,
            };
        }
        return bound;
    }

    private static int Stack(ref int gained, AegirTraits.Stack stack, bool elite, int times = 1)
    {
        int add = Math.Clamp(stack.Amount(elite) * times, 0, Math.Max(0, stack.Cap(elite) - gained));
        gained += add;
        return add;
    }
}
