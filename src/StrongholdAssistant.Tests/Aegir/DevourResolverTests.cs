using ASPAssistant.Core.Aegir;
using ASPAssistant.Core.Placement;

namespace StrongholdAssistant.Tests;

public class DevourResolverTests
{
    private const Facing R = Facing.Right, D = Facing.Down, L = Facing.Left, U = Facing.Up;

    // 测试单位默认生命 3000：阿戈尔有 +35% 也只有 4050，扛不住 5000。
    private static DevourUnit Aegir(string name, int col, int row, Facing facing, double atk = 1000, int block = 1,
        int tier = 1, double hp = 3000, bool elite = false, double hpBonus = 0, double def = 0) => new()
    {
        Name = name, Cell = new(col, row), Facing = facing, IsAegir = true,
        BaseAtk = atk, Block = block, Tier = tier, BaseHp = hp, Elite = elite, HpBonus = hpBonus, Def = def,
    };

    private static DevourUnit Food(string name, int col, int row, double atk = 1000, int block = 1, int tier = 1,
        double hp = 3000, double def = 0) => new()
    {
        Name = name, Cell = new(col, row), BaseAtk = atk, Block = block, Tier = tier, BaseHp = hp, Def = def,
    };

    // 不参与吞噬的阿戈尔：站在右下角朝场外，只用来凑满盟约激活人数。
    private static DevourUnit Filler(string name = "凑数") => Aegir(name, 6, 3, R);

    private static DevourUnitResult Get(DevourResult result, string name) => result.Units.Single(u => u.Unit.Name == name);

    private static void AssertUnit(DevourResult result, string name, double atkGain, int block, int marked)
    {
        var u = Get(result, name);
        Assert.True(u.AtkGain == atkGain && u.Block == block && u.EatenBy.Count == marked,
            $"{name}: +{u.AtkGain} 阻挡 {u.Block} 被标记 {u.EatenBy.Count}，应为 +{atkGain} 阻挡 {block} 被标记 {marked}");
    }

    // ── 原型 devour.py 的 5 个站位 ──

    [Fact]
    public void Prototype1_StraightChainHeadEatsTheWholeDownstream()
    {
        var r = DevourResolver.Resolve([
            Aegir("A", 0, 0, R, 1000, 2, 5), Aegir("B", 1, 0, R, 800, 1, 3),
            Aegir("C", 2, 0, R, 600, 3, 3), Aegir("D", 3, 0, R, 500, 2, 1)]);

        AssertUnit(r, "A", 1900, 8, 0);
        AssertUnit(r, "B", 1100, 6, 1);
        AssertUnit(r, "C", 500, 5, 2);
        AssertUnit(r, "D", 0, 2, 3);
        Assert.Equal(7, r.Layers.Devour);
    }

    private static DevourUnit[] ClockwiseLoop =>
    [
        Aegir("v0", 1, 0, R, 1000, 2, 5), Aegir("v1", 2, 0, D, 800, 1, 3),
        Aegir("v2", 2, 1, L, 600, 3, 3), Aegir("v3", 1, 1, U, 500, 2, 1),
    ];

    [Fact]
    public void Prototype2_ClockwiseLoopBreaksInFrontOfTheTopLeftCell()
    {
        var r = DevourResolver.Resolve(ClockwiseLoop);

        AssertUnit(r, "v0", 1900, 8, 0);
        AssertUnit(r, "v1", 1100, 6, 1);
        AssertUnit(r, "v2", 500, 5, 2);
        AssertUnit(r, "v3", 0, 2, 3);
        Assert.Equal(7, r.Layers.Devour);
    }

    [Fact]
    public void Prototype3_TerminalsOutsideTheLoopEatTheWholeLoopAndAreNeverMarked()
    {
        var r = DevourResolver.Resolve([.. ClockwiseLoop, Aegir("T1", 0, 0, R, 700, 2, 6), Aegir("T2", 3, 1, L, 650, 2, 4)]);

        AssertUnit(r, "T1", 2900, 10, 0);
        AssertUnit(r, "T2", 2900, 10, 0);
        AssertUnit(r, "v0", 1900, 8, 2);
        AssertUnit(r, "v1", 1100, 6, 3);
        AssertUnit(r, "v2", 500, 5, 4);
        AssertUnit(r, "v3", 0, 2, 5);
        Assert.Equal(12, r.Layers.Devour);
    }

