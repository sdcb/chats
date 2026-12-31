import { Capabilities, ProtocolFields } from './capabilities'
import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { Check, ChevronRight, Link2, Pencil, Plus, Unlink, X } from 'lucide-react'
import {
  money,
  time,
  type Rates,
  type Account,
  type Binding,
  type Channel,
  type Key,
  type Model,
  type State,
  type Translate,
} from './api'

type Item = Partial<Channel & Model & Binding & Account & Key>
export type Edit = { resource: string; item?: Item }
type Props = { s: State; t: Translate; save: (res: string, body: unknown) => Promise<void> }

export function Resources({ page, s, t, edit }: { page: string; edit: (x: Edit) => void } & Props) {
  const [focus, inspect] = useState<Channel>()
  const editBtn = (item: Item) => (
    <button onClick={() => edit({ resource: page, item })}>
      <Pencil />
      {t('编辑', 'Edit')}
    </button>
  )
  const badge = (on: boolean) => (
    <span className={on ? 'badge' : 'badge off'}>{on ? t('启用', 'On') : t('停用', 'Off')}</span>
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
    name = t('名称', 'Name'),
    user = t('用户', 'User')
  if (page === 'channels')
    return (
      <>
        <p className="subtitle">
          {t(
            '配置可信的 OpenAI 兼容地址。密钥只在服务端使用。',
            'Configure trusted OpenAI-compatible endpoints. Secrets stay on the server.',
          )}
        </p>
        {table(
          [name, 'Base URL', t('上游密钥', 'Credential'), status, op],
          s.channels.map((c) => (
            <tr key={c.id}>
              <td>
                <strong>{c.name}</strong>
              </td>
              <td>
                {c.baseUrl}
                <p>
                  {c.protocols
                    .split(',')
                    .filter((v) => !v.includes('-'))
                    .join(' · ')}{' '}
                  {c.maintenance && <span className="badge">{t('维护', 'Maintenance')}</span>}
                </p>
              </td>
              <td>{c.hasSecret ? '••••••••' : '—'}</td>
              <td>{badge(c.enabled)}</td>
              <td>
                <div className="row">
                  {editBtn(c)}
                  <button onClick={() => inspect(c)}>{t('协议能力', 'Capabilities')}</button>
                </div>
              </td>
            </tr>
          )),
          t('新建渠道以连接上游服务。', 'Add your first upstream channel.'),
        )}
        {focus && (
          <Capabilities
            c={focus}
            bind={(upstream) => {
              inspect(undefined)
              edit({ resource: 'bindings', item: { channelId: focus.id, upstream } })
            }}
            s={s}
            t={t}
            close={() => inspect(undefined)}
          />
        )}
      </>
    )
  if (page === 'models')
    return (
      <>
        <p className="subtitle">
          {t(
            '客户端使用模型名。网关选择优先级最高的可用渠道，同优先级按权重选择。',
            'Clients use the public name. The highest enabled priority wins, then weighted selection.',
          )}
        </p>
        {table(
          [
            t('模型', 'Model'),
            t('输入 / 输出 · 每百万', 'In / out · per million'),
            status,
            t('渠道', 'Channel'),
            t('上游模型', 'Upstream model'),
            t('优先级 × 权重', 'Priority × weight'),
            op,
          ],
          s.models.flatMap((m) => {
            const bindings = s.bindings.filter((b) => b.modelId === m.id)
            return (bindings.length ? bindings : [undefined]).map((b, i) => {
              const c = s.channels.find((a) => a.id === b?.channelId)
              return (
                <tr key={m.id + '-' + (c?.id ?? 0)}>
                  <td>
                    <strong>{m.name}</strong>
                  </td>
                  <td>
                    {money(m.inputPrice)} / {money(m.outputPrice)}
                  </td>
                  <td>{badge(m.enabled)}</td>
                  <td>
                    {c?.name ?? '—'} {c && (!c.enabled || c.maintenance) && badge(false)}
                  </td>
                  <td>{b?.upstream ?? '—'}</td>
                  <td>{b ? b.priority + ' × ' + b.weight : '—'}</td>
                  <td>
                    <div className="row">
                      {!i && (
                        <>
                          {editBtn(m)}
                          <button onClick={() => edit({ resource: 'bindings', item: { modelId: m.id } })}>
                            <Link2 />
                            {t('绑定', 'Bind')}
                          </button>
                        </>
                      )}
                      {b && (
                        <>
                          <button
                            title={t('编辑绑定', 'Edit binding')}
                            onClick={() => edit({ resource: 'bindings', item: b })}
                          >
                            <Pencil />
                          </button>
                          <button
                            title={t('解绑', 'Unbind')}
                            onClick={() => edit({ resource: 'unbind', item: b })}
                          >
                            <Unlink />
                          </button>
                        </>
                      )}
                    </div>
                  </td>
                </tr>
              )
            })
          }),
          t('请创建模型', 'Add your first model'),
        )}
      </>
    )
  if (page === 'keys')
    return (
      <>
        <p className="subtitle">
          {t('客户端 Base URL', 'Client base URL')} &nbsp;<code>{location.origin}/v1</code>
        </p>
        {table(
          [name, user, t('密钥前缀', 'Prefix'), status, op],
          s.keys.map((k) => (
            <tr key={k.id}>
              <td>{k.name}</td>
              <td>{s.users.find((u) => u.id === k.userId)?.name}</td>
              <td>
                <code>{k.prefix}…</code>
                {k.budget != null && (
                  <small>
                    {t('剩余额度', 'Remaining')} {money(k.budget)}
                  </small>
                )}
                {k.models && <small>{k.models}</small>}
                {k.expires && <small>{time(k.expires)}</small>}
              </td>
              <td>{badge(k.enabled)}</td>
              <td>
                {k.enabled && (
                  <button onClick={() => edit({ resource: 'revoke', item: k })}>{t('撤销', 'Revoke')}</button>
                )}
              </td>
            </tr>
          )),
          t('为客户端创建独立的密钥。', 'Create a dedicated key for your client.'),
        )}
      </>
    )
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
          [user, t('余额', 'Balance'), t('模式', 'Mode'), status, op],
          s.users.map((u) => (
            <tr key={u.id}>
              <td>{u.name}</td>
              <td>{money(u.balance)}</td>
              <td>{u.unlimited ? t('不限额', 'Unlimited') : t('预付费', 'Prepaid')}</td>
              <td>{badge(u.enabled)}</td>
              <td>
                <div className="row">
                  {u.id !== 1 && editBtn(u)}
                  <button onClick={() => edit({ resource: 'credit', item: u })}>{t('调账', 'Adjust')}</button>
                </div>
              </td>
            </tr>
          )),
          '',
        )}
      </>
    )
  return (
    <>
      <p className="subtitle">
        {t(
          '最近 50 笔变动。按上游返回的用量计费，缺少用量的请求不扣款。',
          'Last 50 entries. Requests without reported usage are not charged.',
        )}
      </p>
      {table(
        [t('时间', 'Time'), user, t('事由', 'Reason'), t('变动', 'Amount'), t('结余', 'Balance')],
        s.ledger.map((l, i) => (
          <tr key={i}>
            <td>{time(l.created)}</td>
            <td>{l.user}</td>
            <td>{l.usageId ? t('请求', 'Request') + ' #' + l.usageId : t('手工调账', 'Adjustment')}</td>
            <td>{money(l.delta)}</td>
            <td>{money(l.balance)}</td>
          </tr>
        )),
        t('暂无变动。', 'No entries yet.'),
      )}
    </>
  )
}

