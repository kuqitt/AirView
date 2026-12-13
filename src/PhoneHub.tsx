import {createContext, useContext, useEffect, useRef, useState, type ReactNode} from 'react'
import QRCode from 'qrcode'
import {clock} from './media'
import {send, useNative} from './native'
import {Button, Icon, IconButton, Range, useApp} from './ui'
import './phone-hub.css'

type Job = {
  id:string; name:string; outgoing:boolean; size:number; bytes:number
  state:'ready'|'running'|'done'|'cancelled'|'failed'
}
type PhoneState = {
  kind:'state'; active:boolean; url:string; name:string; message:string
  code:string; invite:string; expires:string; peer:string; paired:boolean
  pending:{id:string; check:string}|null; jobs:Job[]
}
type PhoneEvent = PhoneState | {kind:'control'; action:string; value:number; revision?:string} | {kind:'link'; url:string}
  | {kind:'received'; path:string} | {kind:'notice'; text:string}
const empty:PhoneState = {kind:'state',active:false,url:'',name:'',message:'',code:'',invite:'',expires:'',peer:'',paired:false,pending:null,jobs:[]}
const PhoneContext = createContext(empty)
const phone = (action:string, fields:object={}) => send('phone', {action,...fields})

function Confirm({title, ok, accept, dismiss, children}:{title:string; ok:string; accept:()=>void; dismiss:()=>void; children:ReactNode}) {
  const dialog = useRef<HTMLDialogElement>(null)
  useEffect(()=>{
    const el = dialog.current!
    send('system',{action:'show'})
    el.showModal()
    return ()=>el.close()
  },[])
  return <dialog ref={dialog} className="modal ph-confirm" aria-label={title} onCancel={event=>{event.preventDefault(); dismiss()}}
    onKeyDown={event=>event.stopPropagation()}>
    <div className="dialog-inner stack">
      <div className="row"><Icon name="smartphone" size={22}/><h2>{title}</h2></div>
      {children}
      <div className="modal-actions row"><Button onClick={dismiss}>拒绝</Button><Button kind="primary" onClick={accept}>{ok}</Button></div>
    </div>
  </dialog>
}

export function PhoneProvider({children}:{children:ReactNode}) {
  const {deck, prefs, setPref, notify} = useApp()
  const [hub, setHub] = useState(empty)
  const [link, setLink] = useState('')
  const queue = useRef<{revision:string; items:NonNullable<typeof deck>['items']} | null>(null)
  const {pending, paired} = hub
  useNative<PhoneEvent>('phone', event=>{
    if (event.kind === 'state') {
      setHub(event)
      if (!event.paired) { queue.current = null; setLink('') }
      return
    }
    if (event.kind === 'notice') { notify(event.text); return }
    if (!deck) return
    if (event.kind === 'received') {
      deck.importFile(event.path, false)
      notify('已收到手机发来的影音文件')
      return
    }
    if (!paired) return
    if (event.kind === 'link') { setLink(previous=>previous || event.url); return }
    const {action, value} = event
    switch (action) {
      case 'toggle': deck.toggle(); break
      case 'next': deck.step(1); break
      case 'previous': deck.step(-1); break
      case 'forward': deck.seek(Math.min(deck.duration, deck.position+10)); break
      case 'back': deck.seek(Math.max(0, deck.position-10)); break
      case 'seek': deck.seek(value); break
      case 'speed': case 'volume': setPref(action,value); break
      case 'timer': deck.timer(value); break
      case 'play': {
        const list = queue.current
        if (list && list.revision === event.revision && list.items[value]?.id === deck.items[value]?.id && deck.items[value]) {
          deck.play(deck.items[value].id)
        }
        break
      }
    }
  })
  useEffect(()=>{ if (deck) phone('sync') },[!!deck])
  const position = Math.floor(deck?.position || 0)
  useEffect(()=>{
    if (!paired || !deck) return
    // Only titles leave this UI. A version ties each phone selection to the
    // exact list it saw, even if an upload inserted a new item at index 0.
    const {items} = deck, previous = queue.current
    const changed = !previous || previous.items.length !== items.length || (previous.items !== items &&
      items.some((item,i)=>item.id !== previous.items[i].id || item.title !== previous.items[i].title))
    const revision = changed ? crypto.randomUUID() : previous.revision
    queue.current = {revision,items}
    phone('deck',{deck:{
      title:deck.current?.title || '', revision, queue:changed ? items.map(item=>item.title) : undefined,
      index:items.findIndex(item=>item.id === deck.current?.id), paused:deck.paused,
      duration:Number.isFinite(deck.duration) ? deck.duration : 0, position,
      speed:Number(prefs.speed ?? 1), volume:Math.round(Number(prefs.volume ?? 60)), deadline:deck.deadline
    }})
  },[paired,deck?.items,deck?.current?.id,deck?.current?.title,deck?.paused,deck?.duration,position,prefs.speed,prefs.volume,deck?.deadline])
  return <PhoneContext.Provider value={hub}>
    {children}
    {pending && <Confirm key={pending.id} title="允许手机连接？" ok="允许连接"
      dismiss={()=>phone('reject',{id:pending.id})} accept={()=>phone('approve',{id:pending.id})}>
      <p className="muted">核对手机（{hub.peer}）上的数字。允许后，此手机可控制播放、传片和发送链接。</p>
      <strong className="ph-check">{pending.check}</strong>
    </Confirm>}
    {link && paired && <Confirm title="收到手机发来的链接" ok="打开链接" dismiss={()=>setLink('')}
      accept={()=>{setLink(''); deck?.openLink(link,undefined,'手机分享')}}>
      <p className="ph-url" dir="ltr">{link}</p>
    </Confirm>}
  </PhoneContext.Provider>
}

