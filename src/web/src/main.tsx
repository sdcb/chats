import { useEffect, useState, useRef, type FormEvent, type ReactNode } from 'react'
import { createRoot } from 'react-dom/client'
import {
  Settings,
  Terminal,
  ListCollapse,
  Activity,
  ArrowRight,
  ArrowUpRight,
  Boxes,
  ChartNoAxesCombined,
  Check,
  ChevronRight,
  CircleHelp,
  Coins,
  Copy,
  Eye,
  EyeOff,
  Globe2,
  KeyRound,
  Layers3,
  LogOut,
  Menu,
  MessageSquareText,
  Moon,
  Network,
  PanelLeftClose,
  Plus,
  RefreshCw,
  ScrollText,
  Sun,
  UsersRound,
  Wallet,
  X,
  Zap,
} from 'lucide-react'
import {
  available,
  elapsed,
  manage,
  money,
  num,
  overview,
  request,
  time,
  type State,
  type Translate,
} from './api'
import { Resources, Editor, type Edit } from './resources'
import { Playground } from './play'
import { Diagnostics } from './diagnostics'
import { Appearance } from './appearance'
import { Monitor } from './monitor'
import { Home, SiteEditor, initialSite, Brand, colors } from './site'
import './style.css'
import './site.css'

const icons = {
  overview: ChartNoAxesCombined,
  playground: MessageSquareText,
  channels: Network,
  models: Boxes,
  keys: KeyRound,
  users: UsersRound,
  logs: ScrollText,
  ledger: Wallet,
  account: KeyRound,
  monitor: Activity,
  diagnostics: Terminal,
  site: Settings,
}
type Page = keyof typeof icons
const pages = Object.keys(icons) as Page[]
function current(): Page {
  const p = location.pathname.slice(1) as Page
  return pages.includes(p) ? p : 'overview'
}
function Login({
  site,
  t,
  login,
  tools,
  error,
  busy,
}: {
  t: Translate
  site: typeof initialSite
  login: (key: string, before: number, name: string) => void
  tools: ReactNode
  error: string
  busy: boolean
}) {
  const [show, setShow] = useState(false)
  return (
    <div className="login">
      <section>
        <Brand name={site.brand} />
        <div className="intro">
          <span className="overline">AI GATEWAY &nbsp; / &nbsp; 02</span>
          <h1>
            {t('一个入口，', 'One gateway,')}
            <br />
            {t('连接你的模型。', 'all your models.')}
          </h1>
          <p>
            {t(
              '管理模型和渠道，在 Playground 里试用，随时查看用量与费用。',
              'Manage routes, try models in the Playground and track usage in one place.',
            )}
          </p>
        </div>
        <img className="art" src="/gateway.svg" alt="" />
        <footer>{site.brand} &nbsp; / &nbsp; Open source AI gateway</footer>
      </section>
      <main>
        <div className="tools">{tools}</div>
        <form
          onSubmit={(e: FormEvent<HTMLFormElement>) => {
            e.preventDefault()
            const data = new FormData(e.currentTarget)
            login(String(data.get('key')), 0, String(data.get('name')))
          }}
        >
          <div className="icon big">
            <KeyRound size={26} />
          </div>
          <h2>{t('登录控制台', 'Sign in to ' + site.brand)}</h2>
          <label>
            {t('用户名', 'Username')}
            <input name="name" autoComplete="username" defaultValue="Admin" required />
          </label>
          <label>
            {t('密码或初始化密钥', 'Password or setup key')}
            <span className="field">
              <input
                autoFocus
                name="key"
                type={show ? 'text' : 'password'}
                required

                autoComplete="current-password"
              />
              <button
                type="button"
                className="bare"
                aria-label={t('显示或隐藏', 'Show or hide')}
                onClick={() => setShow(!show)}
              >
                {show ? <EyeOff /> : <Eye />}
              </button>
            </span>
          </label>
          {error && (
            <p className="error" role="alert">
              {error}
            </p>
          )}
          <button className="primary wide" disabled={busy}>
            {busy ? t('连接中…', 'Connecting…') : t('进入控制台', 'Sign in')}
            <ArrowRight />
          </button>
          <div className="tip">
            <CircleHelp />
            <div>
              {t(
                '首次运行？密钥保存在服务端数据目录的',
                'First launch? Find the key in the server data directory at',
              )}{' '}
              <code>admin.key</code>
              {t('，或使用你配置的', ' or use your configured')} <code>CHATS_ADMIN_KEY</code>。
            </div>
          </div>
        </form>
      </main>
    </div>
  )
}

