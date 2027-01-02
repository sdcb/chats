import { useEffect, useState, useRef, type FormEvent, type ReactNode } from 'react'
import { createRoot } from 'react-dom/client'
import {
  SlidersHorizontal, Gauge, Users, HeartPulse, ClipboardList, Scale, ListFilter,
  Settings,
  Terminal,
  Activity,
  ArrowRight,
  Boxes,
  ChartNoAxesCombined,
  Check,
  ChevronRight,
  CircleHelp,
  Copy,
  Eye,
  EyeOff,
  Globe2,
  KeyRound,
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
} from 'lucide-react'
import {
  available,
  manage,
  money,
  overview,
  request,
  setMoneyFormat,
  type State,
  type Translate,
} from './api'
import { Routes } from './routes'
import { Resources, Editor, type Edit } from './resources'
import { Catalog } from './catalog'
import { Workspace } from './workspace'
import { Keys } from './keys'
import { Playground } from './play'
import { Diagnostics } from './diagnostics'
import { Monitor } from './monitor'
import { Home, SiteEditor, initialSite, Brand, colors, iconUrl } from './site'
import './style.css'
import './site.css'

const icons = {
  overview: ChartNoAxesCombined,
  playground: MessageSquareText,
  keys: KeyRound,
  logs: ScrollText,
  stats: Activity,
  ledger: Wallet,
  routes: Network,
  users: UsersRound,
  policies: SlidersHorizontal,
  monitor: Activity,
  concurrency: Users,
  decisions: ListFilter,
  performance: Gauge,
  health: HeartPulse,
  settlement: Scale,
  audit: ClipboardList,
  diagnostics: Terminal,
  site: Settings,
  account: KeyRound,
}
type Page = keyof typeof icons
const pages = Object.keys(icons) as Page[]
function current(): Page {
  if (['/models', '/channels'].includes(location.pathname)) return 'routes'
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
  login: (key: string, name: string) => void
  tools: ReactNode
  error: string
  busy: boolean
}) {
  const [show, setShow] = useState(false)
  return (
    <div className="login">
      <section>
        <Brand site={site} />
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
            login(String(data.get('key')), String(data.get('name')))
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

const personal = ['overview', 'playground', 'keys', 'logs', 'stats', 'ledger', 'account']
function canOpen(p: Page, me: State['me']) {
  if (p === 'site' || p === 'diagnostics') return me.role === 100
  return personal.includes(p) || me.admin
}
function App() {
  const [site, publish] = useState(initialSite),
    [siteLoaded, loaded] = useState(false),
    [siteError, siteFail] = useState(false)
  const catalog = /^\/catalog\/?$/.test(location.pathname)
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
    const icon = document.querySelector<HTMLLinkElement>('link[rel="icon"]')
    if (icon && siteLoaded) icon.href = iconUrl(site)
    el.dataset.accent = site.accent
    for (const [key, value] of Object.entries(colors(site.accent))) el.style.setProperty(key, String(value))
  }, [site.accent, site.revision, siteLoaded])

  const [lang, language] = useState(localStorage.lang || (navigator.language.startsWith('zh') ? 'zh' : 'en'))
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
  const serial = useRef(0)
  function publishSite(next: typeof initialSite) {
    publish(next)
    setMoneyFormat(next.currency, next.decimals)
    set((old) => old && { ...old, currency: next.currency, decimals: next.decimals })
  }
  const labels = {
    stats: t('用量统计', 'Usage statistics'),
    site: t('站点设置', 'Site settings'),
    overview: t('概览', 'Overview'),
    playground: 'Playground',
    routes: t('模型路由', 'Model routing'),
    keys: t('API 密钥', 'API keys'),
    users: t('用户', 'Users'),
    logs: t('使用日志', 'Usage logs'),
    diagnostics: t('运行日志', 'Runtime logs'),
    monitor: t('实时监控', 'Live requests'),
    policies: t('并发策略','Concurrency policies'),
    concurrency: t('公平并发调度','Fair scheduling'),
    decisions: t('限流记录','Decisions'),
    performance: t('网关性能','Performance'),
    health: t('渠道健康','Channel health'),
    settlement: t('异常对账','Reconciliation'),
    audit: t('操作审计','Audit'),
    account: t('我的账户', 'My account'),
    ledger: t('账单明细', 'Ledger'),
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
  }
  async function refresh(key?: string, name?: string) {
    const id = ++serial.current
    setBusy(true)
    fail('')
    try {
      if (key) {
        await request('login', { name, password: key })
        sessionStorage.signed = '1'
      }
      const state = await overview()
      if (id !== serial.current) return
      if (!canOpen(current(), state.me)) setPage('playground')
      setMoneyFormat(state.currency, state.decimals)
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

      if (sessionStorage.signed) refresh()
    }
    window.addEventListener('expired', expired)
    window.addEventListener('popstate', pop)
    if (catalog || location.pathname === '/')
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
    document.title = catalog
      ? t('模型广场', 'Model catalog') + ' · ' + site.brand
      : home
        ? site.brand
        : (s ? labels[page] : t('登录', 'Sign in')) + ' · ' + site.brand
  }, [lang, dark, mode, page, site.brand, home, s, catalog])
  function go(p: Page, query = '') {
    history.pushState({}, '', '/' + p + query)
    setPage(p)
    open(false)
    fail('')

    refresh()
    window.scrollTo(0, 0)
  }
  const tools = (
    <>
      {!catalog && (
        <a className="catalog-link" href="/catalog">
          <Boxes />
          <span>{t('模型广场', 'Model catalog')}</span>
        </a>
      )}
      <button className="bare" title={t('切换语言', 'Language')} onClick={() => language(t('en', 'zh'))}>
        <Globe2 />
        {t('EN', '中文')}
      </button>
      <button className="bare" title={t('切换主题', 'Theme')} onClick={() => theme(dark ? 'light' : 'dark')}>
        {dark ? <Sun /> : <Moon />}
      </button>
    </>
  )
  if ((home || catalog) && siteError)
    return (
      <p className="error" role="alert">
        {t('首页加载失败，请刷新。', 'Unable to load homepage. Reload to retry.')}
      </p>
    )
  if ((home || catalog) && !siteLoaded) return null
  if (catalog) return <Catalog site={site} tools={tools} t={t} signed={!!sessionStorage.signed} />
  if (home) return <Home site={site} tools={tools} t={t} signed={!!s || !!sessionStorage.signed} />
  if (!s) return <Login site={site} t={t} login={refresh} tools={tools} error={error} busy={busy} />
  const ready = available(s)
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
          <Brand site={site} />
          <button className="bare desktop" title={t('收起', 'Collapse')} onClick={() => collapse(!collapsed)}>
            <PanelLeftClose />
          </button>
          <button className="bare mobile" onClick={() => open(false)}>
            <X />
          </button>
        </div>
        <nav>
          {pages
            .filter((p) => canOpen(p, s.me))
            .map((p, i) => {
              const Icon = icons[p]
              return (
                <div key={p}>
                  {p === 'overview' && <small>{t('工作区', 'Workspace')}</small>}
                  {p === 'logs' && <small>{t('用量与计费', 'Usage & billing')}</small>}
                  {p === 'routes' && <small>{t('网关管理', 'Gateway')}</small>}
                  {p === 'monitor' && <small>{t('运行监控','Monitoring')}</small>}
                  {p === 'settlement' && <small>{t('系统管理', 'System')}</small>}
                  <button title={labels[p]} onClick={() => go(p)} className={page === p ? 'active' : ''}>
                    <Icon />
                    <span>{labels[p]}</span>
                  </button>
                </div>
              )
            })}
        </nav>
        <div className="account">
          <b>{s.me.name.slice(0, 1).toUpperCase()}</b>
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
              {page !== 'diagnostics' && (
                <button
                  className="square"
                  title={t('刷新', 'Refresh')}
                  disabled={busy}
                  onClick={() => refresh()}
                >
                  <RefreshCw className={busy ? 'spin' : ''} />
                </button>
              )}
              {['users', 'keys'].includes(page) && (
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
              {s.me.admin && next && (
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
            </>
          )}
          {['overview', 'logs', 'ledger', 'stats'].includes(page) && (
            <Workspace key={page + s.me.id} s={s} t={t} page={page} go={go} />
          )}
          {page === 'keys' && (
            <Keys
              s={s}
              t={t}
              edit={(item) => editor({ resource: 'keys', item })}
              logs={(id) => go('logs', '?key=' + id)}
              refresh={() => refresh()}
            />
          )}
          {page === 'playground' && (
            <Playground icon={iconUrl(site)} state={s} t={t} setup={() => go('routes')} />
          )}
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
              <div className="actions" style={{ marginTop: 16 }}>
                <button className="primary">{t('修改密码并重新登录', 'Change password and sign out')}</button>
              </div>
            </form>
          )}
          {['monitor','policies','concurrency','decisions','performance','health','settlement','audit'].includes(page) && s.me.admin && (
            <Monitor key={page} page={page} s={s} t={t} inspect={(c) => editor({ resource: 'channels', item: c, tab: 1 })} />
          )}
          {page === 'site' && s.me.role === 100 && siteError && (
            <p className="error">
              {t('站点设置加载失败，请刷新。', 'Failed to load site settings. Reload to retry.')}
            </p>
          )}
          {page === 'site' && siteLoaded && s.me.role === 100 && (
            <SiteEditor site={site} publish={publishSite} t={t} />
          )}
          {page === 'diagnostics' && s.me.role === 100 && <Diagnostics t={t} />}
          {s.me.admin && page === 'routes' && <Routes s={s} t={t} edit={editor} refresh={refresh} />}
          {s.me.admin && page === 'users' && <Resources page={page} s={s} t={t} edit={editor} save={save} />}
        </main>
      </div>
      {edit && <Editor edit={edit} s={s} t={t} close={() => editor(null)} save={save} />}
      {token && (
        <div className="shade">
          <div className="dialog" role="dialog">
            <h2>{t('保存 API 密钥', 'Save your API key')}</h2>
            <p>
              {t(
                '请妥善保存，也可在个人密钥页再次复制。',
                'Store securely. You can copy it again from API keys.',
              )}
            </p>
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
