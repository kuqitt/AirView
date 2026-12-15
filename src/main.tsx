import {useEffect, useRef, useState} from 'react'
import {createRoot} from 'react-dom/client'
import {media, pages, type Mode, type Page, type Modal, type Value, type WindowState, type WindowCommand} from './media'
import {UI,type AirPlayState,type ReceiverAction} from './ui'
import './base.css'
import Shell,{Dialog} from './Shell'
import Player from './Player'
import Remote from './Remote'
import {bridge,send,useNative} from './native'
import {useDeck} from './deck'
import {DeckPlayer} from './DeckPlayer'
import {PhoneProvider} from './PhoneHub'
import {DlnaProvider} from './Dlna'
import {AndroidProvider} from './Android'
import {UpdateProvider} from './Update'
import {UsageProvider} from './Usage'

export {bridge}
const defaults:Record<string,Value>={theme:'dark',name:'AirView 客厅',airplay:true,dlna:true,androidCast:true,discovery:true,
  audio:'系统默认',display:'主显示器',private:false,sharpness:20,ratio:'自适应',subtitle:true,subtitleSize:22,volume:60,
  speed:1,timer:'关闭',sleepAction:'停止播放',fadeOut:true,resume:true,autoNext:true,sinkId:'',skipIntro:0,skipOutro:0}
