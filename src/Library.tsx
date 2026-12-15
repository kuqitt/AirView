import {useState} from 'react'
import {clock, media} from './media'
import {Button, Icon, IconButton, Poster, Section, Tabs, useApp} from './ui'
import {useAirPlayStatus} from './AirPlayStatus'
import {labels as androidLabels, receiving, useAndroid} from './Android'
import {useDlna} from './Dlna'
import {DeskShelf} from './DeskLibrary'
import {UsagePrompt} from './Usage'
import './library.css'

const actions = [
  ['打开文件','本地视频','file'], ['手机传片','无线传输','transfer'],
  ['链接播放','网络视频','link'], ['手机遥控','扫码配对','remote'],
] as const
function QuickActions(){
  const {open,go}=useApp()
  return <div className="quick">{actions.map(([name,sub,target],i)=><button key={name} className="shortcut" onClick={()=>target==='link'||target==='file'?open(target):go(target)}>
    <span className={`art-action item-${i}`}><img src="./art/actions.png" draggable={false} alt=""/></span>
    <span><b>{name}</b><small>{sub}</small></span><Icon name="chevron_right" size={16}/>
  </button>)}</div>
}

export function Home(){
  const {open,go,prefs,recent,setPref,airplay,receiver,deck}=useApp()
  const {active,busy,enabled,preview,title,name,pin,nameIssue}=useAirPlayStatus()
  const {wireless,usb}=useAndroid(), dlna=useDlna()
  const android=receiving(wireless)||usb.state==='running'
  const other=!preview&&!pin&&!airplay.video&&!airplay.audio && (android?2:dlna.active?1:0)
  const ready=preview ? prefs.discovery && (prefs.airplay || prefs.dlna || prefs.androidCast) : active||android||dlna.active
  const state=other===2 ? usb.state==='running'?'USB 正在镜像':`Android · ${androidLabels[wireless.state]}`
    :other===1 ? dlna.current?'正在视频投放':'等待视频投放':pin?`AirPlay 验证码：${pin}`:title
  const action=preview ? ready?'开始投屏':'设置接收'
    : ready||busy?'接收详情':prefs.castMethod===2||prefs.castMethod===1?'开始投屏':!enabled?'设置接收':airplay.state==='error'?'重试投屏':'开始投屏'
  function cast(){
    if(preview)return go(ready?'cast':'settings')
    if(other){setPref('castMethod',other);return go('cast')}
    if(!active&&!busy&&(prefs.castMethod===2||prefs.castMethod===1))return go('cast')
    setPref('castMethod',0)
    if(!enabled&&!active&&!busy)return open('diagnostics')
    go('cast')
    if(!active&&!busy&&!nameIssue)receiver(airplay.state==='error'?'restart':'start')
  }
  return <div className="home">
    <section className="hero">
      <img className="hero-bg" src="./art/cast-hero.png" draggable={false} alt="iPhone 与显示器同步播放晚霞山景"/>
      <div className="hero-copy">
        <div className="hero-state row" role="status"><i className={'dot'+(ready?'':airplay.state==='error'?' error':' off')}/>{preview?(ready?'等待设备连接':'接收已关闭'):state}</div>
        <h1>无线投屏</h1>
        <div className="row receiver-name">设备名称<span title={name}>{name}</span><IconButton label="修改设备名称" icon="edit" size={15} onClick={()=>open('rename')}/></div>
        <div className="row hero-buttons">
          <Button kind="primary" icon="cast" size={19} onClick={cast}>{action}</Button>
          <Button icon="circle-help" onClick={()=>open('guide')}>连接指南</Button>
        </div>
      </div>
    </section>
    <QuickActions/>
    <UsagePrompt/>
    {deck?<DeskShelf/>:<><Section title={recent.length?'继续观看':'影音库'}><button className="more-link row" onClick={()=>go(recent.length?'history':'library')}>查看全部<Icon name="chevron_right" size={16}/></button></Section>
    <div className="shelf">{(recent.length?recent:media.map(m=>m.id)).slice(0,4).map(id=><Video key={id} id={id}/>)}</div></>}
  </div>
}

