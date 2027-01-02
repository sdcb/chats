import { useState, useRef, useEffect, type ReactNode } from 'react'
import { Plus, X } from 'lucide-react'
import { request, manage, type State, type Translate } from './api'
import { blank, type Pool } from './operations'
import type { Policy, Report } from './monitor'
import './scheduling.css'

export type MonitorProps = {
  s: State
  t: Translate
  report: Report
  modes: Record<string, string>
  name: (scope: string, id: number) => string
  table: (title: string, labels: string[], rows: ReactNode[][]) => ReactNode
}
type Props = MonitorProps & {
  scopes: Record<string, string>
  options: Record<string, { id: number; name: string }[]>
  load: () => Promise<void>
}
const simple: Policy = { scope: 'global', target: 0, capacity: 8, mode: 'shadow', fair: true }
type Rule = Pool | Policy
export function Policies({ s, t, report, scopes, options, modes, name, table, load }: Props) {
  const [draft, set] = useState<Rule>(),
    [creating, create] = useState(false),
    [busy, working] = useState(false),
    [error, fail] = useState('')
  const dialog = useRef<HTMLDialogElement>(null)
  const open = (rule: Rule, add = false) => {
    fail('')
    create(add)
    set(rule)
  }
  useEffect(() => {
    if (draft) dialog.current?.showModal()
    else dialog.current?.close()
  }, [!!draft])
  const title = (r: Rule) =>
    'name' in r ? r.name : scopes[r.scope] + (r.target ? ' · ' + name(r.scope, r.target) : '')
  const modeOptions = ['shadow', 'enforce', 'off'].map((m) => (
    <option value={m} key={m}>
      {modes[m]}
    </option>
  ))
  async function save(r: Rule, remove = false) {
    if (remove && !confirm(t('确认删除策略？', 'Delete policy?') + ' ' + title(r))) return
    working(true)
    fail('')
    try {
      if (
        creating &&
        draft &&
        ('name' in r
          ? report.pools.some((x) => x.name === r.name.trim())
          : report.policies.some((x) => x.scope === r.scope && x.target === r.target))
      )
        throw Error(t('策略已存在，请编辑原策略。', 'Already configured. Edit the existing policy.'))
      if ('name' in r) {
        if (remove) await manage('delete-pool', { name: r.name })
        else {
          if (
            r.target > r.limit ||
            r.reserve >= r.limit ||
            r.perUser > r.limit ||
            r.maxQueuedPerUser > r.maxQueue
          )
            throw Error(
              t(
                '目标与执行上限不能超过硬上限，预留须小于硬上限，单用户排队不能超过总队列。',
                'Check target, reserved slots and per-user limits against pool limits.',
              ),
            )
          await request('pools', { ...r, name: r.name.trim() })
        }
      } else await manage(remove ? 'delete-policy' : 'policy', r)
      set(undefined)
      await load()
    } catch (e) {
      fail((e as Error).message)
    } finally {
      working(false)
    }
  }
  function row(r: Rule): ReactNode[] {
    const pool = 'name' in r
    return [
      pool ? r.name : t('简单限制', 'Basic limit'),
      pool
        ? [
            r.models.map((id) => name('model', id)).join(', '),
            r.channels.map((id) => name('channel', id)).join(', '),
          ]
            .filter(Boolean)
            .join(' ∩ ') || scopes.global
        : title(r),
      <select
        aria-label={title(r)}
        disabled={busy}
        value={r.mode}
        onChange={(e) => void save({ ...r, mode: e.target.value })}
      >
        {modeOptions}
      </select>,
      pool ? r.target + ' / ' + r.limit : r.capacity,
      pool
        ? r.maxQueue && r.waitSeconds
          ? r.maxQueue + ' · ' + r.waitSeconds + 's'
          : '—'
        : r.fair
          ? t('动态均分', 'Fair share')
          : '—',
      pool ? [r.perUser || '∞', r.maxQueuedPerUser || '∞', r.rpm || '∞'].join(' / ') : '—',
      <div className="row">
        <button disabled={busy} onClick={() => open(r)}>
          {t('编辑', 'Edit')}
        </button>
        <button disabled={busy} onClick={() => void save(r, true)}>
          {t('删除', 'Delete')}
        </button>
      </div>,
    ]
  }
  const fields = {
    target: t('目标并发', 'Target'),
    limit: t('硬上限', 'Hard limit'),
    reserve: t('新用户预留', 'Reserved'),
    perUser: t('单用户执行上限', 'Active per user'),
    maxQueuedPerUser: t('单用户排队上限', 'Queued per user'),
    maxQueue: t('队列长度', 'Queue size'),
    waitSeconds: t('等待秒数', 'Wait (s)'),
    rpm: t('单用户 RPM', 'RPM per user'),
  }
  return (
    <>
      <div className="row between">
        <span>{t('匹配多个策略时，必须同时满足所有限制。', 'All matching limits apply.')}</span>
        <button className="primary" id="new-policy" onClick={() => open(blank, true)}>
          <Plus />
          {t('新建策略', 'New policy')}
        </button>
      </div>
      {error && !draft && <p className="error">{error}</p>}
      {table(
        t('并发策略', 'Policies'),
        [
          t('名称', 'Name'),
          t('作用范围', 'Scope'),
          t('模式', 'Mode'),
          t('目标 / 上限', 'Target / limit'),
          t('排队 / 等待', 'Queue / wait'),
          t('每人执行 / 排队 / RPM', 'Active / queued / RPM per user'),
          '',
        ],
        [...report.pools, ...report.policies].map(row),
      )}
      <dialog
        className="dialog drawer policy-editor"
        ref={dialog}
        onCancel={() => set(undefined)}
        onClick={(e) => {
          if (e.target === e.currentTarget) set(undefined)
        }}
      >
        {draft && (
          <form
            onSubmit={(e) => {
              e.preventDefault()
              void save(draft)
            }}
          >
            <div className="row between drawer-head">
              <h2>{creating ? t('新建策略', 'New policy') : title(draft)}</h2>
              <button
                className="square"
                type="button"
                aria-label={t('关闭', 'Close')}
                onClick={() => set(undefined)}
              >
                <X />
              </button>
            </div>
            <div className="editor-body">
              {creating && (
                <div className="tabs">
                  {[t('共享并发池', 'Shared pool'), t('简单限制', 'Basic limit')].map((v, i) => (
                    <button
                      type="button"
                      key={v}
                      aria-pressed={'name' in draft === (i === 0)}
                      onClick={() => set(i ? simple : blank)}
                    >
                      {v}
                    </button>
                  ))}
                </div>
              )}
              <div className="pool-fields">
                {'name' in draft && (
                  <label>
                    {t('池名称', 'Pool name')}
                    <input
                      name="pool-name"
                      required
                      disabled={!creating}
                      value={draft.name}
                      onChange={(e) => set({ ...draft, name: e.target.value })}
                    />
                  </label>
                )}
                <label>
                  {t('模式', 'Mode')}
                  <select value={draft.mode} onChange={(e) => set({ ...draft, mode: e.target.value })}>
                    {modeOptions}
                  </select>
                </label>
                {'scope' in draft && (
                  <>
                    <label>
                      {t('范围', 'Scope')}
                      <select
                        disabled={!creating}
                        value={draft.scope}
                        onChange={(e) =>
                          set({
                            ...draft,
                            scope: e.target.value,
                            target: options[e.target.value][0]?.id ?? 0,
                          })
                        }
                      >
                        {Object.entries(scopes).map(([k, v]) => (
                          <option key={k} value={k}>
                            {v}
                          </option>
                        ))}
                      </select>
                    </label>
                    {draft.scope !== 'global' && (
                      <label>
                        {t('对象', 'Target')}
                        <select
                          required
                          disabled={!creating}
                          value={draft.target}
                          onChange={(e) => set({ ...draft, target: +e.target.value })}
                        >
                          {options[draft.scope].map((x) => (
                            <option key={x.id} value={x.id}>
                              {x.name}
                            </option>
                          ))}
                        </select>
                      </label>
                    )}
                    <label>
                      {t('并发上限', 'Limit')}
                      <input
                        type="number"
                        min={1}
                        max={100000}
                        required
                        value={draft.capacity || ''}
                        onChange={(e) => set({ ...draft, capacity: +e.target.value })}
                      />
                    </label>
                    <label className="check">
                      <input
                        type="checkbox"
                        checked={draft.fair}
                        onChange={(e) => set({ ...draft, fair: e.target.checked })}
                      />
                      {t('动态均分', 'Fair share')}
                    </label>
                  </>
                )}
              </div>
              {'name' in draft && (
                <>
                  {(['models', 'channels'] as const).map((k) => (
                    <fieldset key={k}>
                      <legend>{k === 'models' ? scopes.model : scopes.channel}</legend>
                      <div className="row">
                        {s[k].map((x) => (
                          <label className="check" key={x.id}>
                            <input
                              type="checkbox"
                              checked={draft[k].includes(x.id)}
                              onChange={(e) =>
                                set({
                                  ...draft,
                                  [k]: e.target.checked
                                    ? [...draft[k], x.id]
                                    : draft[k].filter((i) => i !== x.id),
                                })
                              }
                            />
                            {x.name}
                          </label>
                        ))}
                      </div>
                    </fieldset>
                  ))}
                  <p>
                    {t(
                      '留空匹配全部，同时选择模型和渠道时取交集。',
                      'Empty matches all. Model and channel filters intersect.',
                    )}
                  </p>
                  {[
                    [t('并发控制', 'Concurrency'), 'target', 'limit', 'reserve'],
                    [t('公平调度', 'Fairness'), 'perUser', 'maxQueuedPerUser', 'rpm'],
                    [t('排队控制', 'Queue'), 'maxQueue', 'waitSeconds'],
                  ].map(([label, ...keys]) => (
                    <fieldset key={label}>
                      <legend>{label}</legend>
                      <div className="pool-fields">
                        {(keys as (keyof typeof fields)[]).map((k) => (
                          <label key={k}>
                            {fields[k]}
                            <input
                              type="number"
                              name={k}
                              required
                              min={['target', 'limit'].includes(k) ? 1 : 0}
                              max={k === 'waitSeconds' ? 300 : k === 'maxQueue' ? 4096 : 100000}
                              value={draft[k]}
                              onChange={(e) => set({ ...draft, [k]: +e.target.value })}
                            />
                          </label>
                        ))}
                      </div>
                    </fieldset>
                  ))}
                  <p>
                    {t(
                      '单用户限制为 0 时不限。队列长度或等待秒数为 0 时不排队。',
                      'Zero user limits mean unlimited. Zero queue size or wait disables queueing.',
                    )}
                  </p>
                </>
              )}
              <p>
                {t(
                  '影子模式只记录。执行模式拒绝时返回 429，建议 1 秒后重试。',
                  'Shadow records only. Enforced rejections return 429 with a one-second retry delay.',
                )}
              </p>
            </div>
            {error && <p className="error">{error}</p>}
            <div className="row actions">
              <button type="button" onClick={() => set(undefined)}>
                {t('取消', 'Cancel')}
              </button>
              <button className="primary" id="save-pool" disabled={busy}>
                {t('保存', 'Save')}
              </button>
            </div>
          </form>
        )}
      </dialog>
    </>
  )
}
