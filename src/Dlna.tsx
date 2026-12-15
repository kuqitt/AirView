import { createContext, useContext, useEffect, useRef, useState, type ReactNode } from 'react'
import { send, useNative } from './native'
import { webUrl } from './deck'
import { AllowLan, Button, Icon, useApp } from './ui'
import './dlna.css'

type Source = { id: string; title: string; peer: string }
type Offer = Source & { host: string }
type Status = {
  kind: 'state'; active: boolean; name: string; address: string; message: string; recentSearch?:boolean
  current: (Source & { opened: boolean }) | null; pending: Offer | null
}
type Event = Status | { kind: 'announce' } | { kind: 'play'; id: string; title: string; url: string; position: number }
  | { kind: 'command'; id: string; action: 'pause' | 'resume' | 'stop' | 'seek' | 'volume'; value: number }
const idle: Status = { kind: 'state', active: false, name: '', address: '', message: '', current: null, pending: null }
const Dlna = createContext(idle)
export function useDlna() { return useContext(Dlna) }

function Confirm({ offer }: { offer: Offer }) {
  const dialog = useRef<HTMLDialogElement>(null)
  const { deck } = useApp()
  useEffect(() => {
    const box = dialog.current!
    send('system', { action: 'show' })
    box.showModal()
    return () => box.close()
  }, [])
  function answer(allow: boolean) { send('dlna', { action: allow ? 'approve' : 'reject', id: offer.id }) }
  return <dialog ref={dialog} className="modal dlna-offer" aria-labelledby="dlna-heading"
    onKeyDown={e => e.stopPropagation()} onCancel={e => { e.preventDefault(); answer(false) }}>
    <div className="dialog-inner">
      <div className="dialog-head row"><Icon name="cast" size={22} /><h2 id="dlna-heading">允许视频投放？</h2></div>
      <div className="dlna-offer-source">
        <strong dir="auto">{offer.title}</strong>
        <div><span>片源</span><bdi>{offer.host}</bdi></div>
        <div><span>发起设备</span><bdi>{offer.peer}</bdi></div>
      </div>
      <p>{deck?.current ? '新视频开始时，会替换正在播放的内容。' : ''}允许后，这台设备可以控制本次播放和音量。</p>
      <div className="row modal-actions">
        <Button onClick={() => answer(false)}>拒绝</Button>
        <Button icon="check" kind="primary" onClick={() => answer(true)}>允许本次投放</Button>
      </div>
    </div>
  </dialog>
}

export function DlnaProvider({ children }: { children: ReactNode }) {
  const { deck, prefs, setPref, notify } = useApp()
  const [state, update] = useState(idle)
  const session = useRef<{ id: string; url: string; seek: number | null; pause: boolean } | null>(null)
  const cancelled = useRef('')
  const enabled = prefs.discovery !== false && prefs.dlna !== false
  const volume = Number(prefs.volume)
  const current = deck?.current
  const id = state.current?.id
  const track = current?.origin === 'DLNA' ? current.url : ''

  useNative<Event>('dlna', value => {
    if (!deck) return
    if (value.kind === 'announce') {
      notify('已重新广播，请刷新手机的 TV 设备列表。')
    } else if (value.kind === 'state') {
      if (session.current && session.current.id !== value.current?.id) session.current = null
      update(value)
    } else if (value.kind === 'play') {
      if (!enabled) return
      cancelled.current = ''
      session.current = { id: value.id, url: webUrl(value.url)?.href || '', seek: value.position || null, pause: false }
      deck.openLink(value.url, value.title, 'DLNA')
    } else {
      const item = session.current
      if (!item || item.id !== value.id) return
      // A late command must never affect an unrelated local video.
      const ours = item.url === track
      if (value.action === 'stop') {
        session.current = null
        if (ours) deck.stop()
        else cancelled.current = item.url
      } else if (value.action === 'volume') {
        if (ours) setPref('volume', value.value)
      } else if (value.action === 'seek') {
        if (ours && deck.duration) deck.seek(value.value)
        else item.seek = value.value
      } else {
        const pause = value.action === 'pause'
        item.pause = pause && (!ours || !deck.videoRef.current?.readyState)
        if (ours) deck.setPaused(pause)
      }
    }
  })
  useEffect(() => { if (deck) send('dlna', { action: 'sync' }) }, [!!deck])
  useEffect(() => {
    if (!enabled && state.active) send('dlna', { action: 'stop' })
  }, [enabled, state.active])

  const position = Math.floor(deck?.position ?? 0)
  const duration = deck?.duration ?? 0
  useEffect(() => {
    if (!deck) return
    // Play and Stop may arrive before React commits the new player.
    if (track && track === cancelled.current) {
      cancelled.current = ''
      deck.stop()
      return
    }
    if (!state.active) return
    const item = session.current
    if (id && state.current?.opened && (!item || item.id !== id || item.url !== track)) {
      send('dlna', { action: 'detach', id })
      return
    }
    if (item && item.id === id && track === item.url) {
      if (item.seek !== null && duration > 0) {
        deck.seek(item.seek)
        item.seek = null
      }
      if (item.pause && deck.videoRef.current?.readyState) { deck.setPaused(true); item.pause = false }
    }
    send('dlna', {
      action: 'deck', id, volume, duration, position, paused: deck.paused, failed: deck.failed,
      ended: Boolean(deck.videoRef.current?.ended),
    })
  }, [id, track, state.active, state.current?.opened, volume, duration, position, deck?.paused, deck?.failed])
  return <Dlna.Provider value={state}>
    {children}
    {state.pending && enabled && <Confirm offer={state.pending} key={state.pending.id} />}
  </Dlna.Provider>
}

