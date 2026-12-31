import { request } from './api'

export type Protocol = 'chat' | 'responses' | 'messages'
export type Settings = {
  protocol: Protocol
  model: string
  system: string
  stream: boolean
  temperature: number
  max: number
}
export type Part = { type: string; text?: string }
export type Message = {
  id: string
  parent: string | null
  role: 'user' | 'assistant'
  parts: Part[]
  model?: string
  request?: string
  complete: boolean
}
export type Conversation = { id: string; title: string; head: string | null; settings: Settings }
export type Thread = { conversation: Conversation; messages: Message[] }
export type Receipt = {
  request: string
  input: number | null
  output: number | null
  charge: number
  durationMs: number
  ttftMs: number | null
  state: string
}
export const endpoint = { chat: '/v1/chat/completions', messages: '/v1/messages', responses: '/v1/responses' }
export const content = (m: Message) =>
  m.parts
    .filter((p) => p.type === 'text')
    .map((p) => p.text)
    .join('')
export function ancestry(all: Message[], head: string | null) {
  const map = new Map(all.map((m) => [m.id, m]))
  const path: Message[] = []
  while (head) {
    const msg = map.get(head)
    if (!msg) break
    path.push(msg)
    head = msg.parent
  }
  return path.reverse()
}
export function payload(s: Settings, branch: Message[]) {
  const common = { model: s.model, stream: s.stream, temperature: s.temperature }
  const messages = branch.filter((m) => m.complete).map((m) => ({ role: m.role, content: content(m) }))
  if (s.protocol === 'responses')
    return { ...common, input: messages, instructions: s.system || undefined, max_output_tokens: s.max }
  if (s.protocol === 'messages')
    return { ...common, messages, system: s.system || undefined, max_tokens: s.max }
  return {
    ...common,
    messages: s.system ? [{ role: 'system', content: s.system }, ...messages] : messages,
    max_tokens: s.max,
    stream_options: s.stream ? { include_usage: true } : undefined,
  }
}

export async function generate(
  protocol: Protocol,
  body: unknown,
  signal: AbortSignal,
  received: (id: string) => void,
  delta: (text: string) => void,
  inspect: (s: string) => void,
) {
  const response = await request(endpoint[protocol], body, signal)
  received(response.headers.get('x-request-id') || '')
  let raw = ''
  function capture(s: string) {
    if (raw.length < 262144) raw += s.slice(0, 262144 - raw.length)
  }
  try {
    if (!response.headers.get('content-type')?.includes('text/event-stream')) {
      const text = await response.text()
      capture(text)
      const json = JSON.parse(text)
      const blocks =
        protocol === 'responses'
          ? json.output?.flatMap((m: { content?: unknown[] }) => m.content ?? [])
          : json.content
      const value =
        json.choices?.[0]?.message?.content ?? blocks?.map((p: { text: string }) => p.text).join('')
      if (typeof value !== 'string') throw Error('No text in response')
      delta(value)
      return
    }
    const reader = response.body!.pipeThrough(new TextDecoderStream()).getReader()
    let pending = '',
      data: string[] = []
    function event() {
      const text = data.join('\n')
      data = []
      if (!text || text === '[DONE]') return
      const obj = JSON.parse(text)
      if (obj.type === 'error' || obj.type === 'response.failed' || obj.error)
        throw Error(obj.error?.message || 'Upstream error')
      const value =
        obj.choices?.[0]?.delta?.content ??
        (obj.type === 'response.output_text.delta' ? obj.delta : obj.delta?.text)
      if (typeof value === 'string') delta(value)
    }
    while (true) {
      const { value = '', done } = await reader.read()
      capture(value)
      pending += value
      const lines = pending.split(/\r?\n/)
      pending = done ? '' : lines.pop()!
      for (const line of lines) {
        if (!line) event()
        else if (line.startsWith('data:')) data.push(line.slice(5).trimStart())
      }
      if (done) {
        event()
        break
      }
    }
  } finally {
    inspect(raw)
  }
}