function Pairing({transfer}:{transfer:boolean}) {
  const {prefs} = useApp()
  const {active,name,paired,pending,code,peer,invite,url,expires,message} = useContext(PhoneContext)
  const [qr,setQr] = useState('')
  const [configuring,setConfiguring] = useState(false)
  useNative('lan',event=>{ if (event.action === 'phone') setConfiguring(false) })
  useEffect(()=>{
    let current = true
    setQr('')
    if (invite) {
      const href = `${url}#${transfer ? 'transfer' : 'remote'}/${invite}`
      void QRCode.toDataURL(href,{margin:4,scale:8,errorCorrectionLevel:'M'}).then(src=>{ if(current) setQr(src) }).catch(()=>{})
    }
    return ()=>{ current=false }
  },[url,invite,transfer])
  const displayName = active ? name : String(prefs.name || 'AirView 悦投')
  return <section className="ph-pair">
    <div className="row"><Icon name="monitor-smartphone" size={23}/><h2>{paired ? '手机已连接' : active ? '扫码连接电脑' : '连接手机'}</h2></div>
    <div className="ph-device muted row"><Icon name="desktop_windows" size={17}/><span className="ellipsis">{displayName}</span></div>
    {invite ? <div className="ph-code row">
      {qr ? <img src={qr} width="164" height="164" alt="用手机相机扫描配对码"/> : <div className="ph-qr-placeholder"><Icon name="qr-code" size={56}/></div>}
      <div className="grow">
        <div className="row muted">临时码<IconButton label="更换临时码" icon="refresh" size={16} onClick={()=>phone('refresh')}/></div>
        <strong>{code.slice(0,3)} {code.slice(3)}</strong>
        <p>{new Date(expires).toLocaleTimeString('zh-CN',{hour:'2-digit',minute:'2-digit',hour12:false})} 自动更新</p>
        <p className="ph-address">{url}</p>
      </div>
    </div> : <div className="ph-details">
      <div><Icon name={paired ? 'phone_iphone' : 'wifi'} size={21}/><div>
        <b>{paired ? peer : pending ? '等待连接确认' : '连接同一路由器'}</b>
        <p>{paired ? '本次连接支持手机遥控、传片和链接分享。' : '手机连接家中 Wi-Fi，电脑可使用网线。'}</p>
      </div></div>
      <div><Icon name="shield-check" size={21}/><div><b>{paired ? '仅限本次连接' : '在电脑上确认'}</b>
        <p>{paired ? '断开后，手机将无法继续控制或下载文件。' : '手机扫码或输入临时码后，核对两端的数字。'}</p></div></div>
    </div>}
    {message && <p role="alert" className="ph-error">{message}</p>}
    <div className="row ph-actions">
      {!active && <Button kind="primary" icon="qr-code" onClick={()=>phone('start',{name:displayName})}>开启手机连接</Button>}
      {paired && <Button icon="link_off" onClick={()=>phone('disconnect')}>断开手机</Button>}
      {active && <Button kind={paired?'ghost':'soft'} icon="stop" onClick={()=>phone('stop')}>关闭服务</Button>}
      {active && !paired && <Button kind="ghost" icon="shield-check" disabled={configuring}
        onClick={()=>{setConfiguring(true);send('lan',{action:'phone'})}}>{configuring ? '正在授权…' : '允许家庭网络'}</Button>}
    </div>
    {invite && <p className="ph-tip">无法扫码时，在手机浏览器打开上方地址，输入临时码。</p>}
  </section>
}