function Video({id,list=false}:{id:number;list?:boolean}){
  const {play,progress,showDetail,page,star,favorites,forget,episodes}=useApp()
  const m=media[id], watched=progress[id], live=m.type==='直播'
  const title= m.episodes?`${m.title} · 第 ${episodes[id]} 集`:m.title
  const fav=favorites.includes(id)
  const text=page==='home'||page==='history'?title:m.title
  return <article className={'video'+(list?' horizontal':'')}>
    <button className="thumb" onClick={()=>play(id,live?'live':'local')} aria-label={`播放 ${m.title}`}>
      <Poster id={id}/><span className="time-tag">{live?'直播':clock(m.length)}</span>
      <span className="hover-play"><Icon name="play_arrow" size={34}/></span>
      {watched>0&&!live&&<span className="progress"><i style={{width:`${watched/m.length*100}%`}}/></span>}
    </button>
    <div className="grow">
      <div className="row film-name"><button onClick={()=>showDetail(id)} className="grow ellipsis" title={text}>{text}</button>
        <IconButton label={`${m.title} 详情`} icon="more_horiz" size={17} onClick={()=>showDetail(id)}/></div>
      <div className="film-sub ellipsis">{page==='home'||page==='history'?`${m.origin}  ·  ${live?'直播中':`已观看 ${Math.floor(watched/m.length*100)}%`}`:`${m.year}  ·  ${m.genre}  ·  ${m.episodes?`全 ${m.episodes} 集`:m.type}`}</div>
    </div>
    {list&&<><span className="muted origin">{m.origin}</span><IconButton icon={fav?'favorite':'favorite_border'} className={fav?'selected':''} label={fav?'取消收藏':'收藏'} onClick={()=>star(id)}/>{page==='history'&&<IconButton icon="delete_outline" label="移出历史" onClick={()=>forget(id)}/>}</>}
  </article>
}

export function Library(){
  const {page,recent,favorites,query,go,open,prefs,setPref}=useApp()
  const [filter,setFilter]=useState('全部'), [sort,setSort]=useState('最近添加')
  const isHistory=page==='history', isSearch=page==='search'
  const list=Boolean(prefs[page+'List']??isHistory)
  const pool=isHistory?recent:page==='favorites'?favorites:media.map(m=>m.id)
  const matching=pool.filter(id=>!isSearch||Object.values(media[id]).join(' ').toLowerCase().includes(query.trim().toLowerCase()))
  const result=matching.filter(id=>filter==='全部'||media[id].type===filter)
  if(sort==='片名顺序')result.sort((a,b)=>media[a].title.localeCompare(media[b].title,'zh-CN'))
  if(sort==='上映年份')result.sort((a,b)=>media[b].year-media[a].year)
  return <>
    <div className="row shelf-tools">
      {isSearch?<h3 className="grow ellipsis">“{query}” 的结果 · {result.length}</h3>:<Tabs label="分类" items={['全部','电影','剧集','纪录片','音乐','直播']} value={filter} onChange={setFilter}/>}
      <div className="grow"/>
      {isHistory?<IconButton icon="delete_outline" label="清空历史" disabled={!pool.length} onClick={()=>open('clear')}/>:<select className="sort" aria-label="排序" value={sort} onChange={e=>setSort(e.target.value)}>{['最近添加','上映年份','片名顺序'].map(s=><option key={s}>{s}</option>)}</select>}
      <div className="row view-options"><IconButton label="网格视图" icon="grid_view" aria-pressed={!list} onClick={()=>setPref(page+'List',false)}/><IconButton label="列表视图" icon="view_list" aria-pressed={list} onClick={()=>setPref(page+'List',true)}/></div>
    </div>
    {result.length?<div className={list?'video-list':'shelf'}>{result.map(id=><Video key={id} id={id} list={list}/>)}</div>:<div className="blank stack"><Icon name={isSearch?'search':page==='favorites'?'favorite_border':'film'} size={54}/><h3>{isSearch?'没有匹配的影片':isHistory?'暂无观看记录':page==='favorites'?'暂无收藏':'此分类暂无内容'}</h3><Button onClick={()=>page==='library'?setFilter('全部'):go('library')}>浏览全部影片</Button></div>}
  </>
}

export function Details({id}:{id:number}){
  const m=media[id],{star,favorites,progress,play,page,forget,open,episodes}=useApp()
  const fav=favorites.includes(id)
  const start=(ep=episodes[id])=>play(id,m.type==='直播'?'live':'local',ep)
  return <div className="stack detail">
    <div className="detail-art">{id===0?<img src="./art/orbit.png" alt=""/>:<Poster id={id}/>}</div>
    <div><h2>{m.title}</h2><p className="muted">{[m.year,m.type,m.genre,m.origin,m.episodes?`共 ${m.episodes} 集`:clock(m.length)].join(' · ')}</p></div>
    <div className="row"><Button kind="primary" icon="play_arrow" size={21} onClick={()=>start()}>{progress[id]?`继续观看  ${clock(progress[id])}`:'播放预览'}</Button><Button icon={fav?'favorite':'favorite_border'} onClick={()=>star(id)}>{fav?'已收藏':'收藏'}</Button>
    {page==='history'&&<IconButton label="移出历史" icon="delete_outline" onClick={()=>{forget(id);open(null)}}/>}</div>
    {m.episodes&&<div className="episodes">{Array.from({length:m.episodes},(_,i)=><button key={i} aria-pressed={episodes[id]===i+1} onClick={()=>start(i+1)}>{i+1}</button>)}</div>}
  </div>
}
