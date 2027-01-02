import { useEffect, useState } from 'react'
import { request, time, type Translate } from './api'
import type { MonitorProps } from './policies'

type Point = {
  time: number
  counts: Record<string, number>
  target: number
  limit: number
  peak: number
  waiting: number
  p50: number | null
  p95: number | null
  p99: number | null
  ttft: number | null
  tps: number | null
}
type History = { points: Point[]; users: { user: number; stats: Point }[]; total: Point }
const sum = (p?: Point) => Object.values(p?.counts ?? {}).reduce((a, b) => a + b, 0)
const denied = (p?: Point) =>
  ['poolFull', 'userFull', 'rpm', 'timeout', 'rejected'].reduce((n, k) => n + (p?.counts[k] ?? 0), 0)
const ranges = [60, 360, 1440, 10080, 43200]
export function Fair({ report, modes, name, table, t }: MonitorProps) {
  const [selected, select] = useState(''),
    [tab, view] = useState(0),
    [minutes, range] = useState(60),
    [filter, mode] = useState('')
  const [data, show] = useState<History>(),
    [error, fail] = useState('')
  const pool = report.pools.find((p) => p.name === selected) ?? report.pools[0]
  const id = pool?.name,
    kind = filter || (pool?.mode === 'shadow' ? 'shadow' : 'enforce')
  useEffect(() => {
    show(undefined)
    fail('')
    if (!id) return
    const ctrl = new AbortController()
    async function load() {
      const q = new URLSearchParams({
        pool: id,
        mode: kind,
        minutes: String(minutes),
        users: tab === 1 ? '1' : '0',
      })
      try {
        const h = await (await request('concurrency/history?' + q, undefined, ctrl.signal)).json()
        if (!ctrl.signal.aborted) {
          show(h)
          fail('')
        }
      } catch (e) {
        if (!ctrl.signal.aborted) fail((e as Error).message)
      }
    }
    void load()
    const timer = setInterval(load, 60000)
    return () => {
      ctrl.abort()
      clearInterval(timer)
    }
  }, [id, kind, minutes, tab])
  if (!pool)
    return (
      <section className="panel padded">
        <h3>{t('还没有共享并发池', 'No shared pools yet')}</h3>
        <p>
          {t('创建并启用共享池后，系统会自动采集趋势。', 'Enable a shared pool to start recording trends.')}
        </p>
        <a href="/policies">{t('前往并发策略', 'Open policies')} →</a>
      </section>
    )
  const live = pool.mode === kind
  const active = live
    ? report.active.filter(
        (a) =>
          (!pool.models.length || pool.models.includes(a.model)) &&
          (!pool.channels.length || pool.channels.includes(a.channel)),
      )
    : []
  const waiting = live ? report.waiting.filter((w) => w.pools.includes(id)) : []
  const people = new Map(data?.users.map((u) => [u.user, u.stats]))
  const users = [
    ...new Set([...people.keys(), ...active.map((x) => x.user), ...waiting.map((x) => x.request.user)]),
  ]
  const count = (u: number) => active.filter((x) => x.user === u).length
  const total = sum(data?.total),
    rejected = denied(data?.total)
  const user = t('用户', 'User'),
    running = t('执行中', 'Running'),
    queued = t('排队中', 'Waiting'),
    rejections = t('拒绝', 'Rejected')
  return (
    <>
      <div className="row fair-filter">
        <select
          aria-label={t('并发池', 'Pool')}
          value={id}
          onChange={(e) => {
            select(e.target.value)
            mode('')
          }}
        >
          {report.pools.map((p) => (
            <option key={p.name} value={p.name}>
              {p.name} · {modes[p.mode]}
            </option>
          ))}
        </select>
        <select
          aria-label={t('历史模式', 'Historical mode')}
          value={kind}
          onChange={(e) => mode(e.target.value)}
        >
          {['enforce', 'shadow'].map((k) => (
            <option key={k} value={k}>
              {modes[k]}
            </option>
          ))}
        </select>
        <select
          aria-label={t('时间范围', 'Time range')}
          value={minutes}
          onChange={(e) => range(+e.target.value)}
        >
          {ranges.map((m, i) => (
            <option key={m} value={m}>
              {['1 h', '6 h', '24 h', '7 d', '30 d'][i]}
            </option>
          ))}
        </select>
        <span>{t('实时数据每 5 秒刷新，历史每分钟更新', 'Live every 5s · history every minute')}</span>
      </div>
      <div className="tabs">
        {[t('概览', 'Overview'), user, t('历史趋势', 'Trends')].map((x, i) => (
          <button key={i} aria-pressed={tab === i} onClick={() => view(i)}>
            {x}
          </button>
        ))}
      </div>
      {error && <p className="error">{error}</p>}
      {!live && <p>{t('当前模式与筛选不同，仅展示历史。', 'Only history is available for this mode.')}</p>}
      {tab === 0 && (
        <>
          <div className="fair-summary">
            {[
              [running, live ? active.length : '—'],
              [t('目标 / 硬上限', 'Target / limit'), pool.target + ' / ' + pool.limit],
              [queued, live ? waiting.length : '—'],
              [t('活跃用户', 'Active users'), live ? new Set(active.map((x) => x.user)).size : '—'],
              [t('区间请求', 'Requests'), total],
              [
                kind === 'shadow' ? t('模拟命中率', 'Shadow hit rate') : t('拒绝率', 'Rejection rate'),
                total
                  ? (((kind === 'shadow' ? data?.total.counts.shadow || 0 : rejected) * 100) / total).toFixed(
                      2,
                    ) + '%'
                  : '—',
              ],
            ].map(([k, v]) => (
              <div key={k} className="panel">
                <span>{k}</span>
                <strong>{v}</strong>
              </div>
            ))}
          </div>
          {live &&
            table(
              t('当前请求', 'Current requests'),
              [
                user,
                t('模型', 'Model'),
                t('渠道', 'Channel'),
                t('状态', 'State'),
                t('开始时间', 'Since'),
                'ID',
              ],
              [
                ...waiting.map((w) => ({ ...w.request, started: w.since, state: queued })),
                ...active.map((a) => ({ ...a, state: running })),
              ].map((a) => [
                name('user', a.user),
                name('model', a.model),
                name('channel', a.channel),
                a.state,
                time(a.started),
                a.request,
              ]),
            )}
        </>
      )}
      {tab === 1 &&
        table(
          t('用户排行', 'Users'),
          [
            user,
            running,
            queued,
            t('区间请求', 'Requests'),
            'P95 (ms)',
            rejections,
            t('模拟命中', 'Shadow hits'),
            'TTFT (ms)',
            'TPS',
          ],
          users
            .sort((a, b) => count(b) - count(a) || sum(people.get(b)) - sum(people.get(a)))
            .map((u) => {
              const p = people.get(u)
              return [
                name('user', u),
                live ? count(u) : '—',
                live ? waiting.filter((w) => w.request.user === u).length : '—',
                sum(p),
                p?.p95 ?? '—',
                denied(p),
                p?.counts.shadow ?? 0,
                p?.ttft ?? '—',
                p?.tps ?? '—',
              ]
            }),
        )}
      {tab === 2 && data && <Trends key={id + kind + minutes} t={t} points={data.points} minutes={minutes} />}
    </>
  )
}

