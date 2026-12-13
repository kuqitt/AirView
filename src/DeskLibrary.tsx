import {useEffect,useRef,useState} from 'react'
import {Button,Icon,IconButton,Section,Tabs,useApp} from './ui'
import {clock,type Modal} from './media'
import {compare,directMedia,showName,webUrl,type Track} from './deck'
import {send,useNative} from './native'
import './desk-library.css'

function info(track:Track){
  const size=(track.size??0)/1048576
  return [track.origin,track.duration?clock(track.duration):size?size>=1024?`${(size/1024).toFixed(2)} GB`:`${size.toFixed(1)} MB`:null,
    track.position&&track.duration?`已看 ${Math.min(100,Math.floor(track.position/track.duration*100))}%`:null].filter(Boolean).join(' · ')
}

function Artwork({track}:{track:Track}){
  const frame=useRef<HTMLVideoElement>(null)
  const [ready,setReady]=useState(false)
  useEffect(()=>{
    const video=frame.current
    if(!video)return
    const observer=new IntersectionObserver(([entry])=>{
      if(entry.isIntersecting&&!video.hasAttribute('src')) {
        video.src=track.url+'#t=0.4'
        observer.disconnect()
      }
    })
    observer.observe(video)
    return ()=>{observer.disconnect();video.removeAttribute('src');video.load()}
  },[track.url])
  return <div className="desk-art">
    <Icon name={track.path?track.kind==='audio'?'audio-lines':'file-video':'link'} size={38}/>
    {track.kind==='video'&&track.path&&<video ref={frame} className={ready?'ready':''} muted playsInline preload="metadata" onLoadedData={()=>setReady(true)}/>}
  </div>
}

function Film({track,list=false,order}:{track:Track;list?:boolean;order:string[]}){
  const {deck,showDetail,page}=useApp(),d=deck!
  const details=()=>showDetail(d.library.indexOf(track))
  return <article className={'video desk-film'+(list?' horizontal':'')}>
    <button className="thumb" onClick={()=>d.play(track.id,order)} aria-label={'播放 '+track.title}>
      <Artwork track={track}/><span className="time-tag">{track.duration?clock(track.duration):track.path?.split('.').at(-1)?.toUpperCase()??'网络'}</span>
      <span className="hover-play"><Icon name="play_arrow" size={34}/></span>
      {track.duration>0&&track.position>0&&<span className="progress"><i style={{width:100*track.position/track.duration+'%'}}/></span>}
    </button>
    <div className="grow"><div className="film-name row"><button className="grow ellipsis" onClick={details} title={track.title}>{track.title}</button>
      {!list&&<IconButton label={track.title+' 详情'} icon="more_horiz" onClick={details}/>}</div>
      <div className="film-sub ellipsis">{info(track)}</div>
    </div>
    {list&&<><IconButton label={track.favorite?'取消收藏':'收藏'} icon={track.favorite?'favorite':'favorite_border'} aria-pressed={track.favorite} onClick={()=>d.star(track.id)}/>
      {page==='history'&&<IconButton label="移出观看历史" icon="delete_outline" onClick={()=>d.forget(track.id)}/>}
      <IconButton label="更多操作" icon="more_horiz" onClick={details}/></>}
  </article>
}

function Cards({tracks,list=false,limit=48}:{tracks:Track[];list?:boolean;limit?:number}){
  const [count,setCount]=useState(limit)
  const order=tracks.map(t=>t.id)
  return <><div className={list?'video-list':'shelf'}>{tracks.slice(0,count).map(t=><Film key={t.id} track={t} order={order} list={list}/>)}</div>
    {limit>4&&count<tracks.length&&<div className="row more-films"><Button onClick={()=>setCount(n=>n+48)}>显示更多 · 还有 {tracks.length-count} 项</Button></div>}</>
}

export function DeskShelf(){
  const {deck,go,open}=useApp(),d=deck!
  const recent=d.history.length>0
  return <><Section title={recent?'继续观看':'我的影音库'}><button className="more-link row" onClick={()=>go(recent?'history':'library')}>查看全部<Icon name="chevron_right" size={16}/></button></Section>
    {d.library.length?<Cards tracks={recent?d.history:d.library} limit={4}/>:<div className="row desk-intro panel">
      <span><Icon name="video_library" size={33}/></span><div className="grow"><h3>添加第一部影片</h3><p className="muted">本地文件夹或家庭 NAS</p></div>
      <Button icon="drive_folder_upload" onClick={()=>open('sources')}>添加媒体来源</Button></div>}</>
}

