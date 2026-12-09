// 鱼头计算器（2026-11-30）：只排阿戈尔的吞噬摆法（格子与朝向），与站位推荐独立。
// 快捷键或卡片的「计算」先认一次场上再算（不触发站位推荐）；切换目标、选项只用现有场上重算
import { api } from './api'
import { app } from './state.svelte'
import type { FishHeadOptions, FishHeadResult } from './api'

export const FISH_DEFAULTS: FishHeadOptions = { goal: 'single', fishCount: 2, maxAegir: 8, includeBench: true, pinned: 'auto', food: '' }

// 旧宿主没有这个方法时当作没算过，不挡住界面启动
const result0 = await api.fishHead().catch(() => null)

class FishStore {
  result = $state<FishHeadResult | null>(result0)
  busy = $state(false)
  /** 正在看第几名摆法（0 起） */
  page = $state(0)
  options = $derived<FishHeadOptions>({ ...FISH_DEFAULTS, ...(app.settings.fish ?? {}) })

  constructor() {
    api.onFishHead((r) => {
      this.result = r
      this.page = 0
    })
    api.onFishHotkey(() => this.compute(true, true))
  }

  /** recognize：先认一次场上。快捷键触发时人在看游戏，结果用提示条告诉一声。map 见 Api.computeFishHead（不传沿用这一局选过的） */
  async compute(recognize: boolean, byKey = false, map?: string) {
    if (this.busy && recognize) return
    this.busy = true
    try {
      const r = await api.computeFishHead(recognize, map)
      if (!r) return
      this.result = r
      this.page = 0
      if (byKey) app.showToast(r.plans.length ? `鱼头算好了：${r.plans.length} 种摆法` : (r.notes[0] ?? '没有放得下的摆法'), !r.plans.length)
    } catch (e) {
      app.showToast((e as Error).message, true)
    } finally {
      this.busy = false
    }
  }

  /** 棋盘认不出地图时玩家选这一局的地图（'' 改回自动），用现有场上重算；不存进设置，换一局宿主就忘掉 */
  async setMap(map: string) {
    await this.compute(false, false, map)
  }

  /** 改选项：存进设置，有结果时用现有场上重算（不重新认场） */
  async set(patch: Partial<FishHeadOptions>) {
    app.settings.fish = { ...this.options, ...patch }
    await app.saveSettings()
    if (this.result) await this.compute(false)
  }
}

export const fish = new FishStore()