function Traffic({ s, t }: { s: State; t: Translate }) {
  const end = Math.floor(Date.now() / 3600000) * 3600
  const rows = Array.from({ length: 24 }, (_, i) => {
    const n = end - (23 - i) * 3600
    return {
      label: new Date(n * 1000).getHours().toString().padStart(2, '0') + ':00',
      ...s.hours.find((h) => h.hourStart === n),
    }
  })
  const max = Math.max(4, ...rows.map((h) => h.requests || 0))
  const ceiling = Math.ceil(max / 4) * 4
  return (
    <section className="panel chart">
      <div className="row between">
        <h3>{t('请求趋势', 'Request volume')}</h3>
        <span className="legend">
          <i />
          {t('成功', 'Success')}
          <i />
          {t('错误', 'Error')}
        </span>
      </div>
      <div className="plot">
        {[4, 3, 2, 1, 0].map((n) => (
          <div className="gridline" key={n} style={{ bottom: n * 25 + '%' }}>
            <span>{num((n * ceiling) / 4)}</span>
          </div>
        ))}
        {rows.map((h, i) => (
          <div key={i} className="bar" tabIndex={0} aria-label={h.label + ' ' + (h.requests || 0)}>
            <div className="hover">
              {h.label} · {h.requests || 0} {t('次请求', 'requests')} / {h.errors || 0} {t('错误', 'errors')}
            </div>
            <b style={{ height: (100 * (h.errors || 0)) / ceiling + '%' }} />
            <em style={{ height: (100 * ((h.requests || 0) - (h.errors || 0))) / ceiling + '%' }} />
            {(i % 4 === 0 || i === 23) && <small>{h.label}</small>}
          </div>
        ))}
        {max === 4 && !rows.some((h) => h.requests) && (
          <span className="nodat">{t('过去 24 小时暂无请求', 'No requests in the past 24 hours')}</span>
        )}
      </div>
    </section>
  )
}

