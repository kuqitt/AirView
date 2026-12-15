import {createContext, useContext, useEffect, useRef, useState, type ReactNode} from 'react'
import QRCode from 'qrcode'
import {send, useNative} from './native'
import {AllowLan, Button, Icon, Toggle, useApp} from './ui'
import './android.css'

type Wireless = {
  state: 'idle'|'opening'|'download'|'ready'|'pending'|'starting'|'streaming'|'error'
  message:string; address:string; device:string; uri:string; id:string; expires:string
  paired:boolean; apk:boolean; audio:boolean; silent:boolean; privacy:boolean; fullscreen:boolean; width:number; height:number
}
type USB = {
  state:'missing'|'installing'|'idle'|'scanning'|'starting'|'running'|'error'
  installed:boolean; message:string; devices:{name:string; status:'device'|'unauthorized'|'offline'|'other'}[]
}
const initial:Wireless = {state:'idle', message:'', address:'', device:'', uri:'', id:'', expires:'', paired:false,
  apk:false, audio:false, silent:false, privacy:false, fullscreen:false, width:0, height:0}
const missing:USB = {state:'missing', installed:false, message:'', devices:[]}
const Android = createContext({wireless:initial, usb:missing})
export const useAndroid = () => useContext(Android)
const request = (action:string, fields:object = {}) => send('android',{action,...fields})
const cable = (action:string, index?:number) => send('usb',{action,index})
export const receiving = (status:Wireless) => !['idle','error'].includes(status.state)
export const labels = {idle:'接收未启动', opening:'正在准备连接', download:'等待下载安装', ready:'等待手机连接',
  pending:'等待电脑确认', starting:'正在连接', streaming:'正在镜像', error:'接收未启动'}

function Confirm({offer}:{offer:Wireless}) {
  const ref = useRef<HTMLDialogElement>(null)
  useEffect(()=>{
    const dialog = ref.current!
    send('system',{action:'show'})
    dialog.showModal()
    return ()=>dialog.close()
  },[])
  const reply = (allow:boolean)=>request(allow?'approve':'reject',{id:offer.id})
  return <dialog ref={ref} className="modal ph-confirm" aria-labelledby="android-title"
    onCancel={e=>{e.preventDefault(); reply(false)}} onKeyDown={e=>e.stopPropagation()}>
    <div className="dialog-inner stack">
      <div className="row"><Icon name="smartphone" size={22}/><h2 id="android-title">允许安卓镜像？</h2></div>
      <p className="android-peer"><bdi>{offer.device}</bdi> 请求共享画面和声音。允许后会记住这部手机，下次连接仍需确认。</p>
      <div className="modal-actions row"><Button onClick={()=>reply(false)}>拒绝</Button>
        <Button icon="check" kind="primary" onClick={()=>reply(true)}>允许本次镜像</Button></div>
    </div>
  </dialog>
}

export function AndroidProvider({children}:{children:ReactNode}) {
  const {prefs, setPref, go, deck, airplay} = useApp()
  const [wireless, setWireless] = useState(initial)
  const [usb, setUsb] = useState(missing)
  const allowed = prefs.discovery !== false && prefs.androidCast !== false
  useNative<Wireless>('android',setWireless)
  useNative<USB>('usb',setUsb)
  useEffect(()=>{request('sync'); cable('sync')},[])
  useEffect(()=>{
    if (!allowed && receiving(wireless)) request('stop')
  },[allowed,wireless.state])
  useEffect(()=>{
    request('layout',{display:prefs.display, viewPolicy:prefs.viewPolicy, mirrorRatio:prefs.mirrorRatio,
      mirrorMinimize:prefs.mirrorMinimize,holdEpisodes:prefs.holdEpisodes,opacity:prefs.opacity,preventSleep:prefs.wakeOnPlay !== false})
  },[prefs.display,prefs.viewPolicy,prefs.mirrorRatio,prefs.mirrorMinimize,prefs.holdEpisodes,prefs.opacity,prefs.wakeOnPlay])
  useEffect(()=>{
    if (wireless.privacy) { setPref('castMethod',2); go('cast') }
  },[wireless.privacy])
  useEffect(()=>{
    if (wireless.state === 'streaming' || usb.state === 'running') deck?.videoRef.current?.pause()
  },[wireless.state,usb.state])
  useEffect(()=>{
    if (airplay.state !== 'streaming') return
    if (wireless.id) request('disconnect')
    if (usb.state === 'running') cable('stop')
  },[airplay.state,usb.state,wireless.id])
  return <Android.Provider value={{wireless,usb}}>
    {children}
    {allowed && wireless.state === 'pending' && <Confirm offer={wireless} key={wireless.id}/>}
  </Android.Provider>
}

export function AndroidBanner() {
  const {setPref} = useApp()
  const {wireless, usb} = useAndroid()
  if (!receiving(wireless) && usb.state !== 'running') return null
  return <button className="avcast-running row" onClick={()=>setPref('castMethod',2)}>
    <Icon name="smartphone"/><span className="ellipsis">{usb.state === 'running' ? 'USB 正在镜像' : `Android · ${labels[wireless.state]}`}</span>
    返回接收页<Icon name="chevron_right" size={16}/></button>
}

