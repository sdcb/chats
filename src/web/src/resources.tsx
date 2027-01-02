import { Capabilities, ProtocolFields, collect, type Reviews } from './capabilities'
import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { Check, ChevronRight, Pencil, Plus, Unlink, X } from 'lucide-react'
import {
  money,
  request,
  type Rates,
  type Account,
  type Binding,
  type Channel,
  type Key,
  type Model,
  type State,
  type Translate,
} from './api'

function roleName(role: Account['role'], t: Translate) {
  if (role === 100) return t('超级管理员', 'Root')
  if (role === 10) return t('管理员', 'Admin')
  return t('普通用户', 'User')
}

type Item = Partial<Channel & Model & Binding & Account & Key>
export type Edit = { tab?: number; resource: string; item?: Item }
type Props = { s: State; t: Translate; save: (res: string, body: unknown, bind?: string) => Promise<void> }

export function Resources({ page, s, t, edit }: { page: string; edit: (x: Edit) => void } & Props) {
  const editBtn = (item: Item) => (
    <button onClick={() => edit({ resource: page, item })}>
      <Pencil />
      {t('编辑', 'Edit')}
    </button>
  )
  const badge = (on: boolean) => (
    <span className={on ? 'badge healthy' : 'badge off'}>{on ? t('启用', 'On') : t('停用', 'Off')}</span>
  )
  function table(labels: string[], rows: ReactNode[], hint: string) {
    return (
      <section className="panel">
        <div className="tablewrap">
          <table>
            <thead>
              <tr>
                {labels.map((l) => (
                  <th key={l}>{l}</th>
                ))}
              </tr>
            </thead>
            <tbody>{rows}</tbody>
          </table>
        </div>
        {!rows.length && <div className="empty">{hint}</div>}
      </section>
    )
  }
  const op = t('操作', 'Actions'),
    status = t('状态', 'Status'),
    user = t('用户', 'User')
  if (page === 'users')
    return (
      <>
        <p className="subtitle">
          {t(
            '预付费账户在余额耗尽后无法发起新请求。已开始的请求仍会结算，余额可能为负。',
            'Prepaid users need positive credit to start a request. In-flight charges can overdraw the balance.',
          )}
        </p>
        {table(
          [user, t('角色', 'Role'), t('余额', 'Balance'), t('模式', 'Mode'), status, op],
          s.users.map((u) => (
            <tr key={u.id}>
              <td>{u.name}</td>
              <td>
                <span className="badge">{roleName(u.role, t)}</span>
              </td>
              <td>{money(u.balance)}</td>
              <td>{u.unlimited ? t('不限额', 'Unlimited') : t('预付费', 'Prepaid')}</td>
              <td>{badge(u.enabled)}</td>
              <td>
                {(s.me.role === 100 || u.role === 1) && (
                  <div className="row">
                    {u.id !== 1 && u.id !== s.me.id && editBtn(u)}
                    <button onClick={() => edit({ resource: 'credit', item: u })}>
                      {t('调账', 'Adjust')}
                    </button>
                  </div>
                )}
              </td>
            </tr>
          )),
          '',
        )}
      </>
    )
  return null
}

type EditorProps = Props & { edit: Edit; close: () => void }

export function Editor(props: EditorProps) {
  const [removing, remove] = useState<Binding>()
  return (
    <>
      <ResourceDialog {...props} onUnbind={remove} />
      {removing && (
        <ResourceDialog
          {...props}
          edit={{ resource: 'unbind', item: removing }}
          close={() => remove(undefined)}
        />
      )}
    </>
  )
}