function restoreOptions(options:Record<string,Value>){
  if(!bridge)return options
  const {autoFull,...prefs}=options
  if(prefs.viewPolicy!=='smart'&&prefs.viewPolicy!=='landscape'&&prefs.viewPolicy!=='window')
    prefs.viewPolicy=autoFull===true?'landscape':autoFull===false?'window':'smart'
  if(prefs.mirrorRatio!=='original'&&prefs.mirrorRatio!=='fill')prefs.mirrorRatio='smart'
  prefs.mirrorMinimize=prefs.mirrorMinimize!==false
  prefs.holdEpisodes=prefs.holdEpisodes!==false
  prefs.opacity=typeof prefs.opacity==='number'?Math.max(30,Math.min(100,Math.round(prefs.opacity))):100
  return prefs
}
function useSaved<T,>(key:string,fallback:T,restore?:(value:T)=>T){
  const name='airview.preview.'+key
  const [value,set]=useState<T>(()=>{
    let saved=fallback
    try{saved=JSON.parse(localStorage.getItem(name)??'null')??fallback}catch{/* Use defaults if saved data is unavailable. */}
    return restore?restore(saved):saved
  })
  useEffect(()=>{try{localStorage.setItem(name,JSON.stringify(value))}catch{/* Private browsing can disable storage. */}},[name,value])
  return [value,set] as const
}
function route():Page{
  const key=location.hash.slice(1)
  return Object.hasOwn(pages,key)?key as Page:'home'
}
function App(){
  const [page,setPage]=useState(route),[modal,open]=useState<Modal>(null),[detail,setDetail]=useState(0)
  const [stored,savePrefs]=useSaved('options',defaults,restoreOptions)
  const prefs:Record<string,Value>={...defaults,...stored}
  const [recent,saveRecent]=useSaved('recent',[0,1,2,3,4,5]), [favorites,saveFav]=useSaved('favorites',[3,2,5,7])
  const [progress,saveProgress]=useSaved('progress',media.map(m=>m.at))
  const [episodes,saveEpisodes]=useSaved<number[]>('episodes',media.map(m=>m.episodes&&m.at?3:1))
  const [current,changeFilm]=useState(0), [episode,setEpisode]=useState(1), [mode,setMode]=useState<Mode>('local')
  const [paused,setPaused]=useState(true), [position,seek]=useState(progress[0])
  const [win,setWin]=useState<WindowState>({pinned:false,mini:false,fullscreen:false,maximized:false})
  const [airplay,setAirPlay]=useState<AirPlayState>({state:bridge?'idle':'preview',name:'',address:'',device:'',pin:'',message:'',video:false,audio:false,firewall:'unknown',firewallMessage:''})
  const enabled=Boolean(prefs.airplay&&prefs.discovery)
  const running=['starting','ready','connecting','streaming'].includes(airplay.state)
  function receiver(action:ReceiverAction){
    if(!enabled&&(action==='start'||action==='restart'))return
    const policy=prefs.pairPolicy==='每次连接时验证'?'always':prefs.pairPolicy==='仅允许已配对设备'?'paired':'first'
    send('receiver',{action,name:String(prefs.name).trim(),policy,software:prefs.hardware===false,
      preventSleep:prefs.wakeOnPlay!==false,display:prefs.display,viewPolicy:prefs.viewPolicy,mirrorRatio:prefs.mirrorRatio,
      mirrorMinimize:prefs.mirrorMinimize,holdEpisodes:prefs.holdEpisodes,opacity:prefs.opacity})
  }
  const [query,setQuery]=useState(''), [message,show]=useState(''), timer=useRef(0)
  const [systemLight,setSystemLight]=useState(matchMedia('(prefers-color-scheme: light)').matches)
  const beforePlayer=useRef<Page>('home'), trail=useRef<Page[]>([])
  const isLight=prefs.theme==='light'||(prefs.theme==='system'&&systemLight)
  function setPref(key:string,v:Value){
    if(bridge&&key==='autoStart'){send('system',{action:key,enabled:!!v});return}
    if(bridge&&key==='display')send('system',{action:key,label:v})
    savePrefs(x=>({...x,[key]:v}))
    if(!running||prefs[key]===v)return
    if(key==='pairPolicy'){
      receiver('stop')
      notify('连接验证已更改，请在「无线投屏」重新开启接收。')
    }else if(key==='name')notify('设备名称已保存，重新开启接收后生效。')
    else if(key==='hardware')notify('设置已保存，下次开启 AirPlay 接收时生效。')
  }
  function notify(msg:string){show(msg);clearTimeout(timer.current);timer.current=window.setTimeout(()=>show(''),2600)}
  function command(cmd:WindowCommand){
    if(bridge)return bridge.postMessage(cmd)
    if(cmd==='fullscreen'){
      if(document.fullscreenElement)void document.exitFullscreen()
      else void document.documentElement.requestFullscreen().catch(()=>notify('请在桌面版中预览全屏'))
    }else if(cmd==='mini')setWin(w=>({...w,mini:!w.mini}))
    else if(cmd!=='drag')notify('窗口操作在 AirView 桌面版中可用')
  }
  function go(next:Page,push=true){
    open(null)
    if(page===next)return
    if(page==='player'){
      if(win.mini)command('mini');if(win.fullscreen)command('fullscreen')
      if(!['remote','phone'].includes(next))setPaused(true)
      if(mode!=='local'){
        const resumeId=recent[0]??0
        setMode('local');changeFilm(resumeId);setEpisode(episodes[resumeId]);seek(progress[resumeId]);setPaused(true)
      }
    }
    if(next==='player')beforePlayer.current=page
    if(push&&page!=='player')trail.current.push(page)
    setPage(next)
    history.replaceState(null,'','#'+next)
  }
  function prev(){go(trail.current.pop()??'home',false)}
  function play(id:number,playMode:Mode='local',ep=episodes[id]??1){
    if(!media[id])return
    open(null);changeFilm(id);setMode(playMode);setEpisode(ep);setPaused(false)
    seek(playMode==='local'&&prefs.resume&&episodes[id]===ep?progress[id]:0)
    if(!prefs.private&&playMode==='local'){
      saveRecent(ids=>[id,...ids.filter(n=>n!==id)])
      saveEpisodes(items=>items.map((n,i)=>i===id?ep:n))
    }
    if(page!=='phone'&&page!=='remote')go('player')
  }
  function forget(id?:number){
    saveRecent(r=>r.filter(n=>id!==undefined&&id!==n))
    saveProgress(data=>data.map((at,i)=>id===undefined||id===i?0:at))
    saveEpisodes(items=>items.map((ep,i)=>id===undefined||id===i?1:ep))
    notify(id===undefined?'已清空观看历史':'已移出观看历史')
  }
  function star(id:number){
    const exists=favorites.includes(id)
    saveFav(exists?favorites.filter(n=>n!==id):[id,...favorites]);notify(exists?'已取消收藏':'已加入我的收藏')
  }
  const deck=useDeck({prefs,setPref,page,go,open,notify,airplay,receiver})
  if(deck){
    prefs.autoStart=deck.system.autoStart
    prefs.timer=deck.remainingEpisodes?(deck.remainingEpisodes===1?'本集结束':'再播两集'):deck.deadline?new Date(deck.deadline).toLocaleTimeString('zh-CN',{hour:'2-digit',minute:'2-digit'}):'关闭'
  }
  useNative('receive',()=>{setPref('castMethod',0);go('cast');receiver('start')})
  // A drag changes the preferred display without moving the main window.
  useNative<string>('mirrorDisplay',display=>{
    if(display&&display!==prefs.display)savePrefs(x=>({...x,display}))
  })
  useEffect(()=>{
    const onNative=(e:Event)=>{
      const msg=(e as MessageEvent<WindowState|{type:'airplay';value:AirPlayState}|{type:'receive'}>).data
      if(!('type' in msg))setWin(msg)
      else if(msg.type==='airplay')setAirPlay(msg.value)
    }
    const syncFull=()=>setWin(w=>({...w,fullscreen:!!document.fullscreenElement}))
    const mq=matchMedia('(prefers-color-scheme: light)'),theme=()=>setSystemLight(mq.matches)
    bridge?.addEventListener('message',onNative);document.addEventListener('fullscreenchange',syncFull);mq.addEventListener('change',theme)
    bridge?.postMessage('receiver:sync')
    return ()=>{bridge?.removeEventListener('message',onNative);document.removeEventListener('fullscreenchange',syncFull);mq.removeEventListener('change',theme)}
  },[])
  useEffect(()=>{
    if(!enabled&&running)receiver('stop')
  },[enabled,running])
  useEffect(()=>{
    if(running&&enabled)receiver('layout')
  },[running,enabled,prefs.viewPolicy,prefs.mirrorRatio,prefs.mirrorMinimize,prefs.holdEpisodes,prefs.opacity,prefs.wakeOnPlay,prefs.display])
  useEffect(()=>{
    if(airplay.privacy){setPref('castMethod',0);go('cast')}
  },[airplay.privacy])
  useEffect(()=>{
    const sync=()=>go(route())
    const escape=(e:KeyboardEvent)=>{
      if(e.key!=='Escape'||e.defaultPrevented)return
      if(modal)open(null)
      else if(win.fullscreen)command('fullscreen')
      else if(win.mini)command('mini')
      else if(page==='player'||page==='search')prev()
    }
    addEventListener('hashchange',sync);addEventListener('keydown',escape)
    return ()=>{removeEventListener('hashchange',sync);removeEventListener('keydown',escape)}
  })
  useEffect(()=>{
    if(bridge||paused||!['player','remote','phone'].includes(page)||mode==='mirror')return
    const t=window.setInterval(()=>seek(n=>Math.min(media[current].length,n+Number(prefs.speed))),1000)
    return ()=>clearInterval(t)
  },[paused,current,page,mode,prefs.speed])
  useEffect(()=>{
    if(position>=media[current].length)setPaused(true)
    if(prefs.private||mode!=='local'||paused||!recent.includes(current))return
    saveProgress(s=>s.map((v,i)=>i===current?position:v))
  },[current,position,paused,mode,prefs.private,recent,saveProgress])
  const dialogs=<>{modal&&<Dialog key={modal} modal={modal} id={detail}/>}
    {message&&<div className="toast" role="status">{message}</div>}</>
  return <UI.Provider value={{deck,page,go,open,notify,prefs,setPref,play,current,mode,episode,airplay,receiver,showDetail:id=>{setDetail(id);open('detail')},
    favorites,star,recent,forget:deck?()=>deck.forget():forget,query,search:q=>{setQuery(q);go('search')},win,command,prev,leave:()=>{
      if(trail.current.at(-1)===beforePlayer.current)trail.current.pop()
      go(beforePlayer.current,false)
    },paused,pause:()=>{if(position>=media[current].length)seek(0);setPaused(!paused)},position,seek,progress,episodes}}>
    <div className={`app ${isLight?'light':''}`}>
      {deck?<UsageProvider><UpdateProvider><PhoneProvider><AndroidProvider><DlnaProvider>
        {page==='player'?<DeckPlayer/>:<Shell/>}{dialogs}
      </DlnaProvider></AndroidProvider></PhoneProvider></UpdateProvider></UsageProvider>:<>{page==='player'?<Player/>:page==='phone'?<Remote/>:<Shell/>}{dialogs}</>}
    </div>
  </UI.Provider>
}
createRoot(document.getElementById('root')!).render(<App/>)