function Code({uri,download,expires}:{uri:string;download:boolean;expires:string}) {
  const [src,setSrc] = useState('')
  const [now,setNow] = useState(Date.now)
  useEffect(()=>{
    let live = true
    void QRCode.toDataURL(uri,{margin:4,scale:8,errorCorrectionLevel:'M'}).then(png=>{if(live)setSrc(png)}).catch(()=>{if(live)setSrc('error')})
    const tick = window.setInterval(()=>setNow(Date.now()),1000)
    return ()=>{ live=false; clearInterval(tick) }
  },[uri])
  const remaining = Math.max(0,Math.ceil((Date.parse(expires)-now)/1000))
  return <div className="android-code">
    {!remaining ? '二维码已失效' : !src ? '正在生成二维码…' : src==='error' ? '生成失败，请重新获取' :
      <img width="210" height="210" src={src} alt={download?'悦投安卓版安装包下载码':'悦投安卓镜像配对码'}/>}
    <strong>{download ? '用手机浏览器扫码' : '用悦投安卓版扫码'}</strong>
    <span>{Math.floor(remaining/60)}:{String(remaining%60).padStart(2,'0')} 后{download?'失效':'自动刷新'}</span>
  </div>
}

export function AndroidDiagnostics() {
  const {prefs,setPref,open,go} = useApp()
  const {wireless} = useAndroid()
  return <div className="avcast-dialog stack">
    <div className="avcast-diagnostic-state"><h3>安卓无线镜像 · {labels[wireless.state]}</h3>
      <p className="avcast-note">{wireless.message || wireless.address || '仅支持同一路由器下的家庭网络'}</p></div>
    <div className="avcast-checks">
      {[['discovery','局域网可见性'],['androidCast','安卓无线镜像']].map(([key,label])=>
        <div className="row" key={key}><span className="grow">{label}</span>
          <Toggle checked={prefs[key]!==false} label={label} onChange={v=>setPref(key,v)}/></div>)}
      <div className="row"><span className="grow">Windows 防火墙</span><AllowLan service="android"/></div>
    </div>
    <p className="avcast-note">手机和电脑需同网段，避开访客 Wi-Fi 和设备隔离。关闭局域网可见性会停止局域网投屏接收。</p>
    <div className="avcast-end row"><Button kind="ghost" onClick={()=>open('guide')}>连接指南</Button>
      <Button kind="primary" onClick={()=>{setPref('castMethod',2);go('cast')}}>返回安卓镜像</Button></div>
  </div>
}

function WirelessPanel() {
  const {prefs,open,airplay} = useApp()
  const {wireless:w} = useAndroid()
  const allowed = prefs.discovery!==false && prefs.androidCast!==false
  const occupied = airplay.state==='connecting'||airplay.state==='streaming'
  const on = receiving(w), live = w.state==='streaming', download = w.state==='download'
  const visual = useRef<HTMLDivElement>(null)
  useEffect(()=>{
    if (w.state==='ready' || w.state==='download') visual.current?.scrollIntoView({block:'nearest'})
  },[w.state])
  const detail = !allowed ? '局域网可见性或安卓无线镜像已关闭。' : occupied ? 'AirPlay 正在使用镜像窗口。'
    : w.message || (live ? w.silent?'音频输出不可用':w.audio?'已收到声音':'等待可共享的媒体声音'
      : download?'Android 10 及以上 · 仅限当前家庭网络':w.paired?'已记住最近一部手机，每次连接仍需确认。'
      : on ? '手机与电脑需连接同一路由器。' : 'Android 10 及以上 · 电脑可使用网线')
  return <>
    <div className="avcast-content">
      <div className="avcast-visual" ref={visual}>{w.uri ? <Code key={w.uri} uri={w.uri} download={download} expires={w.expires}/> :
        <img src="./art/cast-device.png" alt="手机画面同步到电脑"/>}</div>
      <section className="avcast-guide android-wireless">
        <div className="row"><h2 className="grow">{download?'安装悦投安卓版':w.state==='ready'?'扫码配对':live?'屏幕共享':'连接安卓手机'}</h2>
          <button className="avcast-help" onClick={()=>open('diagnostics')}><Icon name="circle-help" size={16}/>连接诊断</button></div>
        {allowed && !occupied && !w.id && <ol className="avcast-steps">
          {download ? <><li>用手机浏览器扫描安装码，下载 APK。</li><li>安装完成后，打开悦投扫描配对码。</li></> : <>
            <li>{w.state==='ready'?'用手机上的悦投扫码，或选择上次连接的电脑。':'手机连上家中 Wi-Fi，打开悦投安卓版。'}</li>
            <li>{w.state==='ready'?'在电脑上允许连接，再用手机确认共享。':'显示配对码，用悦投扫码连接。'}</li>
          </>}
        </ol>}
        <div className="android-state" role="status">
          <strong>{!allowed?'接收已关闭':w.privacy?'已遮屏':labels[w.state]}</strong>
          {w.device && <p><bdi>{w.device}</bdi>{w.width>0 && ` · ${w.width} × ${w.height}`}{w.fullscreen?' · 全屏':''}</p>}
          <p>{detail}</p>
        </div>
        <div className="android-actions row">
          {!allowed ? <Button kind="primary" icon="settings" onClick={()=>open('diagnostics')}>设置接收</Button>
            : w.id ? <>
              {live && <Button kind="primary" icon={w.privacy?'visibility_off':'visibility'} onClick={()=>request(w.privacy?'show':'hide')}>{w.privacy?'恢复画面':'遮屏'}</Button>}
              <Button icon="link_off" onClick={()=>request('disconnect')}>{live?'结束镜像':'取消连接'}</Button>
            </> : <>
              {w.state !== 'ready' && <Button kind="primary" icon="qr-code" disabled={occupied || w.state==='opening'} onClick={()=>request('start')}>
                {download?'已安装，去配对':w.state==='opening'?'正在准备':'显示配对码'}</Button>}
              {w.state==='ready' && <Button icon="refresh" onClick={()=>request('refresh')}>刷新配对码</Button>}
              {!download && w.apk && <Button icon="download" disabled={w.state==='opening'} onClick={()=>request('download')}>获取安卓版</Button>}
            </>}
        </div>
      </section>
    </div>
    {on && <div className="avcast-session android-meta">
      <span className="row grow"><Icon name="settings_ethernet"/>{w.address || '正在检查网络'}</span>
      {w.paired && w.state==='ready' && <Button kind="ghost" onClick={()=>request('forget')}>清除配对记录</Button>}
      {!w.id && <AllowLan service="android"/>}
      <Button icon="stop" onClick={()=>request('stop')}>{download?'关闭安装码':'停止接收'}</Button>
    </div>}
  </>
}

