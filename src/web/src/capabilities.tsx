import { useEffect, useRef, useState } from 'react'
import { request, elapsed, time, type Translate, type State, type Channel } from './api'

const groups: Record<string, string[]> = {
  chat: ['chat', 'chat-stream', 'chat-tools'],
  responses: ['responses', 'responses-stream', 'ws', 'compact', 'stateful', 'background'],
  messages: ['messages', 'messages-stream', 'count', 'messages-tools'],
}
const labels: Record<string, string> = {
  chat: 'Chat Completions',
  responses: 'Responses',
  messages: 'Messages',
  ws: 'WebSocket',
  compact: 'Compact',
  stateful: 'Stateful HTTP',
  background: 'Background',
  count: 'Count tokens',
}
function caption(id: string) {
  return labels[id] ?? (id.endsWith('-stream') ? 'Streaming' : 'Parallel tools')
}

export function ProtocolFields({ value, t, inherit }: { value: string; t: Translate; inherit: boolean }) {
  const [selected, set] = useState(value.split(',').filter(Boolean))
  function toggle(id: string, family: string, enabled: boolean) {
    const next = new Set(selected)
    if (enabled) {
      next.add(id)
      if (!['ws', 'compact'].includes(id)) next.add(family)
    } else {
      next.delete(id)
      if (id === family) for (const sub of groups[id]) if (!['ws', 'compact'].includes(sub)) next.delete(sub)
    }
    set([...next])
  }
  return (
    <fieldset>
      <legend>{t('协议与能力', 'Protocols and capabilities')}</legend>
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
              '不选则继承渠道，勾选后仅允许选中项。',
              'Leave all blank to inherit. Selection restricts routing.',
            )
          : t(
              '这里设置默认值，单个上游模型可在能力面板中调整。',
              'Set defaults here. Review individual upstream models in Capabilities.',
            )}
      </p>
    </fieldset>
  )
}

