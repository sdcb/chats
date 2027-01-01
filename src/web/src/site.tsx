import { lazy, Suspense, useEffect, useState, type ReactNode, type CSSProperties } from 'react'
import { ArrowRight, Check, Copy, KeyRound, MessageSquareText, Upload } from 'lucide-react'
import { formatMoney, request, type Translate } from './api'
import { IconEditor } from './icon-editor'
import { accents } from './appearance'
const Rich = lazy(() => import('./markdown'))
export const initialSite = {
  brand: 'Chats',
  accent: '.NET',
  title: '',
  subtitle: '',
  description: '',
  baseUrl: '',
  content: '',
  footer: '',
  currency: '$',
  decimals: 6,
  currencyLocked: false,
  decimalsLocked: false,
  iconSvg: '',
  iconBackground: false,
  revision: 0,
}
export type Site = typeof initialSite
const hex = /^#[0-9a-f]{6}$/i
// Keep white button text legible and provide a lighter variant on dark surfaces.
function contrastShade(color: string, dark: boolean) {
  const rgb = [1, 3, 5].map((i) => parseInt(color.slice(i, i + 2), 16))
  for (let i = 0; i <= 100; i++) {
    const channels = rgb.map((v) => Math.round(v + (((dark ? 255 : 0) - v) * i) / 100))
    const [r, g, b] = channels.map((c) => (c <= 10 ? c / 3294.6 : ((c / 255 + 0.055) / 1.055) ** 2.4))
    const luminance = 0.2126 * r + 0.7152 * g + 0.0722 * b
    if (dark ? luminance >= 0.44 : luminance <= 0.18)
      return '#' + channels.map((c) => c.toString(16).padStart(2, '0')).join('')
  }
  return dark ? '#ffffff' : '#000000'
}
export function colors(name: string) {
  const [light, dark] = hex.test(name)
    ? [contrastShade(name, false), contrastShade(name, true)]
    : accents[Object.hasOwn(accents, name) ? (name as keyof typeof accents) : '.NET']
  return { '--accent-light': light, '--accent-dark': dark } as CSSProperties
}
export const iconUrl = (site: Site) => '/api/site/icon.svg?v=' + site.revision
export function Brand({ site, icon }: { site: Site; icon?: string }) {
  const name = site.brand
  return (
    <a className="brand" href="/" title={name}>
      <img src={icon || iconUrl(site)} alt="" />
      <span>{name}</span>
      {name === 'Chats' && <small>v2</small>}
    </a>
  )
}
export function Home({
  site,
  t,
  tools,
  preview = false,
  icon,
  signed = false,
  children,
}: {
  site: Site
  t: Translate
  tools?: ReactNode
  preview?: boolean
  icon?: string
  signed?: boolean
  children?: ReactNode
}) {
  const [copied, copy] = useState(false)
  const url = site.baseUrl || location.origin
  return (
    <div className={'portal' + (preview ? ' preview' : '')} style={colors(site.accent)}>
      <div className="portal-bar">
        <Brand site={site} icon={icon} />
        {tools}
        <a className="portal-link" href="/overview">
          {signed ? t('控制台', 'Console') : t('登录', 'Sign in')} <ArrowRight />
        </a>
      </div>
      <div className="portal-inner">
        {children ?? (
          <>
            <div className="hero">
              <h1>
                {site.title || site.brand}
                <span>{site.subtitle || t('模型网关', 'AI Gateway')}</span>
              </h1>
              <p>
                {site.description ||
                  t(
                    '将客户端的 Base URL 设置为以下地址，即可访问已授权的模型。',
                    'Use this base URL in your client to access your models.',
                  )}
              </p>
              <div className="endpoint">
                <input aria-label="Base URL" readOnly value={url} onClick={(e) => e.currentTarget.select()} />
                <button
                  title={t('复制地址', 'Copy URL')}
                  onClick={async () => {
                    try {
                      await navigator.clipboard.writeText(url)
                      copy(true)
                      setTimeout(() => copy(false), 1800)
                    } catch {
                      const input = document.querySelector<HTMLInputElement>('.endpoint input')
                      input?.select()
                    }
                  }}
                >
                  {copied ? <Check /> : <Copy />}
                </button>
              </div>
              <div className="hero-actions">
                <a className="primary" href="/keys">
                  <KeyRound />
                  {t('获取 API 密钥', 'Get API key')}
                </a>
                <a href="/playground">
                  <MessageSquareText />
                  Playground
                </a>
              </div>
            </div>
            {site.content && (
              <div className="site-copy">
                <Suspense fallback="…">
                  <Rich text={site.content} />
                </Suspense>
              </div>
            )}
          </>
        )}
        <div className="portal-foot">{site.footer || site.brand}</div>
      </div>
    </div>
  )
}
export function SiteEditor({ t, publish }: { site: Site; t: Translate; publish: (s: Site) => void }) {
  const [settings, setSettings] = useState<Site>()
  const [error, fail] = useState('')
  useEffect(() => {
    const controller = new AbortController()
    request('site/editor', undefined, controller.signal)
      .then((response) => response.json())
      .then((data) =>
        setSettings({ ...data, iconSvg: data.iconSvg ?? '', iconBackground: data.iconBackground ?? false }),
      )
      .catch((e) => {
        if (!controller.signal.aborted) fail(e.message)
      })
    return () => controller.abort()
  }, [])
  if (!settings) return <p role="status">{error || t('加载中…', 'Loading…')}</p>
  return (
    <Editor
      site={settings}
      t={t}
      publish={(next) => {
        setSettings(next)
        publish(next)
      }}
    />
  )
}
function Editor({ site, t, publish }: { site: Site; t: Translate; publish: (s: Site) => void }) {
  // Preserve existing preference IDs and exported site JSON across languages.
  const names: Record<keyof typeof accents, string> = {
    '.NET': t('鸢尾紫', 'Iris'),
    Azure: t('钴蓝', 'Cobalt'),
    Emerald: t('翡翠绿', 'Emerald'),
    Amber: t('琥珀橙', 'Amber'),
    Rose: t('玫瑰红', 'Rose'),
    Pink: t('樱花粉', 'Pink'),
    Cyan: t('湖青', 'Cyan'),
  }
  const accentLabel = (value: string) => names[value as keyof typeof accents] ?? value
  const [icon, preview] = useState(iconUrl(site))
  const [draft, set] = useState(site),
    [error, fail] = useState(''),
    [busy, wait] = useState(false),
    [saved, done] = useState(false)
  function update(changes: Partial<Site>) {
    set((old) => ({ ...old, ...changes }))
    done(false)
    fail('')
  }
  async function load(file: File) {
    try {
      const imported = JSON.parse(await file.text())
      const obj = {
        ...imported,
        currency: site.currencyLocked ? site.currency : (imported.currency ?? site.currency),
        decimals: site.decimalsLocked ? site.decimals : (imported.decimals ?? site.decimals),
        currencyLocked: site.currencyLocked,
        decimalsLocked: site.decimalsLocked,
      }
      obj.iconSvg ??= site.iconSvg
      obj.iconBackground ??= site.iconBackground
      if (
        !Object.keys(initialSite).every((k) => typeof obj[k] === typeof initialSite[k as keyof Site]) ||
        !Number.isInteger(obj.decimals) ||
        obj.decimals < 0 ||
        obj.decimals > 6 ||
        !obj.currency.trim() ||
        obj.currency.length > 10 ||
        (!Object.hasOwn(accents, obj.accent) && !hex.test(obj.accent))
      )
        throw Error()
      set({ ...initialSite, ...obj, revision: site.revision })
      done(false)
      fail('')
    } catch {
      fail(t('请选择有效的站点 JSON', 'Choose a valid site JSON file.'))
    }
  }
  function field(
    key: Exclude<
      keyof Site,
      'iconBackground' | 'revision' | 'accent' | 'currencyLocked' | 'decimalsLocked' | 'decimals'
    >,
    label: string,
    max: number,
    placeholder = '',
  ) {
    const props = {
      name: key,
      maxLength: max,
      placeholder,
      value: draft[key],
      onChange: (e: { target: { value: string } }) => update({ [key]: e.target.value }),
    }
    return (
      <label>
        {label}
        {key === 'content' || key === 'description' ? (
          <textarea {...props} rows={key === 'content' ? 9 : 2} />
        ) : (
          <input {...props} required={key === 'brand'} type={key === 'baseUrl' ? 'url' : 'text'} />
        )}
      </label>
    )
  }
  return (
    <div className="site-layout">
      <form
        className="site-form"
        onSubmit={async (e) => {
          e.preventDefault()
          wait(true)
          fail('')
          try {
            const next = await (await request('site', draft)).json()
            publish(next)
            set(next)
            done(true)
          } catch (e) {
            fail((e as Error).message)
          } finally {
            wait(false)
          }
        }}
      >
        <p>
          {t(
            '发布后所有人都可见，包括未登录的访客。请勿填写密钥。',
            'Published content is public, including to signed-out visitors. Never include secrets.',
          )}
        </p>
        <fieldset disabled={busy}>
          {field('brand', t('品牌名', 'Brand name'), 80)}
          <IconEditor draft={draft} update={update} draftPreview={icon} preview={preview} t={t} />
          <div className="palette">
            <strong>
              {t('站点强调色', 'Site accent')} · {accentLabel(draft.accent)}
            </strong>
            <div className="row">
              {Object.entries(accents).map(([name, [light]]) => (
                <button
                  key={name}
                  type="button"
                  title={accentLabel(name)}
                  aria-label={accentLabel(name)}
                  aria-pressed={name === draft.accent}
                  style={{ background: light }}
                  onClick={() => update({ accent: name })}
                >
                  {name === draft.accent && <Check />}
                </button>
              ))}
            </div>
            <label className="custom-color">
              <input
                type="color"
                aria-label={t('自定义颜色', 'Custom color')}
                value={
                  hex.test(draft.accent) ? draft.accent : accents[draft.accent as keyof typeof accents][0]
                }
                onChange={(e) => update({ accent: e.target.value })}
              />
              {t('自定义 · 自动调整明暗以保证可读性', 'Custom · adjusted for contrast')}
            </label>
          </div>
          <section className="site-currency">
            <div className="row">
              <strong>{t('货币显示', 'Currency display')}</strong>
              <output aria-live="polite" dir="ltr">
                {formatMoney(1234567890, draft.currency, draft.decimals)}
              </output>
            </div>
            <div className="currency-fields">
              <label>
                {t('货币符号', 'Currency symbol')}
                <input
                  name="currency"
                  required
                  maxLength={10}
                  disabled={site.currencyLocked}
                  value={draft.currency}
                  onChange={(e) => update({ currency: e.target.value })}
                  placeholder={t('自定义符号', 'Custom symbol')}
                />
              </label>
              <label>
                {t('最多小数位', 'Max decimals')}
                <select
                  name="decimals"
                  disabled={site.decimalsLocked}
                  value={draft.decimals}
                  onChange={(e) => update({ decimals: Number(e.target.value) })}
                >
                  {[0, 1, 2, 3, 4, 5, 6].map((n) => (
                    <option key={n}>{n}</option>
                  ))}
                </select>
              </label>
            </div>
            <div className="currency-presets">
              {['$', '￥', '€', '¤'].map((symbol) => (
                <button
                  key={symbol}
                  type="button"
                  disabled={site.currencyLocked}
                  aria-pressed={draft.currency === symbol}
                  onClick={() => update({ currency: symbol })}
                >
                  {symbol}
                </button>
              ))}
            </div>
            <small>
              {t('全站生效，仅改变显示，不换算金额。', 'Applies site-wide. Amounts stay unchanged.')}
            </small>
            {(site.currencyLocked || site.decimalsLocked) && (
              <small>
                {t('禁用项由服务器配置指定。', 'Disabled fields are set by server configuration.')}
              </small>
            )}
          </section>
          {field('title', t('首页标题', 'Headline'), 120, draft.brand)}
          {field('subtitle', t('副标题', 'Subtitle'), 120, t('模型网关', 'AI Gateway'))}
          {field('description', t('接入说明', 'Introduction'), 500)}
          {field('baseUrl', 'Base URL', 512, location.origin)}
          {field(
            'content',
            t('正文 · Markdown', 'Content · Markdown'),
            50000,
            '## ' + t('接入指南', 'Getting started'),
          )}
          {field('footer', t('页脚', 'Footer'), 240)}
        </fieldset>
        <div className="site-buttons">
          <label className="upload">
            <Upload />
            {t('导入 JSON', 'Load JSON')}
            <input
              disabled={busy}
              type="file"
              accept=".json"
              onChange={(e) => {
                const f = e.target.files?.[0]
                if (f) void load(f)
                e.target.value = ''
              }}
            />
          </label>
          <button type="button" disabled={busy} onClick={() => update(site)}>
            {t('还原', 'Revert')}
          </button>
          <button className="primary" disabled={busy}>
            {t('发布', 'Publish')}
          </button>
        </div>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {saved && <p role="status">{t('已发布', 'Published')}</p>}
      </form>
      <div className="site-preview">
        <div className="row between">
          <strong>{t('实时预览', 'Live preview')}</strong>
          <a href="/" target="_blank" rel="noopener">
            {t('查看已发布首页 ↗', 'View published page ↗')}
          </a>
        </div>
        <div inert>
          <Home t={t} site={draft} icon={icon} preview />
        </div>
      </div>
    </div>
  )
}
