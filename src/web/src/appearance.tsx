import { useEffect, useState } from 'react'
import { Palette, Check } from 'lucide-react'
import type { Translate } from './api'
const accents = {
  '.NET': ['#5841ca', '#bcb0ff'],
  Azure: ['#155db6', '#87bfff'],
  Emerald: ['#067351', '#6cdbac'],
  Amber: ['#985300', '#ffc36b'],
  Rose: ['#b92453', '#ff8eae'],
  Pink: ['#a72987', '#f4a3e3'],
  Cyan: ['#036b83', '#69d8f2'],
}
export function Appearance({
  t,
  mode,
  change,
  compact,
  density,
}: {
  t: Translate
  mode: string
  change: (v: string) => void
  compact: boolean
  density: (v: boolean) => void
}) {
  const [accent, set] = useState<keyof typeof accents>(() =>
    Object.hasOwn(accents, localStorage.accent) ? localStorage.accent : '.NET',
  )
  useEffect(() => {
    const root = document.documentElement
    localStorage.accent = accent
    root.dataset.accent = accent
    root.style.setProperty('--accent-light', accents[accent][0])
    root.style.setProperty('--accent-dark', accents[accent][1])
  }, [accent])
  const title = t('外观', 'Appearance')
  return (
    <>
      <button type="button" className="bare" title={title} popoverTarget="appearance">
        <Palette />
      </button>
      <section id="appearance" popover="auto" aria-label={title}>
        <h3>{title}</h3>
        <label>
          {t('主题', 'Theme')}
          <select value={mode} onChange={(e) => change(e.target.value)}>
            {['system', 'light', 'dark'].map((v, i) => (
              <option value={v} key={v}>
                {[t('跟随系统', 'System'), t('浅色', 'Light'), t('深色', 'Dark')][i]}
              </option>
            ))}
          </select>
        </label>
        <label>
          {t('桌面密度', 'Desktop density')}
          <select
            value={compact ? 'compact' : 'standard'}
            onChange={(e) => density(e.target.value === 'compact')}
          >
            <option value="compact">{t('紧凑', 'Compact')}</option>
            <option value="standard">{t('标准', 'Standard')}</option>
          </select>
        </label>
        <h4>
          {t('强调色', 'Accent')} · {accent}
        </h4>
        <div className="row">
          {(Object.keys(accents) as (keyof typeof accents)[]).map((v) => (
            <button
              key={v}
              type="button"
              title={v}
              aria-pressed={accent === v}
              style={{ background: accents[v][0] }}
              onClick={() => set(v)}
            >
              {v === accent && <Check />}
            </button>
          ))}
        </div>
      </section>
    </>
  )
}
