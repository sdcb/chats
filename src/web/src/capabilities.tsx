import { useEffect, useRef, useState } from 'react'
import { request, elapsed, time, type Translate, type Channel } from './api'

export const groups: Record<string, string[]> = {
  chat: ['chat', 'chat-stream', 'chat-tools'],
  responses: ['responses', 'responses-stream', 'ws', 'compact', 'compact-v2', 'stateful', 'background'],
  messages: ['messages', 'messages-stream', 'count', 'messages-tools'],
}
const labels: Record<string, string> = {
  chat: 'Chat Completions',
  responses: 'Responses',
  messages: 'Messages',
  ws: 'WebSocket',
  compact: 'Compact API',
  'compact-v2': 'Remote Compaction V2',
  stateful: 'Stateful HTTP',
  background: 'Background',
  count: 'Count tokens',
}
export function caption(id: string) {
  return labels[id] ?? (id.endsWith('-stream') ? 'Streaming' : 'Parallel tools')
}

export function ProtocolFields({
  value,
  t,
  inherit,
  changed,
}: {
  changed?: (values: string[]) => void
  value: string
  t: Translate
  inherit: boolean
}) {
  const [selected, set] = useState(value.split(',').filter(Boolean))
  function toggle(id: string, family: string, enabled: boolean) {
    const next = new Set(selected)
    if (enabled) {
      next.add(id)
      if (!['ws', 'compact', 'compact-v2'].includes(id)) next.add(family)
    } else {
      next.delete(id)
      if (id === family)
        for (const sub of groups[id]) if (!['ws', 'compact', 'compact-v2'].includes(sub)) next.delete(sub)
    }
    set([...next])
    changed?.([...next])
  }
  return (
    <fieldset>
      <legend>
        {inherit ? t('允许的协议能力', 'Allowed capabilities') : t('渠道默认能力', 'Channel defaults')}
      </legend>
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
              {caption(id)}
            </label>
          ))}
        </div>
      ))}
      <p>
        {inherit
          ? t(
              '留空继承该上游模型的有效能力。勾选后仅允许选中项。',
              'Leave all blank to inherit. Selection restricts routing.',
            )
          : t(
              '未单独配置的能力使用渠道默认值。选择上游模型可探测或覆盖这些默认值。',
              'Models inherit these defaults unless a saved probe or manual override applies. Select a model to probe it.',
            )}
      </p>
    </fieldset>
  )
}

type Row = {
  id: string
  detected: string
  override: string
  effective: boolean
  applied?: boolean | null
  status?: number
  latency?: number
  checked?: number
}
type Observation = { status: number; latency: number; created: number; detail: string }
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
const checks = Object.values(groups)
  .flat()
  .filter((x) => x !== 'background')
