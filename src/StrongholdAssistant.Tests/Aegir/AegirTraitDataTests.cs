using System.Text.Json;
using System.Text.RegularExpressions;
using ASPAssistant.Core.Aegir;

namespace StrongholdAssistant.Tests;

/// <summary>对照 data/ 里的原文，确认 <see cref="AegirTraits"/> 抄的数值没有过期；赛季数据更新后由这里报错。</summary>
public class AegirTraitDataTests
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "data");

    private static JsonDocument Load(string file) => JsonDocument.Parse(File.ReadAllText(Path.Combine(Data, file)));

    [Fact]
    public void Covenant_ActivationCountMatchesCovenantsJson()
    {
        using var doc = Load("covenants.json");
        var aegir = doc.RootElement.GetProperty("covenants").EnumerateArray()
            .Single(c => c.GetProperty("name").GetString() == AegirTraits.Covenant);

        Assert.Equal(AegirTraits.ActivateCount, aegir.GetProperty("activateCount").GetInt32());
    }

    [Fact]
    public void Covenant_EffectTextsMatchTheConstants()
    {
        using var doc = Load("covenant_effects.json");
        var effects = doc.RootElement.GetProperty("covenants").GetProperty(AegirTraits.Covenant).EnumerateArray()
            .Select(e => (Condition: e.GetProperty("condition").GetString()!, Text: e.GetProperty("text").GetString()!))
            .ToList();

        Assert.Contains(effects, e => e.Text.Contains($"生命值+({AegirTraits.HpBasePercent}+1×层数)%"));
        Assert.Contains(effects, e => e.Text.Contains($"吞噬身前一格干员造成{AegirTraits.MarkDamage}点"));
        Assert.Contains(effects, e => e.Condition.Contains($"在场{AegirTraits.ReviveDistinct}名不同【阿戈尔】干员")
            && e.Text.Contains($"前{AegirTraits.ReviveSlots}名【阿戈尔】干员首次被击倒时立刻复活"));
    }

    [Theory]
    [InlineData(AegirTraits.Ghost)]
    [InlineData(AegirTraits.Skadi)]
    [InlineData(AegirTraits.Skadi2)]
    [InlineData(AegirTraits.Aglina)]
    public void Operator_StackTraitMatchesOperatorsJson(string name)
    {
        var stack = name switch
        {
            AegirTraits.Ghost => AegirTraits.GhostDeploy,
            AegirTraits.Skadi => AegirTraits.SkadiDeploy,
            AegirTraits.Skadi2 => AegirTraits.Skadi2Deploy,
            _ => AegirTraits.AglinaKill,
        };
        using var doc = Load("operators.json");
        var op = doc.RootElement.GetProperty("operators").EnumerateArray().Single(o => o.GetProperty("name").GetString() == name);
        var pattern = new Regex(@"层数\+(\d+)（每(?:场战斗|回合)至多叠加(\d+)层）");

        (int Amount, int Cap) Read(string phase)
        {
            var text = op.GetProperty(phase).GetProperty("traits").EnumerateArray()
                .Select(t => t.GetProperty("traitDescription").GetString()!).Single(t => pattern.IsMatch(t));
            var m = pattern.Match(text);
            return (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
        }

        Assert.Equal((stack.Normal, stack.NormalCap), Read("normal"));
        Assert.Equal((stack.Elite, stack.EliteCap), Read("elite"));
    }

    [Theory]
    [InlineData(AegirTraits.Ghost)]
    [InlineData(AegirTraits.Ghost2)]
    [InlineData(AegirTraits.Skadi)]
    [InlineData(AegirTraits.Skadi2)]
    [InlineData(AegirTraits.Aglina)]
    public void Operator_NamedConstantsAreAegirOperators(string name)
    {
        using var doc = Load("operators.json");
        var op = doc.RootElement.GetProperty("operators").EnumerateArray().Single(o => o.GetProperty("name").GetString() == name);

        Assert.Contains(op.GetProperty("coreCovenants").EnumerateArray(), c => c.GetString() == AegirTraits.Covenant);
    }

    [Fact]
    public void Skadi2_RangeIsTheRadiusTwoDiamondInBothStates()
    {
        using var doc = Load("operator_profiles.json");
        var profile = doc.RootElement.GetProperty("operators").GetProperty(AegirTraits.Skadi2);
        var ranges = doc.RootElement.GetProperty("ranges");
        var diamond = (from f in Enumerable.Range(-2, 5)
                       from s in Enumerable.Range(-2, 5)
                       where Math.Abs(f) + Math.Abs(s) <= AegirTraits.Skadi2Reach
                       select (f, s)).ToHashSet();

        foreach (var state in new[] { "normalRange", "eliteRange" })
        {
            var id = profile.GetProperty(state).GetProperty("base").GetString()!;
            var cells = ranges.GetProperty(id).EnumerateArray().Select(c => (c[0].GetInt32(), c[1].GetInt32())).ToHashSet();
            Assert.True(diamond.SetEquals(cells), $"{state} = {id}");
        }
    }
}