type Row = {
  id: string
  family: string
  detected: string
  override: string
  effective: boolean
  proposed: boolean
  automatic: boolean
  status?: number
  latency?: number
  checked?: number
}
type Report = { revision: number; models: string[]; rows: Row[] }
export function Capabilities({
  s,
  c,
  t,
  close,
  bind,
}: {
  bind: (model: string) => void
  s: State
  c: Channel
  t: Translate
  close: () => void
}) {
  const dialog = useRef<HTMLDialogElement>(null)
  const known = s.bindings.filter((b) => b.channelId === c.id).map((b) => b.upstream)
  const [model, choose] = useState(known[0] ?? ''),
    [options, choices] = useState([...new Set(known)]),
    [result, set] = useState<Report>(),
    [overrides, update] = useState<Record<string, string>>({}),
    [busy, wait] = useState(false),
    [error, fail] = useState(''),
    [notice, notify] = useState('')
  const seq = useRef(0)
  async function run(action: string, current = model) {
    if (
      action === 'probe' &&
      !confirm(
        t(
          '将向上游发送合成请求，包括工具调用和保存响应的测试，可能产生费用。继续？',
          'Send synthetic requests including tool calls and stored responses? Upstream charges may apply.',
        ),
      )
    )
      return
    const id = ++seq.current
    wait(true)
    fail('')
    notify('')
    try {
      const r: Report = await (
        await request('capabilities', {
          action,
          channel: c.id,
          model: current,
          revision: result?.revision ?? 0,
          overrides,
          accept: action === 'apply',
        })
      ).json()
      if (id !== seq.current) return
      if (action === 'discover') {
        choices([...new Set([...known, ...r.models])])
        if (!current && r.models.length) {
          choose(r.models[0])
          await run('read', r.models[0])
          return
        }
        notify(t('发现模型数 ', 'Discovered models ') + r.models.length)
      }
      set(r)
      if (action === 'probe' || action === 'discover') return
      update(Object.fromEntries(r.rows.map((x) => [x.id, x.override])))
      if (action === 'apply') notify(t('已保存路由能力', 'Routing capabilities saved'))
    } catch (e) {
      if (id === seq.current) fail((e as Error).message)
    } finally {
      if (id === seq.current) wait(false)
    }
  }
  useEffect(() => {
    dialog.current?.showModal()
    void run('read')
    return () => {
      seq.current++
    }
  }, [])
  const states: Record<string, string> = {
    yes: t('支持', 'Supported'),
    no: t('不支持', 'Unsupported'),
    unknown: t('未确认', 'Unknown'),
  }
  const yes = (v: boolean) => (v ? t('开', 'On') : t('关', 'Off'))
  return (
    <dialog className="dialog matrix" ref={dialog} onCancel={close}>
      <div className="row between">
        <h2>
          {c.name} · {t('协议能力', 'Capabilities')}
        </h2>
        <button onClick={close}>{t('关闭', 'Close')}</button>
      </div>
      <p>
        {t(
          '按上游模型保存。探测不改变路由，未知结果保留已应用值。工具能力仅作参考。',
          'Per upstream model. Probes leave routing unchanged. Unknown preserves previous settings. Tools are advisory.',
        )}
      </p>
      <div className="row cap-actions">
        <button disabled={busy} onClick={() => run('discover')}>
          {t('发现模型', 'Discover models')}
        </button>
        <select
          disabled={busy}
          aria-label={t('上游模型', 'Upstream model')}
          value={model}
          onChange={(e) => {
            choose(e.target.value)
            set(undefined)
            void run('read', e.target.value)
          }}
        >
          {!model && <option value="">—</option>}
          {options.map((m) => (
            <option key={m}>{m}</option>
          ))}
        </select>
        <button disabled={busy || !model || !result} onClick={() => run('probe')}>
          {t('探测能力', 'Probe capabilities')}
        </button>
      </div>
      {model && s.models.length > 0 && (
        <button className="bare" disabled={busy} onClick={() => bind(model)}>
          {t('绑定到逻辑模型', 'Bind to a logical model')} →
        </button>
      )}
      {error && <p className="error">{error}</p>}
      {model && result && (
        <div className="tablewrap">
          <table>
            <thead>
              <tr>
                {[
                  t('能力', 'Capability'),
                  t('探测', 'Detected'),
                  'HTTP',
                  t('耗时', 'Time'),
                  t('覆盖', 'Override'),
                  t('生效', 'Effective'),
                  t('应用后', 'Proposed'),
                ].map((k) => (
                  <th key={k}>{k}</th>
                ))}
              </tr>
            </thead>
            <tbody>
              {result.rows.map((row) => {
                const next = (r: Row) => (overrides[r.id] === 'auto' ? r.automatic : overrides[r.id] === 'on')
                const parent = result.rows.find((x) => x.id === row.family)!
                const enabled = next(row) && (['ws', 'compact'].includes(row.id) || next(parent))
                return (
                  <tr key={row.id}>
                    <td>
                      {row.family === row.id ? <strong>{caption(row.id)}</strong> : '└ ' + caption(row.id)}
                    </td>
                    <td title={row.checked ? time(row.checked) : ''}>{states[row.detected]}</td>
                    <td>{row.status ?? '—'}</td>
                    <td>{elapsed(row.latency ?? null)}</td>
                    <td>
                      <select
                        aria-label={row.id}
                        value={overrides[row.id]}
                        disabled={busy}
                        onChange={(e) => update({ ...overrides, [row.id]: e.target.value })}
                      >
                        <option value="auto">{t('自动', 'Auto')}</option>
                        <option value="on">{t('强制开', 'Force on')}</option>
                        <option value="off">{t('强制关', 'Force off')}</option>
                      </select>
                    </td>
                    <td>{yes(row.effective)}</td>
                    <td>
                      {enabled === row.effective ? '—' : <strong className="badge">→ {yes(enabled)}</strong>}
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      )}
      <div className="actions">
        <span role="status">{busy ? t('处理中…', 'Working…') : notice}</span>
        <button disabled={busy} onClick={() => run('read')}>
          {t('放弃编辑', 'Reset edits')}
        </button>
        <button className="primary" disabled={busy || !model || !result} onClick={() => run('apply')}>
          {t('应用变化', 'Apply changes')}
        </button>
      </div>
    </dialog>
  )
}
