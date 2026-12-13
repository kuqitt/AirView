import {useEffect,useMemo,useRef,useState} from 'react'
import {bridge,send,useNative} from './native'
import type {AppState} from './ui'

export type Track={
  id:string;title:string;origin:string;url:string;kind:'video'|'audio'|'link'
  duration:number;position:number;favorite:boolean;watched:number
  subtitle?:string;path?:string;folder?:string;size?:number;temporary?:boolean
}
type RecordData=Pick<Track,'position'|'duration'|'favorite'|'watched'>
type LibraryEvent={action:'notice'|'busy'|'subtitle'|'sync';id:string;text:string;play:string;queue?:string[];message:string;items:Track[];folders:string[];scanning:boolean}
type Context=Pick<AppState,'prefs'|'setPref'|'page'|'go'|'notify'|'open'|'airplay'|'receiver'>
type SystemInfo={displays:string[];computer:string;address:string;network:string;autoStart:boolean}
type PlayList={name:string;ids:string[]}
const initial:RecordData={favorite:false,position:0,duration:0,watched:0}
export const directMedia=/\.(?:m3u8|mp4|mov|webm|m4v|mkv|ogv|mp3|m4a|wav|flac|aac|ogg|opus)(?:$|[?#])/i
const collator=new Intl.Collator('zh-CN',{numeric:true,sensitivity:'base'})
export function compare(a:Track,b:Track){return collator.compare(a.path||a.title,b.path||b.title)}
export function showName(track:Track){
  const match=track.title.match(/^(.*?)[ ._\-]*(?:S\d+E\d+|EP?\s*\d+|第\s*[零一二三四五六七八九十百\d]+\s*[集话季]|[ ._\-]\d{1,3}(?!\d))/i)
  return match?.[1].trim()||''
}
export function webUrl(text:string){
  try {
    const link=new URL(text.trim())
    if(['http:','https:'].includes(link.protocol)&&!link.username&&!link.password&&link.href.length<=8192)return link
  }catch { /* Return no URL for malformed input. */ }
}
function load<T>(key:string,fallback:T):T{
  try{return bridge?JSON.parse(localStorage.getItem('airview.library.'+key)??'null')??fallback:fallback}catch{return fallback}
}
function save(key:string,value:unknown){
  if(!bridge)return
  try{localStorage.setItem('airview.library.'+key,JSON.stringify(value))}catch{/* Playback remains available when the profile is full. */}
}

export type Deck=NonNullable<ReturnType<typeof useDeck>>
export function useDeck({prefs,setPref,page,go,open,notify,airplay,receiver}:Context){
  const [files,setFiles]=useState<Track[]>([]),[folders,setFolders]=useState<string[]>([]),[scanning,setScanning]=useState(false)
  const [links,setLinks]=useState(()=>load<Track[]>('links',[]))
  const [lists,setLists]=useState(()=>load<PlayList[]>('lists',[])),[queue,setQueue]=useState<string[]>([])
  const [entries,setEntries]=useState(()=>load<Record<string,RecordData>>('history',{}))
  const [selected,select]=useState(''),[position,setPosition]=useState(0),[duration,setDuration]=useState(0)
  const [runId,run]=useState(0),[paused,onPaused]=useState(true),[failed,setFailed]=useState(false)
  const [subtitle,setSubtitle]=useState(''),[deadline,setDeadline]=useState(0),[fade,setFade]=useState(1)
  const [remainingEpisodes,setRemaining]=useState(0)
  const [sleepAction,setAction]=useState('停止播放'),[system,setSystem]=useState<SystemInfo>({displays:['主显示器'],network:'家庭网络',address:'',computer:'',autoStart:false})
  const videoRef=useRef<HTMLVideoElement>(null)
  const savedAt=useRef(-10),book=useRef(entries),pending=useRef<string[]>([]),latest=useRef({airplay,receiver,notify,prefs})
  const playing=useRef(false)
  latest.current={airplay,receiver,notify,prefs}
  const library=useMemo(()=>[...links,...files].map(t=>({...t,...initial,...entries[t.id]})),[files,links,entries])
  const byId=useMemo(()=>new Map(library.map(t=>[t.id,t])),[library])
  const items=useMemo(()=>queue.length?queue.flatMap(id=>byId.get(id)??[]):library,[queue,library])
  const current=useMemo(()=>{const t=byId.get(selected);return t?{...t,subtitle}:null},[byId,selected,subtitle])
  const history=useMemo(()=>library.filter(t=>t.watched).sort((a,b)=>b.watched-a.watched),[library])
  useEffect(()=>save('links',links.filter(t=>!t.temporary)),[links])
  useEffect(()=>save('lists',lists),[lists])
  function write(id:string,change:Partial<RecordData>){
    const data={...book.current,[id]:{...initial,...book.current[id],...change}}
    book.current=data;setEntries(data);save('history',data)
  }
  function forget(id?:string){
    const data={...book.current}
    for(const key in data)if(!id||key===id)data[key]={...data[key],watched:0,position:0}
    book.current=data;setEntries(data);save('history',data)
    if(!id||id===selected){setPosition(0);savedAt.current=-10}
    notify(id?'已移出观看历史':'已清空观看历史和续播进度')
  }
  function star(id:string){
    const t=byId.get(id)
    if(t?.origin==='DLNA'||(t?.temporary&&t.path)){notify('临时片源无法收藏，请先将文件添加到影音库。');return}
    const favorite=!book.current[id]?.favorite
    write(id,{favorite});notify(favorite?'已加入我的收藏':'已取消收藏')
    if(favorite)setLinks(old=>old.map(t=>t.id===id?{...t,temporary:false}:t))
  }
  function updateList(name:string,ids:string[]|null){
    setLists(old=>ids===null?old.filter(x=>x.name!==name):old.some(x=>x.name===name)?old.map(x=>x.name===name?{name,ids}:x):[...old,{name,ids}])
  }
  function remove(id:string){
    if (current?.id===id)stop()
    if (byId.get(id)?.path)send('library',{action:'remove',id});else setLinks(old=>old.filter(t=>t.id!==id))
    setLists(old=>old.map(x=>({...x,ids:x.ids.filter(k=>k!==id)})))
    const data={...book.current};delete data[id];book.current=data;setEntries(data);save('history',data)
    open(null)
  }
  function progress(time:number,total:number,force=false){
    if(!current||prefs.private||current.temporary||!Number.isFinite(time)||time<0)return
    if(!force&&Math.abs(time-savedAt.current)<3)return
    savedAt.current=time
    write(current.id,{position:time,duration:total,watched:Date.now()})
  }
  function onTime(time:number,total:number){
    if(!Number.isFinite(time))return
    total=Number.isFinite(total)&&total>0?total:0
    setPosition(time);setDuration(total)
    if(time>0||!videoRef.current?.paused)progress(time,total)
  }
  function stop(){
    videoRef.current?.pause();onPaused(true);select('');setFailed(false);setPosition(0);setDuration(0);setSubtitle('');setQueue([])
    if(current?.origin==='DLNA')setLinks(old=>old.filter(t=>t.id!==current.id))
    if(remainingEpisodes){setRemaining(0);setFade(1)}
  }
  function ensureSwitch(){
    if(!['connecting','streaming'].includes(airplay.state))return true
    if(!window.confirm('正在接收 AirPlay。停止镜像或音频，改用电脑播放？'))return false
    receiver('stop');return true
  }
  function launch(item:Track,ids:string[],completed=false){
    if(!ensureSwitch())return false
    if(current?.origin==='DLNA'&&current.id!==item.id)setLinks(old=>old.filter(t=>t.id!==current.id))
    if(!completed&&current&&current.id!==item.id&&position>0&&page==='player')progress(position,duration,true)
    savedAt.current=-10;playing.current=false
    setQueue(ids);select(item.id);setSubtitle('');setPosition(prefs.resume===false?0:item.position||0);setDuration(item.duration||0)
    setFailed(false);onPaused(true);run(id=>id+1);go('player')
    return true
  }
  function play(id:string,ordered?:string[]){
    const t=byId.get(id)
    if(t)launch(t,ordered??(queue.includes(id)?queue:[]))
  }
  function step(delta:number){
    const index=items.findIndex(t=>t.id===selected),next=items[index+delta]
    if(next)play(next.id);else notify(delta>0?'已是最后一项':'已是第一项')
  }
  function ended(){
    if(current&&!prefs.private&&!current.temporary)write(current.id,{position:0,watched:Date.now(),duration})
    onPaused(true);setPosition(0)
    const next=items[items.findIndex(t=>t.id===selected)+1]
    if(remainingEpisodes){
      if(remainingEpisodes===1||!next){finishTimer();return}
      setRemaining(remainingEpisodes-1)
    }
    if(next&&(remainingEpisodes>1||prefs.autoNext!==false))launch(next,queue,true)
  }
  function seek(seconds:number){
    const video=videoRef.current
    if(!Number.isFinite(seconds)||!duration)return
    const value=Math.max(0,Math.min(duration,seconds))
    if(video)video.currentTime=value
    setPosition(value);progress(value,duration,true)
  }
  function setPaused(value:boolean){
    const video=videoRef.current
    if(value){video?.pause();onPaused(true);return}
    if(!current){if(items[0])play(items[0].id);else notify('请先选择影片');return}
    if(!video||failed){play(current.id);return}
    if(ensureSwitch())void video.play().catch(()=>notify('暂时无法播放，请重试或更换片源。'))
  }
  function openLink(url:string,title?:string,source='网络链接'){
    const link=webUrl(url)
    if(!link)return notify('请使用有效的 HTTP 或 HTTPS 地址。')
    if(!directMedia.test(link.href)&&source!=='DLNA'&&source!=='媒体直链'){
      send('library',{action:'web',url:link.href});open(null);return
    }
    const existing=source==='DLNA'?undefined:library.find(t=>t.url===link.href&&t.origin!=='DLNA')
    let name=link.pathname.split('/').at(-1)||link.hostname
    try{name=decodeURIComponent(name)}catch{/* Display encoded text. */}
    const item:Track=existing??{...initial,id:crypto.randomUUID(),title:(title?.trim()||name).slice(0,200),url:link.href,origin:source,
      kind:'link',temporary:!!prefs.private||source==='DLNA'||!!link.search}
    if(launch(item,[item.id])&&!existing)setLinks(old=>[item,...old.filter(t=>t.origin!=='DLNA')])
  }
  function pickFiles(){open(null);send('library',{action:'pick',play:true,temporary:!!prefs.private})}
  function importFile(path:string,play=false){send('library',{action:'inbox',path,play})}
  function pickSubtitle(){if(current)send('library',{action:'subtitle',id:current.id})}
  function external(){
    if(!current)return
    if(current.origin==='DLNA'&&webUrl(current.url)?.hostname==='dlna.airview.local'){
      notify('手机临时片源只能在本次投放中使用，请改用手机传片。');return
    }
    send('library',current.path?{action:'external',id:current.id}:{action:'web',url:current.url})
  }
  function timer(minutes:number,action='停止播放',episodes=0){
    const end=Number.isFinite(minutes)&&minutes>0?Date.now()+Math.min(720,minutes)*60000:0
    setDeadline(end);setRemaining(episodes);setFade(1);setAction(action)
    notify(episodes?`${episodes===1?'本集结束':'再播两集'} · ${action}`:end?`${new Date(end).toLocaleTimeString('zh-CN',{hour:'2-digit',minute:'2-digit'})} · ${action}`:'已取消晚安定时')
  }
  function finishTimer(){
    const ctx=latest.current
    setDeadline(0);setRemaining(0);setFade(1)
    videoRef.current?.pause();onPaused(true)
    if(['connecting','streaming'].includes(ctx.airplay.state)||sleepAction!=='停止播放')ctx.receiver('stop')
    if(sleepAction==='断开投屏')send('dlna',{action:'stop'})
    if(sleepAction==='关闭显示器'||sleepAction==='电脑休眠')send('system',{action:sleepAction==='电脑休眠'?'sleep':'monitorOff'})
    ctx.notify('定时结束 · '+sleepAction)
  }
  useEffect(()=>{
    if(!deadline)return
    const tick=()=>{
      const ms=deadline-Date.now(),ctx=latest.current
      if(ms>0){setFade(ctx.prefs.fadeOut?Math.min(1,ms/300000):1);return}
      clearInterval(interval);finishTimer()
    }
    const interval=window.setInterval(tick,1000);tick()
    return ()=>clearInterval(interval)
  },[deadline,sleepAction])
  useNative<LibraryEvent>('library',event=>{
    if(event.action==='subtitle'){
      if(event.id===selected)setSubtitle(event.text)
      return
    }
    if(event.message)notify(event.message)
    if(event.action==='notice')return
    setScanning(event.scanning)
    if(event.action==='sync'){
      setFolders(event.folders);setFiles(event.items)
      if(current?.path&&!event.items.some(x=>x.id===current.id))stop()
      if(event.play)pending.current=event.queue?.length?event.queue:[event.play]
    }
  })
  useNative<SystemInfo>('system',info=>{
    setSystem(info)
    if(prefs.display!=='当前窗口所在屏幕'&&!info.displays.includes(String(prefs.display)))setPref('display','当前窗口所在屏幕')
  })
  useNative<string>('notice',notify)
  useNative('lan',event=>notify(event.message))
  useEffect(()=>{
    send('library',{action:'sync'});send('system',{action:'sync'})
    const sync=()=>send('system',{action:'sync'})
    window.addEventListener('online',sync);window.addEventListener('offline',sync)
    return ()=>{window.removeEventListener('online',sync);window.removeEventListener('offline',sync)}
  },[])
  useEffect(()=>{send('system',{action:'tray',enabled:prefs.tray===true})},[prefs.tray])
  useEffect(()=>{send('system',{action:'rememberWindow',enabled:prefs.rememberWindow!==false})},[prefs.rememberWindow])
  useEffect(()=>{send('system',{action:'opacity',value:Number(prefs.opacity??100)})},[prefs.opacity])
  useEffect(()=>{
    const ids=pending.current
    if(ids.length&&byId.has(ids[0])){
      pending.current=[]
      play(ids[0],ids)
    }
  },[files])
  useEffect(()=>{
    if(current?.path&&prefs.subtitleMatch!==false)send('library',{action:'match',id:selected})
  },[runId,prefs.subtitleMatch])
  useEffect(()=>{
    if(page!=='player')onPaused(true)
    else if(bridge&&current)send('system',{action:'display',label:prefs.display})
  },[page,runId])
  useEffect(()=>{
    if(bridge)bridge.postMessage(!paused&&page==='player'&&prefs.wakeOnPlay!==false?'playing':'resting')
    if(playing.current&&(paused||page!=='player')&&position>0&&!failed)progress(position,duration,true)
    playing.current=!paused&&page==='player'
  },[paused,page,prefs.wakeOnPlay])
  useEffect(()=>{
    if(airplay.state==='streaming'&&videoRef.current&&!videoRef.current.paused){
      setPaused(true);notify('AirPlay 已连接，电脑播放已暂停。')
    }
  },[airplay.state])
  if(!bridge)return null
  const outputGain=remainingEpisodes===1&&prefs.fadeOut&&duration>0?Math.max(.02,Math.min(1,(duration-position)/Math.min(300,duration*.25))):fade
  return {library,files,folders,scanning,history,items,current,system,lists,updateList,videoRef,position,duration,paused,failed,runId,
    play,step,ended,seek,toggle:()=>setPaused(!paused),setPaused,stop,onTime,onPaused,onError:()=>setFailed(true),
    star,forget,remove,openLink,pickFiles,importFile,pickSubtitle,external,deadline,timer,remainingEpisodes,fade:outputGain,sleepAction}
}
