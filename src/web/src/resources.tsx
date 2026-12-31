import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { Check, ChevronRight, Link2, Pencil, Plus, Unlink, X } from 'lucide-react'
import {
  money,
  time,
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
              <td>{c.baseUrl}</td>
              <td>{c.hasSecret ? '••••••••' : '—'}</td>
              <td>{badge(c.enabled)}</td>
              <td>{editBtn(c)}</td>
            </tr>
          )),
          t('新建渠道以连接上游服务。', 'Add your first upstream channel.'),
        )}
      </>
    )
  if (page === 'models')
    return (
      <>
        <p className="subtitle">
          {t(
            '客户端使用模型名。网关选择优先级最高的可用渠道，同优先级优先选择先创建的渠道。',
            'Clients use the public name. The highest enabled priority wins, then the oldest channel.',
          )}
        </p>
        {s.models.map((m) => (
          <section className="panel model" key={m.id}>
            <div className="row between padded">
              <div>
                <div className="row">
                  <h3>{m.name}</h3>
                  {badge(m.enabled)}
                </div>
                <p>
                  {t('每百万 Token 输入 / 输出', 'Input / output per 1M tokens')} · {money(m.inputPrice)} /{' '}
                  {money(m.outputPrice)}
                </p>
              </div>
              <div className="row">
                {editBtn(m)}
                <button onClick={() => edit({ resource: 'bindings', item: { modelId: m.id } })}>
                  <Link2 />
                  {t('绑定渠道', 'Bind channel')}
                </button>
              </div>
            </div>
            {table(
              [t('渠道', 'Channel'), t('上游模型', 'Upstream model'), t('优先级', 'Priority'), status, op],
              s.bindings
                .filter((b) => b.modelId === m.id)
                .map((b) => {
                  const c = s.channels.find((c) => c.id === b.channelId)!
                  return (
                    <tr key={b.channelId}>
                      <td>{c.name}</td>
                      <td>{b.upstream}</td>
                      <td>{b.priority}</td>
                      <td>{badge(c.enabled)}</td>
                      <td>
                        <div className="row">
                          <button
                            title={t('编辑', 'Edit')}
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
                        </div>
                      </td>
                    </tr>
                  )
                }),
              t('尚未绑定渠道，客户端暂时看不到此模型。', 'Bind a channel to make this model available.'),
            )}
          </section>
        ))}
        {!s.models.length && (
          <div className="panel empty">
            <button onClick={() => edit({ resource: 'models' })}>
              <Plus />
              {t('创建第一个模型', 'Create your first model')}
            </button>
          </div>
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
                <code>{k.prefix}…</code>{k.expires && <small>{time(k.expires)}</small>}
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
    try {
      await save(r, {
        id: x.id || 0,
        name: data.get('name'),
        enabled: r === 'keys' || data.has('enabled'),
        unlimited: data.has('unlimited'),
        password:data.get('password')||null,email:data.get('email'),admin:data.has('admin'),
        expires:data.get('expires') ? Math.floor(Date.parse(String(data.get('expires')))/1000) : null,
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
    <dialog ref={dialog} className="dialog" onCancel={close}>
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
                '美元 / 百万 Token。上游未返回 usage 时不扣款。',
                'USD per million tokens. Unreported usage is not billed.',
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
        {r==='users' && <>
          <label>Email<input type="email" name="email" defaultValue={x.email||''}/></label>
          <label>{t('设置或重置密码（留空不修改）','Set or reset password (blank keeps existing)')}<input type="password" autoComplete="new-password" name="password" minLength={12}/></label>
          <label className="check"><input type="checkbox" name="admin" defaultChecked={x.admin}/>{t('管理员','Administrator')}</label>
        </>}
        {r==='keys' && <label>{t('有效期至（可选）','Expires (optional)')}<input type="datetime-local" name="expires"/></label>}
        {r === 'keys' &&
          selector(
            t('用户', 'User'),
            'user',
            s.users.filter((u) => u.enabled),
          )}
        {r === 'credit' && (
          <label>
            {x.name} · {t('调账金额（美元，负数为扣款）', 'Amount in USD, negative to deduct')}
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
