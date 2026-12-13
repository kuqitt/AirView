import { useState } from 'react'
import { Button, Icon, Toggle, useApp } from './ui'
import { useDlna } from './Dlna'
import { send } from './native'

export function airPlayNameIssue(name: string) {
  if (!name.trim()) return '请设置设备名称。'
  if (new TextEncoder().encode(name).length > 50) return '设备名称不能超过 50 字节，请缩短到 16 个汉字或 50 个英文字母以内。'
  // The desktop receiver validates UTF-16 code units with .NET Framework Regex.
  if (/[\uD800-\uDFFF]/.test(name) || !/^[\p{L}\p{N} _-]+$/u.test(name)) return '设备名称只能使用文字、数字、空格、短横线和下划线。'
  return ''
}

export function useAirPlayStatus() {
  const { airplay, prefs } = useApp()
  const { state, video, audio } = airplay
  const preview = state === 'preview'
  const enabled = prefs.discovery !== false && prefs.airplay !== false
  const active = state === 'ready' || state === 'connecting' || state === 'streaming'
  const busy = state === 'starting' || state === 'stopping'
  const name = ((active || busy) && airplay.name) || String(prefs.name)
  const canPair = enabled && prefs.pairPolicy !== '仅允许已配对设备'
  const pin = canPair && (state === 'ready' || state === 'connecting') ? airplay.pin : ''
  const canShowCode = canPair && (!!pin || (state === 'ready' && prefs.pairPolicy !== '每次连接时验证'))
  const label = {
    preview: '等待设备连接', idle: '接收未启动', starting: '正在开启接收', ready: '等待设备连接',
    connecting: '正在连接', streaming: video ? '正在镜像' : audio ? '正在接收音频' : '设备已连接',
    error: '接收失败', stopping: '正在停止接收',
  }[state]
  const title = !enabled && !active && !busy ? '接收已关闭' : pin ? '等待输入验证码' : label
  const nameIssue = preview ? '' : airPlayNameIssue(String(prefs.name))
  return { active, busy, enabled, preview, name, title, pin, canShowCode, nameIssue }
}

export function AirPlaySession() {
  const { airplay, prefs, receiver, open } = useApp()
  const { active, busy, enabled, title, name, pin, canShowCode, nameIssue } = useAirPlayStatus()
  const { state, message, device, audio, video, address } = airplay
  const failed = state === 'error'
  const streaming = state === 'streaming'
  const renamed = active && name !== prefs.name
  const icon = busy ? 'sync' : pin ? 'shield' : streaming ? 'cast_connected' : active ? 'radio' : failed ? 'error_outline' : 'airplay'
  const tone = busy ? 'retrying' : active ? 'linked' : failed ? 'offline' : 'off'
  const detail = !enabled && !active && !busy ? '请在连接诊断中开启 AirPlay 和局域网可见性。'
    : message || (failed ? '无法开启 AirPlay 接收，请检查网络连接后重试。' : '')
  return <section className="avcast-session avcast-live" aria-label="AirPlay 接收">
    <div className="avcast-status grow" role="status" aria-atomic="true">
      <div className="row">
        <span className={'avcast-signal avcast-' + tone}><Icon name={icon} size={20} /></span>
        <strong>{title}</strong>
        {active && device && <span className="muted ellipsis" title={device}>{device}</span>}
      </div>
      <p className="avcast-meta">
        <span>AirPlay</span>{address && <span>{address}</span>}
        {streaming && <>{(video || prefs.castMethod !== 3) && <span>{video ? '已收到画面' : '等待画面'}</span>}<span>{audio ? '已收到声音' : '等待声音'}</span></>}
        {video&&!!airplay.width&&<span title="手机报告的镜像画幅">{airplay.width} × {airplay.height}</span>}
      </p>
      {detail && <p>{airplay.privacy?'镜像窗口已隐藏，声音仍在播放。':detail}</p>}
      {nameIssue ? <p className="avcast-invalid">{nameIssue}</p> : renamed && <p>重新开启接收后使用新名称「{prefs.name}」。</p>}
    </div>
    <div className="avcast-actions avcast-airplay-actions row">
      {busy ? <Button disabled>{title}</Button> : active ? <>
        <Button icon="stop" onClick={() => receiver('stop')}>停止接收</Button>
        {streaming && video ? <>{!airplay.privacy&&<Button icon="visibility_off" onClick={()=>receiver('hide')}>遮屏</Button>}
          <Button kind="primary" icon="open_in_new" onClick={() => receiver('show')}>{airplay.privacy?'恢复画面':'显示画面'}</Button></>
          : enabled && state === 'ready' && !pin && !nameIssue && <Button icon="refresh" onClick={() => receiver('restart')}>重新开启</Button>}
        {canShowCode && <Button icon="shield-check" kind="primary" onClick={() => receiver('code')}>显示验证码</Button>}
      </> : nameIssue ? <Button icon="edit" kind="primary" onClick={() => open('rename')}>修改设备名称</Button>
        : !enabled ? <Button icon="settings" kind="primary" onClick={() => open('diagnostics')}>设置接收</Button>
        : <Button icon={failed ? 'refresh' : 'cast'} kind="primary" onClick={() => receiver(failed ? 'restart' : 'start')}>{failed ? '重试' : '开启接收'}</Button>}
    </div>
  </section>
}

