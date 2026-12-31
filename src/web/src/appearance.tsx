import { Palette } from 'lucide-react'
import type { Translate } from './api'
export const accents = {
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
  const title = t('外观', 'Appearance')
  return (
    <>
      <button type="button" className="bare" title={title} popoverTarget="appearance">
        <Palette />
      </button>
      <div id="appearance" popover="auto" aria-label={title}>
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
      </div>
    </>
  )
}