const token = (m: string, k: string) => JSON.stringify([m, k])
function detected(p: Observation) {
  return p.status >= 200 && p.status < 300 ? 'yes' : [405, 501].includes(p.status) ? 'no' : 'unknown'
}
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
    if (!active || !name || reset || !id) return
    const abort = new AbortController()
    const timer = setTimeout(async () => {
      try {
        const report = await (
          await request('capabilities', { action: 'read', channel: id, model: name }, abort.signal)
        ).json()
        if (report.revision !== revision)
          throw Error(t('渠道已更新，请重新打开', 'Channel changed. Reopen the editor.'))
        if (!abort.signal.aborted) set({ name, rows: report.rows })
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
  const review = reviews.get(name)
  const states: Record<string, string> = {
    yes: t('支持', 'Supported'),
    no: t('不支持', 'Unsupported'),
    unknown: t('未确认', 'Unknown'),
  }
  const state = (k: string) => {
    const before = rows.find((r) => r.id === k)
    const observation = review?.observed.get(k)?.result
    const detection = observation ? detected(observation) : (before?.detected ?? 'unknown')
    const override = review?.edits.get(k) ?? before?.override ?? 'auto'
    const auto =
      observation && detection !== 'unknown' ? detection === 'yes' : (before?.applied ?? defaults.includes(k))
    return { before, observation, detection, override, next: override === 'auto' ? auto : override === 'on' }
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
          <option value="defaults">{t('渠道默认能力', 'Channel defaults')}</option>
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
      {scope === 'defaults' && (
        <ProtocolFields t={t} inherit={false} value={defaults.join(',')} changed={changeDefaults} />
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
                  {reviews.get(m)?.observed.size ?? 0}/{checks.length}
                </small>
              </div>
            ))}
          </div>
        </details>
      )}
      {scope !== 'defaults' && (
        <p>
          {t(
            '探测会产生上游用量，含保存响应测试。保存渠道后才应用，未知结果保留原值。',
            'Probes may incur charges and store test responses. Save to apply. Unknown preserves prior values.',
          )}
        </p>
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
      {name && (
        <>
          <div className="tablewrap">
            <table>
              <thead>
                <tr>
                  {[
                    t('协议能力', 'Capability'),
                    t('默认', 'Default'),
                    t('探测', 'Detected'),
                    t('状态码', 'Status'),
                    t('耗时', 'Time'),
                    t('覆盖', 'Override'),
                    t('当前', 'Now'),
                    t('保存后', 'After'),
                    '',
                  ].map((k) => (
                    <th key={k}>{k}</th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {Object.entries(groups).flatMap(([family, ids]) =>
                  ids.map((k) => {
                    const { before, observation, detection, override, next } = state(k)
                    const enabled =
                      next && (['ws', 'compact', 'compact-v2'].includes(k) || state(family).next)
                    const old = before?.effective ?? false
                    const progress = pending.get(token(name, k))
                    const checked = observation?.created ?? before?.checked
                    return (
                      <tr key={k} data-check={k}>
                        <td className={k === family ? 'family-' + family : ''}>
                          {k === family ? <strong>{caption(k)}</strong> : '└ ' + caption(k)}
                        </td>
                        <td>{defaults.includes(k) ? '✓' : '—'}</td>
                        <td
                          title={[
                            checked ? time(checked) : '',
                            observation?.detail ?? '',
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
                            <span className={'signal ' + detection}>
                              {k === 'background' ? t('手动', 'Manual') : states[detection]}
                              {observation && before?.checked && before.detected !== detection ? ' *' : ''}
                            </span>
                          )}
                        </td>
                        <td>{observation?.status ?? before?.status ?? '—'}</td>
                        <td>{elapsed(observation?.latency ?? before?.latency ?? null)}</td>
                        <td>
                          <select
                            aria-label={k}
                            value={override}
                            onChange={(e) => record(name).edits.set(k, e.target.value)}
                          >
                            <option value="auto">{t('自动', 'Auto')}</option>
                            <option value="on">{t('强制开', 'On')}</option>
                            <option value="off">{t('强制关', 'Off')}</option>
                          </select>
                        </td>
                        <td>{old ? '✓' : '—'}</td>
                        <td>
                          {enabled === old ? (
                            '—'
                          ) : (
                            <span className={enabled ? 'yes' : 'no'}>
                              {enabled ? t('→ 开', '→ On') : t('→ 关', '→ Off')}
                            </span>
                          )}
                        </td>
                        <td>
                          {k !== 'background' && (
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
                      </tr>
                    )
                  }),
                )}
              </tbody>
            </table>
          </div>
          <p>
            {t(
              '自动模式优先使用已确认的探测结果，否则继承渠道默认值。* 表示探测结果变化。并行工具仅供参考。',
              'Auto uses confirmed probes first, then channel defaults. * marks a changed detection. Parallel tools are advisory.',
            )}
          </p>
          <button className="bare" type="button" disabled={!!busy} onClick={() => bind(name)}>
            {t('保存后绑定到逻辑模型', 'Save and bind to a logical model')} →
          </button>
        </>
      )}
    </section>
  )
}
