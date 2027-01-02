import { useState, useEffect, type ReactNode } from 'react'
import { request, manage, money, num, time, elapsed, type State, type Translate } from './api'

type Policy = { scope: string; target: number; capacity: number; fair: boolean; mode: string }
type Rank = {
  label: string
  requests: number
  errors: number
  input: number
  output: number
  cached: number
  revenue: number
  expense: number
  latency: number
}
import { Operations, type Live } from './operations'
type Perf = {
  mode: string; queue: number; oldestMs: number; writes: number; commits: number; healthy: boolean
  inferenceSql: number; managedBytes: number; users: number; keys: number; models: number; diskFree: number; walBytes: number
  stages: Record<string, { count: number; avgMs: number; p50Ms: number; p95Ms: number; p99Ms: number }>
}
type Report = Live & {
  active: {
    request: string
    protocol: string
    model: number
    channel: number
    key: number
    user: number
    started: number
  }[]
  policies: Policy[]
  decisions: (Policy & { user: number; created: number; active: number; request: string })[]
  users: Rank[]
  models: Rank[]
  channels: Rank[]
  health: {
    channel: number
    lastSuccess?: number
    lastFailure?: number
    httpStatus: number
    failures: number
  }[]
  pending: {
    userId: number
    request: string
    model: string
    created: number
    reserved: number
    pricing: string
  }[]
  audit: { created: number; actor: number; action: string; target: number }[]
}
const fresh: Policy = { scope: 'global', target: 0, capacity: 8, fair: true, mode: 'shadow' }
export function Monitor({
  s,
  t,
  inspect,
}: {
  s: State
  t: Translate
  inspect: (c: State['channels'][number]) => void
}) {
  const [perf, performance] = useState<Perf>()
  const [view, switchView] = useState(Number(sessionStorage.monitorTab) || 0)
  const [report, set] = useState<Report>(),
    [error, fail] = useState(''),
    [policy, edit] = useState(fresh)
  const [tab, select] = useState<'users' | 'models' | 'channels'>('users')
  const scopes: Record<string, string> = {
    global: t('全局', 'Global'),
    user: t('用户', 'User'),
    key: 'API Key',
    model: t('模型', 'Model'),
    channel: t('渠道', 'Channel'),
  }
  const modes: Record<string, string> = {
    queued: t('已排队', 'Queued'),
    rejected: t('拒绝', 'Rejected'),
    off: t('停用', 'Off'),
    shadow: t('影子', 'Shadow'),
    enforce: t('执行', 'Enforce'),
  }
  const options: Record<string, { id: number; name: string }[]> = {
    user: s.users,
    key: s.keys.map((k) => ({ ...k, name: k.name + ' · ' + k.prefix })),
    channel: s.channels,
    model: s.models,
    global: [],
  }
  const name = (key: string, id: number) =>
    options[key]?.find((x) => x.id === id)?.name ?? (id ? '#' + id : '—')
  async function settle(id: string, userId: number) {
    const value = prompt(
      t('实际扣费金额（百万分之一单位），输入 0 解除冻结', 'Charge in millionths, enter 0 to release hold'),
    )
    if (value === null) return
    if (!/^\d{1,13}$/.test(value) || Number(value) > 1e12) {
      fail(t('金额无效', 'Invalid amount'))
      return
    }
    const amount = Number(value)
    if (
      !confirm(
        name('user', userId) +
          ' · ' +
          id +
          '\n' +
          (amount
            ? t('确认扣费 ', 'Confirm charge ') + money(amount)
            : t('确认释放冻结金额？', 'Release hold?')),
      )
    )
      return
    try {
      await request('settle/' + id, { amount })
      fail('')
      await load()
    } catch (e) {
      fail((e as Error).message)
    }
  }
  async function load() {
    try {
      if (view === 6) performance(await (await request('performance')).json())
      else set(await (await request('monitor')).json())
    } catch (e) {
      fail((e as Error).message)
    }
  }
  useEffect(() => {
    void load()
    const timer = setInterval(() => void load(), 5000)
    return () => clearInterval(timer)
  }, [view])
  function table(title: string, labels: string[], rows: ReactNode[][]) {
    return (
      <section className="panel">
        <h3 className="padded">{title}</h3>
        <div className="tablewrap">
          <table>
            <thead>
              <tr>
                {labels.map((x) => (
                  <th key={x}>{x}</th>
                ))}
              </tr>
            </thead>
            <tbody>
              {rows.map((row, i) => (
                <tr key={i}>
                  {row.map((x, j) => (
                    <td key={j}>{x}</td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        {!rows.length && <p className="padded">{t('暂无记录', 'No entries')}</p>}
      </section>
    )
  }
  const user = scopes.user,
    channel = scopes.channel,
    model = scopes.model,
    at = t('时间', 'Time'),
    limit = t('并发上限', 'Capacity'),
    mode = t('模式', 'Mode'),
    target = t('对象', 'Target')
  return (
    <div className="monitor">
      <div className="tabs">
        {[
          t('实时监控', 'Live'),
          t('并发策略', 'Policies'),
          t('限流记录', 'Decisions'),
          t('渠道健康', 'Health'),
          t('对账', 'Settlement'),
          t('操作审计', 'Audit'),
          t('网关性能', 'Performance'),
        ].map((title, i) => (
          <button
            key={i}
            aria-pressed={view === i}
            onClick={() => {
              sessionStorage.monitorTab = String(i)
              switchView(i)
            }}
          >
            {title}
          </button>
        ))}
      </div>
      {error && <p className="error">{error}</p>}
      {view === 6 && perf && <>
        {!perf.healthy && <p className="error">{t('计费异常，已暂停新请求', 'Billing unavailable. Admission paused.')}</p>}
        {table(t('推理阶段 · 最近 4096 个样本 (ms)', 'Inference · last 4,096 samples (ms)'),
          [t('阶段','Stage'), t('累计','Total'), t('平均','Mean'),'P50','P95','P99'],
          Object.entries(perf.stages).map(([id, m]) => [
            ({auth:t('身份验证','Authentication'),routing:t('路由','Routing'),admission:t('并发准入（含排队）','Admission incl. queue'),
              reservation:t('额度预留','Reservation'),upstreamHeaders:t('等待上游响应头','Upstream headers'),
              settlement:t('结算','Settlement'),commit:t('批事务提交','Batch commit')} as Record<string,string>)[id] || id,
            num(m.count), ...[m.avgMs,m.p50Ms,m.p95Ms,m.p99Ms].map(v=>v.toFixed(3))]))}
        {table(t('计费写入','Billing writer'),[t('模式','Mode'),t('队列','Queue'),t('最老等待','Oldest'),t('写入项','Items'),t('提交','Commits'),t('推理线程 SQL','Inference SQL')],
          [[perf.mode,perf.queue,perf.oldestMs+' ms',num(perf.writes),num(perf.commits),num(perf.inferenceSql)]])}
        {table(t('内存与磁盘','Memory and disk'),[t('用户','Users'),t('密钥','Keys'),t('模型','Models'),t('托管堆','Managed heap'),'WAL',t('磁盘可用','Free disk')],
          [[perf.users,perf.keys,perf.models,...[perf.managedBytes,perf.walBytes,perf.diskFree].map(v=>(v/1048576).toFixed(1)+' MiB')]])}
      </>}
      {report && (
        <Operations
          inspect={inspect}
          view={view}
          report={report}
          s={s}
          t={t}
          name={name}
          modes={modes}
          table={table}
          load={load}
          fail={fail}
        />
      )}
      {view === 1 && (
        <section className="panel padded">
          <h3>{t('并发策略', 'Concurrency policy')}</h3>
          <form
            className="row"
            onSubmit={async (e) => {
              e.preventDefault()
              try {
                await manage('policy', policy)
                fail('')
                await load()
              } catch (ex) {
                fail((ex as Error).message)
              }
            }}
          >
            <label>
              {t('范围', 'Scope')}
              <select
                value={policy.scope}
                onChange={(e) =>
                  edit({ ...policy, scope: e.target.value, target: options[e.target.value][0]?.id ?? 0 })
                }
              >
                {Object.entries(scopes).map(([k, v]) => (
                  <option value={k} key={k}>
                    {v}
                  </option>
                ))}
              </select>
            </label>
            {policy.scope !== 'global' && (
              <label>
                {target}
                <select
                  required
                  value={policy.target}
                  onChange={(e) => edit({ ...policy, target: +e.target.value })}
                >
                  {options[policy.scope].map((x) => (
                    <option value={x.id} key={x.id}>
                      {x.name}
                    </option>
                  ))}
                </select>
              </label>
            )}
            <label>
              {limit}
              <input
                type="number"
                min={1}
                max={100000}
                value={policy.capacity || ''}
                required
                onChange={(e) => edit({ ...policy, capacity: +e.target.value })}
              />
            </label>
            <label>
              {mode}
              <select value={policy.mode} onChange={(e) => edit({ ...policy, mode: e.target.value })}>
                {Object.entries(modes)
                  .slice(2)
                  .map(([k, v]) => (
                    <option key={k} value={k}>
                      {v}
                    </option>
                  ))}
              </select>
            </label>
            <label className="check">
              <input
                type="checkbox"
                checked={policy.fair}
                onChange={(e) => edit({ ...policy, fair: e.target.checked })}
              />
              {t('动态均分', 'Fair share')}
            </label>
            <button className="primary">{t('保存策略', 'Save policy')}</button>
          </form>
          <p>
            {t(
              '影子模式只记录。执行模式超限时返回 429，建议 1 秒后重试。每 5 秒刷新。',
              'Shadow only records decisions. Enforce returns 429 with Retry-After 1. Refreshes every 5s.',
            )}
          </p>
        </section>
      )}
      {report && (
        <>
          {view === 1 &&
            table(
              t('生效配置', 'Configured policies'),
              [t('范围', 'Scope'), target, limit, mode, t('动态', 'Fair'), ''],
              report.policies.map((p) => [
                scopes[p.scope],
                name(p.scope, p.target),
                p.capacity,
                modes[p.mode],
                p.fair ? '✓' : '—',
                <button onClick={() => edit(p)}>{t('编辑', 'Edit')}</button>,
              ]),
            )}
          {view === 0 &&
            table(
              t('实时并发', 'Live requests') + ' · ' + report.active.length,
              [user, model, channel, 'API', at, 'ID'],
              report.active.map((a) => [
                name('user', a.user),
                name('model', a.model),
                name('channel', a.channel),
                a.protocol,
                time(a.started),
                a.request,
              ]),
            )}
          {view === 2 &&
            table(
              t('限流记录', 'Admission decisions'),
              [at, user, target, mode, t('占用 / 限额', 'Active / limit'), 'ID'],
              report.decisions.map((d) => [
                time(d.created),
                name('user', d.user),
                scopes[d.scope] ? scopes[d.scope] + ' ' + name(d.scope, d.target) : d.scope,
                modes[d.mode],
                d.active + ' / ' + d.capacity,
                d.request,
              ]),
            )}
          {view === 3 &&
            table(
              t('渠道健康', 'Channel health'),
              [
                channel,
                'HTTP',
                t('连续失败', 'Failures'),
                t('上次成功', 'Last success'),
                t('上次失败', 'Last error'),
              ],
              report.health.map((h) => [
                name('channel', h.channel),
                h.httpStatus,
                h.failures,
                h.lastSuccess ? time(h.lastSuccess) : '—',
                h.lastFailure ? time(h.lastFailure) : '—',
              ]),
            )}
          {view === 0 && (
            <div className="row">
              {(['users', 'models', 'channels'] as const).map((k, i) => (
                <button className={tab === k ? 'primary' : ''} key={k} onClick={() => select(k)}>
                  {[user, model, channel][i]}
                </button>
              ))}
            </div>
          )}
          {view === 0 &&
            table(
              t('近 24 小时 · 前 50', 'Last 24 hours · Top 50'),
              [
                target,
                t('请求', 'Requests'),
                t('错误', 'Errors'),
                t('输入 / 输出', 'In / Out'),
                t('缓存命中', 'Cache hit'),
                t('收入', 'Revenue'),
                t('成本', 'Cost'),
                t('平均耗时', 'Avg duration'),
              ],
              report[tab].map((r) => [
                r.label,
                num(r.requests),
                num(r.errors),
                num(r.input) + ' / ' + num(r.output),
                r.input ? ((100 * r.cached) / r.input).toFixed(2) + '%' : '—',
                money(r.revenue),
                money(r.expense),
                elapsed(r.latency),
              ]),
            )}
          {view === 4 &&
            table(
              t('待对账', 'Pending reconciliation'),
              [at, user, model, t('冻结', 'Held'), 'ID', ''],
              report.pending.map((p) => [
                time(p.created),
                name('user', p.userId),
                p.model,
                money(p.reserved),
                <code title={p.pricing}>{p.request}</code>,
                s.me.role === 100 || s.users.some((u) => u.id === p.userId && u.role === 1) ? (
                  <button onClick={() => settle(p.request, p.userId)}>{t('核销', 'Settle')}</button>
                ) : null,
              ]),
            )}
          {view === 5 &&
            table(
              t('操作审计', 'Audit log'),
              [at, user, t('操作', 'Action'), 'ID'],
              report.audit.map((a) => [time(a.created), name('user', a.actor), a.action, a.target]),
            )}
        </>
      )}
    </div>
  )
}