export function DeskLibrary(){
  const {deck,page,query,prefs,setPref,open,go}=useApp(),d=deck!
  const [category,choose]=useState('全部'),[sort,order]=useState('最近添加'),[playlist,select]=useState('')
  const history=page==='history',search=page==='search',favorites=page==='favorites',list=Boolean(prefs[page+'List']??history)
  const source=history?d.history:favorites?d.library.filter(t=>t.favorite):d.library
  const selected=d.lists.find(l=>l.name===playlist)??d.lists[0]
  const playlists=category==='播放清单'&&page==='library'
  const tracks=source.filter(t=>search?[t.title,t.origin,t.path].join(' ').toLowerCase().includes(query.toLowerCase()):
    category==='全部'||(category==='剧集'&&showName(t))||(category==='视频'&&t.kind==='video')||(category==='音乐'&&t.kind==='audio')||
    (category==='网络'&&t.kind==='link')||(playlists&&selected?.ids.includes(t.id)))
  if(playlists&&selected)tracks.sort((a,b)=>selected.ids.indexOf(a.id)-selected.ids.indexOf(b.id))
  else if(category==='剧集'||sort==='片名顺序')tracks.sort(compare)
  else if(sort==='最近观看')tracks.sort((a,b)=>b.watched-a.watched)
  else if(sort==='文件大小')tracks.sort((a,b)=>(b.size??0)-(a.size??0))
  const blank=search?'没有匹配的影片':favorites?'暂无收藏':history?'暂无观看记录':playlists?'在影片详情中加入清单':category==='全部'?'影音库里还没有影片':'此分类暂无内容'
  return <>
    <div className="row shelf-tools desk-tools">
      {search?<h3 className="grow ellipsis">“{query}” · {tracks.length} 项</h3>:<Tabs label="分类" items={['全部','视频','剧集','音乐','网络',...(page==='library'?['播放清单']:[])]} value={category} onChange={choose}/>}
      <div className="grow"/>
      {history?<IconButton label="清空历史" icon="delete_outline" disabled={!source.length} onClick={()=>open('clear')}/>:!playlists&&category!=='剧集'&&
        <select className="sort" aria-label="排序" onChange={e=>order(e.target.value)} value={sort}>{['最近添加','片名顺序','最近观看','文件大小'].map(t=><option key={t}>{t}</option>)}</select>}
      <div className="row view-options"><IconButton icon="grid_view" label="网格视图" aria-pressed={!list} onClick={()=>setPref(page+'List',false)}/><IconButton icon="view_list" label="列表视图" aria-pressed={list} onClick={()=>setPref(page+'List',true)}/></div>
    </div>
    {playlists&&selected&&<div className="row desk-listbar"><select aria-label="播放清单" value={selected.name} onChange={e=>select(e.target.value)}>{d.lists.map(l=><option key={l.name}>{l.name}</option>)}</select>
      <span className="muted grow">{tracks.length} 项</span><Button icon="playlist_play" disabled={!tracks.length} onClick={()=>d.play(tracks[0].id,tracks.map(t=>t.id))}>播放全部</Button>
      <IconButton icon="delete_outline" label="删除清单" onClick={()=>{if(confirm(`删除清单「${selected.name}」？影音库中的文件会保留。`))d.updateList(selected.name,null)}}/></div>}
    {d.scanning&&<p className="muted desk-busy" role="status">正在扫描媒体目录…</p>}
    {tracks.length?<Cards tracks={tracks} list={list}/>:<div className="blank stack"><Icon name={search?'search':favorites?'favorite_border':history?'history':'film'} size={46}/><h3>{blank}</h3>
      {page==='library'&&category==='全部'?<div className="row"><Button icon="folder_open" kind="primary" onClick={d.pickFiles}>打开文件</Button><Button icon="server" onClick={()=>open('sources')}>添加目录</Button></div>:<Button onClick={()=>page==='library'?choose('全部'):go('library')}>浏览影音库</Button>}</div>}
  </>
}