function Logs({ s, t, short = false }: { s: State; t: Translate; short?: boolean }) {
  return (
    <>
      <div className="mobileLogs">
        {s.logs.slice(0, short ? 5 : 50).map((l) => (
          <article key={l.id}>
            <div className="row between">
              <strong>{l.model}</strong>
              <span className={l.status >= 400 ? 'badge red' : 'badge healthy'}>{l.status}</span>
            </div>
            <p>
              {l.channel} · {l.user} · {time(l.created)}
            </p>
            <div className="row between">
              <span>
                TTFT {elapsed(l.ttftMs)} · {elapsed(l.durationMs)}
              </span>
              <span>{money(l.cost)}</span>
            </div>
            <small>
              {t('输入 / 输出', 'In / out')} {num(l.input)} / {num(l.output)}
            </small>
          </article>
        ))}
      </div>
      <div className="tablewrap logtable">
        <table>
          <thead>
            <tr>
              {[
                t('时间', 'Time'),
                t('模型', 'Model'),
                t('渠道', 'Channel'),
                t('用户', 'User'),
                t('状态', 'Status'),
                'TTFT',
                t('耗时', 'Duration'),
                t('输入 / 输出', 'In / Out'),
                t('费用', 'Cost'),
                ...(!short
                  ? [
                      'API',
                      'ID',
                      t('缓存', 'Cached'),
                      'tok/s',
                      t('成本', 'Expense'),
                      t('排队', 'Queued'),
                      t('重试', 'Retries'),
                      t('结算', 'Settlement'),
                    ]
                  : []),
              ].map((c) => (
                <th key={c}>{c}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {s.logs.slice(0, short ? 5 : 50).map((l) => (
              <tr key={l.id}>
                <td>{time(l.created)}</td>
                <td>
                  <strong>{l.model}</strong>
                  {l.stream && <Zap className="tiny" />}
                </td>
                <td>{l.channel}</td>
                <td>{l.user}</td>
                <td>
                  <span className={l.status >= 400 ? 'badge red' : 'badge healthy'}>{l.status}</span>
                </td>
                <td>{elapsed(l.ttftMs)}</td>
                <td>{elapsed(l.durationMs)}</td>
                <td>
                  {num(l.input)} / {num(l.output)}
                </td>
                <td className="amount">{money(l.cost)}</td>
                {!short && (
                  <>
                    <td>{l.protocol}</td>
                    <td>
                      <code>{l.request}</code>
                    </td>
                    <td>{l.cached}</td>
                    <td>
                      {l.output && l.durationMs > (l.ttftMs ?? 0)
                        ? ((l.output * 1000) / (l.durationMs - (l.ttftMs ?? 0))).toFixed(1)
                        : '—'}
                    </td>
                    <td>{money(l.expense)}</td>
                    <td>{elapsed(l.queueMs)}</td>
                    <td>
                      {l.request ? (
                        <button
                          onClick={async () => {
                            try {
                              const events: {
                                number: number
                                channel: string
                                status: number
                                elapsed: number
                              }[] = await (await request('attempts/' + l.request)).json()
                              alert(
                                events
                                  .map((a) => [a.number, a.channel, a.status, elapsed(a.elapsed)].join(' · '))
                                  .join('\n') || t('无记录', 'No attempts'),
                              )
                            } catch (e) {
                              alert((e as Error).message)
                            }
                          }}
                        >
                          {l.retries}
                        </button>
                      ) : (
                        l.retries
                      )}
                    </td>
                    <td>
                      {l.state} <small>{l.evidence}</small>
                    </td>
                  </>
                )}
              </tr>
            ))}
          </tbody>
        </table>
        {!s.logs.length && (
          <div className="empty">
            <ScrollText />
            {t(
              '发起一次模型请求后，用量会显示在这里。',
              'Usage appears here after your first model request.',
            )}
          </div>
        )}
      </div>
    </>
  )
}
function App() {
  const [site, publish] = useState(initialSite),
    [siteLoaded, loaded] = useState(false),
    [siteError, siteFail] = useState(false)
  const [home, showHome] = useState(location.pathname === '/')
  useEffect(() => {
    let active = true
    request('site')
      .then((r) => r.json())
      .then((v) => {
        if (active) {
          publish(v)
          loaded(true)
        }
      })
      .catch(() => {
        if (active) siteFail(true)
      })
    return () => {
      active = false
    }
  }, [])
  useEffect(() => {
    const el = document.documentElement
    el.dataset.accent = site.accent
    for (const [key, value] of Object.entries(colors(site.accent))) el.style.setProperty(key, String(value))
  }, [site.accent])

  const [lang, language] = useState(localStorage.lang || (navigator.language.startsWith('zh') ? 'zh' : 'en'))
  const [compact, density] = useState(localStorage.density !== 'standard')
  useEffect(() => {
    document.documentElement.dataset.density = localStorage.density = compact ? 'compact' : 'standard'
  }, [compact])
  const [mode, theme] = useState(localStorage.theme || 'system')
  const [systemDark, detect] = useState(matchMedia('(prefers-color-scheme: dark)').matches)
  useEffect(() => {
    const media = matchMedia('(prefers-color-scheme: dark)')
    const sync = () => detect(media.matches)
    media.addEventListener('change', sync)
    return () => media.removeEventListener('change', sync)
  }, [])
  const dark = mode === 'system' ? systemDark : mode === 'dark'
  const t: Translate = (a, b) => (lang === 'zh' ? a : b)
  const [s, set] = useState<State | null>(null),
    [page, setPage] = useState(current)
  const [busy, setBusy] = useState(false),
    [error, fail] = useState(''),
    [opened, open] = useState(false),
    [collapsed, collapse] = useState(false)
  const [edit, editor] = useState<Edit | null>(null),
    [token, setToken] = useState(''),
    [copied, copy] = useState(false)
  const [cursors, historyStack] = useState<number[]>([0])
  const serial = useRef(0),
    filters = useRef('')
  const labels = {
    site: t('站点设置', 'Site settings'),
    overview: t('概览', 'Overview'),
    playground: 'Playground',
    channels: t('渠道', 'Channels'),
    models: t('模型', 'Models'),
    keys: t('API 密钥', 'API keys'),
    users: t('用户', 'Users'),
    logs: t('使用日志', 'Usage logs'),
    diagnostics: t('运行日志', 'Runtime logs'),
    monitor: t('监控与并发', 'Concurrency'),
    account: t('我的账户', 'My account'),
    ledger: t('账户流水', 'Ledger'),
  }
  function logout() {
    void request('logout', {}).catch(() => {})
    clearSession()
  }
  function clearSession() {
    sessionStorage.removeItem('signed')
    serial.current++
    open(false)
    set(null)
    setToken('')
    editor(null)
    fail('')
    setBusy(false)
    historyStack([0])
  }
  async function refresh(key?: string, before = 0, name?: string) {
    const id = ++serial.current
    setBusy(true)
    fail('')
    try {
      if (key) {
        await request('login', { name, password: key })
        sessionStorage.signed = '1'
      }
      const state = await overview(before, current() === 'logs' ? filters.current : '')
      if (id !== serial.current) return
      if (!state.me.admin && !['playground', 'keys', 'account'].includes(current())) setPage('playground')
      set(state)
    } catch (e) {
      if (id === serial.current) fail((e as Error).message)
    } finally {
      if (id === serial.current) setBusy(false)
    }
  }
  useEffect(() => {
    function expired() {
      clearSession()
      fail(t('登录已失效', 'Session expired'))
    }
    const pop = () => {
      showHome(location.pathname === '/')
      setPage(current())
      historyStack([0])
      if (sessionStorage.signed) refresh()
    }
    window.addEventListener('expired', expired)
    window.addEventListener('popstate', pop)
    if (location.pathname === '/')
      return () => {
        window.removeEventListener('expired', expired)
        window.removeEventListener('popstate', pop)
      }
    if (sessionStorage.signed) refresh()
    else {
      const start = serial.current
      fetch('/api/overview')
        .then(async (res) => {
          if (res.ok && start === serial.current) {
            sessionStorage.signed = '1'
            await refresh()
          }
        })
        .catch(() => {})
    }
    return () => {
      window.removeEventListener('expired', expired)
      window.removeEventListener('popstate', pop)
    }
  }, [])
  useEffect(() => {
    document.documentElement.dataset.theme = dark ? 'dark' : 'light'
    localStorage.theme = mode
    localStorage.lang = lang
    document.documentElement.lang = lang
    document.title = home ? site.brand : (s ? labels[page] : t('登录', 'Sign in')) + ' · ' + site.brand
  }, [lang, dark, mode, page, site.brand, home, s])
  function go(p: Page) {
    history.pushState({}, '', '/' + p)
    setPage(p)
    open(false)
    fail('')
    historyStack([0])
    refresh()
    window.scrollTo(0, 0)
  }
  const tools = (
    <>
      <Appearance t={t} mode={mode} change={theme} compact={compact} density={density} />
      <button
        className="bare density"
        aria-pressed={compact}
        title={compact ? t('标准密度', 'Standard density') : t('紧凑密度', 'Compact density')}
        onClick={() => density(!compact)}
      >
        <ListCollapse />
      </button>
      <button className="bare" title={t('切换语言', 'Language')} onClick={() => language(t('en', 'zh'))}>
        <Globe2 />
        {t('EN', '中文')}
      </button>
      <button className="bare" title={t('切换主题', 'Theme')} onClick={() => theme(dark ? 'light' : 'dark')}>
        {dark ? <Sun /> : <Moon />}
      </button>
    </>
  )
  if (home && siteError)
    return (
      <p className="error" role="alert">
        {t('首页加载失败，请刷新。', 'Unable to load homepage. Reload to retry.')}
      </p>
    )
  if (home && !siteLoaded) return null
  if (home) return <Home site={site} tools={tools} t={t} signed={!!s || !!sessionStorage.signed} />
  if (!s) return <Login site={site} t={t} login={refresh} tools={tools} error={error} busy={busy} />
  const sum = (f: 'requests' | 'input' | 'output' | 'errors' | 'cost' | 'durationMs') =>
    s.hours.reduce((a, h) => a + h[f], 0)
  const count = sum('requests'),
    ready = available(s)
  const stats = [
    [t('总请求数', 'Requests'), num(count), Activity],
    [t('消耗 Token', 'Tokens'), num(sum('input') + sum('output')), Layers3],
    [t('成功率', 'Success rate'), count ? ((1 - sum('errors') / count) * 100).toFixed(1) + '%' : '—', Check],
    [t('总费用', 'Total cost'), money(sum('cost')), Coins],
  ] as const
  async function save(resource: string, body: unknown, bind?: string) {
    const result = await manage(resource, body)
    editor(null)
    if (result.key) {
      setToken(result.key)
      copy(false)
    }
    await refresh()
    if (bind) editor({ resource: 'bindings', item: { channelId: result.id, upstream: bind } })
  }
  const missing = s.logs.filter(
    (l) => l.status >= 200 && l.status < 300 && (l.input === null || l.output === null),
  ).length
  const next = !s.channels.some((c) => c.enabled)
    ? 'channels'
    : !s.models.some((m) => m.enabled)
      ? 'models'
      : !ready.length
        ? 'bindings'
        : !s.keys.some((k) => k.enabled)
          ? 'keys'
          : null
  const action = (p: typeof next) =>
    p === 'channels'
      ? t('添加渠道', 'Add channel')
      : p === 'models'
        ? t('创建模型', 'Create model')
        : p === 'bindings'
          ? t('绑定渠道', 'Bind channel')
          : t('创建密钥', 'Create key')
  return (
    <div className={'shell ' + (opened ? 'opened ' : '') + (collapsed ? 'compact' : '')}>
      {opened && <div className="shade" onClick={() => open(false)} />}
      <aside>
        <div className="row between">
          <Brand name={site.brand} />
          <button className="bare desktop" title={t('收起', 'Collapse')} onClick={() => collapse(!collapsed)}>
            <PanelLeftClose />
          </button>
          <button className="bare mobile" onClick={() => open(false)}>
            <X />
          </button>
        </div>
        <nav>
          {pages
            .filter((p) => s.me.admin || ['keys', 'playground', 'account'].includes(p))
            .map((p, i) => {
              const Icon = icons[p]
              return (
                <div key={p}>
                  {[0, 2, 6].includes(i) && (
                    <small>
                      {i === 0
                        ? t('工作区', 'Workspace')
                        : i === 2
                          ? t('网关管理', 'Gateway')
                          : t('用量与计费', 'Usage & billing')}
                    </small>
                  )}
                  <button title={labels[p]} onClick={() => go(p)} className={page === p ? 'active' : ''}>
                    <Icon />
                    <span>{labels[p]}</span>
                  </button>
                </div>
              )
            })}
        </nav>
        <div className="account">
          <b>A</b>
          <div>
            {s.me.name}
            <small className="amount">{money(s.me.balance)}</small>
          </div>
          <button title={t('退出', 'Sign out')} className="bare" onClick={logout}>
            <LogOut />
          </button>
        </div>
      </aside>
      <div className="workspace">
        <header>
          <button
            className="bare mobile"
            aria-label={t('展开导航', 'Open navigation')}
            onClick={() => open(true)}
          >
            <Menu />
          </button>
          <span className="crumb">
            {site.brand} <ChevronRight />
          </span>
          <strong>{labels[page]}</strong>
          <div className="tools">{tools}</div>
        </header>
        <main>
          {!s.me.hasPassword && page !== 'account' && (
            <button className="notice" onClick={() => go('account')}>
              {t('请设置管理员密码以停用初始化密钥', 'Set a password to retire the setup key')}
            </button>
          )}
          <div className="row between heading">
            <h1>{labels[page]}</h1>
            <div className="row">
              {page === 'overview' && <span className="muted">{t('近 24 小时', 'Last 24 hours')}</span>}
              {page !== 'diagnostics' && (
                <button
                  className="square"
                  title={t('刷新', 'Refresh')}
                  disabled={busy}
                  onClick={() => refresh(undefined, cursors.at(-1))}
                >
                  <RefreshCw className={busy ? 'spin' : ''} />
                </button>
              )}
              {['users', 'channels', 'models', 'keys'].includes(page) && (
                <button className="primary" onClick={() => editor({ resource: page })}>
                  <Plus />
                  {t('新建', 'New')}
                </button>
              )}
            </div>
          </div>
          {error && (
            <p className="error" role="alert">
              {error}
            </p>
          )}
          {page === 'overview' && (
            <>
              {next && (
                <section className="start">
                  <div>
                    <h3>{t('接入第一个模型', 'Connect your first model')}</h3>
                    <p>
                      {t(
                        '配置上游地址，给模型绑定渠道，再为客户端签发密钥。',
                        'Configure an upstream, bind a model and issue a client key.',
                      )}
                    </p>
                    <div className="steps">
                      {(['channels', 'models', 'bindings', 'keys'] as const).map((p, i) => (
                        <span key={p} className={next === p ? 'now' : ''}>
                          {i + 1}. {action(p)}
                        </span>
                      ))}
                    </div>
                  </div>
                  <button className="primary" onClick={() => editor({ resource: next })}>
                    {action(next)}
                    <ArrowRight />
                  </button>
                </section>
              )}
              <div className="stats">
                {stats.map(([label, n, Icon]) => (
                  <div className="panel" key={label}>
                    <div className="row between">
                      <span>{label}</span>
                      <Icon />
                    </div>
                    <b>{n}</b>
                  </div>
                ))}
              </div>
              <div className="middle">
                <Traffic s={s} t={t} />
                <section className="panel routes">
                  <div className="row between">
                    <h3>{t('可用模型', 'Routable models')}</h3>
                    <button className="bare" title={labels.models} onClick={() => go('models')}>
                      <ArrowUpRight />
                    </button>
                  </div>
                  {ready.slice(0, 4).map((m) => (
                    <div className="route" key={m.id}>
                      <span className="icon">
                        <Boxes />
                      </span>
                      <div>
                        <strong>{m.name}</strong>
                        <small>
                          {
                            s.channels.find(
                              (c) =>
                                c.id ===
                                s.bindings.find(
                                  (b) =>
                                    b.modelId === m.id &&
                                    s.channels.some((a) => a.enabled && a.id === b.channelId),
                                )?.channelId,
                            )?.name
                          }
                        </small>
                      </div>
                      <i />
                    </div>
                  ))}
                  {!ready.length && (
                    <div className="empty">
                      <Boxes />
                      {t('还没有绑定可用渠道的模型', 'No active routes yet')}
                    </div>
                  )}
                  <button className="wide" onClick={() => go('playground')}>
                    <MessageSquareText />
                    {t('打开 Playground', 'Open Playground')}
                  </button>
                </section>
              </div>
              <section className="panel">
                <div className="row between padded">
                  <h3>{t('最近请求', 'Recent requests')}</h3>
                  <button className="bare" onClick={() => go('logs')}>
                    {t('查看全部', 'View all')}
                    <ChevronRight />
                  </button>
                </div>
                <Logs s={s} t={t} short />
              </section>
            </>
          )}
          {page === 'logs' && missing > 0 && (
            <div className="notice">
              <CircleHelp />
              {t(
                '本页有 ' +
                  missing +
                  ' 个成功请求未取得完整用量，未扣费。流式请求可尝试设置 stream_options.include_usage。',
                missing +
                  ' successful requests on this page lack complete usage and were not charged. Try stream_options.include_usage for streaming.',
              )}
            </div>
          )}
          {page === 'logs' && (
            <section className="panel">
              <form
                className="row padded"
                onSubmit={(e) => {
                  e.preventDefault()
                  filters.current = new URLSearchParams(
                    new FormData(e.currentTarget) as unknown as Record<string, string>,
                  ).toString()
                  historyStack([0])
                  refresh()
                }}
              >
                {(['user', 'model', 'channel'] as const).map((field, i) => (
                  <label key={field}>
                    {[t('用户', 'User'), t('模型', 'Model'), t('渠道', 'Channel')][i]}
                    <select name={field} defaultValue={new URLSearchParams(filters.current).get(field) ?? ''}>
                      <option value="">{t('全部', 'All')}</option>
                      {[s.users, s.models, s.channels][i].map((x) => (
                        <option key={x.id}>{x.name}</option>
                      ))}
                    </select>
                  </label>
                ))}
                <button className="primary">{t('筛选', 'Filter')}</button>
              </form>
              <Logs s={s} t={t} />
              <div className="row padded">
                <button
                  disabled={cursors.length === 1}
                  onClick={() => {
                    historyStack(cursors.slice(0, -1))
                    refresh(undefined, cursors.at(-2))
                  }}
                >
                  {t('上一页', 'Previous')}
                </button>
                <button
                  disabled={s.logs.length < 50}
                  onClick={() => {
                    const id = s.logs.at(-1)!.id
                    historyStack([...cursors, id])
                    refresh(undefined, id)
                  }}
                >
                  {t('下一页', 'Next')}
                </button>
              </div>
            </section>
          )}
          {page === 'playground' && <Playground state={s} t={t} setup={() => go('models')} />}
          {page === 'account' && (
            <form
              className="panel padded"
              onSubmit={async (e) => {
                e.preventDefault()
                try {
                  await request('password', Object.fromEntries(new FormData(e.currentTarget)))
                  clearSession()
                } catch (err) {
                  fail((err as Error).message)
                }
              }}
            >
              <h3>
                {s.me.name} · {money(s.me.balance)}
              </h3>
              <label>
                {t('当前密码或初始化密钥', 'Current password or setup key')}
                <input type="password" name="current" autoComplete="current-password" required />
              </label>
              <label>
                {t('新密码（至少 12 个字符）', 'New password (12+ characters)')}
                <input type="password" name="password" autoComplete="new-password" minLength={12} required />
              </label>
              <button className="primary">{t('修改密码并重新登录', 'Change password and sign out')}</button>
            </form>
          )}
          {page === 'monitor' && s.me.admin && (
            <Monitor s={s} t={t} inspect={(c) => editor({ resource: 'channels', item: c, tab: 1 })} />
          )}
          {page === 'site' && siteError && (
            <p className="error">
              {t('站点设置加载失败，请刷新。', 'Failed to load site settings. Reload to retry.')}
            </p>
          )}
          {page === 'site' && siteLoaded && s.me.admin && <SiteEditor site={site} publish={publish} t={t} />}
          {page === 'diagnostics' && s.me.admin && <Diagnostics t={t} />}
          {!['diagnostics', 'site', 'logs', 'overview', 'playground', 'account', 'monitor'].includes(
            page,
          ) && <Resources page={page} s={s} t={t} edit={editor} save={save} />}
        </main>
      </div>
      {edit && <Editor edit={edit} s={s} t={t} close={() => editor(null)} save={save} />}
      {token && (
        <div className="shade">
          <div className="dialog" role="dialog">
            <h2>{t('保存 API 密钥', 'Save your API key')}</h2>
            <p>{t('此密钥只显示一次。', 'This key will only be shown once.')}</p>
            <code className="secret">{token}</code>
            <div className="row between">
              <button
                onClick={async () => {
                  try {
                    await navigator.clipboard.writeText(token)
                    copy(true)
                  } catch {
                    window.getSelection()?.selectAllChildren(document.querySelector('.secret')!)
                  }
                }}
              >
                {copied ? <Check /> : <Copy />}
                {copied ? t('已复制', 'Copied') : t('复制', 'Copy')}
              </button>
              <button className="primary" onClick={() => setToken('')}>
                {t('完成', 'Done')}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}
createRoot(document.getElementById('root')!).render(<App />)