type Series = [string, string, string]
function Trends({ points, t, minutes }: { points: Point[]; t: Translate; minutes: number }) {
  const [narrow, resize] = useState(innerWidth < 760)
  useEffect(() => {
    const query = matchMedia('(max-width:759px)')
    const change = () => resize(query.matches)
    query.addEventListener('change', change)
    return () => query.removeEventListener('change', change)
  }, [])
  const [hover, focus] = useState<number>()
  const blue = '#279cef',
    green = '#12b990',
    orange = '#e99626',
    red = '#ef525c',
    purple = '#a17af2'
  const charts: [string, Series[]][] = [
    [
      t('目标并发', 'Concurrency'),
      [
        ['peak', t('并发峰值', 'Peak'), blue],
        ['limit', t('硬上限', 'Limit'), red],
        ['target', t('目标并发', 'Target'), green],
        ['waiting', t('等待中', 'Waiting'), orange],
      ],
    ],
    [
      t('排队耗时 (ms)', 'Queue wait (ms)'),
      [
        ['p50', 'P50', blue],
        ['p95', 'P95', orange],
        ['p99', 'P99', green],
      ],
    ],
    [
      t('调度结果', 'Outcomes'),
      [
        ['direct', t('直接放行', 'Direct'), green],
        ['waited', t('排队放行', 'Waited'), blue],
        ['userFull', t('用户队满', 'User full'), orange],
        ['poolFull', t('池满', 'Pool full'), red],
        ['timeout', t('超时', 'Timeout'), purple],
        ['rpm', 'RPM', '#c06d32'],
        ['cancelled', t('取消', 'Cancelled'), '#8391a8'],
        ['shadow', t('模拟命中', 'Shadow'), '#e066b8'],
        ['rejected', t('其它拒绝', 'Other'), '#b84b72'],
      ],
    ],
    ['TTFT (ms)', [['ttft', 'TTFT', purple]]],
    ['TPS (token/s)', [['tps', 'TPS', green]]],
  ]
  const step = [60, 120, 300, 1800, 7200][ranges.indexOf(minutes)]
  const end = Math.floor(Date.now() / 1000 / step) * step,
    start = end - minutes * 60 + step
  const n = Math.round((end - start) / step) + 1
  const map = new Map(points.map((p) => [p.time, p]))
  const slots = Array.from({ length: n }, (_, i) => map.get(start + i * step))
  const at = (i: number) => new Date((start + i * step) * 1000)
  const label = (i: number) =>
    at(i).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', hour12: false })
  const date = (i: number) => at(i).toLocaleDateString([], { month: 'numeric', day: 'numeric' })
  const index = hover ?? (points.length ? Math.max(0, ...slots.map((p, i) => (p ? i : 0))) : n - 1)
  function value(p: Point | undefined, k: string): number | null {
    if (!p) return null
    if (Object.hasOwn(p, k)) return p[k as keyof Point] as number | null
    return p.counts[k] ?? 0
  }
  return (
    <div className="trends">
      {charts.map(([title, series], j) => {
        const width = narrow ? 360 : j ? 540 : 1080,
          ticks = narrow ? 3 : j ? 4 : 8,
          pad = 48,
          right = width - 28,
          span = right - pad
        const x = (i: number) => pad + (span * i) / (n - 1)
        const max = Math.max(1, ...series.flatMap(([k]) => slots.map((p) => value(p, k) ?? 0)))
        const top = Math.ceil(max / 4) * 4
        const y = (v: number) => 164 - (150 * v) / top
        const has = slots.some((p) => series.some(([k]) => value(p, k) != null))
        return (
          <section key={title} className="panel pool-chart">
            <div className="row between">
              <h3>{title}</h3>
              <span>
                {date(index)} · {label(index)}
              </span>
            </div>
            <svg
              role="img"
              aria-label={title}
              tabIndex={0}
              viewBox={'0 0 ' + width + ' 200'}
              onPointerLeave={() => focus(undefined)}
              onBlur={() => focus(undefined)}
              onKeyDown={(e) => {
                if (['ArrowLeft', 'ArrowRight'].includes(e.key)) {
                  e.preventDefault()
                  focus(Math.max(0, Math.min(n - 1, index + (e.key === 'ArrowLeft' ? -1 : 1))))
                }
              }}
              onPointerMove={(e) => {
                const b = e.currentTarget.getBoundingClientRect()
                focus(
                  Math.max(
                    0,
                    Math.min(
                      n - 1,
                      Math.round(((((e.clientX - b.left) / b.width) * width - pad) / span) * (n - 1)),
                    ),
                  ),
                )
              }}
            >
              {[0, 1, 2, 3, 4].map((i) => (
                <g key={i}>
                  <line
                    x1={pad}
                    x2={right}
                    y1={y((i * top) / 4)}
                    y2={y((i * top) / 4)}
                    stroke="var(--border)"
                  />
                  <text x={pad - 7} y={y((i * top) / 4) + 4} textAnchor="end">
                    {(i * top) / 4}
                  </text>
                </g>
              ))}
              {Array.from({ length: ticks + 1 }, (_, k) => Math.round(((n - 1) * k) / ticks)).map((i) => (
                <text key={i} x={x(i)} y="187" textAnchor="middle">
                  {minutes > 1440 ? date(i) : label(i)}
                </text>
              ))}
              {series.map(([key, , color]) => {
                let path = '',
                  move = true
                const dots = slots.map((p, i) => {
                  const v = value(p, key)
                  if (v == null) {
                    move = true
                    return null
                  }
                  path += (move ? 'M' : 'L') + x(i) + ',' + y(v)
                  move = false
                  return i === index || n <= 60 || value(slots[i - 1], key) == null ? (
                    <circle key={i} cx={x(i)} cy={y(v)} r={i === index ? 4 : 2} fill={color} />
                  ) : null
                })
                return (
                  <g key={key}>
                    <path
                      stroke={color}
                      d={path}
                      fill="none"
                      strokeWidth={2}
                      strokeDasharray={['target', 'limit'].includes(key) ? '6 5' : undefined}
                    />
                    {dots}
                  </g>
                )
              })}
              {!has && (
                <text x={width / 2} y={90} textAnchor="middle">
                  {t('暂无样本', 'No samples')}
                </text>
              )}
              {hover != null && (
                <line
                  stroke="var(--muted)"
                  strokeDasharray="3 3"
                  x1={x(index)}
                  x2={x(index)}
                  y1="12"
                  y2="165"
                />
              )}
            </svg>
            <div className="row trend-key">
              {series.map(([k, l, c]) => (
                <span key={k}>
                  <i style={{ background: c }} />
                  {l} <b>{value(slots[index], k) ?? '—'}</b>
                </span>
              ))}
            </div>
          </section>
        )
      })}
    </div>
  )
}
