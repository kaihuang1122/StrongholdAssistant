using System.Text.Json;
using ASPAssistant.Core.Aegir;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Placement;

namespace StrongholdAssistant.Host;

// 鱼头计算器（阿戈尔吞噬摆法）：独立的快捷键与侧栏卡片，只排阿戈尔，不动站位推荐。
public sealed partial class HostApi
{
    private FishHeadAdapter? _fishAdapter;
    private readonly object _fishGate = new();
    private CancellationTokenSource? _fishStop;
    private int _fishGeneration;
    private FishHeadResult? _fishHead;
    // 最近一次手动认场是鱼头计算器发起的：之后在「场上」卡片改名字时重算鱼头，不叫出站位推荐（2026-12-01 实测反馈）。
    private volatile bool _fishFieldMode;
    // 玩家在卡片上选的地图与当时的场上代数：棋盘认不出地图时用（2026-12-08 实测：游戏更新后棋盘识别对不上）；
    // 换了一局（场上重置、代数变了）就失效。用 _fieldGate 保护，和 _fieldGeneration 一致。
    private (string Id, int Generation)? _fishMap;

    public FishHeadResult? FishHead { get { lock (_fishGate) return _fishHead; } }

    /// <summary>这一局玩家选的地图；没选或已经换了一局为 null。</summary>
    internal string? PickedFishMap
    {
        get { lock (_fieldGate) return _fishMap is { } m && m.Generation == _fieldGeneration ? m.Id : null; }
    }

    private void PickFishMap(FishHeadAdapter adapter, string map)
    {
        if (map != "" && !adapter.KnowsMap(map)) throw new ArgumentException("地图无效。");
        lock (_fieldGate) _fishMap = map == "" ? null : (map, _fieldGeneration);
    }

    private async Task InitializeFishHeadAsync(string directory)
    {
        // 计算器的资料读不进来不影响助手其他功能，只在用的时候提示。
        try { _fishAdapter = await FishHeadAdapter.LoadAsync(directory); }
        catch (Exception e) { ASPAssistant.Core.AppLogger.Error("FishHead", $"加载失败：{e}"); }
    }

    public void PublishFishHotkey() => Changed?.Invoke("fishHotkey", null!);

    /// <summary>
    /// 算一次鱼头摆法。<paramref name="recognize"/> 为 true（快捷键、卡片的「计算」）时先认一次场上，且不触发站位推荐；
    /// false（切换目标或选项）时用现有的场上快照重算。再按一次会取消还没算完的那次，被取代的那次返回 null。
    /// </summary>
    /// <param name="map">地图：null 沿用这一局选过的；"" 改回自动（用棋盘识别的结果）；地图 id 为这一局手动指定，优先于识别结果。</param>
    public async Task<FishHeadResult?> ComputeFishHeadAsync(bool recognize, string? map = null)
    {
        var adapter = _fishAdapter ?? throw new ArgumentException("鱼头计算器的资料没有加载成功，重启助手试试。");
        if (map is not null) PickFishMap(adapter, map);
        var field = recognize ? await RecognizeFieldAsync(placement: false) : Field;
        if (field is null) throw new RecognitionException("还没识别过场上，先在休整期按一次鱼头快捷键或「识别」。");
        // 人认出来了、地图没认出来时不报错：计算器回一条提示，卡片上出现「地图」让玩家选。
        var picked = PickedFishMap;
        if (picked is not null) field = field with { MapId = picked };
        CancellationTokenSource stop;
        int generation;
        lock (_fishGate)
        {
            _fishStop?.Cancel();
            _fishStop = stop = new();
            generation = ++_fishGeneration;
        }
        try
        {
            var match = Match;
            var input = FishInput(field, match, Settings.Fish, RoundFlying(field.Round, match));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var result = (await Task.Run(() => adapter.Compute(input, stop.Token), stop.Token)) with { MapPicked = picked is not null };
            lock (_fishGate)
            {
                if (generation != _fishGeneration) return null;
                _fishHead = result;
            }
            LogFishHead(input, result, clock.ElapsedMilliseconds);
            Changed?.Invoke("fishHead", result);
            return result;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return null; }
        finally
        {
            lock (_fishGate)
                if (_fishStop == stop) _fishStop = null;
            stop.Dispose();
        }
    }

