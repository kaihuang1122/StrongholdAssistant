<script lang="ts">
  import { slide } from 'svelte/transition'
  import { cubicOut } from 'svelte/easing'
  import { app } from '../lib/state.svelte'
  import { field } from '../lib/field.svelte'
  import { fish } from '../lib/fish.svelte'
  import { asset } from '../lib/assets'
  import type { FieldCell, FishGoal, FishHeadMove } from '../lib/api'
  import SectionHeader from './SectionHeader.svelte'
  import Icon from './Icon.svelte'

  // 鱼头计算器卡片（2026-11-30）：前 3 名阿戈尔吞噬摆法、每人开战结算、叠层细项与提醒。
  // 只排阿戈尔，与站位推荐独立；目标与选项切换后只重算，不重新认场
  const open = $derived(!app.folded['match.fish'])
  const sl = { duration: 200, easing: cubicOut }
  const r = $derived(fish.result)
  const plan = $derived(r && r.plans.length ? r.plans[Math.min(fish.page, r.plans.length - 1)] : null)
  /** 结果不是依据当前场上算的（之后又认过场、挪过人） */
  const stale = $derived(!!r && !!field.state && r.basedOn !== field.state.updatedAt)
  const opts = $derived(fish.options)
  const keyTip = $derived(app.settings.fishHotkey ? `（${app.settings.fishHotkey}）` : '')
  const aegir = $derived(app.catalog.operators.filter((o) => o.core.includes('egir')).map((o) => o.name))
  /** 食物候选：现在场上与整备区的非阿戈尔（不指定就不吃任何人）；已选的人不在场上也留在选单里 */
  const foods = $derived.by(() => {
    const isAegir = new Set(aegir)
    const names = (field.state?.units ?? []).map((u) => u.operator).filter((n): n is string => !!n && !isAegir.has(n))
    if (opts.food) names.push(opts.food)
    return [...new Set(names)]
  })
  const HAZARD = { infection: '活性源石：站着的干员持续掉血', mire: '沼泽：干员攻速逐渐下降' } as const
  const hazardAt = (c: FieldCell) => r?.hazards?.find((h) => same(h.cell, c))?.kind ?? null
  /** 小棋盘的格子字符：用这次算的地图（玩家手动选的也有），旧结果没有时用识别出的棋盘 */
  const cells = $derived(r?.cells ?? field.board?.cells ?? null)
  const terrainAt = (col: number, row: number) => cells?.[row]?.[col + 2] ?? null
  // 地图（2026-12-08 实测：游戏更新后棋盘识别对不上）：认不出地图、或这一局手动选过时才出现，只用在这一局
  const maps = $derived(app.catalog.maps ?? [])
  const mapName = (id: string) => maps.find((m) => m.id === id)?.name ?? id
  const showMap = $derived((!!r && (!r.mapId || !!r.mapPicked)) || (!!field.state && !field.state.mapId))
  const autoMap = $derived(field.state?.mapId ? `自动（${mapName(field.state.mapId)}）` : '自动（认不出）')

  const GOALS: { id: FishGoal; label: string; tip: string }[] = [
    { id: 'single', label: '单大鱼', tip: '一条链，鱼头吃掉所有人；鱼头挑每秒攻击次数最高的人（浊心斯卡蒂不攻击，不挑她）' },
    { id: 'multi', label: '多大鱼', tip: '回路加 2～3 个终端，或链头前接几个鱼头；每条大鱼各吃一整串' },
    { id: 'layers', label: '层数优先', tip: '本回合开战叠层最多' },
  ]
  const ARROW = { right: '→', down: '↓', left: '←', up: '↑' } as const
  const FATE = { alive: '撑住', substitute: '替身', knockedOut: '倒下', revived: '复活' } as const
  const COLS = [0, 1, 2, 3, 4, 5, 6]
  const ROWS = [0, 1, 2, 3]

  const chain = $derived(plan ? plan.moves.filter((m) => m.role !== 'bench') : [])
  const toBench = $derived(plan ? plan.moves.filter((m) => m.role === 'bench') : [])
  const food = $derived(chain.find((m) => m.role === 'food') ?? null)
  const same = (a: FieldCell, b: FieldCell) => a.zone === b.zone && a.col === b.col && a.row === b.row
  const target = (c: FieldCell) => chain.find((m) => same(m.to, c))
  /** 场上现在站着、这个摆法里不挪的人（画成淡色） */
  const stays = (c: FieldCell) =>
    !target(c) && !!field.state?.units.some((u) => same(u, c)) && !(plan?.moves.some((m) => same(m.from, c)) ?? false)
  const keep = (c: FieldCell) => !!plan?.keepEmpty && same(plan.keepEmpty, c)
  const from = (m: FishHeadMove) => (m.from.zone === 'bench' ? `整备区第 ${m.from.col} 格` : same(m.from, m.to) ? '原地' : '场上')
  const fishLabel = $derived(r?.goal === 'multi' ? `大鱼攻击合计（${r.fishCount} 条）` : '鱼头攻击')