function Details({index}:{index:number}){
  const {deck,open,page}=useApp(),d=deck!
  const [id]=useState(d.library[index]?.id),[name,edit]=useState('')
  const track=d.library.find(t=>t.id===id)
  if(!track)return <p>这部影片已移出影音库。</p>
  const series=showName(track)
  const group=series?d.library.filter(t=>showName(t)===series&&t.folder===track.folder).sort(compare):[]
  function add(){
    const value=name.trim()
    if(!value)return
    const existing=d.lists.find(l=>l.name===value)
    d.updateList(value,[...new Set([...(existing?.ids??[]),id])]);edit('')
  }
  return <div className="stack desk-detail">
    <div><h2>{track.title}</h2><p className="muted">{info(track)}</p><p className="muted desk-path">{track.origin==='DLNA'?'仅限本次投放':track.path??webUrl(track.url)?.hostname}</p></div>
    <div className="row"><Button icon="play_arrow" kind="primary" onClick={()=>d.play(id,group.length?group.map(t=>t.id):undefined)}>{track.position?'继续观看 '+clock(track.position):'播放'}</Button>
      <Button icon={track.favorite?'favorite':'favorite_border'} onClick={()=>d.star(id)}>{track.favorite?'已收藏':'收藏'}</Button>
      <div className="grow"/>{page==='history'&&<IconButton icon="history" label="移出观看历史" onClick={()=>{d.forget(id);open(null)}}/>}
      <IconButton icon="delete_outline" label="移出影音库" onClick={()=>{if(confirm('移出影音库？硬盘上的文件会保留。'))d.remove(id)}}/></div>
    {group.length>1&&<div className="episodes">{group.map((t,i)=><button key={t.id} aria-pressed={t.id===id} title={t.title} onClick={()=>d.play(t.id,group.map(t=>t.id))}>{i+1}</button>)}</div>}
    <h3>播放清单</h3>
    {!!d.lists.length&&<div className="desk-playlists">{d.lists.map(l=><label className="row" key={l.name}><input type="checkbox" checked={l.ids.includes(id)} onChange={e=>d.updateList(l.name,e.target.checked?[...l.ids,id]:l.ids.filter(k=>k!==id))}/><span className="ellipsis">{l.name}</span></label>)}</div>}
    <form className="row" onSubmit={e=>{e.preventDefault();add()}}><input className="grow" value={name} onChange={e=>edit(e.target.value)} maxLength={36} placeholder="新建播放清单" aria-label="新清单名称"/><Button icon="add" disabled={!name.trim()}>加入清单</Button></form>
  </div>
}
function Sources(){
  const {deck,open}=useApp(),d=deck!
  const [path,edit]=useState(''),[status,setStatus]=useState('')
  useNative<{action:string;message?:string;folders?:string[]}>('library',event=>{
    if(event.action==='busy')setStatus('')
    if(event.message)setStatus(event.message)
    const entered=path.trim().replace(/\\+$/,'').toLowerCase()
    if(entered&&event.folders?.some(folder=>folder.toLowerCase()===entered))edit('')
  })
  return <div className="stack">
    <Button icon="folder_open" disabled={d.scanning} onClick={()=>send('library',{action:'folder'})}>选择本地或映射的文件夹</Button>
    <form className="stack" onSubmit={e=>{e.preventDefault();send('library',{action:'share',path:path.trim()})}}>
      <div className="row"><Icon name="server"/><h3>家庭 NAS</h3></div>
      <div className="row"><input className="grow" value={path} onChange={e=>edit(e.target.value)} placeholder={'\\\\NAS\\Movies'} aria-label="共享目录" maxLength={500}/><Button kind="primary" disabled={!path.trim()||d.scanning}>添加共享</Button></div>
      <p className="muted">使用 Windows 已登录的共享目录。需要密码时，请先在资源管理器中连接。</p>
    </form>
    {(d.scanning||status)&&<p role="status">{d.scanning?'扫描中，可关闭窗口继续使用。':status}</p>}
    {!!d.folders.length&&<div className="desk-sources">{d.folders.map(folder=><div key={folder} className="row"><Icon name="folder"/><span className="grow ellipsis" title={folder}>{folder}</span>
      <span className="muted">{d.files.filter(f=>f.folder===folder).length} 项</span>
      <IconButton icon="refresh" disabled={d.scanning} label="扫描新文件" onClick={()=>send('library',{action:'refresh',path:folder})}/>
      <IconButton icon="delete_outline" disabled={d.scanning} label="移除目录" onClick={()=>{if(confirm('从影音库移除该目录及其条目？原文件会保留。'))send('library',{action:'unlink',path:folder})}}/>
    </div>)}</div>}
    <div className="row modal-actions"><Button onClick={()=>open(null)}>完成</Button></div>
  </div>
}
function LinkForm(){
  const {deck}=useApp()
  const [url,edit]=useState(''),[force,setForce]=useState(false)
  const link=webUrl(url.match(/https?:\/\/[^\s<>"“”【】《》]+/i)?.[0].replace(/[，。；！、）]+$/,'')??url),direct=link&&directMedia.test(link.href)
  return <form className="stack" onSubmit={e=>{e.preventDefault();if(link)deck!.openLink(link.href,undefined,force?'媒体直链':'网络链接')}}>
    <input type="text" aria-label="视频地址" placeholder="粘贴视频直链或分享页地址" autoFocus value={url} onChange={e=>edit(e.target.value)} maxLength={8192}/>
    <p className="muted">{url&&!link?'请输入完整的 http:// 或 https:// 地址。':link?link.hostname:'支持 MP4、WebM 和 HLS 等兼容片源。分享页面将在确认后交给默认浏览器。'}</p>
    {!direct&&<label className="row"><input type="checkbox" checked={force} onChange={e=>setForce(e.target.checked)}/>这是没有文件后缀的媒体直链</label>}
    <Button disabled={!link} kind="primary" icon={direct||force?'play_arrow':'open_in_new'}>{direct||force?'在电脑播放':'打开网页'}</Button>
  </form>
}
function Night(){
  const {deck,prefs,setPref,open}=useApp(),d=deck!
  const [minutes,choose]=useState('30'),[action,setAction]=useState(String(prefs.sleepAction||'停止播放'))
  const [episodes,setEpisodes]=useState(d.remainingEpisodes),active=d.deadline>0||d.remainingEpisodes>0
  const next=d.items.findIndex(t=>t.id===d.current?.id)+1
  return <form className="stack" onSubmit={e=>{e.preventDefault();setPref('sleepAction',action);d.timer(episodes?0:+minutes,action,episodes);open(null)}}>
    {active&&<p>已设置 {prefs.timer} · {d.sleepAction}</p>}
    <Tabs label="定时时长" value={episodes?(episodes===1?'本集结束':'再播两集'):minutes+' 分钟'} onChange={v=>{
      setEpisodes(v==='本集结束'?1:v==='再播两集'?2:0)
      if(v.includes('分钟'))choose(v.split(' ')[0])
    }} items={['15 分钟','30 分钟','45 分钟','60 分钟','90 分钟',...(d.duration&&d.current?['本集结束',...(next&&d.items[next]?['再播两集']:[])]:[])]}/>
    <label className="row"><span className="grow">自定义时长</span><input type="number" min={1} max={720} required={!episodes} value={episodes?'':minutes} onFocus={()=>setEpisodes(0)} onChange={e=>{setEpisodes(0);choose(e.target.value)}}/>分钟</label>
    <label className="row"><span className="grow">定时结束后</span><select value={action} onChange={e=>setAction(e.target.value)}>{['停止播放','断开投屏','关闭显示器','电脑休眠'].map(t=><option key={t}>{t}</option>)}</select></label>
    <label className="row muted"><input type="checkbox" checked={!!prefs.fadeOut} onChange={e=>setPref('fadeOut',e.target.checked)}/>悦投播放器在最后 5 分钟逐渐降低音量</label>
    <div className="row modal-actions">{active&&<Button type="button" onClick={()=>{d.timer(0);open(null)}}>取消定时</Button>}<Button kind="primary" icon="moon">{active?'更新定时':'开始定时'}</Button></div>
  </form>
}

export function DeskDialog({modal,index}:{modal:Modal;index:number}){
  const {deck,open,go}=useApp()
  if(modal==='timer')return <Night/>
  if(modal==='sources')return <Sources/>
  if(modal==='detail')return <Details index={index}/>
  if(modal==='link')return <LinkForm/>
  return <div className="stack"><p className="muted">可多选视频或音乐文件，播放时自动匹配同名 SRT、VTT 字幕。</p>
    <Button icon="folder_open" kind="primary" onClick={deck!.pickFiles}>选择文件并播放</Button>
    <Button icon="library_add" onClick={()=>{open(null);send('library',{action:'pick',play:false})}}>仅添加到影音库</Button>
    <div className="row desk-import"><Button icon="server" onClick={()=>open('sources')}>文件夹或 NAS</Button><Button icon="smartphone" onClick={()=>go('transfer')}>从手机传入</Button></div></div>
}