    /// <summary>鱼头模式下在「场上」卡片改了名字：用改过的场上重算鱼头（不重新认场），失败只记日志。</summary>
    private async Task RefreshFishHeadAsync()
    {
        try { await ComputeFishHeadAsync(false); }
        catch (Exception e) { ASPAssistant.Core.AppLogger.Info("FishHead", $"改名后重算失败：{e.Message}"); }
    }

    /// <summary>
    /// 当回合有没有空中敌人：本回合的可能怪组（按本局敌人类型筛过），读到本回合敌人名单时只留对得上的怪组。
    /// 留下的怪组全都有空中敌人为 true、全都没有为 false，其余（含没有怪组数据）为 null。判断方式同敌人路线的过滤。
    /// </summary>
    internal bool? RoundFlying(int? round, MatchInfo match)
    {
        if (round is not > 0 || _placementAdapter is null) return null;
        var groups = _placementAdapter.RoundStreams(round.Value, match.Mode?.Id, match.Solo, match.EnemyTypes, match.BossId);
        if (groups.Count == 0) return null;
        if (match.RoundEnemies is { } known && known.Round == round && known.Enemies.Length > 0)
        {
            var matching = groups.Where(s => known.Enemies.All(e => s.Spawns.Any(p => p.Profile.Name == e.Name))).ToArray();
            if (matching.Length > 0)
            {
                // 名单是这回合实际出的怪：直接看名单里有没有会飞的。
                var flying = matching.SelectMany(s => s.Spawns).Where(p => p.Flying).Select(p => p.Profile.Name).ToHashSet();
                return known.Enemies.Any(e => flying.Contains(e.Name));
            }
        }
        if (groups.All(s => s.Spawns.Any(p => p.Flying))) return true;
        if (groups.All(s => !s.Spawns.Any(p => p.Flying))) return false;
        return null;
    }

    // 实测回报用：一行写清这次的输入与最佳摆法，诊断包里看得到。
    private static void LogFishHead(FishHeadInput input, FishHeadResult result, long milliseconds)
    {
        var o = input.Options;
        var best = result.Plans.FirstOrDefault();
        string plan = best is null ? "无" : $"大鱼攻击 {best.Score.FishAtk:0} 叠层 {best.Layers.Total} 站得到路线 {best.Score.RouteHits} 坏地板 {best.Score.Hazard}："
            + string.Join(" ", best.Moves.Where(m => m.Role != "bench").Select(m => $"{m.Operator}@{m.To.Col},{m.To.Row}{m.Facing?[0]}"));
        ASPAssistant.Core.AppLogger.Info("FishHead",
            $"地图 {input.Field.MapId ?? "认不出"}{(result.MapPicked ? "（手动）" : "")} 第 {input.Round} 回合 目标 {o.Goal}/{o.FishCount} 最多 {o.MaxAegir} 含整备区 {o.IncludeBench} 终端 '{o.Pinned}' 食物 '{o.Food}' "
            + $"空中 {input.Flying?.ToString() ?? "不确定"} 场上 {input.Field.Units.Length} 人 层数栏 {string.Join(",", (input.CovenantBar ?? []).Select(c => $"{c.Id}:{c.Layers}"))} "
            + $"→ {result.Plans.Length} 种，{milliseconds} ms；最佳 {plan}；提示 {string.Join(" / ", result.Notes)}");
    }

    internal static FishHeadInput FishInput(FieldState field, MatchInfo match, FishHeadOptions options, bool? flying = null)
    {
        // 场上快照按站位推荐的读法转换，宿主新加的可选字段（状态、精锐、装备）一起带入。
        var snapshot = JsonSerializer.SerializeToElement(field, JsonOptions).Deserialize<PlacementField>(JsonOptions)!;
        return new(snapshot, field.Round, match.Mode?.Id, match.Solo, match.BossId,
            [.. match.CovenantBar.Select(c => new PlacementLayers(c.Id, c.Layers))], match.StrategyId, options) { Flying = flying };
    }
}
