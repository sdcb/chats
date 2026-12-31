import { useEffect, useRef, useState } from 'react'
import { ArrowUp, Check, Copy, MessageSquareText, SlidersHorizontal, Square, Trash2 } from 'lucide-react'
import { available, request, type State, type Translate } from './api'

type Message = { role: 'user' | 'assistant'; content: string; model?: string }
export function Playground({ state, t, setup }: { state: State; t: Translate; setup: () => void }) {
  const models = available(state)
  const [model, choose] = useState(models[0]?.name ?? ''),
    [system, instruct] = useState(''),
    [stream, toggle] = useState(true)
  const [messages, update] = useState<Message[]>([]),
    [draft, write] = useState(''),
    [error, fail] = useState('')
  const [active, working] = useState(false),
    [settings, show] = useState(false),
    [copied, copy] = useState(-1)
  const abort = useRef<AbortController | null>(null),
    area = useRef<HTMLDivElement>(null)
  useEffect(() => () => abort.current?.abort(), [])
  useEffect(() => {
    if (area.current) area.current.scrollTop = area.current.scrollHeight
  }, [messages])
  async function send() {
    if (!draft.trim() || active) return
    const history: Message[] = [...messages, { role: 'user', content: draft.trim() }]
    const ctrl = new AbortController()
    abort.current = ctrl
    fail('')
    working(true)
    write('')
    update(history)
    let answer = ''
    try {
      const response = await request(
        '/v1/chat/completions',
        {
          model,
          stream,
          ...(stream ? { stream_options: { include_usage: true } } : {}),
          messages: (system ? [{ role: 'system', content: system }, ...history] : history).map(
            ({ role, content }) => ({ role, content }),
          ),
        },
        ctrl.signal,
      )
      if (response.headers.get('content-type')?.includes('text/event-stream')) {
        const reader = response.body!.pipeThrough(new TextDecoderStream()).getReader()
        let pending = ''
        for (;;) {
          const { done, value } = await reader.read()
          pending += value || ''
          const lines = pending.split('\n')
          pending = done ? '' : lines.pop()!
          for (const line of lines) {
            if (!line.startsWith('data:')) continue
            const data = line.slice(5).trim()
            if (!data || data === '[DONE]') continue
            const chunk = JSON.parse(data)
            if (chunk.error) throw new Error(chunk.error.message)
            answer += chunk.choices?.[0]?.delta?.content || ''
          }
          if (answer) update([...history, { role: 'assistant', content: answer, model }])
          if (done) break
        }
      } else {
        const body = await response.json()
        answer = body.choices?.[0]?.message?.content
        if (typeof answer === 'string' && answer)
          update([...history, { role: 'assistant', content: answer, model }])
      }
      if (!answer) throw new Error(t('未收到文本内容', 'No text returned'))
    } catch (err) {
      if (!ctrl.signal.aborted) fail((err as Error).message)
      if (!answer) {
        write(history.at(-1)!.content)
        update(messages)
      }
    } finally {
      working(false)
    }
  }
  if (!models.length)
    return (
      <div className="panel empty">
        <MessageSquareText />
        {t('开始前，请先绑定一个模型。', 'Bind a model before sending a message.')}
        <button onClick={setup}>{t('管理模型', 'Manage models')}</button>
      </div>
    )
  return (
    <div className="panel play">
      <div className="row between padded">
        <select
          aria-label={t('模型', 'Model')}
          disabled={active}
          value={model}
          onChange={(e) => choose(e.target.value)}
        >
          {models.map((m) => (
            <option key={m.id}>{m.name}</option>
          ))}
        </select>
        <div className="row">
          <button onClick={() => show(!settings)}>
            <SlidersHorizontal />
            {t('选项', 'Options')}
          </button>
          <button
            title={t('清空对话', 'Clear chat')}
            disabled={active}
            onClick={() => {
              update([])
              fail('')
              copy(-1)
            }}
          >
            <Trash2 />
          </button>
        </div>
      </div>
      {settings && (
        <div className="options">
          <label>
            {t('系统提示词', 'System prompt')}
            <textarea value={system} onChange={(e) => instruct(e.target.value)} />
          </label>
          <label className="check">
            <input type="checkbox" checked={stream} onChange={(e) => toggle(e.target.checked)} />
            {t('流式输出并请求用量', 'Stream with usage')}
          </label>
        </div>
      )}
      <div className="messages" ref={area}>
        {!messages.length && (
          <div className="empty">
            <img src="/mark.svg" width="44" alt="" />
            <h2>{t('试试你的模型', 'Try your model')}</h2>
            {t('消息仅保留在当前页面，退出后清空。', 'Messages stay on this page until you leave.')}
            <div className="row">
              {[
                t('解释一下什么是首字延迟', 'Explain time to first token'),
                t('用 C# 写一个 Hello World', 'Write Hello World in C#'),
              ].map((v) => (
                <button key={v} onClick={() => write(v)}>
                  {v}
                </button>
              ))}
            </div>
          </div>
        )}
        {messages.map((m, i) => (
          <article className={m.role} key={i}>
            <b>{m.role === 'user' ? t('你', 'You') : m.model}</b>
            <p>{m.content}</p>
            <button
              className="bare"
              title={t('复制', 'Copy')}
              onClick={async () => {
                try {
                  await navigator.clipboard.writeText(m.content)
                  copy(i)
                } catch {
                  fail(t('请手动复制', 'Please copy manually'))
                }
              }}
            >
              {copied === i ? <Check /> : <Copy />}
            </button>
          </article>
        ))}
        {active && messages.at(-1)?.role === 'user' && <p>{t('正在等待回复…', 'Waiting for a response…')}</p>}
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div className="composer">
        <textarea
          aria-label={t('消息', 'Message')}
          value={draft}
          disabled={active}
          onChange={(e) => write(e.target.value)}
          placeholder={t('输入消息，Shift + Enter 换行', 'Message · Shift + Enter for a new line')}
          onKeyDown={(e) => {
            if (!e.nativeEvent.isComposing && e.key === 'Enter' && !e.shiftKey) {
              e.preventDefault()
              send()
            }
          }}
        />
        <button
          title={active ? t('停止', 'Stop') : t('发送', 'Send')}
          className="primary square"
          disabled={!active && !draft.trim()}
          onClick={() => (active ? abort.current?.abort() : send())}
        >
          {active ? <Square /> : <ArrowUp />}
        </button>
      </div>
    </div>
  )
}
