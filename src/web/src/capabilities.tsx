import { Fragment, useEffect, useRef, useState } from 'react'
import { request, elapsed, time, type Translate, type Channel } from './api'

import definitions from './capability-definitions.json'

const byId = new Map(definitions.map((d) => [d.id, d]))
export const groups: Record<string, string[]> = {}
for (const d of definitions) (groups[d.family] ??= []).push(d.id)
const independent = new Set(definitions.filter((d) => !d.parent).map((d) => d.id))
export function caption(id: string, t?: Translate) {
  const def = byId.get(id)
  if (t && def?.search === 'web') return t('联网搜索', 'Web Search')
  if (t && def?.search === 'tool') return t('工具搜索', 'Tool Search')
  return def?.label ?? id
}

export function ProtocolFields({ value, t }: { value: string; t: Translate }) {
  const [selected, set] = useState(value.split(',').filter(Boolean))
  function toggle(id: string, family: string, enabled: boolean) {
    const next = new Set(selected)
    if (enabled) {
      next.add(id)
      if (!independent.has(id)) next.add(family)
    } else {
      next.delete(id)
      if (id === family) for (const sub of groups[id]) if (!independent.has(sub)) next.delete(sub)
    }
    set([...next])
  }
  return (
    <fieldset>
      <legend>{t('允许的协议能力', 'Allowed capabilities')}</legend>
      {Object.entries(groups).map(([family, keys]) => (
        <div key={family} className="family">
          {keys.map((id) => (
            <label key={id} className="check">
              <input
                name="protocol"
                type="checkbox"
                value={id}
                checked={selected.includes(id)}
                onChange={(e) => toggle(id, family, e.target.checked)}
              />
              {caption(id, t)}
            </label>
          ))}
        </div>
      ))}
      <p>
        {t(
          '留空不限制。勾选后只允许所选能力，不能解除渠道或模型的禁令。',
          'Leave blank for no restriction. Selected capabilities form an allowlist and cannot lift bans.',
        )}
      </p>
    </fieldset>
  )
}

export type ProbeDiagnostic = {
  source: string
  kind: string
  summary: string
  code?: string
  errorType?: string
  field?: string
  httpStatus?: number
  retryStatus?: number
}

export function probeSource(source: string, t: Translate) {
  const names: Record<string, string> = {
    http: t('上游 HTTP', 'Upstream HTTP'),
    store: t('保存响应', 'Store response'),
    handshake: t('WebSocket 握手', 'WebSocket handshake'),
    ws: t('WebSocket 协议', 'WebSocket protocol'),
    format: t('响应格式', 'Response format'),
    usage: t('用量校验', 'Usage validation'),
    connection: t('连接失败', 'Connection failed'),
    timeout: t('超时', 'Timeout'),
    config: t('配置', 'Configuration'),
  }
  return names[source] ?? source
}

function codeLabel(d: ProbeDiagnostic, t: Translate) {
  if (d.source === 'http' || d.source === 'store' || (d.source === 'handshake' && d.httpStatus))
    return d.httpStatus
  if (d.source === 'ws') return 'WS'
  return d.httpStatus ? 'HTTP ' + d.httpStatus : t('本地', 'Local')
}

