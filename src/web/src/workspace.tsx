import { Fragment, useEffect, useState } from 'react'
import { Download, ArrowRight, ChevronRight } from 'lucide-react'
import { money, num, time, elapsed, request, type State, type Translate } from './api'
import { CopyValue } from './keys'
import './workspace.css'

type Props = { s: State; t: Translate }
type Cursor = { id: number; created: number }
type Summary = {
  label: string
  calls: number
  errors: number
  input: number
  output: number
  hits: number
  writes: number
  cost: number
  saved: number
  known: number
  latency: number
  samples: number
  decode: number
  generated: number
}
type Price = { input: number; output: number; read: number; write: number; fee: number }
type Usage = Cursor & {
  user: string
  channel?: string
  model: string
  status: number
  duration: number
  ttft: number | null
  input: number | null
  output: number | null
  cost: number
  stream: boolean
  reference?: string
  protocol?: string
  cached: number
  written: number
  saved?: number
  source?: number
  key?: string
  token?: number
  state?: string
  retries?: number
  queue?: number
  price?: Price
}
type Bill = Cursor & {
  user: string
  delta: number
  balance: number
  reason: string
  model?: string
  usage?: number
}
type Product = { name: string; display?: string; context: number; capabilities: string[]; prices: Price[] }

function useRows<T>(s: State, path: string) {
  const [data, set] = useState<{ path: string; rows: T[]; error?: string }>()
  useEffect(() => {
    const c = new AbortController()
    request('workspace/' + path, undefined, c.signal)
      .then((r) => r.json())
      .then((rows) => {
        if (!c.signal.aborted) set({ path, rows })
      })
      .catch((e) => {
        if (!c.signal.aborted) set({ path, rows: [], error: e.message })
      })
    return () => c.abort()
  }, [path, s])
  return data?.path === path ? data : { rows: [] as T[], error: undefined }
}
const rate = (a: number, b: number) => (b ? ((a * 100) / b).toFixed(1) + '%' : '—')
const speed = (tokens: number, ms: number) => (ms > 0 ? ((tokens * 1000) / ms).toFixed(1) : '—')
function total(rows: Summary[]) {
  const sum: Summary = {
    label: '',
    calls: 0,
    errors: 0,
    input: 0,
    output: 0,
    hits: 0,
    writes: 0,
    cost: 0,
    saved: 0,
    known: 0,
    latency: 0,
    samples: 0,
    decode: 0,
    generated: 0,
  }
  for (const r of rows)
    for (const field of Object.keys(sum) as (keyof Summary)[]) if (field !== 'label') sum[field] += r[field]
  return sum
}
function csv(headers: string[], rows: (string | number)[][]) {
  const content = [headers, ...rows]
    .map((r) =>
      r
        .map(
          (x) =>
            '"' +
            (typeof x === 'string' && /^[\s=+@-]/.test(x) ? "'" : '') +
            String(x).replaceAll('"', '""') +
            '"',
        )
        .join(','),
    )
    .join('\r\n')
  const a = document.createElement('a')
  a.href = URL.createObjectURL(new Blob(['\uFEFF' + content], { type: 'text/csv;charset=utf-8' }))
  a.download = 'usage.csv'
  a.click()
  setTimeout(() => URL.revokeObjectURL(a.href), 1000)
}
function Statistics({ s, t, path }: { path: string } & Props) {
  const { rows, error } = useRows<Summary>(s, 'stats?' + path)
  const sum = total(rows)
  const headers = [
    t('分组', 'Group'),
    t('请求', 'Requests'),
    t('成功率', 'Success'),
    t('输入', 'Input'),
    t('输出', 'Output'),
    t('缓存读', 'Read'),
    t('缓存写', 'Write'),
    t('命中率', 'Hit rate'),
    'TTFT (ms)',
    'tok/s',
    t('消费', 'Spend'),
    t('估算节省', 'Est. savings'),
  ]
  function cells(r: Summary) {
    return [
      r.label,
      r.calls,
      rate(r.calls - r.errors, r.calls),
      r.input,
      r.output,
      r.hits,
      r.writes,
      rate(r.hits, r.input),
      r.samples ? Math.round(r.latency / r.samples) : '—',
      speed(r.generated, r.decode),
      money(r.cost),
      r.known ? money(r.saved) : '—',
    ]
  }
  return (
    <>
      <div className="row between">
        <p>
          {t(
            '仅对有可靠价格的记录估算缓存节省。时间按服务器时区分组。',
            'Savings use known prices only. Times grouped in server time.',
          )}
        </p>
        <button onClick={() => csv(headers, rows.map(cells))}>
          <Download />
          CSV
        </button>
      </div>
      {error && <p className="error">{error}</p>}
      <div className="panel tablewrap">
        <table>
          <thead>
            <tr>
              {headers.map((h) => (
                <th key={h}>{h}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {[{ ...sum, label: t('合计', 'Total') }, ...rows].map((r, i) => (
              <tr key={i}>
                {cells(r).map((c, j) => (
                  <td key={j}>{typeof c === 'number' ? num(c) : c}</td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </>
  )
}
function UsageTable({ rows, t, global }: { rows: Usage[]; t: Translate; global: boolean }) {
  const [open, toggle] = useState<number>()
  const headers = [
    t('时间', 'Time'),
    t('模型', 'Model'),
    ...(global ? [t('用户', 'User'), t('渠道', 'Channel')] : []),
    t('密钥', 'Key'),
    t('输入', 'Input'),
    t('缓存', 'Cached'),
    t('输出', 'Output'),
    'TTFT',
    'tok/s',
    t('耗时', 'Time taken'),
    t('费用', 'Charge'),
    t('状态', 'Status'),
  ]
  return (
    <div className="tablewrap">
      <table>
        <thead>
          <tr>
            {headers.map((h) => (
              <th key={h}>{h}</th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((r) => (
            <Fragment key={r.id}>
              <tr className="usage-row" onClick={() => toggle(open === r.id ? undefined : r.id)}>
                <td>
                  <button className="bare" aria-expanded={open === r.id}>
                    <ChevronRight />
                    {time(r.created)}
                  </button>
                </td>
                <td>
                  <strong>{r.model || '—'}</strong>
                  <small>
                    {r.protocol}
                    {r.stream ? ' · ' + t('流式', 'Stream') : ''}
                  </small>
                </td>
                {global && (
                  <>
                    <td>{r.user}</td>
                    <td>{r.channel}</td>
                  </>
                )}
                <td>{r.key || (r.token ? '#' + r.token : '—')}</td>
                <td>{num(r.input)}</td>
                <td>{num(r.cached)}</td>
                <td>{num(r.output)}</td>
                <td>{elapsed(r.ttft)}</td>
                <td>
                  {r.ttft != null && r.output && r.output > 1
                    ? speed(r.output - 1, r.duration - r.ttft)
                    : '—'}
                </td>
                <td>{elapsed(r.duration)}</td>
                <td className="amount">{money(r.cost)}</td>
                <td>
                  <span className={'badge ' + (r.status < 400 ? 'healthy' : 'red')}>
                    {r.source ? (r.status < 400 ? t('成功', 'OK') : t('失败', 'Error')) : r.status}
                  </span>
                </td>
              </tr>
              {open === r.id && (
                <tr>
                  <td colSpan={headers.length}>
                    <div className="usage-detail">
                      <div className="row">
                        <strong>{r.source ? 'New API #' + r.source : r.state}</strong>
                        <code>{r.reference}</code>
                        {r.reference && <CopyValue value={r.reference} t={t} />}
                      </div>
                      <p>
                        {t('缓存读取 / 写入', 'Cache read / write')} {num(r.cached)} / {num(r.written)} ·{' '}
                        {t('估算节省', 'Estimated savings')} {r.saved == null ? '—' : money(r.saved)}
                      </p>
                      {r.price && (
                        <p>
                          {t(
                            '未缓存输入、输出、缓存读写每百万价格',
                            'Per million uncached input, output, cache read and write',
                          )}{' '}
                          {[r.price.input, r.price.output, r.price.read, r.price.write]
                            .map(money)
                            .join(' / ')}{' '}
                          + {money(r.price.fee)} {t('每次', 'per call')}
                        </p>
                      )}
                      {r.price &&
                        r.input != null &&
                        r.output != null &&
                        r.state === 'settled' &&
                        r.protocol !== 'count' && (
                          <p>
                            {t('按费率估算', 'Rate estimate')} ({num(r.input - r.cached - r.written)} ×{' '}
                            {money(r.price.input)} + {num(r.cached)} × {money(r.price.read)} +{' '}
                            {num(r.written)} × {money(r.price.write)} + {num(r.output)} ×{' '}
                            {money(r.price.output)}) / 1,000,000 + {money(r.price.fee)}
                            {' · '}
                            {t('实际入账（含尾差或人工调整）', 'Settled with rounding or adjustments')}{' '}
                            {money(r.cost)}
                          </p>
                        )}
                      {r.source && (
                        <p>
                          {t(
                            '采用原始结算金额。耗时精度为秒，原始 HTTP 状态和错误详情不可用。',
                            'Original charges. Whole-second timing. Original HTTP status and error details unavailable.',
                          )}
                        </p>
                      )}
                      {r.status >= 400 && !r.source && (
                        <p>
                          {t('请求失败', 'Request failed')} · HTTP {r.status}
                        </p>
                      )}
                      {global && r.queue != null && (
                        <p>
                          {t('排队', 'Queued')} {elapsed(r.queue)} · {t('重试', 'Retries')} {r.retries}{' '}
                          {r.reference && (
                            <a href={'/diagnostics?request-id=' + encodeURIComponent(r.reference)}>
                              {t('查看调度与上游尝试', 'View scheduling and upstream attempts')}
                            </a>
                          )}
                        </p>
                      )}
                    </div>
                  </td>
                </tr>
              )}
            </Fragment>
          ))}
        </tbody>
      </table>
    </div>
  )
}
function Records({ s, t, path, global, bills }: { path: string; global: boolean; bills: boolean } & Props) {
  const [stack, set] = useState<Cursor[]>([])
  const last = stack.at(-1)
  const { rows, error } = useRows<Bill | Usage>(
    s,
    (bills ? 'ledger' : 'logs') + '?' + path + (last ? '&before=' + last.created + '&id=' + last.id : ''),
  )
  const reasons: Record<string, string> = {
    usage: t('推理消费', 'Usage'),
    adjustment: t('管理员调整', 'Adjustment'),
    'New API usage': t('历史消费', 'Historical usage'),
    'New API opening adjustment': t('期初调整', 'Opening adjustment'),
    'New API top-up': t('历史充值', 'Top-up'),
    'New API redemption': t('历史兑换', 'Redemption'),
  }
  return (
    <section className="panel">
      {bills ? (
        <div className="tablewrap">
          <table>
            <thead>
              <tr>
                {[
                  t('时间', 'Time'),
                  ...(global ? [t('用户', 'User')] : []),
                  t('类型', 'Type'),
                  t('变动金额', 'Change'),
                  t('结余', 'Balance'),
                  t('说明', 'Details'),
                ].map((h) => (
                  <th key={h}>{h}</th>
                ))}
              </tr>
            </thead>
            <tbody>
              {(rows as Bill[]).slice(0, 50).map((b) => (
                <tr key={b.id}>
                  <td>{time(b.created)}</td>
                  {global && <td>{b.user}</td>}
                  <td>{reasons[b.reason] || b.reason}</td>
                  <td className="amount">
                    {b.delta > 0 ? '+' : ''}
                    {money(b.delta)}
                  </td>
                  <td>
                    {b.reason.startsWith('New API') ? '≈ ' : ''}
                    {money(b.balance)}
                  </td>
                  <td>
                    {b.model} {b.usage ? '#' + b.usage : ''}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : (
        <UsageTable rows={rows.slice(0, 50) as Usage[]} t={t} global={global} />
      )}
      {!rows.length && <div className="empty">{error || t('暂无记录', 'No records')}</div>}
      <div className="row padded">
        <button disabled={!last} onClick={() => set(stack.slice(0, -1))}>
          {t('上一页', 'Previous')}
        </button>
        {stack.length + 1}
        <button disabled={rows.length <= 50} onClick={() => set([...stack, rows[49]])}>
          {t('下一页', 'Next')}
        </button>
      </div>
    </section>
  )
}
function start(days: number) {
  const d = new Date()
  d.setHours(0, 0, 0, 0)
  d.setDate(d.getDate() - days + 1)
  return d.getTime() / 1000
}
function dateText(at: number) {
  const d = new Date(at * 1000)
  return new Date(d.getTime() - d.getTimezoneOffset() * 60000).toISOString().slice(0, 10)
}
function Overview({ s, t, scope, go }: { scope: string; go: (p: 'playground' | 'logs') => void } & Props) {
  const [days, range] = useState(7)
  const today = start(1),
    month = new Date().getDate(),
    from = start(days)
  const daily = useRows<Summary>(s, 'stats?' + scope + '&from=' + start(Math.max(days, month)))
  const rows = daily.rows.filter((r) => r.label >= dateText(from)),
    now = total(rows.filter((r) => r.label === dateText(today))),
    mtd = total(daily.rows.filter((r) => r.label >= dateText(start(month))))
  const logs = useRows<Usage>(s, 'logs?' + scope)
  const model = useRows<Summary>(s, 'stats?group=model&' + scope + '&from=' + from)
  const keys = useRows<Summary>(s, 'stats?group=key&' + scope + '&from=' + from)
  const peak = Math.max(1, ...rows.map((x) => x.cost))
  const global = scope.includes('scope=all')
  function ranking(label: string, items: Summary[]) {
    return (
      <section className="panel padded">
        <h3>{label}</h3>
        {[...items]
          .sort((a, b) => b.cost - a.cost)
          .slice(0, 5)
          .map((r) => (
            <div className="rank" key={r.label}>
              <span>{r.label || '—'}</span>
              <meter min={0} max={Math.max(1, ...items.map((x) => x.cost))} value={r.cost} />
              <strong>{money(r.cost)}</strong>
            </div>
          ))}
        {!items.length && <p>—</p>}
      </section>
    )
  }
  const address = location.origin + '/v1'
  return (
    <>
      {daily.error && <p className="error">{daily.error}</p>}
      <div className="stats">
        {[
          [t('今日请求', 'Requests today'), num(now.calls)],
          [t('今日消费', 'Spend today'), money(now.cost)],
          [t('本月消费', 'Month to date'), money(mtd.cost)],
          global
            ? [t('今日成功率', 'Success today'), rate(now.calls - now.errors, now.calls)]
            : [
                t('余额', 'Balance'),
                s.users.find((u) => u.id === s.me.id)?.unlimited ? '∞' : money(s.me.balance),
              ],
        ].map(([label, value]) => (
          <section className="panel" key={label}>
            <small>{label}</small>
            <b title={value}>{value}</b>
          </section>
        ))}
      </div>
      <section className="panel padded">
        <div className="row between">
          <h3>
            {t('消费趋势', 'Spend trend')} · {money(total(rows).cost)}
          </h3>
          <div className="row">
            {[7, 30].map((n) => (
              <button key={n} aria-pressed={days === n} onClick={() => range(n)}>
                {n}
                {t(' 天', ' days')}
              </button>
            ))}
          </div>
        </div>
        <div className="trend">
          {Array.from({ length: days }, (_, i) => {
            const label = dateText(start(days - i)),
              value = rows.find((r) => r.label === label)?.cost || 0
            return (
              <div key={label} title={label + ' · ' + money(value)}>
                <i style={{ height: Math.max(1, (value / peak) * 100) + '%' }} />
                <small>{days === 7 || i % 5 === 0 ? label.slice(5) : ''}</small>
              </div>
            )
          })}
        </div>
        <p>
          {t('今日 Token', 'Tokens today')} {num(now.input + now.output)} · {t('缓存命中', 'Cache hit')}{' '}
          {rate(now.hits, now.input)} · {t('估算节省', 'Estimated savings')}{' '}
          {now.known ? money(now.saved) : '—'}
        </p>
      </section>
      <div className="rankings">
        {ranking(t('模型消费', 'Spend by model'), model.rows)}
        {ranking(t('密钥消费', 'Spend by key'), keys.rows)}
      </div>
      <div className="row between">
        <div className="row">
          Base URL <code>{address}</code>
          <CopyValue value={address} t={t} />
        </div>
        <button onClick={() => go('playground')}>
          {t('打开 Playground', 'Open Playground')}
          <ArrowRight />
        </button>
      </div>
      <section className="panel">
        <div className="row between padded">
          <h3>{t('最近请求', 'Recent requests')}</h3>
          <button onClick={() => go('logs')}>{t('查看全部', 'View all')}</button>
        </div>
        <UsageTable rows={logs.rows.slice(0, 5)} t={t} global={global} />
      </section>
    </>
  )
}
export function Workspace({
  s,
  t,
  page,
  go,
}: { page: string; go: (p: 'logs' | 'playground') => void } & Props) {
  const [all, scope] = useState(false),
    [user, who] = useState(''),
    [days, range] = useState(page === 'stats' ? 30 : 0),
    [group, by] = useState('day')
  const [filters, apply] = useState(() =>
    page === 'logs'
      ? new URLSearchParams(location.search).has('key')
        ? 'key=' + Number(new URLSearchParams(location.search).get('key'))
        : ''
      : '',
  )
  const global = s.me.admin && all
  const base = new URLSearchParams(filters)
  if (global) {
    base.set('scope', 'all')
    if (user) base.set('user', user)
  }
  if (days) {
    base.set('from', String(start(days)))
    base.delete('until')
  }
  if (page === 'stats') {
    base.set('group', group)
    if (!base.has('from')) base.set('from', '0')
  }
  const path = base.toString()
  const bills = page === 'ledger',
    logs = page === 'logs'
  return (
    <div className="personal">
      <div className="row between">
        <div className="row">
          {s.me.admin && (
            <>
              {[false, true].map((v) => (
                <button
                  key={String(v)}
                  aria-pressed={v === all}
                  onClick={() => {
                    scope(v)
                    apply('')
                    who('')
                    by('day')
                  }}
                >
                  {v ? t('全部', 'All') : t('我的', 'Mine')}
                </button>
              ))}
              {global && (
                <select aria-label={t('用户', 'User')} value={user} onChange={(e) => who(e.target.value)}>
                  <option value="">{t('全部用户', 'All users')}</option>
                  {s.users.map((u) => (
                    <option key={u.id} value={u.id}>
                      {u.name}
                    </option>
                  ))}
                </select>
              )}
            </>
          )}
        </div>
        {page !== 'overview' && (
          <div className="row">
            {[1, 7, 30, 0].map((n) => (
              <button
                key={n}
                aria-pressed={days === n}
                onClick={() => {
                  range(n)
                  const f = new URLSearchParams(filters)
                  f.delete('from')
                  f.delete('until')
                  apply(f.toString())
                }}
              >
                {n === 1
                  ? t('今日', 'Today')
                  : n
                    ? n + t(' 天', ' days')
                    : t('自定义 / 全部', 'Custom / all')}
              </button>
            ))}
          </div>
        )}
      </div>
      {page === 'overview' ? (
        <Overview scope={path} s={s} t={t} go={go} />
      ) : (
        <>
          <form
            key={path + global}
            className="row filters"
            onSubmit={(e) => {
              e.preventDefault()
              const q = new URLSearchParams()
              for (const [k, v] of new FormData(e.currentTarget))
                if (typeof v === 'string' && v.trim()) {
                  if (k === 'from' || k === 'until') {
                    const d = new Date(v + 'T00:00:00')
                    if (k === 'until') d.setDate(d.getDate() + 1)
                    q.set(k, String(d.getTime() / 1000))
                  } else q.set(k, v.trim())
                }
              if (!days && !q.has('from') && page === 'stats') q.set('from', '0')
              apply(q.toString())
            }}
          >
            {!days && (
              <>
                <input
                  aria-label={t('开始日期', 'From')}
                  name="from"
                  type="date"
                  defaultValue={Number(base.get('from')) ? dateText(Number(base.get('from'))) : ''}
                />
                <input
                  aria-label={t('结束日期', 'Until')}
                  name="until"
                  type="date"
                  defaultValue={base.has('until') ? dateText(Number(base.get('until')) - 1) : ''}
                />
              </>
            )}
            {!bills && (
              <>
                <input
                  name="model"
                  list="model-list"
                  defaultValue={base.get('model') || ''}
                  placeholder={t('模型', 'Model')}
                />
                <datalist id="model-list">
                  {s.models.map((m) => (
                    <option key={m.id} value={m.name} />
                  ))}
                </datalist>
                {!global && (
                  <select name="key" aria-label={t('密钥', 'Key')} defaultValue={base.get('key') || ''}>
                    <option value="">{t('全部密钥', 'All keys')}</option>
                    {s.keys.map((k) => (
                      <option key={k.id} value={k.id}>
                        {k.name}
                      </option>
                    ))}
                  </select>
                )}
                {global && (
                  <select
                    name="channel"
                    aria-label={t('渠道', 'Channel')}
                    defaultValue={base.get('channel') || ''}
                  >
                    <option value="">{t('全部渠道', 'All channels')}</option>
                    {s.channels.map((c) => (
                      <option key={c.id}>{c.name}</option>
                    ))}
                  </select>
                )}
                <input
                  placeholder={t('协议', 'Protocol')}
                  name="protocol"
                  list="proto"
                  defaultValue={base.get('protocol') || ''}
                />
                <datalist id="proto">
                  {['chat', 'responses', 'messages', 'compact', 'count', 'embeddings'].map((x) => (
                    <option key={x}>{x}</option>
                  ))}
                </datalist>
                {logs && (
                  <>
                    <select
                      name="status"
                      aria-label={t('状态', 'Status')}
                      defaultValue={base.get('status') || ''}
                    >
                      <option value="">{t('所有状态', 'All statuses')}</option>
                      <option value="ok">{t('成功', 'Success')}</option>
                      <option value="error">{t('错误', 'Error')}</option>
                    </select>
                    <input name="request" placeholder="Request ID" defaultValue={base.get('request') || ''} />
                  </>
                )}
              </>
            )}
            <button className="primary">{t('筛选', 'Filter')}</button>
            <button
              type="reset"
              onClick={() => {
                apply('')
                range(page === 'stats' ? 30 : 0)
                who('')
              }}
            >
              {t('重置', 'Reset')}
            </button>
          </form>
          {bills && (
            <p>
              {t(
                '≈ 表示根据已知消费、充值和当前余额推算的历史结余。',
                '≈ indicates historical balances reconstructed from available records.',
              )}
            </p>
          )}
          {page === 'stats' ? (
            <>
              <div className="row">
                {Object.entries({
                  hour: t('小时', 'Hour'),
                  day: t('天', 'Day'),
                  month: t('月', 'Month'),
                  model: t('模型', 'Model'),
                  key: t('密钥', 'Key'),
                  ...(global ? { user: t('用户', 'User'), channel: t('渠道', 'Channel') } : {}),
                }).map(([k, v]) => (
                  <button key={k} aria-pressed={group === k} onClick={() => by(k)}>
                    {v}
                  </button>
                ))}
              </div>
              <Statistics s={s} t={t} path={path} />
            </>
          ) : (
            <Records key={path} s={s} t={t} path={path} global={global} bills={bills} />
          )}
        </>
      )}
    </div>
  )
}

function Examples({ product: p, t }: { product: Product; t: Translate }) {
  const [language, select] = useState('cURL')
  const chat = p.capabilities.includes('chat'),
    messages = p.capabilities.includes('messages'),
    responses = p.capabilities.includes('responses')
  const [protocol, pick] = useState(chat ? 'chat' : responses ? 'responses' : 'messages')
  const base = location.origin + '/v1',
    url = base + '/' + (protocol === 'chat' ? 'chat/completions' : protocol)
  const body = JSON.stringify({
    model: p.name,
    ...(protocol === 'responses'
      ? { input: 'Hello' }
      : { messages: [{ role: 'user', content: 'Hello' }], max_tokens: 256 }),
  })
  const examples: Record<string, string> = {
    cURL:
      'curl ' +
      url +
      ' -H "Authorization: Bearer $CHATS_KEY" -H "Content-Type: application/json" -d \'' +
      body.replaceAll("'", "'\\''") +
      "'",
    Python:
      'import os, requests\nprint(requests.post("' +
      url +
      '", headers={"Authorization": "Bearer "+os.environ["CHATS_KEY"]}, json=' +
      body +
      ').json())',
    'C#':
      'using System.Net.Http.Headers;\nusing System.Text;\nusing var http = new HttpClient();\nhttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Environment.GetEnvironmentVariable("CHATS_KEY"));\nvar response = await http.PostAsync("' +
      url +
      '", new StringContent(' +
      JSON.stringify(body) +
      ', Encoding.UTF8, "application/json"));\nConsole.WriteLine(await response.Content.ReadAsStringAsync());',
    JavaScript:
      'const response = await fetch("' +
      url +
      '", {method:"POST", headers:{"Authorization":"Bearer "+process.env.CHATS_KEY,"Content-Type":"application/json"}, body: JSON.stringify(' +
      body +
      ')});\nconsole.log(await response.json());',
  }
  const quote = (x: string) => "'" + x.replaceAll("'", "'\\''") + "'"
  if (messages)
    examples['Claude Code'] =
      'ANTHROPIC_BASE_URL=' +
      location.origin +
      ' ANTHROPIC_AUTH_TOKEN="$CHATS_KEY" claude --model ' +
      quote(p.name)
  if (responses)
    examples.Codex =
      'model = ' +
      JSON.stringify(p.name) +
      '\nmodel_provider = "chats"\n[model_providers.chats]\nname = "Chats"\nbase_url = "' +
      base +
      '"\nenv_key = "CHATS_KEY"\nwire_api = "responses"'
  if (!chat && !messages && !responses) return null
  return (
    <details>
      <summary>{t('接入示例', 'Examples')}</summary>
      <div className="row">
        <select value={protocol} onChange={(e) => pick(e.target.value)}>
          {['chat', 'responses', 'messages']
            .filter((n) => p.capabilities.includes(n))
            .map((n) => (
              <option key={n}>{n}</option>
            ))}
        </select>
        {Object.keys(examples).map((k) => (
          <button key={k} aria-pressed={language === k} onClick={() => select(k)}>
            {k}
          </button>
        ))}
        <CopyValue value={examples[language]} t={t} />
      </div>
      <pre>{examples[language]}</pre>
    </details>
  )
}
export function Catalog({ s, t, play }: Props & { play: (model: string) => void }) {
  const { rows, error } = useRows<Product>(s, 'catalog')
  return (
    <div className="personal">
      <p>
        {t(
          '按每百万 Token 计价，按次费用单列。多个价格表示不同路由。',
          'Per million tokens plus any per-call fee. Multiple rates reflect route differences.',
        )}
      </p>
      {!rows.length && <p>{error || t('暂无可用模型', 'No models available')}</p>}
      {rows.map((p) => (
        <section className="panel padded" key={p.name}>
          <div className="row between">
            <div className="row">
              <h3>{p.name}</h3>
              <CopyValue value={p.name} t={t} />
              {p.display} {p.context > 0 && <small>{num(p.context)} context</small>}
            </div>
            {p.capabilities.some((x) => ['chat', 'responses', 'messages'].includes(x)) && (
              <button onClick={() => play(p.name)}>
                Playground <ArrowRight />
              </button>
            )}
          </div>
          <div className="row">
            {p.capabilities.map((c) => (
              <span className="badge" key={c}>
                {c}
              </span>
            ))}
          </div>
          {p.prices.map((r, i) => (
            <div className="row prices" key={i}>
              {[
                t('输入', 'Input'),
                t('输出', 'Output'),
                t('缓存读', 'Cache read'),
                t('缓存写', 'Cache write'),
                t('按次', 'Per call'),
              ].map((v, j) => (
                <div key={v}>
                  <small>{v}</small>
                  <strong>{money([r.input, r.output, r.read, r.write, r.fee][j])}</strong>
                </div>
              ))}
            </div>
          ))}
          <Examples product={p} t={t} />
        </section>
      ))}
    </div>
  )
}