</script>

<section>
  <SectionHeader title="鱼头" en="AEGIR" ontoggle={() => app.toggleFold('match.fish')} folded={!open} tag={stale ? '场上变了' : undefined} tagTone="warn">
    {#snippet right()}
      <button
        class="calc"
        class:busy={fish.busy}
        disabled={fish.busy}
        onclick={() => fish.compute(true)}
        title="认一次场上，再算阿戈尔的摆法（不动站位推荐）{keyTip}"
      ><Icon name="scan" size={13} />{fish.busy ? '计算中' : '计算'}</button>
    {/snippet}
  </SectionHeader>
  {#if open}
    <div class="fh" transition:slide={sl}>
      <p class="lead">只排阿戈尔，与站位推荐独立。</p>
      <div class="opts">
        <span class="seg">
          {#each GOALS as g (g.id)}
            <button class:on={opts.goal === g.id} title={g.tip} onclick={() => fish.set({ goal: g.id })}>{g.label}</button>
          {/each}
        </span>
        {#if opts.goal === 'multi'}
          <span class="seg" title="多大鱼的终端数">
            {#each [2, 3] as n (n)}
              <button class:on={opts.fishCount === n} onclick={() => fish.set({ fishCount: n })}>{n} 条</button>
            {/each}
          </span>
        {/if}
        <label class="chk" title="整备区的阿戈尔也列入候选；只换阿戈尔，上场人数不变">
          <input type="checkbox" checked={opts.includeBench} onchange={(e) => fish.set({ includeBench: e.currentTarget.checked })} />含整备区
        </label>
        <label class="sel" title="本次最多用几名阿戈尔（其余位置留给别的盟约）">
          最多
          <select value={opts.maxAegir} onchange={(e) => fish.set({ maxAegir: Number(e.currentTarget.value) })}>
            {#each [3, 4, 5, 6, 7, 8] as n (n)}<option value={n}>{n}</option>{/each}
          </select>
          名
        </label>
        <label class="sel" title="指定终端：单大鱼时就是鱼头，多大鱼时占一个终端；不检查射程">
          终端
          <select value={opts.pinned} onchange={(e) => fish.set({ pinned: e.currentTarget.value })}>
            <option value="auto">自动（当回合有空中怪用安哲拉）</option>
            <option value="">不指定</option>
            {#each aegir as name (name)}<option value={name}>{name}</option>{/each}
          </select>
        </label>
        <label class="sel" title="食物：指定一名非阿戈尔放到链的最前端被吃掉（多吃到他的攻击与阻挡）；不指定就不吃任何人">
          食物
          <select value={opts.food} onchange={(e) => fish.set({ food: e.currentTarget.value })}>
            <option value="">不吃</option>
            {#each foods as name (name)}<option value={name}>{name}</option>{/each}
          </select>
        </label>
        {#if showMap}
          <label class="sel" title="棋盘认不出是哪张地图时，在这里选这一局的地图；换一局会改回自动">
            地图
            <select value={r?.mapPicked ? (r.mapId ?? '') : ''} onchange={(e) => fish.setMap(e.currentTarget.value)}>
              <option value="">{autoMap}</option>
              {#each maps as m (m.id)}<option value={m.id}>{m.name}</option>{/each}
            </select>
          </label>
        {/if}
      </div>

      {#if !r}
        <p class="empty">休整期在棋盘画面点「计算」{app.settings.fishHotkey ? `或按 ${app.settings.fishHotkey}` : ''}，先认一次场上，再算阿戈尔怎么摆、朝哪边。</p>
      {:else}
        {#each r.notes as n (n)}<p class="note">{n}</p>{/each}
        {#if plan}
          {#if r.plans.length > 1}
            <div class="pages">
              {#each r.plans as p, i (i)}
                <button class:on={fish.page === i} onclick={() => (fish.page = i)}>第 {i + 1} 名<small>{p.score.layers} 层</small></button>
              {/each}
            </div>
          {/if}
          <div class="sum">
            <span><small>{fishLabel}</small><b>{Math.round(plan.score.fishAtk)}</b></span>
            <span><small>本回合开战叠层</small><b>+{plan.layers.total}</b></span>
            {#if r.goal === 'multi'}<span><small>站得到路线</small><b>{plan.score.routeHits}/{r.fishCount}</b></span>{/if}
          </div>

          <!-- 小棋盘：目标格、朝向与吞噬顺序；淡色是不动的人，虚线框是要空着的格子 -->
          <div class="grid">
            {#each ROWS as row (row)}
              {#each COLS as col (col)}
                {@const c = { zone: 'board' as const, col, row }}
                {@const m = target(c)}
                {@const t = terrainAt(col, row)}
                {@const hz = hazardAt(c)}
                <div
                  class="tile {hz ?? ''}"
                  class:edge={t !== null && !'GHT'.includes(t)}
                  class:high={t === 'H'}
                  class:keep={keep(c)}
                  class:stay={stays(c)}
                  title={hz ? HAZARD[hz] : undefined}
                >
                  {#if m}
                    <span class="unit" class:fish={m.role === 'fish'} class:food={m.role === 'food'} title="{m.operator}（{from(m)}）">
                      <img src={asset.operator(m.operator)} alt="" />
                      <i class="ord">{chain.indexOf(m)}</i>
                      {#if m.facing && m.role !== 'food'}<i class="dir">{ARROW[m.facing]}</i>{/if}
                    </span>
                  {:else if keep(c)}
                    <span class="hold">空</span>
                  {/if}
                </div>
              {/each}
            {/each}
          </div>
          {#if r.hazards?.length}
            <p class="legend">
              {#if r.hazards.some((h) => h.kind === 'infection')}<span class="sw infection"></span>活性源石{/if}
              {#if r.hazards.some((h) => h.kind === 'mire')}<span class="sw mire"></span>沼泽{/if}
              ：大鱼不站，开战后还站着的人尽量不站
            </p>
          {/if}

          <ul class="units">
            {#each plan.units as u, i (u.operator + i)}
              <li class:fish={u.role === 'fish'}>
                <img src={asset.operator(u.operator)} alt="" />
                <span class="nm">{u.operator}{#if u.role === 'fish'}<em>大鱼</em>{:else if u.role === 'food'}<em class="bad">食物</em>{/if}</span>
                <span class="v" title="开战吞噬后的攻击（局外 0 练度）">{Math.round(u.atk)}{#if u.atkGain}<small>+{Math.round(u.atkGain)}</small>{/if}</span>
                <span class="v" title="阻挡">挡 {u.block}</span>
                <span class="v" title="被标记次数：开战挨一下 5000 × 次数的物理伤害（扣一次防御）">{u.marked ? `×${u.marked}` : '—'}</span>
                <span class="fate {u.fate}">{FATE[u.fate]}</span>
              </li>
            {/each}
          </ul>

          <p class="layers">
            吞噬 {plan.layers.devour} · 部署 {plan.layers.deploy}{#if plan.layers.kills} · 击倒 {plan.layers.kills}{/if}{#if plan.layers.sacrifice} · 崇高牺牲 {plan.layers.sacrifice}{/if}{#if plan.layers.revive} · 复活 {plan.layers.revive}{/if}
          </p>
          {#if food}<p class="warn">「{food.operator}」放到链的最前端当食物，会被吃掉。</p>{/if}
          {#if plan.keepEmpty}<p class="warn">虚线框那格要空着，放了人会被吃掉。</p>{/if}
          {#if toBench.length}<p class="tip">放回整备区：{toBench.map((m) => m.operator).join('、')}</p>{/if}
        {/if}
        {#if r.assumptions.length}
          <details class="assume">
            <summary>这次的假设（{r.assumptions.length}）</summary>
            <ul>{#each r.assumptions as a (a)}<li>{a}</li>{/each}</ul>
          </details>
        {/if}
      {/if}
    </div>
  {/if}
</section>

<style>
  .fh {
    display: flex;
    flex-direction: column;
    gap: 8px;
    padding-top: 8px;
    font-size: var(--fs-sm);
    color: var(--fg-2);
  }
  .lead,
  .empty,
  .layers,
  .tip {
    margin: 0;
    color: var(--fg-3);
  }
  .lead {
    font-size: var(--fs-xs);
  }
  .calc {
    display: flex;
    align-items: center;
    gap: 4px;
    padding: 2px 6px;
    font-size: var(--fs-sm);
    color: var(--mint);
    box-shadow: inset 0 0 0 1px rgb(var(--mint-rgb) / 0.45);
  }
  .calc:hover:not(:disabled) {
    background: var(--mint-tint);
  }
  .calc.busy {
    cursor: default;
    animation: calc-pulse 1.2s ease-in-out infinite;
  }
  @keyframes calc-pulse {
    50% {
      opacity: 0.4;
    }
  }
  .opts {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 6px 10px;
  }
  .seg {
    display: inline-flex;
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .seg button {
    padding: 1px 8px;
    font-size: var(--fs-xs);
    color: var(--fg-3);
  }
  .seg button.on {
    background: var(--mint-tint);
    color: var(--mint);
    box-shadow: inset 0 0 0 1px rgb(var(--mint-rgb) / 0.5);
  }
  .chk,
  .sel {
    display: inline-flex;
    align-items: center;
    gap: 4px;
    font-size: var(--fs-xs);
    color: var(--fg-3);
  }
  .sel select {
    font-size: var(--fs-xs);
    background: var(--bg-2);
    color: var(--fg-1);
    border: 1px solid var(--line);
  }
  .note,
  .warn {
    margin: 0;
    padding: 5px 8px;
    background: rgb(var(--gold-rgb) / 0.1);
    box-shadow: inset var(--edge) 0 0 var(--gold);
    color: var(--fg-2);
  }
  .pages {
    display: flex;
    gap: 4px;
  }
  .pages button {
    display: flex;
    align-items: baseline;
    gap: 4px;
    padding: 2px 8px;
    font-size: var(--fs-xs);
    color: var(--fg-3);
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .pages button.on {
    color: var(--mint);
    background: var(--mint-tint);
  }
  .pages small {
    color: var(--fg-4);
  }
  .sum {
    display: flex;
    gap: 14px;
  }
  .sum span {
    display: flex;
    flex-direction: column;
  }
  .sum small {
    font-size: var(--fs-2xs);
    color: var(--fg-4);
  }
  .sum b {
    font-size: var(--fs-lg);
    color: var(--fg-1);
  }
  .grid {
    --c: 38px;
    display: grid;
    grid-template-columns: repeat(7, var(--c));
    grid-auto-rows: var(--c);
    justify-content: center;
    box-shadow: 0 0 0 1px var(--line);
    background: var(--bg-1);
    align-self: center;
  }
  .tile {
    position: relative;
    display: grid;
    place-items: center;
    background: var(--bg-0);
    box-shadow: inset 0 0 0 1px rgb(var(--hl-rgb) / 0.04);
  }
  .tile.edge {
    background: var(--bg-4) var(--hatch);
  }
  .tile.high::after {
    content: '';
    position: absolute;
    top: 2px;
    right: 2px;
    border: 3px solid transparent;
    border-top-color: var(--fg-4);
    border-right-color: var(--fg-4);
  }
  .tile.stay::before {
    content: '';
    width: 40%;
    height: 40%;
    border-radius: 50%;
    background: var(--fg-4);
    opacity: 0.35;
  }
  .tile.keep {
    box-shadow: inset 0 0 0 1px var(--gold);
    background: repeating-linear-gradient(45deg, rgb(var(--gold-rgb) / 0.08) 0 4px, transparent 4px 8px);
  }
  /* 坏地板：活性源石偏红、沼泽偏褐，反向斜线和「要空着」区分 */
  .tile.infection,
  .sw.infection {
    background: repeating-linear-gradient(-45deg, rgb(255 107 107 / 0.22) 0 3px, transparent 3px 7px);
  }
  .tile.mire,
  .sw.mire {
    background: repeating-linear-gradient(-45deg, rgb(176 132 72 / 0.32) 0 3px, transparent 3px 7px);
  }
  .legend {
    margin: 0;
    display: flex;
    align-items: center;
    gap: 4px;
    flex-wrap: wrap;
    font-size: var(--fs-2xs);
    color: var(--fg-3);
  }
  .sw {
    display: inline-block;
    width: 10px;
    height: 10px;
    margin-left: 4px;
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .hold {
    font-size: var(--fs-2xs);
    color: var(--gold);
  }
  .unit {
    position: relative;
    width: 86%;
    height: 86%;
    border-radius: var(--r-1);
    box-shadow: 0 0 0 1px var(--line);
    overflow: visible;
  }
  .unit img {
    width: 100%;
    height: 100%;
    object-fit: cover;
    border-radius: var(--r-1);
  }
  .unit.fish {
    box-shadow: 0 0 0 2px var(--gold);
  }
  .unit.food {
    box-shadow: 0 0 0 2px var(--red-fg-hi, #ff6b6b);
    opacity: 0.8;
  }
  .ord,
  .dir {
    position: absolute;
    font-style: normal;
    font-size: var(--fs-2xs);
    line-height: 1;
    padding: 1px 3px;
    background: rgb(var(--shade-rgb) / 0.75);
    color: var(--fg-1);
  }
  .ord {
    left: -2px;
    top: -2px;
  }
  .dir {
    right: -2px;
    bottom: -2px;
    color: var(--mint);
  }
  .units {
    list-style: none;
    margin: 0;
    padding: 0;
    display: flex;
    flex-direction: column;
    gap: 2px;
  }
  .units li {
    display: grid;
    grid-template-columns: 20px 1fr auto auto 34px 34px;
    align-items: center;
    gap: 6px;
    padding: 2px 4px;
  }
  .units li.fish {
    background: rgb(var(--gold-rgb) / 0.08);
  }
  .units img {
    width: 20px;
    height: 20px;
    border-radius: var(--r-1);
  }
  .nm {
    min-width: 0;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
    color: var(--fg-1);
  }
  .nm em {
    margin-left: 4px;
    font-style: normal;
    font-size: var(--fs-2xs);
    color: var(--gold);
  }
  .nm em.bad {
    color: var(--red-fg-hi, #ff6b6b);
  }
  .v {
    font-size: var(--fs-xs);
    color: var(--fg-2);
    text-align: right;
  }
  .v small {
    margin-left: 2px;
    color: var(--mint);
  }
  .fate {
    font-size: var(--fs-2xs);
    text-align: center;
    color: var(--fg-3);
  }
  .fate.knockedOut {
    color: var(--red-fg-hi, #ff6b6b);
  }
  .fate.revived,
  .fate.substitute {
    color: var(--gold);
  }
  .assume summary {
    cursor: pointer;
    font-size: var(--fs-xs);
    color: var(--fg-4);
  }
  .assume ul {
    margin: 4px 0 0;
    padding-left: 16px;
    font-size: var(--fs-xs);
    color: var(--fg-3);
  }
</style>