type Row = {
  diagnostic?: ProbeDiagnostic
  id: string
  detected: string
  override: string
  status?: number
  latency?: number
  checked?: number
}
type Observation = {
  detected: string
  diagnostic?: ProbeDiagnostic
  status: number
  latency: number
  created: number
  detail: string
}
type Update = { model: string; check: string; result?: Observation; receipt?: string }
type RecordSet = { edits: Map<string, string>; observed: Map<string, Update> }
export type Reviews = Map<string, RecordSet>
export function collect(reviews: Reviews) {
  return Array.from(reviews, ([model, value]) => ({
    model,
    overrides: Object.fromEntries(value.edits),
    receipts: Array.from(value.observed.values(), (x) => x.receipt),
  }))
}
const token = (m: string, k: string) => JSON.stringify([m, k])
export function Capabilities({
  c,
  known,
  t,
  form,
  active,
  reviews,
  running,
  controller,
  dirty,
  reset,
  defaults,
  changeDefaults,
  startOnModel,
  bind,
}: {
  c: Partial<Channel>
  known: string[]
  t: Translate
  form: React.RefObject<HTMLFormElement | null>
  active: boolean
  reviews: Reviews
  running: (value: boolean) => void
  controller: React.RefObject<AbortController | null>
  dirty: () => void
  reset: boolean
  defaults: string[]
  changeDefaults: (values: string[]) => void
  startOnModel: boolean
  bind: (model: string) => void
}) {
  const [folds, fold] = useState<Record<string, boolean>>({})
  const [paid, setPaid] = useState(false)
  const checks = definitions.filter((d) => !d.probe || (paid && d.probe === 'paid')).map((d) => d.id)
  const [scope, setScope] = useState<'defaults' | 'model' | 'manual'>(
    startOnModel ? (known.length ? 'model' : 'manual') : 'defaults',
  )
  const [model, setModel] = useState(known[0] ?? ''),
    [manual, typeModel] = useState(''),
    [options, choices] = useState([...new Set(known)]),
    [selected, select] = useState<string[]>([]),
    [error, fail] = useState(''),
    [notice, notify] = useState(''),
    [busy, wait] = useState(''),
    [pending, setPending] = useState(new Map<string, string>()),
    [total, count] = useState(0),
    [baseline, set] = useState<{ name: string; rows: Row[] }>(),
    [, refresh] = useState(0)
  const id = c.id ?? 0,
    revision = c.revision ?? 0
  const name = scope === 'defaults' ? '' : (scope === 'manual' ? manual : model).trim()
  function choose(value: string) {
    setModel(value)
    setScope('model')
    fail('')
  }
  const rows = baseline?.name === name ? baseline.rows : []
  useEffect(() => {
    if (!active || !name || !id) return
    const abort = new AbortController()
    const timer = setTimeout(async () => {
      try {
        const report = await (
          await request('capabilities', { action: 'read', channel: id, model: name }, abort.signal)
        ).json()
        if (report.revision !== revision)
          throw Error(t('渠道已更新，请重新打开', 'Channel changed. Reopen the editor.'))
        if (!abort.signal.aborted) {
          const rows = reset
            ? report.rows.map(({ id, override }: Row) => ({ id, override, detected: 'unknown' }))
            : report.rows
          set({ name, rows })
        }
      } catch (e) {
        if (!abort.signal.aborted) fail((e as Error).message)
      }
    }, 160)
    return () => {
      clearTimeout(timer)
      abort.abort()
    }
  }, [name, id, active, revision, reset])
  useEffect(() => () => controller.current?.abort(), [controller])
  function record(m: string) {
    let review = reviews.get(m)
    if (!review) {
      review = { edits: new Map(), observed: new Map() }
      reviews.set(m, review)
      choices((old) => (old.includes(m) ? old : [...old, m]))
    }
    dirty()
    refresh((v) => v + 1)
    return review
  }
  function handle(update: Update) {
    const key = token(update.model, update.check)
    if (update.result && update.receipt) record(update.model).observed.set(update.check, update)
    setPending((old) => {
      const next = new Map(old)
      if (update.result) next.delete(key)
      else next.set(key, 'running')
      return next
    })
  }
  async function start(action: 'discover' | 'probe', models: string[] = [name], tasks = checks) {
    if (controller.current || !form.current) return
    const data = new FormData(form.current)
    const baseUrl = String(data.get('url') || '').trim()
    if (!baseUrl) {
      fail(t('请先填写基本配置中的 Base URL', 'Enter a Base URL in Basics first.'))
      return
    }
    if (action === 'probe' && (models.length > 32 || models.some((m) => !m || m.length > 256))) {
      fail(t('请选择 1–32 个有效模型', 'Choose 1–32 valid models'))
      return
    }
    const abort = (controller.current = new AbortController())
    wait(action)
    running(true)
    fail('')
    notify('')
    const todo = models.flatMap((m) => tasks.map((k) => token(m, k)))
    count(action === 'probe' ? todo.length : 0)
    setPending(new Map(todo.map((k) => [k, 'waiting'])))
    try {
      const res = await request(
        'channels/' + action,
        {
          channel: id,
          revision,
          baseUrl,
          secret: data.has('clear') ? '' : data.get('secret') || null,
          models,
          checks: tasks,
        },
        abort.signal,
      )
      if (action === 'discover') {
        const items: string[] = await res.json()
        if (abort.signal.aborted) return
        choices([...new Set([...known, ...reviews.keys(), ...items, ...(model ? [model] : [])])])
        if (!name && items.length) choose(items[0])
        notify(t('发现模型数 ', 'Discovered models ') + items.length)
      } else {
        const reader = res.body!.pipeThrough(new TextDecoderStream()).getReader()
        let buffer = '',
          completed = 0
        for (;;) {
          const { value, done } = await reader.read()
          if (done || abort.signal.aborted) break
          const lines = (buffer + value).split('\n')
          buffer = lines.pop()!
          for (const line of lines) {
            if (!line) continue
            const event: Update = JSON.parse(line)
            handle(event)
            if (event.result) completed++
          }
        }
        if (abort.signal.aborted) notify(t('已停止，已完成结果保留', 'Stopped. Completed results retained.'))
        else if (completed !== todo.length)
          throw Error(t('探测中断，已保留结果', 'Stream interrupted. Results retained.'))
        else notify(t('探测完成 ', 'Completed ') + completed + '/' + todo.length)
      }
    } catch (e) {
      if (abort.signal.aborted) notify(t('已停止，保留已完成结果', 'Stopped. Completed results retained.'))
      else fail((e as Error).message)
    } finally {
      if (controller.current === abort) {
        controller.current = null
        wait('')
        running(false)
        setPending(new Map())
      }
    }
  }
  const [expanded, expand] = useState('')
  const review = reviews.get(name)
  const states: Record<string, string> = {
    yes: t('支持', 'Supported'),
    no: t('不支持', 'Unsupported'),
    unknown: t('未确认', 'Unknown'),
    truncated: t('输出截断', 'Truncated'),
    untested: t('未探测', 'Untested'),
    unsupported: t('不支持', 'Unsupported'),
    incompatible: t('不兼容', 'Incompatible'),
    auth: t('认证失败', 'Auth failed'),
    rate: t('限流', 'Rate limited'),
    service: t('服务异常', 'Service error'),
  }
  const state = (k: string) => {
    const before = rows.find((r) => r.id === k)
    const observation = review?.observed.get(k)?.result
    const detection = observation?.detected ?? before?.detected ?? 'unknown'
    const base = defaults.includes('!' + k) ? 'off' : defaults.includes(k) ? 'on' : 'auto'
    const override = scope === 'defaults' ? base : (review?.edits.get(k) ?? before?.override ?? 'auto')
    const policy = base === 'off' || override === 'off' ? 'off' : override === 'on' ? 'on' : base
    return { before, observation, detection, override, base, policy }
  }
  const channel = scope === 'defaults'
  const setPolicy = (id: string, mode: string) => {
    if (!channel) {
      record(name).edits.set(id, mode)
      return
    }
    const values = defaults.filter((x) => x !== id && x !== '!' + id)
    if (mode !== 'auto') values.push(mode === 'on' ? id : '!' + id)
    changeDefaults(values)
    dirty()
  }
  return (
    <section className="matrix">
      <div className="cap-actions">
        <span>{t('配置对象', 'Configure')}</span>
        <select
          aria-label={t('配置对象', 'Configure')}
          disabled={busy === 'discover'}
          value={scope === 'model' ? 'model:' + model : scope}
          onChange={(e) => {
            const value = e.target.value
            fail('')
            if (value === 'defaults' || value === 'manual') setScope(value)
            else choose(value.slice(6))
          }}
        >
          <option value="defaults">{t('渠道默认策略', 'Channel defaults')}</option>
          <option value="manual">{t('手动输入模型 ID…', 'Enter model ID…')}</option>
          {!!options.length && (
            <optgroup label={t('上游模型', 'Upstream models')}>
              {options.map((x) => (
                <option key={x} value={'model:' + x}>
                  {x}
                </option>
              ))}
            </optgroup>
          )}
        </select>
        <button type="button" disabled={!!busy} onClick={() => start('discover')}>
          {t('发现模型', 'Discover models')}
        </button>
        {busy ? (
          <button className="danger" type="button" onClick={() => controller.current?.abort()}>
            {t('停止', 'Stop')}
          </button>
        ) : (
          scope !== 'defaults' && (
            <button type="button" className="run-check" disabled={!name} onClick={() => start('probe')}>
              {t('探测能力', 'Probe capabilities')}
            </button>
          )
        )}
      </div>
      {channel && (
        <p>
          {t(
            '默认自动选路，无需先探测。渠道禁令对所有模型生效。选择上游模型可探测或单独设置。',
            'Automatic routing needs no probes. Channel bans apply to all models. Select a model to probe or set its policy.',
          )}
        </p>
      )}
      {scope === 'manual' && (
        <input
          aria-label={t('上游模型', 'Upstream model')}
          value={manual}
          maxLength={256}
          placeholder={t('输入上游模型 ID', 'Enter upstream model ID')}
          onChange={(e) => typeModel(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter') e.preventDefault()
          }}
        />
      )}
      {scope !== 'defaults' && options.length > 0 && (
        <details className="batch">
          <summary>
            {t('模型列表和批量探测', 'Models and batch testing')} · {options.length}
          </summary>
          <div className="row">
            <button
              type="button"
              disabled={!!busy}
              onClick={() => select(selected.length ? [] : options.slice(0, 32))}
            >
              {selected.length ? t('清空', 'Clear') : t('全选（最多 32 个）', 'Select up to 32')}
            </button>
            <button
              type="button"
              disabled={!selected.length || !!busy}
              onClick={() => start('probe', selected)}
            >
              {t('探测选中模型', 'Probe selected')} ({selected.length})
            </button>
          </div>
          <div className="model-options">
            {options.map((m) => (
              <div key={m} className="row">
                <input
                  type="checkbox"
                  aria-label={m}
                  disabled={!!busy}
                  checked={selected.includes(m)}
                  onChange={(e) =>
                    select(e.target.checked ? [...selected, m] : selected.filter((x) => x !== m))
                  }
                />
                <button type="button" className="bare" aria-pressed={name === m} onClick={() => choose(m)}>
                  {m}
                </button>
                <small>
                  {checks.filter((k) => reviews.get(m)?.observed.has(k)).length}/{checks.length}
                </small>
              </div>
            ))}
          </div>
        </details>
      )}
      {scope !== 'defaults' && (
        <p>
          {t(
            '探测会产生用量，可能保存测试响应。部分 400 和 V2 压缩瞬时故障会复测一次。探测结果只影响排序。',
            'Probes may cost money and store test responses. Some 400s and transient V2 compaction failures retry once. Probes only affect route preference.',
          )}
        </p>
      )}
      {scope !== 'defaults' && (
        <label className="check search-opt">
          <input
            type="checkbox"
            checked={paid}
            disabled={!!busy}
            onChange={(e) => setPaid(e.target.checked)}
          />
          {t(
            '批量包含联网搜索（可能额外收费，单项重测直接执行）',
            'Include Web Search in batches (may cost extra, individual retests run directly)',
          )}
        </label>
      )}
      <div role="status" className="progress-line">
        {error ? (
          <span className="error">{error}</span>
        ) : busy === 'probe' ? (
          <>
            <progress value={total - pending.size} max={total} />
            {total - pending.size} / {total}
          </>
        ) : busy ? (
          t('正在发现…', 'Discovering…')
        ) : (
          notice
        )}
      </div>
      {(channel || name) && (
        <>
          <div className="tablewrap">
            <table>
              <thead>
                <tr>
                  {[
                    t('协议能力', 'Capability'),
                    ...(channel ? [] : [t('探测结果', 'Detected'), t('状态码', 'Status'), t('耗时', 'Time')]),
                    t('路由策略', 'Routing policy'),
                    ...(channel ? [] : ['']),
                  ].map((k) => (
                    <th key={k}>{k}</th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {Object.entries(groups).flatMap(([family, ids]) => {
                  const key = token(name, family)
                  const hasIssue = ids.some((id) => {
                    const { before, observation } = state(id)
                    return observation ? observation.diagnostic : before?.diagnostic
                  })
                  const collapsed =
                    folds[key] ??
                    (!channel &&
                      !hasIssue &&
                      !ids.some(
                        (id) =>
                          state(id).policy !== 'auto' || state(id).before?.checked || state(id).observation,
                      ))
                  const count = ids.filter((id) => state(id).override !== 'auto').length
                  return (collapsed ? [family] : ids).map((k) => {
                    const { before, observation, detection, override, base, policy } = state(k)
                    const parentBlocked = !independent.has(k) && state(family).policy === 'off'
                    const banned = parentBlocked || policy === 'off'
                    const progress = pending.get(token(name, k))
                    const checked = observation?.created ?? before?.checked
                    const issue = observation ? observation.diagnostic : before?.diagnostic
                    const label = issue?.kind ?? (checked ? detection : 'untested')
                    const show = expanded === token(name, k)
                    const decision = banned
                      ? t('禁止使用', 'Blocked')
                      : policy === 'on'
                        ? t('视为支持', 'Treat as supported')
                        : detection === 'no'
                          ? t('最后尝试', 'Last resort')
                          : t('自动选路', 'Automatic routing')
                    const explanation = issue
                      ? [
                          probeSource(issue.source, t),
                          issue.httpStatus && 'HTTP ' + issue.httpStatus,
                          issue.errorType,
                          issue.code,
                          issue.summary,
                          issue.retryStatus && t('复测 HTTP ', 'Retry HTTP ') + issue.retryStatus,
                          decision,
                        ]
                          .filter(Boolean)
                          .join(' · ')
                      : ''
                    return (
                      <Fragment key={k}>
                        <tr data-check={k}>
                          <td className={k === family ? 'family-' + family : ''}>
                            {k === family ? (
                              <button
                                type="button"
                                className="bare family-toggle"
                                aria-expanded={!collapsed}
                                aria-label={caption(k)}
                                onClick={() => fold((old) => ({ ...old, [key]: !collapsed }))}
                              >
                                {collapsed ? '▸' : '▾'} {caption(k)}{' '}
                                <small title={t('非自动策略数', 'Explicit policies')}>
                                  {count}/{ids.length}
                                </small>
                                {collapsed && hasIssue && (
                                  <span className="no" title={t('有探测异常', 'Probe issues')}>
                                    {' '}
                                    !
                                  </span>
                                )}
                              </button>
                            ) : (
                              '└ ' + caption(k, t)
                            )}
                          </td>
                          {!channel && (
                            <>
                              <td
                                title={[
                                  checked ? time(checked) : '',
                                  explanation || observation?.detail || '',
                                  before?.checked ? t('上次 ', 'Previous ') + states[before.detected] : '',
                                ]
                                  .filter(Boolean)
                                  .join(' · ')}
                              >
                                {progress ? (
                                  <span className="activity">
                                    {progress === 'running' ? t('进行中', 'Running') : t('等待', 'Queued')}
                                  </span>
                                ) : (
                                  <span className={'signal ' + (label === 'untested' ? 'muted' : detection)}>
                                    {byId.get(k)?.probe === 'manual' ? t('手动', 'Manual') : states[label]}
                                    {observation && before?.checked && before.detected !== detection
                                      ? ' *'
                                      : ''}
                                  </span>
                                )}
                              </td>
                              <td>
                                {issue ? (
                                  <button
                                    className="bare probe-status"
                                    type="button"
                                    title={explanation}
                                    aria-expanded={show}
                                    onClick={() => expand(show ? '' : token(name, k))}
                                  >
                                    {codeLabel(issue, t)} ⓘ
                                  </button>
                                ) : (
                                  (observation?.status ?? before?.status ?? '—')
                                )}
                              </td>
                              <td>{elapsed(observation?.latency ?? before?.latency ?? null)}</td>
                            </>
                          )}
                          <td>
                            <select
                              aria-label={k}
                              value={override}
                              onChange={(e) => setPolicy(k, e.target.value)}
                            >
                              <option value="auto">
                                {!channel && base === 'on'
                                  ? t('自动 · 继承支持', 'Auto · Supported')
                                  : t('自动', 'Auto')}
                              </option>
                              <option value="on" disabled={!channel && base === 'off'}>
                                {t('视为支持', 'Treat as supported')}
                              </option>
                              <option value="off">{t('禁止使用', 'Block')}</option>
                            </select>
                            {parentBlocked ? (
                              <small className="no">{t('父协议禁止', 'Parent blocked')}</small>
                            ) : !channel && base === 'off' ? (
                              <small className="no">{t('渠道禁止', 'Channel blocked')}</small>
                            ) : null}
                          </td>
                          {!channel && (
                            <td>
                              {byId.get(k)?.probe !== 'manual' && (
                                <button
                                  type="button"
                                  className="bare"
                                  disabled={!!busy}
                                  title={t('单项重测 ', 'Retest ') + k}
                                  onClick={() => start('probe', [name], [k])}
                                >
                                  ↻
                                </button>
                              )}
                            </td>
                          )}
                        </tr>
                        {!channel && issue && show && (
                          <tr className="probe-explanation">
                            <td colSpan={6}>
                              <div>{explanation}</div>
                            </td>
                          </tr>
                        )}
                      </Fragment>
                    )
                  })
                })}
              </tbody>
            </table>
          </div>
          <p>
            {t(
              '自动选路依次尝试支持、未知、不支持的渠道。禁止使用和绑定限制始终生效。并行工具仅供参考。',
              'Prefer supported, then unknown, then unsupported routes. Bans and binding limits always apply. Parallel tools are advisory.',
            )}
          </p>
          {!channel && (
            <button className="bare" type="button" disabled={!!busy} onClick={() => bind(name)}>
              {t('保存后绑定到逻辑模型', 'Save and bind to a logical model')} →
            </button>
          )}
        </>
      )}
    </section>
  )
}
