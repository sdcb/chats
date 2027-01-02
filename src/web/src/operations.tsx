import { useState, type ReactNode } from 'react'
import { request, elapsed, time, type State, type Translate } from './api'

import {probeSource,type ProbeDiagnostic} from './capabilities'

const blank = {
  name: '',
  models: [] as number[],
  channels: [] as number[],
  mode: 'shadow',
  target: 8,
  limit: 12,
  reserve: 1,
  perUser: 0,
  maxQueue: 16,
  waitSeconds: 5,
  rpm: 0,
}
type Pool = typeof blank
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
  const [p, edit] = useState(blank),
    [busy, setBusy] = useState(false)
  const m = r.metrics
  async function send(path: string, body: unknown) {
    setBusy(true)
    try {
      await request(path, body)
      fail('')
      await load()
      if (path === 'pools') edit(blank)
    } catch (e) {
      fail((e as Error).message)
    } finally {
      setBusy(false)
    }
  }
  const fields = {
    target: t('目标并发', 'Target'),
    limit: t('硬上限', 'Limit'),
    reserve: t('新用户保留', 'Reserved'),
    perUser: t('单用户上限', 'User limit'),
    maxQueue: t('队列长度', 'Queue size'),
    waitSeconds: t('等待秒数', 'Wait (s)'),
    rpm: t('单用户 RPM', 'User RPM'),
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
      {view === 1 &&
        table(
          pool,
          [t('名称', 'Name'), model, channel, t('模式', 'Mode'), ...Object.values(fields), ''],
          r.pools.map((x) => [
            x.name,
            x.models.map((i) => name('model', i)).join(', ') || '*',
            x.channels.map((i) => name('channel', i)).join(', ') || '*',
            modes[x.mode],
            ...Object.keys(fields).map((k) => x[k as keyof typeof fields]),
            <button onClick={() => edit(x)}>{t('编辑', 'Edit')}</button>,
          ]),
        )}
      <section hidden={view !== 1} className="panel padded">
        <form
          onSubmit={(e) => {
            e.preventDefault()
            void send('pools', p)
          }}
        >
          <div className="pool-fields">
            <label>
              {t('池名称（同名覆盖）', 'Pool name (upsert)')}
              <input
                name="pool-name"
                required
                value={p.name}
                onChange={(e) => edit({ ...p, name: e.target.value })}
              />
            </label>
            <label>
              {t('模式', 'Mode')}
              <select value={p.mode} onChange={(e) => edit({ ...p, mode: e.target.value })}>
                {['off', 'shadow', 'enforce'].map((k) => (
                  <option value={k} key={k}>
                    {modes[k]}
                  </option>
                ))}
              </select>
            </label>
            {(Object.keys(fields) as (keyof typeof fields)[]).map((k) => (
              <label key={k}>
                {fields[k]}
                <input
                  type="number"
                  min={k === 'target' || k === 'limit' ? 1 : 0}
                  required
                  value={p[k]}
                  onChange={(e) => edit({ ...p, [k]: +e.target.value })}
                />
              </label>
            ))}
          </div>
          {(['models', 'channels'] as const).map((k) => (
            <fieldset key={k}>
              <legend>{k === 'models' ? model : channel}</legend>
              <div className="row">
                {s[k].map((x) => (
                  <label className="check" key={x.id}>
                    <input
                      type="checkbox"
                      checked={p[k].includes(x.id)}
                      onChange={(e) =>
                        edit({
                          ...p,
                          [k]: e.target.checked ? [...p[k], x.id] : p[k].filter((i) => i !== x.id),
                        })
                      }
                    />
                    {x.name}
                  </label>
                ))}
              </div>
            </fieldset>
          ))}
          <p>
            {t(
              '各组留空匹配全部，同时指定模型和渠道时取交集。单用户上限或 RPM 为 0 时不限，队列长度或等待为 0 时不排队。',
              'Empty groups match all. Model and channel filters intersect. Zero disables a user cap or RPM. Zero wait or queue size disables waiting.',
            )}
          </p>
          <button disabled={busy} className="primary" id="save-pool">
            {t('保存并发池', 'Save pool')}
          </button>
        </form>
      </section>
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
            a.diagnostic ? a.diagnostic.httpStatus ?? '—' : a.status,
            elapsed(a.latency),
            a.diagnostic ? [probeSource(a.diagnostic.source,t),a.diagnostic.code,a.detail].filter(Boolean).join(' · ') : a.detail,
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
