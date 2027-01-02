import { lazy, Suspense, useEffect, useRef, useState } from 'react'
import {
  ArrowUp,
  Copy,
  Pencil,
  Plus,
  RefreshCw,
  SlidersHorizontal,
  Square,
  Trash2,
  Code2,
} from 'lucide-react'
import { available, elapsed, money, request, type State, type Translate } from './api'
import {
  ancestry,
  content,
  endpoint,
  generate,
  payload,
  type Message,
  type Receipt,
  type Conversation,
  type Settings,
  type Thread,
} from './protocol'
const Rich = lazy(() => import('./markdown'))
async function api<T>(path: string, body?: unknown, method?: string): Promise<T> {
  const res = await request('conversations' + path, body, undefined, method)
  return res.status === 204 ? (undefined as T) : await res.json()
}
const parts = (text: string) => [{ type: 'text', text }]

export function Playground({ icon, state, t, setup }: { icon: string; state: State; t: Translate; setup: () => void }) {
  const models = available(state)
  function compatible(model: string, protocol: Settings['protocol']) {
    const options =
      state.available
        .find((m) => m.id === model)
        ?.protocols.filter((p) => ['chat', 'responses', 'messages'].includes(p)) ?? []
    return options.includes(protocol) ? protocol : (options[0] ?? 'chat')
  }
  const choice = models.find((m) => m.name === new URLSearchParams(location.search).get('model'))
  const initial: Settings = {
    model: choice?.name || models[0]?.name || '',
    system: '',
    stream: true,
    temperature: 0.7,
    max: 4096,
    protocol: compatible(choice?.name || models[0]?.name, 'chat'),
  }
  const [requested, configure] = useState(initial),
    canStream = state.available.some(
      (x) => x.id === requested.model && (x.allowed ?? x.capabilities).includes(requested.protocol + '-stream'),
    ),
    s = canStream ? requested : { ...requested, stream: false },
    [threads, list] = useState<Conversation[]>([]),
    [thread, set] = useState<Thread | null>(null)
  const [active, working] = useState(true),
    [options, show] = useState(false),
    [error, fail] = useState(''),
    [draft, write] = useState('')
  const [editing, edit] = useState<Message | null>(null),
    [inspect, view] = useState(false),
    [raw, trace] = useState(''),
    [sent, body] = useState(''),
    [sentURL, url] = useState('')
  const [receipts, bill] = useState<Record<string, Receipt>>({})
  const area = useRef<HTMLDivElement>(null),
    abort = useRef<AbortController | null>(null),
    input = useRef<HTMLTextAreaElement>(null)
  const ticket = useRef(0),
    key = 'conversation:' + state.me.id
  const id = thread?.conversation.id,
    all = thread?.messages ?? []
  const branch = ancestry(all, thread?.conversation.head ?? null)
  function settings(patch: Partial<Settings>) {
    configure({ ...s, ...patch })
  }
  function report(e: unknown) {
    fail((e as Error).message)
  }
  async function reload(next: string | null) {
    const serial = ++ticket.current
    working(true)
    try {
      const items = await api<Conversation[]>('')
      const selected = items.find((item) => item.id === next)
      const data = selected ? await api<Thread>('/' + selected.id) : null
      if (serial !== ticket.current) return
      const saved = { ...initial, ...data?.conversation.settings }
      list(items)
      set(data)
      configure({ ...saved, protocol: compatible(saved.model, saved.protocol) })
      localStorage[key] = selected?.id ?? ''
      edit(null)
      write('')
      body('')
      trace('')
      view(false)
      fail('')
      const last = data?.messages.find((m) => m.id === data.conversation.head)
      if (last?.request) void receipt(last.request)
    } catch (e) {
      report(e)
    } finally {
      if (serial === ticket.current) working(false)
    }
  }
  useEffect(() => {
    void reload(choice ? null : (localStorage[key] ?? null))
    if (choice) window.history.replaceState({}, '', location.pathname)
    return () => {
      ticket.current++
      abort.current?.abort()
    }
  }, [key])
  useEffect(() => {
    if (area.current) area.current.scrollTop = area.current.scrollHeight
  }, [thread])
  async function receipt(rid: string) {
    for (let i = 0; i < 5; i++) {
      try {
        const r: Receipt = await (await request('receipts/' + rid)).json()
        bill((old) => ({ ...old, [rid]: r }))
        return
      } catch {
        await new Promise((r) => setTimeout(r, 150 * (i + 1)))
      }
    }
  }
  async function switchBranch(node: Message) {
    if (!thread || active) return
    const byParent = new Map(all.map((m) => [m.parent, m]))
    let next = node
    while (byParent.has(next.id)) next = byParent.get(next.id)!
    try {
      working(true)
      const conversation = await api<Conversation>('/' + id, { head: next.id }, 'PATCH')
      set({ ...thread, conversation })
      edit(null)
      write('')
      body('')
      trace('')
      if (next.request) void receipt(next.request)
    } catch (e) {
      report(e)
    } finally {
      working(false)
    }
  }
  async function send(retry?: Message) {
    if (active || !s.model || (!retry && !draft.trim())) return
    if (!models.some((m) => m.name === s.model)) return fail(t('请选择可用模型', 'Select an available model'))
    if (!Number.isInteger(s.max) || s.max < 1 || s.temperature < 0 || s.temperature > 2)
      return fail(t('请检查温度和输出上限', 'Check temperature and max tokens'))
    const ctrl = new AbortController()
    abort.current = ctrl
    working(true)
    fail('')
    trace('')
    body('')
    let success = false,
      answer = '',
      rid = '',
      base: Thread | null = null,
      msg: Message | undefined,
      lastSave = Date.now()
    let pending = Promise.resolve()
    try {
      const conversation = await api<Conversation>(
        id ? '/' + id : '',
        id
          ? { settings: s }
          : { settings: s, title: Array.from(draft.trim().replace(/\s+/g, ' ')).slice(0, 55).join('') },
        id ? 'PATCH' : 'POST',
      )
      const path = '/' + conversation.id + '/messages'
      localStorage[key] = conversation.id
      list((prev) => [conversation, ...prev.filter((x) => x.id !== conversation.id)])
      let nodes = all
      let parent = retry?.parent
      if (!retry) {
        const user = await api<Message>(path, {
          role: 'user',
          parts: parts(draft.trim()),
          parent: editing ? editing.parent : conversation.head,
          complete: true,
        })
        parent = user.id
        nodes = [...all, user]
        write('')
        edit(null)
        set({ conversation: { ...conversation, head: parent }, messages: nodes })
      }
      const payloadData = payload(s, ancestry(nodes, parent ?? null))
      url(endpoint[s.protocol])
      body(JSON.stringify(payloadData, null, 2))
      msg = await api<Message>(path, {
        parent,
        role: 'assistant',
        parts: parts(''),
        model: s.model,
        complete: false,
      })
      const draftMessage = msg
      base = { conversation: { ...conversation, head: msg.id }, messages: nodes }
      const display = () =>
        set({
          conversation: base!.conversation,
          messages: [...nodes, { ...draftMessage, request: rid, parts: parts(answer) }],
        })
      display()
      await generate(
        s.protocol,
        payloadData,
        ctrl.signal,
        (r) => {
          rid = r
        },
        (chunk) => {
          answer += chunk
          display()
          if (Date.now() - lastSave >= 2000) {
            lastSave = Date.now()
            const snapshot = answer
            pending = pending
              .then(async () => {
                await api(path + '/' + draftMessage.id, { parts: parts(snapshot), request: rid }, 'PATCH')
              })
              .catch(report)
          }
        },
        trace,
      )
      if (!answer) throw Error(t('上游未返回文本', 'No text returned'))
      success = true
    } catch (e) {
      if (!ctrl.signal.aborted) report(e)
    } finally {
      await pending
      if (base && msg) {
        try {
          const saved = await api<Message>(
            '/' + base.conversation.id + '/messages/' + msg.id,
            { parts: parts(answer), request: rid || null, complete: success && !ctrl.signal.aborted },
            'PATCH',
          )
          set({ conversation: base.conversation, messages: [...base.messages, saved] })
        } catch (e) {
          report(e)
        }
      }
      if (rid) void receipt(rid)
      working(false)
      abort.current = null
    }
  }
  async function remove() {
    if (!id || !confirm(t('永久删除本次对话及所有分支？', 'Delete this conversation and all branches?')))
      return
    try {
      await api('/' + id, {}, 'DELETE')
      await reload(null)
    } catch (e) {
      report(e)
    }
  }
  async function rename() {
    if (!thread) return
    const title = prompt(t('标题', 'Title'), thread.conversation.title)
    if (!title?.trim()) return
    try {
      const updated = await api<Conversation>('/' + id, { title }, 'PATCH')
      list(threads.map((x) => (x.id === id ? updated : x)))
      set({ ...thread, conversation: updated })
    } catch (e) {
      report(e)
    }
  }
  function copy(text: string) {
    void navigator.clipboard.writeText(text).catch(report)
  }
  return (
    <section className="panel play">
      <div className="padded row between threadbar">
        <div className="row">
          <button disabled={active} title={t('新对话', 'New chat')} onClick={() => reload(null)}>
            <Plus />
          </button>
          <select
            aria-label={t('对话历史', 'History')}
            disabled={active}
            value={id || ''}
            onChange={(e) => reload(e.target.value)}
          >
            <option value="">{t('新对话', 'New chat')}</option>
            {threads.map((c) => (
              <option key={c.id} value={c.id}>
                {c.title}
              </option>
            ))}
          </select>
          {id && (
            <>
              <button disabled={active} title={t('重命名', 'Rename')} onClick={rename}>
                <Pencil />
              </button>
              <button disabled={active} title={t('删除', 'Delete')} onClick={remove}>
                <Trash2 />
              </button>
            </>
          )}
        </div>
        <div className="row">
          <select
            aria-label={t('模型', 'Model')}
            disabled={active}
            value={s.model}
            onChange={(e) =>
              settings({ model: e.target.value, protocol: compatible(e.target.value, s.protocol) })
            }
          >
            {!models.some((m) => m.name === s.model) && <option value={s.model}>{s.model || '—'}</option>}
            {models.map((m) => (
              <option key={m.id} value={m.name}>
                {m.display || m.name}
              </option>
            ))}
          </select>
          <button title={t('选项', 'Options')} onClick={() => show(!options)}>
            <SlidersHorizontal />
          </button>
          <button title={t('请求详情', 'Inspect')} disabled={!sent} onClick={() => view(!inspect)}>
            <Code2 />
          </button>
        </div>
      </div>
      {options && (
        <fieldset className="options" disabled={active}>
          <div className="row">
            <label>
              {t('协议', 'Protocol')}
              <select
                value={s.protocol}
                onChange={(e) => settings({ protocol: e.target.value as Settings['protocol'] })}
              >
                <option disabled={compatible(s.model, 'chat') !== 'chat'} value="chat">
                  Chat Completions
                </option>
                <option disabled={compatible(s.model, 'responses') !== 'responses'} value="responses">
                  Responses
                </option>
                <option disabled={compatible(s.model, 'messages') !== 'messages'} value="messages">
                  Messages
                </option>
              </select>
            </label>
            <label>
              {t('温度', 'Temperature')}
              <input
                type="number"
                min="0"
                max="2"
                step=".1"
                value={s.temperature}
                onChange={(e) => settings({ temperature: +e.target.value })}
              />
            </label>
            <label>
              {t('输出上限', 'Max tokens')}
              <input
                type="number"
                min="1"
                value={s.max}
                onChange={(e) => settings({ max: +e.target.value })}
              />
            </label>
            <label className="check">
              <input
                type="checkbox"
                disabled={!canStream}
                checked={s.stream}
                onChange={(e) => settings({ stream: e.target.checked })}
              />
              {t('流式', 'Stream')}
            </label>
          </div>
          <label>
            {t('系统提示词', 'System prompt')}
            <textarea value={s.system} onChange={(e) => settings({ system: e.target.value })} />
          </label>
        </fieldset>
      )}
      {inspect && sent && (
        <div className="inspect padded">
          <button
            onClick={() =>
              copy(
                'curl -N ' +
                  location.origin +
                  sentURL +
                  ' -H "Authorization: Bearer $CHATS_API_KEY" -H "Content-Type: application/json" --data-binary ' +
                  String.fromCharCode(39) +
                  sent.replaceAll("'", "'\\''") +
                  "'",
              )
            }
          >
            {t('复制为 cURL', 'Copy as cURL')}
          </button>
          <pre>
            {sentURL}
            {'\n'}
            {sent}
          </pre>
          <pre>
            {raw}
            {raw.length >= 262144 ? '…' : ''}
          </pre>
        </div>
      )}
      <div className="messages" ref={area}>
        {!branch.length && (
          <div className="empty">
            <img src={icon} width="44" alt="" />
            <h2>
              {models.length ? t('试试你的模型', 'Try your model') : t('暂无可用模型', 'No models available')}
            </h2>
            <p>
              {t(
                '对话跟随账号同步。编辑历史消息将创建新分支。',
                'Conversations sync to your account. Editing a message starts a branch.',
              )}
            </p>
            {!models.length && state.me.admin && (
              <button onClick={setup}>{t('添加模型', 'Add model')}</button>
            )}
          </div>
        )}
        {branch.map((m) => {
          const siblings = all.filter((x) => x.parent === m.parent)
          const pos = siblings.indexOf(m)
          const r = receipts[m.request || '']
          const text = content(m)
          return (
            <article key={m.id} className={m.role}>
              <b>{m.role === 'user' ? t('你', 'You') : m.model}</b>
              {m.role === 'user' || !m.complete ? (
                <p>{text || '…'}</p>
              ) : (
                <Suspense fallback={<p>{text}</p>}>
                  <Rich text={text} />
                </Suspense>
              )}
              {!m.complete && !active && <small>{t('已中断', 'Interrupted')}</small>}
              <div className="message-actions">
                {siblings.length > 1 && (
                  <>
                    <button
                      disabled={active || pos === 0}
                      title={t('上一分支', 'Previous branch')}
                      onClick={() => switchBranch(siblings[pos - 1])}
                    >
                      ‹
                    </button>
                    <small>
                      {pos + 1}/{siblings.length}
                    </small>
                    <button
                      disabled={active || pos === siblings.length - 1}
                      title={t('下一分支', 'Next branch')}
                      onClick={() => switchBranch(siblings[pos + 1])}
                    >
                      ›
                    </button>
                  </>
                )}
                <button className="bare" title={t('复制', 'Copy')} onClick={() => copy(text)}>
                  <Copy />
                </button>
                {m.role === 'user' ? (
                  <button
                    className="bare"
                    disabled={active}
                    title={t('编辑并分支', 'Edit and fork')}
                    onClick={() => {
                      write(text)
                      edit(m)
                      input.current?.focus()
                    }}
                  >
                    <Pencil />
                  </button>
                ) : (
                  <button
                    className="bare"
                    disabled={active}
                    title={t('重新生成', 'Regenerate')}
                    onClick={() => send(m)}
                  >
                    <RefreshCw />
                  </button>
                )}
                {m.request && !r && (
                  <button className="bare" onClick={() => receipt(m.request!)}>
                    {t('用量', 'Usage')}
                  </button>
                )}
                {r && (
                  <small title={r.request}>
                    {r.input ?? '—'} → {r.output ?? '—'} ·{' '}
                    {r.state === 'pending' ? t('待对账', 'Pending') : money(r.charge)} · TTFT{' '}
                    {elapsed(r.ttftMs)} · {elapsed(r.durationMs)}
                    {r.output && r.durationMs > (r.ttftMs ?? 0)
                      ? ' · ' + ((r.output * 1000) / (r.durationMs - (r.ttftMs ?? 0))).toFixed(1) + ' tok/s'
                      : ''}
                  </small>
                )}
              </div>
            </article>
          )
        })}
      </div>
      {editing && (
        <button
          className="bare"
          onClick={() => {
            edit(null)
            write('')
          }}
        >
          {t('正在编辑历史消息 · 取消', 'Editing earlier message · Cancel')}
        </button>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div className="composer">
        <textarea
          ref={input}
          aria-label={t('消息', 'Message')}
          value={draft}
          disabled={active}
          onChange={(e) => write(e.target.value)}
          placeholder={t('输入消息，Shift + Enter 换行', 'Message · Shift + Enter for a new line')}
          onKeyDown={(e) => {
            if (!e.nativeEvent.isComposing && e.key === 'Enter' && !e.shiftKey) {
              e.preventDefault()
              void send()
            }
          }}
        />
        <button
          title={active ? t('停止', 'Stop') : t('发送', 'Send')}
          className="primary square"
          disabled={!active && (!s.model || !draft.trim())}
          onClick={() => (active ? abort.current?.abort() : void send())}
        >
          {active ? <Square /> : <ArrowUp />}
        </button>
      </div>
    </section>
  )
}
