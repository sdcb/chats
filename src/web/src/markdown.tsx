import Markdown from 'react-markdown'
import gfm from 'remark-gfm'
import hljs from 'highlight.js/lib/core'
import cs from 'highlight.js/lib/languages/csharp'
import ts from 'highlight.js/lib/languages/typescript'
import py from 'highlight.js/lib/languages/python'
import sh from 'highlight.js/lib/languages/bash'
import sql from 'highlight.js/lib/languages/sql'
import json from 'highlight.js/lib/languages/json'
import 'highlight.js/styles/github-dark.css'

for (const [name, grammar] of Object.entries({
  csharp: cs,
  typescript: ts,
  javascript: ts,
  python: py,
  bash: sh,
  sql,
  json,
}))
  hljs.registerLanguage(name, grammar)

export default function Rich({ text }: { text: string }) {
  return (
    <Markdown
      remarkPlugins={[gfm]}
      skipHtml
      components={{
        img: ({ alt }) => <span>{alt}</span>,
        a: ({ href, children }) => (
          <a href={href} rel="noopener noreferrer" target="_blank">
            {children}
          </a>
        ),
        code: ({ className, children }) => {
          const language = className?.match(/language-([\w-]+)/)?.[1]
          if (!language || !hljs.getLanguage(language)) return <code>{children}</code>
          const html = hljs.highlight(String(children), { language, ignoreIllegals: true }).value
          return <code className="hljs" dangerouslySetInnerHTML={{ __html: html }} />
        },
      }}
    >
      {text}
    </Markdown>
  )
}