export function DlnaPanel() {
  const { prefs, deck, open } = useApp()
  const { active, pending, name, current, message, address, recentSearch } = useDlna()
  const [cooldown, setCooldown] = useState(false)
  useEffect(()=>{
    if (!cooldown) return
    const timeout = window.setTimeout(()=>setCooldown(false),3200)
    return ()=>clearTimeout(timeout)
  },[cooldown])
  const enabled = prefs.discovery !== false && prefs.dlna !== false
  const failed = current?.opened && deck?.failed
  const label = !enabled ? '接收已关闭' : !active ? (message ? '接收失败' : '接收未启动')
    : pending ? '等待电脑确认' : failed ? '片源无法播放' : !current ? '等待视频投放'
      : !current.opened ? '等待手机开始播放' : deck?.paused ? '投放已暂停' : '正在投放'
  const icon = failed || message ? 'error_outline' : pending ? 'shield' : current ? 'cast_connected' : active ? 'radio' : 'cast'
  const detail = !enabled ? '请在连接诊断中开启局域网可见性和 DLNA 视频投放。'
    : message || (failed ? '片源不兼容或访问受限，可尝试手机镜像或其他片源。'
      : current ? current.title : active ? recentSearch ? '最近 30 秒已响应局域网设备搜索。' : '还未收到新的设备搜索请求。' : '兼容 DLNA 的视频 App 可以发现这台电脑。')
  return <section className="avcast-session avcast-live dlna-session" aria-label="DLNA 视频投放">
    <div className="avcast-status grow" role="status" aria-atomic="true">
      <div className="row">
        <span className={'avcast-signal avcast-' + (failed || message ? 'offline' : active ? 'linked' : 'off')}><Icon name={icon} size={20} /></span>
        <strong>{label}</strong>
      </div>
      <p className="avcast-meta"><span>DLNA</span>{address && <span>{address}</span>}{current && <span>来自 {current.peer}</span>}</p>
      <p className={current && !failed ? 'ellipsis' : ''} title={detail}>{detail}</p>
      {active && name !== prefs.name && <p>重新开启接收后，设备名称将改为「{prefs.name}」。</p>}
    </div>
    <div className="avcast-actions row">
      {active ? <>
        <Button icon="stop" onClick={() => send('dlna', { action: 'stop' })}>停止接收</Button>
        {current ? <Button icon="link_off" onClick={() => send('dlna', { action: 'disconnect', id: current.id })}>结束投放</Button>
          : <><Button icon="refresh" disabled={cooldown} onClick={()=>{setCooldown(true);send('dlna',{action:'announce'})}}>重新广播</Button>
            <AllowLan service="dlna"/></>}
      </> : !enabled ? <Button kind="primary" icon="settings" onClick={() => open('diagnostics')}>设置接收</Button>
        : <Button icon={message ? 'refresh' : 'cast'} kind="primary" onClick={() => send('dlna', { action: 'start', name: String(prefs.name) })}>{message ? '重试' : '开启接收'}</Button>}
    </div>
  </section>
}
