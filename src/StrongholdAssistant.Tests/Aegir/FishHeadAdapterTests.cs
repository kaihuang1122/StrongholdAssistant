using ASPAssistant.Core.Aegir;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Placement;
using StrongholdAssistant.Host;
using EnemyRoute = ASPAssistant.Core.Placement.EnemyRoute;
using RoutePoint = ASPAssistant.Core.Placement.RoutePoint;

namespace StrongholdAssistant.Tests;

public class FishHeadAdapterTests
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "data");
    private static readonly Lazy<FishHeadAdapter> Adapter = new(() => FishHeadAdapter.LoadAsync(Data).GetAwaiter().GetResult());

    private static PlacementUnit Board(string name, int col, int row, string status = "sure", bool? elite = false) =>
        new("board", col, row, name, status, elite);
    private static PlacementUnit Bench(string name, int col, bool? elite = false) => new("bench", col, 0, name, "sure", elite);

    // m01 第 6 回合：场上 4 名阿戈尔与能天使，整备区 2 名阿戈尔与推进之王，还有一格认不出。
    private static PlacementField Field() => new("m01", "2026-11-30T10:00:00Z",
    [
        Board("乌尔比安", 0, 0), Board("斯卡蒂", 3, 1), Board("水月", 5, 3), Board("幽灵鲨", 0, 2), Board("能天使", 4, 2),
        new("board", 1, 3, null, "unknown"),
        Bench("歌蕾蒂娅", 2), Bench("浊心斯卡蒂", 5), Bench("推进之王", 7),
    ]);

    private static FishHeadInput Input(FishHeadOptions? options = null, PlacementLayers[]? bar = null, PlacementField? field = null) =>
        new(field ?? Field(), 6, null, false, null, bar, null, options ?? new());

    [Fact]
    public void Load_RulesInTheDataMatchTheCalculator()
    {
        Assert.False(Adapter.Value.RulesChanged);
    }

    [Fact]
    public void Compute_SingleFish_MovesOnlyAegirAndOneFoodAndKeepsTheBoardCount()
    {
        var result = Adapter.Value.Compute(Input());

        Assert.NotEmpty(result.Plans);
        var plan = result.Plans[0];
        var field = Field();
        var chain = plan.Moves.Where(m => m.Role != "bench").ToList();
        Assert.Equal("fish", chain[0].Role);
        Assert.All(chain, m => Assert.Equal("board", m.To.Zone));
        Assert.All(chain.Where(m => m.Role != "food"), m => Assert.Contains(m.Operator, new[] { "乌尔比安", "斯卡蒂", "水月", "幽灵鲨", "歌蕾蒂娅", "浊心斯卡蒂" }));
        Assert.True(chain.Count(m => m.Role == "food") <= 1);
        // 每个人都从场上快照里他原本的格子出发；认不出的那格不动。
        Assert.All(plan.Moves, m => Assert.Contains(field.Units, u => u.Operator == m.Operator && u.Cell == m.From));
        Assert.DoesNotContain(plan.Moves, m => m.From == new FieldCell("board", 1, 3));
        // 不超过现在的上场人数：场上 6 格（含认不出的那格）。
        int staying = field.Units.Count(u => u.Zone == "board" && !plan.Moves.Any(m => m.From == u.Cell));
        Assert.True(staying + chain.Count <= 6, $"挪完场上 {staying + chain.Count} 人");
        Assert.Equal(plan.Units.Length, chain.Count);
        Assert.Contains(result.Assumptions, a => a.Contains("0 练度"));
        Assert.Contains(result.Assumptions, a => a.Contains("1 格认不出"));
        Assert.Contains(result.Assumptions, a => a.Contains("阿戈尔层数没读到"));
    }

    [Fact]
    public void Compute_EatsNoOneUnlessThePlayerPicksTheFood()
    {
        // 2026-12-01：放着的非阿戈尔多半有用（例如奶），默认不吃；指定了才把那一名放到最前端。
        var none = Adapter.Value.Compute(Input());
        var picked = Adapter.Value.Compute(Input(new FishHeadOptions { Food = "推进之王" }));

        Assert.All(none.Plans, p => Assert.DoesNotContain(p.Moves, m => m.Role == "food"));
        Assert.All(picked.Plans, p => Assert.Equal("推进之王", Assert.Single(p.Moves, m => m.Role == "food").Operator));
    }

    // 整备区多一名安哲拉，看自动终端怎么跟着「当回合」有没有空中敌人走。
    private static PlacementField WithAglina() => Field() with { Units = [.. Field().Units, Bench(AegirTraits.Aglina, 9)] };

    [Fact]
    public void Compute_AutoTerminalFollowsThisRoundsFlyers()
    {
        var fly = Adapter.Value.Compute(Input(field: WithAglina()) with { Flying = true });
        var ground = Adapter.Value.Compute(Input(field: WithAglina()) with { Flying = false });
        var unsure = Adapter.Value.Compute(Input(field: WithAglina()));

        Assert.Equal(AegirTraits.Aglina, fly.Plans[0].Moves[0].Operator);
        Assert.Contains(fly.Notes, n => n.Contains("空中敌人"));
        Assert.NotEqual(AegirTraits.Aglina, ground.Plans[0].Moves[0].Operator);
        Assert.DoesNotContain(ground.Notes, n => n.Contains("空中"));
        Assert.NotEqual(AegirTraits.Aglina, unsure.Plans[0].Moves[0].Operator);
        Assert.Contains(unsure.Notes, n => n.Contains("还不确定"));
    }

    [Fact]
    public void Compute_SkadiTheCorruptingHeartIsNeverTheAutomaticFish()
    {
        // 2026-12-07：浊心斯卡蒂是吟游者，不攻击。她的每秒攻击次数比斯卡蒂、歌蕾蒂娅、乌尔比安都高，仍不挑她当大鱼，但留在链上。
        var field = new PlacementField("m01", "2026-12-07T10:00:00Z",
        [
            Board(AegirTraits.Skadi2, 0, 0), Board(AegirTraits.Skadi, 3, 1), Board("歌蕾蒂娅", 5, 3), Board("乌尔比安", 0, 2),
        ]);
        foreach (var goal in new[] { "single", "multi", "layers" })
        {
            var result = Adapter.Value.Compute(Input(new FishHeadOptions { Goal = goal, FishCount = 2 }, field: field));

            Assert.NotEmpty(result.Plans);
            Assert.All(result.Plans, p => Assert.DoesNotContain(p.Moves, m => m.Role == "fish" && m.Operator == AegirTraits.Skadi2));
            Assert.Contains(result.Plans[0].Moves, m => m.Operator == AegirTraits.Skadi2 && m.Role != "bench");
        }
        var pinned = Adapter.Value.Compute(Input(new FishHeadOptions { Pinned = AegirTraits.Skadi2 }, field: field));
        Assert.Equal(AegirTraits.Skadi2, pinned.Plans[0].Moves[0].Operator);
    }

    [Fact]
    public void Compute_MarksTheBadFloorsAndKeepsTheFishOffThem()
    {
        // m04 沙漠（红地板）：(3,1)、(3,2) 是活性源石。
        var field = new PlacementField("m04", "2026-12-01T10:00:00Z",
        [
            Board("乌尔比安", 0, 1), Board("斯卡蒂", 1, 1), Board("幽灵鲨", 2, 1), Board("水月", 4, 1),
            Bench("歌蕾蒂娅", 2), Bench("浊心斯卡蒂", 5),
        ]);
        var result = Adapter.Value.Compute(Input(field: field));

        Assert.Equal(new[] { new FieldCell("board", 3, 1), new FieldCell("board", 3, 2) }, result.Hazards.Select(h => h.Cell));
        Assert.All(result.Hazards, h => Assert.Equal("infection", h.Kind));
        Assert.NotEmpty(result.Plans);
        Assert.All(result.Plans, p => Assert.DoesNotContain(result.Hazards, h => h.Cell == p.Moves.First(m => m.Role == "fish").To));
    }

    [Fact]
    public void Compute_ReadsTheAegirLayersFromTheCovenantBar()
    {
        var result = Adapter.Value.Compute(Input(bar: [new PlacementLayers("egir", 40)]));

        Assert.DoesNotContain(result.Assumptions, a => a.Contains("阿戈尔层数没读到"));
        Assert.NotEmpty(result.Plans);
    }

    [Fact]
    public void Compute_MultiFish_HasTheRequestedNumberOfFish()
    {
        var result = Adapter.Value.Compute(Input(new FishHeadOptions { Goal = "multi", FishCount = 2 }));

        Assert.NotEmpty(result.Plans);
        Assert.Equal(2, result.Plans[0].Moves.Count(m => m.Role == "fish"));
        Assert.Equal("multi", result.Goal);
    }

    [Fact]
    public void Compute_WithoutBench_UsesOnlyTheBoardAegir()
    {
        var result = Adapter.Value.Compute(Input(new FishHeadOptions { IncludeBench = false }));

        Assert.All(result.Plans[0].Moves.Where(m => m.Role is "fish" or "link" or "front"), m => Assert.Equal("board", m.From.Zone));
    }

    [Fact]
    public void Compute_UnknownMap_ExplainsInsteadOfCrashing()
    {
        // 2026-12-08 实测：游戏更新后棋盘识别对不上，人认得出、地图认不出；请玩家在卡片的「地图」选。
        var result = Adapter.Value.Compute(Input(field: Field() with { MapId = null }));

        Assert.Empty(result.Plans);
        Assert.Contains(result.Notes, n => n.Contains("认不出这是哪张地图") && n.Contains("「地图」"));
        Assert.Null(result.MapId);
        Assert.Null(result.Cells);
    }

    [Fact]
    public void Compute_ReportsTheMapItUsedWithItsCells()
    {
        var result = Adapter.Value.Compute(Input());

        Assert.Equal("m01", result.MapId);
        Assert.NotNull(result.Cells);
        Assert.False(result.MapPicked);
        Assert.True(Adapter.Value.KnowsMap("m06"));
        Assert.False(Adapter.Value.KnowsMap("m99"));
    }

    [Fact]
    public void GroundRoutes_FollowTheWalkingSegmentsAndWeightBossesAsFour()
    {
        RoutePoint P(double c, double r) => new(c + 0.5, r + 0.5);
        var round = new RoundRoutes("m01", 6, "06", null,
        [
            new EnemyRoute("walk", false, false, 3, [[P(7, 0), P(5, 0), P(5, 2)]], null, false),
            new EnemyRoute("walk", true, false, 1, [[P(7, 3), P(6, 3)]], null, false),
            new EnemyRoute("fly", false, false, 5, [[P(7, 1), P(0, 1)]], null, false),
        ], []);

        var routes = FishHeadAdapter.GroundRoutes(round);

        Assert.Equal(2, routes.Count);
        Assert.Equal(new[] { new BoardCell(7, 0), new BoardCell(6, 0), new BoardCell(5, 0), new BoardCell(5, 1), new BoardCell(5, 2) },
            routes[0].Cells);
        Assert.Equal(3, routes[0].Weight);
        Assert.Equal(4, routes[1].Weight);
    }

    [Fact]
    public void Settings_FishOptionsAndHotkeyRoundTripAndAreValidated()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "settings.json");
            File.WriteAllText(path, "{}");
            var store = new HostSettingsStore(path);
            var old = store.LoadSettings();
            Assert.Equal("Alt+G", old.FishHotkey);
            Assert.Equal("single", old.Fish.Goal);

            Assert.Equal("", old.Fish.Food);
            store.SaveSettings(old with { FishHotkey = "Ctrl+G", Fish = new() { Goal = "multi", FishCount = 3, MaxAegir = 6, IncludeBench = false, Pinned = "水月", Food = "推进之王" } });
            var loaded = store.LoadSettings();
            Assert.Equal("Ctrl+G", loaded.FishHotkey);
            Assert.Equal(new FishHeadOptions { Goal = "multi", FishCount = 3, MaxAegir = 6, IncludeBench = false, Pinned = "水月", Food = "推进之王" }, loaded.Fish);

            Assert.Throws<ArgumentException>(() => store.SaveSettings(old with { Fish = new() { Goal = "nope" } }));
            Assert.Throws<ArgumentException>(() => store.SaveSettings(old with { Fish = new() { FishCount = 4 } }));
        }
        finally { Directory.Delete(directory, true); }
    }
}
