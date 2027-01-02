import { lazy, Suspense, useEffect, useState, type ComponentProps } from 'react'
import { formatMoney, request, type Translate } from './api'
import { caption, groups } from './capabilities'
import { CopyValue } from './keys'
import { Home } from './site'
import './catalog.css'

const Rich = lazy(() => import('./markdown'))
type Price = { input: number; output: number; read: number; write: number; fee: number }
type Product = {
  name: string
  display?: string
  description?: string
  context: number
  capabilities: string[]
  prices: Price[]
}

function Protocols({ ids, t }: { ids: string[]; t: Translate }) {
  if (!ids.length) return <small>{t('协议能力待确认','Capabilities unconfirmed')}</small>
  function label(id: string) {
    if (id.endsWith('-stream')) return t('流式', 'Streaming')
    if (id.endsWith('-tools')) return t('并行工具', 'Parallel tools')
    if (id === 'count') return t('Token 计数', 'Count tokens')
    if (id === 'stateful') return t('有状态 HTTP', 'Stateful HTTP')
    if (id === 'background') return t('后台执行', 'Background')
    return caption(id, t)
  }
  return (
    <div className="protocols">
      {Object.entries(groups).map(([family, members]) => {
        const enabled = members.filter((id) => ids.includes(id))
        if (!enabled.length) return null
        return (
          <div key={family}>
            <strong>{caption(family)}</strong>
            {enabled.map((id) => (
              <span key={id}>{id === family ? t('基础', 'Base') : label(id)}</span>
            ))}
          </div>
        )
      })}
    </div>
  )
}

export function Catalog(props: ComponentProps<typeof Home>) {
  const { t, site } = props
  const [rows, setRows] = useState<Product[]>()
  const [error, fail] = useState(false)
  useEffect(() => {
    const controller = new AbortController()
    request('catalog', undefined, controller.signal)
      .then((response) => response.json())
      .then(setRows)
      .catch(() => {
        if (!controller.signal.aborted) fail(true)
      })
    return () => controller.abort()
  }, [])
  function prices(p: Price, i: number) {
    const items: [string, number][] = []
    if (!p.fee || p.input || p.output || p.read || p.write) {
      items.push([t('输入', 'Input'), p.input], [t('输出', 'Output'), p.output])
      if (p.read !== p.input) items.push([t('缓存读', 'Cache read'), p.read])
      if (p.write !== p.input) items.push([t('缓存写', 'Cache write'), p.write])
    }
    if (p.fee) items.push([t('按次', 'Per call'), p.fee])
    return (
      <dl key={i}>
        {items.map(([label, value]) => (
          <div key={label}>
            <dt>{label}</dt>
            <dd>{formatMoney(value, site.currency, site.decimals)}</dd>
          </div>
        ))}
      </dl>
    )
  }
  return (
    <Home {...props}>
      <main className="catalog">
        <h1>{t('模型广场', 'Model catalog')}</h1>
        <p>
          {t(
            '除按次计费外，价格均按每百万 Token 计算。',
            'Prices per million tokens unless marked per call.',
          )}
        </p>
        {error ? (
          <p role="alert">{t('模型加载失败，请刷新。', 'Unable to load models. Reload to retry.')}</p>
        ) : !rows ? (
          <p role="status">{t('加载中…', 'Loading…')}</p>
        ) : !rows.length ? (
          <p>{t('暂无公开模型', 'No public models yet')}</p>
        ) : (
          rows.map((p) => (
            <article key={p.name}>
              <div className="catalog-title">
                <h2>{p.display || p.name}</h2>
                {p.display && p.display !== p.name && <code>{p.name}</code>}
                <CopyValue value={p.name} t={t} />
                {p.context > 0 && (
                  <small>
                    {t('上下文', 'Context')} · {p.context.toLocaleString('en')} tokens
                  </small>
                )}
              </div>
              {p.description && (
                <div className="site-copy">
                  <Suspense fallback={p.description}>
                    <Rich text={p.description} />
                  </Suspense>
                </div>
              )}
              <div className="catalog-spec">
                <Protocols ids={p.capabilities} t={t} />
                <div>{p.prices.map(prices)}</div>
              </div>
            </article>
          ))
        )}
      </main>
    </Home>
  )
}