    [Fact]
    public void Prototype4_CounterClockwiseLoopAlsoStartsAtTheTopLeftCell()
    {
        var r = DevourResolver.Resolve([
            Aegir("v0", 1, 0, D, 1000, 2, 5), Aegir("v1", 1, 1, R, 800, 1, 3),
            Aegir("v2", 2, 1, U, 600, 3, 3), Aegir("v3", 2, 0, L, 500, 2, 1)]);

        AssertUnit(r, "v0", 1900, 8, 0);
        AssertUnit(r, "v1", 1100, 6, 1);
        AssertUnit(r, "v2", 500, 5, 2);
        AssertUnit(r, "v3", 0, 2, 3);
        Assert.Equal(7, r.Layers.Devour);
    }

    [Fact]
    public void Prototype5_ChainMayEndInOneNonAegirFood()
    {
        var r = DevourResolver.Resolve([
            Aegir("A", 0, 0, R, 1000, 2, 5), Aegir("B", 1, 0, R, 800, 1, 3), Food("X", 2, 0, 1300, 2, 6), Filler()]);

        AssertUnit(r, "A", 2100, 5, 0);
        AssertUnit(r, "B", 1300, 3, 1);
        AssertUnit(r, "X", 0, 2, 2);
        Assert.Equal(9, r.Layers.Devour);
    }

    // ── 使用者确认的处理顺序 ──

    [Theory]
    [InlineData(0, 0, R, 1, 0, L)] // 横向面对面：左吃右
    [InlineData(0, 0, D, 0, 1, U)] // 纵向面对面：上吃下
    public void Mark_TwoFacingEachOther_TheEarlierDeployedEatsTheOther(int c1, int r1, Facing f1, int c2, int r2, Facing f2)
    {
        var m = DevourResolver.Mark([Aegir("先", c1, r1, f1), Aegir("后", c2, r2, f2)]);

        Assert.Equal([new BoardCell(c2, r2)], m.EatsOf(new(c1, r1)));
        Assert.Empty(m.EatsOf(new(c2, r2)));
    }

    [Fact]
    public void Mark_WithoutACycle_ALaterDeployedAegirStillEatsAnEarlierOne()
    {
        var m = DevourResolver.Mark([Aegir("A", 0, 1, U), Aegir("B", 1, 1, L)]);

        Assert.Equal([new BoardCell(0, 1)], m.EatsOf(new(1, 1)));
        Assert.Empty(m.EatsOf(new(0, 1)));
    }

    // 使用者给的缺左上角 L 形 8 格回路：数字 n 吃 n+1；单位 k 攻击 100k、阻挡 1、等阶 1。
    [Theory]
    [InlineData("0,3,4|1,2,5|8,7,6", "RURDDLLU")] // 顺时针
    [InlineData("0,7,6|1,8,5|2,3,4", "DRRUULDL")] // 逆时针
    public void Resolve_UserLShapedLoop_NumberNEatsNPlusOne(string grid, string facings)
    {
        var units = new List<DevourUnit>();
        var rows = grid.Split('|');
        for (int row = 0; row < rows.Length; row++)
        {
            var cells = rows[row].Split(',').Select(int.Parse).ToArray();
            for (int col = 0; col < cells.Length; col++)
                if (cells[col] is var k and > 0)
                    units.Add(Aegir(k.ToString(), col, row, facings[k - 1] switch { 'R' => R, 'D' => D, 'L' => L, _ => U }, 100 * k));
        }

        var r = DevourResolver.Resolve(units);

        for (int k = 1; k <= 8; k++)
            AssertUnit(r, k.ToString(), Enumerable.Range(k + 1, 8 - k).Sum(j => 100 * j), 1 + (8 - k), k - 1);
        Assert.Equal(7, r.Layers.Devour);
    }

    [Fact]
    public void Mark_MatchesThePrototypeOnRandomBoards()
    {
        for (int seed = 0; seed < 2000; seed++)
        {
            var rng = new Random(seed);
            var cells = Enumerable.Range(0, 28).OrderBy(_ => rng.Next()).Take(rng.Next(2, 10)).ToList();
            var units = cells.Select((c, i) => new DevourUnit
            {
                Name = $"u{i}", Cell = new(c % 7, c / 7), Facing = (Facing)rng.Next(4), IsAegir = rng.NextDouble() < 0.8,
            }).ToList();

            var expected = DevourPrototype.Devour(units);
            var actual = DevourResolver.Mark(units).Log.Select(m => (m.By, m.Target)).ToList();

            Assert.True(expected.SequenceEqual(actual), $"seed {seed}");
        }
    }

    // ── 伤害、击倒与替身 ──

