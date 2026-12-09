namespace ASPAssistant.Core.Aegir;

/// <summary>
/// 规程季【阿戈尔】盟约与相关干员特性的数值，取自 data/covenants.json、covenant_effects.json 与 operators.json。
/// 数据更新后若对不上，AegirTraitDataTests 会报错。干员常量名沿用游戏内的角色 id。
/// </summary>
public static class AegirTraits
{
    public const string Covenant = "阿戈尔";
    /// <summary>场上不同阿戈尔干员达到这个人数，盟约才激活。</summary>
    public const int ActivateCount = 3;
    /// <summary>在场 6 名不同阿戈尔干员时，前 3 名首次被击倒时立刻复活。</summary>
    public const int ReviveDistinct = 6;
    public const int ReviveSlots = 3;
    /// <summary>每个标记 5000；同一目标的所有标记合并成一下物理伤害，扣一次防御（使用者 2026-12-01 确认）。</summary>
    public const double MarkDamage = 5000;
    /// <summary>物理伤害的保底：至少是攻击的 5%（明日方舟通用规则）。</summary>
    public const double MinDamageRatio = 0.05;
    /// <summary>阿戈尔干员生命 +(35 + 层数)%。</summary>
    public const int HpBasePercent = 35;
    /// <summary>浊心斯卡蒂的攻击范围 x-1：以自身为中心、曼哈顿距离 2 以内（含自身格），四向对称，与朝向无关。</summary>
    public const int Skadi2Reach = 2;
    /// <summary>不攻击的职业分支（只给范围内友军回血）：不会被自动挑成大鱼（使用者 2026-12-07 决定）。阿戈尔里只有浊心斯卡蒂。</summary>
    public const string NonAttackingBranch = "吟游者";

    /// <summary>幽灵鲨（char_143_ghost）。</summary>
    public const string Ghost = "幽灵鲨";
    /// <summary>归溟幽灵鲨（char_1023_ghost2）：受致命伤时换成替身，不算被击倒。</summary>
    public const string Ghost2 = "归溟幽灵鲨";
    /// <summary>斯卡蒂（char_263_skadi）。</summary>
    public const string Skadi = "斯卡蒂";
    /// <summary>浊心斯卡蒂（char_1012_skadi2）。</summary>
    public const string Skadi2 = "浊心斯卡蒂";
    /// <summary>安哲拉（char_291_aglina）。</summary>
    public const string Aglina = "安哲拉";

    /// <summary>被标记 <paramref name="marks"/> 次的人挨的那一下：5000 × 次数合并后扣一次防御，至少 5%。</summary>
    public static double MarkHit(int marks, double def)
    {
        if (marks <= 0) return 0;
        double raw = MarkDamage * marks;
        return Math.Max(raw - def, raw * MinDamageRatio);
    }

    /// <summary>每次叠层与上限（普通 / 精锐）。上限按这一次开战结算内的累计截断。</summary>
    public readonly record struct Stack(int Normal, int Elite, int NormalCap, int EliteCap)
    {
        public int Amount(bool elite) => elite ? Elite : Normal;
        public int Cap(bool elite) => elite ? EliteCap : NormalCap;
    }

    /// <summary>幽灵鲨：部署时 +1 / +2，每回合至多 1 / 2 层（开战部署就用满，复活不再叠）。</summary>
    public static readonly Stack GhostDeploy = new(1, 2, 1, 2);
    /// <summary>斯卡蒂：部署时 +4 / +8，每场战斗至多 8 / 16 层。</summary>
    public static readonly Stack SkadiDeploy = new(4, 8, 8, 16);
    /// <summary>浊心斯卡蒂：攻击范围内每有一名我方干员部署 +2 / +4（含她自己），每场战斗至多 20 / 40 层。</summary>
    public static readonly Stack Skadi2Deploy = new(2, 4, 20, 40);
    /// <summary>安哲拉：每击倒一名敌人或我方干员 +3 / +6，每回合至多 9 / 18 层。</summary>
    public static readonly Stack AglinaKill = new(3, 6, 9, 18);
}
