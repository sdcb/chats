import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { Activity, Cable, ChevronDown, ChevronUp, GitFork, List, Plus, Unlink, Wrench, X } from 'lucide-react'
import {
  manage,
  money,
  request,
  type State,
  type Model,
  type Channel,
  type Binding,
  type Translate,
} from './api'
import { caption, groups } from './capabilities'
import type { Edit } from './resources'
import './routes.css'

type Props = { s: State; t: Translate; edit: (x: Edit) => void; refresh: () => Promise<void> }
type Load = { channel: number; active: number; capacity?: number }
const key = (b: Binding) => b.modelId + '-' + b.channelId
function groupLinks(rows: Binding[], id: (b: Binding) => number) {
  const result = new Map<number, Binding[]>()
  for (const row of rows) {
    const k = id(row)
    if (!result.has(k)) result.set(k, [])
    result.get(k)!.push(row)
  }
  return result
}
function useLoad() {
  const [loads, set] = useState<Map<number, Load>>()
  useEffect(() => {
    const abort = new AbortController()
    let timer: number
    async function poll() {
      if (!document.hidden)
        try {
          const rows: Load[] = await (await request('route-load', undefined, abort.signal)).json()
          set(new Map(rows.map((row) => [row.channel, row])))
        } catch {
          set(undefined)
        }
      if (!abort.signal.aborted) timer = window.setTimeout(poll, 5000)
    }
    poll()
    return () => {
      abort.abort()
      clearTimeout(timer)
    }
  }, [])
  return loads
}

function Wires({
  rows,
  highlight,
  status,
  describe,
  open,
}: {
  rows: Binding[]
  highlight: (b: Binding) => boolean
  status: (b: Binding) => string
  describe: (b: Binding) => string
  open: (b: Binding) => void
}) {
  const svg = useRef<SVGSVGElement>(null)
  const [paths, draw] = useState<Record<string, string>>({})
  useLayoutEffect(() => {
    const root = svg.current!.parentElement!
    const ports = Array.from(root.querySelectorAll<HTMLElement>('[data-port]'))
    function measure() {
      const base = root.getBoundingClientRect()
      const points = new Map(ports.map((p) => [p.dataset.port, p.getBoundingClientRect()]))
      const next: Record<string, string> = {}
      for (const b of rows) {
        const a = points.get('m' + b.modelId),
          z = points.get(key(b)) ?? points.get('c' + b.channelId)
        if (!a || !z) continue
        const x = a.left + a.width / 2 - base.left,
          y = a.top + a.height / 2 - base.top
        const u = z.left + z.width / 2 - base.left,
          v = z.top + z.height / 2 - base.top
        const mid = (x + u) / 2
        next[key(b)] = 'M' + x + ' ' + y + ' C' + mid + ' ' + y + ' ' + mid + ' ' + v + ' ' + u + ' ' + v
      }
      draw(next)
    }
    const observer = new ResizeObserver(measure)
    root.querySelectorAll('.route-node,.route-column').forEach((n) => observer.observe(n))
    observer.observe(root)
    measure()
    return () => observer.disconnect()
  }, [rows])
  return (
    <svg className="route-wires" ref={svg} aria-hidden="true">
      {rows.map((b) => (
        <g key={key(b)} className={status(b) + (highlight(b) ? '' : ' dim')} onClick={() => open(b)}>
          <title>{describe(b)}</title>
          <path d={paths[key(b)]} />
          <path className="hit" d={paths[key(b)]} />
        </g>
      ))}
    </svg>
  )
}