    [Fact]
    public void Resolve_MarksMergeIntoOneHitAgainstSnapshotHp()
    {
        // 甲 → 乙 → 丙：乙被标记 1 次挨 5000，丙 2 次挨 10000；阿戈尔生命 ×(1 + 35% + 层数%)。
        var r = DevourResolver.Resolve([Aegir("甲", 0, 0, R), Aegir("乙", 1, 0, R, hp: 3800), Aegir("丙", 2, 0, R, hp: 7000)]);

        Assert.Equal(5000, Get(r, "乙").Damage);
        Assert.Equal(10000, Get(r, "丙").Damage);
        Assert.Equal(3800 * 1.35, Get(r, "乙").Hp, 6);
        Assert.Equal(DevourFate.Alive, Get(r, "乙").Fate);      // 5130 > 5000
        Assert.Equal(DevourFate.KnockedOut, Get(r, "丙").Fate); // 9450 < 10000
        Assert.Equal(DevourFate.Alive, Get(r, "甲").Fate);
    }

    [Fact]
    public void Resolve_TheMergedHitIsPhysicalAndLosesTheDefenceOnce()
    {
        // 使用者 2026-12-01：物理伤害，合并后扣一次防御。丙被标记 2 次、防御 600：10000 − 600 = 9400（不是 2 × 4400）。
        // 乙生命 3600 × 1.35 = 4860：没防御时 5000 打倒，防御 200 时只挨 4800、撑住。
        var r = DevourResolver.Resolve([Aegir("甲", 0, 0, R), Aegir("乙", 1, 0, R, hp: 3600, def: 200), Aegir("丙", 2, 0, R, hp: 7000, def: 600)]);
        var bare = DevourResolver.Resolve([Aegir("甲", 0, 0, R), Aegir("乙", 1, 0, R, hp: 3600), Aegir("丙", 2, 0, R, hp: 7000)]);

        Assert.Equal(4800, Get(r, "乙").Damage);
        Assert.Equal(9400, Get(r, "丙").Damage);
        Assert.Equal(DevourFate.Alive, Get(r, "乙").Fate);
        Assert.Equal(DevourFate.KnockedOut, Get(bare, "乙").Fate);
        Assert.Equal(DevourFate.Alive, Get(r, "丙").Fate);      // 9450 > 9400
        Assert.Equal(DevourFate.KnockedOut, Get(bare, "丙").Fate);
    }

    [Fact]
    public void MarkHit_KeepsAtLeastFivePercent()
    {
        Assert.Equal(0, AegirTraits.MarkHit(0, 300));
        Assert.Equal(250, AegirTraits.MarkHit(1, 99999));
        Assert.Equal(14000, AegirTraits.MarkHit(3, 1000));
    }

    [Theory]
    [InlineData(0, 0.0, DevourFate.KnockedOut)] // 3600 × 1.35 = 4860
    [InlineData(5, 0.0, DevourFate.Alive)]      // 顶栏 5 层：3600 × 1.40 = 5040
    [InlineData(0, 0.05, DevourFate.Alive)]   // 装备 +5% 与阿戈尔加成相加
    public void Resolve_HpCountsTopBarLayersAndAddsOtherHpBonuses(int topBar, double hpBonus, DevourFate fate)
    {
        var r = DevourResolver.Resolve([Aegir("甲", 0, 0, R), Aegir("乙", 1, 0, U, hp: 3600, hpBonus: hpBonus), Filler()],
            new() { CovenantLayers = topBar });

        Assert.Equal(fate, Get(r, "乙").Fate);
    }

    [Fact]
    public void Resolve_FoodDoesNotGetTheAegirHpBonus()
    {
        var r = DevourResolver.Resolve([
            Aegir("甲", 0, 0, R), Food("食物", 1, 0, hp: 4000), Aegir("乙", 0, 2, R), Aegir("丁", 1, 2, R, hp: 4000)]);

        Assert.Equal(4000, Get(r, "食物").Hp);
        Assert.Equal(DevourFate.KnockedOut, Get(r, "食物").Fate); // 5000 ≥ 4000
        Assert.Equal(DevourFate.Alive, Get(r, "丁").Fate);        // 5000 < 5400
    }

    [Fact]
    public void Resolve_Ghost2SwapsToHerSubstituteKeepsHerGainsAndIsNotKnockedOut()
    {
        // 甲 → 归溟幽灵鲨 → 丙：归溟挨 5000 换成替身；丙挨 10000 倒下。
        var r = DevourResolver.Resolve([
            Aegir("甲", 0, 0, R), Aegir(AegirTraits.Ghost2, 1, 0, R, block: 2), Aegir("丙", 2, 0, R, atk: 700, block: 3)]);

        var ghost2 = Get(r, AegirTraits.Ghost2);
        Assert.Equal(DevourFate.Substitute, ghost2.Fate);
        Assert.False(ghost2.KnockedOut);
        Assert.Equal(700, ghost2.AtkGain);
        Assert.Equal(3, ghost2.BlockGain);
        Assert.Equal(0, ghost2.Block); // 替身阻挡固定为 0，吞噬拿到的 3 也不算
        Assert.Equal(1, ghost2.Kills);
        Assert.Equal(1, Get(r, "甲").Kills); // 只有丙算击倒
        Assert.Equal(DevourFate.KnockedOut, Get(r, "丙").Fate);
    }