function UsbPanel() {
  const {usb} = useAndroid()
  const {airplay} = useApp()
  const running = usb.state==='running', busy = ['installing','scanning','starting'].includes(usb.state)
  const occupied = ['connecting','streaming'].includes(airplay.state)
  return <section className="android-usb" aria-label="USB 设备">
    <div className="row android-usb-state">
      <Icon name="cable" size={24}/>
      <div className="grow" role="status">
        <h2>{running?'USB 正在镜像':!usb.installed?'USB 镜像组件':usb.devices.length?'已连接的手机':'等待 USB 连接'}</h2>
        <p>{occupied ? 'AirPlay 正在使用镜像窗口。' : usb.message}</p>
      </div>
      {running || busy ? <Button icon="stop" onClick={()=>cable('stop')}>{running?'停止镜像':'取消'}</Button>
        : <Button kind="primary" icon={usb.installed?'refresh':'download'} onClick={()=>cable(usb.installed?'refresh':'install')}>
          {usb.installed?'刷新设备':'下载 USB 组件'}</Button>}
    </div>
    {!running && <ol className="avcast-steps">
      <li>在手机的「开发者选项」开启 USB 调试，用数据线连接电脑。</li>
      <li>解锁手机，确认允许这台电脑调试，点击「刷新设备」。</li>
      <li>选择已授权的手机开始镜像。声音需 Android 11 或更新版本。</li>
    </ol>}
    {!running && usb.devices.map((device,index)=><div key={index} className="row android-device">
      <Icon name="smartphone"/><bdi className="grow">{device.name}</bdi>
      {device.status==='device'?<Button icon="monitor-play" disabled={busy||occupied} onClick={()=>cable('start',index)}>开始 USB 镜像</Button>
        : <span>{device.status==='unauthorized'?'待手机授权':device.status==='offline'?'已离线':'设备不可用'}</span>}
    </div>)}
  </section>
}

export function AndroidPanel() {
  const {go, setPref} = useApp()
  const {wireless,usb} = useAndroid()
  const [preferUsb,choose] = useState(false)
  const usbBusy = ['installing','scanning','starting','running'].includes(usb.state)
  const wired = usbBusy || (preferUsb && !wireless.id)
  return <>
    <section className="panel avcast-panel android-panel" aria-label="安卓屏幕镜像">
      <div className="row android-top"><h2 className="grow">安卓屏幕镜像</h2>
        <div className="tabs avcast-choice" role="group" aria-label="安卓连接方式">
          <button aria-pressed={!wired} disabled={usbBusy} onClick={()=>choose(false)}>无线镜像</button>
          <button aria-pressed={wired} disabled={!!wireless.id} onClick={()=>{if(receiving(wireless))request('stop'); choose(true)}}>USB 有线</button>
        </div>
      </div>
      {wired ? <UsbPanel/> : <WirelessPanel/>}
    </section>
    <div className="avcast-wired row"><span className="row"><Icon name="cast" size={19}/>仅播放影片</span>
      <Button icon="cast" onClick={()=>setPref('castMethod',1)}>视频投放</Button>
      <Button icon="qr-code" onClick={()=>go('transfer')}>扫码传片</Button>
    </div>
  </>
}