export function Routes({ s, t, edit, refresh }: Props) {
  const loads = useLoad()
  const [query, search] = useState(''),
    [filter, filterBy] = useState('all')
  const [list, showList] = useState(localStorage.routeView === 'list')
  const [small, resize] = useState(matchMedia('(max-width:760px)').matches)
  const [expanded, expand] = useState<Set<number>>(new Set())
  const [source, connect] = useState<number>()
  const [hover, highlight] = useState(''),
    [pin, select] = useState('')
  const [busy, pending] = useState(false),
    [error, fail] = useState('')
  const drag = useRef<number | undefined>(undefined)
  const focus = source ? 'm' + source : hover || pin
  const linear = small || list
  useEffect(() => {
    connect(undefined)
    select('')
    highlight('')
  }, [linear, query, filter])
  useEffect(() => {
    const media = matchMedia('(max-width:760px)')
    const change = () => resize(media.matches)
    function reset(e: KeyboardEvent) {
      if (e.key === 'Escape') {
        connect(undefined)
        select('')
      }
    }
    media.addEventListener('change', change)
    window.addEventListener('keydown', reset)
    return () => {
      media.removeEventListener('change', change)
      window.removeEventListener('keydown', reset)
    }
  }, [])
  const mm = new Map(s.models.map((m) => [m.id, m])),
    cc = new Map(s.channels.map((c) => [c.id, c]))
  const byModel = groupLinks(s.bindings, (b) => b.modelId)
  const byChannel = groupLinks(s.bindings, (b) => b.channelId)
  const usable = (b: Binding) =>
    mm.get(b.modelId)?.enabled &&
    cc.get(b.channelId)?.enabled &&
    !cc.get(b.channelId)?.maintenance &&
    b.effective.length > 0
  const top = new Map([...byModel].map(([id, rows]) => [id, rows.find(usable)?.priority]))
  function status(b: Binding) {
    const c = cc.get(b.channelId)!
    if (!mm.get(b.modelId)?.enabled || !c.enabled) return 'disabled'
    if (c.maintenance) return 'maintenance'
    if (!b.effective.length) return 'invalid'
    return top.get(b.modelId) === b.priority ? 'primary-link' : 'backup'
  }
  const term = query.trim().toLowerCase()
  const matches = (name: string) => name.toLowerCase().includes(term)
  const links = s.bindings.filter((b) => {
    if (
      filter === 'free' ||
      (filter === 'down' && usable(b)) ||
      (filter === 'maintenance' && !cc.get(b.channelId)?.maintenance)
    )
      return false
    return matches(b.upstream) || matches(mm.get(b.modelId)!.name) || matches(cc.get(b.channelId)!.name)
  })
  const visible = new Set(links)
  const left = new Set(links.map((b) => b.modelId)),
    right = new Set(links.map((b) => b.channelId))
  const channels = s.channels.filter(
    (c) =>
      right.has(c.id) ||
      (matches(c.name) &&
        (filter === 'all' ||
          (filter === 'maintenance' && c.maintenance) ||
          (filter !== 'maintenance' && !byChannel.has(c.id)))),
  )
  const models = s.models.filter(
    (m) =>
      left.has(m.id) ||
      (matches(m.name) && (filter === 'all' || (filter !== 'maintenance' && !byModel.has(m.id)))),
  )
  const order = new Map(channels.map((c, i) => [c.id, i]))
  const rank = (id: number) =>
    Math.min(...(byModel.get(id) ?? []).map((b) => order.get(b.channelId) ?? Infinity))
  models.sort((a, b) => rank(a.id) - rank(b.id))
  const position = new Map(models.map((m, i) => [m.id, i]))
  const grouped = groupLinks(links, (b) => b.channelId)
  const selected = (b: Binding) => !focus || focus === 'm' + b.modelId || focus === 'c' + b.channelId
  const describe = (b: Binding) =>
    [
      mm.get(b.modelId)!.name + ' → ' + cc.get(b.channelId)!.name + ' / ' + b.upstream,
      t('优先级', 'Priority') + ' ' + b.priority + ' · ' + t('权重', 'Weight') + ' ' + b.weight,
      b.effective.map(caption).join(' · ') || t('无有效协议', 'No protocol'),
      b.rates ? t('绑定定价', 'Binding pricing') : t('继承模型定价', 'Model pricing'),
    ].join('\n')
  function open(item: Partial<Binding>) {
    connect(undefined)
    highlight('')
    edit({ resource: 'bindings', item })
  }
  function attach(modelId: number, c: Channel) {
    drag.current = undefined
    open({ modelId, channelId: c.id })
  }
  async function toggle(resource: string, node: Channel | Model) {
    pending(true)
    fail('')
    try {
      await manage(resource, {
        id: node.id,
        revision: 'revision' in node ? node.revision : undefined,
        enabled: !node.enabled,
        maintenance: 'maintenance' in node ? !node.maintenance : undefined,
      })
    } catch (e) {
      fail((e as Error).message)
    } finally {
      await refresh()
      pending(false)
    }
  }
  function power(node: Channel | Model) {
    const text = (node.enabled ? t('停用', 'Disable') : t('启用', 'Enable')) + ' ' + node.name
    return (
      <button
        className="route-power"
        role="switch"
        aria-checked={node.enabled}
        aria-label={text}
        title={text}
        disabled={busy}
        onClick={() => toggle('revision' in node ? 'channel-status' : 'model-status', node)}
      >
        <i />
      </button>
    )
  }
  function emphasis(id: string, rows: Binding[]) {
    return {
      onMouseEnter: () => highlight(id),
      onMouseLeave: () => highlight(''),
      onClick: (e: React.MouseEvent) => {
        if (!(e.target as HTMLElement).closest('button')) select(pin === id ? '' : id)
      },
      className:
        'route-node' + (pin === id || focus === id ? ' chosen' : focus && !rows.some(selected) ? ' dim' : ''),
    }
  }
  function remove(b: Binding) {
    return (
      <button
        className="bare"
        title={t('解绑', 'Unbind') + ' ' + b.upstream}
        onClick={() => edit({ resource: 'unbind', item: b })}
      >
        <Unlink />
      </button>
    )
  }
  function modelNode(m: Model) {
    const rows = byModel.get(m.id) ?? []
    return (
      <div key={m.id} {...emphasis('m' + m.id, rows)}>
        <div className="route-heading">
          <button className="route-name" title={m.name} onClick={() => edit({ resource: 'models', item: m })}>
            {m.name}
          </button>
          {power(m)}
        </div>
        <div className="route-meta">
          {money(m.inputPrice)} / {money(m.outputPrice)}{' '}
          {m.context ? ' · ' + m.context.toLocaleString() + ' tokens' : ''}
        </div>
        <div className="route-foot">
          <span className={top.has(m.id) ? '' : 'route-alert'}>
            {rows.length
              ? rows.length + t(' 个渠道', rows.length === 1 ? ' channel' : ' channels')
              : t('未绑定', 'Unbound')}
            {rows.length > 0 && !top.has(m.id) ? t(' · 不可用', ' · Unavailable') : ''}
          </span>
          <button
            className="bare"
            disabled={!s.channels.length}
            onClick={() => open({ modelId: m.id, channelId: rows[0]?.channelId })}
          >
            <Cable />
            {t('绑定', 'Bind')}
          </button>
        </div>
        {!linear && (
          <button
            className="route-port"
            data-port={'m' + m.id}
            draggable
            title={t('拖动或点击连接渠道', 'Drag or click to connect a channel')}
            aria-pressed={source === m.id}
            onDragStart={(e) => {
              drag.current = m.id
              e.dataTransfer.setData('text/plain', String(m.id))
              e.dataTransfer.effectAllowed = 'link'
              connect(m.id)
            }}
            onDragEnd={() => {
              drag.current = undefined
              connect(undefined)
            }}
            onClick={() => connect(source === m.id ? undefined : m.id)}
          />
        )}
        {linear &&
          (byModel.get(m.id) ?? [])
            .filter((b) => visible.has(b))
            .map((b) => (
              <div className="upstream" key={key(b)}>
                <button title={describe(b)} onClick={() => open(b)}>
                  <span>
                    {cc.get(b.channelId)?.name} → {b.upstream}
                  </span>
                  <small>
                    {b.priority} × {b.weight}
                  </small>
                </button>
                {remove(b)}
              </div>
            ))}
      </div>
    )
  }
  function channelNode(c: Channel) {
    const rows = (grouped.get(c.id) ?? []).sort((a, b) => position.get(a.modelId)! - position.get(b.modelId)!)
    const collapse = rows.length > 5 && !expanded.has(c.id) && !term
    const load = loads?.get(c.id)
    const families = Object.entries(groups)
      .filter(([, ids]) => ids.some((id) => c.protocols.split(',').includes(id)))
      .map(([family]) => (family === 'chat' ? 'Chat' : caption(family)))
    return (
      <div
        key={c.id}
        {...emphasis('c' + c.id, rows)}
        data-channel={c.id}
        onDragOver={(e) => {
          if (drag.current) {
            e.preventDefault()
            e.dataTransfer.dropEffect = 'link'
          }
        }}
        onDrop={(e) => {
          if (drag.current) {
            e.preventDefault()
            attach(drag.current, c)
          }
        }}
        onClickCapture={(e) => {
          if (source && !linear) {
            e.stopPropagation()
            attach(source, c)
          }
        }}
      >
        <div className="route-heading">
          <button
            className="route-name"
            title={c.name}
            onClick={() => edit({ resource: 'channels', item: c })}
          >
            {c.name}
          </button>
          {c.maintenance && <span className="badge maintenance">{t('维护', 'Maintenance')}</span>}
          {power(c)}
        </div>
        <div className="route-meta">
          {families.join(' · ')}
          {c.lastProbeMs != null && (
            <span title={t('最近成功探测耗时', 'Last successful probe')}>
              {t('探测 ', 'Probe ')}
              {c.lastProbeMs} ms
            </span>
          )}
          {loads && (
            <span>
              {t('并发 ', 'Active ')}
              {load?.active ?? 0}
              {load?.capacity ? ' / ' + load.capacity : ''}
            </span>
          )}
        </div>
        {!linear && (
          <>
            {(!rows.length || collapse) && (
              <div className="upstream">
                <i data-port={'c' + c.id} />
                <button
                  onClick={() => (collapse ? expand(new Set(expanded).add(c.id)) : open({ channelId: c.id }))}
                >
                  {collapse ? rows.length + t(' 条绑定', ' bindings') : t('未绑定', 'Unbound')}
                  {collapse && <ChevronDown />}
                </button>
              </div>
            )}
            {!collapse &&
              rows.map((b) => {
                const custom =
                  b.effective.length !== c.protocols.split(',').length ||
                  b.effective.some((p) => !c.protocols.split(',').includes(p))
                return (
                  <div className={'upstream ' + status(b)} key={key(b)}>
                    <i data-port={key(b)} />
                    <button title={describe(b)} onClick={() => open(b)}>
                      <span>{b.upstream}</span>
                      {!b.effective.length ? (
                        <small className="route-alert">{t('无协议', 'No protocol')}</small>
                      ) : (
                        custom && <small>{t('自定义', 'Custom')}</small>
                      )}
                      <small>
                        {b.priority} × {b.weight}
                      </small>
                    </button>
                    {remove(b)}
                  </div>
                )
              })}
            {rows.length > 5 && !collapse && !term && (
              <button
                className="bare"
                onClick={() => {
                  const next = new Set(expanded)
                  next.delete(c.id)
                  expand(next)
                }}
              >
                <ChevronUp />
                {t('收起', 'Collapse')}
              </button>
            )}
          </>
        )}
        <div className="route-foot">
          <button className="bare" disabled={!s.models.length} onClick={() => open({ channelId: c.id })}>
            <Plus />
            {t('绑定模型', 'Bind model')}
          </button>
          <button className="bare" onClick={() => edit({ resource: 'channels', item: c, tab: 1 })}>
            <Activity />
            {t('协议探测', 'Probe')}
          </button>
          <button
            className="bare"
            aria-pressed={c.maintenance}
            disabled={busy}
            onClick={() => toggle('channel-maintenance', c)}
          >
            <Wrench />
            {c.maintenance ? t('结束维护', 'Resume') : t('维护', 'Maintenance')}
          </button>
        </div>
        {source && !linear && (
          <button className="route-target" onClick={() => attach(source, c)}>
            {t('连接到 ', 'Connect to ')}
            {c.name}
          </button>
        )}
      </div>
    )
  }
  return (
    <section className="route-manager">
      <div className="route-tools">
        <input
          type="search"
          placeholder={t('搜索模型、渠道、上游 ID', 'Search models, channels, upstream IDs')}
          value={query}
          onChange={(e) => search(e.target.value)}
        />
        <select value={filter} aria-label={t('筛选', 'Filter')} onChange={(e) => filterBy(e.target.value)}>
          <option value="all">{t('全部', 'All')}</option>
          <option value="free">{t('未绑定', 'Unbound')}</option>
          <option value="down">{t('不可用', 'Unavailable')}</option>
          <option value="maintenance">{t('维护中', 'Maintenance')}</option>
        </select>
        {!small && (
          <button
            onClick={() => {
              localStorage.routeView = list ? 'graph' : 'list'
              showList(!list)
              connect(undefined)
            }}
          >
            {list ? <GitFork /> : <List />}
            {list ? t('关系图', 'Graph') : t('列表', 'List')}
          </button>
        )}
        <button onClick={() => edit({ resource: 'models' })}>
          <Plus />
          {t('新建模型', 'New model')}
        </button>
        <button className="primary" onClick={() => edit({ resource: 'channels' })}>
          <Plus />
          {t('新建渠道', 'New channel')}
        </button>
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!linear && (
        <div className="route-key">
          {source ? (
            <button onClick={() => connect(undefined)}>
              {mm.get(source)?.name} · {t('请选择右侧渠道', 'Choose a channel')}
              <X />
            </button>
          ) : (
            <>
              <span>{t('主路由', 'Primary')}</span>
              <span className="backup">{t('备用', 'Backup')}</span>
              <span className="disabled">{t('停用', 'Disabled')}</span>
              <span className="maintenance">{t('维护', 'Maintenance')}</span>
              <span className="invalid">{t('无协议', 'No protocol')}</span>
              <small>
                {t(
                  '点击名称编辑，拖动圆点绑定，点击连线修改映射',
                  'Click a name to edit · Drag a port to bind · Click a line to edit',
                )}
              </small>
            </>
          )}
        </div>
      )}
      <div className={'route-board' + (linear ? ' linear' : '')}>
        <div className="route-column">
          <h3>
            {t('模型', 'Models')} <small>{models.length}</small>
          </h3>
          {models.map(modelNode)}
          {!models.length && <p>{t('暂无匹配模型', 'No matching models')}</p>}
        </div>
        <div className="route-column">
          <h3>
            {t('渠道', 'Channels')} <small>{channels.length}</small>
          </h3>
          {channels.map(channelNode)}
          {!channels.length && <p>{t('暂无匹配渠道', 'No matching channels')}</p>}
        </div>
        {!linear && (
          <Wires rows={links} highlight={selected} describe={describe} status={status} open={open} />
        )}
      </div>
    </section>
  )
}