    [Theory]
    [InlineData(false, 9)]
    [InlineData(true, 18)]
    public void Resolve_KillsCountForEveryMarkerAndAglinaStacksUpToTheRoundCap(bool elite, int layers)
    {
        // 安哲拉 → 乙 → 丙 → 丁 → 食物：四个目标都倒下，安哲拉 4 次击倒，按每回合上限截断。
        var r = DevourResolver.Resolve([
            Aegir(AegirTraits.Aglina, 0, 0, R, elite: elite), Aegir("乙", 1, 0, R), Aegir("丙", 2, 0, R),
            Aegir("丁", 3, 0, R), Food("食物", 4, 0)]);

        Assert.Equal(4, Get(r, AegirTraits.Aglina).Kills);
        Assert.Equal(3, Get(r, "乙").Kills);
        Assert.Equal(layers, r.Layers.Kills);
        Assert.Equal(0, r.ReviveSlots);
    }

    [Fact]
    public void Resolve_CoEatenTargetGivesItsAtkBlockAndKillToEveryMarker()
    {
        // 安哲拉从左、乙从上同时吃中间的食物（生命 6000，挨 10000）。
        var r = DevourResolver.Resolve([
            Aegir(AegirTraits.Aglina, 0, 1, R), Aegir("乙", 1, 0, D), Food("食物", 1, 1, atk: 900, block: 2, hp: 6000), Filler()]);

        Assert.Equal(DevourFate.KnockedOut, Get(r, "食物").Fate);
        foreach (var name in new[] { AegirTraits.Aglina, "乙" })
        {
            Assert.Equal(900, Get(r, name).AtkGain);
            Assert.Equal(3, Get(r, name).Block);
            Assert.Equal(1, Get(r, name).Kills);
        }
        Assert.Equal(3, r.Layers.Kills);
    }

    // ── 复活与叠层 ──

    // 6 名不同阿戈尔排成一条直链，最前端是食物：克莱门莎当鱼头，后面每格多被标记一次。
    private static DevourUnit[] SixChain(bool elite = false) =>
    [
        Aegir("克莱门莎", 0, 0, R, tier: 6), Aegir("乌尔比安", 1, 0, R, tier: 5), Aegir("歌蕾蒂娅", 2, 0, R, tier: 5),
        Aegir("水月", 3, 0, R, tier: 4), Aegir(AegirTraits.Skadi, 4, 0, R, tier: 3, elite: elite),
        Aegir(AegirTraits.Ghost, 5, 0, R, tier: 1, elite: elite), Food("食物", 6, 0, tier: 2),
    ];

    [Fact]
    public void Resolve_SixDistinctAegir_RevivesThreeFromTheFrontEndBackwards()
    {
        var r = DevourResolver.Resolve(SixChain());

        Assert.Equal(3, r.ReviveSlots);
        Assert.Equal([new BoardCell(5, 0), new BoardCell(4, 0), new BoardCell(3, 0)], r.Revived);
        Assert.Equal(DevourFate.Alive, Get(r, "克莱门莎").Fate);
        Assert.Equal(DevourFate.KnockedOut, Get(r, "乌尔比安").Fate);
        Assert.Equal(DevourFate.KnockedOut, Get(r, "歌蕾蒂娅").Fate);
        Assert.Equal(DevourFate.Revived, Get(r, "水月").Fate);
        Assert.Equal(DevourFate.KnockedOut, Get(r, "食物").Fate);
        Assert.Equal(3000, Get(r, "水月").AtkGain); // 复活保留吞噬加成
        Assert.Equal(6000, Get(r, "克莱门莎").AtkGain);
    }

    [Theory]
    [InlineData(false, 5, 4)]  // 斯卡蒂 +4、幽灵鲨 +1；斯卡蒂复活再 +4（上限 8），幽灵鲨本回合已满
    [InlineData(true, 10, 8)]  // 精锐：+8、+2；斯卡蒂复活再 +8（上限 16）
    public void Resolve_DeployLayersAndReviveCountsAsDeployment(bool elite, int deploy, int revive)
    {
        var r = DevourResolver.Resolve(SixChain(elite));

        Assert.Equal(20, r.Layers.Devour); // 5 + 5 + 4 + 3 + 1 + 食物 2
        Assert.Equal(deploy, r.Layers.Deploy);
        Assert.Equal(revive, r.Layers.Revive);
        Assert.Equal(0, r.Layers.Kills);
        Assert.Equal(0, r.Layers.Sacrifice);
        Assert.Equal(20 + deploy + revive, r.Layers.Total);
        Assert.Equal(deploy, r.HpLayers);
    }