function Controls() {
  const {deck,prefs,setPref,go,open} = useApp()
  const {current,paused,position,duration,seek,step,toggle,items,deadline} = deck!
  const volume = Number(prefs.volume ?? 60)
  return <section className="ph-controls panel">
    <div className="row muted"><Icon name="monitor-play" size={20}/>{current ? paused ? '已暂停' : '正在播放' : '等待播放'}<span className="grow"/>
      <IconButton icon="open_in_new" label="前往播放器" onClick={()=>go('player')} disabled={!current}/></div>
    <h2 className="ellipsis" title={current?.title}>{current?.title || '还没有播放内容'}</h2>
    <div className="ph-position">
      {duration > 0 ? <><Range label="播放进度" max={duration} value={Math.min(position,duration)} onChange={seek}/>
        <div className="row muted"><span className="grow">{clock(position)}</span><span>{clock(duration)}</span></div></>
        : current ? <p className="muted">{clock(position)}</p> : <Button icon="folder_open" onClick={()=>open('file')}>打开视频</Button>}
    </div>
    <div className="row ph-transport">
      <IconButton label="上一个" icon="skip_previous" size={25} disabled={items.length<2} onClick={()=>step(-1)}/>
      <IconButton label="后退十秒" icon="replay_10" size={26} disabled={!duration} onClick={()=>seek(Math.max(0,position-10))}/>
      <IconButton label={paused?'播放':'暂停'} icon={paused?'play_arrow':'pause'} size={30} className="primary" disabled={!current} onClick={toggle}/>
      <IconButton label="快进十秒" icon="forward_10" size={26} disabled={!duration} onClick={()=>seek(Math.min(duration,position+10))}/>
      <IconButton label="下一个" icon="skip_next" size={25} disabled={items.length<2} onClick={()=>step(1)}/>
    </div>
    <div className="row ph-volume"><Icon name={volume?'volume_up':'volume_off'} size={20}/>
      <Range label="音量" value={volume} onChange={v=>setPref('volume',v)}/><span>{Math.round(volume)}%</span></div>
    <div className="row ph-shortcuts">
      <label><Icon name="speed" size={18}/>倍速<select aria-label="倍速" value={Number(prefs.speed ?? 1)} onChange={e=>setPref('speed',Number(e.target.value))}>
        {[.5,.75,1,1.25,1.5,1.75,2,3].map(speed=><option key={speed} value={speed}>{speed}×</option>)}</select></label>
      <Button kind="ghost" icon="timer" onClick={()=>open('timer')}>{deadline>Date.now()||deck!.remainingEpisodes>0?'已定时':'定时'}</Button>
    </div>
  </section>
}

function size(bytes:number) {
  return bytes<1048576 ? `${Math.ceil(bytes/1024)} KB` : bytes<1073741824 ? `${(bytes/1048576).toFixed(1)} MB` : `${(bytes/1073741824).toFixed(2)} GB`
}
function Transfers() {
  const {jobs,paired} = useContext(PhoneContext)
  const {deck}=useApp()
  const labels = {ready:'等待手机下载',running:'传输中',failed:'传输中断',cancelled:'已取消',done:'已完成'}
  return <section className="ph-transfers">
    <div className="row ph-heading">
      <h3 className="grow">传输列表{jobs.length>0 && <small>{jobs.length}</small>}</h3>
      {jobs.some(j=>!['ready','running'].includes(j.state)) && <Button kind="ghost" onClick={()=>phone('clear')}>清除已结束</Button>}
      <Button icon="folder_open" kind="ghost" onClick={()=>phone('folder')}>收片文件夹</Button>
    </div>
    <div className="panel ph-jobs">
      {!jobs.length && <div className="ph-none muted">{paired ? '在手机的「传片」页选择视频，或从电脑发送。' : '手机连接后可双向传片。'}</div>}
      {jobs.map(job=>{
        const running = job.state==='running', percent = Math.floor(job.bytes*100/job.size)
        return <div className="row ph-job" key={job.id}>
          <Icon name={job.outgoing?'send':'download'} size={21}/>
          <div className="grow"><div className="ellipsis" title={job.name}>{job.name}</div>
            <p>{job.outgoing?'发送到手机':'从手机接收'} · {size(job.size)}</p></div>
          <div className={'ph-status '+job.state}>{labels[job.state]}{running && <> · {percent}%<progress aria-label={job.name} value={percent} max={100}/></>}</div>
          {!job.outgoing&&job.state==='done'&&deck?.files.some(t=>t.origin==='手机传片'&&t.path?.endsWith('\\'+job.name))&&
            <IconButton icon="play_arrow" label="播放已接收文件" onClick={()=>{
              const file=deck.files.find(t=>t.origin==='手机传片'&&t.path?.endsWith('\\'+job.name))
              if(file)deck.play(file.id,deck.files.filter(t=>t.origin==='手机传片').map(t=>t.id))
            }}/>}
          <IconButton icon="close" label={running?'取消传输':job.outgoing?'撤回分享':'移出列表'} onClick={()=>phone('cancel',{id:job.id})}/>
        </div>
      })}
    </div>
    <p className="ph-tip">接收位置：视频 / AirView</p>
  </section>
}

export function PhonePage({transfer}:{transfer:boolean}) {
  const {paired} = useContext(PhoneContext)
  return <div className={'ph-page' + (transfer?' ph-transfer':'')}>
    <div className="ph-layout">
      <Pairing transfer={transfer}/>
      {transfer ? <section className="ph-send">
        <div className="row"><Icon name="send" size={23}/><h2>发送到手机</h2></div>
        <p className="muted">{paired?'手机可下载你选中的影音文件，断开后分享失效。':'请先连接手机，再从电脑选择视频或音频。'}</p>
        <Button kind={paired?'primary':'soft'} icon="file-video" disabled={!paired} onClick={()=>phone('pick')}>选择影音文件</Button>
      </section> : <Controls/>}
    </div>
    {transfer && <Transfers/>}
  </div>
}