export function AirPlayHint() {
  const { airplay } = useApp()
  if (airplay.state === 'ready' && !airplay.pin && airplay.address) return <FirewallHint />
  return <MirrorInfo />
}

function MirrorInfo() {
  const { prefs } = useApp()
  if (prefs.castMethod === 3) return <div className="avcast-mirror-info row"><Icon name="audio-lines" size={22} />
    <p>音频和屏幕镜像共用 AirPlay 接收。结束播放时，在手机的音频输出列表中切回本机。</p>
  </div>
  return <div className="avcast-mirror-info row"><Icon name="monitor-smartphone" size={22} />
    <p>连接后，镜像画面会在独立窗口中打开。结束投屏时，在手机控制中心选择「停止镜像」。</p>
  </div>
}

function FirewallHint() {
  const { airplay: { firewall, firewallMessage }, receiver } = useApp()
  const [requested, setRequested] = useState(false)
  if (firewall === 'allowed' && firewallMessage) return <div className="avcast-mirror-info row" role="status">
    <Icon name="circle-check" size={20} /><p>{firewallMessage}</p>
  </div>
  const checking = firewall === 'checking'
  if (firewall !== 'needed' && !(checking && requested)) return <MirrorInfo />
  const hint = !firewallMessage || firewallMessage.startsWith('尚未确认接收权限') ? '手机找不到电脑？' : firewallMessage
  return <div className="avcast-permission row">
    <p role="status">{checking ? '请在 Windows 提示中确认授权。' : hint}</p>
    <Button icon="shield-check" disabled={checking} onClick={() => { setRequested(true); receiver('firewall') }}>
      {checking ? '正在申请权限' : '允许家庭网络'}
    </Button>
  </div>
}

export function AirPlayDiagnostics() {
  const { prefs, setPref, airplay, open, go, receiver, page } = useApp()
  const { title, name, active, busy, enabled } = useAirPlayStatus()
  const dlna = useDlna()
  const video = page === 'cast' && prefs.castMethod === 1
  const tab = video ? 1 : page === 'cast' && prefs.castMethod === 3 ? 3 : 0
  const running = video ? dlna.active : active || busy
  const allowed = video ? prefs.discovery !== false && prefs.dlna !== false : enabled
  const status = !allowed ? '接收已关闭' : dlna.current ? '设备已连接' : dlna.active ? '等待视频投放' : dlna.message ? '接收失败' : '接收未启动'
  const address = video ? dlna.address : airplay.address
  const message = video ? dlna.message : airplay.message
  return <div className="avcast-dialog stack">
    <div className="avcast-diagnostic-state">
      <h3>{video ? `DLNA · ${status}` : `AirPlay · ${title}`}</h3>
      <p className="avcast-note">{video ? dlna.name || prefs.name : name}{address && ` · ${address}`}</p>
      {allowed && message && <p className="avcast-note">{message}</p>}
    </div>
    <div className="avcast-checks">
      {[['discovery', '局域网可见性'], ['airplay', 'AirPlay 镜像与音频'], ['dlna', 'DLNA 视频投放']].map(([key, label]) =>
        <div className="row" key={key}><span className="grow">{label}</span>
          <Toggle label={label} checked={prefs[key] !== false} onChange={value => setPref(key, value)} />
        </div>)}
    </div>
    {(active || dlna.active) && <p className="avcast-note">关闭对应开关会停止该方式的接收；关闭局域网可见性会同时停止两种接收。</p>}
    {video && dlna.active && <div className="avcast-checks">
      <div className="row"><span className="grow">Windows 防火墙</span><Button icon="shield-check" onClick={() => send('lan', { action: 'dlna' })}>允许家庭网络</Button></div>
    </div>}
    {!video && airplay.address && <div className="avcast-checks">
      <div className="row"><span className="grow">Windows 防火墙</span>
        {airplay.firewall==='allowed'?<span>家庭网络已允许</span>:<Button icon="shield-check" disabled={airplay.firewall==='checking'} onClick={()=>receiver('firewall')}>
          {airplay.firewall==='checking'?'正在检查':'允许家庭网络'}</Button>}
      </div>
      {airplay.firewallMessage&&<p className="avcast-note" role="status">{airplay.firewallMessage}</p>}
    </div>}
    {!running && <p className="avcast-note">{allowed ? '在无线投屏页开启接收后，手机才能找到此设备。' : `请开启局域网可见性和 ${video ? 'DLNA 视频投放' : 'AirPlay 镜像与音频'}。`}</p>}
    <ol className="avcast-steps">
      <li>电脑可以插网线，iPhone 需连接同一路由器的主 Wi-Fi。</li>
      {video && <li>在 iPhone 的「设置 → 隐私与安全性 → 本地网络」允许视频 App 访问，并确认它支持 DLNA。</li>}
      <li>检查路由器是否开启了访客网络或设备隔离。</li>
      <li>确认 Windows 防火墙允许接收程序在家庭网络中通信。</li>
    </ol>
    <div className="avcast-end row">
      <Button kind="ghost" onClick={() => open('guide')}>连接指南</Button>
      <Button kind="primary" onClick={() => { setPref('castMethod', tab); go('cast') }}>前往无线投屏</Button>
    </div>
  </div>
}
