import { useState, type ReactNode } from 'react'
import { request, elapsed, time, type State, type Translate } from './api'

import { probeSource, type ProbeDiagnostic } from './capabilities'

export const blank = {
  name: '',
  models: [] as number[],
  channels: [] as number[],
  mode: 'shadow',
  target: 8,
  limit: 12,
  reserve: 1,
  perUser: 0,
  maxQueuedPerUser: 0,
  maxQueue: 16,
  waitSeconds: 5,
  rpm: 0,
}
export type Pool = typeof blank
export type Live = {
  pools: Pool[]
  waiting: {
    request: { user: number; model: number; channel: number; request: string }
    pools: string[]
    since: number
  }[]
  probes: {
    channel: number
    protocol: string
    created: number
    latency: number
    detail: string
    diagnostic?: ProbeDiagnostic
    status: number
  }[]
  circuits: { channel: number; protocol: string; retryAt: number; testing: boolean }[]
  metrics: {
    samples: number
    p50: number | null
    p95: number | null
    p99: number | null
    decodeTps?: number
    retries: number
    waitingMs: number
  }
}

export function Operations({
  inspect,
  view,
  report: r,
  s,
  t,
  name,
  modes,
  table,
  load,
  fail,
}: {
  view: number
  inspect: (c: State['channels'][number]) => void
  report: Live
  s: State
  t: Translate
  name: (k: string, id: number) => string
  modes: Record<string, string>
  table: (title: string, labels: string[], rows: ReactNode[][]) => ReactNode
  load: () => Promise<void>
  fail: (msg: string) => void
}) {
  const [busy, setBusy] = useState(false)
  const m = r.metrics
  async function send(path: string, body: unknown) {
    setBusy(true)
    try {
      await request(path, body)
      fail('')
      await load()
    } catch (e) {
      fail((e as Error).message)
    } finally {
      setBusy(false)
    }
  }
  const user = t('用户', 'User'),
    model = t('模型', 'Model'),
    channel = t('渠道', 'Channel'),
    pool = t('共享并发池', 'Shared pools')
  return (
    <>
      {view === 0 &&
        table(
          t('近 24 小时 · 最近一万次请求', 'Last 24h · latest 10,000 requests'),
          ['TTFT n', 'P50', 'P95', 'P99', 'tok/s', t('重试', 'Retries'), t('累计排队', 'Total wait')],
          [
            [
              m.samples,
              elapsed(m.p50),
              elapsed(m.p95),
              elapsed(m.p99),
              m.decodeTps ?? '—',
              m.retries,
              elapsed(m.waitingMs),
            ],
          ],
        )}
      {view === 0 &&
        table(
          t('排队中', 'Waiting') + ' · ' + r.waiting.length,
          [user, model, channel, pool, t('入队时间', 'Queued at'), 'ID'],
          r.waiting.map((w) => [
            name('user', w.request.user),
            name('model', w.request.model),
            name('channel', w.request.channel),
            w.pools.join(', '),
            time(w.since),
            w.request.request,
          ]),
        )}
      <section hidden={view !== 3} className="panel padded">
        <h3>{t('渠道探测', 'Channel probes')}</h3>
        <form
          className="row"
          onSubmit={(e) => {
            e.preventDefault()
            const values = new FormData(e.currentTarget)
            const channel = Number(values.get('channel'))
            if (values.get('suite') === 'full') {
              inspect(s.channels.find((c) => c.id === channel)!)
              return
            }
            void send('probe', { channel, suite: 'light' })
          }}
        >
          <select name="channel" required>
            {s.channels.map((c) => (
              <option value={c.id} key={c.id}>
                {c.name}
              </option>
            ))}
          </select>
          <select name="suite">
            <option value="light">{t('健康检查', 'Health')}</option>
            <option value="full">{t('打开协议能力', 'Open protocol capabilities')}</option>
          </select>
          <button disabled={busy || !s.channels.length}>{t('执行探测', 'Run probe')}</button>
        </form>
      </section>
      {view === 3 &&
        table(
          t('最近探测结果', 'Latest probes'),
          [channel, 'API', 'HTTP', t('耗时', 'Latency'), t('结果', 'Result'), t('时间', 'Time')],
          r.probes.map((a) => [
            name('channel', a.channel),
            a.protocol,
            a.diagnostic ? (a.diagnostic.httpStatus ?? '—') : a.status,
            elapsed(a.latency),
            a.diagnostic
              ? [probeSource(a.diagnostic.source, t), a.diagnostic.code, a.detail].filter(Boolean).join(' · ')
              : a.detail,
            time(a.created),
          ]),
        )}
      {view === 3 &&
        table(
          t('已熔断', 'Open circuits'),
          [channel, 'API', t('重试时间', 'Retry at')],
          r.circuits.map((a) => [
            name('channel', a.channel),
            a.protocol,
            a.testing ? t('试探中', 'Testing') : time(a.retryAt),
          ]),
        )}
    </>
  )
}
