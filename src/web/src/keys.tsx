import { useState } from 'react'
import { Check, Copy, ChartNoAxesCombined, Pencil, Trash2 } from 'lucide-react'
import { money, time, manage, type Key, type State, type Translate } from './api'

export function CopyValue({ value, t }: { value: string; t: Translate }) {
  const [ok, set] = useState(false)
  return (
    <button
      className="bare"
      title={t('复制', 'Copy')}
      onClick={async () => {
        try {
          await navigator.clipboard.writeText(value)
          set(true)
          setTimeout(() => set(false), 1600)
        } catch {
          window.prompt(t('请手动复制', 'Copy manually'), value)
        }
      }}
    >
      {ok ? <Check /> : <Copy />}
    </button>
  )
}

export function Keys({
  s,
  t,
  edit,
  logs,
  refresh,
}: {
  s: State
  t: Translate
  edit: (k: Key) => void
  logs: (id: number) => void
  refresh: () => void
}) {
  const [term, search] = useState(''),
    [mode, filter] = useState(''),
    [page, jump] = useState(0),
    [error, fail] = useState(''),
    [copied, mark] = useState(0),
    [busy, work] = useState(false)
  const status = (k: Key) =>
    k.restricted
      ? 'restricted'
      : !k.enabled
        ? 'off'
        : k.expires != null && k.expires <= Date.now() / 1000
          ? 'expired'
          : k.budget != null && k.budget <= 0
            ? 'empty'
            : 'on'
  const labels = {
    on: t('正常', 'Active'),
    off: t('禁用', 'Disabled'),
    expired: t('过期', 'Expired'),
    empty: t('额度耗尽', 'Exhausted'),
    restricted: t('受限', 'Restricted'),
  }
  const rows = s.keys.filter(
    (k) =>
      (!mode || status(k) === mode) &&
      [k.name, k.prefix, k.suffix || ''].some((x) => x.toLowerCase().includes(term.toLowerCase().trim())),
  )
  const index = Math.min(page, Math.max(0, Math.ceil(rows.length / 20) - 1))
  async function act(k: Key, op: string) {
    if (
      op === 'delete-key' &&
      !confirm(
        t('删除后无法恢复，历史用量仍会保留。确认删除 ', 'Delete permanently and retain usage history for ') +
          k.name +
          '?',
      )
    )
      return
    work(true)
    fail('')
    try {
      const result = await manage(op, { id: k.id, enabled: !k.enabled })
      if (result.key) {
        try {
          await navigator.clipboard.writeText(result.key)
          mark(k.id)
          setTimeout(() => mark(0), 1500)
        } catch {
          window.prompt(t('请手动复制', 'Copy manually'), result.key)
        }
      } else refresh()
    } catch (e) {
      fail((e as Error).message)
    } finally {
      work(false)
    }
  }
  const base = location.origin + '/v1'
  return (
    <div className="personal">
      <div className="row between">
        <div className="row">
          <small>Base URL</small>
          <code>{base}</code>
          <CopyValue value={base} t={t} />
        </div>
        <div className="row key-filters">
          <input
            type="search"
            aria-label={t('搜索密钥', 'Find keys')}
            placeholder={t('名称、前缀或尾号', 'Name, prefix or suffix')}
            value={term}
            onChange={(e) => {
              jump(0)
              search(e.target.value)
            }}
          />
          <select
            aria-label={t('密钥状态', 'Key status')}
            value={mode}
            onChange={(e) => {
              jump(0)
              filter(e.target.value)
            }}
          >
            <option value="">{t('所有状态', 'All statuses')}</option>
            {Object.entries(labels).map(([v, n]) => (
              <option key={v} value={v}>
                {n}
              </option>
            ))}
          </select>
        </div>
      </div>
      {error && (
        <p role="alert" className="error">
          {error}
        </p>
      )}
      <section className="panel">
        <div className="tablewrap">
          <table>
            <thead>
              <tr>
                {[
                  t('名称', 'Name'),
                  t('密钥', 'Key'),
                  t('状态', 'Status'),
                  t('已消费', 'Spent'),
                  t('剩余额度', 'Remaining'),
                  t('最后使用', 'Last used'),
                  t('操作', 'Actions'),
                ].map((x) => (
                  <th key={x}>{x}</th>
                ))}
              </tr>
            </thead>
            <tbody>
              {rows.slice(index * 20, index * 20 + 20).map((k) => (
                <tr key={k.id}>
                  <td>
                    <strong>{k.name}</strong>
                    <small>
                      {k.models ? JSON.parse(k.models).join(', ') : t('全部可用模型', 'All available models')}
                    </small>
                  </td>
                  <td>
                    <div className="row">
                      <code>
                        {k.prefix}…{k.suffix}
                      </code>
                      <button
                        className="bare"
                        disabled={busy || !k.copyable}
                        title={
                          k.copyable
                            ? t('复制完整密钥', 'Copy full key')
                            : t('旧密钥仅保留摘要', 'Legacy key unavailable')
                        }
                        onClick={() => act(k, 'copy-key')}
                      >
                        {copied === k.id ? <Check /> : <Copy />}
                      </button>
                    </div>
                    <small>{k.created ? t('创建于 ', 'Created ') + time(k.created) : ''}</small>
                  </td>
                  <td>
                    <span className={'badge ' + (status(k) === 'on' ? 'healthy' : 'off')}>
                      {labels[status(k)]}
                    </span>
                    <small>{k.expires ? t('到期 ', 'Expires ') + time(k.expires) : ''}</small>
                  </td>
                  <td className="amount">{money(k.spent)}</td>
                  <td>{k.budget == null ? '∞' : money(k.budget)}</td>
                  <td>{k.lastUsed ? time(k.lastUsed) : '—'}</td>
                  <td>
                    <div className="row">
                      <button title={t('使用日志', 'Usage logs')} onClick={() => logs(k.id)}>
                        <ChartNoAxesCombined />
                      </button>
                      <button title={t('编辑', 'Edit')} onClick={() => edit(k)}>
                        <Pencil />
                      </button>
                      <button disabled={busy || k.restricted} onClick={() => act(k, 'key-status')}>
                        {k.enabled ? t('禁用', 'Disable') : t('启用', 'Enable')}
                      </button>
                      <button
                        disabled={busy}
                        title={t('删除', 'Delete')}
                        onClick={() => act(k, 'delete-key')}
                      >
                        <Trash2 />
                      </button>
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        {!rows.length && <div className="empty">{t('没有匹配的个人密钥', 'No matching personal keys')}</div>}
        <div className="row padded">
          <small>
            {rows.length} {t('条', 'keys')}
          </small>
          <button disabled={!index} onClick={() => jump(index - 1)}>
            ‹
          </button>
          {index + 1}
          <button disabled={(index + 1) * 20 >= rows.length} onClick={() => jump(index + 1)}>
            ›
          </button>
        </div>
      </section>
    </div>
  )
}