    [Fact]
    public void Resolve_NobleSacrificeStacksTheTierOfEveryKnockedOutAegirIncludingRevivedOnes()
    {
        var r = DevourResolver.Resolve(SixChain(), new() { NobleSacrifice = true });

        Assert.Equal(5 + 5 + 4 + 3 + 1, r.Layers.Sacrifice);
    }

    [Theory]
    [InlineData(false, 8)]
    [InlineData(true, 16)]
    public void Resolve_Skadi2CountsEveryoneInHerRangeAtBattleStartIncludingHerselfAndNonAegir(bool elite, int layers)
    {
        // 浊心斯卡蒂在 (3,1)，范围是曼哈顿距离 2 以内：自己、甲 (3,0)、乙 (5,1)、食物 (2,2) 共 4 人；(0,1) 在范围外。
        var r = DevourResolver.Resolve([
            Aegir(AegirTraits.Skadi2, 3, 1, D, elite: elite), Aegir("甲", 3, 0, U), Aegir("乙", 5, 1, R),
            Food("食物", 2, 2), Food("范围外", 0, 1)]);

        Assert.Empty(r.Marks);
        Assert.Equal(layers, r.Layers.Deploy);
    }

    [Theory]
    [InlineData(false, 20)] // 12 人 × 2 = 24，截到 20
    [InlineData(true, 40)]  // 12 人 × 4 = 48，截到 40
    public void Resolve_Skadi2StopsAtHerBattleCap(bool elite, int layers)
    {
        var units = new List<DevourUnit>
        {
            Aegir(AegirTraits.Skadi2, 3, 1, D, elite: elite), Aegir("甲", 1, 1, L), Aegir("乙", 5, 1, R),
        };
        (int, int)[] rest = [(2, 1), (4, 1), (3, 0), (3, 2), (3, 3), (2, 0), (4, 0), (2, 2), (4, 2)];
        units.AddRange(rest.Select((c, i) => Food($"食物{i}", c.Item1, c.Item2)));

        var r = DevourResolver.Resolve(units);

        Assert.Equal(layers, r.Layers.Deploy);
    }

    [Fact]
    public void Resolve_Skadi2CountsRevivesInRangeOnlyWhileSheIsOnTheField()
    {
        // 浊心斯卡蒂在链上第 5 格，自己被标记 4 次；复活顺序：甲 → 浊心 → 水月。
        // 甲复活时她还倒着，不算；她复活时只算她自己；水月复活在她范围内，算。
        var r = DevourResolver.Resolve([
            Aegir("克莱门莎", 0, 0, R), Aegir("乌尔比安", 1, 0, R), Aegir("歌蕾蒂娅", 2, 0, R), Aegir("水月", 3, 0, R),
            Aegir(AegirTraits.Skadi2, 4, 0, R), Aegir("甲", 5, 0, R)]);

        Assert.Equal([new BoardCell(5, 0), new BoardCell(4, 0), new BoardCell(3, 0)], r.Revived);
        Assert.Equal(8, r.Layers.Deploy); // 开战：歌蕾蒂娅、水月、自己、甲，4 × 2
        Assert.Equal(4, r.Layers.Revive);
    }

    // ── 盟约未激活与输入检查 ──

    [Fact]
    public void Resolve_FewerThanThreeDistinctAegir_NoDevourAndNoHpBonus()
    {
        var r = DevourResolver.Resolve([Aegir("甲", 0, 0, R), Aegir("甲", 1, 0, R), Aegir("乙", 2, 0, R, hpBonus: 0.1)]);

        Assert.False(r.CovenantActive);
        Assert.Equal(2, r.DistinctAegir);
        Assert.Empty(r.Marks);
        Assert.All(r.Units, u => Assert.Equal(DevourFate.Alive, u.Fate));
        Assert.Equal(3300, Get(r, "乙").Hp, 6);
        Assert.Equal(0, r.Layers.Total);
    }

    [Fact]
    public void Resolve_TwoUnitsOnOneCell_Throws()
    {
        Assert.Throws<ArgumentException>(() => DevourResolver.Resolve([Aegir("甲", 0, 0, R), Food("食物", 0, 0)]));
    }
}