function ResourceDialog({
  edit: { resource: r, item: initial = {}, tab = 0 },
  s,
  t,
  save,
  close,
  onUnbind,
}: EditorProps & { onUnbind?: (binding: Binding) => void }) {
  const [channel, pickChannel] = useState(initial.channelId ?? s.channels[0]?.id)
  const selectBinding = r === 'bindings'
  const [model, pickModel] = useState(
    initial.modelId ??
      s.models.find((m) => m.name === initial.upstream)?.id ??
      s.models.find((m) => !s.bindings.some((b) => b.modelId === m.id && b.channelId === channel))?.id ??
      s.models[0]?.id,
  )
  const bound = s.bindings.find((b) => b.modelId === model && b.channelId === channel)
  const target = s.channels.find((c) => c.id === channel)
  const [discovered, remember] = useState<Record<number, string[]>>({})
  const known = [
    ...new Set([
      ...(target?.reviewedModels ?? []),
      ...s.bindings.filter((b) => b.channelId === channel).map((b) => b.upstream),
    ]),
  ]
  const match = s.models.find((m) => m.id === model)?.name
  const x: Item = selectBinding
    ? (bound ?? {
        modelId: model,
        channelId: channel,
        upstream:
          initial.channelId === channel && initial.upstream && !initial.modelId
            ? initial.upstream
            : (known.find((n) => n === match) ?? discovered[channel]?.find((n) => n === match)),
      })
    : initial
  async function discover() {
    if (!target) return
    const abort = (controller.current = new AbortController())
    run(true)
    fail('')
    try {
      const response = await request(
        'channels/discover',
        { channel: target.id, revision: target.revision, baseUrl: target.baseUrl },
        abort.signal,
      )
      const items: string[] = await response.json()
      remember((prev) => ({ ...prev, [target.id]: items }))
      const input = form.current?.elements.namedItem('upstream') as HTMLInputElement
      if (input && !input.value && match && items.includes(match)) {
        input.value = match
        mark()
      }
      if (!items.length) fail(t('没有发现模型', 'No models discovered'))
    } catch (e) {
      if (!abort.signal.aborted) fail((e as Error).message)
    } finally {
      run(false)
      controller.current = null
    }
  }
  const [listed, setListed] = useState(x.listed)
  const [restricted, restrict] = useState(!!x.grants?.length)
  const [error, fail] = useState(''),
    [busy, pending] = useState(false)
  const dialog = useRef<HTMLDialogElement>(null)
  const form = useRef<HTMLFormElement>(null),
    controller = useRef<AbortController | null>(null)
  const reviews = useRef<Reviews>(new Map()),
    dirty = useRef(false),
    outside = useRef(false)
  const nextModel = useRef<string | undefined>(undefined)
  const [section, select] = useState(tab),
    [running, run] = useState(false),
    [generation, reset] = useState(0)
  const [defaults, updateDefaults] = useState((x.protocols ?? '').split(',').filter(Boolean))
  const drawer = ['models', 'channels', 'bindings', 'keys', 'users'].includes(r)
  const widthKey = 'drawer.' + r
  const [width, resize] = useState(
    Number(localStorage.getItem(widthKey)) ||
      (r === 'channels' ? 720 : ['models', 'bindings'].includes(r) ? 560 : 420),
  )
  const [full, maximize] = useState(false)
  function setWidth(value: number) {
    const size = Math.max(360, Math.min(innerWidth, value))
    resize(size)
    localStorage.setItem(widthKey, String(size))
  }
  function dismiss() {
    if (busy) return
    if (drawer && dirty.current && !window.confirm(t('放弃未保存的修改？', 'Discard unsaved changes?')))
      return
    controller.current?.abort()
    close()
  }
  function isOutside(e: React.PointerEvent<HTMLDialogElement>) {
    const b = e.currentTarget.getBoundingClientRect()
    return (
      e.target === e.currentTarget &&
      (e.clientX < b.left || e.clientX > b.right || e.clientY < b.top || e.clientY > b.bottom)
    )
  }
  function mark() {
    dirty.current = true
  }
  function changed(e: FormEvent<HTMLFormElement>) {
    const input = e.target as HTMLInputElement
    if (!input.name) return
    if (input.name === 'grant') restrict(!!form.current?.querySelector('[name=grant]:checked'))
    if (selectBinding && ['channel', 'model'].includes(input.name)) {
      if (dirty.current && !window.confirm(t('放弃未保存的修改？', 'Discard unsaved changes?'))) {
        input.value = String(input.name === 'channel' ? channel : model)
        return
      }
      fail('')
      dirty.current = false
      if (input.name === 'channel') pickChannel(Number(input.value))
      else pickModel(Number(input.value))
      return
    }
    mark()
    if (r === 'channels' && ['url', 'secret', 'clear'].includes(input.name)) {
      controller.current?.abort()
      controller.current = null
      run(false)
      reviews.current.clear()
      reset((n) => n + 1)
    }
  }

  useEffect(() => {
    dialog.current?.showModal()
  }, [])
  const names: Record<string, string> = {
    models: t('模型', 'Model'),
    users: t('用户', 'User'),
    channels: t('渠道', 'Channel'),
    bindings: t('渠道绑定', 'Channel binding'),
    keys: t('API 密钥', 'API key'),
    revoke: t('撤销密钥', 'Revoke key'),
    credit: t('调整余额', 'Adjust balance'),
    unbind: t('解绑渠道', 'Remove binding'),
  }
  const confirm = ['unbind', 'revoke'].includes(r)
  const enabledField = (
    <label className="check">
      <input type="checkbox" name="enabled" defaultChecked={x.enabled ?? true} />
      {t('启用', 'Enabled')}
    </label>
  )
  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault()
    if (busy || running) return
    fail('')
    pending(true)
    const data = new FormData(e.currentTarget)
    const n = (key: string) => Number(data.get(key))
    const amount = (key: string) => Math.round(n(key) * 1e6)
    const rates: Rates = {}
    for (const [field, value] of data.entries())
      if (field.startsWith('price-') && value !== '')
        rates[field.slice(6) as keyof Rates] = Math.round(Number(value) * 1e6)
    try {
      await save(
        r,
        {
          capabilityList: r === 'channels' ? defaults : data.getAll('protocol'),
          revision: r === 'channels' ? (x.revision ?? 0) : undefined,
          reviews: r === 'channels' ? collect(reviews.current) : undefined,
          timeout: n('timeout') || 120,
          retry: data.has('retry'),
          healthPath: data.get('healthPath'),
          previousBudget: r === 'keys' ? x.budget : undefined,
          budget: data.get('budget') ? amount('budget') : null,
          allowedModels: data.has('allow') ? data.getAll('allow') : null,
          grants: data.getAll('grant').map(Number),
          display: data.get('display'),
          description: data.get('description'),
          listed: r === 'models' ? listed : undefined,
          context: n('context'),
          weight: n('weight') || 1,
          rates: Object.keys(rates).length ? rates : null,
          id: x.id || 0,
          name: data.get('name'),
          enabled: r === 'keys' || data.has('enabled'),
          unlimited: data.has('unlimited'),
          password: data.get('password') || null,
          email: data.get('email'),
          role: r === 'users' ? n('role') || 1 : undefined,
          expires: data.get('expires') ? Math.floor(Date.parse(String(data.get('expires'))) / 1000) : null,
          baseUrl: data.get('url'),
          secret: data.has('clear') ? '' : data.get('secret') || null,
          inputPrice: amount('in'),
          outputPrice: amount('out'),
          amount: amount('amount'),
          userId: r === 'credit' ? x.id : s.me.id,
          modelId: x.modelId || n('model'),
          channelId: x.channelId || n('channel'),
          priority: n('priority'),
          upstream: data.get('upstream'),
        },
        nextModel.current,
      )
    } catch (err) {
      fail((err as Error).message)
      nextModel.current = undefined
      pending(false)
    }
  }
  function selector(label: string, name: string, items: { id: number; name: string }[], id?: number) {
    return (
      <label>
        {label}
        <select
          name={name}
          defaultValue={id}
          required
          disabled={
            running || (name === 'model' ? !!initial.modelId : !!initial.channelId && !initial.modelId)
          }
        >
          {!items.length && <option value="">{t('请先创建', 'Create first')}</option>}
          {items.map((i) => (
            <option key={i.id} value={i.id}>
              {i.name}
            </option>
          ))}
        </select>
      </label>
    )
  }
  return (
    <dialog
      ref={dialog}
      className={drawer ? 'dialog drawer' : 'dialog'}
      style={drawer ? { width: full ? '100vw' : width } : undefined}
      onCancel={(e) => {
        e.preventDefault()
        dismiss()
      }}
      onPointerDown={(e) => {
        outside.current = drawer && isOutside(e)
      }}
      onPointerUp={(e) => {
        if (outside.current && isOutside(e)) dismiss()
        outside.current = false
      }}
    >
      {drawer && !full && (
        <div
          className="resize"
          role="separator"
          aria-orientation="vertical"
          aria-label={t('调整宽度', 'Resize')}
          aria-valuenow={width}
          tabIndex={0}
          onKeyDown={(e) => {
            if (['ArrowLeft', 'ArrowRight'].includes(e.key)) {
              e.preventDefault()
              setWidth(width + (e.key === 'ArrowLeft' ? 24 : -24))
            }
          }}
          onPointerDown={(e) => e.currentTarget.setPointerCapture(e.pointerId)}
          onPointerMove={(e) => {
            if (e.currentTarget.hasPointerCapture(e.pointerId)) setWidth(innerWidth - e.clientX)
          }}
        />
      )}
      <form
        ref={form}
        onChange={changed}
        onSubmit={submit}
        onInvalid={(e) => {
          if (r === 'channels') {
            const input = e.target as HTMLInputElement
            select(input.name === 'timeout' ? 2 : 0)
            setTimeout(() => input.focus(), 0)
          }
        }}
      >
        <div className="row between drawer-head">
          <h2>
            {names[r]}
            {x.name ? ' · ' + x.name : ''}
          </h2>
          <div className="row">
            {drawer && (
              <button
                type="button"
                className="bare maximize"
                title={full ? t('恢复', 'Restore') : t('最大化', 'Maximize')}
                onClick={() => maximize(!full)}
              >
                {full ? '❐' : '□'}
              </button>
            )}
            <button
              type="button"
              className="bare"
              disabled={busy}
              onClick={dismiss}
              aria-label={t('关闭', 'Close')}
            >
              <X />
            </button>
          </div>
        </div>
        {r === 'channels' && (
          <div className="tabs">
            {[t('基本配置', 'Basics'), t('协议能力', 'Protocol capabilities'), t('高级设置', 'Advanced')].map(
              (title, i) => (
                <button key={title} type="button" aria-pressed={section === i} onClick={() => select(i)}>
                  {title}
                </button>
              ),
            )}
          </div>
        )}
        <div className="editor-body" key={selectBinding ? channel + '-' + model : undefined}>
          <div hidden={section !== 0}>
            {['channels', 'models', 'users', 'keys'].includes(r) && (
              <label>
                {t('名称', 'Name')}
                <input name="name" maxLength={128} defaultValue={x.name} required autoFocus />
              </label>
            )}
            {r === 'channels' && (
              <>
                <label>
                  Base URL
                  <input
                    type="url"
                    name="url"
                    placeholder="https://api.example.com/v1"
                    defaultValue={x.baseUrl}
                    required
                  />
                </label>
                <label>
                  {t('上游密钥', 'Upstream API key')}
                  <input
                    name="secret"
                    type="password"
                    autoComplete="new-password"
                    placeholder={
                      x.hasSecret ? t('留空则保持不变', 'Leave blank to keep') : t('可选', 'Optional')
                    }
                  />
                </label>
                {x.hasSecret && (
                  <label className="check">
                    <input type="checkbox" name="clear" />
                    {t('清除已有密钥', 'Remove existing secret')}
                  </label>
                )}
                <p>
                  {t(
                    '密钥保存在本机数据库。地址应包含版本路径，例如 /v1。',
                    'Stored in the local database. Include the version path, e.g. /v1.',
                  )}
                </p>
                {enabledField}
              </>
            )}
            {r === 'models' && (
              <>
                <div className="pair">
                  <label>
                    {t('输入价格', 'Input price')}
                    <input
                      type="number"
                      step="0.000001"
                      min="0"
                      max="1000"
                      name="in"
                      defaultValue={(x.inputPrice || 0) / 1e6}
                    />
                  </label>
                  <label>
                    {t('输出价格', 'Output price')}
                    <input
                      type="number"
                      step="0.000001"
                      min="0"
                      max="1000"
                      name="out"
                      defaultValue={(x.outputPrice || 0) / 1e6}
                    />
                  </label>
                </div>
                <p>
                  {t(
                    '每百万 Token 的价格，单位为 ' + s.currency + '。',
                    '' + s.currency + ' per million tokens.',
                  )}
                </p>
              </>
            )}
            {r === 'bindings' && (
              <>
                {selector(t('模型', 'Model'), 'model', s.models, x.modelId)}
                {selector(t('渠道', 'Channel'), 'channel', s.channels, x.channelId)}
                <label>
                  {t('上游模型 ID', 'Upstream model ID')}
                  <input
                    name="upstream"
                    list="binding-options"
                    maxLength={256}
                    defaultValue={x.upstream}
                    required
                  />
                  <datalist id="binding-options">
                    {[...new Set([...known, ...(discovered[channel] ?? [])])].map((n) => (
                      <option key={n} value={n} />
                    ))}
                  </datalist>
                </label>
                <button type="button" disabled={!target || running} onClick={discover}>
                  {running ? t('发现中…', 'Discovering…') : t('发现模型', 'Discover models')}
                  {discovered[channel] && ' · ' + discovered[channel].length}
                </button>
                <label>
                  {t('优先级', 'Priority')}
                  <input name="priority" type="number" defaultValue={x.priority ?? 100} required />
                </label>
                <p>
                  {t(
                    '同一模型和渠道再次保存将更新已有绑定。',
                    'Saving an existing pair updates its binding.',
                  )}
                </p>
              </>
            )}
            {r === 'users' && (
              <>
                <label>
                  Email
                  <input type="email" name="email" defaultValue={x.email || ''} />
                </label>
                <label>
                  {t('设置或重置密码（留空不修改）', 'Set or reset password (blank keeps existing)')}
                  <input type="password" autoComplete="new-password" name="password" minLength={12} />
                </label>
                <label>
                  {t('角色', 'Role')}
                  <select name="role" defaultValue={x.role ?? 1} disabled={s.me.role !== 100}>
                    <option value={1}>{roleName(1, t)}</option>
                    {s.me.role === 100 && <option value={10}>{roleName(10, t)}</option>}
                    {s.me.role === 100 && <option value={100}>{roleName(100, t)}</option>}
                  </select>
                </label>
              </>
            )}
            {r === 'keys' && (
              <>
                <label>
                  {t('有效期至（可选）', 'Expires (optional)')}
                  <input
                    type="datetime-local"
                    name="expires"
                    defaultValue={
                      x.expires
                        ? new Date(x.expires * 1000 - new Date(x.expires * 1000).getTimezoneOffset() * 60000)
                            .toISOString()
                            .slice(0, 19)
                        : ''
                    }
                    step="1"
                  />
                </label>
                <label>
                  {t('密钥额度（留空不限）', 'Key budget (blank for unlimited)')}
                  <input
                    name="budget"
                    defaultValue={x.budget == null ? '' : x.budget / 1e6}
                    type="number"
                    min="0"
                    step="0.000001"
                  />
                </label>
                <fieldset>
                  <legend>
                    {t(
                      '允许的模型（不选则继承用户权限）',
                      'Allowed models (none selected inherits user access)',
                    )}
                  </legend>
                  {[
                    ...new Set<string>([...s.available.map((m) => m.id), ...JSON.parse(x.models || '[]')]),
                  ].map((model) => (
                    <label className="check" key={model}>
                      <input
                        type="checkbox"
                        name="allow"
                        value={model}
                        defaultChecked={JSON.parse(x.models || '[]').includes(model)}
                      />
                      {model}
                    </label>
                  ))}
                </fieldset>
              </>
            )}
            {selectBinding && (
              <details>
                <summary>
                  {t('高级设置 · 协议限制', 'Advanced · Protocol restrictions')}
                  {x.protocols && ' · ' + t('已限制', 'Restricted')}
                </summary>
                <ProtocolFields value={x.protocols ?? ''} t={t} />
              </details>
            )}
          </div>
          {r === 'channels' && (
            <div hidden={section !== 1}>
              <Capabilities
                key={generation}
                c={x}
                known={[
                  ...new Set([
                    ...s.bindings.filter((b) => b.channelId === x.id).map((b) => b.upstream),
                    ...(x.reviewedModels ?? []),
                  ]),
                ]}
                t={t}
                form={form}
                active={section === 1}
                reviews={reviews.current}
                running={run}
                controller={controller}
                dirty={mark}
                reset={generation > 0}
                defaults={defaults}
                changeDefaults={updateDefaults}
                startOnModel={tab === 1}
                bind={(model) => {
                  if (form.current?.reportValidity()) {
                    nextModel.current = model
                    form.current.requestSubmit()
                  }
                }}
              />
            </div>
          )}
          {r === 'channels' && (
            <div hidden={section !== 2}>
              <label>
                {t('首字及空闲超时（秒）', 'First byte and idle timeout (s)')}
                <input type="number" min={1} max={1800} name="timeout" defaultValue={x.timeout ?? 120} />
              </label>
              <label>
                {t('定时健康检查路径（留空关闭）', 'Periodic health path (blank to disable)')}
                <input name="healthPath" placeholder="/health" defaultValue={x.healthPath ?? ''} />
              </label>
              <label className="check">
                <input type="checkbox" name="retry" defaultChecked={x.retry} />
                {t('允许对 429 / 503 或连接失败切换渠道', 'Allow failover on 429, 503 or connect failure')}
              </label>
            </div>
          )}
          {r === 'bindings' && (
            <label>
              {t('同优先级权重', 'Weight within priority')}
              <input name="weight" type="number" min="1" max="10000" defaultValue={x.weight ?? 1} />
            </label>
          )}
          {r === 'models' && (
            <>
              <label>
                {t('显示名', 'Display name')}
                <input name="display" defaultValue={x.display ?? ''} />
              </label>
              <label>
                {t('模型描述（可选，支持 Markdown）', 'Model description (optional, Markdown)')}
                <textarea name="description" rows={3} maxLength={2000} defaultValue={x.description ?? ''} />
              </label>
              <label className="check">
                <input
                  type="checkbox"
                  name="listed"
                  checked={listed ?? !restricted}
                  onChange={(e) => setListed(e.target.checked)}
                />
                {t('在模型广场公开展示', 'Show in public model catalog')}
              </label>
              <p>
                {t(
                  '访客可查看描述、价格和协议能力。调用权限仍由用户白名单控制。',
                  'Visitors can see the description, prices and capabilities. Allowed users still control access.',
                )}
              </p>
              <label>
                {t('上下文长度（0 未知）', 'Context tokens (0 unknown)')}
                <input type="number" name="context" min={0} defaultValue={x.context ?? 0} />
              </label>
              <details>
                <summary>{t('用户白名单（空为全员）', 'Allowed users (empty allows all)')}</summary>
                {s.users.map((u) => (
                  <label className="check" key={u.id}>
                    <input
                      name="grant"
                      type="checkbox"
                      value={u.id}
                      defaultChecked={x.grants?.includes(u.id)}
                    />
                    {u.name}
                  </label>
                ))}
              </details>
            </>
          )}
          {['models', 'bindings'].includes(r) && (
            <details>
              <summary>{t('定价、成本与预扣', 'Pricing, expenses and holds')}</summary>
              <p>
                {t(
                  '每百万 Token 的价格。绑定填写任意价格后替换模型扩展价格。',
                  'Price per million tokens. Setting any binding rate replaces extended model rates.',
                )}
              </p>
              <div className="pair">
                {(
                  Object.entries({
                    ...(r === 'bindings' ? { input: t('输入', 'Input'), output: t('输出', 'Output') } : {}),
                    read: t('缓存读', 'Cache read'),
                    write: t('缓存写', 'Cache write'),
                    fee: t('每次费用', 'Fee per call'),
                    hold: t('预扣', 'Hold'),
                    expenseInput: t('输入成本', 'Input cost'),
                    expenseOutput: t('输出成本', 'Output cost'),
                    expenseRead: t('缓存读成本', 'Read cost'),
                    expenseWrite: t('缓存写成本', 'Write cost'),
                    expenseFee: t('单次成本', 'Cost per call'),
                  }) as [keyof Rates, string][]
                ).map(([field, label]) => {
                  const value = x.rates?.[field]
                  return (
                    <label key={field}>
                      {label}
                      <input
                        type="number"
                        min="0"
                        max="1000"
                        step="0.000001"
                        name={'price-' + field}
                        defaultValue={value == null ? '' : value / 1e6}
                      />
                    </label>
                  )
                })}
              </div>
            </details>
          )}
          {r === 'credit' && (
            <label>
              {x.name} · {t('调账金额（负数为扣款）', 'Amount, negative to deduct')}
              <input type="number" step="0.000001" required name="amount" />
            </label>
          )}
          {r === 'users' && (
            <label className="check">
              <input type="checkbox" name="unlimited" defaultChecked={x.unlimited} />
              {t('允许透支', 'Unlimited spending')}
            </label>
          )}
          {['models', 'users'].includes(r) && enabledField}
          {confirm && (
            <p>
              {r === 'revoke'
                ? t('撤销后客户端将无法再使用此密钥。', 'Clients will lose access with this key.')
                : t('确认移除此渠道绑定？', 'Remove this channel binding?')}{' '}
              {r === 'unbind'
                ? [s.models.find((m) => m.id === x.modelId)?.name, target?.name, x.upstream].join(' → ')
                : x.name}
            </p>
          )}
        </div>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        <div className="actions">
          {selectBinding && bound && onUnbind && (
            <button
              type="button"
              className="unbind-action"
              disabled={busy || running}
              onClick={() => onUnbind(bound)}
            >
              <Unlink />
              {t('解除绑定', 'Remove binding')}
            </button>
          )}
          <button type="button" disabled={busy} onClick={dismiss}>
            {t('取消', 'Cancel')}
          </button>
          <button disabled={busy || running} className={confirm ? 'danger' : 'primary'}>
            {confirm ? <ChevronRight /> : <Check />}
            {confirm ? t('确认', 'Confirm') : t('保存', 'Save')}
          </button>
        </div>
      </form>
    </dialog>
  )
}
