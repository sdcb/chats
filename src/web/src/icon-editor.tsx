import { useEffect, useRef, useState } from 'react'
import { Upload } from 'lucide-react'
import { request, type Translate } from './api'
import type { Site } from './site'
import './icon-editor.css'

const limit = 65536

export function IconEditor({ draft, update, preview, draftPreview, t }: {
  draft: Site
  draftPreview: string
  update: (patch: Partial<Site>) => void
  preview: (src: string) => void
  t: Translate
}) {
  const fileInput = useRef<HTMLInputElement>(null)
  const [issue, setIssue] = useState('')
  const [fileError, setFileError] = useState(false)
  const [drag, setDrag] = useState(false)
  const { iconSvg, iconBackground, accent } = draft
  useEffect(() => {
    const controller = new AbortController()
    const timer = setTimeout(async () => {
      try {
        if (new TextEncoder().encode(iconSvg).length > limit) throw Error('SVG exceeds 64 KiB.')
        const result = await request('site/icon-preview', { iconSvg, iconBackground, accent }, controller.signal)
        const svg = await result.text()
        if (!controller.signal.aborted) {
          preview('data:image/svg+xml;charset=utf-8,' + encodeURIComponent(svg))
          setIssue('')
        }
      } catch (e) {
        if (!controller.signal.aborted) {
          preview('')
          setIssue((e as Error).message)
        }
      }
    }, 180)
    return () => { clearTimeout(timer); controller.abort() }
  }, [iconSvg, iconBackground, accent, preview])

  function change(text: string) {
    setFileError(false)
    update({ iconSvg: text, iconBackground: !!text && iconBackground })
  }
  async function upload(file: File) {
    if (file.size > limit || !file.name.toLowerCase().endsWith('.svg')) { setFileError(true); return }
    try {
      const text = (await file.text()).trim()
      if (!text) throw Error()
      change(text)
    } catch { setFileError(true) }
  }
  return (
    <section className="icon-editor" onDragOver={(e) => { e.preventDefault(); setDrag(true) }}
      onDragLeave={() => setDrag(false)} onDrop={(e) => {
        e.preventDefault()
        setDrag(false)
        const file = e.dataTransfer.files[0]
        if (file) void upload(file)
      }}>
      <div className="row between">
        <strong>{t('站点图标', 'Site icon')}</strong>
        <button type="button" className="bare" disabled={!iconSvg} onClick={() => change('')}>
          {t('恢复默认', 'Restore default')}
        </button>
      </div>
      <div className="icon-line">
        <div className="icon-samples" aria-label={t('浅色和深色预览', 'Light and dark previews')}>
          {['light', 'dark'].map((mode) => (
            <span key={mode} className={mode}>
              {draftPreview && <img src={draftPreview} width="34" height="34" alt="" />}
            </span>
          ))}
        </div>
        <button type="button" className={'icon-drop' + (drag ? ' dragging' : '')}
          onClick={() => fileInput.current?.click()}>
          <Upload size={16} />{t('上传或拖入 SVG', 'Upload or drop SVG')}
        </button>
        <input hidden type="file" ref={fileInput} accept=".svg,image/svg+xml" onChange={(e) => {
          const file = e.target.files?.[0]
          if (file) void upload(file)
          e.target.value = ''
        }} />
      </div>
      <label className="icon-bg">
        <input type="checkbox" name="iconBackground" disabled={!iconSvg}
          checked={!iconSvg || iconBackground} onChange={(e) => update({ iconBackground: e.target.checked })} />
        {t('添加站点强调色圆角背景', 'Add rounded accent background')}
      </label>
      <details>
        <summary>{t('粘贴 SVG 源码', 'Paste SVG source')} · 64 KiB</summary>
        <textarea name="iconSvg" aria-label="SVG" spellCheck={false} rows={4}
          placeholder={'<svg viewBox="0 0 40 40">…</svg>'}
          value={iconSvg} onChange={(e) => change(e.target.value)} />
      </details>
      {(fileError || issue) && <small className="error" role="alert">
        {fileError ? t('请上传不超过 64 KiB 的 SVG 文件。', 'Choose an SVG file up to 64 KiB.') :
          t('请检查 SVG 格式、大小和属性。仅支持静态图形和内嵌渐变。', issue)}
      </small>}
    </section>
  )
}
