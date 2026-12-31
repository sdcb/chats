import { useEffect, useState, Fragment } from 'react'
import { Download, Pause, Play, Search, RefreshCw } from 'lucide-react'
import { request, elapsed, num, money, type Translate } from './api'
import './diagnostics.css'

type EventRow = {
  id: number
  created: number
  level: string
  kind: string
  event: string
  user: string
  channel: string
  model: string
  status: number
  ms: number
  request: string
  retry: number
  wait: number
  active: number
  input: number | null
  output: number | null
  cached: number
  ttft: number | null
  tps: number | null
  cost: number | null
  decision?: { active: number; capacity: number; mode: string }
}
type Report = {
  rows: EventRow[]
  available: boolean
  dropped: number
  failures: number
  pending: number
  bytes: number
  retentionDays: number
  maxMiB: number
}
const initial = {
  kind: '',
  level: '',
  status: '',
  user: '',
  channel: '',
  model: '',
  'request-id': '',
  slow: '',
  since: '',
}
export function Diagnostics({ t }: { t: Translate }) {
  const [draft, edit] = useState(() => ({
      ...initial,
      'request-id': new URLSearchParams(location.search).get('request-id') ?? '',
    })),
    [query, set] = useState(draft),
    [report, show] = useState<Report>(),
    [live, follow] = useState(false),
    [error, fail] = useState(''),
    [pages, move] = useState<number[]>([]),
    [tick, reload] = useState(0),
    [opened, open] = useState(0)
  const rows = report?.rows ?? []
  const kinds: Record<string, string> = {
    inference: t('推理', 'Inference'),
    http: 'HTTP',
    attempt: t('上游尝试', 'Attempt'),
    queue: t('调度', 'Queue'),
    system: t('系统', 'System'),
  }
  useEffect(() => {
    const abort = new AbortController()
    let timer = 0
    async function refresh() {
      try {
        const params = new URLSearchParams(Object.entries(query).filter(([, value]) => !!value))
        if (pages.length) params.set('before', String(pages.at(-1)))
        const res: Report = await (await request('diagnostics?' + params, undefined, abort.signal)).json()
        if (!abort.signal.aborted) {
          show(res)
          fail('')
        }
      } catch (e) {
        if (!abort.signal.aborted) fail((e as Error).message)
      } finally {
        if (live && !abort.signal.aborted) timer = window.setTimeout(refresh, 2000)
      }
    }
    void refresh()
    return () => {
      abort.abort()
      clearTimeout(timer)
    }
  }, [live, query, pages, tick])
  function search(next: typeof initial) {
    set(next)
    edit(next)
    move([])
    open(0)
  }
  function bind(key: keyof typeof initial) {
    return {
      value: draft[key],
      onChange: (e: { target: { value: string } }) => edit({ ...draft, [key]: e.target.value }),
    }
  }
  function download() {
    const url = URL.createObjectURL(
      new Blob([rows.map((r) => JSON.stringify(r)).join('\n') + '\n'], { type: 'application/x-ndjson' }),
    )
    const a = document.createElement('a')
    a.href = url
    a.download = 'diagnostics.jsonl'
    a.click()
    setTimeout(() => URL.revokeObjectURL(url), 5000)
  }
  return (
    <section className="diagnostics">
      <div className="diag-summary">
        <strong>logs.db</strong>
        {report && (
          <>
            <span className={report.available ? 'yes' : 'no'}>
              {report.available ? t('正常', 'Online') : t('不可用，自动重试中', 'Unavailable, retrying')}
            </span>
            <span>
              {(report.bytes / 1048576).toFixed(1)} / {report.maxMiB} MiB
            </span>
            <span>
              {report.retentionDays} {t('天', 'days')}
            </span>
            <span>
              {t('待写入', 'Pending')} {num(report.pending)}
            </span>
            <span className={report.dropped ? 'no' : ''}>
              {t('丢弃', 'Dropped')} {num(report.dropped)}
            </span>
            <span>
              {t('写入故障', 'Failures')} {num(report.failures)}
            </span>
          </>
        )}
        <div className="row">
          <button onClick={() => reload((n) => n + 1)} title={t('刷新日志', 'Refresh events')}>
            <RefreshCw />
          </button>
          <button
            aria-pressed={live}
            onClick={() => {
              move([])
              follow(!live)
            }}
          >
            {live ? <Pause /> : <Play />}
            {live ? t('暂停', 'Pause') : t('实时跟踪', 'Follow')}
          </button>
          <button disabled={!rows.length} onClick={download}>
            <Download />
            {t('导出本页', 'Export page')}
          </button>
        </div>
      </div>
      <form
        onSubmit={(e) => {
          e.preventDefault()
          search(draft)
        }}
      >
        <select aria-label={t('类型', 'Kind')} {...bind('kind')}>
          <option value="">{t('全部类型', 'All kinds')}</option>
          {Object.entries(kinds).map(([k, v]) => (
            <option key={k} value={k}>
              {v}
            </option>
          ))}
        </select>
        <select aria-label={t('级别', 'Level')} {...bind('level')}>
          <option value="">{t('全部级别', 'All levels')}</option>
          <option value="info">{t('信息', 'Info')}</option>
          <option value="warning">{t('警告', 'Warning')}</option>
          <option value="error">{t('错误', 'Error')}</option>
        </select>
        <select aria-label={t('时间范围', 'Time range')} {...bind('since')}>
          <option value="">{t('全部时间', 'Any time')}</option>
          {['5m', '30m', '1h', '6h', '24h', '7d'].map((x) => (
            <option key={x}>{x}</option>
          ))}
        </select>
        {(
          [
            ['status', t('状态码', 'Status')],
            ['user', t('用户', 'User')],
            ['model', t('模型', 'Model')],
            ['channel', t('渠道', 'Channel')],
            ['slow', t('慢请求 ≥ 5s', 'Slow ≥ 5s')],
            ['request-id', t('请求 ID', 'Request ID')],
          ] as const
        ).map(([k, v]) => (
          <input key={k} placeholder={v} aria-label={v} {...bind(k)} />
        ))}
        <button className="primary">
          <Search />
          {t('查询', 'Search')}
        </button>
        <button type="button" onClick={() => search(initial)}>
          {t('重置', 'Reset')}
        </button>
      </form>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div className="tablewrap panel">
        <table>
          <thead>
            <tr>
              {[
                t('时间', 'Time'),
                t('类型', 'Kind'),
                t('事件', 'Event'),
                t('状态', 'Status'),
                t('耗时', 'Duration'),
                t('用户', 'User'),
                t('模型', 'Model'),
                t('渠道', 'Channel'),
                'TTFT',
                'TPS',
                t('请求 ID', 'Request ID'),
              ].map((x) => (
                <th key={x}>{x}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.map((r) => (
              <Fragment key={r.id}>
                <tr onClick={() => open(opened === r.id ? 0 : r.id)}>
                  <td>
                    {new Date(r.created).toLocaleString(undefined, {
                      month: '2-digit',
                      day: '2-digit',
                      hour: '2-digit',
                      minute: '2-digit',
                      second: '2-digit',
                      hour12: false,
                    })}
                  </td>
                  <td>{kinds[r.kind]}</td>
                  <td>
                    <button className="bare" aria-expanded={opened === r.id}>
                      {r.event}
                    </button>
                  </td>
                  <td className={'diag-' + r.level}>{r.status || '—'}</td>
                  <td>{elapsed(r.ms)}</td>
                  <td>{r.user || '—'}</td>
                  <td>{r.model || '—'}</td>
                  <td>{r.channel || '—'}</td>
                  <td>{elapsed(r.ttft)}</td>
                  <td>{r.tps ?? '—'}</td>
                  <td>
                    {r.request ? (
                      <button
                        className="bare"
                        title={r.request}
                        onClick={(e) => {
                          e.stopPropagation()
                          follow(false)
                          search({ ...initial, 'request-id': r.request })
                        }}
                      >
                        {r.request.slice(0, 10)}
                      </button>
                    ) : (
                      '—'
                    )}
                  </td>
                </tr>
                {opened === r.id && (
                  <tr>
                    <td colSpan={11}>
                      <div className="diag-details">
                        <code>{r.request}</code>
                        {r.kind === 'inference' && (
                          <>
                            <span>
                              In {r.input ?? '—'} · Cached {r.cached} · Out {r.output ?? '—'}
                            </span>
                            <span>
                              {t('费用', 'Cost')} {r.cost === null ? '—' : money(r.cost)}
                            </span>
                            <span>
                              {t('重试', 'Retries')} {r.retry}
                            </span>
                          </>
                        )}
                        <span>
                          {t('排队', 'Wait')} {r.wait} ms
                        </span>
                        <span>
                          {t('并发', 'Active')} {r.active}
                        </span>
                        {r.decision && (
                          <span>
                            {r.decision.mode} {r.decision.active}/{r.decision.capacity}
                          </span>
                        )}
                      </div>
                    </td>
                  </tr>
                )}
              </Fragment>
            ))}
          </tbody>
        </table>
        {report && !rows.length && <p>{t('暂无匹配记录', 'No matching events')}</p>}
      </div>
      <div className="row">
        <span>
          {t('本页', 'Rows')} {rows.length}
        </span>
        <button disabled={!pages.length} onClick={() => move((p) => p.slice(0, -1))}>
          {t('上一页', 'Previous')}
        </button>
        <button
          disabled={live || rows.length < 100}
          onClick={() => move((p) => [...p, rows[rows.length - 1].id])}
        >
          {t('下一页', 'Next')}
        </button>
      </div>
    </section>
  )
}