export function Editor({
  edit: { resource: r, item: x = {} },
  s,
  t,
  save,
  close,
}: Props & { edit: Edit; close: () => void }) {
  const [error, fail] = useState(''),
    [busy, pending] = useState(false)
  const dialog = useRef<HTMLDialogElement>(null)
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
  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault()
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
      await save(r, {
        capabilityList: data.getAll('protocol'),
        timeout: n('timeout') || 120,
        retry: data.has('retry'),
        maintenance: data.has('maintenance'),
        healthPath: data.get('healthPath'),
        budget: data.get('budget') ? amount('budget') : null,
        allowedModels: data.has('allow') ? data.getAll('allow') : null,
        grants: data.getAll('grant').map(Number),
        display: data.get('display'),
        context: n('context'),
        weight: n('weight') || 1,
        rates: Object.keys(rates).length ? rates : null,
        id: x.id || 0,
        name: data.get('name'),
        enabled: r === 'keys' || data.has('enabled'),
        unlimited: data.has('unlimited'),
        password: data.get('password') || null,
        email: data.get('email'),
        admin: data.has('admin'),
        expires: data.get('expires') ? Math.floor(Date.parse(String(data.get('expires'))) / 1000) : null,
        baseUrl: data.get('url'),
        secret: data.has('clear') ? '' : data.get('secret') || null,
        inputPrice: amount('in'),
        outputPrice: amount('out'),
        amount: amount('amount'),
        userId: r === 'credit' ? x.id : n('user'),
        modelId: x.modelId || n('model'),
        channelId: x.channelId || n('channel'),
        priority: n('priority'),
        upstream: data.get('upstream'),
      })
    } catch (err) {
      fail((err as Error).message)
      pending(false)
    }
  }
  function selector(label: string, name: string, items: { id: number; name: string }[], id?: number) {
    return (
      <label>
        {label}
        <select name={name} defaultValue={id} required disabled={!!id}>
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
      className={['models', 'channels', 'bindings', 'keys', 'users'].includes(r) ? 'dialog drawer' : 'dialog'}
      onCancel={close}
    >
      <form onSubmit={submit}>
        <div className="row between">
          <h2>{names[r]}</h2>
          <button type="button" className="bare" onClick={close} aria-label={t('关闭', 'Close')}>
            <X />
          </button>
        </div>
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
                placeholder={x.hasSecret ? t('留空则保持不变', 'Leave blank to keep') : t('可选', 'Optional')}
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
              <input name="upstream" defaultValue={x.upstream} required />
            </label>
            <label>
              {t('优先级', 'Priority')}
              <input name="priority" type="number" defaultValue={x.priority ?? 100} required />
            </label>
            <p>
              {t('同一模型和渠道再次保存将更新已有绑定。', 'Saving an existing pair updates its binding.')}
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
            <label className="check">
              <input type="checkbox" name="admin" defaultChecked={x.admin} />
              {t('管理员', 'Administrator')}
            </label>
          </>
        )}
        {r === 'keys' && (
          <>
            <label>
              {t('有效期至（可选）', 'Expires (optional)')}
              <input type="datetime-local" name="expires" />
            </label>
            <label>
              {t('密钥额度（留空不限）', 'Key budget (blank for unlimited)')}
              <input name="budget" type="number" min="0" step="0.000001" />
            </label>
            <fieldset>
              <legend>
                {t('允许的模型（不选则继承用户权限）', 'Allowed models (none selected inherits user access)')}
              </legend>
              {s.models.map((m) => (
                <label className="check" key={m.id}>
                  <input type="checkbox" name="allow" value={m.name} />
                  {m.name}
                </label>
              ))}
            </fieldset>
          </>
        )}
        {r === 'keys' &&
          selector(
            t('用户', 'User'),
            'user',
            s.users.filter((u) => u.enabled),
          )}
        {['channels', 'bindings'].includes(r) && (
          <ProtocolFields
            value={x.protocols ?? (r === 'channels' ? 'chat,chat-stream' : '')}
            inherit={r === 'bindings'}
            t={t}
          />
        )}
        {r === 'channels' && (
          <>
            <label>
              {t('首字及空闲超时（秒）', 'First byte and idle timeout (s)')}
              <input type="number" min={1} max={1800} name="timeout" defaultValue={x.timeout ?? 120} />
            </label>
            <label className="check">
              <input type="checkbox" name="maintenance" defaultChecked={x.maintenance} />
              {t('维护模式（暂停路由）', 'Maintenance (pause routing)')}
            </label>
            <label>
              {t('定时健康检查路径（留空关闭）', 'Periodic health path (blank to disable)')}
              <input name="healthPath" placeholder="/health" defaultValue={x.healthPath ?? ''} />
            </label>
            <label className="check">
              <input type="checkbox" name="retry" defaultChecked={x.retry} />
              {t('允许对 429 / 503 或连接失败切换渠道', 'Allow failover on 429, 503 or connect failure')}
            </label>
          </>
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
        {['models', 'users', 'channels'].includes(r) && (
          <label className="check">
            <input type="checkbox" name="enabled" defaultChecked={x.enabled ?? true} />
            {t('启用', 'Enabled')}
          </label>
        )}
        {confirm && (
          <p>
            {r === 'revoke'
              ? t('撤销后客户端将无法再使用此密钥。', 'Clients will lose access with this key.')
              : t('确认移除此渠道绑定？', 'Remove this channel binding?')}{' '}
            {x.name || x.upstream}
          </p>
        )}
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        <div className="actions">
          <button type="button" onClick={close}>
            {t('取消', 'Cancel')}
          </button>
          <button disabled={busy} className={confirm ? 'danger' : 'primary'}>
            {confirm ? <ChevronRight /> : <Check />}
            {confirm ? t('确认', 'Confirm') : t('保存', 'Save')}
          </button>
        </div>
      </form>
    </dialog>
  )
}
