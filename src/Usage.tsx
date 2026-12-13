import { createContext, useContext, useEffect, useState, type ReactNode } from 'react'
import { bridge } from './native'
import { Button, Icon } from './ui'

type Choice = 'ask' | 'enabled' | 'disabled'
const Usage = createContext<Choice | null>(null)

// Consent belongs to the desktop host, not to the browser's preview preferences.
const host = location.origin === 'https://airview.local' && location.pathname === '/index.html' &&
  window === window.top && !navigator.webdriver ? bridge : undefined

function request(action: 'sync' | 'enable' | 'disable') {
  host?.postMessage(JSON.stringify({ type: 'usage', action }))
}

export function UsageProvider({ children }: { children: ReactNode }) {
  const [choice, setChoice] = useState<Choice | null>(null)
  useEffect(() => {
    if (!host) return
    function receive(event: Event) {
      const message = (event as MessageEvent).data
      if (message?.type !== 'usage') return
      const { choice } = message
      if (choice === 'ask' || choice === 'enabled' || choice === 'disabled') setChoice(choice)
    }
    host.addEventListener('message', receive)
    request('sync')
    return () => host.removeEventListener('message', receive)
  }, [])
  return <Usage.Provider value={choice}>{children}</Usage.Provider>
}

export function useUsage() {
  const choice = useContext(Usage)
  if (choice === null) return null
  return { choice, setEnabled: (enabled: boolean) => request(enabled ? 'enable' : 'disable') }
}

export const usageScope = '用于统计每天的活跃设备数和近 5 分钟的在线设备数。开启后，悦投向 airview.cooskin.cc 发送随机标识、版本号及启动、退出事件，每 2 分钟报告一次在线状态。不含硬件号、影片信息、设备名或配对码。'

export function UsagePrompt() {
  const usage = useUsage()
  if (usage?.choice !== 'ask') return null
  return <section className="usage-prompt panel row" aria-labelledby="usage-title" aria-describedby="usage-scope">
    <Icon name="shield-check" size={21} />
    <div className="grow">
      <h3 id="usage-title">参与匿名使用统计吗？</h3>
      <p className="muted" id="usage-scope">{usageScope}默认关闭，可在「设置 → 投屏与隐私」中更改。</p>
    </div>
    <div className="row">
      <Button onClick={() => usage.setEnabled(false)}>不参与</Button>
      <Button onClick={() => usage.setEnabled(true)}>开启</Button>
    </div>
  </section>
}
