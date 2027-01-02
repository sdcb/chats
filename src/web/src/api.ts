export type Rates = Partial<
  Record<
    | 'input'
    | 'output'
    | 'read'
    | 'write'
    | 'fee'
    | 'hold'
    | 'expenseInput'
    | 'expenseOutput'
    | 'expenseRead'
    | 'expenseWrite'
    | 'expenseFee',
    number | null
  >
>
export type Channel = {
  revision: number
  reviewedModels: string[]
  lastProbeMs?: number
  protocols: string
  timeout: number
  healthPath?: string
  retry: boolean
  id: number
  name: string
  baseUrl: string
  enabled: boolean
  hasSecret: boolean
}
export type Model = {
  rates?: Rates
  context?: number
  display?: string
  description?: string
  listed?: boolean | null
  grants?: number[]
  id: number
  name: string
  inputPrice: number
  outputPrice: number
  enabled: boolean
}
export type Binding = {
  effective: string[]
  weight: number
  protocols: string
  rates?: Rates
  modelId: number
  channelId: number
  upstream: string
  priority: number
}
export type Account = {
  id: number
  name: string
  enabled: boolean
  unlimited: boolean
  balance: number
  role: 1 | 10 | 100
  admin: boolean
  email?: string
}
export type Key = {
  id: number
  name: string
  userId: number
  budget?: number
  models?: string
  suffix?: string
  created?: number
  copyable: boolean
  restricted: boolean
  spent: number
  lastUsed?: number
  prefix: string
  expires?: number
  enabled: boolean
}
export type Hour = {
  hourStart: number
  requests: number
  errors: number
  input: number
  output: number
  cost: number
  durationMs: number
}
export type Entry = {
  id: number
  created: number
  user: string
  model: string
  channel: string
  status: number
  durationMs: number
  ttftMs: number | null
  input: number | null
  output: number | null
  cost: number
  request: string
  protocol: string
  cached: number
  expense: number
  queueMs: number
  evidence?: string
  retries: number
  state: string
  stream: boolean
}
export type Movement = {
  created: number
  user: string
  delta: number
  balance: number
  reason: string
  usageId: number | null
}
export type State = {
  currency: string
  decimals: number
  available: { id: string; capabilities: string[]; allowed: string[]; protocols: ('chat' | 'responses' | 'messages')[] }[]
  me: Account & { hasPassword: boolean }
  channels: Channel[]
  models: Model[]
  bindings: Binding[]
  users: Account[]
  keys: Key[]
  hours: Hour[]
  logs: Entry[]
  ledger: Movement[]
}
export type Translate = (zh: string, en: string) => string
let symbol = '$',
  precision = 6
export function setMoneyFormat(currency: string, decimals: number) {
  symbol = currency
  precision = decimals
}
export const money = (n: number) => formatMoney(n, symbol, precision)
export const formatMoney = (n: number, symbol: string, precision: number) =>
  symbol +
  (n / 1e6).toLocaleString('en', {
    maximumFractionDigits: precision,
    minimumFractionDigits: Math.min(2, precision),
  })
export const time = (n: number) =>
  new Date(n * 1000).toLocaleString(undefined, {
    hour12: false,
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit',
  })
export const elapsed = (n: number | null) =>
  n == null ? '—' : n < 1000 ? n + ' ms' : (n / 1000).toFixed(2) + ' s'
export const num = (n: number | null) => (n == null ? '—' : n.toLocaleString('en'))
export async function request(path: string, body?: unknown, signal?: AbortSignal, method?: string) {
  const response = await fetch(path.startsWith('/') ? path : '/api/' + path, {
    method: method ?? (body ? 'POST' : 'GET'),
    headers: { 'X-Chats': '1', 'Content-Type': 'application/json' },
    body: body ? JSON.stringify(body) : undefined,
    signal,
  })
  if (!response.ok) {
    if (response.status === 401 && !path.startsWith('/') && path !== 'login' && path !== 'logout')
      window.dispatchEvent(new Event('expired'))
    let text = await response.text()
    try {
      text = JSON.parse(text).error.message || text
    } catch {}
    throw new Error(text.slice(0, 300) || 'HTTP ' + response.status)
  }
  return response
}
export async function overview(before = 0, filters = ''): Promise<State> {
  const data: State = await (await request('overview?before=' + before + '&' + filters)).json()
  return data
}
export async function manage(resource: string, body: unknown): Promise<{ id: number; key?: string }> {
  return (await request('manage/' + resource, body)).json()
}
export function available(s: State) {
  return s.models.filter((m) =>
    s.available.some(
      (item) =>
        item.id === m.name && item.protocols.some((p) => ['chat', 'responses', 'messages'].includes(p)),
    ),
  )
}
